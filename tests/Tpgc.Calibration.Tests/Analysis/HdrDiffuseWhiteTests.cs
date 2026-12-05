using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class HdrDiffuseWhiteTests
{
    [Fact]
    public void Native_diffuse_white_is_the_50_percent_pq_code()
    {
        Assert.Equal(92.2457, HdrDiffuseWhite.Native(10, limited: true), 3);
        Assert.Equal(94.378, HdrDiffuseWhite.Native(8, limited: true), 2);
    }

    [Fact]
    public void Auto_leaves_targets_alone_and_a_set_value_scales_them()
    {
        Assert.Equal(1, HdrDiffuseWhite.Scale(true, 203, 10, true));
        Assert.Equal(150 / HdrDiffuseWhite.Native(10, true), HdrDiffuseWhite.Scale(false, 150, 10, true), 9);
        Assert.Equal(200 / HdrDiffuseWhite.Native(10, true), HdrDiffuseWhite.Scale(false, 500, 10, true), 9);
    }

    [Fact]
    public void The_scale_reaches_the_pq_chart_target()
    {
        var plain = CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, Mode = SignalMode.Hdr10, Gamma = TargetGamma.St2084 })!;
        var scaled = CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, Mode = SignalMode.Hdr10, Gamma = TargetGamma.St2084, PqScale = 2 })!;
        var a = plain.ChartTargetLuminance(0.5, 1000)!.Value;
        var b = scaled.ChartTargetLuminance(0.5, 1000)!.Value;
        Assert.Equal(a * 2, b, 6);
    }
}
