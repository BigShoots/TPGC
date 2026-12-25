using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Tpgc.Calibration.Profiling;

/// <summary>What one closed-loop build stage produced.</summary>
/// <param name="FileName">The profile written by the stage.</param>
/// <param name="PeakCodes">The proposed neutral shoulder drive (mhc2-provisional).</param>
/// <param name="FeedbackProfiles">The temporary feedback profiles by key (mhc2-feedback-provisional).</param>
/// <param name="FeedbackContract">The response provenance contract of the feedback profiles.</param>
public sealed record Mhc2StageBuild(
    string FileName,
    IReadOnlyList<int>? PeakCodes = null,
    IReadOnlyDictionary<string, string>? FeedbackProfiles = null,
    string? FeedbackContract = null);

/// <summary>The hardware and builder side of a closed-loop MHC2 refine.</summary>
public interface IMhc2ClosedLoopHost
{
    /// <summary>The white the profile was made for; null is D65.</summary>
    Tpgc.Core.Color.Chromaticity? TargetWhite { get; }

    /// <summary>
    /// Builds the profile of a stage (mhc2-seed, mhc2-provisional, mhc2-feedback-provisional or
    /// mhc2-final) from the saved characterization and the active-path rows measured so far.
    /// <paramref name="feedbackContract"/> is the provenance the feedback-provisional build returned;
    /// the final build must carry it, earlier stages get null.
    /// </summary>
    Task<Mhc2StageBuild> BuildAsync(string stage, IReadOnlyList<ProfileReading> mhc2Readings, string? feedbackContract, CancellationToken token);

    /// <summary>Installs a profile and waits until it is applied. <paramref name="clut"/> asks for the profile's own cLUT instead of system handling.</summary>
    Task InstallAsync(string file, bool clut, CancellationToken token);

    /// <summary>Measures patches through the applied profile, returning one reading per patch in order.</summary>
    Task<IReadOnlyList<ProfileReading>> MeasureAsync(IReadOnlyList<ProfilePatch> patches, string label, CancellationToken token);

    /// <summary>Removes an intermediate profile. Failures are ignored.</summary>
    Task DeleteAsync(string file);

    /// <summary>A status line for the user.</summary>
    void Status(string message);
}

/// <summary>The closed-loop refine's outcome.</summary>
public sealed record Mhc2ClosedLoopResult(string FileName, IReadOnlyList<ProfileReading> Mhc2Readings);

/// <summary>
/// Closed-loop Windows HDR MHC2 refine after the PGenerator+ flow: a null MHC2 seed and a peak
/// probe are built from the saved characterization, the neutral shoulder is measured through the
/// seed and refined, then thirteen temporary feedback profiles are applied in turn to measure the
/// MHC2 and cLUT curve response before the final profile is built from everything measured.
/// </summary>
public static class Mhc2ClosedLoop
{
    /// <summary>The response provenance the feedback profiles must carry.</summary>
    public const string FeedbackContract = "signed-independent-v1";

    /// <summary>The minimum saved characterization: readings with the five anchors and active-path rows.</summary>
    public const int MinimumReadings = 16;

    public const int MinimumMhc2Readings = 48;

    /// <summary>The feedback profile keys the provisional build must return.</summary>
    public static IReadOnlyList<string> FeedbackKeys { get; } =
        ["base", "R", "G", "B", "R_minus", "G_minus", "B_minus", "clut_R", "clut_G", "clut_B", "clut_R_minus", "clut_G_minus", "clut_B_minus"];

    private sealed record FeedbackStage(string Label, string Variant, bool IncludePeak, string ProfileKey, bool Clut, string Description);

    private static readonly FeedbackStage[] MhcPositive =
    [
        new(Mhc2ActivePath.MhcCurveLabel, "", true, "base", false, "The Windows MHC2 base verification"),
        new(Mhc2ActivePath.MhcCurveLabel, "R", true, "R", false, "The Windows MHC2 red feedback probe"),
        new(Mhc2ActivePath.MhcCurveLabel, "G", true, "G", false, "The Windows MHC2 green feedback probe"),
        new(Mhc2ActivePath.MhcCurveLabel, "B", true, "B", false, "The Windows MHC2 blue feedback probe"),
    ];

    private static readonly FeedbackStage[] MhcNegative =
    [
        new(Mhc2ActivePath.MhcCurveLabel, "R-", false, "R_minus", false, "The Windows MHC2 negative red feedback probe"),
        new(Mhc2ActivePath.MhcCurveLabel, "G-", false, "G_minus", false, "The Windows MHC2 negative green feedback probe"),
        new(Mhc2ActivePath.MhcCurveLabel, "B-", false, "B_minus", false, "The Windows MHC2 negative blue feedback probe"),
    ];

    private static readonly FeedbackStage[] ClutPositive =
    [
        new(Mhc2ActivePath.ClutCurveLabel, "", false, "base", true, "The cLUT base verification"),
        new(Mhc2ActivePath.ClutCurveLabel, "R", false, "clut_R", true, "The cLUT red feedback probe"),
        new(Mhc2ActivePath.ClutCurveLabel, "G", false, "clut_G", true, "The cLUT green feedback probe"),
        new(Mhc2ActivePath.ClutCurveLabel, "B", false, "clut_B", true, "The cLUT blue feedback probe"),
    ];

    private static readonly FeedbackStage[] ClutNegative =
    [
        new(Mhc2ActivePath.ClutCurveLabel, "R-", false, "clut_R_minus", true, "The cLUT negative red feedback probe"),
        new(Mhc2ActivePath.ClutCurveLabel, "G-", false, "clut_G_minus", true, "The cLUT negative green feedback probe"),
        new(Mhc2ActivePath.ClutCurveLabel, "B-", false, "clut_B_minus", true, "The cLUT negative blue feedback probe"),
    ];

    /// <summary>Consecutive install sentinel reads agree when they differ by at most this fraction.</summary>
    public const double SentinelTolerance = 0.03;

    /// <summary>The wait between install sentinel reads.</summary>
    public static readonly TimeSpan SentinelInterval = TimeSpan.FromSeconds(20);

    /// <summary>How long the install sentinel may keep moving before the run stops.</summary>
    public static readonly TimeSpan SentinelDeadline = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Reads the install sentinel until three reads in a row agree within
    /// <see cref="SentinelTolerance"/>. A generator can report the transform ready while it is still
    /// changing; a stable transform reads well inside 3% while the failure reads near 2x.
    /// </summary>
    /// <param name="readSentinel">Measures the install sentinel patch and returns its luminance.</param>
    /// <param name="wait">Waits between reads.</param>
    /// <param name="elapsed">Time since the check started.</param>
    public static async Task VerifyTransformSettledAsync(
        Func<CancellationToken, Task<double>> readSentinel, Func<TimeSpan, CancellationToken, Task> wait, Func<TimeSpan> elapsed, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(readSentinel);
        ArgumentNullException.ThrowIfNull(wait);
        ArgumentNullException.ThrowIfNull(elapsed);
        double? previous = null;
        int stablePairs = 0;
        while (true)
        {
            double y = await readSentinel(token);
            if (!(y > 0)) throw new IccProfileException("The install sentinel read returned no light. Check the meter position and the patch window, then retry.");
            if (previous is { } last)
            {
                double drift = Math.Abs(y - last) / Math.Max(last, 1e-6);
                stablePairs = drift <= SentinelTolerance ? stablePairs + 1 : 0;
                if (stablePairs >= 2) return;
            }
            previous = y;
            if (elapsed() >= SentinelDeadline)
                throw new IccProfileException("The applied profile transform did not settle: repeated neutral sentinel reads kept moving more than 3%. Wait for Windows to finish applying the profile, then retry.");
            await wait(SentinelInterval, token);
        }
    }

    /// <summary>Why saved measurements cannot drive a closed-loop refine, or empty when they can.</summary>
    public static string MeasurementProblem(IReadOnlyList<ProfileReading> readings, IReadOnlyList<ProfileReading> mhc2Readings, int inputMax)
    {
        bool anchors;
        try
        {
            var rows = ProfileData.Normalize(readings.Where(r => r.Name != IccMeasurement.MetadataWhiteName), 0, inputMax);
            anchors = rows.Count >= MinimumReadings && ProfileData.HasAnchors(rows);
        }
        catch (IccProfileException)
        {
            anchors = false;
        }
        return anchors && Mhc2ActivePath.ActivePathReadings(mhc2Readings).Count >= MinimumMhc2Readings ? ""
            : "This profile has no saved characterization. Closed-loop refinement rebuilds from the original measurements saved with the profile.";
    }

    /// <summary>
    /// Whether a rebuild of saved measurements can go straight to the final closed-loop build: a
    /// Windows HDR cLUT profile with calibration, saved from a closed-loop run (current feedback
    /// provenance) with every MHC2 and cLUT response probe measured. Otherwise a rebuild would fit
    /// MHC2 from the characterization alone and lose the measured refinement.
    /// </summary>
    public static bool CanRebuildFinal(IccBuildConfig config, SavedMeasurements saved)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(saved);
        return config.ProfileType == "windows-hdr"
            && config.CalibrationMode == "profile"
            && config.Model.Family == "clut"
            && saved.BuildConfig?.Mhc2FeedbackContract == FeedbackContract
            && saved.Mhc2Readings is { Count: >= MinimumMhc2Readings } mhc2
            && Mhc2ActivePath.HasCompleteCurveFeedback(mhc2);
    }

    /// <summary>The closed-loop profile name for a parent profile file: its stem with "-ClosedLoop".</summary>
    public static string OutputName(string parentFile)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(parentFile ?? "");
        stem = System.Text.RegularExpressions.Regex.Replace(stem, @"-ClosedLoop(?:-\d+)?$", "");
        return stem + "-ClosedLoop";
    }

    /// <summary>
    /// Runs the refine on the caller's context, so a UI host can update its view from every call.
    /// Intermediate profiles are removed whether it succeeds or not; the final
    /// profile is kept. Throws <see cref="IccProfileException"/> when a stage comes back incomplete.
    /// </summary>
    public static async Task<Mhc2ClosedLoopResult> RunAsync(IMhc2ClosedLoopHost host, IReadOnlyList<ProfileReading> savedMhc2, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(host);
        var mhc2 = Mhc2ActivePath.ActivePathReadings(savedMhc2);
        var intermediates = new List<string>();
        try
        {
            host.Status("Closed-loop Fine Tune: building a null MHC2 seed from the saved characterization...");
            var seed = await host.BuildAsync("mhc2-seed", [], null, token);
            intermediates.Add(seed.FileName);

            host.Status("Null MHC2 seed ready. Building the peak probe profile...");
            var provisional = await host.BuildAsync("mhc2-provisional", mhc2, null, token);
            intermediates.Add(provisional.FileName);
            if (provisional.PeakCodes is not { Count: 3 } peakCodes)
                throw new IccProfileException("The peak probe build did not propose a neutral shoulder drive.");

            host.Status("Peak probe profile built. Measuring the proposed neutral shoulder...");
            await host.InstallAsync(seed.FileName, clut: false, token);
            var peak = await MeasureStageAsync(host, Mhc2ActivePath.PeakCandidateSteps(peakCodes), "MHC2 peak probes", "The Windows MHC2 peak probes", token);
            mhc2.AddRange(peak);

            host.Status("Peak response measured. Refining the neutral shoulder...");
            var refine = await MeasureStageAsync(host, Mhc2ActivePath.PeakRefineSteps(peak, host.TargetWhite), "MHC2 peak refinement", "The Windows MHC2 peak refinement", token);
            mhc2.AddRange(refine);

            host.Status("Building the provisional final MHC2 profile for applied-path verification...");
            var feedback = await host.BuildAsync("mhc2-feedback-provisional", mhc2, null, token);
            intermediates.Add(feedback.FileName);
            if (feedback.FeedbackContract != FeedbackContract)
                throw new IccProfileException("The provisional build did not return current active-path response provenance.");
            var profiles = feedback.FeedbackProfiles;
            if (profiles is null || FeedbackKeys.Any(k => !profiles.TryGetValue(k, out var f) || string.IsNullOrEmpty(f)))
                throw new IccProfileException("The provisional build did not create the final MHC2 feedback profiles.");
            foreach (var file in profiles.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                if (!intermediates.Contains(file, StringComparer.OrdinalIgnoreCase)) intermediates.Add(file);

            // Positive feedback already measured (both labels) resumes at the negative probes.
            var mhcStages = Mhc2ActivePath.HasPositiveCurveFeedback(mhc2) ? MhcNegative : [.. MhcPositive, .. MhcNegative];
            host.Status(mhcStages[0].Variant.Length == 0
                ? "Applying the provisional final MHC2 profile for closed-loop verification..."
                : "Applying the first negative MHC2 response probe...");
            await RunFeedbackAsync(host, mhcStages, profiles, mhc2, token);
            var clutStages = Mhc2ActivePath.HasPositiveCurveFeedback(mhc2) ? ClutNegative : [.. ClutPositive, .. ClutNegative];
            await RunFeedbackAsync(host, clutStages, profiles, mhc2, token);

            host.Status("Windows MHC2 and cLUT responses verified. Building the final ICC profile...");
            var final = await host.BuildAsync("mhc2-final", mhc2, feedback.FeedbackContract, token);
            intermediates.RemoveAll(f => string.Equals(f, final.FileName, StringComparison.OrdinalIgnoreCase));
            return new Mhc2ClosedLoopResult(final.FileName, mhc2);
        }
        finally
        {
            foreach (var file in intermediates)
            {
                try { await host.DeleteAsync(file); }
                catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static async Task RunFeedbackAsync(IMhc2ClosedLoopHost host, IEnumerable<FeedbackStage> stages, IReadOnlyDictionary<string, string> profiles, List<ProfileReading> mhc2, CancellationToken token)
    {
        foreach (var stage in stages)
        {
            await host.InstallAsync(profiles[stage.ProfileKey], stage.Clut, token);
            var steps = Mhc2ActivePath.CurveFeedbackSteps(stage.Label, stage.Variant, stage.IncludePeak);
            mhc2.AddRange(await MeasureStageAsync(host, steps, stage.Description.Replace("The ", "", StringComparison.Ordinal).Replace("Windows ", "", StringComparison.Ordinal), stage.Description, token));
        }
    }

    private static async Task<List<ProfileReading>> MeasureStageAsync(IMhc2ClosedLoopHost host, List<ProfilePatch> steps, string label, string description, CancellationToken token)
    {
        var readings = await host.MeasureAsync(steps, label, token);
        if (readings.Count != steps.Count) throw new IccProfileException(description + " is incomplete.");
        // Flush rows are kept with the rest; the builder leaves them out of every fit.
        return [.. readings];
    }
}
