using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Tests.Analysis;

public class GreyscaleAnalysisTests
{
    private static readonly Chromaticity D65 = Illuminants.D65;

    /// <summary>A display that follows a power law exactly, at one chromaticity.</summary>
    private static List<GreyscaleInput> Ideal(double gamma, double white, double black, Chromaticity chromaticity)
    {
        return Enumerable.Range(0, 11).Select(i =>
        {
            var level = i / 10.0;
            var y = black + (white - black) * Math.Pow(level, gamma);
            return new GreyscaleInput(i * 10, chromaticity.ToXyz(y));
        }).ToList();
    }

    [Fact]
    public void A_perfect_display_has_no_error_and_the_target_gamma()
    {
        var report = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0.05, D65), 2.2);

        Assert.Equal(100, report.WhiteLuminance, 9);
        Assert.Equal(0.05, report.BlackLuminance, 9);
        Assert.Equal(2000, report.Contrast!.Value, 6);
        Assert.Equal(2.2, report.AverageGamma!.Value, 9);
        Assert.True(report.MaxDeltaE < 1e-6);
        foreach (var point in report.Points.Where(p => p.StimulusPercent > 0))
        {
            Assert.Equal(100, point.Red!.Value, 6);
            Assert.Equal(100, point.Green!.Value, 6);
            Assert.Equal(100, point.Blue!.Value, 6);
            Assert.Equal(point.Measured.Y, point.TargetLuminance, 9);
        }
        Assert.Null(report.Points[0].Gamma);
        Assert.Null(report.Points[^1].Gamma);
        Assert.InRange(report.Points[5].Cct!.Value, 6490, 6520);
    }

    [Fact]
    public void A_display_with_another_gamma_reports_that_gamma_and_a_luminance_error()
    {
        var report = GreyscaleAnalysis.Analyze(Ideal(2.4, 120, 0, D65), 2.2);

        Assert.Equal(2.4, report.AverageGamma!.Value, 9);
        Assert.All(report.Points.Where(p => p.Gamma is not null), p => Assert.Equal(2.4, p.Gamma!.Value, 9));
        Assert.Null(report.Contrast);
        // Mid greys are darker than the target, so they carry an error; white does not.
        Assert.True(report.Points[5].DeltaE > 1);
        Assert.True(report.Points[^1].DeltaE < 1e-6);
        Assert.True(report.Points[5].Measured.Y < report.Points[5].TargetLuminance);
        // The colour is still neutral.
        Assert.Equal(100, report.Points[5].Blue!.Value, 6);
    }

    [Fact]
    public void A_blue_tint_shows_as_blue_above_and_red_below_100()
    {
        var cool = new Chromaticity(0.300, 0.315);
        var report = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, cool), 2.2);

        var mid = report.Points[5];
        Assert.True(mid.Blue > 103, $"blue {mid.Blue}");
        Assert.True(mid.Red < 97, $"red {mid.Red}");
        Assert.True(mid.Cct > 7000);
        Assert.True(mid.DeltaE > 3);
        Assert.True(report.AverageDeltaE > 3);
    }

    [Fact]
    public void Readings_are_sorted_and_black_without_light_has_no_colour_figures()
    {
        var readings = Ideal(2.2, 100, 0, D65);
        readings.Reverse();
        var report = GreyscaleAnalysis.Analyze(readings);

        Assert.Equal(0, report.Points[0].StimulusPercent);
        Assert.Equal(100, report.Points[^1].StimulusPercent);
        Assert.Null(report.Points[0].Red);
        Assert.Null(report.Points[0].DeltaE);
        Assert.Null(report.Points[0].Cct);
    }

    [Fact]
    public void No_readings_give_an_empty_report()
    {
        var report = GreyscaleAnalysis.Analyze([]);
        Assert.Empty(report.Points);
        Assert.Null(report.AverageGamma);
        Assert.Null(report.AverageDeltaE);
    }

    [Fact]
    public void Another_white_point_is_the_neutral_reference()
    {
        // A display at D50 measured against a D50 target is neutral.
        var report = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, Illuminants.D50), 2.2, whitePoint: Illuminants.D50);
        var mid = report.Points[5];
        Assert.Equal(100, mid.Red!.Value, 6);
        Assert.Equal(100, mid.Blue!.Value, 6);
        Assert.True(mid.DeltaE < 1e-6);
    }
}

public class PqGreyscaleAnalysisTests
{
    private static readonly Chromaticity D65 = Illuminants.D65;

    /// <summary>A display that follows PQ up to its peak and rolls off as BT.2390 above it.</summary>
    private static List<GreyscaleInput> Display(double peak, bool rollOff)
    {
        var target = GreyscaleTarget.Hdr10(1000, rollOff);
        return Enumerable.Range(0, 21).Select(i =>
        {
            var level = i * 5 / 100.0;
            var y = GreyscaleAnalysis.PqTarget(level, target, peak);
            return new GreyscaleInput(i * 5, D65.ToXyz(y));
        }).ToList();
    }

    [Fact]
    public void Pq_targets_are_absolute()
    {
        var target = GreyscaleTarget.Hdr10(1000, rollOff: false);
        Assert.Equal(TransferFunctions.PqDecode(0.5), GreyscaleAnalysis.PqTarget(0.5, target, 10000), 9);
        Assert.InRange(GreyscaleAnalysis.PqTarget(0.5, target, 10000), 92, 93);
        Assert.Equal(700, GreyscaleAnalysis.PqTarget(0.9, target, 700), 9);
    }

    [Fact]
    public void Roll_off_reaches_the_display_peak_and_leaves_low_levels_alone()
    {
        var target = GreyscaleTarget.Hdr10(1000, rollOff: true);
        Assert.Equal(TransferFunctions.PqDecode(0.3), GreyscaleAnalysis.PqTarget(0.3, target, 700), 9);
        Assert.InRange(GreyscaleAnalysis.PqTarget(0.75, target, 700), 650, 700.0001);
        Assert.True(GreyscaleAnalysis.PqTarget(0.75, target, 700) < TransferFunctions.PqDecode(0.75));
    }

    [Fact]
    public void A_display_that_follows_the_target_has_no_error()
    {
        var report = GreyscaleAnalysis.Analyze(Display(700, rollOff: true), GreyscaleTarget.Hdr10());
        Assert.Equal("ΔE ITP", report.DeltaEName);
        Assert.Null(report.AverageGamma);
        Assert.True(report.MaxDeltaE < 1e-6, $"max {report.MaxDeltaE}");
        Assert.All(report.Points.Where(p => p.LuminanceErrorPercent is not null), p => Assert.Equal(0, p.LuminanceErrorPercent!.Value, 6));
        Assert.Equal(100, report.Points[10].Red!.Value, 6);
    }

    [Fact]
    public void A_dark_display_shows_negative_luminance_error_and_colour_error()
    {
        var readings = Display(700, rollOff: true).Select(r => r with { Measured = r.Measured with { X = r.Measured.X * 0.8, Y = r.Measured.Y * 0.8, Z = r.Measured.Z * 0.8 } }).ToList();
        // The top reading sets the peak, so lower the levels below it only.
        readings[^1] = Display(700, rollOff: true)[^1];
        var report = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.Hdr10());
        var mid = report.Points.Single(p => p.StimulusPercent == 50);
        Assert.Equal(-20, mid.LuminanceErrorPercent!.Value, 6);
        Assert.True(mid.DeltaE > 3);
    }
}
