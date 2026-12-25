using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Tpgc.Lg.Calibration;

/// <summary>One calibration written to an LG TV: the 1D DPG and peak, and the 3D LUT when there was one.</summary>
public sealed record LgCalibrationRecord
{
    public string Id { get; init; } = "";
    public DateTime Time { get; init; } = DateTime.Now;
    public string Model { get; init; } = "";
    public string PictureMode { get; init; } = "";

    /// <summary>sdr, hdr10 or dv.</summary>
    public string Signal { get; init; } = "";

    /// <summary>greyscale, full, shadow_fix, 3d_lut or dv_config.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The 3072-value DPG, or null.</summary>
    public int[]? Dpg { get; init; }

    /// <summary>The calibrated peak (the tone-map peak in HDR10), or 0.</summary>
    public double Peak { get; init; }

    /// <summary>The 3D LUT payload as uploaded, or null.</summary>
    public Tpgc.Core.Color.Chromaticity? TargetWhite { get; init; }
    public string? Gamma { get; init; }
    public string? Gamut { get; init; }
    public ushort[]? Lut3d { get; init; }

    /// <summary>The Dolby Vision configuration measurements, for a dv_config record.</summary>
    public LgDolbyVisionMeasurements? DvConfig { get; init; }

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

    /// <summary>Raised after a record is saved or deleted.</summary>
    public event Action? Changed;

    public LgCalibrationRecord Save(LgCalibrationRecord record)
    {
        Directory.CreateDirectory(Folder);
        var id = record.Time.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Safe(record.PictureMode) + "-" + Safe(record.Kind);
        var saved = record with { Id = id };
        File.WriteAllText(Path.Combine(Folder, id + ".json"), JsonSerializer.Serialize(saved, Json));
        Changed?.Invoke();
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
        if (!File.Exists(path)) return;
        File.Delete(path);
        Changed?.Invoke();
    }

    /// <summary>
    /// The group a record is listed under: "dv" for a Dolby Vision configuration, "1d" for a
    /// record with a DPG (a 3D LUT with it is re-sent too), "3d" for a 3D LUT on its own.
    /// </summary>
    public static string Group(LgCalibrationRecord record) =>
        record.DvConfig is not null ? "dv" : record.Dpg is { Length: 3072 } ? "1d" : record.Lut3d is { Length: > 0 } ? "3d" : "";

    /// <summary>A 3D LUT payload (12-bit, red fastest) as .cube text, or null when it is not a cube.</summary>
    public static string? CubeText(ushort[] payload, string title)
    {
        int size = (int)Math.Round(Math.Cbrt(payload.Length / 3.0));
        if (size < 2 || size * size * size * 3 != payload.Length) return null;
        var text = new System.Text.StringBuilder(payload.Length * 12 + 128);
        text.Append("TITLE \"").Append(title.Replace("\"", "'")).Append("\"\n");
        text.Append("LUT_3D_SIZE ").Append(size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("DOMAIN_MIN 0.0 0.0 0.0\nDOMAIN_MAX 1.0 1.0 1.0\n");
        for (int i = 0; i < payload.Length; i += 3)
        {
            text.Append((payload[i] / 4095.0).ToString("F6", CultureInfo.InvariantCulture)).Append(' ')
                .Append((payload[i + 1] / 4095.0).ToString("F6", CultureInfo.InvariantCulture)).Append(' ')
                .Append((payload[i + 2] / 4095.0).ToString("F6", CultureInfo.InvariantCulture)).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>The DPG of a record as the PGenerator+ download JSON (dpg_data and where it came from).</summary>
    public static string DpgJson(LgCalibrationRecord record) => JsonSerializer.Serialize(new
    {
        model = record.Model,
        picture_mode = record.PictureMode,
        signal_mode = record.Signal,
        kind = record.Kind,
        time = record.Time.ToString("s", CultureInfo.InvariantCulture),
        peak = record.Peak,
        dpg_data = record.Dpg ?? [],
    }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>The newest record of a picture mode and signal that has a DPG.</summary>
    public LgCalibrationRecord? Latest(string pictureMode, string signal) =>
        List().FirstOrDefault(r => string.Equals(r.PictureMode, pictureMode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Signal, signal, StringComparison.OrdinalIgnoreCase)
            && r.Dpg is { Length: 3072 });

    /// <summary>
    /// The newest 3D LUT of a picture mode and signal, with or without a DPG in its record: a fine tune
    /// or a 3D LUT made on its own is saved without one, and it is what the TV holds.
    /// </summary>
    public ushort[]? Latest3dLut(string pictureMode, string signal) =>
        List().FirstOrDefault(r => string.Equals(r.PictureMode, pictureMode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(r.Signal, signal, StringComparison.OrdinalIgnoreCase)
            && r.Lut3d is { Length: > 0 })?.Lut3d;

    private static string Safe(string text)
    {
        var chars = (text ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray();
        var s = new string(chars);
        return s.Length == 0 ? "mode" : s;
    }
}
