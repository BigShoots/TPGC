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

    /// <summary>"CCMX" or "CCSS".</summary>
    public static string FormatTag(CorrectionFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Format == CorrectionFormat.Ccmx ? "CCMX" : "CCSS";
    }

    private static IEnumerable<CorrectionFile> Sorted(IEnumerable<CorrectionFile> files, CorrectionSource source) =>
        files.Where(f => f.Source == source).OrderBy(CorrectionLabels.For, StringComparer.OrdinalIgnoreCase);
}
