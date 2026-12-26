using System.Globalization;
using Tpgc.Calibration.Lut;

namespace Tpgc.Calibration.Automation;

/// <summary>The built-in setups for LG OLEDs, and how far a job has moved from the setup or recipe it came from.</summary>
public static class AutomationReference
{
    public const string QueueId = "reference-settings";
    public const string QueueName = "Reference settings";

    private static readonly (string Id, string Signal, string Mode, string Name)[] Setups =
    [
        ("dv-filmmaker", "dv", "dolbyVisionFilmMaker", "Dolby Vision Filmmaker"),
        ("dv-cinema", "dv", "dolbyVisionCinemaBright", "Dolby Vision Cinema Home"),
        ("hdr-filmmaker", "hdr10", "hdrFilmMaker", "HDR10 Filmmaker"),
        ("hdr-cinema", "hdr10", "hdrCinema", "HDR10 Cinema"),
        ("sdr-filmmaker", "sdr", "filmMaker", "SDR Filmmaker"),
        ("sdr-cinema", "sdr", "cinema", "SDR Cinema"),
    ];

    /// <summary>The control a TV uses for its panel light has one of these names; a job stores none of them.</summary>
    public static readonly string[] PanelLightKeys = ["backlight", "oledLight", "oledPixelBrightness"];

    /// <summary>A fresh queue with all six setups.</summary>
    public static AutomationQueue Queue(string displayType = "", string meterProfile = "") => new()
    {
        Id = QueueId, Name = QueueName, Jobs = [.. Setups.Select(s => Job(s.Id, displayType, meterProfile)!)],
    };

    /// <summary>One reference setup, or null for an unknown id.</summary>
    public static AutomationJob? Job(string id, string displayType = "", string meterProfile = "")
    {
        var setup = Setups.FirstOrDefault(s => s.Id == id);
        if (setup.Id is null) return null;
        bool sdr = setup.Signal == "sdr", hdr = setup.Signal == "hdr10", dv = setup.Signal == "dv";
        var gamma = sdr ? id == "sdr-cinema" ? "2.2" : "bt1886" : "st2084";
        var job = New(setup.Signal, setup.Mode, setup.Name);
        job.Template = id;
        job.ApplyToAllInputs = true;
        // Dolby Vision has no Advanced level; Thorough is the same setup.
        job.Level = dv ? CalibrationLevels.Thorough : CalibrationLevels.Advanced;
        job.DarkDetail = true;
        job.ShadowFix = hdr || dv;
        job.Lut = "finetune";
        job.Gamma = gamma;
        job.Settings = PictureDefaults(setup.Signal, gamma);
        job.PanelValue = id == "sdr-filmmaker" ? 95 : 100;
        job.DisplayType = displayType;
        job.MeterProfile = meterProfile;
        if (sdr) job.Quality.Limits = AutomationSeries.Keys.ToDictionary(k => k, _ => new AutomationLimit(2, 3));
        job.ManualChecks = ["TruMotion: verify Off in the TV menu."];
        job.Notes = "LG OLED starting settings. Check supported controls for this TV and mode. "
            + (sdr ? "Fixed panel brightness; actual white is measured, not a promised 100-nit result. "
                : hdr ? "Check Dynamic Tone Mapping is Off after reset. " : "DV gamut and tone mapping are decoder-managed. ")
            + "Check TruMotion, AI Brightness, Motion Eye Care, Expression Enhancer and ambient-light processing are Off where available; Near Black Detail 0. "
            + "Real Cinema is Off for measurement; use On for 24p viewing afterwards.";
        return job;
    }

    /// <summary>A new job with the defaults of its signal.</summary>
    public static AutomationJob New(string signal, string pictureMode, string name)
    {
        var job = new AutomationJob { Name = name, PictureMode = pictureMode };
        SetSignal(job, signal);
        job.Settings = PictureDefaults(signal, job.Gamma);
        job.Quality.Limits = AutomationSeries.Keys.ToDictionary(k => k, _ => new AutomationLimit(2, 5));
        job.ApplyLevel();
        return job;
    }

    /// <summary>Targets and output a signal starts with.</summary>
    public static void SetSignal(AutomationJob job, string signal)
    {
        job.Signal = signal;
        (job.Gamma, job.Gamut) = signal switch { "sdr" => ("bt1886", "bt709"), "hlg" => ("hlg", "p3d65"), _ => ("st2084", "p3d65") };
        (job.ColorFormat, job.FullRange, job.BitDepth) = signal == "dv" ? ("rgb", true, 8) : ("ycc444", false, 10);
        if (signal == "hlg") job.AutoCal = false;
        if (signal != "sdr") job.PanelToTarget = false;
        job.PanelValue = signal == "sdr" ? 80 : 100;
        if (signal is not ("sdr" or "hlg") && CalibrationLevels.CanTuneAfter(job.Lut)) job.Lut = "finetune";
        job.ApplyLevel();
    }

    /// <summary>The picture settings calibrations are built on.</summary>
    public static SortedDictionary<string, string> PictureDefaults(string signal, string gamma)
    {
        bool sdr = signal == "sdr";
        var settings = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["brightness"] = "50", ["contrast"] = sdr ? "85" : "100", ["blackLevel"] = "auto", ["sharpness"] = "0", ["color"] = "50", ["tint"] = "0",
            ["peakBrightness"] = sdr ? "off" : "high",
        };
        foreach (var key in new[] { "dynamicContrast", "dynamicColor", "superResolution", "noiseReduction", "mpegNoiseReduction", "smoothGradation", "realCinema", "energySaving" })
            settings[key] = "off";
        // Dolby Vision's gamut and tone mapping belong to its decoder.
        if (signal != "dv") settings["colorGamut"] = "auto";
        if (sdr && TvGamma(gamma) is { } tv) settings["gamma"] = tv;
        if (signal == "hdr10") settings["hdrDynamicToneMapping"] = "off";
        return settings;
    }

    /// <summary>The TV's own gamma setting for a target, or null when it has none.</summary>
    public static string? TvGamma(string target) => target switch { "2.2" => "medium", "2.4" => "high1", "bt1886" => "high2", _ => null };

    // Fields that change the result. Workflow choices, the name and what comes from the meter are left
    // out: a badge that lights up on every job someone added a sweep to would say nothing.
    private static readonly (string Name, Func<AutomationJob, object?> Get)[] Fields =
    [
        ("Signal", j => j.SignalLabel), ("Picture mode", j => j.PictureMode), ("Gamma", j => j.Gamma), ("Gamut", j => j.Gamut),
        ("White x", j => j.WhiteX), ("White y", j => j.WhiteY), ("Target ΔE", j => j.AutoCal ? j.TargetDeltaE : 0.5),
        ("Colour format", j => j.ColorFormat), ("Full range", j => j.FullRange), ("Bit depth", j => j.BitDepth), ("Patch window", j => j.PatchWindow),
        ("Patch delay", j => j.DelayMs), ("Settle time", j => j.SettleSeconds), ("Panel brightness", j => j.PanelToTarget ? $"{j.PanelTarget} cd/m²" : j.PanelValue),
        ("Panel protection off", j => j.PanelProtectionOff), ("Dark Detail", j => j.DarkDetail), ("Shadow Fix", j => j.ShadowFix),
        ("3D LUT", j => j.Lut), ("Lattice", j => j.Lut == "lattice" ? j.Lattice : ""), ("Fine tune after", j => j.TuneAfter),
    ];

    /// <summary>
    /// The differences between a job and the setup or recipe it was made from. Null when there is
    /// nothing to compare it with; empty when they match.
    /// </summary>
    public static (string Source, bool IsRecipe, IReadOnlyList<string> Lines)? Drift(AutomationJob job, IEnumerable<AutomationJob> recipes)
    {
        AutomationJob? from;
        string source;
        if (job.SourceRecipe is { } id)
        {
            // A recipe deleted since then leaves nothing to compare with.
            if ((from = recipes.FirstOrDefault(r => r.Id == id)) is null) return null;
            source = $"the “{from.Name}” recipe";
        }
        else if (job.Template is { } template && (from = Job(template)) is not null) source = $"the {from.Name} reference settings";
        else return null;

        static string Text(object? v) => v switch { null or "" => "unset", bool b => b ? "on" : "off", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => v.ToString()! };
        var lines = Fields.Select(f => (f.Name, Was: Text(f.Get(from)), Now: Text(f.Get(job)))).Where(f => f.Was != f.Now)
            .Select(f => $"{f.Name}: {f.Was} → {f.Now}").ToList();
        foreach (var key in from.Settings.Keys.Union(job.Settings.Keys).Except(PanelLightKeys).Order(StringComparer.Ordinal))
        {
            var (was, now) = (Text(from.Settings.GetValueOrDefault(key)), Text(job.Settings.GetValueOrDefault(key)));
            if (was != now) lines.Add($"{key}: {was} → {now}");
        }
        return (source, job.SourceRecipe is not null, lines);
    }
}
