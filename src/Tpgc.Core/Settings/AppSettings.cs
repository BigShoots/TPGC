using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tpgc.Core.Settings;

/// <summary>What the user last chose. Saved as JSON in the per-user data folder.</summary>
public sealed class AppSettings
{
    /// <summary>Id of the selected pattern generator: builtin, pgenerator, madtpg or lg.</summary>
    public string Generator { get; set; } = "builtin";

    /// <summary>Display the built-in generator uses, by name. Null means not chosen yet.</summary>
    public string? BuiltInDisplay { get; set; }

    public bool BuiltInFullscreen { get; set; } = true;

    /// <summary>Address of the PGenerator used as a network generator.</summary>
    public string? PGeneratorAddress { get; set; }

    /// <summary>Address of the computer running madTPG. Null means search the local network.</summary>
    public string? MadTpgAddress { get; set; }

    /// <summary>Address of the LG TV last connected to.</summary>
    public string? LgAddress { get; set; }

    /// <summary>ArgyllCMS display type selector last used with the meter.</summary>
    public string? MeterDisplayType { get; set; }

    /// <summary>Correction file last used with the meter.</summary>
    public string? MeterCorrection { get; set; }

    public int PatchWindowPercent { get; set; } = 10;

    /// <summary>Time to wait after a patch appears before reading it, in milliseconds.</summary>
    public int SettleMilliseconds { get; set; } = 500;

    /// <summary>Peak luminance HDR10 content is assumed mastered for, in cd/m2; targets above the display peak roll off from it.</summary>
    public double HdrMasteringPeakNits { get; set; } = 1000;
}

/// <summary>Loads and saves <see cref="AppSettings"/>. Saving replaces the file in one step.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _path;

    public SettingsStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "settings.json");
    }

    public string FilePath => _path;

    /// <summary>Reads the settings. A missing or damaged file gives the defaults.</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new AppSettings();
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
        File.Move(temporary, _path, overwrite: true);
    }
}
