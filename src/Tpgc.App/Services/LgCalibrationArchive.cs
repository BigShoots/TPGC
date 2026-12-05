using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Tpgc.App.Services;

/// <summary>One calibration written to an LG TV: the 1D DPG and peak, and the 3D LUT when there was one.</summary>
public sealed record LgCalibrationRecord
{
    public string Id { get; init; } = "";
    public DateTime Time { get; init; } = DateTime.Now;
    public string Model { get; init; } = "";
    public string PictureMode { get; init; } = "";

    /// <summary>sdr, hdr10 or dv.</summary>
    public string Signal { get; init; } = "";

    /// <summary>greyscale, full, shadow_fix or 3d_lut.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The 3072-value DPG, or null.</summary>
    public int[]? Dpg { get; init; }

    /// <summary>The calibrated peak (the tone-map peak in HDR10), or 0.</summary>
    public double Peak { get; init; }

    /// <summary>The 3D LUT payload as uploaded, or null.</summary>
    public ushort[]? Lut3d { get; init; }

    public string Note { get; init; } = "";
}

/// <summary>
/// The calibrations TPGC has written to LG TVs, one JSON file each under the data folder. The
/// Shadow Fix reloads the newest HDR10 curve, peak and 3D LUT of a picture mode from here.
/// </summary>
public sealed class LgCalibrationArchive(string dataDirectory)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public string Folder => Path.Combine(dataDirectory, "lg-calibrations");

    public LgCalibrationRecord Save(LgCalibrationRecord record)
    {
        Directory.CreateDirectory(Folder);
        var id = record.Time.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Safe(record.PictureMode) + "-" + Safe(record.Kind);
        var saved = record with { Id = id };
        File.WriteAllText(Path.Combine(Folder, id + ".json"), JsonSerializer.Serialize(saved, Json));
        return saved;
    }

    /// <summary>Every record, newest first.</summary>
    public IReadOnlyList<LgCalibrationRecord> List()
    {
        if (!Directory.Exists(Folder)) return [];
        var list = new List<LgCalibrationRecord>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json").OrderByDescending(f => f, StringComparer.Ordinal))
        {
            try
            {
                if (JsonSerializer.Deserialize<LgCalibrationRecord>(File.ReadAllText(file), Json) is { } r) list.Add(r);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                // A damaged file is skipped.
            }
        }
        return list;
    }

    public void Delete(string id)
    {
        var path = Path.Combine(Folder, Safe(id) + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>The newest record of a picture mode and signal that has a DPG (and a 3D LUT when asked).</summary>
    public LgCalibrationRecord? Latest(string pictureMode, string signal, bool needLut3d = false) =>
        List().FirstOrDefault(r => string.Equals(r.PictureMode, pictureMode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Signal, signal, StringComparison.OrdinalIgnoreCase)
            && r.Dpg is { Length: 3072 }
            && (!needLut3d || r.Lut3d is { Length: > 0 }));

    private static string Safe(string text)
    {
        var chars = (text ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "mode" : s;
    }
}
