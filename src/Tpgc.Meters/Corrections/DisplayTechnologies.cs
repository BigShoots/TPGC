using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>A display technology a correction can be made for.</summary>
/// <param name="Key">Technology key, as used by <see cref="CorrectionLibrary"/>.</param>
/// <param name="Label">Name to show.</param>
/// <param name="Group">Group heading: "OLED and emissive", "LCD", "Projector" or "Other".</param>
public sealed record DisplayTechnology(string Key, string Label, string Group)
{
    public override string ToString() => Group + ": " + Label;
}

/// <summary>
/// The display technologies offered when a correction is made, and the names written into
/// correction files for them.
/// </summary>
public static partial class DisplayTechnologies
{
    /// <summary>The technology selected by default: LG WRGB OLED.</summary>
    public const string DefaultKey = "oled_generic";

    /// <summary>Every technology, in the order they are offered.</summary>
    public static IReadOnlyList<DisplayTechnology> All { get; } = Build();

    /// <summary>Finds a technology by key, or null.</summary>
    public static DisplayTechnology? Find(string? key) =>
        All.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The TECHNOLOGY text written into a matrix correction for a technology key. Unknown keys
    /// are written as they are, cleaned of quotes and control characters.
    /// </summary>
    public static string MatrixTechnologyName(string? key) => (key ?? string.Empty) switch
    {
        "oled_generic" => "LED WOLED",
        "oled" or "qdoled" => "LED OLED",
        "amoled" => "LED AMOLED",
        "lcd" => "LCD",
        "lcd_ccfl" => "LCD CCFL",
        "lcd_ccfl_ips" => "LCD CCFL IPS",
        "lcd_ccfl_pva" => "LCD CCFL PVA",
        "lcd_ccfl_tft" => "LCD CCFL TFT",
        "lcd_wgccfl" => "LCD CCFL Wide Gamut",
        "lcd_wgccfl_ips" => "LCD CCFL Wide Gamut IPS",
        "lcd_wgccfl_pva" => "LCD CCFL Wide Gamut PVA",
        "lcd_wgccfl_tft" => "LCD CCFL Wide Gamut TFT",
        "lcd_wled" => "LCD White LED",
        "lcd_wled_ips" => "LCD White LED IPS",
        "lcd_wled_pva" => "LCD White LED PVA",
        "lcd_wled_tft" => "LCD White LED TFT",
        "lcd_rgbled" => "LCD RGB LED",
        "lcd_rgbled_ips" => "LCD RGB LED IPS",
        "lcd_rgbled_pva" => "LCD RGB LED PVA",
        "lcd_rgbled_tft" => "LCD RGB LED TFT",
        "lcd_rgphosphor" => "LCD RG Phosphor",
        "lcd_rgphosphor_ips" => "LCD RG Phosphor IPS",
        "lcd_rgphosphor_pva" => "LCD RG Phosphor PVA",
        "lcd_rgphosphor_tft" => "LCD RG Phosphor TFT",
        "lcd_pfsphosphor" => "LCD PFS Phosphor",
        "lcd_pfsphosphor_ips" => "LCD PFS Phosphor IPS",
        "lcd_pfsphosphor_pva" => "LCD PFS Phosphor PVA",
        "lcd_pfsphosphor_tft" => "LCD PFS Phosphor TFT",
        "lcd_gbled" => "LCD GB-R Phosphor",
        "lcd_gbled_ips" => "LCD GB-R Phosphor IPS",
        "lcd_gbled_pva" => "LCD GB-R Phosphor PVA",
        "lcd_gbled_tft" => "LCD GB-R Phosphor TFT",
        "plasma" => "Plasma",
        "projector_ccss" => "DLP Projector",
        "projector_rgb" => "DLP Projector RGB Filter Wheel",
        "projector_rgbw" => "DLP Projector RGBW Filter Wheel",
        "projector_rgbcmy" => "DLP Projector RGBCMY Filter Wheel",
        "projector_laser" => "Laser Projector",
        "projector_laser_dual" => "Dual Laser Projector",
        "projector_laser_rgb" => "RGB Laser Projector",
        "crt" => "CRT",
        "unknown" => "Unknown",
        var other => CleanHeaderValue(other) is { Length: > 0 } cleaned ? cleaned : "Unknown",
    };

    /// <summary>
    /// True when a correction made for this technology is marked as a refresh-type display.
    /// Only CRT and plasma are; OLED corrections are made in non-refresh mode, as the
    /// ArgyllCMS technology table and the stock OLED corrections have it.
    /// </summary>
    public static bool IsRefreshDisplay(string? key) => key is "plasma" or "crt" or "refresh" or "c";

    /// <summary>
    /// The instrument name ArgyllCMS uses for a colorimeter, which a matrix correction must
    /// carry so the instrument accepts it.
    /// </summary>
    /// <param name="model">Model name as the instrument reported it.</param>
    /// <param name="usbId">USB vendor and product id, when known.</param>
    public static string ArgyllInstrumentName(string? model, string? usbId = null)
    {
        string name = (model ?? string.Empty).ToLowerInvariant();
        string usb = (usbId ?? string.Empty).ToLowerInvariant();
        if (usb == "085c:0a00" || SpyderXRegex().IsMatch(name))
        {
            return "Datacolor SpyderX";
        }

        if (Spyder5Regex().IsMatch(name))
        {
            return "Datacolor Spyder5";
        }

        if (I1d3Regex().IsMatch(name))
        {
            return "X-Rite i1 DisplayPro, ColorMunki Display";
        }

        string cleaned = CleanHeaderValue(model);
        return cleaned.Length > 0 ? cleaned : "Colorimeter";
    }

    /// <summary>Removes quotes and control characters from text written into a correction header.</summary>
    public static string CleanHeaderValue(string? value)
    {
        string text = HeaderUnsafeRegex().Replace(value ?? string.Empty, " ");
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    private static List<DisplayTechnology> Build()
    {
        const string oled = "OLED and emissive";
        const string lcd = "LCD";
        const string projector = "Projector";
        var list = new List<DisplayTechnology>
        {
            new("oled", "OLED", oled),
            new("qdoled", "QD-OLED", oled),
            new("amoled", "AMOLED", oled),
            new("oled_generic", "WOLED", oled),
            new("plasma", "Plasma", oled),
            new("crt", "CRT", oled),
            new("lcd", "LCD", lcd),
        };

        (string Key, string Label)[] families =
        [
            ("lcd_ccfl", "CCFL"),
            ("lcd_wgccfl", "Wide Gamut CCFL"),
            ("lcd_wled", "White LED"),
            ("lcd_rgbled", "RGB LED"),
            ("lcd_rgphosphor", "RG Phosphor"),
            ("lcd_pfsphosphor", "PFS Phosphor"),
            ("lcd_gbled", "GB-R Phosphor"),
        ];
        foreach ((string key, string label) in families)
        {
            list.Add(new(key, label, lcd));
            list.Add(new(key + "_ips", label + " IPS", lcd));
            list.Add(new(key + "_pva", label + " PVA", lcd));
            list.Add(new(key + "_tft", label + " TFT", lcd));
        }

        list.Add(new("projector_ccss", "DLP Projector", projector));
        list.Add(new("projector_rgb", "DLP Projector, RGB Filter Wheel", projector));
        list.Add(new("projector_rgbw", "DLP Projector, RGBW Filter Wheel", projector));
        list.Add(new("projector_rgbcmy", "DLP Projector, RGBCMY Filter Wheel", projector));
        list.Add(new("projector_laser", "Laser Projector, Phosphor", projector));
        list.Add(new("projector_laser_dual", "Laser Projector, Dual Laser", projector));
        list.Add(new("projector_laser_rgb", "Laser Projector, RGB Laser", projector));
        list.Add(new("unknown", "Unknown", "Other"));
        return list;
    }

    [GeneratedRegex(@"\bspyder\s*x\b", RegexOptions.CultureInvariant)]
    private static partial Regex SpyderXRegex();

    [GeneratedRegex(@"\bspyder\s*5\b", RegexOptions.CultureInvariant)]
    private static partial Regex Spyder5Regex();

    [GeneratedRegex(@"i1\s*display|i1display|display\s*pro|colormunki\s*display|colorchecker\s*display|c6", RegexOptions.CultureInvariant)]
    private static partial Regex I1d3Regex();

    [GeneratedRegex(@"[\x00-\x1f\x7f""]", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderUnsafeRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
