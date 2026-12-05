namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>A per-channel gain at one 1D DPG entry; 1.0 on every channel pins the entry at its current value.</summary>
public readonly record struct LgDpgAnchor(int Index, double R, double G, double B)
{
    /// <summary>A pin: the entry keeps its current value.</summary>
    public static LgDpgAnchor Pin(int index) => new(index, 1, 1, 1);

    /// <summary>The gain of a channel (0 = red).</summary>
    public double Gain(int channel) => channel switch { 0 => R, 1 => G, _ => B };
}

/// <summary>
/// The LG 1D DPG table maths: 3 channels by 1024 entries, channel-major, identity i*32. A curve is
/// rebuilt from control points (gains applied to the current values at anchor entries) through an
/// Akima spline.
/// </summary>
public static class LgDpgCurve
{
    /// <summary>Entries per channel.</summary>
    public const int Size = 1024;

    /// <summary>Values in a whole table.</summary>
    public const int Length = 3 * Size;

    /// <summary>The largest value the solver writes.</summary>
    public const int SolverMax = 32767;

    /// <summary>The identity table: entry i is i*32 on every channel.</summary>
    public static int[] Identity()
    {
        var dpg = new int[Length];
        for (int c = 0; c < 3; c++)
            for (int i = 0; i < Size; i++)
                dpg[c * Size + i] = (int)(i * 32 + 0.5);
        return dpg;
    }

    /// <summary>
    /// The SDR build: index 0 pinned to 0, the seed entries pinned at their current values, the
    /// anchors (later entries for the same index win), 1023 kept; Akima through the knots, then
    /// the knots re-asserted exactly.
    /// </summary>
    public static int[] BuildSdr(IReadOnlyList<int>? current, IEnumerable<LgDpgAnchor> anchors, IEnumerable<int>? seeds = null)
        => Build(current, anchors, seeds, smoothControlPoints: false, reassertKnots: true);

    /// <summary>The HDR build: as SDR without seeds, with the control points smoothed (strength 0.15) and made non-decreasing.</summary>
    public static int[] BuildHdr(IReadOnlyList<int>? current, IEnumerable<LgDpgAnchor> anchors)
        => Build(current, anchors, null, smoothControlPoints: true, reassertKnots: false);

    private static int[] Build(IReadOnlyList<int>? current, IEnumerable<LgDpgAnchor> anchors, IEnumerable<int>? seeds, bool smoothControlPoints, bool reassertKnots)
    {
        var cur = current is { Count: Length } ? current : Identity();
        var anchorList = anchors.ToList();
        var seedList = seeds?.ToList() ?? [];
        var dpg = new int[Length];
        for (int c = 0; c < 3; c++)
        {
            var ctrlIdx = new List<int> { 0 };
            var ctrlVal = new Dictionary<int, double> { [0] = 0 };
            var seen = new HashSet<int>();
            foreach (var s in seedList)
            {
                if (s < 0 || s > 1023 || !seen.Add(s)) continue;
                ctrlIdx.Add(s);
                ctrlVal[s] = Math.Clamp((int)(cur[c * Size + s] * 1.0 + 0.5), 0, SolverMax);
            }
            foreach (var a in anchorList)
            {
                if (a.Index < 0 || a.Index > 1023) continue;
                double gain = a.Gain(c);
                if (!(gain > 0)) continue;
                int v = Math.Clamp((int)(cur[c * Size + a.Index] * gain + 0.5), 0, SolverMax);
                if (seen.Add(a.Index)) ctrlIdx.Add(a.Index);
                ctrlVal[a.Index] = v;
            }
            if (!seen.Contains(1023) && !ctrlIdx.Contains(1023)) ctrlIdx.Add(1023);
            if (!ctrlVal.ContainsKey(1023)) ctrlVal[1023] = cur[c * Size + 1023];
            ctrlIdx.Sort();
            ctrlIdx = ctrlIdx.Distinct().ToList();
            var ys = ctrlIdx.Select(i => ctrlVal[i]).ToArray();
            if (smoothControlPoints) ys = SmoothControlPoints(ctrlIdx, ys, 0.15);
            var spline = Akima(ctrlIdx, ys, 0, 1023);
            for (int i = 0; i < Size; i++)
            {
                double v = spline is not null ? spline[i] : Linear(ctrlIdx, ys, i);
                dpg[c * Size + i] = Math.Clamp((int)Math.Floor(v + 0.5), 0, SolverMax);
            }
            if (reassertKnots)
            {
                for (int k = 0; k < ctrlIdx.Count; k++)
                    dpg[c * Size + ctrlIdx[k]] = Math.Clamp((int)ys[k], 0, SolverMax);
            }
        }
        return dpg;
    }

    private static double Linear(List<int> xs, double[] ys, int i)
    {
        if (i <= xs[0]) return ys[0];
        if (i >= xs[^1]) return ys[^1];
        for (int k = 0; k < xs.Count - 1; k++)
        {
            if (xs[k] <= i && i < xs[k + 1])
                return xs[k + 1] == xs[k] ? ys[k] : ys[k] + (ys[k + 1] - ys[k]) * (i - xs[k]) / (xs[k + 1] - xs[k]);
        }
        return ys[^1];
    }

    /// <summary>
    /// Smooths control points with a local quadratic least-squares fit over five neighbours,
    /// blended by <paramref name="strength"/>; the end points stay, and the result is made
    /// non-decreasing.
    /// </summary>
    public static double[] SmoothControlPoints(IReadOnlyList<int> xs, double[] ys, double strength)
    {
        if (strength <= 0 || xs.Count < 3 || xs.Count != ys.Length) return (double[])ys.Clone();
        strength = Math.Min(strength, 1);
        int n = xs.Count;
        var output = (double[])ys.Clone();
        for (int p = 1; p < n - 1; p++)
        {
            int lo = Math.Max(p - 2, 0), hi = Math.Min(p + 2, n - 1);
            double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
            for (int k = lo; k <= hi; k++)
            {
                double x = xs[k] - xs[p], y = ys[k], x2 = x * x;
                s0 += 1; s1 += x; s2 += x2; s3 += x2 * x; s4 += x2 * x2;
                t0 += y; t1 += x * y; t2 += x2 * y;
            }
            double det = s0 * (s2 * s4 - s3 * s3) - s1 * (s1 * s4 - s3 * s2) + s2 * (s1 * s3 - s2 * s2);
            if (Math.Abs(det) < 1e-9) continue;
            double a = (t0 * (s2 * s4 - s3 * s3) - s1 * (t1 * s4 - s3 * t2) + s2 * (t1 * s3 - s2 * t2)) / det;
            output[p] = ys[p] + strength * (a - ys[p]);
        }
        for (int p = 1; p < n; p++) output[p] = Math.Max(output[p], output[p - 1]);
        return output;
    }

    /// <summary>
    /// Classic Akima interpolation (as SciPy's Akima1DInterpolator) evaluated at every integer
    /// from <paramref name="min"/> to <paramref name="max"/>; null with fewer than four knots.
    /// </summary>
    public static double[]? Akima(IReadOnlyList<int> xsIn, IReadOnlyList<double> ys, int min, int max)
    {
        int count = xsIn.Count;
        if (count < 4 || ys.Count != count) return null;
        var xs = xsIn.Select(x => (double)x).ToArray();
        var slopes = new double[count - 1];
        for (int i = 0; i < count - 1; i++)
        {
            double span = xs[i + 1] - xs[i];
            slopes[i] = span != 0 ? (ys[i + 1] - ys[i]) / span : 0;
        }
        var padded = new double[count + 3];
        padded[1] = 2 * slopes[0] - slopes[1];
        padded[0] = 2 * padded[1] - slopes[0];
        for (int i = 0; i < count - 1; i++) padded[i + 2] = slopes[i];
        padded[count + 1] = 2 * slopes[count - 2] - slopes[count - 3];
        padded[count + 2] = 2 * padded[count + 1] - slopes[count - 2];

        var d = new double[count];
        for (int i = 0; i < count; i++) d[i] = 0.5 * (padded[i + 3] + padded[i]);
        var diff = new double[padded.Length - 1];
        for (int j = 0; j < diff.Length; j++) diff[j] = Math.Abs(padded[j + 1] - padded[j]);
        double maxWeight = 0;
        for (int i = 0; i < count; i++) maxWeight = Math.Max(maxWeight, diff[i + 2] + diff[i]);
        if (maxWeight == 0) maxWeight = -1;
        for (int i = 0; i < count; i++)
        {
            double wr = diff[i + 2], wl = diff[i], w = wr + wl;
            if (w <= 0) continue;
            if (maxWeight > 0 && w <= 1e-9 * maxWeight) continue;
            d[i] = padded[i + 1] + (wl / w) * (padded[i + 2] - padded[i + 1]);
        }

        var result = new double[max - min + 1];
        for (int q = min; q <= max; q++)
        {
            double v;
            if (q <= xs[0]) v = ys[0];
            else if (q >= xs[^1]) v = ys[^1];
            else
            {
                int seg = 0;
                for (int i = 0; i < count - 1; i++)
                {
                    if (xs[i + 1] >= q)
                    {
                        seg = i;
                        break;
                    }
                }
                double span = xs[seg + 1] - xs[seg];
                if (span == 0) v = ys[seg];
                else
                {
                    double t = (q - xs[seg]) / span, t2 = t * t, t3 = t2 * t;
                    v = (2 * t3 - 3 * t2 + 1) * ys[seg] + (t3 - 2 * t2 + t) * span * d[seg]
                        + (-2 * t3 + 3 * t2) * ys[seg + 1] + (t3 - t2) * span * d[seg + 1];
                }
            }
            result[q - min] = v;
        }
        return result;
    }

    /// <summary>The entry up to which the low-end smoothing is blended in.</summary>
    public const int SmoothBlendIndex = 280;

    /// <summary>
    /// The low-end smoothing applied after an SDR or HDR10 greyscale (never Dolby Vision): two
    /// passes of a 5-tap mean over entries 1..282, blended fully up to 240 and fading to 280,
    /// then made non-decreasing. Returns the new table and the number of entries changed.
    /// </summary>
    public static (int[] Dpg, int Changed) SmoothLowEnd(IReadOnlyList<int> dpg)
    {
        if (dpg.Count != Length) throw new ArgumentException("A 1D DPG table has 3072 values.", nameof(dpg));
        const int full = 240, blend = SmoothBlendIndex, half = 2;
        var output = new int[Length];
        int changed = 0;
        for (int c = 0; c < 3; c++)
        {
            var ch = new double[Size];
            for (int i = 0; i < Size; i++) ch[i] = dpg[c * Size + i];
            var sm = (double[])ch.Clone();
            for (int pass = 0; pass < 2; pass++)
            {
                var prev = (double[])sm.Clone();
                for (int i = 1; i <= Math.Min(blend + half, 1023); i++)
                {
                    int lo = Math.Max(i - 2, 0), hi = Math.Min(i + 2, 1023);
                    double sum = 0;
                    for (int k = lo; k <= hi; k++) sum += prev[k];
                    sm[i] = sum / (hi - lo + 1);
                }
            }
            var res = new double[Size];
            Array.Copy(ch, res, Size);
            for (int i = 1; i < Size; i++)
            {
                double w = i <= full ? 1 : i <= blend ? (blend - i) / (double)(blend - full) : 0;
                if (w > 0) res[i] = Math.Round(ch[i] + (sm[i] - ch[i]) * w, MidpointRounding.ToEven);
            }
            res[0] = ch[0];
            for (int i = 1; i < Size; i++) res[i] = Math.Clamp(Math.Max(res[i], res[i - 1]), 0, 65535);
            for (int i = 0; i < Size; i++)
            {
                output[c * Size + i] = (int)res[i];
                if (output[c * Size + i] != dpg[c * Size + i]) changed++;
            }
        }
        return (output, changed);
    }
}
