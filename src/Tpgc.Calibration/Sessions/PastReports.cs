using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Sessions;

/// <summary>A before/after report that was made earlier.</summary>
public sealed record PastReport
{
    public DateTimeOffset Made { get; init; }
    public SignalMode Signal { get; init; }
    public string PictureMode { get; init; } = "";
    public string Display { get; init; } = "";

    /// <summary>True when the report also has the readings from before the calibration.</summary>
    public bool Before { get; init; }
}

/// <summary>
/// The Full Auto Cal reports kept in the data folder. Each one is kept twice, scored with the luminance
/// error and for the colour alone, so it can be opened either way.
/// </summary>
public sealed class PastReports(string folder)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private string Name(PastReport report) => Path.Combine(folder,
        report.Made.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + report.Signal.ToString().ToLowerInvariant());

    public string PathOf(PastReport report, bool includeLuminance) => Name(report) + (includeLuminance ? "-luminance.html" : "-colour.html");

    public void Save(PastReport report, string withLuminance, string colourOnly)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(PathOf(report, true), withLuminance);
        File.WriteAllText(PathOf(report, false), colourOnly);
        // Last, so a report that was only half written is not listed.
        File.WriteAllText(Name(report) + ".json", JsonSerializer.Serialize(report, Options));
    }

    /// <summary>The reports that can still be opened, newest first.</summary>
    public IReadOnlyList<PastReport> List()
    {
        if (!Directory.Exists(folder)) return [];
        var reports = new List<PastReport>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<PastReport>(File.ReadAllText(file), Options) is { } report
                    && File.Exists(PathOf(report, true)) && File.Exists(PathOf(report, false))) reports.Add(report);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                // One unreadable file does not hide the others.
            }
        }
        return reports.OrderByDescending(r => r.Made).ToList();
    }
}
