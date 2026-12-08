using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Tpgc.Calibration.Series;

/// <summary>The patch list file formats a custom series is written in.</summary>
public enum CustomSeriesExportFormat
{
    /// <summary>Bare "R,G,B" 8-bit triplets, one per line (CalMAN CSV).</summary>
    CalmanCsv,

    /// <summary>"# Bitdepth 10" and "# Range" header, then "index,R,G,B,name" with 10-bit codes (ColourSpace CSV).</summary>
    ColourSpaceCsv,
}

/// <summary>The result of reading a CSV patch list.</summary>
/// <param name="Patches">The patches kept (at most <see cref="CustomSeriesLibrary.MaxPatches"/>).</param>
/// <param name="Bits">The bit depth the codes were read at: 8, 10 or 12.</param>
/// <param name="Truncated">True when the file held more patches than are kept.</param>
/// <param name="SourceCount">Patch rows in the file.</param>
public sealed record CustomSeriesCsvResult(IReadOnlyList<CustomSeriesPatch> Patches, int Bits, bool Truncated, int SourceCount);

/// <summary>One colour set of a CCFX file, with its patches as RGB percentages.</summary>
public sealed record CcfxColorSet(string Name, IReadOnlyList<CcfxPatch> Patches);

/// <summary>A CCFX patch as RGB percentages (0 to 100).</summary>
public sealed record CcfxPatch(string Name, double R, double G, double B);

/// <summary>Writes and reads the patch list files of custom series, as the PGenerator+ WebUI does.</summary>
public static class CustomSeriesFiles
{
    // ---- Export ----

    /// <summary>The text of an export, or "" when the series has no patches.</summary>
    public static string Write(CustomPatchSeries series, CustomSeriesExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(series);
        var rows = series.Patches;
        if (rows.Count == 0) return "";
        var text = new StringBuilder();
        if (format == CustomSeriesExportFormat.ColourSpaceCsv)
        {
            // Codes are stored as authored, so the range header follows the series' range tag:
            // Full for full range, Legal otherwise.
            text.Append("# Bitdepth 10\r\n# Range ").Append(CustomSeriesKeys.Range(series.Range) == "full" ? "Full" : "Legal").Append("\r\n");
            for (var i = 0; i < rows.Count; i++)
            {
                var p = rows[i];
                var name = Regex.Replace(p.Name.Length > 0 ? p.Name : "Patch " + i.ToString(CultureInfo.InvariantCulture), "[\\r\\n,]", " ").Trim();
                text.Append(CultureInfo.InvariantCulture, $"{i + 1},{CustomSeriesCodes.Clamp(p.R10, 1023)},{CustomSeriesCodes.Clamp(p.G10, 1023)},{CustomSeriesCodes.Clamp(p.B10, 1023)},{name}");
                text.Append(i < rows.Count - 1 ? "\r\n" : "");
            }
            return text.Append("\r\n").ToString();
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var p = rows[i];
            text.Append(CultureInfo.InvariantCulture, $"{CustomSeriesCodes.Clamp(p.R8, 255)},{CustomSeriesCodes.Clamp(p.G8, 255)},{CustomSeriesCodes.Clamp(p.B8, 255)}");
            text.Append(i < rows.Count - 1 ? "\r\n" : "");
        }
        return text.Append("\r\n").ToString();
    }

    /// <summary>File name of an export: the series name in lower-case words joined by dashes, then the format.</summary>
    public static string ExportFileName(string? seriesName, CustomSeriesExportFormat format)
    {
        var slug = Regex.Replace((seriesName ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0) slug = "custom-series";
        return slug + "-" + (format == CustomSeriesExportFormat.ColourSpaceCsv ? "colourspace" : "calman") + ".csv";
    }

    // ---- CSV import ----

    /// <summary>Reads bare or indexed CSV codes, with optional named xyY or absolute XYZ target columns.</summary>
    public static CustomSeriesCsvResult ParseCsv(string? text, int? bitsHint = null)
    {
        int headerBits = 0;
        string[]? columns = null;
        var rows = new List<(double[] Rgb, string Name, double? X, double? Y, double? Nits)>();
        foreach (var line in Regex.Split(text ?? "", "\r\n|\r|\n"))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed[0] == '#')
            {
                var match = Regex.Match(trimmed, @"bit\s*depth\s*[:=]?\s*(8|10|12)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (match.Success) headerBits = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                continue;
            }
            var fields = Regex.Split(trimmed, ",(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)")
                .Select(f => f.Trim().Trim('"').Replace("\"\"", "\"")).ToArray();
            var keys = fields.Select(f => f.ToLowerInvariant()).ToArray();
            if (new[] { "r", "g", "b" }.All(keys.Contains))
            {
                columns = keys;
                continue;
            }
            double? At(int index) => index >= 0 && index < fields.Length
                && double.TryParse(fields[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                && double.IsFinite(value) ? value : null;
            if (columns is null)
            {
                int offset = At(3).HasValue ? 1 : 0;
                if (At(offset) is { } r && At(offset + 1) is { } g && At(offset + 2) is { } b)
                    rows.Add(([r, g, b], string.Join(' ', fields.Skip(offset + 3)).Trim(), null, null, null));
                continue;
            }

            double? Column(string key) => At(Array.IndexOf(columns, key));
            if (Column("r") is not { } red || Column("g") is not { } green || Column("b") is not { } blue) continue;
            int nameColumn = Array.IndexOf(columns, "name");
            if (nameColumn < 0) nameColumn = Array.IndexOf(columns, "patch");
            string name = nameColumn >= 0 && nameColumn < fields.Length ? fields[nameColumn] : "";
            double? x = Column("target_x"), y = Column("target_y"), nits = Column("target_nits");
            if (columns.Contains("target_z"))
            {
                // Store absolute XYZ as xyY using the same model as an explicit xyY target.
                if (x is >= 0 && y is >= 0 && Column("target_z") is { } z && z >= 0)
                {
                    double sum = x.Value + y.Value + z;
                    nits = y;
                    x = sum > 0 ? x / sum : null;
                    y = sum > 0 ? y / sum : null;
                }
                else x = y = null;
            }
            rows.Add(([red, green, blue], name, x, y, nits));
        }
        var max = rows.Count == 0 ? 0 : rows.Max(row => row.Rgb.Max());
        var bits = headerBits != 0 ? headerBits : bitsHint is 8 or 10 or 12 ? bitsHint.Value : max > 1023 ? 12 : max > 255 ? 10 : 8;
        var patches = rows.Take(CustomSeriesLibrary.MaxPatches).Select((row, i) =>
        {
            double?[] codes = [row.Rgb[0], row.Rgb[1], row.Rgb[2]];
            return CustomSeriesPatch.Sanitize(row.Name, i, bits == 8 ? codes : [], bits == 10 ? codes : [],
                row.Nits, row.X, row.Y, bits == 12 ? codes : null);
        }).ToList();
        return new CustomSeriesCsvResult(patches, bits, rows.Count > patches.Count, rows.Count);
    }

    // ---- Detection from names ----

    // ECMAScript semantics keep \b and \w to ASCII, as in the WebUI.
    private const RegexOptions Js = RegexOptions.ECMAScript;

    /// <summary>Bit depth named in a file or set name, or the supplied fallback.</summary>
    public static int DetectBits(string? name, int fallback = 10)
    {
        var n = (name ?? "").ToLowerInvariant();
        if (Regex.IsMatch(n, "12\\s*-?\\s*bit", Js) || Regex.IsMatch(n, "\\b12b(it)?[_\\-. ]", Js)) return 12;
        if (Regex.IsMatch(n, "10\\s*-?\\s*bit", Js) || Regex.IsMatch(n, "\\b10b(it)?[_\\-. ]", Js)) return 10;
        if (Regex.IsMatch(n, "8\\s*-?\\s*bit", Js) || Regex.IsMatch(n, "\\b8b(it)?[_\\-. ]", Js)) return 8;
        return fallback;
    }

    /// <summary>Detects a Dolby Vision, HDR or SDR token in a series name.</summary>
    public static string DetectMode(string? name, string fallback = "sdr")
    {
        // Names delimit tokens with underscores, so any non-letter counts as a boundary.
        var n = (name ?? "").ToLowerInvariant();
        if (Regex.IsMatch(n, "(^|[^a-z])(dv|dovi|dolby[ _-]*vision)([^a-z]|$)", Js)) return "dv";
        if (Regex.IsMatch(n, "(^|[^a-z])(hdr|pq|hlg|st2084|smpte2084|2084)([^a-z]|$)", Js)) return "hdr";
        return Regex.IsMatch(n, "(^|[^a-z])sdr([^a-z]|$)", Js) ? "sdr" : fallback;
    }

    /// <summary>"full" when the name says full or PC range (or 0-255 / 0-1023), otherwise "limited".</summary>
    public static string DetectRange(string? name)
    {
        var n = (name ?? "").ToLowerInvariant();
        return Regex.IsMatch(n, "\\bfull\\b|pc\\s*range|0-255|0-1023", Js) ? "full" : "limited";
    }

    /// <summary>The range of a CSV: its "# Range" header when present (Extended and PC are full), else from the file name.</summary>
    public static string DetectRange(string? csvText, string? fileName)
    {
        var m = Regex.Match(csvText ?? "", "^#\\s*range\\s*[:=]?\\s*(legal|video|tv|limited|extended|pc|full)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);
        if (m.Success)
        {
            var v = m.Groups[1].Value.ToLowerInvariant();
            return v is "full" or "extended" or "pc" ? "full" : "limited";
        }
        return DetectRange(fileName);
    }

    // ---- CCFX import ----

    /// <summary>A percentage (0 to 100) as an 8-, 10- or 12-bit code.</summary>
    public static int PercentToCode(double percent, int bits, bool fullRange)
    {
        var p = double.IsFinite(percent) ? Math.Max(0, Math.Min(100, percent)) / 100 : 0;
        int scale = bits == 8 ? 1 : bits == 12 ? 16 : 4;
        return (int)CustomSeriesCodes.RoundHalfUp(fullRange ? p * (256 * scale - 1) : (16 + p * 219) * scale);
    }

    /// <summary>A CCFX patch as a custom series patch at the chosen bit depth and range.</summary>
    public static CustomSeriesPatch ToPatch(CcfxPatch patch, int bits, bool fullRange, int index)
    {
        ArgumentNullException.ThrowIfNull(patch);
        double?[] codes = [PercentToCode(patch.R, bits, fullRange), PercentToCode(patch.G, bits, fullRange), PercentToCode(patch.B, bits, fullRange)];
        return CustomSeriesPatch.Sanitize(patch.Name, index, bits == 8 ? codes : [], bits is 8 or 12 ? [] : codes,
            codes12: bits == 12 ? codes : null);
    }

    /// <summary>
    /// Normalised XYZ (Y = 1 at D65 white) as BT.709 / sRGB encoded RGB percentages, for CCFX colour
    /// definitions given as XnYnZn instead of RGB.
    /// </summary>
    public static (double R, double G, double B) XyzToRgbPercent(double x, double y, double z)
    {
        var r = 3.2406 * x - 1.5372 * y - 0.4986 * z;
        var g = -0.9689 * x + 1.8758 * y + 0.0415 * z;
        var b = 0.0557 * x - 0.2040 * y + 1.0570 * z;
        static double Encode(double v)
        {
            v = Math.Max(0, Math.Min(1, v));
            return (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055) * 100;
        }
        return (Encode(r), Encode(g), Encode(b));
    }

    /// <summary>
    /// Reads the colour sets of a CalMAN CCFX file: every ColorSet (its Name, or "Set n") with its
    /// ColorDefinition children (Name or "#n", Data1/2/3 as RGB percentages, or XnYnZn when the
    /// DataType says so). Sets without patches are left out. Throws <see cref="FormatException"/> when
    /// the text is not XML.
    /// </summary>
    public static IReadOnlyList<CcfxColorSet> ParseCcfx(string? text)
    {
        var xml = Regex.Replace((text ?? "").TrimStart('﻿'), "<\\?xml[\\s\\S]*?\\?>", "", RegexOptions.IgnoreCase);
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (XmlException error)
        {
            throw new FormatException("The file is not a CCFX (XML) file.", error);
        }
        var sets = new List<CcfxColorSet>();
        var setIndex = 0;
        foreach (var set in doc.Descendants().Where(e => e.Name.LocalName == "ColorSet"))
        {
            setIndex++;
            var name = (string?)set.Attribute("Name") is { Length: > 0 } n ? n : "Set " + setIndex.ToString(CultureInfo.InvariantCulture);
            var patches = new List<CcfxPatch>();
            var defIndex = 0;
            foreach (var def in set.Descendants().Where(e => e.Name.LocalName == "ColorDefinition"))
            {
                defIndex++;
                var type = ((string?)def.Attribute("DataType") ?? "RGB").ToUpperInvariant();
                double d1 = ParseFloat((string?)def.Attribute("Data1")), d2 = ParseFloat((string?)def.Attribute("Data2")), d3 = ParseFloat((string?)def.Attribute("Data3"));
                var rgb = type is "XNYNZN" or "XYZ" ? XyzToRgbPercent(d1, d2, d3) : (d1, d2, d3);
                var patchName = (string?)def.Attribute("Name") is { Length: > 0 } pn ? pn : "#" + defIndex.ToString(CultureInfo.InvariantCulture);
                patches.Add(new CcfxPatch(patchName, rgb.Item1, rgb.Item2, rgb.Item3));
            }
            if (patches.Count > 0) sets.Add(new CcfxColorSet(name, patches));
        }
        return sets;
    }

    // Like JavaScript's parseFloat: the longest leading number, or 0 when there is none.
    private static double ParseFloat(string? value)
    {
        var m = Regex.Match((value ?? "").TrimStart(), "^[+-]?(\\d+\\.?\\d*|\\.\\d+)([eE][+-]?\\d+)?");
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : 0;
    }

    /// <summary>
    /// Text of a patch file: UTF-8 or UTF-16 by byte order mark; without one, UTF-16 little endian when
    /// most odd bytes are zero (CCFX files are UTF-16), else UTF-8.
    /// </summary>
    public static string DecodeText(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var pairs = Math.Min(bytes.Length / 2, 512);
        if (pairs > 0)
        {
            int oddZero = 0, evenZero = 0;
            for (var i = 0; i < pairs; i++)
            {
                if (bytes[2 * i] == 0) evenZero++;
                if (bytes[2 * i + 1] == 0) oddZero++;
            }
            if (oddZero > pairs / 2) return Encoding.Unicode.GetString(bytes);
            if (evenZero > pairs / 2) return Encoding.BigEndianUnicode.GetString(bytes);
        }
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Greyscale when every patch is neutral at both depths, otherwise (or when empty) colour.</summary>
    public static CustomSeriesCategory CategoryOf(IReadOnlyCollection<CustomSeriesPatch> patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        return patches.Count > 0 && patches.All(p => p.IsNeutral) ? CustomSeriesCategory.Greyscale : CustomSeriesCategory.Color;
    }
}
