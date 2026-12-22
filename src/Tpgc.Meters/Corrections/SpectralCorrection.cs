using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>One spectral sample set of a CCSS file: a red, green, blue or white patch.</summary>
/// <param name="Id">The SAMPLE_ID value.</param>
/// <param name="Label">"Red", "Green", "Blue", "White", or "Set n" after the fourth.</param>
/// <param name="Values">Spectral power, one value per wavelength.</param>
/// <param name="PeakNm">Wavelength of the highest value.</param>
/// <param name="PeakValue">The highest value.</param>
public sealed record SpectralSample(string Id, string Label, IReadOnlyList<double> Values, double PeakNm, double PeakValue);

/// <summary>A spectral display correction (CCSS): its header fields and its sample sets.</summary>
public sealed partial class SpectralCorrection
{
    private static readonly string[] DefaultLabels = ["Red", "Green", "Blue", "White"];

    private SpectralCorrection()
    {
    }

    public string Descriptor { get; private init; } = string.Empty;
    public string Originator { get; private init; } = string.Empty;
    public string Created { get; private init; } = string.Empty;
    public string Manufacturer { get; private init; } = string.Empty;
    public string ManufacturerId { get; private init; } = string.Empty;
    public string Display { get; private init; } = string.Empty;
    public string Technology { get; private init; } = string.Empty;
    public string Reference { get; private init; } = string.Empty;

    /// <summary>The DISPLAY_TYPE_REFRESH value, "YES", "NO" or empty.</summary>
    public string DisplayTypeRefresh { get; private init; } = string.Empty;

    /// <summary>Number of spectral bands.</summary>
    public int Bands { get; private init; }

    public double StartNm { get; private init; }
    public double EndNm { get; private init; }

    /// <summary>The SPECTRAL_NORM value, or 0 when absent.</summary>
    public double Norm { get; private init; }

    /// <summary>Highest value over every sample, at least a tiny positive number.</summary>
    public double MaxValue { get; private init; }

    /// <summary>Wavelength of each band, in nanometres.</summary>
    public IReadOnlyList<double> Wavelengths { get; private init; } = [];

    public IReadOnlyList<SpectralSample> Samples { get; private init; } = [];

    /// <summary>The text the correction was read from.</summary>
    public string Text { get; private init; } = string.Empty;

    /// <summary>A title: the descriptor, else the display, else the fallback.</summary>
    public string Title(string fallback) =>
        Descriptor.Length > 0 ? Descriptor : Display.Length > 0 ? Display : fallback;

    /// <summary>
    /// True for an RGB panel with no white emitter (QD-OLED, RGB OLED, RGB LED), whose fourth
    /// sample is the red, green and blue emitters lit together rather than a white emitter.
    /// </summary>
    public bool IsRgbWithoutWhiteEmitter
    {
        get
        {
            string text = string.Join(' ', new[] { Technology, Display, Descriptor }.Where(s => s.Length > 0)).ToUpperInvariant();
            bool hasWhite = WhiteEmitterRegex().IsMatch(text);
            bool rgb = RgbDisplayRegex().IsMatch(text);
            return rgb && !hasWhite;
        }
    }

    /// <summary>Reads a CCSS file.</summary>
    public static SpectralCorrection Load(string path) => Parse(File.ReadAllText(path));

    /// <summary>Reads the text of a CCSS file.</summary>
    /// <exception cref="FormatException">The text holds no spectral data.</exception>
    public static SpectralCorrection Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var wavelengths = new List<double>();
        var rawSamples = new List<(string Id, List<double> Values)>();
        bool inFormat = false, inData = false, formatSeen = false;
        int bands = 0;
        double start = 0, end = 0, norm = 0;

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (!inFormat && !inData)
            {
                Match field = HeaderFieldRegex().Match(line);
                if (field.Success && !field.Groups[1].Value.Equals("KEYWORD", StringComparison.OrdinalIgnoreCase))
                {
                    header.TryAdd(field.Groups[1].Value, field.Groups[2].Value.Replace("\"\"", "\""));
                }

                if (BeginFormatRegex().IsMatch(line))
                {
                    inFormat = true;
                    continue;
                }

                if (BeginDataRegex().IsMatch(line))
                {
                    inData = true;
                    continue;
                }

                continue;
            }

            if (inFormat)
            {
                if (EndFormatRegex().IsMatch(line))
                {
                    inFormat = false;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line) || formatSeen)
                {
                    continue;
                }

                formatSeen = true;
                foreach (string name in Words(line))
                {
                    Match spec = SpecFieldRegex().Match(name);
                    if (spec.Success)
                    {
                        wavelengths.Add(Number(spec.Groups[1].Value));
                    }
                }

                continue;
            }

            if (EndDataRegex().IsMatch(line))
            {
                break;
            }

            string[] fields = Words(line);
            if (fields.Length < 2)
            {
                continue;
            }

            int limit = wavelengths.Count > 0 ? wavelengths.Count : fields.Length - 1;
            var values = new List<double>(limit);
            for (int i = 1; i <= limit && i < fields.Length; i++)
            {
                string cleaned = NumberCharsRegex().Replace(fields[i], string.Empty);
                values.Add(cleaned.Length > 0 && double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0);
            }

            if (values.Count > 0)
            {
                rawSamples.Add((fields[0], values));
            }
        }

        string Field(string name) => header.TryGetValue(name, out string? value) ? value : string.Empty;
        bands = (int)NumberOrZero(Field("SPECTRAL_BANDS"));
        start = NumberOrZero(Field("SPECTRAL_START_NM"));
        end = NumberOrZero(Field("SPECTRAL_END_NM"));
        norm = NumberOrZero(Field("SPECTRAL_NORM"));

        if (wavelengths.Count == 0 && bands > 0 && end > start)
        {
            double step = bands > 1 ? (end - start) / (bands - 1) : 1;
            for (int i = 0; i < bands; i++)
            {
                wavelengths.Add(start + step * i);
            }
        }

        if (wavelengths.Count == 0 || rawSamples.Count == 0)
        {
            throw new FormatException("No spectral data found in the CCSS file.");
        }

        if (bands == 0)
        {
            bands = wavelengths.Count;
        }

        if (start == 0)
        {
            start = wavelengths[0];
        }

        if (end == 0)
        {
            end = wavelengths[^1];
        }

        double globalMax = 0;
        var samples = new List<SpectralSample>();
        foreach ((string id, List<double> values) in rawSamples)
        {
            int count = Math.Min(values.Count, wavelengths.Count);
            if (count <= 0)
            {
                continue;
            }

            double[] kept = values.Take(count).ToArray();
            int peakIndex = 0;
            double peak = double.NegativeInfinity;
            for (int i = 0; i < kept.Length; i++)
            {
                if (kept[i] > peak)
                {
                    peak = kept[i];
                    peakIndex = i;
                }

                globalMax = Math.Max(globalMax, kept[i]);
            }

            int index = samples.Count;
            string label = index < DefaultLabels.Length ? DefaultLabels[index] : "Set " + (index + 1).ToString(CultureInfo.InvariantCulture);
            samples.Add(new SpectralSample(id, label, kept, wavelengths[peakIndex], peak > 0 ? peak : 0));
        }

        if (samples.Count == 0)
        {
            throw new FormatException("No usable spectral samples found.");
        }

        return new SpectralCorrection
        {
            Descriptor = Field("DESCRIPTOR"),
            Originator = Field("ORIGINATOR"),
            Created = Field("CREATED"),
            Manufacturer = Field("MANUFACTURER"),
            ManufacturerId = Field("MANUFACTURER_ID"),
            Display = Field("DISPLAY"),
            Technology = Field("TECHNOLOGY"),
            Reference = Field("REFERENCE"),
            DisplayTypeRefresh = Field("DISPLAY_TYPE_REFRESH"),
            Bands = bands,
            StartNm = start,
            EndNm = end,
            Norm = norm,
            MaxValue = globalMax > 0 ? globalMax : 1,
            Wavelengths = wavelengths,
            Samples = samples,
            Text = text,
        };
    }

    /// <summary>
    /// Builds a CCSS file from spectral sets that are resampled to 1 nm steps from 380 to 780 nm.
    /// The values are written as they are; SPECTRAL_NORM records the highest value.
    /// </summary>
    /// <param name="wavelengths">Wavelength of each input value, ascending.</param>
    /// <param name="sets">Red, green and blue sets, and optionally white.</param>
    /// <param name="profileName">Name the user gave the profile; also the DESCRIPTOR.</param>
    /// <param name="originalFileName">Name of the imported file, used when the profile name says nothing.</param>
    /// <param name="originator">The ORIGINATOR text.</param>
    /// <param name="created">Creation time to record.</param>
    /// <returns>The file text, with every keyword declared.</returns>
    /// <exception cref="FormatException">Fewer than ten wavelengths or fewer than three sets.</exception>
    public static string Build(
        IReadOnlyList<double> wavelengths,
        IReadOnlyList<IReadOnlyList<double>> sets,
        string profileName,
        string? originalFileName,
        string originator,
        DateTimeOffset created)
    {
        ArgumentNullException.ThrowIfNull(wavelengths);
        ArgumentNullException.ThrowIfNull(sets);
        if (wavelengths.Count < 10)
        {
            throw new FormatException("At least ten wavelengths are needed to build a CCSS.");
        }

        if (sets.Count is < 3 or > 4)
        {
            throw new FormatException("A CCSS needs red, green and blue sets, and optionally white.");
        }

        var resampled = new double[sets.Count][];
        double norm = 0;
        for (int s = 0; s < sets.Count; s++)
        {
            resampled[s] = new double[401];
            for (int nm = 380; nm <= 780; nm++)
            {
                double value = Interpolate(wavelengths, sets[s], nm);
                resampled[s][nm - 380] = value;
                norm = Math.Max(norm, value);
            }
        }

        if (norm <= 0)
        {
            norm = 1;
        }

        (string display, string technology) = GuessDisplayAndTechnology(profileName, originalFileName);
        var text = new StringBuilder();
        text.Append("CCSS   \n\n");
        text.Append("DESCRIPTOR \"").Append(DisplayTechnologies.CleanHeaderValue(profileName)).Append("\"\n");
        text.Append("ORIGINATOR \"").Append(DisplayTechnologies.CleanHeaderValue(originator)).Append("\"\n");
        text.Append("CREATED \"").Append(created.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture)).Append("\"\n");
        text.Append("DISPLAY \"").Append(DisplayTechnologies.CleanHeaderValue(display)).Append("\"\n");
        if (technology.Length > 0)
        {
            text.Append("TECHNOLOGY \"").Append(DisplayTechnologies.CleanHeaderValue(technology)).Append("\"\n");
        }

        text.Append("DISPLAY_TYPE_REFRESH \"NO\"\n");
        text.Append("REFERENCE \"User provided\"\n");
        text.Append("SPECTRAL_BANDS \"401\"\n");
        text.Append("SPECTRAL_START_NM \"380.000000\"\n");
        text.Append("SPECTRAL_END_NM \"780.000000\"\n");
        text.Append("SPECTRAL_NORM \"").Append(F6(norm)).Append("\"\n\n");
        text.Append("NUMBER_OF_FIELDS 402\n");
        text.Append("BEGIN_DATA_FORMAT\n");
        text.Append("SAMPLE_ID");
        for (int nm = 380; nm <= 780; nm++)
        {
            text.Append(" SPEC_").Append(nm.ToString(CultureInfo.InvariantCulture));
        }

        text.Append("\nEND_DATA_FORMAT\n\n");
        text.Append("NUMBER_OF_SETS ").Append(sets.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("BEGIN_DATA\n");
        for (int s = 0; s < sets.Count; s++)
        {
            text.Append((s + 1).ToString(CultureInfo.InvariantCulture));
            foreach (double value in resampled[s])
            {
                text.Append(' ').Append(F6(value));
            }

            text.Append('\n');
        }

        text.Append("END_DATA\n");
        return CorrectionLibrary.NormalizeKeywords(text.ToString());
    }

    /// <summary>
    /// Guesses the DISPLAY and TECHNOLOGY fields from a profile or file name such as
    /// "LG C2 (WRGB OLED)" or "QD-OLED Samsung S95B".
    /// </summary>
    public static (string Display, string Technology) GuessDisplayAndTechnology(string? profileName, string? originalFileName)
    {
        string source = string.IsNullOrEmpty(profileName) ? originalFileName ?? string.Empty : profileName;
        string name = CleanName(source);
        string display = name;
        string technology = string.Empty;
        Match bracket = TrailingBracketRegex().Match(name);
        if (bracket.Success)
        {
            display = CleanName(bracket.Groups[1].Value);
            technology = CleanName(bracket.Groups[2].Value);
        }
        else
        {
            Match leading = LeadingTechnologyRegex().Match(name);
            if (leading.Success)
            {
                display = CleanName(leading.Groups[2].Value);
                technology = CleanName(leading.Groups[1].Value);
            }
        }

        if (display.Length == 0 && !string.IsNullOrEmpty(profileName))
        {
            display = profileName;
        }

        return (display, technology);
    }

    /// <summary>
    /// Linear interpolation of a spectral set at a wavelength. Outside the measured range the
    /// nearest end value is used.
    /// </summary>
    public static double Interpolate(IReadOnlyList<double> wavelengths, IReadOnlyList<double> values, double nm)
    {
        int n = Math.Min(wavelengths.Count, values.Count);
        if (n == 0)
        {
            return 0;
        }

        if (nm <= wavelengths[0])
        {
            return values[0];
        }

        if (nm >= wavelengths[n - 1])
        {
            return values[n - 1];
        }

        for (int i = 0; i < n - 1; i++)
        {
            if (wavelengths[i] <= nm && wavelengths[i + 1] >= nm)
            {
                double span = wavelengths[i + 1] - wavelengths[i];
                double t = span > 0 ? (nm - wavelengths[i]) / span : 0;
                return values[i] + t * (values[i + 1] - values[i]);
            }
        }

        return 0;
    }

    internal static string F6(double value) => value.ToString("F6", CultureInfo.InvariantCulture);

    private static string CleanName(string text)
    {
        string name = CcssCsvSuffixRegex().Replace(text, string.Empty);
        name = MeterSuffixRegex().Replace(name, string.Empty);
        name = name.Replace('_', ' ');
        return MultiSpaceRegex().Replace(name, " ").Trim();
    }

    private static string[] Words(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    private static double NumberOrZero(string text)
    {
        Match match = LeadingNumberRegex().Match(text);
        return match.Success ? Number(match.Value) : 0;
    }

    [GeneratedRegex(@"^([A-Z_][A-Z0-9_]*)\s+""((?:[^""]|"""")*)""\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderFieldRegex();

    [GeneratedRegex(@"^BEGIN_DATA_FORMAT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BeginFormatRegex();

    [GeneratedRegex(@"^END_DATA_FORMAT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndFormatRegex();

    [GeneratedRegex(@"^BEGIN_DATA\b(?!_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BeginDataRegex();

    [GeneratedRegex(@"^END_DATA\b(?!_)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndDataRegex();

    [GeneratedRegex(@"^SPEC_([0-9]+(?:\.[0-9]+)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecFieldRegex();

    [GeneratedRegex(@"[^0-9eE.\-+]", RegexOptions.CultureInvariant)]
    private static partial Regex NumberCharsRegex();

    [GeneratedRegex(@"^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingNumberRegex();

    [GeneratedRegex(@"\b(?:WRGB|RGBW|WOLED|W-OLED|W OLED)\b", RegexOptions.CultureInvariant)]
    private static partial Regex WhiteEmitterRegex();

    [GeneratedRegex(@"\bRGB\b|\bQD[- ]?OLED\b|\bJOLED\b", RegexOptions.CultureInvariant)]
    private static partial Regex RgbDisplayRegex();

    [GeneratedRegex(@"\.(?:ccss|csv)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CcssCsvSuffixRegex();

    [GeneratedRegex(@"_-_.*$", RegexOptions.CultureInvariant)]
    private static partial Regex MeterSuffixRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"^(.*)\s+\(([^)]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBracketRegex();

    [GeneratedRegex(@"^(QD-OLED|WRGB OLED|RGB OLED|LCD|CRT|Plasma|Projector|White LED|RGB LED|CCFL|Wide Gamut CCFL|PFS Phosphor|RG Phosphor)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingTechnologyRegex();
}
