using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>
/// Names to show for correction files. The header of many files says little ("Not specified",
/// a family name), so the label is taken from the header or the file name, whichever is the
/// more complete description of the display and its technology.
/// </summary>
public static partial class CorrectionLabels
{
    /// <summary>A label such as "Sony A95K (QD-OLED)" or, for a matrix, "LG C2 - X-Rite i1 DisplayPro".</summary>
    public static string For(CorrectionFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Format == CorrectionFormat.Ccmx)
        {
            string matrixDisplay = CleanPart(file.Display);
            if (matrixDisplay.Length == 0)
            {
                matrixDisplay = FromFileName(file.FileName);
            }

            string instrument = CleanPart(file.Instrument);
            return instrument.Length > 0 ? matrixDisplay + " - " + instrument : matrixDisplay;
        }

        string display = IsUnknown(file.Display) ? string.Empty : CleanPart(file.Display);
        string technology = PrettyTechnology(file.Technology);
        string fromName = FromFileName(file.FileName);
        // A name that already says the technology does not get it twice.
        bool knownTechnology = !IsUnknown(technology) && !display.Contains(technology, StringComparison.OrdinalIgnoreCase);
        bool displayComplete = TrailingBracketRegex().IsMatch(display) && !LooksIncomplete(display);
        string fromHeader = displayComplete ? display : display.Length > 0 && knownTechnology ? display + " (" + technology + ")" : display;
        bool headerBad = display.Length == 0 || LooksIncomplete(display) || LooksGeneric(display);
        bool nameBetter = fromName.Length > 0 && AnyBracketRegex().IsMatch(fromName)
            && (fromHeader.Length == 0 || LooksIncomplete(fromHeader) || LooksGeneric(fromHeader) || fromName.Length > fromHeader.Length);
        if (nameBetter || headerBad)
        {
            return fromName.Length > 0 ? fromName : fromHeader.Length > 0 ? fromHeader : display;
        }

        return fromHeader.Length > 0 ? fromHeader : fromName;
    }

    /// <summary>True for a header value that says nothing: empty, "Unknown" or "Not specified".</summary>
    public static bool IsUnknown(string? text) =>
        CleanPart(text) is var value && (value.Length == 0
            || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || value.Equals("not specified", StringComparison.OrdinalIgnoreCase));

    /// <summary>A readable name from a correction file name such as "Sony_A95K_(QD-OLED)_-_JETI_1511_2nm.ccss".</summary>
    public static string FromFileName(string? fileName)
    {
        string name = ExtensionRegex().Replace(fileName ?? string.Empty, string.Empty);
        name = MeterSuffixRegex().Replace(name, string.Empty);
        Match bracketed = FileBracketRegex().Match(name);
        if (bracketed.Success)
        {
            return CleanPart(bracketed.Groups[1].Value) + " (" + PrettyTechnology(bracketed.Groups[2].Value) + ")";
        }

        Match leading = FileLeadingTechnologyRegex().Match(name);
        if (leading.Success)
        {
            return CleanPart(leading.Groups[2].Value) + " (" + PrettyTechnology(leading.Groups[1].Value) + ")";
        }

        return CleanPart(name);
    }

    /// <summary>A technology name tidied for display: "LCD White LED IPS" becomes "White LED IPS".</summary>
    public static string PrettyTechnology(string? text)
    {
        string technology = CleanPart(text);
        technology = Regex.Replace(technology, @"\bQD OLED\b", "QD-OLED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"\bWLED\b", "W-LED");
        technology = Regex.Replace(technology, @"\bQD Mini LED\b", "QD-Mini LED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"\bMini LED\b", "Mini-LED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"\bGB R LED\b", "GB-R LED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LED AMOLED\b", "AMOLED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LED WOLED\b", "WOLED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LED OLED\b", "OLED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD CCFL Wide Gamut\b", "Wide Gamut CCFL", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD CCFL\b", "CCFL", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD White LED\b", "White LED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD RGB LED\b", "RGB LED", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD RG Phosphor\b", "RG Phosphor", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD PFS Phosphor\b", "PFS Phosphor", RegexOptions.IgnoreCase);
        technology = Regex.Replace(technology, @"^LCD GB-R (?:LED|Phosphor)\b", "GB-R Phosphor", RegexOptions.IgnoreCase);
        return technology;
    }

    /// <summary>
    /// A reference instrument name tidied for display. Some converted files carry the tail of
    /// the file name, such as "LED IPS) - Colorimetry Research CR-250 4nm"; only the
    /// instrument after the bracket is kept.
    /// </summary>
    public static string Reference(string? text)
    {
        string reference = SpacesRegex().Replace(text ?? string.Empty, " ").Trim();
        Match fragment = ReferenceFragmentRegex().Match(reference);
        return fragment.Success ? fragment.Groups[1].Value.Trim() : reference;
    }

    private static string CleanPart(string? text)
    {
        string cleaned = ExtensionRegex().Replace(text ?? string.Empty, string.Empty).Replace('_', ' ');
        return SpacesRegex().Replace(cleaned, " ").Trim();
    }

    private static bool LooksIncomplete(string text)
    {
        if (text.Length == 0)
        {
            return true;
        }

        if (text.Count(c => c == '(') != text.Count(c => c == ')'))
        {
            return true;
        }

        return OpenTechnologyRegex().IsMatch(text);
    }

    private static bool LooksGeneric(string label) =>
        StartsWithTypeRegex().IsMatch(label.Trim()) || GenericWordRegex().IsMatch(label);

    [GeneratedRegex(@"\.(?:ccss|ccmx)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionRegex();

    [GeneratedRegex(@"_-_[^)]*$", RegexOptions.CultureInvariant)]
    private static partial Regex MeterSuffixRegex();

    [GeneratedRegex(@"^(.*)_\(([^)]+)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex FileBracketRegex();

    [GeneratedRegex(@"^(QD-OLED|WRGB_OLED|RGB_OLED|LCD|CRT|Plasma|Projector|White_LED|RGB_LED|CCFL|Wide_Gamut_CCFL|PFS_Phosphor|RG_Phosphor)_(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileLeadingTechnologyRegex();

    [GeneratedRegex(@"\([^)]*\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBracketRegex();

    [GeneratedRegex(@"\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex AnyBracketRegex();

    [GeneratedRegex(@"\((?:RGB|WRGB|QD|W|GB|VA|IPS)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenTechnologyRegex();

    [GeneratedRegex(@"^(?:white led|w-?led|qd-?oled|wrgb oled|rgb qd-?oled|rgb oled|amoled|oled|lcd|plasma|projector|crt|ccfl|rgb led|pfs phosphor|rg phosphor)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StartsWithTypeRegex();

    [GeneratedRegex(@"(?:^|\s)(?:generic|family)(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericWordRegex();

    [GeneratedRegex(@"^[^()]*(?:\([^()]*)?\)\s+-\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceFragmentRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacesRegex();
}
