using System.Text.Json;
using System.Text.Json.Serialization;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Sessions;

/// <summary>One Pre-Cal series of a Full Auto Cal: its report key and label, and the saved run that holds its readings.</summary>
public sealed record PreCalRun(string Key, string Label, string RunId);

/// <summary>
/// The Pre-Cal ("before") side of a Full Auto Cal report, kept in the data folder so a restart
/// during the run still gives a before/after report. The readings themselves are the saved runs.
/// </summary>
public sealed record FullAutoCalPreCal
{
    public const string FileName = "full-autocal-precal.json";

    /// <summary>How long a saved Pre-Cal is offered for: a long 3D LUT run plus a restart.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(48);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public DateTimeOffset Measured { get; init; }
    public SignalMode Signal { get; init; }

    /// <summary>The TV picture mode the run calibrates, when known.</summary>
    public string PictureMode { get; init; } = "";

    public IReadOnlyList<PreCalRun> Runs { get; init; } = [];

    /// <summary>True when it belongs to a Full Auto Cal in this signal mode and is recent enough to report.</summary>
    public bool Matches(SignalMode signal, DateTimeOffset now) =>
        Signal == signal && Runs.Count > 0 && now - Measured >= TimeSpan.Zero && now - Measured <= MaxAge;

    /// <summary>Writes the record into the data folder, replacing the previous one in one step.</summary>
    public void Save(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, FileName);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The saved record, or null when there is none or it cannot be read.</summary>
    public static FullAutoCalPreCal? Load(string dataDirectory)
    {
        var path = Path.Combine(dataDirectory, FileName);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<FullAutoCalPreCal>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Removes the saved record (once its report is written, or when a new Pre-Cal replaces it).</summary>
    public static void Delete(string dataDirectory)
    {
        try
        {
            File.Delete(Path.Combine(dataDirectory, FileName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A stale file is only offered for MaxAge and only for its own signal mode.
        }
    }
}
