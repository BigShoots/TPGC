using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tpgc.Calibration.Lut;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Automation;

/// <summary>Average and highest error a sweep may have.</summary>
public sealed record AutomationLimit(double Average, double Maximum);

/// <summary>What the after readings have to meet.</summary>
public sealed class AutomationQuality
{
    public bool Enabled { get; set; }
    /// <summary>Measure first, and apply to all inputs only when every sweep passes.</summary>
    public bool Enforce { get; set; }
    public Dictionary<string, AutomationLimit> Limits { get; set; } = [];
}

/// <summary>One TV setup of a queue: what to select, what to set, what to run and what to aim for.</summary>
public sealed class AutomationJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    /// <summary>"sdr", "hdr10", "hlg" or "dv".</summary>
    public string Signal { get; set; } = "sdr";
    public string PictureMode { get; set; } = "";

    public bool BeforeReadings { get; set; }
    public bool AutoCal { get; set; } = true;
    public bool ApplyToAllInputs { get; set; }
    public bool AfterReadings { get; set; }
    public List<string> BeforeSeries { get; set; } = [.. AutomationSeries.Keys];
    public List<string> AfterSeries { get; set; } = [.. AutomationSeries.Keys];

    /// <summary>Switch off the TV's static brightness limiter while measuring.</summary>
    public bool PanelProtectionOff { get; set; }
    public string Level { get; set; } = CalibrationLevels.Standard;
    public bool DarkDetail { get; set; }
    public bool ShadowFix { get; set; }
    /// <summary>"finetune", "thorough", "matrix", "skeleton", "hybrid3", "hybrid5", "hybrid9" or "lattice".</summary>
    public string Lut { get; set; } = "finetune";
    public string Lattice { get; set; } = "cube5";
    public bool TuneAfter { get; set; }

    public string Gamma { get; set; } = "bt1886";
    public string Gamut { get; set; } = "bt709";
    /// <summary>"d65", "d93", "d60", "d50" or "custom".</summary>
    public string White { get; set; } = "d65";
    public double WhiteX { get; set; } = 0.3127;
    public double WhiteY { get; set; } = 0.3290;
    public double TargetDeltaE { get; set; } = 0.5;

    public string DisplayType { get; set; } = "";
    public string MeterProfile { get; set; } = "";

    /// <summary>"rgb", "ycc444" or "ycc422".</summary>
    public string ColorFormat { get; set; } = "ycc444";
    public bool FullRange { get; set; }
    public int BitDepth { get; set; } = 10;
    public int PatchWindow { get; set; } = 10;
    public int DelayMs { get; set; } = 1000;
    public int SettleSeconds { get; set; } = 8;

    /// <summary>True adjusts the panel light until 100% white reaches <see cref="PanelTarget"/> (SDR).</summary>
    public bool PanelToTarget { get; set; }
    public int PanelValue { get; set; } = 80;
    public double PanelTarget { get; set; } = 100;

    /// <summary>TV picture settings to enforce, by key.</summary>
    public SortedDictionary<string, string> Settings { get; set; } = new(StringComparer.Ordinal);
    public List<string> ManualChecks { get; set; } = [];
    public string Notes { get; set; } = "";
    public AutomationQuality Quality { get; set; } = new();

    /// <summary>The reference setup or the saved recipe this job was made from.</summary>
    public string? Template { get; set; }
    public string? SourceRecipe { get; set; }

    [JsonIgnore]
    public SignalMode Mode => Signal switch
    {
        "hdr10" => SignalMode.Hdr10,
        "hlg" => SignalMode.Hlg,
        "dv" => SignalMode.DolbyVision,
        _ => SignalMode.Sdr,
    };

    [JsonIgnore]
    public string SignalLabel => Signal switch { "hdr10" => "HDR10", "hlg" => "HLG", "dv" => "Dolby Vision", _ => "SDR" };

    [JsonIgnore]
    public CalibrationLevels.LutPlan Plan => Signal == "dv" ? new("", false, false) : CalibrationLevels.Plan(Lut, TuneAfter);

    /// <summary>True when the calibration ends with the Tone Mapping Shadow Fix. In Dolby Vision the level decides, also in jobs saved before the fix existed.</summary>
    [JsonIgnore]
    public bool RunsShadowFix => AutoCal && (Signal == "dv" ? CalibrationLevels.For(Mode, Level)?.ShadowFix == true : Signal == "hdr10" && ShadowFix);

    /// <summary>Puts the options of the level in place; Advanced leaves them as they are.</summary>
    public void ApplyLevel()
    {
        Level = CalibrationLevels.Normalize(Level, Mode);
        if (CalibrationLevels.For(Mode, Level) is not { } preset) return;
        (DarkDetail, ShadowFix, TuneAfter) = (preset.DarkDetail, preset.ShadowFix, false);
        if (preset.Lut.Length > 0) Lut = preset.Lut;
    }

    public AutomationJob Copy(bool newId = true)
    {
        var copy = AutomationJson.Clone(this);
        if (newId) copy.Id = Guid.NewGuid().ToString("N")[..12];
        return copy;
    }

    /// <summary>"Before readings → 1D LUT + Matrix 3D LUT + Fine tune → After readings".</summary>
    public string Steps()
    {
        var steps = new List<string>();
        if (BeforeReadings) steps.Add("Before readings");
        if (AutoCal)
        {
            var plan = Plan;
            steps.Add(Signal == "dv" ? "1D LUT + DV profile + Shadow fix"
                : $"1D LUT + {MethodLabel(plan.Method)} 3D LUT" + (plan.Tune ? plan.IsThorough ? " + Thorough fine tune" : " + Fine tune" : ""));
        }
        if (AfterReadings) steps.Add("After readings");
        return steps.Count > 0 ? string.Join(" → ", steps) : "Settings only";
    }

    internal static string MethodLabel(string method) => method switch
    {
        "skeleton" => "Skeleton", "hybrid3" => "Hybrid 3³", "hybrid5" => "Hybrid 5³", "hybrid9" => "Hybrid 9³", "lattice" => "Lattice", _ => "Matrix",
    };

    /// <summary>What is wrong with the job, or null when it can run.</summary>
    public string? Problem()
    {
        if (Name.Trim().Length == 0) return "Enter a job name.";
        if (PictureMode.Length == 0) return "Choose a picture mode.";
        if (AutoCal && Signal == "hlg") return "AutoCal is not available in HLG. Clear AutoCal or choose another signal.";
        if (!BeforeReadings && !AutoCal && !AfterReadings) return "Choose at least one workflow step.";
        if (BeforeReadings && BeforeSeries.Count == 0) return "Choose at least one sweep for Before Readings.";
        if (AfterReadings && AfterSeries.Count == 0) return "Choose at least one sweep for After Readings.";
        if (!(WhiteX is > 0.01 and < 0.9 && WhiteY is > 0.01 and < 0.9 && WhiteX + WhiteY < 1)) return "Enter a valid target white point.";
        if (!(TargetDeltaE is >= 0.1 and <= 10)) return "The target ΔE has to be between 0.1 and 10.";
        if (PanelToTarget && !(PanelTarget is >= 1 and <= 10000)) return "Enter a setup luminance between 1 and 10000 cd/m².";
        if (!PanelToTarget && PanelValue is < 0 or > 100) return "The panel brightness has to be between 0 and 100.";
        if (Quality is { Enabled: true, Enforce: true } && !AfterReadings) return "Enforcing quality limits needs After Readings.";
        return null;
    }
}

/// <summary>The sweeps a job can measure before and after.</summary>
public static class AutomationSeries
{
    public static readonly string[] Keys = ["21", "classic", "sat"];
    public static string Label(string key) => key switch { "21" => "Greyscale", "classic" => "ColorChecker", "sat" => "Saturation", _ => key };
}

public sealed class AutomationQueue
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "TV calibration queue";
    /// <summary>Leave the last calibrated mode selected; otherwise go back to where the TV was.</summary>
    public bool KeepLast { get; set; }
    public List<AutomationJob> Jobs { get; set; } = [];
}

/// <summary>The steps of a job, in the order they run.</summary>
public enum AutomationStage
{
    Select,
    Settings,
    Before,
    Reset,
    PanelLight,
    Calibrate,
    ApplyAll,
    After,
    Save,
}

public static class AutomationStages
{
    public static string Label(AutomationStage stage) => stage switch
    {
        AutomationStage.Select => "Selecting this job’s signal and picture mode",
        AutomationStage.Settings => "Applying TV settings",
        AutomationStage.Before => "Before readings",
        AutomationStage.Reset => "Resetting calibration and reapplying settings",
        AutomationStage.PanelLight => "Setting 100% white luminance",
        AutomationStage.Calibrate => "Calibrating",
        AutomationStage.ApplyAll => "Applying calibration to all inputs",
        AutomationStage.After => "After readings",
        _ => "Saving job results",
    };

    /// <summary>The steps this job has. Enforced limits are checked before anything reaches other inputs.</summary>
    public static IReadOnlyList<AutomationStage> For(AutomationJob job)
    {
        var stages = new List<AutomationStage> { AutomationStage.Select, AutomationStage.Settings };
        if (job.BeforeReadings) stages.Add(AutomationStage.Before);
        if (job.AutoCal) stages.AddRange([AutomationStage.Reset, AutomationStage.PanelLight, AutomationStage.Calibrate]);
        bool apply = job.AutoCal && job.ApplyToAllInputs, afterFirst = job.Quality is { Enabled: true, Enforce: true } && job.AfterReadings;
        if (apply && !afterFirst) stages.Add(AutomationStage.ApplyAll);
        if (job.AfterReadings) stages.Add(AutomationStage.After);
        if (apply && afterFirst) stages.Add(AutomationStage.ApplyAll);
        stages.Add(AutomationStage.Save);
        return stages;
    }
}

public enum AutomationCheckLevel { Ok, Note, Warning, Error }

/// <summary>One readiness or settings check. <paramref name="Job"/> is the job's index, or null for the equipment.</summary>
public sealed record AutomationCheck(string Name, AutomationCheckLevel Level, string Message, int? Job = null, string Requested = "", string Reported = "");

/// <summary>The figures of one measured sweep, and the saved session run that holds its readings.</summary>
public sealed record AutomationSeriesResult(string Key, string Label, bool Before, double? Average, double? Maximum, string? Worst,
    string? RunId, double? Peak = null, double? Black = null, string Formula = "", List<AutomationChart>? Charts = null);

/// <summary>A chart picture in the folder of its run.</summary>
public sealed record AutomationChart(string File, string Title);

public enum AutomationStatus { Idle, Checking, Running, Paused, Interrupted, Stopping, Completing, Stopped, Failed, Complete, CompleteWithWarnings }

public sealed class AutomationRunJob
{
    public AutomationJob Job { get; set; } = new();
    /// <summary>"waiting", "running", "complete", "complete-with-warnings", "failed", "stopped" or "interrupted".</summary>
    public string Status { get; set; } = "waiting";
    public List<AutomationStage> Done { get; set; } = [];
    public Dictionary<string, double> StageSeconds { get; set; } = [];
    public string? Failure { get; set; }
    public AutomationStage? FailedAt { get; set; }
    public List<string> Warnings { get; set; } = [];
    public List<AutomationCheck> Checks { get; set; } = [];
    public List<AutomationSeriesResult> Results { get; set; } = [];
    public bool Lut1d { get; set; }
    public bool Lut3d { get; set; }
    public double? GreyDeltaE { get; set; }
    public double? Peak { get; set; }
    public string Summary { get; set; } = "";
    public bool? QualityPassed { get; set; }
    /// <summary>The report of this job, in the folder of its run.</summary>
    public string? Report { get; set; }
    public DateTimeOffset? Finished { get; set; }

    [JsonIgnore]
    public bool IsComplete => Status.StartsWith("complete", StringComparison.Ordinal);
}

public sealed record AutomationLogEntry(DateTimeOffset Time, AutomationCheckLevel Level, int? Job, string Message);

public sealed class AutomationRun
{
    public string Id { get; set; } = "";
    public string QueueName { get; set; } = "";
    public bool KeepLast { get; set; }
    /// <summary>A readiness check only; nothing was calibrated.</summary>
    public bool CheckOnly { get; set; }
    public AutomationStatus Status { get; set; } = AutomationStatus.Checking;
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Finished { get; set; }
    public int? ActiveJob { get; set; }
    public AutomationStage? Stage { get; set; }
    public DateTimeOffset? StageStarted { get; set; }
    public string? Failure { get; set; }
    /// <summary>The TV or generator could not be put back; Stop tries again.</summary>
    public bool CleanupRequired { get; set; }
    public List<AutomationRunJob> Jobs { get; set; } = [];
    public List<AutomationCheck> Checks { get; set; } = [];
    public List<AutomationLogEntry> Log { get; set; } = [];
    public List<string> Warnings { get; set; } = [];

    [JsonIgnore]
    public bool IsLive => Status is AutomationStatus.Checking or AutomationStatus.Running or AutomationStatus.Paused
        or AutomationStatus.Interrupted or AutomationStatus.Stopping or AutomationStatus.Completing;

    [JsonIgnore]
    public (int Done, int Total) StageCount => (Jobs.Sum(j => j.Done.Count), Jobs.Sum(j => AutomationStages.For(j.Job).Count));

    /// <summary>"3 jobs · 2 complete · 1 not run", for batches of two or more.</summary>
    public string Tally()
    {
        if (Jobs.Count < 2) return "";
        int complete = Jobs.Count(j => j.IsComplete), incomplete = Jobs.Count(j => j.Status is "failed" or "stopped" or "interrupted");
        int warned = Jobs.Count(j => j.Warnings.Count > 0), running = Jobs.Count(j => j.Status == "running"), waiting = Jobs.Count - complete - incomplete - running;
        var parts = new List<string> { $"{Jobs.Count} jobs" };
        if (complete > 0) parts.Add($"{complete} complete");
        if (incomplete > 0) parts.Add($"{incomplete} incomplete");
        if (running > 0) parts.Add($"{running} running");
        if (waiting > 0) parts.Add($"{waiting} not run");
        if (warned > 0) parts.Add($"{warned} with warnings");
        return string.Join(" · ", parts);
    }

    /// <summary>The line a run has in the history list.</summary>
    public string Title()
    {
        var names = string.Join(", ", Jobs.Select(j => j.Job.Name));
        var jobs = Jobs.Count > 1 ? $"{Jobs.Count} jobs: {names}" : names.Length > 0 ? names : QueueName;
        if (Jobs.Count == 1 && !CheckOnly && string.Join(" + ", new[] { Jobs[0].Lut1d ? "1D" : "", Jobs[0].Lut3d ? "3D" : "" }.Where(t => t.Length > 0)) is { Length: > 0 } luts)
            jobs += $" ({luts})";
        var parts = new List<string> { Created.ToLocalTime().ToString("MMM d, HH:mm", CultureInfo.CurrentCulture) };
        if (CheckOnly) parts.Add("Readiness check");
        parts.Add(jobs);
        parts.Add(StatusText(Status));
        if (Jobs.Count == 1 && Jobs[0].GreyDeltaE is { } de) parts.Add(string.Create(CultureInfo.InvariantCulture, $"ΔE ITP {de:0.00}"));
        return string.Join(" · ", parts);
    }

    public static string StatusText(AutomationStatus status) => status switch
    {
        AutomationStatus.CompleteWithWarnings => "complete with warnings",
        _ => status.ToString().ToLowerInvariant(),
    };
}

/// <summary>How automation files are written, and copies made.</summary>
public static class AutomationJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
    public static bool Same<T>(T a, T b) => JsonSerializer.Serialize(a, Options) == JsonSerializer.Serialize(b, Options);
}
