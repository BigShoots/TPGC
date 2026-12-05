using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class ColorPatchBalanceTests
{
    private static readonly RgbColorSpace Space = RgbColorSpace.Bt709;
    private static readonly CieXyz White = Space.ToXyz(new LinearRgb(100, 100, 100));
    private static readonly CieXyz Black = new(0, 0, 0);

    [Fact]
    public void A_patch_on_target_reads_100_on_every_channel()
    {
        var target = Space.ToXyz(new LinearRgb(75, 0, 0));
        var chroma = ColorPatchBalance.Compute(target, target, White, Black, Space, includeLuminance: false)!.Value;
        Assert.Equal(100, chroma.R, 6);
        Assert.Equal(100, chroma.G, 6);
        Assert.Equal(100, chroma.B, 6);
        var withLuminance = ColorPatchBalance.Compute(target, target, White, Black, Space, includeLuminance: true)!.Value;
        Assert.Equal(100, withLuminance.R, 6);
        Assert.Equal(100, withLuminance.B, 6);
    }

    [Fact]
    public void Chroma_only_ignores_a_luminance_miss_that_luminance_mode_shows()
    {
        var target = Space.ToXyz(new LinearRgb(60, 0, 0));
        var dimmer = Space.ToXyz(new LinearRgb(54, 0, 0));
        var chroma = ColorPatchBalance.Compute(dimmer, target, White, Black, Space, includeLuminance: false)!.Value;
        Assert.Equal(100, chroma.R, 6);
        var withLuminance = ColorPatchBalance.Compute(dimmer, target, White, Black, Space, includeLuminance: true)!.Value;
        Assert.Equal(90, withLuminance.R, 6);
    }

    [Fact]
    public void A_stray_channel_shows_as_its_share_of_the_dominant_channel()
    {
        var target = Space.ToXyz(new LinearRgb(50, 0, 0));
        var measured = Space.ToXyz(new LinearRgb(50, 5, 0));
        var chroma = ColorPatchBalance.Compute(measured, target, White, Black, Space, includeLuminance: false)!.Value;
        Assert.Equal(100, chroma.R, 6);
        Assert.Equal(110, chroma.G, 6);
        Assert.Equal(100, chroma.B, 6);
    }

    [Fact]
    public void No_balance_without_light_or_white()
    {
        var target = Space.ToXyz(new LinearRgb(50, 0, 0));
        Assert.Null(ColorPatchBalance.Compute(new CieXyz(0, 0, 0), target, White, Black, Space, false));
        Assert.Null(ColorPatchBalance.Compute(target, target, new CieXyz(0, 0, 0), Black, Space, false));
    }

    [Fact]
    public void Xyy_bars_scale_chromaticity_by_1000_and_luminance_by_percent()
    {
        var target = new Chromaticity(0.64, 0.33);
        var measured = new Chromaticity(0.645, 0.328).ToXyz(22);
        var (x, y, lum) = ColorPatchBalance.XyyBars(measured, target, 20);
        Assert.Equal(105, x!.Value, 6);
        Assert.Equal(98, y!.Value, 6);
        Assert.Equal(110, lum!.Value, 6);
    }
}
