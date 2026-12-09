using Tpgc.Meters.Corrections;
using Xunit;

namespace Tpgc.Meters.Tests;

public class DisplayTypeListTests
{
    [Fact]
    public void Display_types_start_with_the_modes_then_every_technology()
    {
        var keys = DisplayTypeList.DisplayTypes.Select(t => t.Key).ToList();
        Assert.Equal(["non_refresh", "refresh"], keys.Take(2));
        Assert.Equal(2 + DisplayTechnologies.All.Count, keys.Count);
        Assert.Contains("lcd_pfsphosphor_tft", keys);
        Assert.Equal("OLED and emissive: QD-OLED", DisplayTypeList.DisplayTypes.First(t => t.Key == "qdoled").Label);
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Theory]
    [InlineData(null, null, "non_refresh", null)]
    [InlineData("", "none", "non_refresh", "none")]
    [InlineData("oled_generic", null, "oled_generic", null)]
    [InlineData("projector", null, "projector_rgb", null)]
    [InlineData("ccss_WRGB_OLED_LG.ccss", null, "non_refresh", "ccss_WRGB_OLED_LG.ccss")]
    [InlineData("custom_mine.ccmx", "ccss_other.ccss", "non_refresh", "ccss_other.ccss")]
    [InlineData("bogus", null, "non_refresh", null)]
    public void Old_settings_migrate(string? type, string? profile, string expectType, string? expectProfile)
    {
        var (t, p) = DisplayTypeList.Migrate(type, profile);
        Assert.Equal(expectType, t);
        Assert.Equal(expectProfile, p);
    }

    [Fact]
    public void A_refresh_correction_migrates_to_the_refresh_mode()
    {
        var (t, p) = DisplayTypeList.Migrate("ccss_Plasma.ccss", null, _ => true);
        Assert.Equal("refresh", t);
        Assert.Equal("ccss_Plasma.ccss", p);
    }

    [Theory]
    [InlineData("qdoled", 2)]
    [InlineData("oled_generic", 10)]
    [InlineData("amoled", 10)]
    [InlineData("lcd_wled_ips", 100)]
    [InlineData("projector_ccss", 100)]
    [InlineData("refresh", 100)]
    [InlineData("crt", null)]
    [InlineData(null, null)]
    public void Patch_size_follows_the_technology(string? key, int? expect) =>
        Assert.Equal(expect, DisplayTypeList.DefaultPatchWindow(key));

    [Theory]
    [InlineData("LG OLED", "", "LG_C2.ccss", 10)]
    [InlineData("", "QD-OLED", "Samsung_S95.ccss", 10)]
    [InlineData("Sony", "LCD White LED IPS", "Sony.ccss", 100)]
    [InlineData("", "", "WLEDFamily_07Feb11.ccss", 100)]
    [InlineData("Epson", "Projector", "Epson.ccss", 100)]
    [InlineData("Plasma", "", "Panasonic_VT60.ccss", null)]
    public void Patch_size_follows_a_correction_file(string display, string technology, string fileName, int? expect)
    {
        var file = new Tpgc.Meters.CorrectionFile
        {
            Path = "x/" + fileName, FileName = fileName, Format = Tpgc.Meters.CorrectionFormat.Ccss, Source = Tpgc.Meters.CorrectionSource.Bundled,
            Display = display, Technology = technology,
        };
        Assert.Equal(expect, DisplayTypeList.DefaultPatchWindow(file));
    }
}
