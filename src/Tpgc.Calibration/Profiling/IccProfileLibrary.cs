using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Profiling;

/// <summary>The settings a profile was built with; saved with its measurements so a later run can rebuild it.</summary>
public sealed record IccBuildConfig
{
    public Tpgc.Core.Color.Chromaticity? TargetWhite { get; init; }

    public string Name { get; init; } = "";
    public string ProfileType { get; init; } = "sdr";
    public string ProfileModel { get; init; } = "clut";

    /// <summary>Table resolution: low, medium, high or ultra.</summary>
    public string ProfileQuality { get; init; } = "high";

    /// <summary>Patch preset: small, medium, large or custom.</summary>
    public string Quality { get; init; } = "medium";

    public string CalibrationMode { get; init; } = "vcgt";
    public string TargetTransfer { get; init; } = "srgb";
    public string IccVersion { get; init; } = "auto";
    public Cicp? Cicp { get; init; }
    public int B2aGrid { get; init; } = 65;

    /// <summary>Expected meter noise in percent, or null for the ArgyllCMS default.</summary>
    public double? AvgDeviation { get; init; }

    public PatchSetSettings PatchSettings { get; init; } = new();
    public string MeterName { get; init; } = "";
    public string PatternProvider { get; init; } = "";

    /// <summary>16 hex digits naming the display, meter and generator setup; readings with the same one can be reused.</summary>
    public string ReuseSignature { get; init; } = "";

    /// <summary>
    /// The Windows HDR MHC2 build stage: "" for a plain build, or mhc2-seed, mhc2-provisional,
    /// mhc2-feedback-provisional or mhc2-final for the steps of the active-path series.
    /// </summary>
    [JsonIgnore]
    public string Stage { get; init; } = "";

    /// <summary>
    /// Readings measured through the active Windows HDR path (names starting "ICC MHC2 " or
    /// "ICC Neutral Jacobian "), which then own the MHC2 fit, or null to fit MHC2 from the main readings.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<ProfileReading>? Mhc2Readings { get; init; }

    /// <summary>The provenance contract of <see cref="Mhc2Readings"/>; a final build requires the current one.</summary>
    public string? Mhc2FeedbackContract { get; init; }

    public IccCategory Category => IccCatalog.Category(ProfileType);
    public IccModel Model => IccCatalog.Model(ProfileModel);
}

/// <summary>The readings a profile was built from, saved as "&lt;file&gt;.measurements.json".</summary>
public sealed record SavedMeasurements
{
    public string Status { get; init; } = "ok";
    public DateTimeOffset Created { get; init; }
    public string Profile { get; init; } = "";
    public string ProfileType { get; init; } = "";
    public string ReuseSignature { get; init; } = "";
    public string SignalMode { get; init; } = "";
    public IccBuildConfig? BuildConfig { get; init; }
    public IReadOnlyList<ProfileReading> Readings { get; init; } = [];

    /// <summary>The active-path MHC2 readings of a Windows HDR build, or null.</summary>
    public IReadOnlyList<ProfileReading>? Mhc2Readings { get; init; }
}

/// <summary>A profile in the history list.</summary>
public sealed record IccProfileEntry
{
    public required string Name { get; init; }
    public long Size { get; init; }
    public DateTimeOffset Modified { get; init; }
    public bool HasValidation { get; init; }
    public bool HasMeasurements { get; init; }
    public bool HasClut { get; init; }
    public bool HasMhc2 { get; init; }
    public bool HasMatrix { get; init; }
    public bool HasVcgt { get; init; }

    /// <summary>"sdr" or "hdr10".</summary>
    public string SignalMode { get; init; } = "sdr";

    /// <summary>True for a fine-tuned profile (its name says so or it has a fine-tune record).</summary>
    public bool FineTuned { get; init; }

    /// <summary>True when the profile embeds its characterization and has a stage a fine-tune could edit.</summary>
    public bool Tunable { get; init; }

    /// <summary>True when the profile can be turned into a 3D LUT: a BToA cLUT or matrix/TRC tags.</summary>
    public bool CanConvert => HasClut || HasMatrix;
}

/// <summary>
/// The folder of ICC profiles the Display Profiler builds. Each profile can have a .ti3
/// characterization, a .validation.json self-check and a .measurements.json with its readings.
/// </summary>
public sealed partial class IccProfileLibrary
{
    public IccProfileLibrary(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory = directory;
    }

    public string Directory { get; }

    [GeneratedRegex(@"^[A-Za-z0-9._()-]+\.icc$", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileName();

    [GeneratedRegex(@"[^A-Za-z0-9._ -]+")]
    private static partial Regex Unsafe();

    /// <summary>True when the name is a plain profile file name (no folders).</summary>
    public static bool IsProfileName(string? name) => !string.IsNullOrEmpty(name) && ProfileName().IsMatch(name) && !name.Contains("..");

    /// <summary>The full path of a stored profile, or null when the name is not valid or the file is missing.</summary>
    public string? PathOf(string name)
    {
        if (!IsProfileName(name)) return null;
        var path = Path.Combine(Directory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Lists the profiles, newest first. Empty files left by an interrupted build are skipped.</summary>
    public IReadOnlyList<IccProfileEntry> List()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var list = new List<IccProfileEntry>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.icc"))
        {
            var name = Path.GetFileName(path);
            if (!IsProfileName(name)) continue;
            var info = new FileInfo(path);
            if (info.Length <= 0) continue;
            Dictionary<string, byte[]> tags;
            try
            {
                tags = IccFile.TagMap(File.ReadAllBytes(path));
            }
            catch (Exception error) when (error is IccProfileException or IOException or UnauthorizedAccessException)
            {
                tags = [];
            }
            bool clut = tags.ContainsKey("B2A0"), mhc2 = tags.ContainsKey("MHC2");
            list.Add(new IccProfileEntry
            {
                Name = name,
                Size = info.Length,
                Modified = info.LastWriteTimeUtc,
                HasValidation = File.Exists(path + ".validation.json"),
                HasMeasurements = File.Exists(path + ".measurements.json"),
                HasClut = clut,
                HasMhc2 = mhc2,
                HasMatrix = tags.ContainsKey("rXYZ") && tags.ContainsKey("gXYZ") && tags.ContainsKey("bXYZ") && tags.ContainsKey("rTRC"),
                HasVcgt = tags.ContainsKey("vcgt"),
                SignalMode = tags.Count > 0 ? IccFile.SignalMode(tags) : "sdr",
                FineTuned = name.Contains("-FineTuned", StringComparison.OrdinalIgnoreCase) || File.Exists(path + ".finetune.json"),
                Tunable = tags.ContainsKey("targ") && (clut || mhc2),
            });
        }
        return list.OrderByDescending(e => e.Modified).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>The saved self-check of a profile, or null.</summary>
    public IccValidation? ReadValidation(string name)
    {
        if (PathOf(name) is not { } path || !File.Exists(path + ".validation.json")) return null;
        try
        {
            return IccValidation.FromJson(File.ReadAllText(path + ".validation.json"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The saved readings of a profile, or null.</summary>
    public SavedMeasurements? ReadMeasurements(string name)
    {
        if (PathOf(name) is not { } path) return null;
        return ReadMeasurementsFile(path + ".measurements.json");
    }

    private static SavedMeasurements? ReadMeasurementsFile(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024 * 1024) return null;
            var saved = JsonSerializer.Deserialize<SavedMeasurements>(File.ReadAllText(path), IccValidation.Json);
            return saved is { Status: "ok" } ? saved : null;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The saved readings with the given signature that have the most patches, for reuse in a new run,
    /// or null when no stored profile was measured with the same setup.
    /// </summary>
    public SavedMeasurements? FindReusable(string signature)
    {
        if (string.IsNullOrEmpty(signature) || !System.IO.Directory.Exists(Directory)) return null;
        SavedMeasurements? best = null;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.icc.measurements.json")
                     .OrderByDescending(f => File.GetLastWriteTimeUtc(f)))
        {
            var profile = file[..^".measurements.json".Length];
            if (!File.Exists(profile)) continue;
            var saved = ReadMeasurementsFile(file);
            if (saved is null || !string.Equals(saved.ReuseSignature, signature, StringComparison.OrdinalIgnoreCase)) continue;
            if (best is null || saved.Readings.Count > best.Readings.Count) best = saved;
        }
        return best;
    }

    /// <summary>Deletes a profile with its self-check, readings and .ti3.</summary>
    /// <exception cref="FileNotFoundException">The profile is not in the folder.</exception>
    public void Delete(string name)
    {
        var path = PathOf(name) ?? throw new FileNotFoundException("ICC profile not found");
        File.Delete(path);
        foreach (var extra in new[] { path + ".validation.json", path + ".measurements.json", path + ".finetune.json", Path.ChangeExtension(path, ".ti3") })
        {
            if (File.Exists(extra)) File.Delete(extra);
        }
    }

    /// <summary>A file-name stem from a profile name: unsafe characters become "_", spaces "_", at most 80 characters.</summary>
    public static string SafeBaseName(string? name)
    {
        var cleaned = Unsafe().Replace(name ?? "", "_").Trim(' ', '.', '_', '-').Replace(' ', '_');
        if (cleaned.Length == 0) cleaned = "TPGC_display_profile";
        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }

    /// <summary>"&lt;stem&gt;-&lt;category suffix&gt;-&lt;model&gt;.icc", e.g. "Living_Room-SDR-XYZ-cLUT-matrix.icc".</summary>
    public static string ProfileFileName(string name, IccCategory category, IccModel model)
    {
        var modelPart = Regex.Replace(Unsafe().Replace(model.ShortLabel, "-").Trim('-', ' ').Replace(' ', '-'), "-+", "-");
        return $"{SafeBaseName(name)}-{category.FileSuffix}-{modelPart}.icc";
    }

    /// <summary>The name, numbered "_(1)", "_(2)" ... when a file of that name exists, so history is never replaced.</summary>
    public string UniqueFileName(string fileName)
    {
        var candidate = fileName;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (int n = 1; File.Exists(Path.Combine(Directory, candidate)); n++)
        {
            candidate = string.Create(CultureInfo.InvariantCulture, $"{stem}_({n}){extension}");
        }
        return candidate;
    }
}
