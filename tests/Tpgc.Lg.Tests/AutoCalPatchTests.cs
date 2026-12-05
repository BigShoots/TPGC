using Tpgc.Lg.Calibration;
using Xunit;

namespace Tpgc.Lg.Tests;

public class AutoCalPatchTests
{
    [Fact]
    public void Dv_profile_reads_black_white_and_the_primaries_in_12_bit_legal_codes()
    {
        var p = LgAutoCalPatches.DvProfile;
        Assert.Equal(new[] { "black", "white", "red", "green", "blue" }, p.Select(x => x.Kind));
        Assert.All(p, x => Assert.Equal(4095, x.InputMax));
        Assert.Equal((256, 256, 256), (p[0].R, p[0].G, p[0].B));
        Assert.Equal((3760, 3760, 3760), (p[1].R, p[1].G, p[1].B));
        Assert.Equal((3760, 256, 256), (p[2].R, p[2].G, p[2].B));
        Assert.Equal((256, 256, 3760), (p[4].R, p[4].G, p[4].B));
        Assert.Equal(3000, LgAutoCalPatches.DvWhiteDelayMilliseconds(1800));
        Assert.Equal(4000, LgAutoCalPatches.DvWhiteDelayMilliseconds(4000));
    }

    [Fact]
    public void Dv_measurements_take_white_luminance_black_and_primaries()
    {
        var readings = new Dictionary<string, LgAutoCalReading>
        {
            ["black"] = new(0.31, 0.33, 0.0002),
            ["white"] = new(0.312, 0.33, 712.4),
            ["red"] = new(0.68, 0.32, 160),
            ["green"] = new(0.265, 0.69, 480),
            ["blue"] = new(0.15, 0.06, 40),
        };
        var m = LgAutoCalPatches.DvMeasurements(readings, "OLED");
        Assert.Equal(712.4, m.WhiteLuminance);
        Assert.Equal(0.0002, m.BlackLuminance);
        Assert.Equal((0.68, 0.32, 0.265, 0.69, 0.15, 0.06), (m.RedX, m.RedY, m.GreenX, m.GreenY, m.BlueX, m.BlueY));
        var text = LgDolbyVisionConfig.Descriptor(m);
        Assert.Contains("Tmax = 712.4\n", text);
        Assert.Contains("ColorPrimaries = 0.6800 0.3200 0.2650 0.6900 0.1500 0.0600 0.3127 0.3290", text);
    }

    [Fact]
    public void Dv_measurements_refuse_missing_or_zero_reads()
    {
        var readings = new Dictionary<string, LgAutoCalReading>
        {
            ["black"] = new(0, 0, 0),
            ["white"] = new(0, 0, 0),
            ["red"] = new(0.68, 0.32, 160),
            ["green"] = new(0.265, 0.69, 480),
            ["blue"] = new(0.15, 0.06, 40),
        };
        Assert.Throws<ArgumentException>(() => LgAutoCalPatches.DvMeasurements(readings));
        readings["white"] = new(0.31, 0.33, 700);
        readings.Remove("blue");
        Assert.Throws<ArgumentException>(() => LgAutoCalPatches.DvMeasurements(readings));
    }

    [Fact]
    public void Tone_map_peak_is_read_on_legal_or_full_hdr_white_with_a_short_flash()
    {
        Assert.Equal(940, LgAutoCalPatches.HdrPeakWhite(limited: true).R);
        Assert.Equal(1023, LgAutoCalPatches.HdrPeakWhite(limited: false).R);
        Assert.Equal(350, LgAutoCalPatches.PeakFlashDelayMilliseconds(1000));
        Assert.Equal(200, LgAutoCalPatches.PeakFlashDelayMilliseconds(200));
        Assert.Equal(new double[] { 712, 1000, 70, 4000, 60, 10000, 50 }, LgCalibrationSession.ToneMapParameters(712));
    }
}
