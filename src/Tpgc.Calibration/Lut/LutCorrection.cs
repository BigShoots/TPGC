using Tpgc.Core.Color;
using static Tpgc.Calibration.Lut.LutMath;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// Turns colours measured through a 3D LUT into a small change of that LUT.
/// The change is worked out in linear drive light at each measured colour and spread over the
/// cube: by distance in SDR, and along hue, saturation and brightness level in HDR10, because a
/// panel with a white subpixel loses more colour light the brighter it gets. Greys never change.
/// The results match PGenerator+ value for value.
/// </summary>
public static class LutCorrection
{
    /// <summary>One colour measured through the LUT that is on the TV.</summary>
    public sealed record Row
    {
        public required string Name { get; init; }
        /// <summary>What reaches the LUT, 0 to 1.</summary>
        public required double[] Signal { get; init; }
        /// <summary>Linear container light in cd/m² (HDR10).</summary>
        public double[] Light { get; init; } = [];
        /// <summary>The brightest container channel of this row's level in cd/m² (HDR10).</summary>
        public double Peak { get; init; }
        public int Level { get; init; }
        public bool Pale { get; init; }
        /// <summary>A single colour between the main hues, corrected only around itself.</summary>
        public bool Accent { get; init; }
        /// <summary>Linear drive the LUT gave for this colour.</summary>
        public double[] Drive { get; set; } = [];
        public required double[] Measured { get; init; }
        public required double[] Target { get; init; }
        /// <summary>The white this row was judged against.</summary>
        public required double[] White { get; init; }
        /// <summary>How much of the change this row asks for; 0 leaves the colour as it is.</summary>
        public double Weight { get; set; } = 1;
        public double Error { get; init; }
    }

    /// <summary>XYZ per unit of drive, for all rows and for each level that has enough of its own.</summary>
    public sealed record Response(double[][] All, IReadOnlyDictionary<int, double[][]>? Levels)
    {
        public double[][] For(Row row) => Levels is { } levels && levels.TryGetValue(row.Level, out var own) ? own : All;
    }

    public static double DeltaE(double[] a, double[] b, double[] white) =>
        ColorDifference.DeltaE2000(new(a[0], a[1], a[2]), new(b[0], b[1], b[2]), new(white[0], white[1], white[2]),
            LabRatioPolicy.RatioFloor1eMinus9);

    // Gaussian elimination with partial pivoting; null when singular.
    private static double[]? Solve(double[][] a, double[] b)
    {
        int n = b.Length;
        var m = new double[n][];
        for (int i = 0; i < n; i++) m[i] = [.. a[i], b[i]];
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++)
                if (Math.Abs(m[r][c]) > Math.Abs(m[p][c])) p = r;
            if (Math.Abs(m[p][c]) < 1e-15) return null;
            (m[c], m[p]) = (m[p], m[c]);
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                double f = m[r][c] / m[c][c];
                if (f == 0) continue;
                for (int k = c; k <= n; k++) m[r][k] -= f * m[c][k];
            }
        }
        return Enumerable.Range(0, n).Select(i => m[i][n] / m[i][i]).ToArray();
    }

    /// <summary>Trilinear LUT output (0 to 1) for a red-fastest cube.</summary>
    public static double[] Sample(ushort[] lut, int n, double[] signal)
    {
        var at = new int[3];
        var part = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double x = Clamp(signal[c], 0, 1) * (n - 1);
            at[c] = Math.Min((int)x, n - 2);
            part[c] = x - at[c];
        }
        var output = new double[3];
        for (int r = 0; r < 2; r++)
            for (int g = 0; g < 2; g++)
                for (int b = 0; b < 2; b++)
                {
                    double w = (r == 1 ? part[0] : 1 - part[0]) * (g == 1 ? part[1] : 1 - part[1]) * (b == 1 ? part[2] : 1 - part[2]);
                    if (w == 0) continue;
                    int i = Index(n, at[0] + r, at[1] + g, at[2] + b);
                    for (int k = 0; k < 3; k++) output[k] += w * lut[i + k] / 4095;
                }
        return output;
    }

    private static int Index(int n, int r, int g, int b) => 3 * (r + n * (g + n * b));

    private static double[][]? FitRows(IReadOnlyCollection<Row> rows)
    {
        double[][] a = [new double[3], new double[3], new double[3]];
        double[][] b = [new double[3], new double[3], new double[3]];
        foreach (var row in rows)
        {
            double y = row.Measured[1];
            if (!(y > 0)) continue;
            double w = 1 / (y * y);
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    a[i][j] += w * row.Drive[i] * row.Drive[j];
                    b[i][j] += w * row.Drive[i] * row.Measured[j];
                }
        }
        var p = new double[3][];
        for (int k = 0; k < 3; k++)
        {
            if (Solve(a, [b[0][k], b[1][k], b[2][k]]) is not { } x) return null;
            p[k] = x;
        }
        // Every channel has to add light, or the fit does not describe a display.
        return p[1].All(v => v > 0) ? p : null;
    }

    /// <summary>
    /// Fits the panel response. A panel gives less colour light per unit of drive the brighter it
    /// gets, so each level has its own response when every level has at least 12 colours.
    /// </summary>
    public static Response? Fit(IReadOnlyList<Row> rows)
    {
        if (FitRows(rows) is not { } all) return null;
        var levels = new Dictionary<int, double[][]>();
        foreach (var group in rows.GroupBy(r => r.Level))
        {
            if (group.Count() < 12 || FitRows(group.ToList()) is not { } own) return new(all, null);
            levels[group.Key] = own;
        }
        return new(all, levels);
    }

    /// <summary>
    /// Change in drive that brings a colour to its target. A colour that is too bright for the
    /// panel keeps its hue and is made as bright as it can be. With <paramref name="limitLater"/>
    /// that limit is left to the LUT, which stops at fully on by itself: slightly less bright
    /// colours share this change and would otherwise stay short too.
    /// </summary>
    private static double[] Needed(double[][] p, double[][] inverse, Row row, double[]? white, bool limitLater)
    {
        var now = row.Drive;
        var target = row.Target;
        var need = Multiply(inverse, Sub(target, row.Measured));
        double share = 1;
        var per = Multiply(inverse, target);
        for (int c = 0; c < 3; c++)
        {
            double full = now[c] + need[c];
            if (full <= 1.002 || per[c] <= 0) continue;
            share = Math.Min(share, 1 - (full - 1) / per[c]);
        }
        double most = limitLater && now.Max() < 0.95 ? 4 : 1;
        if (share < 1 && most == 1)
        {
            target = Scale(target, Math.Max(share, 0.5));
            need = Multiply(inverse, Sub(target, row.Measured));
        }
        bool fits = true;
        for (int c = 0; c < 3; c++) fits &= now[c] + need[c] >= -0.002 && now[c] + need[c] <= most + 0.002;
        if (white is null || fits) return need;

        // A channel would have to go below off: search for the change that ends closest.
        double Cost(double[] drive)
        {
            var xyz = Add(row.Measured, Multiply(p, Sub(drive, now)));
            for (int c = 0; c < 3; c++) xyz[c] = xyz[c] > 1e-6 ? xyz[c] : 1e-6;
            double e = DeltaE(xyz, target, white);
            return double.IsFinite(e) ? e : 1e9;
        }
        double[] best = [Clamp(now[0], 0, most), Clamp(now[1], 0, most), Clamp(now[2], 0, most)];
        double lowest = Cost(best);
        double[] start = [Clamp(now[0] + need[0], 0, most), Clamp(now[1] + need[1], 0, most), Clamp(now[2] + need[2], 0, most)];
        double first = Cost(start);
        if (first < lowest) (best, lowest) = (start, first);
        for (double step = 0.1; step > 0.0004; step /= 2)
        {
            bool moved = true;
            for (int turn = 0; moved && turn < 40; turn++)
            {
                moved = false;
                for (int c = 0; c < 3; c++)
                    foreach (int sign in (ReadOnlySpan<int>)[1, -1])
                    {
                        var attempt = (double[])best.Clone();
                        attempt[c] = Clamp(attempt[c] + sign * step, 0, most);
                        if (attempt[c] == best[c]) continue;
                        double e = Cost(attempt);
                        if (e < lowest - 1e-6) (best, lowest, moved) = (attempt, e, true);
                    }
            }
        }
        return Sub(best, now);
    }

    private static ushort Code(double linear, double exponent) =>
        (ushort)(Math.Pow(Clamp(linear, 0, 1), 1 / exponent) * 4095 + 0.5);

    /// <summary>
    /// Keeps greys in place on a TV that mixes the points next to grey into the greys. Around each
    /// grey lie three points with one channel a step up and three with two. The average change of
    /// each three is taken out, so every mix of them stays on the grey line.
    /// </summary>
    public static void BalanceGreyNeighbours(ushort[] lut, int n)
    {
        int d = n - 1;
        for (int k = 1; k < d; k++)
            for (int count = 1; count <= 2; count++)
            {
                var nodes = Enumerable.Range(0, 3).Select(odd =>
                {
                    var p = GreyNeighbour(k, odd, count);
                    return (At: Index(n, p[0], p[1], p[2]), P: p);
                }).ToArray();
                for (int c = 0; c < 3; c++)
                {
                    double mean = 0;
                    foreach (var (at, p) in nodes) mean += (lut[at + c] - p[c] / (double)d * 4095) / 3;
                    foreach (var (at, _) in nodes) lut[at + c] = (ushort)(Clamp(lut[at + c] - mean, 0, 4095) + 0.5);
                }
            }
    }

    /// <summary>The point beside grey <paramref name="k"/> with one or two channels a step up.</summary>
    internal static int[] GreyNeighbour(int k, int odd, int count) =>
        [.. Enumerable.Range(0, 3).Select(c => k + (c == odd == (count == 1) ? 1 : 0))];

    /// <summary>
    /// The corrected SDR cube, or null when no correction can be worked out.
    /// <paramref name="targetY"/> gives the target luminance in cd/m² of a signal triplet.
    /// </summary>
    public static ushort[]? Sdr(ushort[] lut, int n, IReadOnlyList<Row> rows, double gain, double[] white,
        double exponent, Func<double[], double> targetY, bool guard, bool thorough)
    {
        if (Fit(rows) is not { } fit) return null;
        // Counts more when every hue was measured at several levels: a dim colour then has dim
        // neighbours of its own to follow.
        double levelWeight = thorough ? 1 : 0.3;
        var points = new List<(double[] Colour, double Level, double[] PerY)>();
        foreach (var row in rows)
        {
            double y = row.Target[1], peak = row.Signal.Max();
            if (!(y > 0) || peak <= 0) continue;
            var p = fit.For(row);
            if (Inverse(p) is not { } inverse) return null;
            var need = Needed(p, inverse, row, white, false);
            points.Add(([row.Signal[0] / peak, row.Signal[1] / peak, row.Signal[2] / peak], peak,
                [gain * row.Weight * need[0] / y, gain * row.Weight * need[1] / y, gain * row.Weight * need[2] / y]));
        }
        if (points.Count < 6) return null;

        var output = (ushort[])lut.Clone();
        Parallel.For(0, n, b =>
        {
            for (int g = 0; g < n; g++)
                for (int r = 0; r < n; r++)
                {
                    if (LeaveAlone(r, g, b, guard)) continue;
                    double[] s = [r / (double)(n - 1), g / (double)(n - 1), b / (double)(n - 1)];
                    int at = Index(n, r, g, b);
                    double[] linear = Linear(lut, at, exponent);
                    double limit = 0.15 * linear.Max(), y = targetY(s), peak = s.Max();
                    double[] c = [s[0] / peak, s[1] / peak, s[2] / peak];
                    double toGrey = Square(1 - c[0]) + Square(1 - c[1]) + Square(1 - c[2]);
                    // Grey counts as a measured colour without an error, so the change fades toward it.
                    double sum = 1 / (toGrey * toGrey + 1e-8);
                    double x0 = 0, x1 = 0, x2 = 0;
                    foreach (var pt in points)
                    {
                        double q = levelWeight * Square(pt.Level - peak);
                        q += Square(pt.Colour[0] - c[0]);
                        q += Square(pt.Colour[1] - c[1]);
                        q += Square(pt.Colour[2] - c[2]);
                        double w = 1 / (q * q + 1e-8);
                        sum += w;
                        x0 += w * pt.PerY[0];
                        x1 += w * pt.PerY[1];
                        x2 += w * pt.PerY[2];
                    }
                    double[] change = [Clamp(x0 / sum * y, -limit, limit), Clamp(x1 / sum * y, -limit, limit), Clamp(x2 / sum * y, -limit, limit)];
                    for (int k = 0; k < 3; k++)
                        if (change[k] != 0) output[at + k] = Code(linear[k] + change[k], exponent);
                }
        });
        if (guard) BalanceGreyNeighbours(output, n);
        return output;
    }

    private static double Square(double v) => v * v;

    private static double[] Linear(ushort[] lut, int at, double exponent) =>
        [Math.Pow(lut[at] / 4095.0, exponent), Math.Pow(lut[at + 1] / 4095.0, exponent), Math.Pow(lut[at + 2] / 4095.0, exponent)];

    // Greys belong to the greyscale calibration. Where the TV mixes neighbours into them, the
    // points next to black stay as they are as well.
    private static bool LeaveAlone(int r, int g, int b, bool guard)
    {
        int hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
        return hi == lo || (guard && lo == 0 && hi == 1);
    }

    // ----- HDR10 -----

    /// <summary>
    /// A colour's neighbouring primary and secondary (red, yellow, green, cyan, blue, magenta),
    /// the position between them and the saturation, both in linear light.
    /// </summary>
    private readonly record struct Place(int Primary, int Secondary, double Between, double Saturation)
    {
        // Number of the in-between hue: 0 lies between red and yellow, 5 between magenta and red.
        public int InBetween => (Secondary - Primary + 6) % 6 == 1 ? Primary : Secondary;
    }

    private static readonly int[] OppositeSecondary = [3, 5, 1];

    private static Place PlaceOf(double[] light, double[][] toTarget)
    {
        var p = Multiply(toTarget, light);
        for (int c = 0; c < 3; c++) p[c] = p[c] > 0 ? p[c] : 0;
        int hi = 0, lo = 0;
        for (int c = 1; c < 3; c++)
        {
            if (p[c] > p[hi]) hi = c;
            if (p[c] <= p[lo]) lo = c;
        }
        if (p[hi] <= 0 || hi == lo) return new(0, 1, 0, 0);
        double range = p[hi] - p[lo];
        return new(hi * 2, OppositeSecondary[lo], range > 0 ? (p[3 - hi - lo] - p[lo]) / range : 0, range / p[hi]);
    }

    // The change a colour needs grows slowly while it is pale and quickly near full saturation.
    private static double SaturationScale(double s) => s <= 0 ? 0 : s >= 1 ? 1 : Math.Pow(s, 3);

    /// <summary>A curve through grey and the measured saturations of one hue that never overshoots them.</summary>
    private sealed class SaturationCurve
    {
        private readonly double[] _x;
        private readonly double[][] _y = new double[3][], _slope = new double[3][];

        private SaturationCurve(double[] x) => _x = x;

        public static SaturationCurve? Through(IEnumerable<(double At, double[] Change)> samples)
        {
            var points = samples.OrderBy(s => s.At).Prepend((At: 0d, Change: new double[3])).ToArray();
            if (points.Length < 2) return null;
            for (int i = 1; i < points.Length; i++)
                if (points[i].At - points[i - 1].At < 0.001) return null;
            var curve = new SaturationCurve([.. points.Select(p => p.At)]);
            for (int c = 0; c < 3; c++)
            {
                curve._y[c] = [.. points.Select(p => p.Change[c])];
                curve._slope[c] = Slopes(curve._x, curve._y[c]);
            }
            return curve;
        }

        private static double[] Slopes(double[] x, double[] y)
        {
            int n = x.Length;
            double[] h = new double[n - 1], d = new double[n - 1], m = new double[n];
            for (int i = 0; i < n - 1; i++)
            {
                h[i] = x[i + 1] - x[i];
                d[i] = (y[i + 1] - y[i]) / h[i];
            }
            m[0] = d[0];
            m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++)
            {
                double a = 2 * h[i] + h[i - 1], b = h[i] + 2 * h[i - 1];
                m[i] = d[i - 1] * d[i] > 0 ? (a + b) / (a / d[i - 1] + b / d[i]) : 0;
            }
            return m;
        }

        public void AddTo(double[] sum, double saturation, double share)
        {
            saturation = Math.Min(saturation, _x[^1]);
            int i = 0;
            while (i < _x.Length - 2 && saturation > _x[i + 1]) i++;
            double h = _x[i + 1] - _x[i], t = (saturation - _x[i]) / h, t2 = t * t, t3 = t * t * t;
            double w0 = 2 * t3 - 3 * t2 + 1, w1 = (t3 - 2 * t2 + t) * h, w2 = 3 * t2 - 2 * t3, w3 = (t3 - t2) * h;
            for (int c = 0; c < 3; c++)
                sum[c] += share * (w0 * _y[c][i] + w1 * _slope[c][i] + w2 * _y[c][i + 1] + w3 * _slope[c][i + 1]);
        }
    }

    private sealed record HueLevel(double Log, SaturationCurve[] Hues);
    private sealed record AccentPoint(Place Place, double At, double Log, double Saturation, double[] Change);

    /// <summary>The measured changes, readable at any hue, saturation and level.</summary>
    private sealed class HueField
    {
        public required List<HueLevel> Levels { get; init; }
        public (double Log, SaturationCurve Curve)[]?[] Between { get; } = new (double, SaturationCurve)[]?[6];
        public List<AccentPoint> Accents { get; } = [];

        private static (int I, int Next, double Part) Around(IReadOnlyList<double> logs, double log)
        {
            int i = 0;
            while (i < logs.Count - 1 && log > logs[i + 1]) i++;
            if (i == logs.Count - 1) return (i, i, 0);
            return (i, i + 1, Clamp((log - logs[i]) / (logs[i + 1] - logs[i]), 0, 1));
        }

        /// <summary>Change per unit of target luminance; <paramref name="at"/> is the place between the hues in signal steps.</summary>
        public double[] Change(Place place, double at, double saturation, double log)
        {
            var sum = new double[3];
            var (i, next, part) = Around([.. Levels.Select(l => l.Log)], log);
            foreach (var (level, share) in (ReadOnlySpan<(int, double)>)[(i, 1 - part), (next, part)])
            {
                if (share <= 0) continue;
                Levels[level].Hues[place.Primary].AddTo(sum, saturation, share * (1 - at));
                Levels[level].Hues[place.Secondary].AddTo(sum, saturation, share * at);
            }
            if (Between[place.InBetween] is { Length: > 0 } own)
            {
                // Full effect at the in-between hue, none at the main hues beside it.
                double w = at < 0.5 ? 2 * at : 2 * (1 - at);
                var (a, b, f) = Around([.. own.Select(o => o.Log)], log);
                own[a].Curve.AddTo(sum, saturation, w * (1 - f));
                if (b != a) own[b].Curve.AddTo(sum, saturation, w * f);
            }
            if (at > 0.5 && at < 1)
            {
                var near = Accents.Where(x => x.Place.Primary == place.Primary && x.Place.Secondary == place.Secondary).ToList();
                if (near.Count > 0)
                {
                    // Fades toward the measured hues on either side and toward the pale colours.
                    var first = near[0];
                    double w = at < first.At ? (at - 0.5) / (first.At - 0.5) : (1 - at) / (1 - first.At);
                    w *= Clamp((saturation / first.Saturation - 0.35) / 0.65, 0, 1);
                    var (a, b, f) = Around([.. near.Select(x => x.Log)], log);
                    for (int c = 0; c < 3; c++)
                        sum[c] += w * ((1 - f) * near[a].Change[c] + (b == a ? 0 : f * near[b].Change[c]));
                }
            }
            return sum;
        }
    }

    private static HueField? BuildField(IReadOnlyList<Row> rows, double[][] toTarget, double gain, double[] white)
    {
        if (Fit(rows) is not { } fit) return null;
        var main = new SortedDictionary<int, (double Log, List<(double, double[])>[] Hues)>();
        var between = new List<(double Log, int Level, double At, double[] Change)>[6];
        var accents = new List<(Place Place, double At, double Log, double Saturation, double[] Change)>();
        foreach (var row in rows)
        {
            double y = row.Target[1];
            if (!(y > 0)) continue;
            var place = PlaceOf(row.Light, toTarget);
            var p = fit.For(row);
            if (Inverse(p) is not { } inverse) return null;
            var need = Needed(p, inverse, row, white, true);
            double log = Math.Log(row.Peak);
            if (!main.TryGetValue(row.Level, out var level))
                main[row.Level] = level = (log, [.. Enumerable.Range(0, 6).Select(_ => new List<(double, double[])>())]);
            // A small error is mostly reading noise; correcting it would move a colour that is right.
            double error = DeltaE(row.Measured, row.Target, white);
            double weight = gain * row.Weight * (error <= 0.5 ? 0 : 1 - Square(0.5 / error));
            double[] change = [weight * need[0] / y, weight * need[1] / y, weight * need[2] / y];
            double saturation = SaturationScale(place.Saturation);
            double at = place.Between > 0 ? Math.Pow(place.Between, 1 / 2.2) : 0;
            if (row.Accent) accents.Add((place, at, log, saturation, change));
            else if (at is > 0.25 and < 0.75) (between[place.InBetween] ??= []).Add((level.Log, row.Level, saturation, change));
            else level.Hues[place.Between < 0.5 ? place.Primary : place.Secondary].Add((saturation, change));
        }
        var curves = new Dictionary<int, HueLevel>();
        foreach (var (index, level) in main)
        {
            var hues = level.Hues.Select(SaturationCurve.Through).ToArray();
            if (hues.Any(h => h is null)) return null;
            curves[index] = new(level.Log, hues!);
        }
        if (curves.Count == 0) return null;
        var field = new HueField { Levels = [.. curves.Values.OrderBy(l => l.Log)] };
        for (int h = 0; h < 6; h++)
        {
            if (between[h] is not { } samples) continue;
            var own = new List<(double, SaturationCurve)>();
            foreach (var group in samples.GroupBy(s => s.Log).OrderBy(g => g.Key))
            {
                // How far this hue is from the average of its two neighbours.
                var points = group.Select(s =>
                {
                    var near = new double[3];
                    curves[s.Level].Hues[h].AddTo(near, s.At, 0.5);
                    curves[s.Level].Hues[(h + 1) % 6].AddTo(near, s.At, 0.5);
                    return (s.At, Sub(s.Change, near));
                });
                if (SaturationCurve.Through(points) is not { } curve) return null;
                own.Add((group.Key, curve));
            }
            field.Between[h] = [.. own];
        }
        var extra = accents.OrderBy(a => a.Log)
            .Select(a => new AccentPoint(a.Place, a.At, a.Log, a.Saturation, Sub(a.Change, field.Change(a.Place, a.At, a.Saturation, a.Log))))
            .ToList();
        field.Accents.AddRange(extra);
        return field;
    }

    /// <summary>
    /// The corrected HDR10 cube, or null when no correction can be worked out. The LUT sits behind
    /// the TV's tone curve: input 1.0 is the white the TV reaches (<paramref name="whiteY"/>).
    /// <paramref name="luminance"/> is the target luminance row of the container matrix.
    /// </summary>
    public static ushort[]? Hdr(ushort[] lut, int n, IReadOnlyList<Row> rows, double[][] toTarget, double gain,
        double[] white, double exponent, double whiteY, double[] luminance, bool guard)
    {
        if (BuildField(rows, toTarget, gain, white) is not { } field) return null;
        var output = (ushort[])lut.Clone();
        var light = Enumerable.Range(0, n).Select(i => Math.Pow(i / (double)(n - 1), exponent) * whiteY).ToArray();
        Parallel.For(0, n, b =>
        {
            for (int g = 0; g < n; g++)
                for (int r = 0; r < n; r++)
                {
                    if (LeaveAlone(r, g, b, guard)) continue;
                    double[] l = [light[r], light[g], light[b]];
                    var place = PlaceOf(l, toTarget);
                    if (place.Saturation <= 0) continue;
                    // Even steps between hues are even steps in signal, not in light.
                    var change = field.Change(place, Math.Pow(place.Between, 1 / exponent), SaturationScale(place.Saturation),
                        Math.Log(light[Math.Max(r, Math.Max(g, b))]));
                    double y = luminance[0] * l[0] + luminance[1] * l[1] + luminance[2] * l[2];
                    int at = Index(n, r, g, b);
                    var linear = Linear(lut, at, exponent);
                    // A colour the panel cannot reach keeps its hue: all channels stop together
                    // when the first one is fully on.
                    double room = 1;
                    for (int k = 0; k < 3; k++)
                    {
                        change[k] *= y;
                        if (change[k] > 1e-9) room = Math.Min(room, (1 - linear[k]) / change[k]);
                    }
                    room = Math.Max(room, 0);
                    for (int k = 0; k < 3; k++) output[at + k] = Code(linear[k] + room * change[k], exponent);
                }
        });
        if (guard) BalanceGreyNeighbours(output, n);
        return output;
    }
}
