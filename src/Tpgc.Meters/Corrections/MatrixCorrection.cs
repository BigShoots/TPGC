using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>
/// A colorimeter correction matrix (CCMX): a 3 by 3 matrix made for one instrument on one
/// display. Corrected XYZ = matrix x measured XYZ.
/// </summary>
public sealed partial class MatrixCorrection
{
    private MatrixCorrection()
    {
    }

    public string Descriptor { get; private init; } = string.Empty;
    public string Display { get; private init; } = string.Empty;
    public string Technology { get; private init; } = string.Empty;
    public string Instrument { get; private init; } = string.Empty;
    public string Reference { get; private init; } = string.Empty;
    public string Originator { get; private init; } = string.Empty;
    public string Created { get; private init; } = string.Empty;

    /// <summary>Rows of the matrix, three numbers each.</summary>
    public IReadOnlyList<IReadOnlyList<double>> Matrix { get; private init; } = [];

    /// <summary>The text the matrix was read from.</summary>
    public string Text { get; private init; } = string.Empty;

    /// <summary>True when the text starts with the CCMX file signature.</summary>
    public static bool LooksLikeCcmx(string text) => SignatureRegex().IsMatch(text ?? string.Empty);

    /// <summary>
    /// Checks the structure of a CCMX file: signature, instrument, XYZ colour representation,
    /// and a 3 by 3 numeric matrix.
    /// </summary>
    /// <returns>Null when the file is valid, otherwise the problem.</returns>
    public static string? Validate(string text)
    {
        if (string.IsNullOrEmpty(text) || !LooksLikeCcmx(text))
        {
            return "Not a CCMX file";
        }

        if (!InstrumentRegex().IsMatch(text))
        {
            return "Invalid CCMX file: missing instrument";
        }

        if (!ColorRepRegex().IsMatch(text))
        {
            return "Invalid CCMX file: COLOR_REP must be XYZ";
        }

        if (!FieldsRegex().IsMatch(text) || !SetsRegex().IsMatch(text))
        {
            return "Invalid CCMX file: expected a 3 by 3 matrix";
        }

        if (!FormatRegex().IsMatch(text))
        {
            return "Invalid CCMX file: missing XYZ data format";
        }

        Match data = DataRegex().Match(text);
        if (!data.Success)
        {
            return "Invalid CCMX file: missing matrix data";
        }

        string[] rows = data.Groups[1].Value.Split('\n').Select(r => r.Trim()).Where(r => r.Length > 0).ToArray();
        if (rows.Length != 3)
        {
            return "Invalid CCMX file: expected exactly three matrix rows";
        }

        foreach (string row in rows)
        {
            string[] values = row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (values.Length != 3)
            {
                return "Invalid CCMX file: each matrix row must contain three numbers";
            }

            if (values.Any(v => !NumberRegex().IsMatch(v)))
            {
                return "Invalid CCMX file: non-numeric matrix value";
            }
        }

        return null;
    }

    /// <summary>Reads a CCMX file.</summary>
    public static MatrixCorrection Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Reads the text of a CCMX file.</summary>
    /// <exception cref="FormatException">The file is not a valid CCMX.</exception>
    public static MatrixCorrection Parse(string text)
    {
        string? problem = Validate(text);
        if (problem is not null)
        {
            throw new FormatException(problem);
        }

        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("BEGIN_DATA", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            Match field = HeaderFieldRegex().Match(line);
            if (field.Success && !field.Groups[1].Value.Equals("KEYWORD", StringComparison.OrdinalIgnoreCase))
            {
                header.TryAdd(field.Groups[1].Value, field.Groups[2].Value);
            }
        }

        string Field(string name) => header.TryGetValue(name, out string? value) ? value : string.Empty;
        Match data = DataRegex().Match(text);
        var rows = data.Groups[1].Value.Split('\n')
            .Select(r => r.Trim())
            .Where(r => r.Length > 0)
            .Select(r => (IReadOnlyList<double>)r.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(v => double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture))
                .ToArray())
            .ToArray();
        return new MatrixCorrection
        {
            Descriptor = Field("DESCRIPTOR"),
            Display = Field("DISPLAY"),
            Technology = Field("TECHNOLOGY"),
            Instrument = Field("INSTRUMENT"),
            Reference = Field("REFERENCE"),
            Originator = Field("ORIGINATOR"),
            Created = Field("CREATED"),
            Matrix = rows,
            Text = text,
        };
    }

    /// <summary>Builds a CCMX file around a supplied matrix.</summary>
    /// <param name="name">Profile name: written as DESCRIPTOR and DISPLAY.</param>
    /// <param name="instrument">ArgyllCMS instrument name of the colorimeter it corrects.</param>
    /// <param name="technologyKey">Display technology key.</param>
    /// <param name="reference">The REFERENCE text: where the matrix came from.</param>
    /// <param name="matrix">Three rows of three numbers.</param>
    /// <param name="created">Creation time to record.</param>
    /// <exception cref="ArgumentException">The matrix is not 3 by 3 or holds a value that is not finite.</exception>
    public static string Build(string name, string instrument, string? technologyKey, string reference, double[,] matrix, DateTimeOffset created)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.GetLength(0) != 3 || matrix.GetLength(1) != 3)
        {
            throw new ArgumentException("The matrix must be 3 by 3.", nameof(matrix));
        }

        foreach (double value in matrix)
        {
            if (!double.IsFinite(value))
            {
                throw new ArgumentException("Every matrix value must be a finite number.", nameof(matrix));
            }
        }

        string cleanName = DisplayTechnologies.CleanHeaderValue(name);
        var text = new StringBuilder();
        text.Append("CCMX\n\n");
        text.Append("DESCRIPTOR \"").Append(cleanName).Append("\"\n");
        text.Append("INSTRUMENT \"").Append(DisplayTechnologies.CleanHeaderValue(instrument)).Append("\"\n");
        text.Append("DISPLAY \"").Append(cleanName).Append("\"\n");
        text.Append("TECHNOLOGY \"").Append(DisplayTechnologies.MatrixTechnologyName(technologyKey)).Append("\"\n");
        text.Append("DISPLAY_TYPE_BASE_ID \"1\"\n");
        text.Append("DISPLAY_TYPE_REFRESH \"").Append(DisplayTechnologies.IsRefreshDisplay(technologyKey) ? "YES" : "NO").Append("\"\n");
        text.Append("REFERENCE \"").Append(DisplayTechnologies.CleanHeaderValue(reference)).Append("\"\n");
        text.Append("ORIGINATOR \"TPGC\"\n");
        text.Append("CREATED \"").Append(created.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture)).Append("\"\n");
        text.Append("COLOR_REP \"XYZ\"\n\n");
        text.Append("NUMBER_OF_FIELDS 3\n");
        text.Append("BEGIN_DATA_FORMAT\n");
        text.Append("XYZ_X XYZ_Y XYZ_Z\n");
        text.Append("END_DATA_FORMAT\n\n");
        text.Append("NUMBER_OF_SETS 3\n");
        text.Append("BEGIN_DATA\n");
        for (int r = 0; r < 3; r++)
        {
            text.Append(FormatValue(matrix[r, 0])).Append(' ')
                .Append(FormatValue(matrix[r, 1])).Append(' ')
                .Append(FormatValue(matrix[r, 2])).Append('\n');
        }

        text.Append("END_DATA\n");
        return text.ToString();
    }

    /// <summary>
    /// Reads a matrix from JSON: either {"matrix": [[...],[...],[...]]} or a bare 3 by 3 array.
    /// </summary>
    /// <exception cref="FormatException">The JSON is not a 3 by 3 numeric matrix.</exception>
    public static double[,] ParseMatrixJson(string json)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            root = document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new FormatException("The file is not valid JSON.", ex);
        }

        JsonElement matrix = root;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("matrix", out JsonElement inner))
        {
            matrix = inner;
        }

        if (matrix.ValueKind != JsonValueKind.Array || matrix.GetArrayLength() != 3
            || matrix.EnumerateArray().Any(row => row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 3))
        {
            throw new FormatException("Matrix must be a 3x3 array.");
        }

        var result = new double[3, 3];
        int r = 0;
        foreach (JsonElement row in matrix.EnumerateArray())
        {
            int c = 0;
            foreach (JsonElement cell in row.EnumerateArray())
            {
                double value = cell.ValueKind switch
                {
                    JsonValueKind.Number => cell.GetDouble(),
                    JsonValueKind.String when double.TryParse(cell.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) => parsed,
                    _ => double.NaN,
                };
                if (!double.IsFinite(value))
                {
                    throw new FormatException("Matrix values must be numeric.");
                }

                result[r, c++] = value;
            }

            r++;
        }

        return result;
    }

    /// <summary>The identity matrix.</summary>
    public static double[,] Identity() => new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

    /// <summary>The matrix as a 3 by 3 array.</summary>
    public double[,] ToArray()
    {
        var result = new double[3, 3];
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                result[r, c] = Matrix[r][c];
            }
        }

        return result;
    }

    private static string FormatValue(double value)
    {
        // Twelve significant digits, trailing zeros removed.
        string text = value.ToString("G12", CultureInfo.InvariantCulture);
        return text.Contains('E') ? value.ToString("0.###########", CultureInfo.InvariantCulture) : text;
    }

    [GeneratedRegex(@"\ACCMX[ \t]*(?:\r?\n|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignatureRegex();

    [GeneratedRegex(@"^INSTRUMENT\s+""[^""]+""", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex InstrumentRegex();

    [GeneratedRegex(@"^COLOR_REP\s+""?XYZ""?[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ColorRepRegex();

    [GeneratedRegex(@"^NUMBER_OF_FIELDS\s+3[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FieldsRegex();

    [GeneratedRegex(@"^NUMBER_OF_SETS\s+3[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SetsRegex();

    [GeneratedRegex(@"^BEGIN_DATA_FORMAT[ \t]*\r?\n\s*XYZ_X\s+XYZ_Y\s+XYZ_Z\s*\r?\nEND_DATA_FORMAT[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FormatRegex();

    [GeneratedRegex(@"^BEGIN_DATA[ \t]*\r?\n(.*?)^END_DATA[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DataRegex();

    [GeneratedRegex(@"^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^([A-Z_][A-Z0-9_]*)\s+""([^""]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderFieldRegex();
}
