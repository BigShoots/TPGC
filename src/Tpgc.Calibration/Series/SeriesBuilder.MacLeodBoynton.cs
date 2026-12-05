using Tpgc.Core.Color;

namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    /// <summary>Patches in the OSA-UCS map reconstruction.</summary>
    public const int MbOsaUcsPatches = 64;

    // The MacLeod-Boynton series. Chromaticities are defined on CIE 170-2 cone fundamentals; the
    // target gamut's CIE 1931 primaries are used as a reference projection, as for the charts.
    private static void BuildMacLeodBoynton(ColorWork w, List<Draft> steps, ColorSet set)
    {
        var ten = w.C.Options.ConeTenDegree;
        // Full-code white and black anchors, as in the ColorChecker sets: colour errors are
        // relative to the white reading.
        var white = w.Gamuts.TargetWhite;
        var whiteStep = w.Step("White", w.Range.Max, w.Range.Max, w.Range.Max, SeriesStepKind.ColorChecker, white, 1);
        whiteStep.IsWhite = true;
        var blackStep = w.Step("Black", w.Range.Min, w.Range.Min, w.Range.Min, SeriesStepKind.ColorChecker, white, 0);
        blackStep.IsBlack = true;
        steps.Add(whiteStep);
        steps.Add(blackStep);
        switch (set)
        {
            case ColorSet.MbHueCircle:
                BuildMbHueCircle(w, steps, ten);
                break;
            case ColorSet.MbFocal:
                foreach (var focal in ConeChromaticity.PaperFocalColours)
                    AddMbPaperPatch(w, steps, "MB Focal " + focal.Name, focal.L, focal.S, ten);
                break;
            default:
                foreach (var (name, l, s) in MbOsaUcsSamples())
                    AddMbPaperPatch(w, steps, name, l, s, ten);
                break;
        }
    }

    private static CieXyz TargetXyz(ColorWork w, double r, double g, double b)
    {
        var (x, y, z) = w.Gamuts.Target.RgbToXyz.Transform(r, g, b);
        return new CieXyz(x, y, z);
    }

    private static void AddMbStep(ColorWork w, List<Draft> steps, string name, CieXyz xyz)
    {
        var sum = xyz.X + xyz.Y + xyz.Z;
        var white = w.Gamuts.TargetWhite;
        double x = sum > 0 ? xyz.X / sum : white.X, y = sum > 0 ? xyz.Y / sum : white.Y;
        var solved = SolveEmitted(w, x, y, Math.Max(0, xyz.Y));
        steps.Add(w.Step(name, solved.R, solved.G, solved.B, SeriesStepKind.ColorChecker, solved.Target, solved.RelativeLuminance));
    }

    // A paper chromaticity at the highest luminance the target gamut allows. A chromaticity the
    // gamut cannot show at any luminance is clamped and named as out of gamut, so it is never
    // scored as if it were the requested colour.
    private static void AddMbPaperPatch(ColorWork w, List<Draft> steps, string name, double paperL, double paperS, bool ten)
    {
        var (l, s) = ConeChromaticity.PaperToChart(paperL, paperS, ten);
        var xyz = ConeChromaticity.ToXyz(l, s, ten);
        var (r, g, b) = w.Gamuts.Target.XyzToRgb.Transform(xyz.X, xyz.Y, xyz.Z);
        var outOfGamut = Math.Min(r, Math.Min(g, b)) < -1e-6;
        var peak = Math.Max(r, Math.Max(g, b));
        if (!(peak > 0) || !double.IsFinite(peak))
        {
            r = g = b = 0;
            outOfGamut = true;
        }
        else
        {
            r = Clamp01(r / peak);
            g = Clamp01(g / peak);
            b = Clamp01(b / peak);
        }
        AddMbStep(w, steps, name + (outOfGamut ? " (out of gamut)" : ""), TargetXyz(w, r, g, b));
    }

    private static void BuildMbHueCircle(ColorWork w, List<Draft> steps, bool ten)
    {
        var m = w.Gamuts.Target.RgbToXyz;
        double[] center = [0.5, 0.5, 0.5];
        double yr = m.M10, yg = m.M11, yb = m.M12;
        // Two equal-luminance directions in linear RGB.
        double[] basisA = [1, -yr / Math.Max(1e-9, yg), 0];
        var rg = Math.Max(1e-9, yr + yg);
        double[] basisB = [-yb / rg, -yb / rg, 1];
        (double L, double S) NativeOf(double[] rgb) =>
            ConeChromaticity.Native(TargetXyz(w, rgb[0], rgb[1], rgb[2]), ten) ?? (0, 0);
        double[] Add(double[] a, double[] b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
        var c = NativeOf(center);
        var a = NativeOf(Add(center, basisA));
        var bb = NativeOf(Add(center, basisB));
        double d00 = a.L - c.L, d01 = bb.L - c.L, d10 = a.S - c.S, d11 = bb.S - c.S;
        var det = d00 * d11 - d01 * d10;
        if (Math.Abs(det) < 1e-12) return;
        var vectors = new List<(int Angle, double[] Delta)>();
        for (var angle = 0; angle < 360; angle += 10)
        {
            var rad = angle * Math.PI / 180;
            double dx = 50 * Math.Cos(rad) / ConeChromaticity.OpponentLScale, dy = 50 * Math.Sin(rad) / ConeChromaticity.OpponentSScale;
            double alpha = (dx * d11 - d01 * dy) / det, beta = (d00 * dy - dx * d10) / det;
            vectors.Add((angle, [basisA[0] * alpha + basisB[0] * beta, basisA[1] * alpha + basisB[1] * beta, basisA[2] * alpha + basisB[2] * beta]));
        }
        // One scale for the whole circle keeps it round and inside the gamut.
        var scale = 1.0;
        foreach (var (_, delta) in vectors)
            foreach (var d in delta)
                if (Math.Abs(d) > 1e-9) scale = Math.Min(scale, 0.48 / Math.Abs(d));
        AddMbStep(w, steps, "MB Neutral", TargetXyz(w, 0.5, 0.5, 0.5));
        foreach (var (angle, delta) in vectors)
        {
            var rgb = new double[3];
            for (var i = 0; i < 3; i++) rgb[i] = Clamp01(center[i] + scale * delta[i]);
            AddMbStep(w, steps, $"MB Hue {angle}°", TargetXyz(w, rgb[0], rgb[1], rgb[2]));
        }
    }

    /// <summary>
    /// The OSA-UCS map reconstruction in paper coordinates: the focal colours plus a fixed grid
    /// inside the Table 4 gamut, labelled by colour region and thinned so each region's share
    /// follows its area. The paper's own samples are not published; this keeps the figure's
    /// structure and gives the same 64 patches every time.
    /// </summary>
    public static IReadOnlyList<(string Name, double L, double S)> MbOsaUcsSamples()
    {
        const int stepsL = 61, stepsS = 61;
        var (lower, upper) = ConeChromaticity.PaperGamutS;
        var grid = new List<(double L, double S, string Region)>();
        foreach (var f in ConeChromaticity.PaperFocalColours)
            if (ConeChromaticity.PaperGamutContains(f.L, f.S)) grid.Add((f.L, f.S, f.Name));
        for (var i = 0; i < stepsL; i++)
        {
            var l = 0.45 + (0.95 - 0.45) * (i / (double)(stepsL - 1));
            for (var j = 0; j < stepsS; j++)
            {
                var s = lower + (upper - lower) * (j / (double)(stepsS - 1));
                if (!ConeChromaticity.PaperGamutContains(l, s)) continue;
                grid.Add((l, s, ConeChromaticity.PaperRegion(l, s)));
            }
        }
        if (grid.Count == 0) return [];
        var byRegion = grid.GroupBy(p => p.Region).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var regions = byRegion.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var quota = regions.ToDictionary(r => r, r => Math.Max(1, (int)Math.Round(MbOsaUcsPatches * byRegion[r].Count / (double)grid.Count, MidpointRounding.AwayFromZero)));
        var assigned = quota.Values.Sum();
        // Settle the rounding on the largest regions first without emptying a small one.
        var order = regions.OrderByDescending(r => byRegion[r].Count).ThenBy(r => r, StringComparer.Ordinal).ToList();
        for (var guard = 0; assigned != MbOsaUcsPatches && guard < 1000; guard++)
        {
            foreach (var name in order)
            {
                if (assigned == MbOsaUcsPatches) break;
                if (assigned < MbOsaUcsPatches) { quota[name]++; assigned++; }
                else if (quota[name] > 1) { quota[name]--; assigned--; }
            }
        }
        var samples = new List<(string, double, double)>();
        foreach (var name in regions)
        {
            var points = byRegion[name].OrderBy(p => p.L).ThenBy(p => p.S).ToList();
            var want = Math.Min(quota[name], points.Count);
            var stride = points.Count / (double)want;
            for (var n = 0; n < want; n++)
            {
                var p = points[Math.Min(points.Count - 1, (int)Math.Floor(n * stride))];
                samples.Add(($"1a {name} {n + 1}", p.L, p.S));
            }
        }
        return samples;
    }
}
