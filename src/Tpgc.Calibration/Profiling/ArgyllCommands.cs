using System.Globalization;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Profiling;

/// <summary>The ArgyllCMS command lines the profiler runs, and the time each may take.</summary>
public static class ArgyllCommands
{
    private static string F3(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static string I(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// targen arguments for a video RGB chart (-d3) with the given coverage. The chart is written to
    /// <paramref name="outputBase"/>.ti1.
    /// </summary>
    public static List<string> Targen(PatchSetSettings settings, string outputBase, string? preconditionProfilePath = null)
    {
        var s = settings.Clamped();
        var args = new List<string>
        {
            "-v", "-d3", "-e" + I(s.WhitePatches), "-B" + I(s.BlackPatches), "-s" + I(s.SingleChannelSteps),
            "-g" + I(s.GreySteps), "-m" + I(s.CubeSteps),
        };
        if (s.CubeSurfaceSteps > 0) args.Add("-M" + I(s.CubeSurfaceSteps));
        if (s.BccSteps > 0) args.Add("-b" + I(s.BccSteps));
        args.AddRange(["-f" + I(s.PatchCount), "-A1.0", "-N" + F3(s.NeutralEmphasis), "-V" + F3(1 + s.DarkEmphasis * 3), "-p1.0"]);
        if (s.GoodOptimization) args.Add("-G");
        if (!string.IsNullOrEmpty(preconditionProfilePath)) args.AddRange(["-c", preconditionProfilePath]);
        args.Add(outputBase);
        return args;
    }

    /// <summary>targen's time limit: 2 minutes plus a second per 4 patches, between 5 and 30 minutes.</summary>
    public static TimeSpan TargenTimeout(int patchCount) => TimeSpan.FromSeconds(Math.Min(1800, Math.Max(300, 120 + patchCount / 4)));

    /// <summary>The colprof options of a build.</summary>
    public sealed record ColprofOptions
    {
        public required IccModel Model { get; init; }
        public required IccCategory Category { get; init; }

        /// <summary>low, medium, high or ultra.</summary>
        public string TableResolution { get; init; } = "high";
        public string Description { get; init; } = "Display profile";

        /// <summary>Dark region emphasis 0 to 1, used for cLUT models.</summary>
        public double DarkEmphasis { get; init; } = 0.2;

        /// <summary>Expected meter noise in percent (colprof -r), or null for the ArgyllCMS default.</summary>
        public double? AverageDeviation { get; init; }

        /// <summary>Build an ICC v4.4 profile with a CICP tag (colprof -4).</summary>
        public bool Icc44 { get; init; }
    }

    /// <summary>colprof arguments that read <paramref name="inputBase"/>.ti3 and write <paramref name="outputPath"/>.</summary>
    public static List<string> Colprof(ColprofOptions options, string inputBase, string outputPath)
    {
        var args = new List<string>();
        if (options.Icc44) args.Add("-4");
        args.AddRange([
            "-q" + IccCatalog.QualityLetter(options.TableResolution), "-a" + options.Model.Argyll,
            "-A", "TPGC", "-M", options.Category.ModelDescription,
            "-D", options.Description.Replace('"', '\''), "-C", "Created from user measurements by TPGC",
        ]);
        if (options.Model.IsClut) args.Add("-V" + F3(1 + Math.Clamp(options.DarkEmphasis, 0, 1) * 3));
        if (options.AverageDeviation is { } deviation)
        {
            if (!double.IsFinite(deviation) || deviation < 0 || deviation > 5) throw new IccProfileException("Measurement deviation must be between 0 and 5 percent");
            args.AddRange(["-r", deviation.ToString("0.######", CultureInfo.InvariantCulture)]);
        }
        args.AddRange(["-O", outputPath, inputBase]);
        return args;
    }

    /// <summary>
    /// colprof's time limit. A cLUT fit scales with the chart size and quality: at least 15, 30, 60
    /// or 120 minutes for low to ultra, at most 4 hours. Matrix fits get 3 to 15 minutes.
    /// </summary>
    public static TimeSpan ColprofTimeout(IccModel model, string tableResolution, int ti3Lines)
    {
        var q = IccCatalog.QualityLetter(tableResolution);
        double factor = q switch { "l" => 0.5, "h" => 2, "u" => 4, _ => 1 };
        if (model.IsClut)
        {
            int floor = q switch { "l" => 900, "h" => 3600, "u" => 7200, _ => 1800 };
            return TimeSpan.FromSeconds(Math.Min(14400, Math.Max(floor, (int)(300 + ti3Lines * factor * 2))));
        }
        return TimeSpan.FromSeconds(Math.Min(900, Math.Max(180, (int)(90 + ti3Lines * factor * 0.5))));
    }

    /// <summary>profcheck arguments: verbose per-patch CIEDE2000 errors, sorted.</summary>
    public static List<string> Profcheck(string ti3Path, string profilePath) => ["-v2", "-k", ti3Path, profilePath];

    /// <summary>profcheck's time limit.</summary>
    public static TimeSpan ProfcheckTimeout(int patches) => TimeSpan.FromSeconds(Math.Min(300, Math.Max(45, 30 + patches / 25)));

    /// <summary>applycal arguments that compose a .cal into a profile.</summary>
    public static List<string> Applycal(string calPath, string inputProfile, string outputProfile) => ["-a", calPath, inputProfile, outputProfile];

    private static readonly Regex Summary = new(
        @"Profile check complete, errors\(CIEDE2000\): max\.\s*=\s*([0-9.eE+-]+),\s*avg\.\s*=\s*([0-9.eE+-]+),\s*RMS\s*=\s*([0-9.eE+-]+)",
        RegexOptions.Compiled);

    private static readonly Regex PatchLine = new(@"^\[([0-9.eE+-]+)\]\s+(\d+):", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>The summary and per-patch errors of profcheck output.</summary>
    public sealed record ProfcheckOutput(double Peak, double Average, double Rms, IReadOnlyList<(int Index, double DeltaE)> Patches);

    /// <summary>Reads profcheck -v2 output.</summary>
    /// <exception cref="IccProfileException">The summary line is missing.</exception>
    public static ProfcheckOutput ParseProfcheck(string output)
    {
        var m = Summary.Match(output ?? "");
        if (!m.Success) throw new IccProfileException("ArgyllCMS profile validation returned no summary");
        double P(int group) => double.Parse(m.Groups[group].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
        var patches = PatchLine.Matches(output!)
            .Select(x => (int.Parse(x.Groups[2].Value, CultureInfo.InvariantCulture), double.Parse(x.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture)))
            .ToList();
        return new ProfcheckOutput(P(1), P(2), P(3), patches);
    }
}
