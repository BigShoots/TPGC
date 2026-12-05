using System;
using System.Collections.Generic;
using System.Linq;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class GreyscaleGammaTests
{
    private static GreyscaleInput Grey(double level, double y) => new(level, Illuminants.D65.ToXyz(y));

    [Fact]
    public void A_panel_that_clips_before_100_percent_is_flagged_and_left_out_of_the_average()
    {
        // HDR10 on a panel that tracks PQ to 1000 cd/m² and then stays there from 80 %.
        var inputs = new List<GreyscaleInput> { Grey(0, 0.005) };
        foreach (var pct in new[] { 10.0, 20, 30, 40, 50, 60, 70, 80, 90, 100 })
            inputs.Add(Grey(pct, Math.Min(1000, TransferFunctions.PqDecode(pct / 100))));
        var report = GreyscaleAnalysis.Analyze(inputs, GreyscaleTarget.ForEotf(SignalMode.Hdr10, TargetGamma.St2084, RgbColorSpace.Bt2020, rollOff: false));
        Assert.Equal(80, report.ClipOnsetPercent);
        Assert.True(report.Points.Single(p => p.StimulusPercent == 90).AtClip);
        Assert.False(report.Points.Single(p => p.StimulusPercent == 70).AtClip);
        Assert.False(report.Points.Single(p => p.StimulusPercent == 100).AtClip);
        // The clipped steps read a gamma near zero; the average leaves them out.
        Assert.True(report.Points.Single(p => p.StimulusPercent == 90).Gamma < 0.3);
        var unclipped = report.Points.Where(p => p.Gamma is not null && p.StimulusPercent < 80).Select(p => p.Gamma!.Value).Average();
        Assert.Equal(unclipped, report.AverageGamma!.Value, 9);
    }

    [Fact]
    public void Target_and_gamma_follow_the_signal_the_step_carried()
    {
        // A display exactly on 2.2, read at 8-bit code 26 (10.196 %) for the 10 % step.
        double signal = 26 / 255.0;
        var inputs = new[]
        {
            Grey(0, 0),
            new GreyscaleInput(10, Illuminants.D65.ToXyz(100 * Math.Pow(signal, 2.2)), signal * 100),
            Grey(100, 100),
        };
        var report = GreyscaleAnalysis.Analyze(inputs, GreyscaleTarget.ForEotf(SignalMode.Sdr, TargetGamma.Gamma22));
        var point = report.Points.Single(p => p.StimulusPercent == 10);
        Assert.Equal(2.2, point.Gamma!.Value, 9);
        Assert.True(point.DeltaE!.Value < 0.01, "on-target step scored " + point.DeltaE);
    }

    [Fact]
    public void Sdr_has_no_clip()
    {
        var inputs = new[] { Grey(0, 0), Grey(50, 99), Grey(90, 99.5), Grey(100, 100) };
        var report = GreyscaleAnalysis.Analyze(inputs, GreyscaleTarget.ForEotf(SignalMode.Sdr, TargetGamma.Bt1886));
        Assert.Null(report.ClipOnsetPercent);
        Assert.All(report.Points, p => Assert.False(p.AtClip));
    }

    [Fact]
    public void Bt1886_with_a_raised_black_has_a_drooping_target_gamma()
    {
        // 100 cd/m² white, 0.1 black: the BT.1886 target exponent is well below 2.4 near black.
        var inputs = new[] { Grey(0, 0.1), Grey(10, 1), Grey(50, 20), Grey(90, 80), Grey(100, 100) };
        var report = GreyscaleAnalysis.Analyze(inputs, GreyscaleTarget.ForEotf(SignalMode.Sdr, TargetGamma.Bt1886));
        var low = report.Points.Single(p => p.StimulusPercent == 10).TargetGamma!.Value;
        var high = report.Points.Single(p => p.StimulusPercent == 90).TargetGamma!.Value;
        Assert.InRange(low, 1.8, 2.15);
        Assert.InRange(high, 2.2, 2.35);
    }

    [Fact]
    public void A_manual_target_white_moves_the_luminance_targets_but_not_the_sdr_gamma_line()
    {
        var inputs = new[] { Grey(0, 0.1), Grey(10, 1), Grey(50, 20), Grey(90, 80), Grey(100, 100) };
        var plain = GreyscaleTarget.ForEotf(SignalMode.Sdr, TargetGamma.Bt1886);
        var measured = GreyscaleAnalysis.Analyze(inputs, plain);
        var manual = GreyscaleAnalysis.Analyze(inputs, plain with { WhiteNits = 200 });
        foreach (var level in new[] { 10.0, 50, 90 })
        {
            var a = measured.Points.Single(p => p.StimulusPercent == level);
            var b = manual.Points.Single(p => p.StimulusPercent == level);
            Assert.Equal(a.TargetGamma!.Value, b.TargetGamma!.Value, 9);
            Assert.True(b.TargetLuminance > a.TargetLuminance * 1.5);
        }
    }

    [Fact]
    public void With_a_black_of_zero_the_target_gamma_is_the_nominal_exponent()
    {
        var inputs = new[] { Grey(0, 0), Grey(50, 19), Grey(100, 100) };
        var report = GreyscaleAnalysis.Analyze(inputs, GreyscaleTarget.ForEotf(SignalMode.Sdr, TargetGamma.Gamma22));
        Assert.Equal(2.2, report.Points.Single(p => p.StimulusPercent == 50).TargetGamma!.Value, 9);
        // Measured: ln(0.19)/ln(0.5).
        Assert.Equal(Math.Log(0.19) / Math.Log(0.5), report.Points.Single(p => p.StimulusPercent == 50).Gamma!.Value, 9);
    }
}
