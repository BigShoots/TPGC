using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>
/// Spectral data as comma or tab separated text, in two layouts: a table with a wavelength
/// column and R, G, B (and W) columns, or three or four raw rows of evenly spaced values from
/// 380 to 780 nm.
/// </summary>
public static partial class SpectralCsv
{
    /// <summary>Converts spectral CSV text to a CCSS file, or returns null when the text is not usable.</summary>
    /// <param name="text">The CSV text.</param>
    /// <param name="profileName">Name the user gave the profile.</param>
    /// <param name="originalFileName">Name of the imported file.</param>
    /// <param name="created">Creation time to record.</param>
    public static string? ToCcss(string text, string profileName, string? originalFileName, DateTimeOffset created)
    {
        if (!TryRead(text, out double[] wavelengths, out List<double[]> sets))
        {
            return null;
        }

        try
        {
            return SpectralCorrection.Build(wavelengths, sets, profileName, originalFileName, "TPGC spectral CSV import", created);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Reads spectral CSV text into wavelengths and red, green, blue (and white) sets.</summary>
    public static bool TryRead(string text, out double[] wavelengths, out List<double[]> sets)
    {
        wavelengths = [];
        sets = [];
        string[] lines = (text ?? string.Empty).Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'))
            .ToArray();
        if (lines.Length == 0)
        {
            return false;
        }

        string[] first = SplitCells(lines[0]);
        if (lines.Length is 3 or 4 && first.Length >= 50 && TryReadRawRows(lines, first.Length, out wavelengths, out sets))
        {
            return true;
        }

        string[] columns = SplitCells(lines[0]);
        int wl = -1, r = -1, g = -1, b = -1, w = -1;
        for (int i = 0; i < columns.Length; i++)
        {
            string name = columns[i].Trim().TrimStart('﻿').Trim('"').ToLowerInvariant();
            switch (name)
            {
                case "wavelength" or "nm" or "lambda" or "wl":
                    wl = i;
                    break;
                case "red" or "r":
                    r = i;
                    break;
                case "green" or "g":
                    g = i;
                    break;
                case "blue" or "b":
                    b = i;
                    break;
                case "white" or "w":
                    w = i;
                    break;
            }
        }

        string[] body = lines.Skip(1).ToArray();
        if (wl < 0)
        {
            // No header names: a first column of wavelengths starting between 300 and 400 nm.
            double? firstValue = null;
            foreach (string line in body)
            {
                Match m = LeadingNumberRegex().Match(SplitCells(line)[0]);
                if (m.Success)
                {
                    firstValue = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    break;
                }
            }

            if (firstValue is >= 300 and <= 400)
            {
                wl = 0;
                if (columns.Length >= 5)
                {
                    (r, g, b, w) = (1, 2, 3, 4);
                }
                else if (columns.Length >= 4)
                {
                    (r, g, b) = (1, 2, 3);
                }
                else
                {
                    return false;
                }
            }
        }

        if (wl < 0 || r < 0 || g < 0 || b < 0)
        {
            return false;
        }

        var nm = new List<double>();
        var red = new List<double>();
        var green = new List<double>();
        var blue = new List<double>();
        var white = new List<double>();
        foreach (string line in body)
        {
            string[] cells = SplitCells(line);
            string wavelengthText = cells.Length > wl ? NonWavelengthRegex().Replace(cells[wl], string.Empty) : string.Empty;
            if (!double.TryParse(wavelengthText, NumberStyles.Float, CultureInfo.InvariantCulture, out double wavelength)
                || wavelength < 300 || wavelength > 900)
            {
                continue;
            }

            nm.Add(wavelength);
            red.Add(Cell(cells, r));
            green.Add(Cell(cells, g));
            blue.Add(Cell(cells, b));
            if (w >= 0)
            {
                white.Add(Cell(cells, w));
            }
        }

        if (nm.Count < 10)
        {
            return false;
        }

        wavelengths = nm.ToArray();
        sets = [red.ToArray(), green.ToArray(), blue.ToArray()];
        if (w >= 0)
        {
            sets.Add(white.ToArray());
        }

        return true;
    }

    /// <summary>
    /// Writes a CCSS as CSV. A file with three or four sets at 1 nm from 380 to 780 nm is
    /// written as raw rows (one set per line); anything else as a table with a wavelength
    /// column and one column per set.
    /// </summary>
    public static string FromCorrection(SpectralCorrection correction)
    {
        ArgumentNullException.ThrowIfNull(correction);
        IReadOnlyList<double> wavelengths = correction.Wavelengths;
        IReadOnlyList<SpectralSample> samples = correction.Samples;
        var text = new StringBuilder();
        if (samples.Count is 3 or 4 && wavelengths.Count == 401 && IsUniformOneNanometre(wavelengths))
        {
            foreach (SpectralSample sample in samples)
            {
                text.Append(string.Join(',', sample.Values.Select(v => v.ToString("0.00E+00", CultureInfo.InvariantCulture)))).Append('\n');
            }

            return text.ToString();
        }

        var headers = new List<string> { "wavelength" };
        for (int i = 0; i < samples.Count; i++)
        {
            headers.Add(i switch { 0 => "R", 1 => "G", 2 => "B", 3 => "W", _ => "Set" + (i + 1).ToString(CultureInfo.InvariantCulture) });
        }

        text.Append(string.Join(',', headers)).Append('\n');
        for (int i = 0; i < wavelengths.Count; i++)
        {
            var row = new List<string> { Trimmed(wavelengths[i], 3) };
            foreach (SpectralSample sample in samples)
            {
                row.Add(Trimmed(i < sample.Values.Count ? sample.Values[i] : 0, 6));
            }

            text.Append(string.Join(',', row)).Append('\n');
        }

        return text.ToString();
    }

    private static bool TryReadRawRows(string[] lines, int bands, out double[] wavelengths, out List<double[]> sets)
    {
        wavelengths = [];
        sets = [];
        foreach (string line in lines)
        {
            string[] cells = SplitCells(line);
            if (cells.Length != bands)
            {
                return false;
            }

            var values = new double[bands];
            for (int i = 0; i < bands; i++)
            {
                string cell = NonNumberRegex().Replace(i == 0 ? cells[i].TrimStart('﻿') : cells[i], string.Empty);
                if (cell.Length == 0)
                {
                    return false;
                }

                values[i] = double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
            }

            sets.Add(values);
        }

        double step = 400.0 / (bands - 1);
        wavelengths = Enumerable.Range(0, bands).Select(i => 380 + i * step).ToArray();
        return true;
    }

    private static bool IsUniformOneNanometre(IReadOnlyList<double> wavelengths)
    {
        if (Math.Abs(wavelengths[0] - 380) > 0.01 || Math.Abs(wavelengths[^1] - 780) > 0.01)
        {
            return false;
        }

        for (int i = 1; i < wavelengths.Count; i++)
        {
            if (Math.Abs(wavelengths[i] - wavelengths[i - 1] - 1) > 0.01)
            {
                return false;
            }
        }

        return true;
    }

    private static double Cell(string[] cells, int index)
    {
        if (index < 0 || index >= cells.Length)
        {
            return 0;
        }

        string cleaned = NonNumberRegex().Replace(cells[index], string.Empty);
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
    }

    private static string[] SplitCells(string line) => line.Split([',', '\t']);

    private static string Trimmed(double value, int decimals)
    {
        string text = value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        if (text.Contains('.'))
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text == "-0" ? "0" : text;
    }

    [GeneratedRegex(@"[^\d.eE\-+]", RegexOptions.CultureInvariant)]
    private static partial Regex NonNumberRegex();

    [GeneratedRegex(@"[^\d.]", RegexOptions.CultureInvariant)]
    private static partial Regex NonWavelengthRegex();

    [GeneratedRegex(@"^\s*(\d+\.?\d*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumberRegex();
}
