using System.Globalization;
using System.Text;

namespace Tpgc.Calibration.Profiling;

/// <summary>A patch of a profiling chart, as device fractions 0 to 1 per channel.</summary>
public sealed record ProfilePatch(double R, double G, double B, string Name)
{
    /// <summary>The patch as code values of a depth.</summary>
    public (int R, int G, int B) Codes(int inputMax) => (Code(R, inputMax), Code(G, inputMax), Code(B, inputMax));

    private static int Code(double value, int inputMax) => (int)Math.Round(Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1) * inputMax, MidpointRounding.AwayFromZero);
}

/// <summary>One measured patch: the code values sent and the XYZ read in cd/m2.</summary>
public sealed record ProfileReading
{
    public string Name { get; init; } = "";
    public int RCode { get; init; }
    public int GCode { get; init; }
    public int BCode { get; init; }
    public int InputMax { get; init; } = 255;
    public double X { get; init; }
    public double Y { get; init; }
    public double Z { get; init; }

    /// <summary>The key reuse matching compares: depth and codes.</summary>
    public string PatchKey => string.Create(CultureInfo.InvariantCulture, $"{InputMax}:{RCode}:{GCode}:{BCode}");

    /// <summary>The patch key of a chart patch at a depth.</summary>
    public static string KeyOf(ProfilePatch patch, int inputMax)
    {
        var (r, g, b) = patch.Codes(inputMax);
        return string.Create(CultureInfo.InvariantCulture, $"{inputMax}:{r}:{g}:{b}");
    }
}

/// <summary>A usable reading with its device values as fractions.</summary>
public sealed record ProfileRow(string Name, double R, double G, double B, int InputMax, double X, double Y, double Z)
{
    public double this[int channel] => channel switch { 0 => R, 1 => G, _ => B };

    public double Xyz(int axis) => axis switch { 0 => X, 1 => Y, _ => Z };
}

/// <summary>The measured black, white and primaries a profile is built around.</summary>
public sealed record MeasurementSummary(ProfileRow Black, ProfileRow White, ProfileRow Red, ProfileRow Green, ProfileRow Blue)
{
    public IReadOnlyList<ProfileRow> Primaries => [Red, Green, Blue];
}

/// <summary>Turns readings into rows and CGATS files for ArgyllCMS.</summary>
public static class ProfileData
{
    /// <summary>Fewest readings a profile is built from.</summary>
    public const int MinimumReadings = 16;

    /// <summary>
    /// Keeps the readings a profile can use: finite, non-negative XYZ and codes within their depth.
    /// Codes become fractions of <paramref name="codeMax"/>.
    /// </summary>
    /// <exception cref="IccProfileException">Fewer than 16 usable readings, or mixed bit depths.</exception>
    public static List<ProfileRow> Normalize(IEnumerable<ProfileReading> readings, int codeMin = 0, int? codeMax = null)
    {
        var rows = new List<ProfileRow>();
        foreach (var r in readings)
        {
            if (ToRow(r, codeMin, codeMax) is { } row) rows.Add(row);
        }
        if (rows.Count < MinimumReadings) throw new IccProfileException("At least 16 valid RGB/XYZ measurements are required");
        if (rows.Select(r => r.InputMax).Distinct().Count() != 1) throw new IccProfileException("All measurements must use the same patch bit depth");
        return rows;
    }

    /// <summary>Normalizes one reading without requiring a complete chart.</summary>
    public static ProfileRow? ToRow(ProfileReading? r, int codeMin = 0, int? codeMax = null)
    {
        if (r is null || r.InputMax is not (255 or 1023 or 4095)) return null;
        if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Z) || Math.Min(r.X, Math.Min(r.Y, r.Z)) < 0) return null;
        if (new[] { r.RCode, r.GCode, r.BCode }.Any(c => c < 0 || c > r.InputMax)) return null;
        double span = (codeMax ?? r.InputMax) - codeMin;
        double F(int code) => Math.Clamp((code - codeMin) / span, 0, 1);
        return new ProfileRow(r.Name, F(r.RCode), F(r.GCode), F(r.BCode), r.InputMax, r.X, r.Y, r.Z);
    }

    /// <summary>
    /// Finds the black, white and full red, green and blue readings. Repeated readings of the same
    /// patch are averaged, dropping the highest and lowest when there are four or more.
    /// </summary>
    /// <exception cref="IccProfileException">An anchor is missing or the readings make no sense.</exception>
    public static MeasurementSummary Summarize(IReadOnlyList<ProfileRow> rows)
    {
        var black = Anchor(rows, 0, 0, 0);
        var white = Anchor(rows, 1, 1, 1);
        var red = Anchor(rows, 1, 0, 0);
        var green = Anchor(rows, 0, 1, 0);
        var blue = Anchor(rows, 0, 0, 1);
        if (white.Y <= black.Y) throw new IccProfileException("Measured white must be brighter than measured black");
        if (red.Y <= black.Y || green.Y <= black.Y || blue.Y <= black.Y) throw new IccProfileException("Measured RGB primaries are invalid");
        return new MeasurementSummary(black, white, red, green, blue);
    }

    /// <summary>True when the readings hold black, white and the three primaries.</summary>
    public static bool HasAnchors(IReadOnlyList<ProfileRow> rows)
    {
        try
        {
            Summarize(rows);
            return true;
        }
        catch (IccProfileException)
        {
            return false;
        }
    }

    private static ProfileRow Anchor(IReadOnlyList<ProfileRow> rows, double r, double g, double b)
    {
        if (ExactAnchor(rows, r, g, b) is { } exact) return exact;
        double Distance(ProfileRow row) => Math.Abs(row.R - r) + Math.Abs(row.G - g) + Math.Abs(row.B - b);
        var closest = rows.MinBy(Distance);
        return closest is not null && Distance(closest) <= 0.02 ? closest
            : throw new IccProfileException("Required black, white and primary measurements are missing");
    }

    /// <summary>Averages exact readings of one anchor, when available.</summary>
    public static ProfileRow? ExactAnchor(IReadOnlyList<ProfileRow> rows, double r, double g, double b)
    {
        var exact = rows.Where(row => Math.Abs(row.R - r) < 1e-9 && Math.Abs(row.G - g) < 1e-9 && Math.Abs(row.B - b) < 1e-9).ToList();
        if (exact.Count == 0) return null;

        double Robust(Func<ProfileRow, double> axis)
        {
            var values = exact.Select(axis).OrderBy(v => v).ToList();
            if (values.Count >= 4) values = values.Skip(1).Take(values.Count - 2).ToList();
            return values.Average();
        }
        return exact[0] with { X = Robust(row => row.X), Y = Robust(row => row.Y), Z = Robust(row => row.Z) };
    }

    private static string Quote(string value) => value.Replace('\\', '/').Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');

    private static string N(double value) => value.ToString("0.00000000", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes a CTI3 file: device RGB in percent and XYZ normalised so the measured white has Y = 100,
    /// with the absolute white luminance in LUMINANCE_XYZ_CDM2.
    /// </summary>
    public static string MakeTi3(IReadOnlyList<ProfileRow> rows, string description, string instrument, DateTime? created = null)
    {
        var white = Summarize(rows).White;
        double wy = white.Y;
        var text = new StringBuilder();
        text.Append("CTI3\n\n");
        text.Append("DESCRIPTOR \"TPGC measured display profile\"\n");
        text.Append("ORIGINATOR \"TPGC\"\n");
        text.Append("CREATED \"").Append((created ?? DateTime.Now).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)).Append("\"\n");
        text.Append("DEVICE_CLASS \"DISPLAY\"\n");
        text.Append("COLOR_REP \"RGB_XYZ\"\n");
        text.Append("TARGET_INSTRUMENT \"").Append(Quote(instrument)).Append("\"\n");
        text.Append("LUMINANCE_XYZ_CDM2 \"").Append(N(white.X)).Append(' ').Append(N(white.Y)).Append(' ').Append(N(white.Z)).Append("\"\n");
        text.Append("NORMALIZED_TO_Y_100 \"YES\"\n");
        text.Append("PROFILE_DESCRIPTION \"").Append(Quote(description)).Append("\"\n\n");
        text.Append("NUMBER_OF_FIELDS 7\nBEGIN_DATA_FORMAT\nSAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z\nEND_DATA_FORMAT\n\n");
        text.Append("NUMBER_OF_SETS ").Append(rows.Count.ToString(CultureInfo.InvariantCulture)).Append("\nBEGIN_DATA\n");
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            text.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(' ')
                .Append(N(100 * row.R)).Append(' ').Append(N(100 * row.G)).Append(' ').Append(N(100 * row.B)).Append(' ')
                .Append(N(100 * row.X / wy)).Append(' ').Append(N(100 * row.Y / wy)).Append(' ').Append(N(100 * row.Z / wy)).Append('\n');
        }
        text.Append("END_DATA\n");
        return text.ToString();
    }

    /// <summary>
    /// Reads the patches of a targen .ti1 chart. Neutral patches are named "ICC White",
    /// "ICC Black" or "ICC Grey N", full primaries "ICC Red 100" and so on, the rest "ICC Optimized N".
    /// </summary>
    /// <exception cref="IccProfileException">The chart has no RGB data.</exception>
    public static List<ProfilePatch> ParseTi1(string text)
    {
        var fields = new List<string>();
        var rows = new List<string[]>();
        bool inFormat = false, inData = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "BEGIN_DATA_FORMAT") { inFormat = true; continue; }
            if (line == "END_DATA_FORMAT") { inFormat = false; continue; }
            if (line == "BEGIN_DATA") { inData = true; continue; }
            if (line == "END_DATA") break;
            if (inFormat && line.Length > 0) fields.AddRange(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            else if (inData && line.Length > 0)
            {
                var values = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (values.Length >= fields.Count) rows.Add(values);
            }
        }
        int ri = fields.IndexOf("RGB_R"), gi = fields.IndexOf("RGB_G"), bi = fields.IndexOf("RGB_B");
        if (rows.Count == 0 || ri < 0 || gi < 0 || bi < 0) throw new IccProfileException("ArgyllCMS targen produced an invalid RGB test chart");
        var patches = new List<ProfilePatch>();
        for (int i = 0; i < rows.Count; i++)
        {
            double V(int index) => Math.Clamp(double.Parse(rows[i][index], CultureInfo.InvariantCulture) / 100, 0, 1);
            double r = V(ri), g = V(gi), b = V(bi);
            string name;
            if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 1e-7)
            {
                int level = (int)Math.Round(r * 100, MidpointRounding.AwayFromZero);
                name = level == 100 ? "ICC White" : level == 0 ? "ICC Black" : "ICC Grey " + level.ToString(CultureInfo.InvariantCulture);
            }
            else if (r == 1 && g == 0 && b == 0) name = "ICC Red 100";
            else if (r == 0 && g == 1 && b == 0) name = "ICC Green 100";
            else if (r == 0 && g == 0 && b == 1) name = "ICC Blue 100";
            else name = "ICC Optimized " + (i + 1).ToString(CultureInfo.InvariantCulture);
            patches.Add(new ProfilePatch(r, g, b, name));
        }
        return patches;
    }

    /// <summary>
    /// Reads the device and XYZ rows of a CTI3 file (as written by <see cref="MakeTi3"/>): device
    /// values as fractions and XYZ in cd/m2 when LUMINANCE_XYZ_CDM2 is present, otherwise relative.
    /// </summary>
    public static List<ProfileRow> ParseTi3(string text)
    {
        double scale = 1;
        var lum = System.Text.RegularExpressions.Regex.Match(text, "LUMINANCE_XYZ_CDM2\\s+\"\\s*[-0-9.eE+]+\\s+([-0-9.eE+]+)");
        if (lum.Success && double.TryParse(lum.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && y > 0) scale = y / 100;
        var fields = new List<string>();
        var result = new List<ProfileRow>();
        bool inFormat = false, inData = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "BEGIN_DATA_FORMAT") { inFormat = true; continue; }
            if (line == "END_DATA_FORMAT") { inFormat = false; continue; }
            if (line == "BEGIN_DATA") { inData = true; continue; }
            if (line == "END_DATA") break;
            if (inFormat && line.Length > 0) fields.AddRange(line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            else if (inData && line.Length > 0)
            {
                var v = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (v.Length < fields.Count) continue;
                double F(string field) => double.Parse(v[fields.IndexOf(field)], CultureInfo.InvariantCulture);
                if (!fields.Contains("RGB_R") || !fields.Contains("XYZ_X")) continue;
                result.Add(new ProfileRow("Patch " + v[0], F("RGB_R") / 100, F("RGB_G") / 100, F("RGB_B") / 100, 255,
                    F("XYZ_X") * scale, F("XYZ_Y") * scale, F("XYZ_Z") * scale));
            }
        }
        return result;
    }
}
