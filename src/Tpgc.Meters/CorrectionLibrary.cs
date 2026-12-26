using System.Text;
using System.Text.RegularExpressions;
using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>The two kinds of colorimeter correction file.</summary>
public enum CorrectionFormat
{
    /// <summary>Spectral samples of a display type (.ccss). Works with any colorimeter that accepts them.</summary>
    Ccss,

    /// <summary>A correction matrix made for one instrument and one display (.ccmx).</summary>
    Ccmx,
}

/// <summary>Where a correction file was found.</summary>
public enum CorrectionSource
{
    /// <summary>Shipped with the application.</summary>
    Bundled,

    /// <summary>Added by the user.</summary>
    User,
}

/// <summary>A correction file and the header fields that describe it.</summary>
public sealed record CorrectionFile
{
    /// <summary>Full path of the file.</summary>
    public required string Path { get; init; }

    /// <summary>File name with its extension.</summary>
    public required string FileName { get; init; }

    public required CorrectionFormat Format { get; init; }

    public required CorrectionSource Source { get; init; }

    /// <summary>The DESCRIPTOR field.</summary>
    public string Descriptor { get; init; } = string.Empty;

    /// <summary>The ORIGINATOR field.</summary>
    public string Originator { get; init; } = string.Empty;

    /// <summary>The CREATED field.</summary>
    public string Created { get; init; } = string.Empty;

    /// <summary>The DISPLAY field: the display the file was made on.</summary>
    public string Display { get; init; } = string.Empty;

    /// <summary>The TECHNOLOGY field: the panel technology.</summary>
    public string Technology { get; init; } = string.Empty;

    /// <summary>The INSTRUMENT field: the colorimeter a matrix was made for.</summary>
    public string Instrument { get; init; } = string.Empty;

    /// <summary>The REFERENCE field: the spectrometer the file was made with.</summary>
    public string Reference { get; init; } = string.Empty;

    /// <summary>The DISPLAY_TYPE_REFRESH field: true for "YES", false for "NO", null when absent.</summary>
    public bool? Refresh { get; init; }

    /// <summary>The display type (-y value) spotread is started with when this file is used: "c" or "l".</summary>
    public string DisplayTypeFlag { get; init; } = "l";

    /// <summary>The name used for this file in saved settings: "ccss_" or "custom_" followed by the file name.</summary>
    public string Token => (Source == CorrectionSource.Bundled ? "ccss_" : "custom_") + FileName;

    /// <summary>A name to show in a list.</summary>
    public string DisplayName =>
        Descriptor.Length > 0 ? Descriptor : System.IO.Path.GetFileNameWithoutExtension(FileName).Replace('_', ' ');
}

/// <summary>The display type and correction chosen for a measurement session.</summary>
/// <param name="DisplayType">The spotread -y value, or null when the instrument takes none.</param>
/// <param name="CorrectionFile">Path of the correction file, or null.</param>
/// <param name="Observer">Observer for -Q, or null for the standard 1931 2 degree observer.</param>
/// <param name="RefreshRate">Refresh rate override in Hz, or null.</param>
public sealed record CorrectionSelection(string? DisplayType, string? CorrectionFile, string? Observer, double? RefreshRate)
{
    /// <summary>The selection as settings for <see cref="IMeter.OpenAsync"/>.</summary>
    public MeterSettings ToMeterSettings(IntegrationMode integration = IntegrationMode.Off) => new()
    {
        DisplayType = DisplayType,
        CorrectionFile = CorrectionFile,
        Observer = Observer,
        RefreshRate = RefreshRate,
        Integration = integration,
    };
}

/// <summary>
/// The correction files (.ccss and .ccmx) shipped with the application and added by the
/// user, and the rules that choose a display type and a correction for an instrument.
/// </summary>
public sealed partial class CorrectionLibrary
{
    /// <summary>
    /// Shipped files that were renamed or replaced, old name then current name. Saved settings can
    /// still hold the old one. The LG G6 profile measured with an i1 Pro 2 was made on a 55G6, so it
    /// leads to the 55G6 profile.
    /// </summary>
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.Ordinal)
    {
        ["LG_C6_(WRGB_OLED)_-_X-Rite_ColorChecker_Studio_10nm.ccss"] =
            "LG_42C6_(2026)_(WRGB_OLED)_-_X-Rite_ColorChecker_Studio_10nm.ccss",
        ["LG_G6_(WRGB_OLED)_-_X-Rite_i1_Pro_2_3nm.ccss"] =
            "LG_55G6_(2026)_(WRGB_OLED)_-_Colorimetry_Research_CR-250_4nm.ccss",
        ["LG_B6_(WRGB_OLED)_-_JETI_1501_45nm.ccss"] =
            "LG_B6_(2026)_(WRGB_OLED)_-_JETI_1501_45nm.ccss",
        ["LG_55G6_(WRGB_OLED)_-_Colorimetry_Research_CR-250_4nm.ccss"] =
            "LG_55G6_(2026)_(WRGB_OLED)_-_Colorimetry_Research_CR-250_4nm.ccss",
        ["LG_65G6_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss"] =
            "LG_65G6_(2026)_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss",
        ["LG_77G6_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss"] =
            "LG_77G6_(2026)_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss",
        ["LG_83G6_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss"] =
            "LG_83G6_(2026)_(WRGB_OLED)_-_Colorimetry_Research_CR-300_2nm.ccss",
        ["LG_77C6H_(Primary_RGB_Tandem_WRGB_OLED_20)_-_Colorimetry_Research_CR-300_2nm.ccss"] =
            "LG_77C6H_(2026)_(Primary_RGB_Tandem_WRGB_OLED_20)_-_Colorimetry_Research_CR-300_2nm.ccss",
    };

    /// <summary>A saved correction choice under the current name of a shipped file; any other choice unchanged.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(token))]
    public static string? CurrentToken(string? token) =>
        token is not null && token.StartsWith("ccss_", StringComparison.Ordinal) && Renamed.TryGetValue(token[5..], out string? name)
            ? "ccss_" + name
            : token;

    /// <summary>Display technology key, then the base display type and the default correction file.</summary>
    private static readonly Dictionary<string, (string Flag, string File)> Technologies = new(StringComparer.Ordinal)
    {
        ["non_refresh"] = ("l", ""),
        ["refresh"] = ("c", ""),
        ["lcd"] = ("l", ""),
        ["oled"] = ("c", ""),
        // Projectors measure as non-refresh. The "p" selector exists only on instruments with
        // an installed projector calibration, and spotread stops with its usage text otherwise.
        ["projector"] = ("l", ""),
        ["oled_generic"] = ("c", "WRGB_OLED_LG.ccss"),
        ["qdoled"] = ("c", "QD-OLED_Generic.ccss"),
        ["amoled"] = ("l", "AMOLED_Generic.ccss"),
        ["lcd_wled"] = ("l", "WLEDFamily_07Feb11.ccss"),
        ["lcd_wled_ips"] = ("l", "WLEDFamily_07Feb11.ccss"),
        ["lcd_wled_pva"] = ("l", "WLEDFamily_07Feb11.ccss"),
        ["lcd_wled_tft"] = ("l", "WLEDFamily_07Feb11.ccss"),
        ["lcd_ccfl"] = ("l", "CCFLFamily_07Feb11.ccss"),
        ["lcd_ccfl_ips"] = ("l", "CCFLFamily_07Feb11.ccss"),
        ["lcd_ccfl_pva"] = ("l", "CCFLFamily_07Feb11.ccss"),
        ["lcd_ccfl_tft"] = ("l", "CCFLFamily_07Feb11.ccss"),
        ["lcd_wgccfl"] = ("l", "WGCCFLFamily_07Feb11.ccss"),
        ["lcd_wgccfl_ips"] = ("l", "WGCCFLFamily_07Feb11.ccss"),
        ["lcd_wgccfl_pva"] = ("l", "WGCCFLFamily_07Feb11.ccss"),
        ["lcd_wgccfl_tft"] = ("l", "WGCCFLFamily_07Feb11.ccss"),
        ["lcd_rgbled"] = ("l", "RGBLEDFamily_07Feb11.ccss"),
        ["lcd_rgbled_ips"] = ("l", "RGBLEDFamily_07Feb11.ccss"),
        ["lcd_rgbled_pva"] = ("l", "RGBLEDFamily_07Feb11.ccss"),
        ["lcd_rgbled_tft"] = ("l", "RGBLEDFamily_07Feb11.ccss"),
        ["lcd_rgphosphor"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_rgphosphor_ips"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_rgphosphor_pva"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_rgphosphor_tft"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_pfsphosphor"] = ("l", "PFS_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_pfsphosphor_ips"] = ("l", "PFS_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_pfsphosphor_pva"] = ("l", "PFS_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_pfsphosphor_tft"] = ("l", "PFS_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_gbled"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_gbled_ips"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_gbled_pva"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["lcd_gbled_tft"] = ("l", "RG_Phosphor_-_Konica_Minolta_CS-1000_5nm.ccss"),
        ["plasma"] = ("c", "PlasmaFamily_20Jul12.ccss"),
        ["projector_ccss"] = ("l", "ProjectorFamily_07Feb11.ccss"),
        ["projector_rgb"] = ("l", ""),
        ["projector_rgbw"] = ("l", ""),
        ["projector_rgbcmy"] = ("l", ""),
        // Laser light sources: blue laser with a yellow phosphor (Epson, JVC, Sony), blue and red
        // lasers with a green phosphor (LG HU810P), and three lasers.
        ["projector_laser"] = ("l", "JVC_DLA-NZ9_(Laser_Projector_-_High_Laser_-_Filter_Off)_-_Qalif_Spectro_18nm.ccss"),
        ["projector_laser_dual"] = ("l", "XGIMI_Titan_(Dual_Laser_Projector)_-_Qalif_Spectro_18nm.ccss"),
        ["projector_laser_rgb"] = ("l", "Hisense_C2_Ultra_(RGB_Laser_-_Brightness_100)_-_Qalif_Spectro_18nm.ccss"),
        ["unknown"] = ("l", ""),
        ["crt"] = ("c", "CRT.ccss"),
        ["l"] = ("l", ""),
        ["c"] = ("c", ""),
        ["p"] = ("l", ""),
    };

    /// <summary>Display technology key, then the technology letter ccxxmake takes when a correction is made.</summary>
    private static readonly Dictionary<string, string> CcxxmakeTechnologies = new(StringComparer.Ordinal)
    {
        ["non_refresh"] = "l", ["refresh"] = "c", ["lcd"] = "l", ["lcd_wled"] = "e",
        ["lcd_ccfl"] = "1", ["lcd_ccfl_ips"] = "2", ["lcd_ccfl_pva"] = "3", ["lcd_ccfl_tft"] = "4",
        ["lcd_wgccfl"] = "L", ["lcd_wgccfl_ips"] = "5", ["lcd_wgccfl_pva"] = "6", ["lcd_wgccfl_tft"] = "7",
        ["lcd_rgbled"] = "b", ["lcd_rgbled_ips"] = "f", ["lcd_rgbled_pva"] = "g", ["lcd_rgbled_tft"] = "j",
        ["lcd_rgphosphor"] = "h", ["lcd_rgphosphor_ips"] = "k", ["lcd_rgphosphor_pva"] = "n", ["lcd_rgphosphor_tft"] = "q",
        ["lcd_pfsphosphor"] = "r", ["lcd_pfsphosphor_ips"] = "s", ["lcd_pfsphosphor_pva"] = "t", ["lcd_pfsphosphor_tft"] = "v",
        ["lcd_gbled"] = "i", ["lcd_gbled_ips"] = "x", ["lcd_gbled_pva"] = "y", ["lcd_gbled_tft"] = "z",
        ["lcd_wled_ips"] = "8", ["lcd_wled_pva"] = "9", ["lcd_wled_tft"] = "d",
        ["oled"] = "o", ["oled_generic"] = "w", ["qdoled"] = "o", ["amoled"] = "a", ["plasma"] = "m",
        ["projector"] = "p", ["projector_ccss"] = "p", ["projector_rgb"] = "A", ["projector_rgbw"] = "B",
        ["projector_rgbcmy"] = "C", ["projector_laser"] = "p", ["projector_laser_dual"] = "p", ["projector_laser_rgb"] = "p",
        ["unknown"] = "u", ["crt"] = "c", ["l"] = "l", ["c"] = "c", ["p"] = "p",
    };

    private static readonly string[] HeaderFields =
    [
        "DISPLAY", "TECHNOLOGY", "DISPLAY_TYPE_REFRESH", "REFERENCE",
        "SPECTRAL_BANDS", "SPECTRAL_START_NM", "SPECTRAL_END_NM", "SPECTRAL_NORM",
    ];

    private readonly string _bundledDirectory;
    private readonly string? _extraDirectory;
    private readonly string? _userDirectory;
    private readonly string _legacyUserDirectory;

    /// <summary>Creates a library over two folders.</summary>
    /// <param name="bundledDirectory">Folder of correction files shipped with the application.</param>
    /// <param name="userDirectory">Folder of correction files added by the user, or null for none.</param>
    /// <param name="extraDirectory">Profiles distributed with TPGC when using an external Argyll installation.</param>
    public CorrectionLibrary(string bundledDirectory, string? userDirectory = null, string? extraDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bundledDirectory);
        _bundledDirectory = bundledDirectory;
        if (extraDirectory is not null && !Path.GetFullPath(extraDirectory).Equals(Path.GetFullPath(bundledDirectory), StringComparison.OrdinalIgnoreCase))
            _extraDirectory = extraDirectory;
        _userDirectory = string.IsNullOrWhiteSpace(userDirectory) ? null : userDirectory;
        _legacyUserDirectory = System.IO.Path.Combine(bundledDirectory, "custom");
    }

    /// <summary>The display technology keys the library knows.</summary>
    public static IReadOnlyCollection<string> TechnologyKeys => Technologies.Keys;

    /// <summary>Lists every correction file: bundled files first, then the user's, each sorted by name.</summary>
    public IReadOnlyList<CorrectionFile> List()
    {
        var files = new List<CorrectionFile>();
        AddFrom(_bundledDirectory, CorrectionSource.Bundled, files);
        if (_extraDirectory is not null)
        {
            var extra = new List<CorrectionFile>();
            AddFrom(_extraDirectory, CorrectionSource.Bundled, extra);
            files.AddRange(extra.ExceptBy(files.Select(f => f.FileName).ToArray(), f => f.FileName, StringComparer.OrdinalIgnoreCase));
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var user = new List<CorrectionFile>();
        if (_userDirectory is not null)
        {
            AddFrom(_userDirectory, CorrectionSource.User, user);
        }

        AddFrom(_legacyUserDirectory, CorrectionSource.User, user);
        foreach (CorrectionFile file in user)
        {
            if (seen.Add(file.FileName))
            {
                files.Add(file);
            }
        }

        return files;
    }

    /// <summary>
    /// Turns a display type key into the spotread display type and the correction file that
    /// goes with it.
    /// </summary>
    /// <param name="key">
    /// A technology key such as "lcd_wled" or "oled_generic", or "ccss_" or "custom_" followed
    /// by a correction file name.
    /// </param>
    /// <returns>The -y value, and the correction file path or null.</returns>
    public (string DisplayType, string? CorrectionFile) ResolveDisplayType(string? key)
    {
        key = CurrentToken(key) ?? string.Empty;
        Match token = TokenRegex().Match(key);
        if (token.Success)
        {
            string? path = FindFile(SafeFileName(token.Groups[1].Value));
            return path is null ? ("l", null) : (DisplayTypeFlagForFile(path), path);
        }

        (string flag, string file) = Technologies.TryGetValue(key.ToLowerInvariant(), out var info) ? info : ("l", "");
        if (file.Length == 0)
        {
            return (flag, null);
        }

        string candidate = System.IO.Path.Combine(_bundledDirectory, file);
        if (File.Exists(candidate))
        {
            flag = DisplayTypeFlagForFile(candidate);
        }

        return (flag, candidate);
    }

    /// <summary>
    /// Turns a correction choice into a file path. The choice may be "ccss_" or "custom_"
    /// followed by a file name, or a bare file name. Returns null for an empty choice, a name
    /// that is not a .ccss or .ccmx file, or a file that does not exist; it never falls back
    /// to a different file.
    /// </summary>
    public string? ResolveOverride(string? token)
    {
        string trimmed = CurrentToken((token ?? string.Empty).Trim());
        if (trimmed.Length == 0)
        {
            return null;
        }

        Match match = TokenRegex().Match(trimmed);
        string name = SafeFileName(match.Success ? match.Groups[1].Value : trimmed);
        if (name.Length == 0 || !CorrectionExtensionRegex().IsMatch(name))
        {
            return null;
        }

        return FindFile(name);
    }

    /// <summary>
    /// Chooses the display type, correction, observer and refresh override for an instrument.
    /// </summary>
    /// <param name="displayTypeKey">The display technology key (see <see cref="ResolveDisplayType"/>).</param>
    /// <param name="correctionOverride">
    /// A correction picked instead of the technology's default (see <see cref="ResolveOverride"/>),
    /// "none" for no correction, or null to keep the default.
    /// </param>
    /// <param name="kind">Kind of instrument; null is treated as a colorimeter.</param>
    /// <param name="usbId">USB id of the instrument, when known.</param>
    /// <param name="observer">Requested observer, for example "1964_10".</param>
    /// <param name="refreshRate">Requested refresh rate override in Hz.</param>
    public CorrectionSelection Select(
        string? displayTypeKey,
        string? correctionOverride = null,
        MeterKind? kind = null,
        string? usbId = null,
        string? observer = null,
        double? refreshRate = null)
    {
        (string displayType, string? correction) = ResolveDisplayType(string.IsNullOrEmpty(displayTypeKey) ? "lcd" : displayTypeKey);
        string overrideToken = (correctionOverride ?? string.Empty).Trim();
        if (overrideToken.Length > 0)
        {
            if (overrideToken.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                correction = null;
            }
            else if (ResolveOverride(overrideToken) is { } chosen)
            {
                correction = chosen;
            }
        }

        string? effectiveObserver = SpotreadCommandLine.NormalizeObserver(observer);
        double? effectiveRefresh = refreshRate is > 0 ? refreshRate : null;

        if (SpotreadCommandLine.IsSpyderX(usbId))
        {
            // The SpyderX has its own built-in display calibrations and takes matrix
            // corrections, but not spectral samples, a refresh override or another observer.
            displayType = SpyderXDisplayType(displayTypeKey);
            if (correction is not null && !IsCcmx(correction))
            {
                correction = null;
            }

            effectiveRefresh = null;
            effectiveObserver = null;
        }

        if (kind != MeterKind.Spectrometer)
        {
            // Another observer needs spectral data, so every colorimeter stays on the standard one.
            effectiveObserver = null;
            if (correction is not null && !IsCcmx(correction) && File.Exists(correction))
            {
                displayType = DisplayTypeFlagForFile(correction);
            }

            return new CorrectionSelection(displayType, correction, effectiveObserver, effectiveRefresh);
        }

        // A spectrometer measures the spectrum itself: no correction and no display type.
        return new CorrectionSelection(null, null, effectiveObserver, effectiveRefresh);
    }

    /// <summary>
    /// The display type to start spotread with for a correction file: "c" for a refresh-type
    /// display and "l" otherwise. A matrix file, or a missing file, gives "l". A projector
    /// file never gives "p", which colorimeters accept only for an installed calibration.
    /// </summary>
    public static string DisplayTypeFlagForFile(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path) || IsCcmx(path))
        {
            return "l";
        }

        string text;
        try
        {
            text = ReadHeaderText(path);
        }
        catch (IOException)
        {
            return "l";
        }

        return DisplayTypeFlagForHeader(text);
    }

    /// <summary>The same rule as <see cref="DisplayTypeFlagForFile"/>, applied to header text.</summary>
    public static string DisplayTypeFlagForHeader(string headerText)
    {
        if (RefreshYesRegex().IsMatch(headerText))
        {
            return "c";
        }

        if (RefreshNoRegex().IsMatch(headerText))
        {
            return "l";
        }

        return EmissiveTechnologyRegex().IsMatch(headerText) ? "c" : "l";
    }

    /// <summary>The SpyderX's own display calibration for a technology key: "e", "b", "i" or the general "l".</summary>
    public static string SpyderXDisplayType(string? displayTypeKey)
    {
        string key = (displayTypeKey ?? string.Empty).ToLowerInvariant();
        if (key == "lcd_wled" || key.StartsWith("lcd_wled_", StringComparison.Ordinal))
        {
            return "e";
        }

        if (key == "lcd_rgbled" || key.StartsWith("lcd_rgbled_", StringComparison.Ordinal))
        {
            return "b";
        }

        if (key == "lcd_gbled" || key.StartsWith("lcd_gbled_", StringComparison.Ordinal))
        {
            return "i";
        }

        return "l";
    }

    /// <summary>The technology letter ccxxmake takes for a display technology key, or null when unknown.</summary>
    public static string? CcxxmakeTechnology(string? displayTypeKey) =>
        CcxxmakeTechnologies.TryGetValue((displayTypeKey ?? string.Empty).ToLowerInvariant(), out string? letter) ? letter : null;

    /// <summary>The base display type a matrix correction is made and used with: "c", "p" or "l".</summary>
    public static string CcmxBaseDisplayType(string? displayTypeKey)
    {
        string key = (displayTypeKey ?? string.Empty).ToLowerInvariant();
        if (key is "refresh" or "plasma" or "crt")
        {
            return "c";
        }

        return key.StartsWith("projector", StringComparison.Ordinal) ? "p" : "l";
    }

    /// <summary>Reads the header fields of a correction file.</summary>
    public static CorrectionFile ReadFile(string path, CorrectionSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string header = File.Exists(path) ? ReadHeaderText(path) : string.Empty;
        return ParseHeader(header, path, source);
    }

    /// <summary>Reads the header fields out of the text of a correction file.</summary>
    /// <param name="text">The file's text; only the part before the data is used.</param>
    /// <param name="path">Path to record in the result.</param>
    /// <param name="source">Where the file came from.</param>
    public static CorrectionFile ParseHeader(string text, string path, CorrectionSource source)
    {
        ArgumentNullException.ThrowIfNull(text);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (DataStartRegex().IsMatch(line))
            {
                break;
            }

            Match match = HeaderLineRegex().Match(line);
            if (match.Success && !match.Groups[1].Value.Equals("KEYWORD", StringComparison.OrdinalIgnoreCase))
            {
                fields.TryAdd(match.Groups[1].Value, match.Groups[2].Value.Replace("\"\"", "\""));
            }
        }

        string Field(string name) => fields.TryGetValue(name, out string? value) ? value : string.Empty;
        string refresh = Field("DISPLAY_TYPE_REFRESH");
        bool ccmx = IsCcmx(path);
        return new CorrectionFile
        {
            Path = path,
            FileName = System.IO.Path.GetFileName(path),
            Format = ccmx ? CorrectionFormat.Ccmx : CorrectionFormat.Ccss,
            Source = source,
            Descriptor = Field("DESCRIPTOR"),
            Originator = Field("ORIGINATOR"),
            Created = Field("CREATED"),
            Display = Field("DISPLAY"),
            Technology = Field("TECHNOLOGY"),
            Instrument = Field("INSTRUMENT"),
            Reference = Field("REFERENCE"),
            Refresh = refresh.Equals("YES", StringComparison.OrdinalIgnoreCase) ? true
                : refresh.Equals("NO", StringComparison.OrdinalIgnoreCase) ? false : null,
            DisplayTypeFlag = ccmx ? "l" : DisplayTypeFlagForHeader(HeaderOnly(text)),
        };
    }

    /// <summary>
    /// Adds the KEYWORD declarations a spectral sample file needs but some tools leave out.
    /// ArgyllCMS rejects a file whose non-standard fields are not declared. Text that needs
    /// no change is returned as it is.
    /// </summary>
    public static string NormalizeKeywords(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("BEGIN_DATA_FORMAT", StringComparison.Ordinal))
        {
            return text;
        }

        string[] lines = text.Split('\n');
        var declared = new HashSet<string>(StringComparer.Ordinal);
        var formatFields = new List<string>();
        bool inFormat = false;
        foreach (string line in lines)
        {
            Match keyword = KeywordRegex().Match(line);
            if (keyword.Success)
            {
                declared.Add(keyword.Groups[1].Value);
            }

            if (line.StartsWith("BEGIN_DATA_FORMAT", StringComparison.Ordinal))
            {
                inFormat = true;
                continue;
            }

            if (line.StartsWith("END_DATA_FORMAT", StringComparison.Ordinal))
            {
                inFormat = false;
                continue;
            }

            if (!inFormat)
            {
                continue;
            }

            foreach (string field in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (FormatFieldRegex().IsMatch(field) && !declared.Contains(field))
                {
                    formatFields.Add(field);
                }
            }
        }

        var output = new List<string>(lines.Length + formatFields.Count);
        bool formatKeywordsAdded = false;
        foreach (string line in lines)
        {
            if (!formatKeywordsAdded && formatFields.Count > 0 && NumberOfFieldsRegex().IsMatch(line))
            {
                foreach (string field in formatFields)
                {
                    if (declared.Add(field))
                    {
                        output.Add($"KEYWORD \"{field}\"");
                    }
                }

                formatKeywordsAdded = true;
            }

            foreach (string field in HeaderFields)
            {
                if (line.StartsWith(field, StringComparison.Ordinal) && line.Length > field.Length && char.IsWhiteSpace(line[field.Length]))
                {
                    if (declared.Add(field))
                    {
                        output.Add($"KEYWORD \"{field}\"");
                    }

                    break;
                }
            }

            output.Add(line);
        }

        return string.Join("\n", output);
    }

    private static bool IsCcmx(string path) => path.EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase);

    private static string SafeFileName(string name)
    {
        string forward = name.Replace('\\', '/');
        int slash = forward.LastIndexOf('/');
        if (slash >= 0)
        {
            forward = forward[(slash + 1)..];
        }

        return UnsafeFileCharacterRegex().Replace(forward, string.Empty);
    }

    private static string HeaderOnly(string text)
    {
        Match data = DataStartAnywhereRegex().Match(text);
        return data.Success ? text[..data.Index] : text;
    }

    private static string ReadHeaderText(string path)
    {
        // The header is a few hundred bytes; the spectral data after it can be large.
        var header = new StringBuilder();
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        int count = 0;
        while (reader.ReadLine() is { } line)
        {
            if (DataStartRegex().IsMatch(line) || ++count > 400)
            {
                break;
            }

            header.Append(line).Append('\n');
        }

        return header.ToString();
    }

    private static void AddFrom(string directory, CorrectionSource source, List<CorrectionFile> files)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        IEnumerable<string> paths = Directory.EnumerateFiles(directory)
            .Where(p => CorrectionExtensionRegex().IsMatch(p))
            .OrderBy(p => System.IO.Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            try
            {
                files.Add(ReadFile(path, source));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private string? FindFile(string fileName)
    {
        if (fileName.Length == 0)
        {
            return null;
        }

        string bundled = System.IO.Path.Combine(_bundledDirectory, fileName);
        if (File.Exists(bundled))
        {
            return bundled;
        }

        if (_extraDirectory is not null)
        {
            string extra = Path.Combine(_extraDirectory, fileName);
            if (File.Exists(extra)) return extra;
        }

        foreach (string? directory in new[] { _userDirectory, _legacyUserDirectory })
        {
            if (directory is null)
            {
                continue;
            }

            string candidate = System.IO.Path.Combine(directory, fileName);
            if (File.Exists(candidate))
            {
                RepairUserFile(candidate);
                return File.Exists(candidate) ? candidate : null;
            }
        }

        return null;
    }

    private static void RepairUserFile(string path)
    {
        if (!path.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            string raw = File.ReadAllText(path);
            string repaired = NormalizeKeywords(raw);
            if (!string.Equals(raw, repaired, StringComparison.Ordinal))
            {
                File.WriteAllText(path, repaired);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^(?:ccss|custom)_(.+)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"\.(?:ccss|ccmx)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CorrectionExtensionRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9._\-()\[\] ]", RegexOptions.CultureInvariant)]
    private static partial Regex UnsafeFileCharacterRegex();

    [GeneratedRegex(@"^DISPLAY_TYPE_REFRESH\s+""YES""", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RefreshYesRegex();

    [GeneratedRegex(@"^DISPLAY_TYPE_REFRESH\s+""NO""", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RefreshNoRegex();

    [GeneratedRegex(@"^(?:DISPLAY|TECHNOLOGY)\s+""[^""]*(?:oled|plasma|crt)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex EmissiveTechnologyRegex();

    [GeneratedRegex(@"^(?:BEGIN_DATA_FORMAT|BEGIN_DATA)\b", RegexOptions.CultureInvariant)]
    private static partial Regex DataStartRegex();

    [GeneratedRegex(@"^(?:BEGIN_DATA_FORMAT|BEGIN_DATA)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DataStartAnywhereRegex();

    [GeneratedRegex(@"^([A-Z_][A-Z0-9_]*)\s+""((?:[^""]|"""")*)""\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderLineRegex();

    [GeneratedRegex(@"^KEYWORD\s+""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex KeywordRegex();

    [GeneratedRegex(@"^(?:SAMPLE_ID|SPEC_\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FormatFieldRegex();

    [GeneratedRegex(@"^NUMBER_OF_FIELDS\s", RegexOptions.CultureInvariant)]
    private static partial Regex NumberOfFieldsRegex();
}
