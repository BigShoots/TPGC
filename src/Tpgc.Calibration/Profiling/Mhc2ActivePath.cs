using System.Globalization;

namespace Tpgc.Calibration.Profiling;

/// <summary>
/// The extra patch sets of Windows HDR MHC2 profiling, after the PGenerator+ Display Profiler:
/// the active-path characterization tail of a cLUT build (grey, axis, neutral and shadow
/// Jacobians, transform sentinels, near-black flushes, peak candidates) and the closed-loop
/// refine stages (peak candidates and refines, curve feedback). All codes are 10-bit.
/// </summary>
public static class Mhc2ActivePath
{
    public const int InputMax = 1023;

    /// <summary>Mid-grey shown before every dark row so near-black is read in a recovered panel state.</summary>
    public const int FlushCode = 256;

    /// <summary>Rows whose largest code is at or below this get a flush patch first.</summary>
    public const int FlushMaxCode = 160;

    /// <summary>Largest pre/post sentinel drift accepted in the active characterization.</summary>
    public const double SentinelDriftLimit = 0.15;

    /// <summary>Centre of the base-series peak sweep (MHC2 curves flatten near code 768; wide-gamut panels need more blue).</summary>
    public static IReadOnlyList<int> BasePeakCenter { get; } = [768, 776, 816];

    public static IReadOnlyList<int> CurveFeedbackCodes { get; } = [102, 153, 205, 256, 307, 358, 460, 563];
    public static IReadOnlyList<int> ClutFeedbackCodes { get; } = [102, 153, 205, 256, 307, 358, 460, 563, 665, 716];

    /// <summary>The curve feedback variants, in measuring order.</summary>
    public static IReadOnlyList<string> FeedbackVariants { get; } = ["Base", "R+", "G+", "B+", "R-", "G-", "B-"];

    public const string MhcCurveLabel = "ICC MHC2 Curve Feedback";
    public const string ClutCurveLabel = "ICC cLUT Curve Feedback";

    private static ProfilePatch Patch(string name, int r, int g, int b) =>
        new(Math.Clamp(r, 0, InputMax) / (double)InputMax, Math.Clamp(g, 0, InputMax) / (double)InputMax, Math.Clamp(b, 0, InputMax) / (double)InputMax, name);

    private static string C(int code) => code.ToString(CultureInfo.InvariantCulture);

    private static ProfilePatch Flush(int index) => Patch("ICC MHC2 Flush " + C(index), FlushCode, FlushCode, FlushCode);

    /// <summary>True for a row of the active-path MHC2 set (kept apart from the A2B/B2A characterization).</summary>
    public static bool IsMhc2ReadingName(string? name) =>
        name is not null && (name.StartsWith("ICC MHC2 ", StringComparison.Ordinal) || name.StartsWith("ICC Neutral Jacobian ", StringComparison.Ordinal));

    /// <summary>True for a row measured by a closed-loop stage (peak, curve or final feedback).</summary>
    public static bool IsClosedLoopMeasuredName(string? name) =>
        name is not null && (name.StartsWith("ICC MHC2 Peak ", StringComparison.Ordinal)
                             || name.StartsWith("ICC MHC2 Curve Feedback ", StringComparison.Ordinal)
                             || name.StartsWith("ICC cLUT Curve Feedback ", StringComparison.Ordinal)
                             || name.StartsWith("ICC MHC2 Final Feedback ", StringComparison.Ordinal));

    /// <summary>Splits readings into the characterization rows and the active-path MHC2 rows.</summary>
    public static (List<ProfileReading> Profile, List<ProfileReading> Mhc2) Split(IEnumerable<ProfileReading> readings)
    {
        var profile = new List<ProfileReading>();
        var mhc2 = new List<ProfileReading>();
        foreach (var r in readings) (IsMhc2ReadingName(r.Name) ? mhc2 : profile).Add(r);
        return (profile, mhc2);
    }

    /// <summary>The saved active-path rows a closed-loop refine can rebuild from (closed-loop measurements left out).</summary>
    public static List<ProfileReading> ActivePathReadings(IEnumerable<ProfileReading>? readings) =>
        (readings ?? []).Where(r => IsMhc2ReadingName(r.Name) && !IsClosedLoopMeasuredName(r.Name)).ToList();

    private static IEnumerable<ProfilePatch> Sentinels(string position) =>
        new[] { 102, 153 }.Select(code => Patch($"ICC MHC2 Active Sentinel {position} {C(code)}", code, code, code));

    /// <summary>The active Windows MHC2 characterization: sentinels, grey, axis, neutral and shadow Jacobians, sentinels.</summary>
    public static List<ProfilePatch> ActiveSteps()
    {
        int[] neutral = [0, 20, 25, 30, 35, 40, 45, 51, 61, 72, 82, 92, 102, 128, 153, 205, 256, 307, 358, 409, 460, 512, 563, 614, 665, 716, 767, 818, 870, 921, 972, 1023];
        int[] axis = [20, 62, 135, 251, 441, 648, 778, 934, 1023];
        int[] shadow = [102, 153, 205, 256, 307, 358, 460, 563, 665];
        var steps = new List<ProfilePatch>();
        int flush = 0;
        void Push(ProfilePatch p)
        {
            var (r, g, b) = p.Codes(InputMax);
            if (Math.Max(r, Math.Max(g, b)) <= FlushMaxCode) steps.Add(Flush(++flush));
            steps.Add(p);
        }
        foreach (var p in Sentinels("Pre")) Push(p);
        foreach (var code in neutral) Push(Patch("ICC MHC2 Active Grey " + C(code), code, code, code));
        foreach (var ch in "RGB")
            foreach (var code in axis)
                Push(Patch($"ICC MHC2 Active Axis {ch} {C(code)}", ch == 'R' ? code : 0, ch == 'G' ? code : 0, ch == 'B' ? code : 0));
        foreach (var ch in "RGB")
            foreach (var delta in new[] { -12, 12 })
                Push(Patch($"ICC Neutral Jacobian 0767 {ch}{(delta < 0 ? "-" : "+")}",
                    767 + (ch == 'R' ? delta : 0), 767 + (ch == 'G' ? delta : 0), 767 + (ch == 'B' ? delta : 0)));
        foreach (var code in shadow)
            foreach (var ch in "RGB")
                foreach (var delta in new[] { -4, 4 })
                    Push(Patch($"ICC MHC2 Shadow Jacobian {C(code)} {ch}{(delta < 0 ? "-" : "+")}",
                        code + (ch == 'R' ? delta : 0), code + (ch == 'G' ? delta : 0), code + (ch == 'B' ? delta : 0)));
        foreach (var p in Sentinels("Post")) Push(p);
        return steps;
    }

    /// <summary>Seven peak candidates: the centre and one step down and up per channel.</summary>
    /// <summary>The neutral patch read after each install until the applied transform holds steady.</summary>
    public const string InstallSentinelName = WindowsHdrMhc2.InstallSentinelPrefix + "153";

    public static ProfilePatch InstallSentinelStep() => Patch(InstallSentinelName, 153, 153, 153);

    public static List<ProfilePatch> PeakCandidateSteps(IReadOnlyList<int> codes, int delta = 4)
    {
        if (codes.Count != 3) throw new IccProfileException("The provisional MHC2 profile did not return a peak probe");
        if (delta <= 0) throw new IccProfileException("The MHC2 peak probe step is invalid");
        int r = codes[0], g = codes[1], b = codes[2];
        return
        [
            Patch("ICC MHC2 Peak Candidate", r, g, b),
            Patch("ICC MHC2 Peak Candidate R-", r - delta, g, b),
            Patch("ICC MHC2 Peak Candidate R+", r + delta, g, b),
            Patch("ICC MHC2 Peak Candidate G-", r, g - delta, b),
            Patch("ICC MHC2 Peak Candidate G+", r, g + delta, b),
            Patch("ICC MHC2 Peak Candidate B-", r, g, b - delta),
            Patch("ICC MHC2 Peak Candidate B+", r, g, b + delta),
        ];
    }

    /// <summary>The base-series peak sweep: a wide candidate bracket around <see cref="BasePeakCenter"/> plus seven refines.</summary>
    public static List<ProfilePatch> BasePeakCandidateSteps()
    {
        int r = BasePeakCenter[0], g = BasePeakCenter[1], b = BasePeakCenter[2];
        var steps = PeakCandidateSteps(BasePeakCenter, 16);
        steps.AddRange(
        [
            Patch("ICC MHC2 Peak Refine A", r, g, b + 8),
            Patch("ICC MHC2 Peak Refine B", r - 8, g, b),
            Patch("ICC MHC2 Peak Refine C", r + 8, g, b),
            Patch("ICC MHC2 Peak Refine D", r, g - 8, b),
            Patch("ICC MHC2 Peak Refine E", r, g + 8, b),
            Patch("ICC MHC2 Peak Refine F", r, g, b - 8),
            Patch("ICC MHC2 Peak Refine G", r - 8, g - 8, b + 8),
        ]);
        return steps;
    }

    /// <summary>The tail a Windows HDR cLUT characterization ends with.</summary>
    public static List<ProfilePatch> BaseTailSteps() => [.. ActiveSteps(), .. BasePeakCandidateSteps()];

    /// <summary>True when a build of this category and model measures the active-path tail.</summary>
    public static bool WantsBaseTail(IccCategory category, IccModel model) =>
        category.Key == "windows-hdr" && model.Family == "clut";

    /// <summary>
    /// Seven refine patches around the measured best peak: the candidate readings give a local
    /// Jacobian, and the delta within ±16 codes that lands closest to the white the profile aims at (keeping at least 80%
    /// of the centre luminance) becomes the refine centre.
    /// </summary>
    public static List<ProfilePatch> PeakRefineSteps(IReadOnlyList<ProfileReading> readings, Tpgc.Core.Color.Chromaticity? targetWhite = null)
    {
        ProfileReading? By(string name) => readings.FirstOrDefault(r => r.Name == name);
        var center = By("ICC MHC2 Peak Candidate");
        var pairs = new double[3][];
        string[] channels = ["R", "G", "B"];
        for (int c = 0; c < 3; c++)
        {
            var low = By("ICC MHC2 Peak Candidate " + channels[c] + "-");
            var high = By("ICC MHC2 Peak Candidate " + channels[c] + "+");
            if (center is null || low is null || high is null) throw new IccProfileException("The MHC2 peak candidate measurements are incomplete");
            int span = Code(high, c) - Code(low, c);
            if (span <= 0) throw new IccProfileException("The MHC2 peak candidate measurements are incomplete");
            pairs[c] = [(high.X - low.X) / span, (high.Y - low.Y) / span, (high.Z - low.Z) / span];
        }
        double[] origin = [center!.X, center.Y, center.Z];
        var white = targetWhite is { IsValid: true } xy ? xy : Tpgc.Core.Color.Illuminants.D65;
        double bestError = double.PositiveInfinity;
        int[] best = [0, 0, 0];
        for (int dr = -16; dr <= 16; dr++)
            for (int dg = -16; dg <= 16; dg++)
                for (int db = -16; db <= 16; db++)
                {
                    var xyz = new double[3];
                    for (int a = 0; a < 3; a++) xyz[a] = origin[a] + pairs[0][a] * dr + pairs[1][a] * dg + pairs[2][a] * db;
                    double sum = xyz[0] + xyz[1] + xyz[2];
                    if (!(sum > 0) || xyz[1] < origin[1] * 0.80) continue;
                    double dx = xyz[0] / sum - white.X, dy = xyz[1] / sum - white.Y;
                    double error = Math.Sqrt(dx * dx + dy * dy) + 1e-8 * (Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db));
                    if (error < bestError)
                    {
                        bestError = error;
                        best = [dr, dg, db];
                    }
                }
        int r = center.RCode + best[0], g = center.GCode + best[1], b = center.BCode + best[2];
        return
        [
            Patch("ICC MHC2 Peak Refine A", r, g, b),
            Patch("ICC MHC2 Peak Refine B", r - 1, g, b),
            Patch("ICC MHC2 Peak Refine C", r + 1, g, b),
            Patch("ICC MHC2 Peak Refine D", r, g - 1, b),
            Patch("ICC MHC2 Peak Refine E", r, g + 1, b),
            Patch("ICC MHC2 Peak Refine F", r, g, b - 1),
            Patch("ICC MHC2 Peak Refine G", r, g, b + 1),
        ];
    }

    private static int Code(ProfileReading r, int channel) => channel switch { 0 => r.RCode, 1 => r.GCode, _ => r.BCode };

    /// <summary>The feedback codes of a label: the cLUT corridor also probes 665 and 716.</summary>
    public static IReadOnlyList<int> FeedbackCodes(string label) => label.Contains("cLUT", StringComparison.Ordinal) ? ClutFeedbackCodes : CurveFeedbackCodes;

    /// <summary>
    /// Curve feedback patches of one variant ("" for Base, or "R+", "R-" ...), with flushes before dark
    /// codes and, when <paramref name="includePeak"/>, the full-white final feedback patch.
    /// </summary>
    public static List<ProfilePatch> CurveFeedbackSteps(string label, string variant, bool includePeak)
    {
        string namePart = variant.Length > 0 ? variant + (variant.EndsWith('+') || variant.EndsWith('-') ? " " : "+ ") : "Base ";
        var steps = new List<ProfilePatch>();
        int flush = 0;
        foreach (var code in FeedbackCodes(label))
        {
            if (code <= FlushMaxCode) steps.Add(Flush(++flush));
            steps.Add(Patch(label + " " + namePart + C(code), code, code, code));
        }
        if (includePeak) steps.Add(Patch("ICC MHC2 Final Feedback " + (variant.Length > 0 ? variant + "+" : "Base"), InputMax, InputMax, InputMax));
        return steps;
    }

    private static bool HasFeedback(IEnumerable<ProfileReading> readings, IEnumerable<string> variants)
    {
        var names = readings.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var list = variants.ToList();
        foreach (var label in new[] { MhcCurveLabel, ClutCurveLabel })
            foreach (var variant in list)
                foreach (var code in FeedbackCodes(label))
                    if (!names.Contains($"{label} {variant} {C(code)}")) return false;
        return new[] { "Base", "R+", "G+", "B+" }.All(v => names.Contains("ICC MHC2 Final Feedback " + v));
    }

    /// <summary>True when the positive curve feedback (Base, R+, G+, B+ for both labels, and the final feedback) is all measured.</summary>
    public static bool HasPositiveCurveFeedback(IEnumerable<ProfileReading> readings) => HasFeedback(readings, ["Base", "R+", "G+", "B+"]);

    /// <summary>True when every curve feedback variant, positive and negative, is measured.</summary>
    public static bool HasCompleteCurveFeedback(IEnumerable<ProfileReading> readings) => HasFeedback(readings, FeedbackVariants);

    /// <summary>
    /// Checks the pre/post transform sentinels of an active characterization: both present, lit,
    /// and within <see cref="SentinelDriftLimit"/> of each other. Throws with the reason otherwise.
    /// </summary>
    public static void VerifySentinelDrift(IReadOnlyList<ProfileReading> readings)
    {
        foreach (var code in new[] { 102, 153 })
        {
            var pre = readings.FirstOrDefault(r => r.Name == "ICC MHC2 Active Sentinel Pre " + C(code));
            var post = readings.FirstOrDefault(r => r.Name == "ICC MHC2 Active Sentinel Post " + C(code));
            if (pre is null || post is null)
                throw new IccProfileException($"The active characterization is missing its transform sentinels at code {C(code)}. Measure the active characterization again.");
            if (!(pre.Y > 0) || !(post.Y > 0))
                throw new IccProfileException($"The transform sentinels at code {C(code)} returned no light. Measure the active characterization again.");
            double drift = Math.Abs(post.Y - pre.Y) / pre.Y;
            if (drift > SentinelDriftLimit)
                throw new IccProfileException(FormattableString.Invariant(
                    $"The measured response drifted during the active characterization: neutral code {code} moved from Y {pre.Y:0.0000} to {post.Y:0.0000} cd/m2 ({Math.Round(drift * 100):0}%). Let the display settle and measure the series again."));
        }
    }
}
