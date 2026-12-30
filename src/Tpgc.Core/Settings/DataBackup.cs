using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tpgc.Core.Settings;

/// <summary>Only non-identifying fields from an automatic calibration stage.</summary>
public sealed record AutoCalDiagnostic(DateTimeOffset StartedUtc, Patterns.SignalMode Signal, bool IsGreyscale, int ReadingCount);

/// <summary>TV mode diagnostics exclude pairing keys, network addresses and user-defined input labels.</summary>
public sealed record LgModeDiagnostic(DateTimeOffset ReadUtc, string Model, string Firmware, string ReportedMode,
    string ReportedSignal, string CalibrationSignal, string MenuSignal, string MenuMode, bool? ModeReadForbidden, int ModeCount);

/// <summary>What an export, import or diagnostic bundle did.</summary>
public sealed record DataBackupResult(int Files, long Bytes, string Message);

/// <summary>
/// Export and import of the TPGC data folder (settings, sessions, custom series, meter and ICC
/// profiles, LUTs, history) as one .tpgcbackup zip, and a diagnostic bundle for bug reports.
/// TV pairing keys are never written: a TV is paired again after an import on another computer.
/// </summary>
public static class DataBackup
{
    /// <summary>The manifest entry that marks a TPGC backup.</summary>
    public const string ManifestName = "tpgc-backup.json";

    /// <summary>File name extension of a backup.</summary>
    public const string Extension = ".tpgcbackup";

    private const int FormatVersion = 1;

    /// <summary>True for files that never leave the computer: TV pairing keys and old import safety copies.</summary>
    public static bool IsPrivate(string relativePath)
    {
        var p = relativePath.Replace('\\', '/');
        return p.Equals("lg/clients.json", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("lg/keys", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("backups/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Writes every data file except private ones into a backup zip.</summary>
    public static DataBackupResult Export(string dataDirectory, string zipPath, string appVersion)
    {
        var files = DataFiles(dataDirectory).ToList();
        var temp = zipPath + ".partial";
        long bytes = 0;
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var manifest = new JsonObject
            {
                ["format"] = FormatVersion,
                ["application"] = "TPGC",
                ["version"] = appVersion,
                ["created"] = DateTimeOffset.UtcNow.ToString("O"),
                ["files"] = files.Count,
            };
            var entry = zip.CreateEntry(ManifestName);
            using (var w = new StreamWriter(entry.Open())) w.Write(manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            foreach (var (full, relative) in files)
            {
                zip.CreateEntryFromFile(full, "data/" + relative, CompressionLevel.Optimal);
                bytes += new FileInfo(full).Length;
            }
        }
        File.Move(temp, zipPath, overwrite: true);
        return new DataBackupResult(files.Count, bytes, $"Exported {files.Count} files ({Size(bytes)}). TV pairing keys are not included.");
    }

    /// <summary>
    /// Restores a backup over the data folder. The files it replaces are first saved to
    /// backups/before-import-*.zip in the data folder. Entries that would land outside the data
    /// folder, and private files, are skipped.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not a TPGC backup.</exception>
    public static DataBackupResult Import(string zipPath, string dataDirectory)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var manifestEntry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("This file is not a TPGC backup (it has no manifest).");
        using (var reader = new StreamReader(manifestEntry.Open()))
        {
            var manifest = JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
            if (manifest?["application"]?.GetValue<string>() != "TPGC")
                throw new InvalidDataException("This file is not a TPGC backup.");
            if ((manifest["format"]?.GetValue<int>() ?? 0) > FormatVersion)
                throw new InvalidDataException("This backup was made by a newer TPGC. Update TPGC to import it.");
        }
        var root = Path.GetFullPath(dataDirectory);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var entries = new List<(ZipArchiveEntry Entry, string Target, string Relative)>();
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("data/", StringComparison.Ordinal) || entry.FullName.EndsWith('/')) continue;
            var relative = entry.FullName["data/".Length..];
            if (relative.Length == 0 || IsPrivate(relative)) continue;
            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)) continue;
            entries.Add((entry, target, relative));
        }

        // Keep what the import replaces, so it can be undone by hand.
        var replaced = entries.Where(e => File.Exists(e.Target)).ToList();
        string? safety = null;
        if (replaced.Count > 0)
        {
            var folder = Path.Combine(root, "backups");
            Directory.CreateDirectory(folder);
            safety = Path.Combine(folder, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            using var keep = ZipFile.Open(safety, ZipArchiveMode.Create);
            foreach (var e in replaced) keep.CreateEntryFromFile(e.Target, e.Relative.Replace('\\', '/'), CompressionLevel.Fastest);
        }

        long bytes = 0;
        foreach (var e in entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(e.Target)!);
            e.Entry.ExtractToFile(e.Target, overwrite: true);
            bytes += e.Entry.Length;
        }
        var note = safety is null ? "" : $" The replaced files were kept in {Path.GetRelativePath(root, safety)}.";
        return new DataBackupResult(entries.Count, bytes, $"Imported {entries.Count} files ({Size(bytes)}).{note} Restart TPGC to load the imported settings.");
    }

    /// <summary>
    /// Writes a diagnostic bundle: system information, the settings files and any logs, without
    /// TV pairing keys, sessions or profiles.
    /// </summary>
    public static DataBackupResult DiagnosticBundle(string dataDirectory, string zipPath, string appVersion, IEnumerable<string>? extraLogFiles = null,
        IEnumerable<AutoCalDiagnostic>? autoCal = null, LgModeDiagnostic? lg = null, bool includeSettings = true, AppSettings? meter = null)
    {
        int count = 0;
        long bytes = 0;
        var temp = zipPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var info = new JsonObject
            {
                ["application"] = "TPGC",
                ["version"] = appVersion,
                ["created"] = DateTimeOffset.UtcNow.ToString("O"),
                ["os"] = RuntimeInformation.OSDescription,
                ["architecture"] = RuntimeInformation.OSArchitecture.ToString(),
                ["runtime"] = RuntimeInformation.FrameworkDescription,
            };
            var entry = zip.CreateEntry("system.json");
            using (var w = new StreamWriter(entry.Open())) w.Write(info.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            count++;
            if (lg is not null)
            {
                var data = JsonSerializer.SerializeToUtf8Bytes(lg, new JsonSerializerOptions { WriteIndented = true });
                using var stream = zip.CreateEntry("lg-picture-mode.json").Open();
                stream.Write(data);
                bytes += data.Length;
                count++;
            }
            if (meter != null)
            {
                // Sharing logs must never include the full settings file or correction path.
                var data = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    meter.MeterDisplayType, meter.MeterObserver, meter.MeterRefreshRate, meter.MeterDisableAio,
                    correction = Path.GetFileName(meter.MeterCorrection?.Replace('\\', '/')),
                    MeterDelayMilliseconds = meter.SettleMilliseconds, meter.PatternDelayMilliseconds, meter.PatchWindowPercent, meter.PatternInsertion,
                    meter.TimeInsertEnabled, meter.TimeInsertSecondsSdr, meter.TimeInsertSecondsHdr,
                    meter.TimeInsertDurationSeconds, meter.TimeInsertLevel, meter.StabilizationEnabled,
                    meter.StabilizationStimulus, meter.StabilizationWindowPercent, meter.StabilizationMeasurementOnly,
                    meter.StabilizationAplPreset
                }, new JsonSerializerOptions { WriteIndented = true });
                using var stream = zip.CreateEntry("meter-settings.json").Open();
                stream.Write(data);
                bytes += data.Length;
                count++;
            }
            if (autoCal?.OrderByDescending(r => r.StartedUtc).Take(3).ToArray() is { Length: > 0 } recent)
            {
                var data = JsonSerializer.SerializeToUtf8Bytes(recent, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
                });
                using var stream = zip.CreateEntry("autocal-summary.json").Open();
                stream.Write(data);
                bytes += data.Length;
                count++;
            }
            foreach (var (full, relative) in DataFiles(dataDirectory))
            {
                var p = relative.Replace('\\', '/');
                bool settings = includeSettings && !p.Contains('/') && p.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                bool log = p.StartsWith("logs/", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
                if (!includeSettings) log = p.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)
                    && p.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
                if (!settings && !log) continue;
                zip.CreateEntryFromFile(full, p, CompressionLevel.Optimal);
                bytes += new FileInfo(full).Length;
                count++;
            }
            foreach (var file in extraLogFiles ?? [])
            {
                if (!File.Exists(file)) continue;
                zip.CreateEntryFromFile(file, "logs/" + Path.GetFileName(file), CompressionLevel.Optimal);
                bytes += new FileInfo(file).Length;
                count++;
            }
        }
        File.Move(temp, zipPath, overwrite: true);
        var contents = includeSettings ? "system information, settings and logs" : "system information and logs";
        return new DataBackupResult(count, bytes, $"Saved {count} files ({Size(bytes)}) with {contents} and available LG and AutoCal summaries. TV keys, session files and profiles are excluded.");
    }

    private static IEnumerable<(string Full, string Relative)> DataFiles(string dataDirectory)
    {
        if (!Directory.Exists(dataDirectory)) yield break;
        foreach (var full in Directory.EnumerateFiles(dataDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(dataDirectory, full).Replace('\\', '/');
            if (IsPrivate(relative) || relative.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) continue;
            yield return (full, relative);
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}
