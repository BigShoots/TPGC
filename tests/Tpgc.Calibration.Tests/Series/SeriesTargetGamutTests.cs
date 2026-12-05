using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Series;

public class SeriesTargetGamutTests
{
    [Theory]
    [InlineData(SignalMode.Sdr, "bt709")]
    [InlineData(SignalMode.Hdr10, "p3d65")]
    [InlineData(SignalMode.DolbyVision, "p3d65")]
    [InlineData(SignalMode.Hlg, "bt2020")]
    public void Auto_gamut_follows_the_signal_mode(SignalMode mode, string expected)
    {
        var options = new SeriesOptions { Signal = mode, BitDepth = mode == SignalMode.Sdr ? 8 : 10 };
        Assert.Same(RgbColorSpace.FromKey(expected), SeriesBuilder.TargetGamut(options));
    }

    [Fact]
    public void A_chosen_gamut_wins()
    {
        var options = new SeriesOptions { Signal = SignalMode.Hdr10, BitDepth = 10, TargetGamut = "bt2020" };
        Assert.Same(RgbColorSpace.Bt2020, SeriesBuilder.TargetGamut(options));
    }
}
