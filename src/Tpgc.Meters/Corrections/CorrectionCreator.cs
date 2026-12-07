using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>A patch measured to make a correction, with code values from 0 to 1.</summary>
public sealed record CreationPatch(string Name, double R, double G, double B);

/// <summary>A spectrum reported by an instrument.</summary>
/// <param name="StartNm">First wavelength.</param>
/// <param name="EndNm">Last wavelength.</param>
/// <param name="Values">Evenly spaced values from <paramref name="StartNm"/> to <paramref name="EndNm"/>.</param>
public sealed record MeasuredSpectrum(double StartNm, double EndNm, IReadOnlyList<double> Values);

/// <summary>One reading of a patch: XYZ in cd/m², and the spectrum when the instrument reports one.</summary>
public sealed record PatchReading(double X, double Y, double Z, MeasuredSpectrum? Spectrum = null);

/// <summary>An instrument taking readings for a correction.</summary>
public interface IPatchReader : IAsyncDisposable
{
    /// <summary>Reads whatever is under the instrument.</summary>
    Task<PatchReading> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>An instrument as it is described in the measurement files.</summary>
/// <param name="Name">ArgyllCMS instrument name.</param>
/// <param name="Spectral">True for a spectrometer.</param>
/// <param name="DisplayTypeFlag">The -y value a colorimeter was read with: "l" or "c".</param>
public sealed record CreationInstrument(string Name, bool Spectral, string DisplayTypeFlag = "l");

/// <summary>
/// Makes corrections from measurements: a CCSS from a spectrometer's readings of the red,
/// green, blue and white patches, or a CCMX from a reference instrument's and a colorimeter's
/// readings of them. The readings are written as ArgyllCMS measurement files and ccxxmake
/// builds the correction from them.
/// </summary>
public sealed partial class CorrectionCreator
{
    private readonly IArgyllToolRunner _tools;
    private readonly Func<DateTimeOffset> _clock;

    public CorrectionCreator(IArgyllToolRunner tools, Func<DateTimeOffset>? clock = null)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>The patches ccxxmake measures for a correction, in its order: red, green, blue, white.</summary>
    public static IReadOnlyList<CreationPatch> Patches { get; } =
    [
        new("Red", 1, 0, 0),
        new("Green", 0, 1, 0),
        new("Blue", 0, 0, 1),
        new("White", 1, 1, 1),
    ];

    /// <summary>Shows each patch and reads it.</summary>
    /// <param name="reader">The instrument.</param>
    /// <param name="showPatch">Puts a patch on screen; returns once it is displayed and settled.</param>
    /// <param name="progress">Receives a line per patch.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public static async Task<IReadOnlyList<PatchReading>> MeasureAsync(
        IPatchReader reader,
        Func<CreationPatch, CancellationToken, Task> showPatch,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(showPatch);
        var readings = new List<PatchReading>(Patches.Count);
        for (int i = 0; i < Patches.Count; i++)
        {
            CreationPatch patch = Patches[i];
            progress?.Report($"Measuring {patch.Name.ToLowerInvariant()} ({i + 1} of {Patches.Count})");
            await showPatch(patch, cancellationToken).ConfigureAwait(false);
            readings.Add(await reader.ReadAsync(cancellationToken).ConfigureAwait(false));
        }

        return readings;
    }

    /// <summary>Builds a CCSS from a spectrometer's readings.</summary>
    /// <param name="name">Profile name, written as the display and description.</param>
    /// <param name="technologyKey">Display technology key.</param>
    /// <param name="reference">The spectrometer.</param>
    /// <param name="readings">One reading per patch in <see cref="Patches"/>, each with a spectrum.</param>
    /// <param name="cancellationToken">Stops ccxxmake.</param>
    /// <returns>The CCSS text.</returns>
    public async Task<string> CreateCcssAsync(string name, string technologyKey, CreationInstrument reference, IReadOnlyList<PatchReading> readings, CancellationToken cancellationToken = default)
    {
        string letter = TechnologyLetter(technologyKey);
        if (readings.Count != Patches.Count || readings.Any(r => r.Spectrum is null))
        {
            throw new CorrectionImportException("A CCSS needs a spectral reading of each patch from a spectrophotometer");
        }

        string ti3 = WriteTi3(readings, reference with { Spectral = true }, includeSpectrum: true, DisplayTechnologies.IsRefreshDisplay(technologyKey));
        string clean = DisplayTechnologies.CleanHeaderValue(name);
        string text = await RunCcxxmakeAsync(
            ["-S", "-t", letter, "-I", clean, "-E", clean, "-f", "reference.ti3", "output.ccss"],
            [("reference.ti3", ti3)],
            "output.ccss",
            cancellationToken).ConfigureAwait(false);
        return WithReference(text, reference.Name);
    }

    /// <summary>Builds a CCMX from a reference instrument's and a colorimeter's readings of the same patches.</summary>
    /// <param name="name">Profile name, written as the display and description.</param>
    /// <param name="technologyKey">Display technology key.</param>
    /// <param name="reference">The reference instrument.</param>
    /// <param name="referenceReadings">Its readings, one per patch.</param>
    /// <param name="target">The colorimeter being corrected, read in its uncorrected base mode.</param>
    /// <param name="targetReadings">Its readings, one per patch.</param>
    /// <param name="cancellationToken">Stops ccxxmake.</param>
    /// <returns>The CCMX text.</returns>
    public async Task<string> CreateCcmxAsync(
        string name,
        string technologyKey,
        CreationInstrument reference,
        IReadOnlyList<PatchReading> referenceReadings,
        CreationInstrument target,
        IReadOnlyList<PatchReading> targetReadings,
        CancellationToken cancellationToken = default)
    {
        string letter = TechnologyLetter(technologyKey);
        if (referenceReadings.Count != Patches.Count || targetReadings.Count != Patches.Count)
        {
            throw new CorrectionImportException("A CCMX needs a reading of each patch from both meters");
        }

        bool refresh = target.DisplayTypeFlag == "c";
        string referenceTi3 = WriteTi3(referenceReadings, reference, includeSpectrum: false, refresh);
        string targetTi3 = WriteTi3(targetReadings, target with { Spectral = false }, includeSpectrum: false, refresh);
        string clean = DisplayTechnologies.CleanHeaderValue(name);
        string text = await RunCcxxmakeAsync(
            ["-t", letter, "-I", clean, "-E", clean, "-f", "reference.ti3,target.ti3", "output.ccmx"],
            [("reference.ti3", referenceTi3), ("target.ti3", targetTi3)],
            "output.ccmx",
            cancellationToken).ConfigureAwait(false);
        return WithReference(text, reference.Name);
    }

    /// <summary>Writes readings of <see cref="Patches"/> as an ArgyllCMS measurement file (.ti3).</summary>
    /// <param name="readings">One reading per patch.</param>
    /// <param name="instrument">The instrument that took them.</param>
    /// <param name="includeSpectrum">Write the spectral values; every reading must carry the same spectrum layout.</param>
    /// <param name="refresh">Record the display as a refresh type.</param>
    public string WriteTi3(IReadOnlyList<PatchReading> readings, CreationInstrument instrument, bool includeSpectrum, bool refresh)
    {
        ArgumentNullException.ThrowIfNull(readings);
        ArgumentNullException.ThrowIfNull(instrument);
        MeasuredSpectrum? layout = includeSpectrum ? readings[0].Spectrum : null;
        if (includeSpectrum)
        {
            if (layout is null || layout.Values.Count < 2 || readings.Any(r => r.Spectrum is null || r.Spectrum.Values.Count != layout.Values.Count))
            {
                throw new CorrectionImportException("The spectral readings are missing or do not match");
            }
        }

        var text = new StringBuilder();
        text.Append("CTI3   \n\n");
        text.Append("DESCRIPTOR \"Argyll Calibration Target chart information 3\"\n");
        text.Append("ORIGINATOR \"TPGC\"\n");
        text.Append("CREATED \"").Append(_clock().ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture)).Append("\"\n");
        Keyword(text, "DEVICE_CLASS", "DISPLAY");
        Keyword(text, "COLOR_REP", "RGB_XYZ");
        Keyword(text, "TARGET_INSTRUMENT", DisplayTechnologies.CleanHeaderValue(instrument.Name));
        Keyword(text, "INSTRUMENT_TYPE_SPECTRAL", instrument.Spectral ? "YES" : "NO");
        Keyword(text, "DISPLAY_TYPE_REFRESH", refresh ? "YES" : "NO");
        Keyword(text, "DISPLAY_TYPE_BASE_ID", instrument.DisplayTypeFlag == "c" ? "2" : "1");
        Keyword(text, "NORMALIZED_TO_Y_100", "NO");
        var spectralFields = new List<string>();
        if (layout is not null)
        {
            int bands = layout.Values.Count;
            Keyword(text, "SPECTRAL_BANDS", bands.ToString(CultureInfo.InvariantCulture));
            Keyword(text, "SPECTRAL_START_NM", SpectralCorrection.F6(layout.StartNm));
            Keyword(text, "SPECTRAL_END_NM", SpectralCorrection.F6(layout.EndNm));
            Keyword(text, "SPECTRAL_NORM", "1.000000");
            for (int j = 0; j < bands; j++)
            {
                int nm = (int)(layout.StartNm + (double)j / (bands - 1) * (layout.EndNm - layout.StartNm) + 0.5);
                string field = "SPEC_" + nm.ToString("000", CultureInfo.InvariantCulture);
                spectralFields.Add(field);
                text.Append("KEYWORD \"").Append(field).Append("\"\n");
            }
        }

        text.Append('\n');
        text.Append("NUMBER_OF_FIELDS ").Append((7 + spectralFields.Count).ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("BEGIN_DATA_FORMAT\n");
        text.Append("SAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z");
        foreach (string field in spectralFields)
        {
            text.Append(' ').Append(field);
        }

        text.Append("\nEND_DATA_FORMAT\n\n");
        text.Append("NUMBER_OF_SETS ").Append(readings.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("BEGIN_DATA\n");
        for (int i = 0; i < readings.Count; i++)
        {
            CreationPatch patch = Patches[i % Patches.Count];
            PatchReading reading = readings[i];
            text.Append((i + 1).ToString(CultureInfo.InvariantCulture))
                .Append(' ').Append(SpectralCorrection.F6(patch.R * 100))
                .Append(' ').Append(SpectralCorrection.F6(patch.G * 100))
                .Append(' ').Append(SpectralCorrection.F6(patch.B * 100))
                .Append(' ').Append(SpectralCorrection.F6(reading.X))
                .Append(' ').Append(SpectralCorrection.F6(reading.Y))
                .Append(' ').Append(SpectralCorrection.F6(reading.Z));
            if (layout is not null)
            {
                foreach (double value in reading.Spectrum!.Values)
                {
                    text.Append(' ').Append(SpectralCorrection.F6(value));
                }
            }

            text.Append('\n');
        }

        text.Append("END_DATA\n");
        return text.ToString();
    }

    /// <summary>
    /// Reads the last spectrum spotread printed ("Spectrum from 380.000 to 730.000 nm in 36
    /// steps" followed by the values), or null when there is none.
    /// </summary>
    public static MeasuredSpectrum? ParseSpotreadSpectrum(string output)
    {
        MatchCollection matches = SpectrumRegex().Matches(output ?? string.Empty);
        if (matches.Count == 0)
        {
            return null;
        }

        Match match = matches[^1];
        double start = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        double end = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        int steps = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var values = new List<double>(steps);
        foreach (string part in match.Groups[4].Value.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                return null;
            }

            values.Add(value);
        }

        return values.Count == steps && steps >= 2 && end > start ? new MeasuredSpectrum(start, end, values) : null;
    }

    /// <summary>
    /// True when ArgyllCMS offers reconstructed high-resolution spectral sampling for the
    /// instrument: the i1 Pro family and the ColorMunki spectrometer family.
    /// </summary>
    public static bool SupportsHighResolution(string? model, string? usbId, bool spectrometer)
    {
        if (!spectrometer)
        {
            return false;
        }

        string usb = (usbId ?? string.Empty).ToLowerInvariant();
        if (usb is "0971:2000" or "0971:2007" or "0765:6008" or "0765:6009")
        {
            return true;
        }

        string name = (model ?? string.Empty).ToLowerInvariant();
        if (DisplayFamilyRegex().IsMatch(name))
        {
            return false;
        }

        return ProFamilyRegex().IsMatch(name) || MunkiFamilyRegex().IsMatch(name);
    }

    private static string TechnologyLetter(string technologyKey)
    {
        string? letter = CorrectionLibrary.CcxxmakeTechnology(technologyKey);
        if (string.IsNullOrEmpty(letter))
        {
            throw new CorrectionImportException("Choose a concrete display technology before creating the profile");
        }

        return letter;
    }

    private static string WithReference(string text, string instrument)
    {
        // ccxxmake can leave out the reference even when the measurement file names it.
        string name = DisplayTechnologies.CleanHeaderValue(instrument);
        Match existing = ReferenceRegex().Match(text);
        if (name.Length == 0 || (existing.Success && !string.IsNullOrWhiteSpace(existing.Groups[1].Value)))
        {
            return text;
        }

        string field = $"REFERENCE \"{name}\"";
        if (existing.Success)
        {
            return text.Remove(existing.Index, existing.Length).Insert(existing.Index, field);
        }

        int headerStart = text.IndexOf('\n') + 1;
        string newline = headerStart > 1 && text[headerStart - 2] == '\r' ? "\r\n" : "\n";
        string keyword = ReferenceKeywordRegex().IsMatch(text) ? "" : "KEYWORD \"REFERENCE\"" + newline;
        return text.Insert(headerStart, keyword + field + newline);
    }

    [GeneratedRegex(@"(?m)^REFERENCE[ \t]+""([^""\r\n]*)""[ \t]*(?=\r?$)")]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"(?m)^KEYWORD[ \t]+""REFERENCE""")]
    private static partial Regex ReferenceKeywordRegex();

    private static void Keyword(StringBuilder text, string name, string value) =>
        text.Append("KEYWORD \"").Append(name).Append("\"\n").Append(name).Append(" \"").Append(value).Append("\"\n");

    private async Task<string> RunCcxxmakeAsync(string[] arguments, (string Name, string Text)[] inputs, string outputName, CancellationToken cancellationToken)
    {
        if (!_tools.HasTool("ccxxmake"))
        {
            throw new CorrectionImportException("ccxxmake is not installed, so the profile cannot be built");
        }

        string folder = Path.Combine(Path.GetTempPath(), "tpgc-ccxx-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        try
        {
            foreach ((string name, string text) in inputs)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, name), text, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            }

            ToolResult result = await _tools.RunAsync("ccxxmake", arguments, folder, cancellationToken).ConfigureAwait(false);
            string output = Path.Combine(folder, outputName);
            if (result.ExitCode != 0 || !File.Exists(output))
            {
                throw new CorrectionImportException(result.OneLine.Length > 0 ? result.OneLine : "ccxxmake failed to build the profile");
            }

            return await File.ReadAllTextAsync(output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CorrectionStore.TryDeleteFolder(folder);
        }
    }

    [GeneratedRegex(@"Spectrum from\s+([0-9.]+)\s+to\s+([0-9.]+)\s+nm in\s+(\d+)\s+steps\s*\r?\n([^\r\n]*)", RegexOptions.CultureInvariant)]
    private static partial Regex SpectrumRegex();

    [GeneratedRegex(@"(?:colormunki|colorchecker|i1)\s*display|display\s*(?:pro|plus|studio)", RegexOptions.CultureInvariant)]
    private static partial Regex DisplayFamilyRegex();

    [GeneratedRegex(@"(?:eye[- ]?one|i1)\s*pro(?:\s*(?:2|3|3\s*plus))?", RegexOptions.CultureInvariant)]
    private static partial Regex ProFamilyRegex();

    [GeneratedRegex(@"efi\s*es[- ]?(?:1000|2000|3000)|colormunki(?:\s*(?:photo|design))?|i1\s*studio|colorchecker\s*studio", RegexOptions.CultureInvariant)]
    private static partial Regex MunkiFamilyRegex();
}
