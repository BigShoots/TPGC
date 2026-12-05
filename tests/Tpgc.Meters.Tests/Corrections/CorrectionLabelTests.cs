using Tpgc.Meters.Corrections;

namespace Tpgc.Meters.Tests.Corrections;

public sealed class CorrectionLabelTests
{
    private static CorrectionFile File(
        string fileName,
        CorrectionFormat format = CorrectionFormat.Ccss,
        CorrectionSource source = CorrectionSource.Bundled,
        string display = "",
        string technology = "",
        string instrument = "") => new()
        {
            Path = Path.Combine("folder", fileName),
            FileName = fileName,
            Format = format,
            Source = source,
            Display = display,
            Technology = technology,
            Instrument = instrument,
        };

    [Theory]
    [InlineData("Sony_A95K_(QD-OLED)_-_JETI_1511_2nm.ccss", "Sony A95K (QD-OLED)")]
    [InlineData("WRGB_OLED_LG_C2.ccss", "LG C2 (WRGB OLED)")]
    [InlineData("Plain_name.ccmx", "Plain name")]
    [InlineData(null, "")]
    public void Labels_from_file_names(string? fileName, string expected)
    {
        Assert.Equal(expected, CorrectionLabels.FromFileName(fileName));
    }

    [Theory]
    [InlineData("LCD White LED IPS", "White LED IPS")]
    [InlineData("QD OLED", "QD-OLED")]
    [InlineData("LED_OLED", "OLED")]
    [InlineData("LCD CCFL Wide Gamut IPS", "Wide Gamut CCFL IPS")]
    [InlineData("", "")]
    public void Technologies_are_tidied(string text, string expected)
    {
        Assert.Equal(expected, CorrectionLabels.PrettyTechnology(text));
    }

    [Theory]
    [InlineData("LED IPS) - Colorimetry Research CR-250 4nm", "Colorimetry Research CR-250 4nm")]
    [InlineData("K (QD-Mini-LED AHVA IPS) - UPRTEK MK550T 9nm", "UPRTEK MK550T 9nm")]
    [InlineData("JETI 1501 HiRes 2nm", "JETI 1501 HiRes 2nm")]
    [InlineData("Spectro (2nm)", "Spectro (2nm)")]
    [InlineData(null, "")]
    public void References_drop_file_name_fragments(string? text, string expected)
    {
        Assert.Equal(expected, CorrectionLabels.Reference(text));
    }

    [Fact]
    public void Header_display_and_technology_make_the_label()
    {
        Assert.Equal("Sony A95K (QD-OLED)", CorrectionLabels.For(File("x.ccss", display: "Sony A95K", technology: "QD OLED")));
    }

    [Fact]
    public void A_generic_header_gives_way_to_a_descriptive_file_name()
    {
        var file = File("LG_C2_(WRGB_OLED).ccss", display: "WOLED generic", technology: "OLED");
        Assert.Equal("LG C2 (WRGB OLED)", CorrectionLabels.For(file));
    }

    [Fact]
    public void An_empty_header_falls_back_to_the_file_name()
    {
        Assert.Equal("Panel one", CorrectionLabels.For(File("Panel_one.ccss")));
    }

    [Fact]
    public void Matrix_labels_name_the_display_and_the_meter()
    {
        var file = File("m.ccmx", CorrectionFormat.Ccmx, display: "LG C2", instrument: "i1 DisplayPro");
        Assert.Equal("LG C2 - i1 DisplayPro", CorrectionLabels.For(file));
        Assert.Equal("Fallback", CorrectionLabels.For(File("Fallback.ccmx", CorrectionFormat.Ccmx)));
    }

    [Fact]
    public void Display_types_list_presets_then_custom_then_installed()
    {
        var files = new[]
        {
            File("b_bundled.ccss", display: "Zeta", technology: "OLED"),
            File("a_bundled.ccmx", CorrectionFormat.Ccmx, display: "Alpha", instrument: "Meter"),
            File("mine.ccss", source: CorrectionSource.User, display: "Mine", technology: "QD-OLED"),
        };

        IReadOnlyList<DisplayTypeOption> options = DisplayTypeList.Build(files);

        Assert.Equal(DisplayTypeList.Presets, options.Take(DisplayTypeList.Presets.Count));
        Assert.Equal("", options[0].Key);
        var rest = options.Skip(DisplayTypeList.Presets.Count).ToList();
        Assert.Equal(
            ["Custom CCSS: Mine (QD-OLED)", "CCMX: Alpha - Meter", "CCSS: Zeta (OLED)"],
            rest.Select(o => o.Label));
        Assert.Equal(["custom_mine.ccss", "ccss_a_bundled.ccmx", "ccss_b_bundled.ccss"], rest.Select(o => o.Key));
    }

    [Fact]
    public void Display_type_keys_resolve_to_the_listed_files()
    {
        string folder = CorrectionTestData.NewFolder();
        try
        {
            string bundled = Path.Combine(folder, "ccss");
            string user = Path.Combine(folder, "corrections");
            Directory.CreateDirectory(bundled);
            Directory.CreateDirectory(user);
            System.IO.File.WriteAllText(Path.Combine(user, "Mine.ccss"), CorrectionTestData.Ccss("Mine (QD-OLED)"));
            var library = new CorrectionLibrary(bundled, user);

            DisplayTypeOption option = DisplayTypeList.Build(library.List()).Last();
            (string _, string? path) = library.ResolveDisplayType(option.Key);

            Assert.Equal("custom_Mine.ccss", option.Key);
            Assert.Equal(Path.Combine(user, "Mine.ccss"), path);
        }
        finally
        {
            CorrectionStore.TryDeleteFolder(folder);
        }
    }
}
