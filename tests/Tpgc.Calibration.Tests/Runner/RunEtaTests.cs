using Tpgc.Calibration.Runner;
using Xunit;

namespace Tpgc.Calibration.Tests.Runner;

public class RunEtaTests
{
    [Fact]
    public void No_estimate_until_two_patches_are_done()
    {
        Assert.Null(RunEta.SecondsLeft(1, 100, 3));
        Assert.Equal("1 / 100", RunEta.Describe(1, 100, 3));
    }

    [Fact]
    public void Estimate_uses_the_average_time_per_patch()
    {
        Assert.Equal(98 * 1.5, RunEta.SecondsLeft(2, 100, 3)!.Value, 6);
        Assert.Equal("2 / 100 · about 2 min left", RunEta.Describe(2, 100, 3));
        Assert.Equal("50 / 50", RunEta.Describe(50, 50, 120));
    }

    [Theory]
    [InlineData(12, "10 s")]
    [InlineData(2, "5 s")]
    [InlineData(170, "3 min")]
    [InlineData(3900, "1 h 05 min")]
    public void Durations_are_rounded(double seconds, string expected) => Assert.Equal(expected, RunEta.Duration(seconds));
}
