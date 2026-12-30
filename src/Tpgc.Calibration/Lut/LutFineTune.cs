using Tpgc.Core.Color;
using static Tpgc.Calibration.Lut.LutMath;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// Measures colours through the 3D LUT on the TV, corrects the LUT and measures the colours that
/// moved again, up to twice. A correction is kept only when the average error goes down and the
/// highest does not go up. The thorough set also measures dim colours and more of the hues between
/// the main ones, because a panel does not behave the same at 25% as it does at 75%.
/// </summary>
public sealed class LutFineTune(bool hdr, string gamut, string gamma, Chromaticity white, bool guard = true,
    bool inferWhite = false, bool thorough = false)
{
    /// <summary>
    /// One patch to show. A <paramref name="Reference"/> is white or grey: it sets the brightness the
    /// colours of its level are judged by and is not corrected itself.
    /// </summary>
    public record Patch(string Name, double[] Signal, double[] Light, double Level, bool Pale, bool Accent = false,
        int LevelIndex = 0, bool Reference = false);

    public record Score(double Mean, double Max, double Pale)
    {
        public bool Accepts(Score next) => Mean - next.Mean > .02 && next.Max <= Max + .05 && next.Pale <= Pale + .05;
        public bool Good => Mean <= .5 && Max <= 1;
    }
    public record Result(ushort[] Payload, Score Before, Score After, int Round);
    private record Pass(List<LutCorrection.Row> Rows, double[] White, double Scale, Score Score);

    /// <summary>Colours in the set, for the estimates and hints of the pages.</summary>
    public static int ColourCount(bool hdr, bool thorough) => hdr ? (thorough ? 98 : 59) : thorough ? 120 : 36;

    public Chromaticity TargetWhite => white;

    /// <summary>What the colours are being read for, for the status line: the first check, or which correction is on the TV.</summary>
    public string Stage { get; private set; } = "";

    private readonly Dictionary<int, double> _liveScales = [];
    private double _livePeak, _liveScale;
    private double[] _liveWhite = [1, 1, 1];

    /// <summary>Called when a correction is thrown away, with the ΔE 2000 per colour of the LUT that stays the best.</summary>
    public Action<IReadOnlyDictionary<string, double>>? Discarded { get; set; }

    /// <summary>Where a colour lies in the LUT, 0..1 per channel. In HDR10 the LUT sits behind the TV's tone curve.</summary>
    public double[] Position(Patch patch) => hdr && patch.Light.Length > 0 && _livePeak > 0
        ? Map(patch.Light, x => Math.Pow(Math.Clamp(x / _livePeak, 0, 1), 1 / 2.2)) : patch.Signal;

    /// <summary>
    /// The ΔE 2000 of a reading as it comes in, for a live view; null for the greys and white. Each level's
    /// grey is read before its colours, so this is the error the check ends up with.
    /// </summary>
    public double? LiveError(Patch patch, double[] measured)
    {
        if (patch.Light.Length == 0 || !(measured[1] > 0)) return null;
        if (patch.Reference)
        {
            _liveScales[patch.LevelIndex] = measured[1] / patch.Light[0];
            return null;
        }
        if (!(_liveScale > 0)) return null;
        return LutCorrection.DeltaE(measured, Scale(Multiply(matrix, patch.Light), _liveScales.GetValueOrDefault(patch.LevelIndex, _liveScale)), _liveWhite);
    }
    private double[][] matrix = GamutRgbToXyz(hdr ? "bt2020" : gamut, white);
    private readonly double exponent = hdr || gamma is "2.2" or "srgb" ? 2.2 : 2.4;
    private static readonly double Middle = PqDecodeNormalized(.5) * 10000;
    private static double[] Map(double[] v, Func<double, double> f) => [f(v[0]), f(v[1]), f(v[2])];

    private double Linear(double v) => hdr ? PqDecodeNormalized(v) * 10000 : TargetLinear(gamma, v);

    private double Encode(double y)
    {
        double top = hdr ? 10000 : 1;
        if (y <= 0) return 0;
        if (y >= top) return 1;
        double lo = 0, hi = 1;
        for (int i = 0; i < 40; i++)
        {
            double mid = (lo + hi) / 2;
            if (Linear(mid) < y) lo = mid;
            else hi = mid;
        }
        return (lo + hi) / 2;
    }

    private sealed record LevelSet(double Light, string Name, int[] Saturations, int[] Between, bool Golden = false);

    private List<LevelSet> Levels(double peak)
    {
        double bright = .56 * peak;
        List<LevelSet> levels;
        // The pale colours are also read between the three main levels: on some TVs a channel falls short
        // at one level and not at the next one.
        if (thorough && !hdr)
            return
            [
                new(Linear(.25), " (25% level)", [33, 67, 100], [33, 67, 100]),
                new(Linear(.37), " (37% level)", [40], [40]),
                new(Linear(.50), " (50% level)", [50, 100], [50, 100]),
                new(Linear(.62), " (62% level)", [40], [40]),
                new(Linear(.75), " (75% level)", [33, 67, 100], [33, 67, 100]),
            ];
        if (thorough)
        {
            levels =
            [
                new(Linear(.25), " dim", [50, 100], [50]),
                new(Linear(.38), " low", [50, 100], [], true),
                new(Middle, "", [25, 50, 75, 100], [50, 100], true),
            ];
            // Most TVs cannot show 75%, so the last level stops a little above half of their white.
            bright = Math.Min(bright, Linear(.75));
        }
        else if (hdr)
            levels = [new(Linear(.38), " low", [50, 100], [50], true), new(Middle, "", [25, 50, 75, 100], [], true)];
        else
            levels = [new(Linear(.75), "", [25, 50, 75, 100], [25]), new(Linear(.40), " low", [100], [])];
        if (hdr && bright > 1.5 * Middle)
            levels.Add(new(bright, " bright", [50, 100], thorough ? [50, 100] : [], thorough));
        return levels;
    }

    /// <summary>The colours, and in HDR10 the grey each dimmer level starts with, in reading order.</summary>
    public List<Patch> Patches(double peak)
    {
        var inverse = Inverse(matrix)!;
        var primaries = hdr ? GamutRgbToXyz("p3d65", white) : matrix;
        var levels = Levels(peak);
        List<Patch> patches = [];
        void Colour(string name, double[] rgb, int index, int saturation, bool accent = false)
        {
            var level = levels[index];
            var xyz = Multiply(primaries, rgb);
            double sum = xyz[0] + xyz[1] + xyz[2];
            double x = white.X + (xyz[0] / sum - white.X) * saturation / 100;
            double y = white.Y + (xyz[1] / sum - white.Y) * saturation / 100;
            var light = Multiply(inverse, XyToXyzUnit(x, y));
            double top = light.Max();
            light = Map(light, v => Math.Max(0, v / top * level.Light));
            patches.Add(new($"{name} {saturation}%{level.Name}", Map(light, Encode), light, level.Light,
                !accent && saturation <= 50 && level.Name != " bright", accent, index));
        }
        (string Name, double[] Rgb)[] main =
            [("Red", [1, 0, 0]), ("Green", [0, 1, 0]), ("Blue", [0, 0, 1]), ("Cyan", [0, 1, 1]), ("Magenta", [1, 0, 1]), ("Yellow", [1, 1, 0])];
        double half = Math.Pow(.5, hdr ? 2.2 : 2.4);
        (string Name, double[] Rgb)[] between =
        [
            ("Orange", [1, half, 0]), ("Yellow green", [half, 1, 0]), ("Blue green", [0, 1, half]),
            ("Azure", [0, half, 1]), ("Violet", [half, 0, 1]), ("Rose", [1, 0, half]),
        ];
        // Some sets (seen on a C2) lose a quarter of the light at once when a red or an orange reaches the
        // edge of the gamut. Just inside it they behave like the colours before, and nearly all real
        // colours lie there. So both are also read at 97%, or everything on the way to the edge would be
        // raised by what only the edge needs.
        int[] WithEdge(string name, int[] saturations) => hdr && (name is "Red" or "Orange") && saturations.Contains(100) ? [.. saturations[..^1], 97, 100] : saturations;

        foreach (var (name, rgb) in main)
            for (int i = 0; i < levels.Count; i++)
                foreach (int s in levels[i].Name == " dim" ? levels[i].Saturations : WithEdge(name, levels[i].Saturations)) Colour(name, rgb, i, s);
        foreach (var (name, rgb) in between)
            for (int i = 0; i < levels.Count; i++)
                foreach (int s in WithEdge(name, levels[i].Between)) Colour(name, rgb, i, s);
        if (!hdr) return patches;

        // Golden yellow, where gold, wood and sunlight lie, needs clearly less red than the orange
        // and yellow around it suggest.
        for (int i = 0; i < levels.Count; i++)
            if (levels[i].Golden) Colour("Golden yellow", [1, Math.Pow(.78, 2.2), 0], i, 85, true);

        // Bright patches warm the panel, and for some minutes after them it shows dim patches too
        // bright, the dimmer the more. So the levels run from bright to dim, and each starts with a
        // grey of its own to judge it by.
        List<Patch> ordered = [];
        for (int i = levels.Count - 1; i >= 0; i--)
        {
            double light = levels[i].Light;
            if (light < Middle || (light == Middle && i < levels.Count - 1))
            {
                double signal = Encode(light);
                ordered.Add(new("Grey" + (levels[i].Name.Length > 0 ? levels[i].Name : " middle"), [signal, signal, signal],
                    [light, light, light], light, false, LevelIndex: i, Reference: true));
            }
            ordered.AddRange(patches.Where(p => p.LevelIndex == i));
        }
        return ordered;
    }

    public async Task<Result> RunAsync(ushort[] original, int n,
        Func<IReadOnlyList<Patch>, CancellationToken, Task<double[][]>> read,
        Func<ushort[], Task> upload, Action<string> status, CancellationToken ct, Action<string>? log = null)
    {
        if (n is not (17 or 33) || original.Length != 3 * n * n * n || original.Any(v => v > 4095))
            throw new ArgumentException("Invalid LG 3D LUT.");
        double peak = 0;
        List<Patch>? patches = null;

        async Task<Pass> Measure(ushort[] lut, IReadOnlyDictionary<string, LutCorrection.Row> kept, string label)
        {
            List<Patch> refs = [new("White", [1, 1, 1], [], 0, false, Reference: true)];
            if (hdr) refs.Add(new("Grey", [.5, .5, .5], [], 0, false, Reference: true));
            var anchors = await read(refs, ct);
            var grey = anchors[^1];
            log?.Invoke(FormattableString.Invariant($"fine tune {label}: white reads {anchors[0][1]:F2} cd/m2, grey {grey[1]:F2}"));
            double sum = grey.Sum();
            if (inferWhite && peak == 0 && sum > 0)
            {
                // Older archives omit the target. Choose once, before generating colour patches.
                double Distance(Chromaticity w) => Math.Pow(grey[0] / sum - w.X, 2) + Math.Pow(grey[1] / sum - w.Y, 2);
                var d65 = new Chromaticity(.3127, .3290);
                if (Distance(d65) < Distance(white))
                {
                    white = d65;
                    matrix = GamutRgbToXyz(hdr ? "bt2020" : gamut, white);
                }
            }
            if (!(anchors[0][1] > 0 && grey[1] > 0 && sum > 0) || Math.Abs(grey[0] / sum - white.X) > .010 || Math.Abs(grey[1] / sum - white.Y) > .010)
                throw new InvalidOperationException("Check the picture mode and restore the matching greyscale calibration before fine tuning.");
            if (peak == 0) peak = anchors[0][1];
            patches ??= Patches(peak);
            double scale = hdr ? grey[1] / Middle : anchors[0][1];
            var w = Scale(XyToXyzUnit(white.X, white.Y), anchors[0][1]);

            (_livePeak, _liveScale, _liveWhite) = (peak, scale, w);
            _liveScales.Clear();

            // A level's grey is only needed when a colour of that level is read.
            var levels = patches.Where(p => !p.Reference && !kept.ContainsKey(p.Name)).Select(p => p.LevelIndex).ToHashSet();
            var todo = patches.Where(p => p.Reference ? levels.Contains(p.LevelIndex) : !kept.ContainsKey(p.Name)).ToList();
            var data = todo.Count == 0 ? [] : await read(todo, ct);
            var measured = todo.Zip(data).ToDictionary(t => t.First.Name, t => t.Second);
            var levelScale = new Dictionary<int, double>();
            foreach (var p in todo.Where(p => p.Reference))
            {
                double y = measured[p.Name][1];
                if (!(y > 0)) throw new InvalidOperationException("Invalid reading for " + p.Name);
                levelScale[p.LevelIndex] = y / p.Light[0];
                log?.Invoke(FormattableString.Invariant($"fine tune {label}: {p.Name} reads {y:F3} cd/m2, {(y / p.Light[0] - 1) * 100:+0.0;-0.0}%"));
            }
            var rows = new List<LutCorrection.Row>();
            foreach (var p in patches.Where(p => !p.Reference))
            {
                if (kept.TryGetValue(p.Name, out var old))
                {
                    rows.Add(old with { Weight = 1, Drive = Drive(lut, n, old.Signal) });
                    continue;
                }
                // Targets follow the brightness the greys really have, so a tone curve that sits
                // slightly high or low is not mistaken for a colour error.
                var target = Scale(Multiply(matrix, p.Light), levelScale.GetValueOrDefault(p.LevelIndex, scale));
                var actual = measured[p.Name];
                double error = LutCorrection.DeltaE(actual, target, w);
                if (!(actual[1] > 0) || !double.IsFinite(error)) throw new InvalidOperationException("Invalid reading for " + p.Name);
                var signal = hdr ? Map(p.Light, x => Math.Pow(Math.Clamp(x / peak, 0, 1), 1 / 2.2)) : p.Signal;
                rows.Add(new()
                {
                    Name = p.Name, Signal = signal, Light = p.Light, Peak = p.Level, Level = p.LevelIndex, Pale = p.Pale, Accent = p.Accent,
                    Drive = Drive(lut, n, signal), Measured = actual, Target = target, White = w, Error = error,
                });
            }
            var score = new Score(rows.Average(r => r.Error), rows.Max(r => r.Error),
                rows.Where(r => r.Pale).Select(r => r.Error).DefaultIfEmpty(0).Average());
            log?.Invoke(FormattableString.Invariant(
                $"fine tune {label}: average dE2000 {score.Mean:F3}, highest {score.Max:F3} ({rows.MaxBy(r => r.Error)!.Name}), pale {score.Pale:F3}, white {anchors[0][1]:F2}, grey {grey[1]:F2}"));
            return new(rows, w, scale, score);
        }

        var best = original;
        var none = new Dictionary<string, LutCorrection.Row>();
        Stage = "Measuring colours through the LUT";
        var pass = await Measure(best, none, "saved LUT");
        var first = pass.Score;
        int keptRound = 0, rounds = 2;
        bool restore = false, held = false;
        try
        {
            for (int round = 1; round <= rounds && !pass.Score.Good; round++)
            {
                ct.ThrowIfCancellationRequested();
                status($"Working out correction {round}");
                double gain = round == 1 || held ? 1 : .7;
                var next = await Task.Run(() => Correct(best, n, peak, pass, gain), ct)
                    ?? throw new InvalidOperationException("The colour readings cannot predict the panel response.");
                var keep = Unmoved(pass, next, n);
                ct.ThrowIfCancellationRequested();
                if (keep.Count == pass.Rows.Count) break;
                restore = true;
                status($"Loading correction {round} on the TV");
                await upload(next);
                await Task.Delay(1100, ct);
                Stage = FormattableString.Invariant($"Checking correction {round} of {rounds} (average ΔE 2000 was {pass.Score.Mean:F2})");
                var check = await Measure(next, keep, "correction " + round);
                ct.ThrowIfCancellationRequested();
                double improvement = pass.Score.Mean - check.Score.Mean;
                if (!pass.Score.Accepts(check.Score))
                {
                    // What follows starts from the best LUT, so a live view shows its results again.
                    Discarded?.Invoke(pass.Rows.ToDictionary(r => r.Name, r => r.Error));
                    if (held || improvement <= .02) break;
                    // The average is better but the worst colour is not: try once more and leave the
                    // colours that got worse as they were.
                    var worse = pass.Rows.Zip(check.Rows).Where(t => t.Second.Error > t.First.Error + .1).Select(t => t.First.Name).ToHashSet();
                    if (worse.Count == 0) break;
                    foreach (var row in pass.Rows) row.Weight = worse.Contains(row.Name) ? 0 : 1;
                    log?.Invoke($"fine tune: trying again without {string.Join(", ", worse)}");
                    held = true;
                    rounds = round + 1;
                    continue;
                }
                restore = false;
                keptRound = round;
                best = next;
                double previous = pass.Score.Mean;
                pass = check;
                if (improvement < .1 * previous) break;
            }
        }
        finally
        {
            if (restore)
            {
                status("Putting the best LUT back on the TV");
                await upload(best);
            }
        }
        return new(best, first, pass.Score, keptRound);
    }

    private double[] Drive(ushort[] lut, int n, double[] signal) => Map(LutCorrection.Sample(lut, n, signal), v => Math.Pow(v, exponent));

    // Colours the new LUT leaves where they are: reading them again would only add noise. A colour
    // held back because the last correction made it worse is always read.
    private Dictionary<string, LutCorrection.Row> Unmoved(Pass pass, ushort[] next, int n)
    {
        if (LutCorrection.Fit(pass.Rows) is not { } fit) return [];
        return pass.Rows.Where(r =>
        {
            if (r.Weight == 0) return false;
            var move = Multiply(fit.For(r), Sub(Drive(next, n, r.Signal), r.Drive));
            return LutCorrection.DeltaE(Map(Add(r.Measured, move), x => Math.Max(x, 1e-6)), r.Measured, pass.White) < .1;
        }).ToDictionary(r => r.Name);
    }

    private ushort[]? Correct(ushort[] lut, int n, double peak, Pass pass, double gain)
    {
        if (!hdr)
            return LutCorrection.Sdr(lut, n, pass.Rows, gain, pass.White, exponent,
                s => pass.White[1] * (matrix[1][0] * Linear(s[0]) + matrix[1][1] * Linear(s[1]) + matrix[1][2] * Linear(s[2])), guard, thorough);
        var toP3 = Multiply(Inverse(GamutRgbToXyz("p3d65", white))!, matrix);
        return LutCorrection.Hdr(lut, n, pass.Rows, toP3, gain, pass.White, exponent, peak, Scale(matrix[1], pass.Scale), guard);
    }
}
