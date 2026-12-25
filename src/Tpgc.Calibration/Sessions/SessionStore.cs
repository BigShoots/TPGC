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
    public bool HasAuthoredLuminance { get; init; }
    public bool HasAuthoredChromaticity { get; init; }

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
        HasAuthoredLuminance = reading.Step.HasAuthoredLuminance,
        HasAuthoredChromaticity = reading.Step.HasAuthoredChromaticity,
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

    /// <summary>
    /// The name of that calibration session ("2026-12-07 HDR10 OLED65C2"), kept on every run of it so
    /// a copied run file keeps its session's name; null in older files.
    /// </summary>
    public string? SessionName { get; init; }

    /// <summary>Series type: greyscale, colors, saturations, colorchecker or custom.</summary>
    public string Type { get; init; } = "";

    public SignalMode Signal { get; init; }
    public DateTimeOffset Started { get; init; }
    public double DurationSeconds { get; init; }
    public bool Completed { get; init; }
    public bool IsAutoCal { get; init; }

    /// <summary>Dolby Vision: true when read in the Absolute map mode, false in Relative; null for older runs.</summary>
    public bool? DvAbsolute { get; init; }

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

    /// <summary>
    /// True when a partial re-read of the same series can be merged into this run. A run with a
    /// series key matches that key; an older run without one matches on series type and signal and,
    /// when the full point count of the re-read series is known, a run that held that many points
    /// (or fewer, when it was stopped early). The title is not used, as the user can rename a run.
    /// </summary>
    public bool AcceptsReread(SessionRecord reread, int? seriesPoints = null)
    {
        ArgumentNullException.ThrowIfNull(reread);
        if (Type != reread.Type || Signal != reread.Signal) return false;
        if (SeriesKey is not null) return SeriesKey == reread.SeriesKey;
        return seriesPoints is not { } points || Readings.Count == points || (!Completed && Readings.Count < points);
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
public sealed record SessionSummary(string Id, string Title, string Type, SignalMode Signal, DateTimeOffset Started, int ReadingCount, bool Completed, string Meter, string Generator, string Session = "",
    string? SessionName = null, string? SeriesKey = null, bool IsAutoCal = false)
{
    public static SessionSummary Of(SessionRecord record) => new(record.Id, record.Title, record.Type, record.Signal, record.Started,
        record.Readings.Count, record.Completed, record.Meter, record.Generator, record.Session, record.SessionName, record.SeriesKey, record.IsAutoCal);
}

/// <summary>
/// Keeps measurement runs as one JSON file each in a folder of the user's data, with an index of
/// their headers (<see cref="IndexFileName"/>) so the list does not read every reading. The index is
/// a cache: each entry carries the size and write time of its run file, and an entry that no longer
/// matches its file, a run file the index lacks, or a missing or damaged index is read again from
/// the run files.
/// </summary>
public sealed class SessionStore
{
    /// <summary>The index of run headers in the store folder (not a *.json file, so it is never taken for a run).</summary>
    public const string IndexFileName = "runs.index";

    private const int IndexVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _folder;
    private readonly object _gate = new();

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
        lock (_gate)
        {
            var id = record.Id.Length > 0 ? CheckId(record.Id) : NewId(record);
            var saved = record with { Id = id };
            var path = PathOf(id);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, Options));
            File.Move(temporary, path, overwrite: true);
            var index = ReadIndex() ?? [];
            index[id] = Entry(new FileInfo(path), SessionSummary.Of(saved));
            WriteIndex(index);
            return saved;
        }
    }

    /// <summary>
    /// Lists the saved runs, newest first, from the index; only run files the index does not match
    /// are read. Files that cannot be read are skipped.
    /// </summary>
    public IReadOnlyList<SessionSummary> List()
    {
        lock (_gate)
        {
            var stored = ReadIndex();
            var dirty = stored is null;
            var index = stored ?? [];
            var current = new Dictionary<string, IndexEntry>(StringComparer.Ordinal);
            foreach (var file in new DirectoryInfo(_folder).EnumerateFiles("*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(file.Name);
                if (index.TryGetValue(id, out var entry) && entry.Length == file.Length && entry.Written == file.LastWriteTimeUtc.Ticks)
                {
                    current[id] = entry;
                    continue;
                }
                // New, changed or unindexed: read it once. An unreadable file is remembered as such until it changes.
                current[id] = Entry(file, TryRead(file.FullName) is { } record ? SessionSummary.Of(record) : null);
                dirty = true;
            }
            if (current.Count != index.Count) dirty = true;
            if (dirty) WriteIndex(current);
            return current.Values.Where(e => e.Run is not null).Select(e => e.Run!)
                .OrderByDescending(s => s.Started).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>The name of a calibration session: the newest name its runs carry, or null when none has one.</summary>
    public string? SessionName(string session)
    {
        if (string.IsNullOrEmpty(session)) return null;
        return List().Where(s => s.Session == session && !string.IsNullOrWhiteSpace(s.SessionName)).Select(s => s.SessionName).FirstOrDefault();
    }

    /// <summary>Gives every run of a calibration session a new session name. Returns how many runs were renamed.</summary>
    public int RenameSession(string session, string name)
    {
        if (string.IsNullOrEmpty(session)) return 0;
        var renamed = 0;
        foreach (var record in LoadSession(session))
        {
            if (record.SessionName == name) continue;
            Save(record with { SessionName = name });
            renamed++;
        }
        return renamed;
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
        foreach (var summary in List().Where(s => s.Session == session))
        {
            if (Load(summary.Id) is { } record && record.Session == session) runs.Add(record);
        }
        return runs.OrderBy(r => r.Started).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Removes one run. Returns false when there was none with that id.</summary>
    public bool Delete(string id)
    {
        lock (_gate)
        {
            var path = PathOf(CheckId(id));
            if (!File.Exists(path)) return false;
            File.Delete(path);
            if (ReadIndex() is { } index && index.Remove(id)) WriteIndex(index);
            return true;
        }
    }

    /// <summary>One run in the index: its header, or null when the file could not be read, and the file it was read from.</summary>
    private sealed record IndexEntry(SessionSummary? Run, long Length, long Written);

    private sealed record IndexFile(int Version, Dictionary<string, IndexEntry> Runs);

    private static IndexEntry Entry(FileInfo file, SessionSummary? run)
    {
        file.Refresh();
        return new IndexEntry(run, file.Length, file.LastWriteTimeUtc.Ticks);
    }

    private string IndexPath => Path.Combine(_folder, IndexFileName);

    /// <summary>The stored index, or null when it is missing, damaged or of another version.</summary>
    private Dictionary<string, IndexEntry>? ReadIndex()
    {
        try
        {
            if (!File.Exists(IndexPath)) return null;
            var file = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(IndexPath), Options);
            if (file?.Version != IndexVersion || file.Runs is null) return null;
            return new Dictionary<string, IndexEntry>(file.Runs.Where(r => r.Value is not null), StringComparer.Ordinal);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    // The index is only a cache of the run files; when it can't be written the next list reads the files again.
    private void WriteIndex(Dictionary<string, IndexEntry> runs)
    {
        try
        {
            var temporary = IndexPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new IndexFile(IndexVersion, runs), Options));
            File.Move(temporary, IndexPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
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
