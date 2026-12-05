using Tpgc.Calibration.Profiling;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Tests.Profiling;

/// <summary>
/// A display model for profiling tests: per-channel power responses, primaries a little off
/// BT.709, a cool native white, a black floor and slight channel crosstalk.
/// </summary>
internal sealed class SimulatedDisplay
{
    public double WhiteNits { get; init; } = 200;
    public double BlackNits { get; init; } = 0.15;
    public double[] Gammas { get; init; } = [2.35, 2.25, 2.45];
    public bool Pq { get; init; }

    /// <summary>With <see cref="Pq"/>, track absolute PQ and clip at <see cref="WhiteNits"/>, as an HDR panel does.</summary>
    public bool PqTracking { get; init; }

    private readonly Matrix3 _rgbToXyz;

    public SimulatedDisplay()
    {
        var space = RgbColorSpace.Create("sim", "Simulated", new Chromaticity(0.655, 0.325), new Chromaticity(0.290, 0.615), new Chromaticity(0.148, 0.055), new Chromaticity(0.300, 0.315));
        _rgbToXyz = space.RgbToXyz;
    }

    /// <summary>XYZ in cd/m2 for device fractions.</summary>
    public (double X, double Y, double Z) Measure(double r, double g, double b)
    {
        double L(double v, int c) => Pq
            ? PqTracking ? Math.Min(TransferFunctions.PqDecode(v), WhiteNits) / WhiteNits : TransferFunctions.PqDecode(v) / 10000 * 1.25
            : Math.Pow(Math.Clamp(v, 0, 1), Gammas[c]);
        double lr = L(r, 0), lg = L(g, 1), lb = L(b, 2);
        // A little crosstalk: each channel leaks 1% into the others.
        double cr = lr + 0.01 * (lg + lb), cg = lg + 0.01 * (lr + lb), cb = lb + 0.01 * (lr + lg);
        var xyz = _rgbToXyz.Transform(cr, cg, cb);
        double scale = (WhiteNits - BlackNits) / 1.02;
        var black = _rgbToXyz.Transform(1, 1, 1);
        double k = BlackNits / black.B;
        return (xyz.A * scale + black.A * k, xyz.B * scale + black.B * k, xyz.C * scale + black.C * k);
    }

    /// <summary>Readings of a chart at a code depth.</summary>
    public List<ProfileReading> Read(IEnumerable<ProfilePatch> patches, int inputMax = 255) => patches.Select(p =>
    {
        var (r, g, b) = p.Codes(inputMax);
        var (x, y, z) = Measure(r / (double)inputMax, g / (double)inputMax, b / (double)inputMax);
        return new ProfileReading { Name = p.Name, RCode = r, GCode = g, BCode = b, InputMax = inputMax, X = x, Y = y, Z = z };
    }).ToList();

    /// <summary>A structured chart: grey, primary ramps and a 5-cube.</summary>
    public static List<ProfilePatch> Chart(int greySteps = 33, int cube = 5)
    {
        var list = new List<ProfilePatch>();
        for (int i = 0; i < greySteps; i++)
        {
            double v = i / (double)(greySteps - 1);
            list.Add(new ProfilePatch(v, v, v, "Grey " + i));
            list.Add(new ProfilePatch(v, 0, 0, "Red " + i));
            list.Add(new ProfilePatch(0, v, 0, "Green " + i));
            list.Add(new ProfilePatch(0, 0, v, "Blue " + i));
        }
        for (int r = 0; r < cube; r++) for (int g = 0; g < cube; g++) for (int b = 0; b < cube; b++)
            list.Add(new ProfilePatch(r / (cube - 1.0), g / (cube - 1.0), b / (cube - 1.0), $"Cube {r}{g}{b}"));
        return list;
    }

    /// <summary>The ArgyllCMS tools folder of this machine, or null.</summary>
    public static string? ArgyllFolder()
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        foreach (var folder in new[]
                 {
                     Environment.GetEnvironmentVariable("TPGC_ARGYLL_DIR"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC-dev", "argyll"),
                 })
        {
            if (string.IsNullOrEmpty(folder)) continue;
            foreach (var candidate in new[] { folder, Path.Combine(folder, "bin") })
            {
                if (new[] { "targen", "colprof", "profcheck" }.All(t => File.Exists(Path.Combine(candidate, t + suffix)))) return candidate;
            }
        }
        return null;
    }
}
