namespace Tpgc.Meters.Corrections;

/// <summary>A display type the meter can be set up for: a technology preset or a correction file.</summary>
/// <param name="Label">Name to show.</param>
/// <param name="Key">A technology key, "ccss_" or "custom_" and a file name, or empty for no correction.</param>
public sealed record DisplayTypeOption(string Label, string Key);

/// <summary>Builds the list of display types offered for a meter.</summary>
public static class DisplayTypeList
{
    /// <summary>The display types that are not a file: no correction and the technology presets.</summary>
    public static IReadOnlyList<DisplayTypeOption> Presets { get; } =
    [
        new("No correction (meter default)", ""),
        new("LG WRGB OLED", "oled_generic"),
        new("QD-OLED", "qdoled"),
        new("LCD, white LED backlight", "lcd_wled"),
        new("LCD, RGB LED backlight", "lcd_rgbled"),
        new("LCD, KSF phosphor backlight", "lcd_pfsphosphor"),
        new("Projector", "projector"),
    ];

    /// <summary>
    /// The presets, then the user's corrections, then the shipped ones, each group sorted by
    /// label and each file named with its format ("Custom CCSS: ...", "CCMX: ...").
    /// </summary>
    public static IReadOnlyList<DisplayTypeOption> Build(IEnumerable<CorrectionFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var all = files.ToList();
        var options = new List<DisplayTypeOption>(Presets);
        foreach (CorrectionFile file in Sorted(all, CorrectionSource.User))
        {
            options.Add(new DisplayTypeOption("Custom " + FormatTag(file) + ": " + CorrectionLabels.For(file), file.Token));
        }

        foreach (CorrectionFile file in Sorted(all, CorrectionSource.Bundled))
        {
            options.Add(new DisplayTypeOption(FormatTag(file) + ": " + CorrectionLabels.For(file), file.Token));
        }

        return options;
    }

    /// <summary>The display type a meter starts on: the non-refresh measurement mode.</summary>
    public const string DefaultDisplayType = "non_refresh";

    /// <summary>The Display type list: the two measurement modes, then every technology by group.</summary>
    public static IReadOnlyList<DisplayTypeOption> DisplayTypes { get; } =
    [
        new("Mode: Non-refresh display", "non_refresh"),
        new("Mode: Refresh display", "refresh"),
        .. DisplayTechnologies.All.Select(t => new DisplayTypeOption(t.Group + ": " + t.Label, t.Key)),
    ];

    /// <summary>
    /// Settings written when the display type and the correction were one list kept a correction
    /// file (or a short preset) in the display type; they move to the profile with a matching mode.
    /// </summary>
    /// <param name="refreshOfFile">Whether a correction token was made on a refresh display, when known.</param>
    public static (string Type, string? Profile) Migrate(string? type, string? profile, Func<string, bool?>? refreshOfFile = null)
    {
        type = CorrectionLibrary.CurrentToken(type) ?? string.Empty;
        profile = CorrectionLibrary.CurrentToken(profile);
        if (type.StartsWith("ccss_", StringComparison.Ordinal) || type.StartsWith("custom_", StringComparison.Ordinal))
        {
            return (refreshOfFile?.Invoke(type) == true ? "refresh" : DefaultDisplayType, string.IsNullOrEmpty(profile) ? type : profile);
        }

        if (type.Length == 0)
        {
            return (DefaultDisplayType, profile);
        }

        if (type == "projector")
        {
            return ("projector_rgb", profile);
        }

        return (DisplayTypes.Any(c => c.Key == type) ? type : DefaultDisplayType, profile);
    }

    /// <summary>
    /// The patch size a technology measures best at: QD-OLED 2 %, OLED 10 %, LCD, projectors and
    /// the measurement modes full field; null leaves it alone.
    /// </summary>
    public static int? DefaultPatchWindow(string? key) => key switch
    {
        "qdoled" => 2,
        "oled" or "oled_generic" or "amoled" => 10,
        "non_refresh" or "refresh" => 100,
        not null when key.StartsWith("lcd", StringComparison.Ordinal) || key.StartsWith("projector", StringComparison.Ordinal) => 100,
        _ => null,
    };

    /// <summary>
    /// The patch size a correction file's display measures best at, from its display, technology,
    /// description and file name as the PGenerator+ meter card reads them: an OLED file 10 %, an LCD or
    /// projector file full field (100 %); null when the file does not say.
    /// </summary>
    public static int? DefaultPatchWindow(CorrectionFile? file)
    {
        if (file is null) return null;
        string meta = string.Join(' ', file.Display, file.Technology, file.Descriptor, System.IO.Path.GetFileNameWithoutExtension(file.FileName))
            .Replace('_', ' ').Replace('-', ' ');
        if (OledText.IsMatch(meta)) return 10;
        if (LcdOrProjectorText.IsMatch(meta)) return 100;
        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex OledText = new(
        @"\b(?:qd\s*oled|wrgb\s*oled|rgb\s*oled|woled|amoled|oled)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex LcdOrProjectorText = new(
        @"\bprojector\b|\blcd\b|\bwled\w*\b|white\s*led|mini\s*led|\bqled\b|\bccfl\w*\b|\bwgccfl\b|rgb\s*led|pfs\s*phosphor|rg\s*phosphor",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>"CCMX" or "CCSS".</summary>
    public static string FormatTag(CorrectionFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Format == CorrectionFormat.Ccmx ? "CCMX" : "CCSS";
    }

    private static IEnumerable<CorrectionFile> Sorted(IEnumerable<CorrectionFile> files, CorrectionSource source) =>
        files.Where(f => f.Source == source).OrderBy(CorrectionLabels.For, StringComparer.OrdinalIgnoreCase);
}
