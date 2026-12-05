using System;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class ChannelResponseTests
{
    private static readonly RgbColorSpace Space = RgbColorSpace.Bt709;

    [Fact]
    public void Each_channel_is_relative_to_the_same_channel_of_white()
    {
        var white = Space.ToXyz(new LinearRgb(100, 100, 100));
        var grey = Space.ToXyz(new LinearRgb(25, 20, 30));
        var (r, g, b) = ChannelResponse.Relative(grey, white, Space);
        Assert.Equal(0.25, r!.Value, 6);
        Assert.Equal(0.20, g!.Value, 6);
        Assert.Equal(0.30, b!.Value, 6);
    }

    [Fact]
    public void Gamma_is_the_log_ratio_exponent()
    {
        var relative = Math.Pow(0.5, 2.4);
        Assert.Equal(2.4, ChannelResponse.Gamma(relative, 50)!.Value, 6);
    }

    [Fact]
    public void No_gamma_at_black_white_or_without_light()
    {
        Assert.Null(ChannelResponse.Gamma(0.2, 0));
        Assert.Null(ChannelResponse.Gamma(1, 100));
        Assert.Null(ChannelResponse.Gamma(null, 50));
        Assert.Null(ChannelResponse.Gamma(0, 50));
        var white = Space.ToXyz(new LinearRgb(100, 100, 0));
        Assert.Null(ChannelResponse.Relative(Space.ToXyz(new LinearRgb(10, 10, 0)), white, Space).B);
    }
}
