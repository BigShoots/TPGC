using System.Text.Json;
using System.Text.Json.Serialization;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Sessions;

/// <summary>One measured patch as it is kept on disk.</summary>
public sealed record SessionReading
{
    public string Name { get; init; } = "";
    public SeriesStepKind Kind { get; init; }
    public double? StimulusPercent { get; init; }
    public double? SaturationPercent { get; init; }

    /// <summary>The signal level the patch code carries (8-bit 10% is 10.196%), when it differs from the stimulus; judged at this level.</summary>
    public double? SignalPercent { get; init; }

    /// <summary>The nominal slot of a custom greyscale step, when it has one.</summary>
    public double? NominalPercent { get; init; }

    /// <summary>
    /// The range the patch codes were authored in. New runs always write it; null in older files,
    /// which wrote only Limited (null there means full range, or unknown for an HCFR export).
    /// </summary>
    public SignalRange? Range { get; init; }

    /// <summary>HDR mastering peak sent with the patch, in cd/m²; null in SDR and older files.</summary>
    public double? MaxLuminance { get; init; }

    public double R { get; init; }
    public double G { get; init; }
    public double B { get; init; }
    public int InputMax { get; init; } = 255;
    public int WindowPercent { get; init; }

    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }

    /// <summary>True when the patch drives light but read exactly zero after its retries; X, Y and Z are then 0 and it has no chromaticity.</summary>
    public bool? MeasuredZero { get; init; }

    /// <summary>What the meter read when X, Y and Z were replaced (an OLED black stored as zero); null otherwise.</summary>
    public double? RawX { get; init; }
    public double? RawY { get; init; }
    public double? RawZ { get; init; }

    public double? TargetX { get; init; }
    public double? TargetY { get; init; }
    public double? TargetRelativeLuminance { get; init; }
    public double? TargetLuminance { get; init; }

    public bool IsWhiteReference { get; init; }
    public bool IsBlackReference { get; init; }
    public DateTimeOffset Time { get; init; }

    /// <summary>Preserves the authored patch and the meter sample in the session format.</summary>
    public static SessionReading FromReading(SeriesReading reading) => new()
    {
        Name = reading.Step.Name,
        Kind = reading.Step.Kind,
        StimulusPercent = reading.Step.StimulusPercent,
        SaturationPercent = reading.Step.SaturationPercent,
        SignalPercent = reading.Step.SignalPercent,
        NominalPercent = reading.Step.NominalPercent,
        Range = reading.Step.Patch.Range,
        MaxLuminance = reading.Step.Patch.Signal == SignalMode.Sdr ? null : reading.Step.Patch.MaxLuminance,
        R = reading.Step.Patch.R,
        G = reading.Step.Patch.G,
        B = reading.Step.Patch.B,
        InputMax = reading.Step.Patch.InputMax,
        WindowPercent = reading.Step.Patch.WindowPercent,
        X = reading.Measurement.X,
        Y = reading.Measurement.Y,
        Z = reading.Measurement.Z,
        MeasuredZero = reading.MeasuredZero ? true : null,
        RawX = reading.RawMeasurement?.X,
        RawY = reading.RawMeasurement?.Y,
        RawZ = reading.RawMeasurement?.Z,
        TargetX = reading.Step.TargetChromaticity?.X,
        TargetY = reading.Step.TargetChromaticity?.Y,
        TargetRelativeLuminance = reading.Step.TargetRelativeLuminance,
        TargetLuminance = reading.Step.TargetLuminance,
        IsWhiteReference = reading.Step.IsWhiteReference,
        IsBlackReference = reading.Step.IsBlackReference,
        Time = reading.Measurement.Time,
    };
}

/// <summary>A measurement run as it is kept on disk.</summary>
public sealed record SessionRecord
{
    /// <summary>File name without extension; set when the record is saved.</summary>
    public string Id { get; init; } = "";

    public string Title { get; init; } = "";

    /// <summary>The calibration session the run belongs to (runs between two "new session" choices); empty in older files.</summary>
    public string Session { get; init; } = "";

    /// <summary>Series type: greyscale, colors, saturations, colorchecker or custom.</summary>
    public string Type { get; init; } = "";

    public SignalMode Signal { get; init; }
    public DateTimeOffset Started { get; init; }
    public double DurationSeconds { get; init; }
    public bool Completed { get; init; }

    /// <summary>Name of the pattern generator used.</summary>
    public string Generator { get; init; } = "";

    /// <summary>Model of the meter used.</summary>
    public string Meter { get; init; } = "";

    /// <summary>Free text from the user.</summary>
    public string Notes { get; init; } = "";

    /// <summary>
    /// The patch set the run was measured with (<see cref="MeasurementSeries.Key"/>: "hcfr", "sg96",
    /// "satcl" and so on), kept apart from the title so a renamed run keeps its meaning; null in older files.
    /// </summary>
    public string? SeriesKey { get; init; }

    /// <summary>
    /// For a run read from an HCFR file: the HCFR measurement group it came from ("grayscale",
    /// "nearBlack", "nearWhite", "saturations", "colorChecker" or "freeMeasurements"); null otherwise.
    /// </summary>
    public string? HcfrGroup { get; init; }

    /// <summary>For a run read from an HCFR file: the analysis preferences the file carried; null otherwise.</summary>
    public ChcPreferences? HcfrPreferences { get; init; }

    /// <summary>For a run read from an HCFR file: the generator RGB range it recorded ("limited" or "full"); null otherwise.</summary>
    public string? HcfrRange { get; init; }

    public IReadOnlyList<SessionReading> Readings { get; init; } = [];

    /// <summary>
    /// This run with the readings of a partial re-read merged in: a patch read again replaces its old
    /// reading (matched by name), and a patch the run did not have is added.
    /// </summary>
    public SessionRecord Merge(IEnumerable<SessionReading> reread)
    {
        ArgumentNullException.ThrowIfNull(reread);
        var merged = Readings.ToList();
        foreach (var reading in reread)
        {
            var at = merged.FindIndex(r => r.Name == reading.Name);
            if (at >= 0) merged[at] = reading;
            else merged.Add(reading);
        }
        return this with { Readings = merged };
    }

    /// <summary>Builds a record from a finished or stopped run.</summary>
    public static SessionRecord FromResult(SeriesResult result, string generator, string meter) => new()
    {
        Title = result.Series.Title.Length > 0 ? result.Series.Title : result.Series.Type,
        Type = result.Series.Type,
        SeriesKey = result.Series.Key.Length > 0 ? result.Series.Key : null,
        Signal = result.Series.Signal,
        Started = result.Started,
        DurationSeconds = Math.Round(result.Duration.TotalSeconds, 1),
        Completed = result.Completed,
        Generator = generator,
        Meter = meter,
        Readings = result.Readings.Select(SessionReading.FromReading).ToList(),
    };
}

/// <summary>What the session list shows without loading every reading.</summary>
public sealed record SessionSummary(string Id, string Title, string Type, SignalMode Signal, DateTimeOffset Started, int ReadingCount, bool Completed, string Meter, string Generator, string Session = "");

/// <summary>Keeps measurement runs as one JSON file each in a folder of the user's data.</summary>
public sealed class SessionStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _folder;

    public SessionStore(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
    }

    public string Folder => _folder;

    /// <summary>
    /// Saves a record and returns it with its id. A record without an id gets one from
    /// its start time and type; a record with an id replaces the file of that id.
    /// </summary>
    public SessionRecord Save(SessionRecord record)
    {
        var id = record.Id.Length > 0 ? CheckId(record.Id) : NewId(record);
        var saved = record with { Id = id };
        var path = PathOf(id);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(saved, Options));
        File.Move(temporary, path, overwrite: true);
        return saved;
    }

    /// <summary>Lists the saved runs, newest first. Files that cannot be read are skipped.</summary>
    public IReadOnlyList<SessionSummary> List()
    {
        var found = new List<SessionSummary>();
        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
        {
            if (TryRead(file) is { } record)
            {
                found.Add(new SessionSummary(record.Id, record.Title, record.Type, record.Signal, record.Started,
                    record.Readings.Count, record.Completed, record.Meter, record.Generator, record.Session));
            }
        }
        return found.OrderByDescending(s => s.Started).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Loads one run, or null when there is none with that id or it cannot be read.</summary>
    public SessionRecord? Load(string id)
    {
        var path = PathOf(CheckId(id));
        return File.Exists(path) ? TryRead(path) : null;
    }

    /// <summary>
    /// Every run of one calibration session (same <see cref="SessionRecord.Session"/>), oldest first.
    /// Empty for an empty id: runs from before sessions belong to none.
    /// </summary>
    public IReadOnlyList<SessionRecord> LoadSession(string session)
    {
        if (string.IsNullOrEmpty(session)) return [];
        var runs = new List<SessionRecord>();
        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
        {
            if (TryRead(file) is { } record && record.Session == session) runs.Add(record);
        }
        return runs.OrderBy(r => r.Started).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Removes one run. Returns false when there was none with that id.</summary>
    public bool Delete(string id)
    {
        var path = PathOf(CheckId(id));
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private SessionRecord? TryRead(string path)
    {
        try
        {
            var record = JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(path), Options);
            // The file name is the id, whatever the file says, so a copied file is its own session.
            return record is null ? null : record with { Id = Path.GetFileNameWithoutExtension(path) };
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string NewId(SessionRecord record)
    {
        var started = record.Started == default ? DateTimeOffset.UtcNow : record.Started;
        var type = new string(record.Type.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
        var stem = $"{started.ToLocalTime():yyyyMMdd-HHmmss}-{(type.Length > 0 ? type : "run")}";
        var id = stem;
        for (var n = 2; File.Exists(PathOf(id)); n++) id = $"{stem}-{n}";
        return id;
    }

    private string PathOf(string id) => Path.Combine(_folder, id + ".json");

    private static string CheckId(string id)
    {
        if (id.Length == 0 || id.Length > 120 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("A session id has letters, digits, hyphens and underscores only.", nameof(id));
        return id;
    }
}
