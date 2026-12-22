using System.Text.Json.Serialization;

namespace Tpgc.Calibration.Profiling;

/// <summary>One grey-ladder reading taken through the profile being tuned.</summary>
public sealed record FineTuneReading
{
    public string Name { get; init; } = "";
    public int RCode { get; init; }
    public int GCode { get; init; }
    public int BCode { get; init; }

    /// <summary>The largest code of the depth the codes are in (255, 1023 ...).</summary>
    public int InputMax { get; init; } = 1023;

    /// <summary>Measured XYZ in cd/m2.</summary>
    public double X { get; init; }

    public double Y { get; init; }
    public double Z { get; init; }

    /// <summary>True when the read failed; the reading is then skipped.</summary>
    public bool Error { get; init; }

    /// <summary>
    /// The HDR mastering peak in cd/m2 the ladder was sent with. The first positive value among the
    /// readings is the mastering level of the BT.2390 target; 1000 when none is given.
    /// </summary>
    public double? MaxLuma { get; init; }
}

/// <summary>One colour patch reading taken through the profile being tuned.</summary>
public sealed record FineTuneColorReading
{
    public string Name { get; init; } = "";

    /// <summary>Target chromaticity x.</summary>
    public double TargetX { get; init; }

    /// <summary>Target chromaticity y.</summary>
    public double TargetY { get; init; }

    /// <summary>
    /// Target luminance relative to the reference white: the HDR mastering peak in HDR, the profile
    /// white in SDR. A reading without it is skipped.
    /// </summary>
    public double? TargetYn { get; init; }

    /// <summary>The HDR reference the relative target is scaled by; 1000 when not given.</summary>
    public double? MaxLuma { get; init; }

    /// <summary>Measured XYZ in cd/m2.</summary>
    public double X { get; init; }

    public double Y { get; init; }
    public double Z { get; init; }
    public bool Error { get; init; }
}

/// <summary>A fine-tune pass: the profile to tune and the readings taken through it.</summary>
public sealed record FineTuneRequest
{
    public Tpgc.Core.Color.Chromaticity? TargetWhite { get; init; }

    /// <summary>Full path of the profile the readings were taken through. It is never modified.</summary>
    public required string ParentPath { get; init; }

    /// <summary>Grey-ladder readings. At least 8 valid neutral readings are needed.</summary>
    public IReadOnlyList<FineTuneReading> Readings { get; init; } = [];

    /// <summary>Optional colour patch readings for local cLUT and MHC2 matrix corrections.</summary>
    public IReadOnlyList<FineTuneColorReading> ColorReadings { get; init; } = [];

    /// <summary>Share of each measured correction applied per pass, limited to 0.1 to 1.</summary>
    public double Damping { get; init; } = 0.5;

    /// <summary>
    /// SDR target transfer override: srgb, gamma22, gamma24 or bt1886. When null the transfer is
    /// read from the profile's validation sidecar, then its measurements sidecar, then its description.
    /// </summary>
    public string? TargetTransfer { get; init; }

    /// <summary>
    /// Explicit output stem (no ".icc"), overwritten on every pass of a session. When null or
    /// invalid a new "&lt;stem&gt;-FineTuned", "-FineTuned-2" ... name is chosen.
    /// </summary>
    public string? OutputStem { get; init; }

    /// <summary>Session id (8 to 64 of A-Z, a-z, 0-9, _ and -) that keeps the best measured pass.</summary>
    public string? SessionId { get; init; }

    /// <summary>The pass number within the session, recorded with the kept checkpoint.</summary>
    public int Pass { get; init; }

    /// <summary>
    /// Grey convergence tolerance in ΔE ITP. When positive and every level is within it (and the
    /// colour mean is within <see cref="TargetColorDe"/>) the profile is left untouched.
    /// </summary>
    public double TargetDe { get; init; }

    /// <summary>Colour convergence tolerance as a mean ΔE2000; 0 or less ignores colour.</summary>
    public double TargetColorDe { get; init; } = 2.0;
}

/// <summary>One grey level of a pass: its target, what was measured and the correction derived.</summary>
public sealed record FineTuneLevel
{
    /// <summary>Drive level in percent.</summary>
    public double Pct { get; init; }

    public double TargetNits { get; init; }
    public double MeasuredNits { get; init; }

    /// <summary>True inside the HDR rolloff, where only the white balance is corrected.</summary>
    public bool Rolloff { get; init; }

    /// <summary>ΔE ITP against the target (inside the rolloff: against D65 at the measured luminance).</summary>
    public double DeItp { get; init; }

    /// <summary>The undamped per-channel gains.</summary>
    public double[] Gains { get; init; } = [];

    /// <summary>Luminance error before the tune, in percent.</summary>
    public double BeforeErrPct { get; init; }

    /// <summary>Luminance error predicted after the damped correction, in percent.</summary>
    public double PredictedErrPct { get; init; }
}

/// <summary>One colour patch of a pass.</summary>
public sealed record FineTuneColorLevel
{
    public string Name { get; init; } = "";
    public double TargetNits { get; init; }
    public double MeasuredNits { get; init; }

    [JsonPropertyName("de2000")]
    public double De2000 { get; init; }

    public double[] Gains { get; init; } = [];

    /// <summary>ΔE2000 predicted after the MHC2 residual matrix, when one was applied.</summary>
    [JsonPropertyName("predicted_de2000")]
    public double? PredictedDe2000 { get; init; }

    /// <summary>ΔE2000 after the MHC2 matrix alone, for patches that also got a cLUT edit.</summary>
    [JsonPropertyName("post_matrix_de2000")]
    public double? PostMatrixDe2000 { get; init; }
}

/// <summary>The grey errors of the profile the readings were taken through, by region.</summary>
public sealed record FineTuneBeforeDe
{
    public double? InrangeMean { get; init; }
    public double? InrangeMax { get; init; }
    public double? RolloffMean { get; init; }
    public double? RolloffMax { get; init; }
}

/// <summary>The colour errors (ΔE2000) of the chromatic patches used.</summary>
public sealed record FineTuneColorDe
{
    public double Mean { get; init; }
    public double Max { get; init; }
    public int Patches { get; init; }
}

/// <summary>The ArgyllCMS profcheck fit of the parent and the tuned profile.</summary>
public sealed record FineTuneSelfCheck
{
    public double BeforeAvg { get; init; }
    public double? BeforePeak { get; init; }
    public double AfterAvg { get; init; }
    public double? AfterPeak { get; init; }
    public string Note { get; init; } = "";
}

/// <summary>Average and peak ΔE00 read from one profcheck run; either may be missing.</summary>
public sealed record FineTuneProfileFit(double? Average, double? Peak);

/// <summary>
/// The outcome of a fine-tune pass. Status is "ok" or "error" (then only <see cref="Message"/> is
/// meaningful). Saved next to the tuned profile as "&lt;file&gt;.finetune.json".
/// </summary>
public sealed record FineTuneResult
{
    public string Status { get; init; } = "ok";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    /// <summary>True when every level was already within tolerance; the profile was not changed.</summary>
    public bool Converged { get; init; }

    /// <summary>The written profile's file name (the parent's when converged).</summary>
    public string File { get; init; } = "";

    /// <summary>The parent profile's file name.</summary>
    public string Parent { get; init; } = "";

    /// <summary>mhc2-hdr, mhc2-sdr, b2a-hdr or b2a-sdr.</summary>
    public string Mode { get; init; } = "";

    /// <summary>The SDR transfer the targets used; null in HDR.</summary>
    public string? TargetTransfer { get; init; }

    /// <summary>Where the transfer came from: request, validation, measurements, description or default.</summary>
    public string? TargetTransferSource { get; init; }

    /// <summary>True when the characterization's primaries allowed per-channel correction.</summary>
    public bool? ChromaCapable { get; init; }

    /// <summary>The largest grey ΔE ITP.</summary>
    public double WorstDe { get; init; }

    public FineTuneBeforeDe BeforeDe { get; init; } = new();
    public FineTuneColorDe? ColorDe { get; init; }

    /// <summary>The score the session uses to choose the kept pass (lower is better).</summary>
    public double SelectionScore { get; init; }

    public int? SessionBestPass { get; init; }
    public double? SessionBestWorstDe { get; init; }
    public double? SessionBestScore { get; init; }

    /// <summary>Number of grey levels used.</summary>
    public int? ReadsUsed { get; init; }

    public double? Damping { get; init; }
    public double? MaxCorrectionPct { get; init; }
    public double? MeanCorrectionPct { get; init; }

    /// <summary>The grey levels by drive level.</summary>
    public IReadOnlyList<FineTuneLevel> Levels { get; init; } = [];

    /// <summary>The colour patches in reading order.</summary>
    public IReadOnlyList<FineTuneColorLevel> ColorLevels { get; init; } = [];

    /// <summary>The residual matrix applied to MHC2, row by row, or null.</summary>
    [JsonPropertyName("mhc2_matrix_correction")]
    public double[][]? Mhc2MatrixCorrection { get; init; }

    [JsonPropertyName("selfcheck")]
    public FineTuneSelfCheck? SelfCheck { get; init; }

    /// <summary>The pass number of the request.</summary>
    [JsonIgnore]
    public int Pass { get; init; }

    /// <summary>Full path of the written profile, or null when nothing was written.</summary>
    [JsonIgnore]
    public string? OutputPath { get; init; }

    /// <summary>True when this pass's measured profile is the session's kept checkpoint.</summary>
    [JsonIgnore]
    public bool Kept => SessionBestPass is { } best && best == Pass;

    /// <summary>The colour patches with the largest ΔE2000 first.</summary>
    public IReadOnlyList<FineTuneColorLevel> TopColorPatches(int count) =>
        ColorLevels.OrderByDescending(l => l.De2000).Take(Math.Max(0, count)).ToList();

    /// <summary>An error result.</summary>
    public static FineTuneResult Failure(string message) => new() { Status = "error", Message = message };
}

/// <summary>The outcome of promoting a session's best measured pass.</summary>
public sealed record FineTuneFinalizeResult
{
    public string Status { get; init; } = "ok";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }

    /// <summary>The promoted profile's file name.</summary>
    public string File { get; init; } = "";

    public int? BestPass { get; init; }
    public double? BestWorstDe { get; init; }
    public FineTuneBeforeDe? BestBeforeDe { get; init; }
    public FineTuneColorDe? BestColorDe { get; init; }
    public double? BestScore { get; init; }

    /// <summary>The file name of the profile that was measured in the kept pass.</summary>
    public string? MeasuredProfile { get; init; }

    /// <summary>An error result.</summary>
    public static FineTuneFinalizeResult Failure(string message) => new() { Status = "error", Message = message };
}

/// <summary>Whether a profile can be fine-tuned and how its ladder should be measured.</summary>
/// <param name="Tunable">It embeds its characterization (targ) and has a B2A0 cLUT or an MHC2 tag.</param>
/// <param name="TuneMode">"hdr10" or "sdr": the signal to measure the ladder in.</param>
/// <param name="TuneColor">Colour patches can be used (same as <paramref name="Tunable"/>).</param>
/// <param name="HasClut">It has a B2A0 table.</param>
/// <param name="HasMhc2">It has an MHC2 tag.</param>
public sealed record FineTuneCapability(bool Tunable, string TuneMode, bool TuneColor, bool HasClut, bool HasMhc2)
{
    /// <summary>
    /// An HDR profile with a cLUT but no MHC2 is not applied by the operating system's HDR path,
    /// so its passes are measured through the patch window's own conversion of the profile's cLUT.
    /// Everything else is measured with the operating system applying the profile.
    /// </summary>
    public bool MeasuresThroughOwnClut => TuneMode != "sdr" && HasClut && !HasMhc2;
}

/// <summary>
/// Checks one profile against a characterization .ti3 (ArgyllCMS profcheck in production).
/// Returns null when the check is unavailable.
/// </summary>
public delegate Task<FineTuneProfileFit?> IccFineTuneProfileCheck(string ti3Path, string profilePath, CancellationToken cancellationToken);
