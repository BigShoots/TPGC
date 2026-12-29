namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>One grey the Shadow Fix reads.</summary>
public sealed record LgShadowStep(double Ire, int Code, int InputMax, bool Limited, string Name);

/// <summary>What the Shadow Fix needs from the TV and the meter.</summary>
public interface ILgShadowFixDevice
{
    /// <summary>
    /// Commits a 3072-value DPG with calibration mode off afterwards (start, DPG, end on one
    /// connection), so the panel measures in its normal PQ processing. Bound is true only when
    /// the TV confirmed the start and the end.
    /// </summary>
    Task<(bool Bound, string Message)> BindAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken);

    /// <summary>Reads the luminance of a grey in cd/m²: null when the read failed, 0 for a confirmed zero.</summary>
    Task<double?> ReadAsync(LgShadowStep step, CancellationToken cancellationToken);
}

/// <summary>Settings of the Tone Mapping Shadow Fix (the WebUI defaults).</summary>
public sealed record LgShadowFixOptions
{
    /// <summary>The committed HDR DPG the correction starts from.</summary>
    public required IReadOnlyList<int> BaseDpg { get; init; }

    /// <summary>The calibrated peak in cd/m² (the tone-map peak).</summary>
    public required double Peak { get; init; }

    /// <summary>1023 for 10-bit patches, 255 for 8-bit.</summary>
    public int InputMax { get; init; } = 1023;

    public bool Limited { get; init; } = true;

    public double Tolerance { get; init; } = 0.05;
    public int MaxPasses { get; init; } = 6;
    public double Gain { get; init; } = 150;
    public double TargetLift { get; init; } = 1.0;
    public bool ZoneProbe { get; init; } = true;

    /// <summary>The 5 % seed in counts (0: none).</summary>
    public double SeedCounts { get; init; }

    public bool UseMeasuredToneCurve { get; init; }

    /// <summary>
    /// Dolby Vision: only the measured tone curve is used. The zone probe is made for the HDR10 tone
    /// mapping, so when the tone curve cannot be used the calibrated curve is kept as it is.
    /// </summary>
    public bool ToneOnly { get; init; }
    public bool TrimEnable { get; init; } = true;
    public double TrimTolerance { get; init; } = 0.01;
    public int TrimMaxPasses { get; init; } = 2;
    public IReadOnlyList<double> TrimAnchors { get; init; } = [20, 25, 30, 35, 40, 45, 50, 55, 60, 65];

    /// <summary>The mastering peak of the signal (conf max_luma), which sets the roll-off ceiling.</summary>
    public double MaxLuma { get; init; } = 1000;

    /// <summary>The wait after every bind before reading.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(3500);
}

/// <summary>Live state of a Shadow Fix run, for the panel of per-grey cells.</summary>
public sealed record LgShadowFixProgress
{
    /// <summary>prepare, probe, correct, trim, finish or done.</summary>
    public string Stage { get; init; } = "prepare";
    public string Message { get; init; } = "";
    public int Pass { get; init; }
    public int MaxPasses { get; init; }
    public int StepsTotal { get; init; } = 3;
    public int ProbeStep { get; init; }
    public int ProbeSteps { get; init; }
    public double Tolerance { get; init; }
    public double TargetLift { get; init; } = 1;
    public IReadOnlyList<double> Anchors { get; init; } = [];

    /// <summary>The lift of each grey read so far, by pass, then by IRE.</summary>
    public IReadOnlyDictionary<int, IReadOnlyDictionary<double, double>> Lifts { get; init; } = new Dictionary<int, IReadOnlyDictionary<double, double>>();

    /// <summary>The greys whose sampling zone the probe found.</summary>
    public IReadOnlyList<double> Resolved { get; init; } = [];
}

/// <summary>The mid-tone trim outcome.</summary>
public sealed record LgShadowTrimInfo(string Status, int Passes, double WorstBefore, double WorstAfter, string Note, IReadOnlyList<double> Anchors);

/// <summary>The outcome of a Shadow Fix run.</summary>
public sealed record LgShadowFixResult
{
    /// <summary>The curve to commit: the corrected (and trimmed) DPG, or the base when nothing improved.</summary>
    public required int[] Corrected { get; init; }

    /// <summary>skipped, self_gated, converged, best_effort, reverted or error.</summary>
    public required string Status { get; init; }
    public int Passes { get; init; }
    public double? LiftBefore { get; init; }
    public double? LiftAfter { get; init; }
    public int MCounts { get; init; }
    public double? BaselineWorst { get; init; }
    public double? BestWorst { get; init; }
    public bool WithinTolerance { get; init; }
    public string Note { get; init; } = "";
    public string ZoneProbe { get; init; } = "";
    public LgShadowTrimInfo? Trim { get; init; }
    public required string Summary { get; init; }

    /// <summary>True when the curve differs from the base.</summary>
    public bool ToneApplied { get; init; }
    public bool Changed { get; init; }
}

/// <summary>
/// The LG Tone Mapping Shadow Fix (HDR10, post-cal): binds the committed DPG, finds which DPG
/// indices the 5-30 % greys sample on this panel, pulls those zones down until the measured
/// greys land on the PQ target, then trims the 20-65 % greys below the roll-off. Port of the
/// PGenerator+ HDR20 post-cal shadow stage.
/// </summary>
public sealed class LgShadowFix(LgShadowFixOptions options, ILgShadowFixDevice device)
{
    public const int Length = LgDpgCurve.Length;
    private const double ProbeDrop = 0.88;
    private const int ShelfDepth = 300;
    private const int MoveCap = 60;

    public static readonly double[] AnchorIres = [5, 10, 15, 20, 25, 30];

    private static readonly Dictionary<double, double> ZoneScale = new()
    {
        [5] = 0.505, [10] = 0.50, [15] = 0.36, [20] = 0.41, [25] = 0.41, [30] = 0.41,
    };

    public IProgress<LgShadowFixProgress>? Progress { get; init; }

    /// <summary>Gets a line for each pass and for a fall back to the zone probe.</summary>
    public Action<string>? Log { get; init; }

    private LgShadowFixProgress _progress = new();

    private static int PerlInt(double x) => (int)Math.Floor(x + 0.5);

    /// <summary>The patch code of a grey (10-bit 64-940 Limited, or Full).</summary>
    public static int Code(double ire, int inputMax, bool limited) => inputMax >= 1023
        ? (limited ? PerlInt(64 + ire / 100 * 876) : PerlInt(ire / 100 * inputMax))
        : (limited ? PerlInt(16 + ire / 100 * 219) : PerlInt(ire / 100 * inputMax));

    /// <summary>The step of a grey.</summary>
    public static LgShadowStep Step(double ire, int inputMax, bool limited, string name) =>
        new(ire, Code(ire, inputMax, limited), inputMax, limited, name);

    /// <summary>The PQ luminance of a grey's code, clipped at the calibrated peak.</summary>
    public static double Target(LgShadowStep step, double peak)
    {
        int im = step.InputMax > 0 ? step.InputMax : 1023;
        double ds = (im + 1) / 256.0;
        double black = step.Limited ? 16 * ds : 0;
        double span = step.Limited ? 219 * ds : 1023;
        double frac = step.Limited ? (step.Code - black) / span : step.Code / (double)im;
        frac = Math.Clamp(frac, 0, 1);
        double nits = PqDecode(frac) * 10000;
        if (peak <= 0) peak = 10000;
        return Math.Min(nits, peak);
    }

    // In calibration mode a Dolby Vision grey follows gamma 2.2 of the peak instead of PQ.
    private static double CalibrationModeLight(LgShadowStep step, double peak) => peak * Math.Pow(step.Ire / 100, 2.2);

    /// <summary>True when a grey is at least three times brighter in calibration mode, so one reading tells which it is.</summary>
    public static bool TellsCalibrationMode(LgShadowStep step, double peak) =>
        Target(step, peak) is > 0 and var normal && CalibrationModeLight(step, peak) >= 3 * normal;

    /// <summary>True when a Dolby Vision grey reads as it does outside calibration mode. A dark or failed reading proves nothing.</summary>
    public static bool LeftCalibrationMode(LgShadowStep step, double peak, double? measured)
    {
        if (!TellsCalibrationMode(step, peak) || measured is not { } y || !double.IsFinite(y)) return false;
        double normal = Target(step, peak);
        return y > 0.25 * normal && y * y < normal * CalibrationModeLight(step, peak);
    }

    /// <summary>Normalised PQ EOTF (0..1).</summary>
    public static double PqDecode(double s)
    {
        const double m1 = 2610.0 / 16384, m2 = 2523.0 / 32, c1 = 3424.0 / 4096, c2 = 2413.0 / 128, c3 = 2392.0 / 128;
        if (s <= 0) return 0;
        double p = Math.Pow(s, 1 / m2);
        double d = c2 - c3 * p;
        if (d <= 0) return 0;
        double l = Math.Pow(Math.Max(0, (p - c1) / d), 1 / m1);
        return Math.Clamp(l, 0, 1);
    }

    /// <summary>The prior DPG index of each shadow anchor: [26, 51, 55, 84, 105, 126].</summary>
    public static int[] PriorIndices() => AnchorIres.Select(ire => PerlInt(ire / 100 * 1023 * (ZoneScale.TryGetValue(ire, out var s) ? s : 0.5))).ToArray();

    /// <summary>Per channel: black at 0, no negatives, non-decreasing.</summary>
    public static int[] MonotoneClamp(IReadOnlyList<int> dpg)
    {
        var v = dpg.ToArray();
        for (int ch = 0; ch < 3; ch++)
        {
            int o = ch * 1024;
            v[o] = 0;
            for (int k = 1; k < 1024; k++) v[o + k] = Math.Max(Math.Max(v[o + k], 0), v[o + k - 1]);
        }
        return v;
    }

    /// <summary>Subtracts a count curve from all three channels in proportion to each channel's share of the local mean.</summary>
    private static int[] Subtract(IReadOnlyList<int> b, Func<int, double> countAt)
    {
        var o = b.ToArray();
        for (int k = 1; k < 1024; k++)
        {
            double ck = Math.Max(0, countAt(k));
            if (ck == 0) continue;
            double mean = (b[k] + b[1024 + k] + b[2048 + k]) / 3.0;
            for (int ch = 0; ch < 3; ch++)
            {
                int bv = b[ch * 1024 + k];
                int sub = mean > 0 ? PerlInt(ck * bv / mean) : PerlInt(ck);
                o[ch * 1024 + k] = Math.Max(0, bv - sub);
            }
        }
        o[0] = o[1024] = o[2048] = 0;
        return o;
    }

    /// <summary>The deep prefix shelf: 300 counts off indices 1..X (ramped over the first 14), or null below 14.</summary>
    public static int[]? PrefixShelf(IReadOnlyList<int> b, int x)
    {
        if (x < 14) return null;
        int top = Math.Min(x, 1023);
        return Subtract(b, k => k > top ? 0 : k < 14 ? ShelfDepth * k / 14.0 : ShelfDepth);
    }

    /// <summary>The correction profile: a ramp from black, a plateau to the first anchor, linear between anchors and a 51-index ramp-out.</summary>
    public static int[] ApplyProfile(IReadOnlyList<int> b, IReadOnlyList<(int Index, double Count)> anchors)
    {
        var a = anchors.Select(p => (p.Index, Count: Math.Max(0, p.Count))).OrderBy(p => p.Index).ToList();
        if (a.Count == 0) return b.ToArray();
        int first = a[0].Index, last = a[^1].Index;
        double cFirst = a[0].Count, cLast = a[^1].Count;
        int rampEnd = last + 51;
        int lead = Math.Min(14, first);
        double CountAt(int k)
        {
            if (k <= 0 || k > rampEnd) return 0;
            if (k < lead) return cFirst * k / lead;
            if (k <= first) return cFirst;
            if (k > last) return cLast * (rampEnd - k) / (rampEnd - last);
            for (int i = 0; i + 1 < a.Count; i++)
            {
                var (ia, ca) = a[i];
                var (ib, cb) = a[i + 1];
                if (ia <= k && k <= ib) return ib == ia ? ca : ca + (cb - ca) * (k - ia) / (ib - ia);
            }
            return 0;
        }
        return Subtract(b, CountAt);
    }

    /// <summary>The DPG index a grey of luminance y is sampled at, if the curve follows peak·(i/1023)^2.2.</summary>
    public static double TrimIndex(double y, double peak) => peak > 0 && y > 0 ? 1023 * Math.Min(1, Math.Pow(y / peak, 1 / 2.2)) : 0;

    /// <summary>The next sampling index for a mid-tone grey, moved at most 6 % from its start.</summary>
    public static double TrimNextIndex(double j, double uPrev, double yFirst, double yPrev, double target, double limit = 0.06)
    {
        if (!(j > 0) || !(uPrev > 0) || !(yPrev > 0) || !(target > 0)) return j;
        double g = 2.2;
        if (yFirst > 0 && Math.Abs(Math.Log(uPrev / j)) > 0.004)
        {
            double est = Math.Log(yPrev / yFirst) / Math.Log(uPrev / j);
            if (est >= 1.2 && est <= 4.0) g = est;
        }
        double u = uPrev * Math.Pow(target / yPrev, 1 / g);
        return Math.Clamp(u, j * (1 - limit), j * (1 + limit));
    }

    /// <summary>Resamples all three channels through one index map built from (j, u) nodes.</summary>
    public static int[] TrimWarp(IReadOnlyList<int> dpg, IReadOnlyList<(double J, double U)> nodes, bool scaleBelow = false)
    {
        var kept = nodes.Where(n => n.J > 1 && n.J < 1022 && n.U > 1 && n.U < 1022).OrderBy(n => n.J).ToList();
        if (kept.Count == 0) return dpg.ToArray();
        double lo = scaleBelow ? 0 : Math.Floor(0.75 * kept[0].J);
        var map = new List<(double J, double U)> { (lo, lo) };
        foreach (var n in kept)
            if (n.J >= map[^1].J + 2 && n.U > map[^1].U) map.Add(n);
        map.Add((1023, 1023));
        var o = new int[Length];
        for (int k = 0; k < 1024; k++)
        {
            double w;
            if (k <= lo || k == 1023)
            {
                w = k;
            }
            else
            {
                w = k;
                for (int i = 0; i + 1 < map.Count; i++)
                {
                    if (map[i].J <= k && k <= map[i + 1].J)
                    {
                        var (ja, ua) = map[i];
                        var (jb, ub) = map[i + 1];
                        w = jb == ja ? ua : ua + (ub - ua) * (k - ja) / (jb - ja);
                        break;
                    }
                }
            }
            w = Math.Clamp(w, 0, 1023);
            int i0 = (int)Math.Floor(w);
            int i1 = Math.Min(i0 + 1, 1023);
            double f = w - i0;
            for (int ch = 0; ch < 3; ch++)
            {
                int b = ch * 1024;
                o[b + k] = PerlInt(dpg[b + i0] + (dpg[b + i1] - dpg[b + i0]) * f);
            }
        }
        o[0] = o[1024] = o[2048] = 0;
        return o;
    }

    /// <summary>The roll-off ceiling the trim stays under: the peak, or 70/60/50 % of it by mastering level.</summary>
    public static double Ceiling(double peak, double maxLuma)
    {
        if (peak <= 0) return 0;
        if (maxLuma <= peak) return peak;
        return peak * (maxLuma <= 1000 ? 0.70 : maxLuma <= 4000 ? 0.60 : 0.50);
    }

    private static double? UpperMedian(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? null : sorted[sorted.Count / 2];
    }

    private void Publish(Func<LgShadowFixProgress, LgShadowFixProgress> change)
    {
        _progress = change(_progress);
        Progress?.Report(_progress);
    }

    /// <summary>
    /// The next curve index for a grey sampled at <paramref name="j"/>. Its own response, measured
    /// from the reads so far, is trusted more the further the curve has moved.
    /// </summary>
    public static double ToneNextIndex(double ire, double j, double uPrev, double yFirst, double yPrev, double target)
    {
        double g = ire <= 7 ? 3.0 : 2.5;
        double moved = Math.Log(uPrev / j);
        if (Math.Abs(moved) > 0.002 && yFirst > 0 && yPrev > 0)
        {
            double own = Math.Clamp(Math.Log(yPrev / yFirst) / moved, 1.5, 5);
            g += (own - g) * Math.Min(1, Math.Abs(moved) / (ire <= 7 ? 0.04 : 0.02));
        }
        double limit = ire <= 30 ? 0.20 : 0.08;
        return Math.Clamp(uPrev * Math.Pow(target / yPrev, 1 / g), j * (1 - limit), j * (1 + limit));
    }

    /// <summary>How far off its target a grey may be, as a fraction: wider near black.</summary>
    public static double ToneTolerance(double ire, double tolerance) =>
        (tolerance > 0 ? tolerance : 0.01) * (ire <= 7 ? 3 : ire <= 12 ? 2 : ire <= 17 ? 1.5 : 1);

    private sealed class ToneGrey(LgShadowStep step, double target, double tolerance)
    {
        public readonly LgShadowStep Step = step;
        public readonly double Target = target, Tolerance = tolerance;
        public double First, Last, At, U, Error, BestU, BestError;
        public bool Read, Moved;
    }

    // The tone mapping fix of PGenerator+ (hdr20_postcal_run_tone_fix), step by step: a calibrated HDR
    // grey locates its own sample on the 2.2 curve, so no zone probe is needed. Null when it cannot be
    // used on this panel; the zone probe then takes over.
    private async Task<LgShadowFixResult?> ToneAsync(CancellationToken ct)
    {
        const int maxPasses = 4;
        double lift = options.TargetLift > 0 ? options.TargetLift : 1;
        double ceiling = Ceiling(options.Peak, options.MaxLuma);
        var greys = Enumerable.Range(1, 13)
            .Select(i => Step(i * 5, options.InputMax, options.Limited, $"HDR {i * 5}% grey"))
            .Where(s => Target(s, options.Peak) is > 0 and var nits && nits <= 0.95 * ceiling)
            .Select(s => new ToneGrey(s, Target(s, options.Peak) * lift, ToneTolerance(s.Ire, options.TrimTolerance)))
            .ToList();
        if (greys.Count == 0) return null;
        static int[] Smooth(int[] curve) => MonotoneClamp(LgDpgCurve.SmoothLowEnd(curve).Dpg);
        var start = Smooth(options.BaseDpg.ToArray());
        var levels = greys.Select(g => g.Step.Ire).ToArray();
        var lifts = new Dictionary<int, IReadOnlyDictionary<double, double>>();

        async Task<bool> LoadAsync(int[] curve)
        {
            var (bound, message) = await device.BindAsync(curve, ct).ConfigureAwait(false);
            if (!bound)
            {
                Log?.Invoke($"shadow fix: the TV did not confirm the curve ({message})");
                return false;
            }
            await Settle(ct).ConfigureAwait(false);
            return true;
        }

        // Reads greys; one that fails keeps what it had. The key of the lifts is the pass, 1 for the start.
        async Task<List<ToneGrey>> ReadAsync(IEnumerable<ToneGrey> todo, int pass)
        {
            var done = new List<ToneGrey>();
            var row = new Dictionary<double, double>();
            Show();
            void Show() => Progress?.Report(new() { Stage = "tone", Pass = pass, MaxPasses = maxPasses + 1, Anchors = levels,
                Tolerance = options.TrimTolerance, TargetLift = lift, Lifts = new Dictionary<int, IReadOnlyDictionary<double, double>>(lifts) });
            foreach (var g in todo)
            {
                ct.ThrowIfCancellationRequested();
                var y = await device.ReadAsync(g.Step, ct).ConfigureAwait(false);
                if (y is not > 0 || !double.IsFinite(y.Value))
                {
                    Log?.Invoke($"shadow fix: {g.Step.Ire}% read failed in pass {pass - 1}");
                    continue;
                }
                g.Last = y.Value;
                g.Error = Math.Abs(g.Last / g.Target - 1);
                done.Add(g);
                row[g.Step.Ire] = g.Last / g.Target * lift;
                lifts[pass] = new Dictionary<double, double>(row);
                Show();
            }
            Log?.Invoke($"shadow fix pass {pass - 1}: " + string.Join(" ", row.Select(r => FormattableString.Invariant($"{r.Key}%={r.Value:F3}"))));
            return done;
        }

        if (!await LoadAsync(start).ConfigureAwait(false)) return null;
        foreach (var g in await ReadAsync(greys, 1).ConfigureAwait(false))
        {
            g.Read = true;
            g.First = g.Last;
            g.At = g.U = g.BestU = TrimIndex(g.First, options.Peak);
            g.BestError = g.Error;
        }
        var ok = greys.Where(g => g.Read).ToList();
        if (ok.Count < 0.75 * greys.Count)
        {
            Log?.Invoke("shadow fix: too many greys could not be read, probing the zones instead");
            return null;
        }
        double before = ok.Max(g => g.Error);
        int[] Curve(Func<ToneGrey, double> to) => Smooth(TrimWarp(start, ok.Select(g => (g.At, to(g))).ToArray(), true));
        // A grey this far off is not a matter of the curve.
        var fixable = ok.Where(g => g.BestError <= (g.Step.Ire <= 30 ? 0.60 : 0.20)).ToList();
        int passes = 0;
        for (int pass = 1; pass <= maxPasses; pass++)
        {
            var todo = fixable.Where(g => g.Error > g.Tolerance).ToList();
            if (todo.Count == 0) break;
            // Greys inside their tolerance, but by less than half of it, move along once without another read.
            var nudge = pass == 1 ? fixable.Where(g => g.Error > g.Tolerance / 2 && g.Error <= g.Tolerance).ToList() : [];
            foreach (var g in todo.Concat(nudge)) g.U = ToneNextIndex(g.Step.Ire, g.At, g.U, g.First, g.Last, g.Target);
            foreach (var g in nudge) g.BestU = g.U;
            // A dark grey beside one that moves far is carried along by the curve, so it is read again.
            var beside = new List<ToneGrey>();
            for (int i = 0; pass == 1 && i < ok.Count; i++)
            {
                if (todo.Contains(ok[i]) || ok[i].Step.Ire > 30) continue;
                if (new[] { i - 1, i + 1 }.Any(n => n >= 0 && n < ok.Count && Math.Abs(ok[n].U / ok[n].At - 1) > 0.02)) beside.Add(ok[i]);
            }
            if (!await LoadAsync(Curve(g => g.U)).ConfigureAwait(false)) break;
            passes = pass;
            var stuck = new List<ToneGrey>();
            foreach (var g in await ReadAsync(todo.Concat(beside).OrderBy(g => g.Step.Ire), pass + 1).ConfigureAwait(false))
            {
                if (g.Error < g.BestError || beside.Contains(g)) (g.BestError, g.BestU) = (g.Error, g.U);
                if (g.Moved) continue;
                g.Moved = true;
                double expected = 2.2 * Math.Log(g.U / g.At);
                if (Math.Abs(expected) > 3 * g.Tolerance && Math.Log(g.Last / g.First) / expected < 0.25) stuck.Add(g);
            }
            if (stuck.Count > 0)
            {
                Log?.Invoke($"shadow fix: {string.Join("/", stuck.Select(g => g.Step.Ire))}% did not follow the curve, probing the zones instead");
                return null;
            }
        }
        double after = ok.Max(g => g.BestError);
        bool changed = ok.Any(g => Math.Abs(g.BestU - g.At) > 1e-6);
        bool good = ok.All(g => g.BestError <= g.Tolerance);
        return new() { Corrected = changed ? Curve(g => g.BestU) : start, ToneApplied = true, Changed = changed,
            Status = good ? "converged" : "best_effort", WithinTolerance = good, BaselineWorst = before, BestWorst = after,
            Passes = passes + 1, Summary = $"HDR tone mapping · worst measured error {before:P1} → {after:P1}." };
    }

    private async Task Settle(CancellationToken ct)
    {
        if (options.Settle > TimeSpan.Zero) await Task.Delay(options.Settle, ct).ConfigureAwait(false);
    }

    /// <summary>Runs the probe, the correction passes and the mid-tone trim. Cancellation throws.</summary>
    public async Task<LgShadowFixResult> RunAsync(CancellationToken ct)
    {
        if (options.BaseDpg.Count != Length) throw new ArgumentException("The Shadow Fix needs the 3072-value committed DPG.");
        if (options.UseMeasuredToneCurve && await ToneAsync(ct).ConfigureAwait(false) is { } tone) return tone;
        if (options.ToneOnly)
            return new() { Corrected = options.BaseDpg.ToArray(), Status = "reverted", Summary = "The greys did not follow the curve, so the calibrated curve was kept." };
        var baseDpg = options.BaseDpg.ToArray();
        double peak = options.Peak;
        double tol = options.Tolerance > 0 ? options.Tolerance : 0.05;
        int maxPasses = options.MaxPasses >= 1 ? options.MaxPasses : 6;
        double tl = Math.Clamp(options.TargetLift > 0 ? options.TargetLift : 1.0, 0.90, 1.10);
        int n = AnchorIres.Length;
        var steps = AnchorIres.Select(ire => Step(ire, options.InputMax, options.Limited, $"HDR post-cal shadow {ire:0}% grey")).ToArray();
        var targets = steps.Select(s => Target(s, peak)).ToArray();
        var idx = PriorIndices();
        var note = "";
        string zoneProbe = "";

        _progress = new LgShadowFixProgress
        {
            Stage = "prepare",
            Message = "Binding the committed DPG (calibration mode off) and reading the shadow greys",
            Anchors = AnchorIres,
            Tolerance = tol,
            TargetLift = tl,
            MaxPasses = maxPasses,
            StepsTotal = options.TrimEnable ? 3 : 2,
        };
        Progress?.Report(_progress);

        var (bound, bindMessage) = await device.BindAsync(MonotoneClamp(baseDpg), ct).ConfigureAwait(false);
        if (!bound)
        {
            return new LgShadowFixResult
            {
                Corrected = baseDpg,
                Status = "skipped",
                Note = $"baseline bind not real ({bindMessage}); correction skipped",
                Summary = "The TV did not accept the shadow-band bind, so the tone curve was left as it was.",
            };
        }

        // Zone probe: which DPG indices each shadow grey samples on this panel.
        if (options.ZoneProbe)
        {
            (idx, zoneProbe, note) = await ProbeZonesAsync(baseDpg, steps, idx, note, ct).ConfigureAwait(false);
        }

        // Correction passes.
        var counts = new double[n];
        var prevCounts = new double?[n];
        var prevLift = new double?[n];
        var dead = new bool[n];
        var firstCounts = new double[n];
        var anchorBestCounts = new double?[n];
        var anchorBestErr = Enumerable.Repeat(double.MaxValue, n).ToArray();
        var hold = new bool[n];
        var holdCounts = new double[n];
        var holdLift = new double[n];
        var confirmStreak = new int[n];
        double bestWorst = 1e9, baselineWorst = 1e9;
        var bestCounts = new double[n];
        bool improved = false;
        double? bestFirstLift = null, liftBefore = null, liftAfter = null;
        double?[] baselineLifts = new double?[n];
        int[]? lastPassDpg = null;
        var lastPassY = new Dictionary<double, double>();
        string status = "";
        int passes = 0;
        bool withinTolerance = false;
        int mCounts = 0;
        var allLifts = new Dictionary<int, IReadOnlyDictionary<double, double>>();

        for (int pass = 1; pass <= maxPasses; pass++)
        {
            ct.ThrowIfCancellationRequested();
            var anchorList = Enumerable.Range(0, n).Select(i => (idx[i], counts[i])).ToList();
            var candidate = MonotoneClamp(ApplyProfile(baseDpg, anchorList));
            int p = pass;
            Publish(s => s with { Stage = "correct", Pass = p, Message = $"Re-committing the DPG before reading the shadow greys (pass {p})" });
            var (ok, msg) = await device.BindAsync(candidate, ct).ConfigureAwait(false);
            if (!ok)
            {
                note += $" pass {pass}: bind not real ({msg}); ";
                break;
            }
            await Settle(ct).ConfigureAwait(false);
            var lifts = new double[n];
            var ys = new double[n];
            double worst = 0;
            bool readFailed = false;
            var passLifts = new Dictionary<double, double>();
            for (int ai = 0; ai < n; ai++)
            {
                ct.ThrowIfCancellationRequested();
                var y = await device.ReadAsync(steps[ai], ct).ConfigureAwait(false);
                if (y is null)
                {
                    note += $" pass {pass} anchor {AnchorIres[ai]:0}%: read failed; ";
                    readFailed = true;
                    break;
                }
                double lift = targets[ai] > 0 ? y.Value / targets[ai] : 0;
                lifts[ai] = lift;
                ys[ai] = y.Value;
                worst = Math.Max(worst, Math.Abs(lift - tl));
                passLifts[AnchorIres[ai]] = Math.Round(lift, 4);
                allLifts[pass] = new Dictionary<double, double>(passLifts);
                Publish(s => s with { Lifts = new Dictionary<int, IReadOnlyDictionary<double, double>>(allLifts) });
            }
            if (readFailed) break;
            passes = pass;
            lastPassDpg = candidate;
            lastPassY = Enumerable.Range(0, n).ToDictionary(i => AnchorIres[i], i => ys[i]);
            for (int ai = 0; ai < n; ai++)
            {
                double e = Math.Abs(lifts[ai] - tl);
                if (e < anchorBestErr[ai])
                {
                    anchorBestErr[ai] = e;
                    anchorBestCounts[ai] = counts[ai];
                }
            }
            if (pass == 1)
            {
                baselineWorst = worst;
                liftBefore = lifts[0];
                for (int ai = 0; ai < n; ai++) baselineLifts[ai] = lifts[ai];
                Array.Copy(counts, firstCounts, n);
                if (worst <= tol)
                {
                    status = "self_gated";
                    liftAfter = lifts[0];
                    mCounts = 0;
                    bestWorst = worst;
                    withinTolerance = true;
                    note += " baseline already within tol on all anchors; no correction needed.";
                    break;
                }
            }
            if (worst < bestWorst)
            {
                bestWorst = worst;
                Array.Copy(counts, bestCounts, n);
                improved = true;
                bestFirstLift = lifts[0];
            }
            if (worst <= tol)
            {
                status = "converged";
                break;
            }

            // Slopes: the secant of each grey, their median and the cumulative slope from pass 1.
            var slopeFor = new double?[n];
            var cumSlope = new double?[n];
            for (int ai = 0; ai < n; ai++)
            {
                if (prevCounts[ai] is { } pc && prevLift[ai] is { } pl)
                {
                    double dc = counts[ai] - pc;
                    if (Math.Abs(dc) >= 1)
                    {
                        double s = (lifts[ai] - pl) / dc;
                        if (s < -0.0002) slopeFor[ai] = s;
                    }
                }
                if (baselineLifts[ai] is { } bl)
                {
                    double dc = counts[ai] - firstCounts[ai];
                    if (Math.Abs(dc) >= 1)
                    {
                        double s = (lifts[ai] - bl) / dc;
                        if (s < -0.0002) cumSlope[ai] = s;
                    }
                }
            }
            var median = UpperMedian(slopeFor.Where(s => s is not null).Select(s => s!.Value));
            bool anyMoved = false;
            for (int ai = 0; ai < n; ai++)
            {
                double lift = lifts[ai];
                double before = counts[ai];
                if (dead[ai])
                {
                    prevCounts[ai] = counts[ai];
                    prevLift[ai] = lift;
                    continue;
                }
                double? slope = null;
                string src;
                if (hold[ai])
                {
                    hold[ai] = false;
                    double dc = counts[ai] - holdCounts[ai];
                    double confirm = Math.Abs(dc) >= 1 ? (lift - holdLift[ai]) / dc : 0;
                    var peer = UpperMedian(Enumerable.Range(0, n).Where(j => j != ai && cumSlope[j] is not null).Select(j => cumSlope[j]!.Value));
                    if (confirm > -0.0002)
                    {
                        dead[ai] = true;
                        prevCounts[ai] = counts[ai];
                        prevLift[ai] = lift;
                        counts[ai] = anchorBestCounts[ai] ?? counts[ai];
                        if (Math.Abs(counts[ai] - before) >= 1) anyMoved = true;
                        continue;
                    }
                    bool weak = peer is { } pm && Math.Abs(confirm) < 0.5 * Math.Abs(pm);
                    if (confirmStreak[ai] >= 2)
                    {
                        if (median is { } m)
                        {
                            slope = m;
                            src = "median";
                        }
                        else
                        {
                            prevCounts[ai] = counts[ai];
                            prevLift[ai] = lift;
                            continue;
                        }
                    }
                    else if (weak && median is { } m2)
                    {
                        slope = m2;
                        src = "median";
                    }
                    else
                    {
                        slope = confirm;
                        src = "confirmed";
                        confirmStreak[ai]++;
                    }
                }
                else if (slopeFor[ai] is { } own)
                {
                    slope = own;
                    src = "secant";
                    if (median is { } m && Math.Abs(own) < 0.5 * Math.Abs(m))
                    {
                        slope = m;
                        src = "median";
                    }
                }
                else if (prevCounts[ai] is { } pc && Math.Abs(counts[ai] - pc) >= 25)
                {
                    hold[ai] = true;
                    holdCounts[ai] = pc;
                    holdLift[ai] = prevLift[ai] ?? lift;
                    prevCounts[ai] = counts[ai];
                    prevLift[ai] = lift;
                    continue;
                }
                else if (median is { } m)
                {
                    slope = m;
                    src = "median";
                }
                else
                {
                    src = "gain";
                }
                if (src != "confirmed") confirmStreak[ai] = 0;
                double next;
                if (slope is { } sl)
                {
                    next = counts[ai] + (tl - lift) / sl;
                    next = Math.Clamp(next, counts[ai] - MoveCap, counts[ai] + MoveCap);
                }
                else if (pass == 1 && ai == 0 && options.SeedCounts > 0 && lift > tl)
                {
                    next = Math.Min(options.SeedCounts, counts[ai] + options.Gain * (lift - tl) + MoveCap);
                }
                else
                {
                    next = counts[ai] + options.Gain * (lift - tl);
                }
                next = Math.Max(next, 0);
                prevCounts[ai] = counts[ai];
                prevLift[ai] = lift;
                counts[ai] = next;
                if (Math.Abs(next - before) >= 1) anyMoved = true;
            }
            if (!anyMoved && !hold.Any(h => h))
            {
                note += $" early exit after pass {pass}: no anchor counts changed; ";
                break;
            }
        }

        // Finalise: keep the best pass, or the base when no pass beat the baseline.
        int[] corrected;
        if (status == "self_gated")
        {
            corrected = baseDpg;
        }
        else
        {
            mCounts = PerlInt(bestCounts[0]);
            liftAfter = bestFirstLift ?? liftBefore;
            withinTolerance = bestWorst <= tol;
            if (!improved || bestWorst >= baselineWorst)
            {
                if (status != "converged") status = "reverted";
                note += string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $" best pass worst ({(bestWorst < 1e8 ? bestWorst : double.NaN):0.####}) did not improve on baseline ({(baselineWorst < 1e8 ? baselineWorst : double.NaN):0.####}); corrected=base DPG.");
                corrected = baseDpg;
            }
            else
            {
                corrected = MonotoneClamp(ApplyProfile(baseDpg, Enumerable.Range(0, n).Select(i => (idx[i], bestCounts[i])).ToList()));
                status = bestWorst <= tol ? "converged" : "best_effort";
                note += status == "converged"
                    ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $" converged within tolerance (worst {bestWorst:0.####}, tolerance {tol:0.####}, baseline {baselineWorst:0.####}).")
                    : string.Create(System.Globalization.CultureInfo.InvariantCulture, $" best effort improved the worst anchor to {bestWorst:0.####} from {baselineWorst:0.####}, but did not meet the {tol:0.####} tolerance.");
            }
        }

        // Mid-tone trim.
        LgShadowTrimInfo? trim = null;
        if (passes >= 1 && !note.Contains("bind not real", StringComparison.Ordinal) && !note.Contains("read failed", StringComparison.Ordinal))
        {
            var (trimmed, info) = await TrimAsync(corrected, lastPassDpg, lastPassY, tl, ct).ConfigureAwait(false);
            trim = info;
            if (info.Status is "converged" or "best_effort")
            {
                corrected = trimmed;
                note += string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $" mid-tone trim: worst {info.WorstBefore:0.####} -> {info.WorstAfter:0.####} over {string.Join("/", info.Anchors.Select(a => a.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))}%.");
            }
        }

        Publish(s => s with { Stage = "finish", Message = "Saving the corrected tone curve to the TV" });
        return new LgShadowFixResult
        {
            Corrected = corrected,
            Status = status.Length > 0 ? status : "reverted",
            Passes = passes,
            LiftBefore = liftBefore,
            LiftAfter = liftAfter,
            MCounts = mCounts,
            BaselineWorst = baselineWorst < 1e8 ? baselineWorst : null,
            BestWorst = bestWorst < 1e8 ? bestWorst : null,
            WithinTolerance = withinTolerance,
            Note = note.Trim(),
            ZoneProbe = zoneProbe,
            Trim = trim,
            Summary = Summary(status.Length > 0 ? status : "reverted", bestWorst < 1e8 ? bestWorst : null, trim),
            Changed = !corrected.SequenceEqual(baseDpg),
        };
    }

    private async Task<(int[] Idx, string ZoneProbe, string Note)> ProbeZonesAsync(int[] baseDpg, LgShadowStep[] steps, int[] prior, string note, CancellationToken ct)
    {
        int n = steps.Length;
        var ladder = new List<int>();
        for (int i = 0; i + 1 < n; i++) ladder.Add(PerlInt((prior[i] + prior[i + 1]) / 2.0));
        ladder.Add(PerlInt(prior[^1] * 1.35));
        Publish(s => s with { Stage = "probe", ProbeStep = 1, ProbeSteps = ladder.Count + 1, Resolved = [], Message = "Probing the panel's post-cal DPG sampling zones" });

        await Settle(ct).ConfigureAwait(false);
        var baseY = new double?[n];
        for (int ai = 0; ai < n; ai++)
        {
            ct.ThrowIfCancellationRequested();
            var y = await device.ReadAsync(steps[ai], ct).ConfigureAwait(false);
            if (y is > 0) baseY[ai] = y;
        }

        var resolved = new int?[n];
        var bracketLo = new int[n];
        var bracketHi = new int[n];
        int loPrev = 13;
        bool stopped = false;
        for (int li = 0; li < ladder.Count && !stopped; li++)
        {
            int x = ladder[li];
            var todo = Enumerable.Range(0, n).Where(ai => resolved[ai] is null && baseY[ai] is not null).ToList();
            if (todo.Count == 0) break;
            int step = li + 2;
            var done = Enumerable.Range(0, n).Where(ai => resolved[ai] is not null).Select(ai => AnchorIres[ai]).ToList();
            Publish(s => s with { ProbeStep = step, ProbeSteps = ladder.Count + 1, Resolved = done });
            ct.ThrowIfCancellationRequested();
            if (PrefixShelf(baseDpg, x) is not { } shelf) continue;
            var (ok, msg) = await device.BindAsync(MonotoneClamp(shelf), ct).ConfigureAwait(false);
            if (!ok)
            {
                note += $" zone probe X={x} bind not real ({msg}); probe stopped; ";
                stopped = true;
                break;
            }
            await Settle(ct).ConfigureAwait(false);
            foreach (var ai in todo)
            {
                ct.ThrowIfCancellationRequested();
                var y = await device.ReadAsync(steps[ai], ct).ConfigureAwait(false);
                if (y is null || y < 0) continue;
                if (y.Value < ProbeDrop * baseY[ai]!.Value)
                {
                    resolved[ai] = x;
                    bracketLo[ai] = loPrev;
                }
            }
            loPrev = x;
        }
        for (int ai = 0; ai < n; ai++) bracketHi[ai] = resolved[ai] ?? 0;

        // Bracket refinement: bisect brackets shared by two or more greys, at most 3 shelves in all.
        if (!stopped)
        {
            int shelves = 0;
            var groups = Enumerable.Range(0, n).Where(ai => resolved[ai] is not null)
                .GroupBy(ai => (bracketLo[ai], bracketHi[ai])).OrderBy(g => g.Key.Item1).ToList();
            var queue = new Queue<(int Lo, int Hi, List<int> Members)>(groups.Where(g => g.Count() >= 2).Select(g => (g.Key.Item1, g.Key.Item2, g.ToList())));
            bool capped = false;
            while (queue.Count > 0 && !capped)
            {
                var (lo, hi, members) = queue.Dequeue();
                if (members.Count < 2 || hi - lo <= 4) continue;
                int mid = (lo + hi) / 2;
                if (mid <= lo || mid >= hi || mid < 14) continue;
                if (shelves >= 3)
                {
                    capped = true;
                    break;
                }
                ct.ThrowIfCancellationRequested();
                var (ok, msg) = await device.BindAsync(MonotoneClamp(PrefixShelf(baseDpg, mid)!), ct).ConfigureAwait(false);
                if (!ok)
                {
                    note += $" zone probe refinement X={mid} bind not real ({msg}); refinement stopped; ";
                    break;
                }
                shelves++;
                await Settle(ct).ConfigureAwait(false);
                var below = new List<int>();
                var above = new List<int>();
                foreach (var ai in members)
                {
                    ct.ThrowIfCancellationRequested();
                    var y = await device.ReadAsync(steps[ai], ct).ConfigureAwait(false);
                    if (y is null || y < 0) continue;
                    if (y.Value < ProbeDrop * baseY[ai]!.Value)
                    {
                        bracketHi[ai] = mid;
                        below.Add(ai);
                    }
                    else
                    {
                        bracketLo[ai] = mid;
                        above.Add(ai);
                    }
                }
                if (below.Count > 1) queue.Enqueue((lo, mid, below));
                if (above.Count > 1) queue.Enqueue((mid, hi, above));
            }
        }

        // Zones: spread greys sharing a bracket evenly, keep the rest near their prior, 4 indices apart.
        var zones = new int[n];
        int? previous = null;
        for (int ai = 0; ai < n; ai++)
        {
            double zone = prior[ai];
            if (resolved[ai] is not null)
            {
                int lo = bracketLo[ai], hi = bracketHi[ai];
                var sharing = Enumerable.Range(0, n).Where(j => resolved[j] is not null && bracketLo[j] == lo && bracketHi[j] == hi).ToList();
                if (sharing.Count > 1)
                {
                    int rank = sharing.IndexOf(ai);
                    zone = lo + (hi - lo) * (rank + 1.0) / (sharing.Count + 1);
                    zone = Math.Max(zone, lo + 1);
                }
                else
                {
                    zone = Math.Clamp(prior[ai], lo + 1, Math.Max(lo + 1, hi));
                }
            }
            else
            {
                note += $" {AnchorIres[ai]:0}% unresolved(prior kept)";
            }
            int z = PerlInt(zone);
            if (previous is { } pv && z < pv + 4) z = pv + 4;
            zones[ai] = z;
            previous = z;
        }
        var all = Enumerable.Range(0, n).Where(ai => resolved[ai] is not null).Select(ai => AnchorIres[ai]).ToList();
        Publish(s => s with { Resolved = all });
        return (zones, string.Join(",", zones), note);
    }

    private async Task<(int[] Dpg, LgShadowTrimInfo Info)> TrimAsync(int[] dpg, int[]? lastPassDpg, Dictionary<double, double> lastPassY, double tl, CancellationToken ct)
    {
        double peak = options.Peak;
        if (!options.TrimEnable) return (dpg, new LgShadowTrimInfo("skipped", 0, 0, 0, "disabled", []));
        if (peak <= 0) return (dpg, new LgShadowTrimInfo("skipped", 0, 0, 0, "no peak luminance", []));
        double tol = options.TrimTolerance > 0 ? options.TrimTolerance : 0.01;
        int maxPasses = Math.Min(4, options.TrimMaxPasses >= 1 ? options.TrimMaxPasses : 2);
        double ceiling = Ceiling(peak, options.MaxLuma);
        var anchors = new List<(double Ire, LgShadowStep Step, double Target)>();
        foreach (var ire in options.TrimAnchors.Where(a => a >= 15 && a <= 95).Distinct())
        {
            var step = Step(ire, options.InputMax, options.Limited, $"HDR post-cal mid-tone {ire:0}% grey");
            double nits = Target(step, peak);
            if (nits <= 0 || nits > 0.95 * ceiling) continue;
            anchors.Add((ire, step, nits * tl));
        }
        if (anchors.Count == 0) return (dpg, new LgShadowTrimInfo("skipped", 0, 0, 0, "no grey below the roll-off to trim", []));
        var ires = anchors.Select(a => a.Ire).ToList();
        var lifts = new Dictionary<int, IReadOnlyDictionary<double, double>>();
        void PublishTrim(int pass, Dictionary<double, double> passLifts, string message)
        {
            if (pass == 1) lifts.Clear();
            if (passLifts.Count > 0) lifts[pass] = new Dictionary<double, double>(passLifts);
            Publish(s => s with
            {
                Stage = "trim",
                StepsTotal = 3,
                Anchors = ires,
                Tolerance = tol,
                TargetLift = tl,
                Pass = pass,
                MaxPasses = maxPasses + 1,
                Message = message,
                Lifts = new Dictionary<int, IReadOnlyDictionary<double, double>>(lifts),
            });
        }
        PublishTrim(1, [], "Reading the mid-tone greys against the PQ curve");

        bool reuse = lastPassDpg is not null && lastPassDpg.SequenceEqual(dpg);
        if (!reuse)
        {
            var (ok, msg) = await device.BindAsync(dpg, ct).ConfigureAwait(false);
            if (!ok) return (dpg, new LgShadowTrimInfo("skipped", 0, 0, 0, $"bind not real ({msg})", ires));
            await Settle(ct).ConfigureAwait(false);
        }
        var yFirst = new Dictionary<double, double>();
        var yLast = new Dictionary<double, double>();
        var j = new Dictionary<double, double>();
        var u = new Dictionary<double, double>();
        var tgt = anchors.ToDictionary(a => a.Ire, a => a.Target);
        var firstLifts = new Dictionary<double, double>();
        foreach (var (ire, step, target) in anchors)
        {
            ct.ThrowIfCancellationRequested();
            double? y = reuse && lastPassY.TryGetValue(ire, out var cached) ? cached : await device.ReadAsync(step, ct).ConfigureAwait(false);
            if (y is not > 0) continue;
            yFirst[ire] = yLast[ire] = y.Value;
            j[ire] = u[ire] = TrimIndex(y.Value, peak);
            firstLifts[ire] = Math.Round(y.Value / target * tl, 4);
            PublishTrim(1, firstLifts, "Reading the mid-tone greys against the PQ curve");
        }
        var readOk = anchors.Select(a => a.Ire).Where(yLast.ContainsKey).ToList();
        double Err(double ire) => Math.Abs(yLast[ire] / tgt[ire] - 1);
        var active = readOk.Where(ire => Err(ire) > tol && Err(ire) <= 0.12).ToList();
        double worstBefore = active.Count > 0 ? active.Max(Err) : 0;
        if (active.Count == 0) return (dpg, new LgShadowTrimInfo("within_tolerance", 0, worstBefore, worstBefore, "", ires));
        foreach (var ire in readOk.Where(ire => Err(ire) > tol / 2 && Err(ire) <= tol))
            u[ire] = TrimNextIndex(j[ire], j[ire], yFirst[ire], yFirst[ire], tgt[ire]);

        var best = dpg;
        double bestWorst = worstBefore;
        var todo = active.ToList();
        int passes = 0;
        string note = "";
        for (int pass = 1; pass <= maxPasses && todo.Count > 0; pass++)
        {
            foreach (var ire in todo) u[ire] = TrimNextIndex(j[ire], u[ire], yFirst[ire], yLast[ire], tgt[ire]);
            var candidate = MonotoneClamp(TrimWarp(dpg, readOk.Select(ire => (j[ire], u[ire])).ToList()));
            PublishTrim(pass + 1, [], $"Re-committing the tone curve and re-reading {todo.Count} mid-tone greys (pass {pass})");
            var (ok, msg) = await device.BindAsync(candidate, ct).ConfigureAwait(false);
            if (!ok)
            {
                note += $"pass {pass}: bind not real ({msg}); ";
                break;
            }
            await Settle(ct).ConfigureAwait(false);
            var passLifts = new Dictionary<double, double>();
            bool failed = false;
            foreach (var ire in todo)
            {
                ct.ThrowIfCancellationRequested();
                var step = anchors.First(a => a.Ire == ire).Step;
                var y = await device.ReadAsync(step, ct).ConfigureAwait(false);
                if (y is not > 0)
                {
                    note += $"pass {pass}: {ire:0}% read failed; ";
                    failed = true;
                    break;
                }
                yLast[ire] = y.Value;
                passLifts[ire] = Math.Round(y.Value / tgt[ire] * tl, 4);
                PublishTrim(pass + 1, passLifts, $"Re-committing the tone curve and re-reading {todo.Count} mid-tone greys (pass {pass})");
            }
            if (failed) break;
            passes = pass;
            double w = active.Max(Err);
            if (w < bestWorst)
            {
                best = candidate;
                bestWorst = w;
            }
            todo = todo.Where(ire => Err(ire) > tol).ToList();
        }
        if (ReferenceEquals(best, dpg))
            return (dpg, new LgShadowTrimInfo("reverted", passes, worstBefore, bestWorst, note + "no measured pass improved on the starting curve; kept it.", ires));
        return (best, new LgShadowTrimInfo(bestWorst <= tol ? "converged" : "best_effort", passes, worstBefore, bestWorst, note, ires));
    }

    /// <summary>The operator summary of a run.</summary>
    public static string Summary(string status, double? bestWorst, LgShadowTrimInfo? trim)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string text = status switch
        {
            "self_gated" => "Shadows were already on target; nothing was changed",
            "converged" => "Shadows are on target",
            "best_effort" => "Shadows improved but did not reach tolerance",
            "reverted" => "The shadow passes measured no better, so the tone curve was left as it was",
            _ => $"Shadow fix finished ({status})",
        };
        if (status is "converged" or "best_effort" && bestWorst is { } w) text += string.Create(inv, $" (worst grey {w * 100:0.0}% from target)");
        if (trim is not null)
        {
            text += trim.Status switch
            {
                "converged" or "best_effort" => string.Create(inv, $". Mid-tones trimmed from {trim.WorstBefore * 100:0.0}% to {trim.WorstAfter * 100:0.0}% off target"),
                "within_tolerance" => ". Mid-tones were already inside 1%",
                "reverted" => ". The mid-tone trim measured no better and was dropped",
                _ => "",
            };
        }
        return text + ".";
    }
}
