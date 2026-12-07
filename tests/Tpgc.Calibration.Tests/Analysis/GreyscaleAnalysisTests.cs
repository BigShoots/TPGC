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
    public void Chart_targets_are_available_before_readings_and_update_at_white_and_black()
    {
        var target = GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Sdr, TargetGamma.Bt1886);
        GreyscaleLevel[] levels = [new(0, 0), new(50, 50), new(100, 100)];

        var preview = GreyscaleAnalysis.Analyze([], target, levels);
        Assert.Empty(preview.Points);
        Assert.Equal(100, preview.TargetWhiteLuminance, 8);
        Assert.Equal(2.4, preview.TargetCurve[1].Gamma!.Value, 8);
        Assert.Equal(100 * Math.Pow(0.5, 2.4), preview.TargetCurve[1].Luminance, 8);

        var midOnly = GreyscaleAnalysis.Analyze([new(50, D65.ToXyz(20))], target, levels);
        Assert.Equal(preview.TargetCurve, midOnly.TargetCurve);

        var white = new GreyscaleInput(100, D65.ToXyz(160));
        var withWhite = GreyscaleAnalysis.Analyze([white], target, levels);
        Assert.Single(withWhite.Points);
        Assert.Equal(160, withWhite.TargetWhiteLuminance, 8);
        Assert.Equal(160 * Math.Pow(0.5, 2.4), withWhite.TargetCurve[1].Luminance, 8);

        var withBlack = GreyscaleAnalysis.Analyze([white, new(0, D65.ToXyz(0.1))], target, levels);
        Assert.Equal(0.1, withBlack.TargetCurve[0].Luminance, 8);
        Assert.True(withBlack.TargetCurve[1].Gamma < 2.4);
        var withNearZeroBlack = GreyscaleAnalysis.Analyze([white, new(0, D65.ToXyz(0.0001))], target, levels);
        Assert.True(withNearZeroBlack.TargetCurve[1].Gamma < 2.4);
        var withZeroBlack = GreyscaleAnalysis.Analyze([white, new(0, default)], target, levels);
        Assert.Equal(0, withZeroBlack.TargetCurve[0].Luminance, 8);
        Assert.Equal(2.4, withZeroBlack.TargetCurve[1].Gamma!.Value, 8);

        var withOverrides = GreyscaleAnalysis.Analyze([white, new(0, default)],
            target with { WhiteNits = 120, BlackNits = 0.05 }, levels);
        Assert.Equal(120, withOverrides.TargetWhiteLuminance, 8);
        Assert.Equal(0.05, withOverrides.TargetCurve[0].Luminance, 8);
    }

    [Fact]
    public void Pq_chart_targets_roll_off_to_measured_peak_before_any_middle_levels_are_read()
    {
        var target = GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Hdr10, TargetGamma.St2084,
            rollOff: true, masteringPeakNits: 1000);
        GreyscaleLevel[] levels = [new(0, 0), new(50, 50), new(75, 75), new(100, 100)];
        var preview = GreyscaleAnalysis.Analyze([], target, levels);
        Assert.Equal(1000, preview.TargetWhiteLuminance, 6);
        var measuredWhite = GreyscaleAnalysis.Analyze([new(100, D65.ToXyz(400))], target, levels);
        Assert.Equal(400, measuredWhite.TargetWhiteLuminance, 6);
        Assert.True(measuredWhite.TargetCurve[2].Luminance < preview.TargetCurve[2].Luminance);
        Assert.NotNull(measuredWhite.TargetCurve[2].Gamma);
    }

    [Fact]
    public void The_reference_delta_e_2000_is_taken_against_the_target_white_point()
    {
        // A warm display: the measured white is off the D65 target.
        var warm = new Chromaticity(0.3200, 0.3300);
        var target = new GreyscaleTarget { Gamma = 2.2, Formula = DeltaEFormula.Itp, WhitePoint = D65 };
        var report = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, warm), target);
        var point = report.Points.Single(p => p.StimulusPercent == 50);
        var expected = GreyscaleAnalysis.GreyDeltaE(point.Measured, point.TargetLuminance, D65, D65.ToXyz(100), target with { Formula = DeltaEFormula.De2000 });
        Assert.Equal(expected, point.DeltaE2000!.Value, 9);
        Assert.True(point.DeltaE2000 > 1, $"dE2000 {point.DeltaE2000}");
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
        var report = GreyscaleAnalysis.Analyze(Ideal(2.4, 120, 0, D65),
            new GreyscaleTarget { Gamma = 2.2, Reference = GreyReference.AbsoluteWithGamma, Formula = DeltaEFormula.De2000 });
        // Without gamma (the default) the same greys are judged on colour only.
        Assert.True(GreyscaleAnalysis.Analyze(Ideal(2.4, 120, 0, D65), 2.2).MaxDeltaE < 1e-6);

        Assert.Equal(2.4, report.AverageGamma!.Value, 9);
        Assert.All(report.Points.Where(p => p.Gamma is not null), p => Assert.Equal(2.4, p.Gamma!.Value, 9));
        Assert.Null(report.Contrast);
        // Mid greys are darker than the target, so they carry an error; white does not.
        Assert.True(report.Points[5].DeltaE > 1);
        Assert.True(report.Points[^1].DeltaE < 1e-6);
        Assert.True(report.Points[5].Measured.Y < report.Points[5].TargetLuminance);
        // The colour is still neutral: with the luminance error counted (Absolute L*), all three
        // channels move together, below 100 for a grey that is too dark.
        Assert.Equal(report.Points[5].Red!.Value, report.Points[5].Blue!.Value, 2);
        Assert.Equal(report.Points[5].Green!.Value, report.Points[5].Blue!.Value, 2);
        Assert.True(report.Points[5].Blue < 100);
    }

    [Fact]
    public void A_blue_tint_shows_as_blue_above_and_red_below_100()
    {
        var cool = new Chromaticity(0.300, 0.315);
        var report = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, cool), 2.2);

        var mid = report.Points[5];
        // Absolute L* (the default): blue up, red down, in L* units.
        Assert.True(mid.Blue > 103, $"blue {mid.Blue}");
        Assert.True(mid.Red < 99, $"red {mid.Red}");
        Assert.True(mid.Cct > 7000);
        Assert.True(mid.DeltaE > 3);
        Assert.True(report.AverageDeltaE > 3);

        // Chromaticity: linear RGB of the measured colour against the target white.
        var linear = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, cool),
            new GreyscaleTarget { Gamma = 2.2, BalanceFormula = RgbBalanceFormula.Chromaticity }).Points[5];
        Assert.True(linear.Blue > 103, $"blue {linear.Blue}");
        Assert.True(linear.Red < 97, $"red {linear.Red}");
    }

    [Fact]
    public void Perceptual_balance_magnifies_shadow_deviations()
    {
        var cool = new Chromaticity(0.300, 0.315);
        var absolute = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, cool), new GreyscaleTarget { Gamma = 2.2 }).Points[1];
        var perceptual = GreyscaleAnalysis.Analyze(Ideal(2.2, 100, 0, cool),
            new GreyscaleTarget { Gamma = 2.2, BalanceFormula = RgbBalanceFormula.Perceptual }).Points[1];
        var gain = RgbBalance.ShadowGain(absolute.StimulusPercent);
        Assert.Equal((absolute.Blue!.Value - 100) * gain + 100, perceptual.Blue!.Value, 6);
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
        // Black measured against a black target is no error.
        Assert.Equal(0, report.Points[0].DeltaE);
        Assert.Null(report.Points[0].Cct);
    }

    [Fact]
    public void A_zero_luminance_shadow_read_has_luminance_error_only()
    {
        var readings = new[] { new GreyscaleInput(0, default), new GreyscaleInput(5, default), new GreyscaleInput(100, D65.ToXyz(100)) };
        var target = new GreyscaleTarget { Reference = GreyReference.AbsoluteWithGamma };
        var report = GreyscaleAnalysis.Analyze(readings, target);

        Assert.Equal(0, report.Points[0].DeltaE);
        var shadow = report.Points[1];
        Assert.Equal(0, shadow.Measured.Y);
        Assert.True(shadow.DeltaE > 0);
        Assert.Equal(0, shadow.DeltaEChroma);
        Assert.Null(shadow.Gamma);
        Assert.Null(shadow.Red);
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
        // PQ-equivalent gamma: an on-target display reads the target's own exponent at every step.
        Assert.NotNull(report.AverageGamma);
        Assert.All(report.Points.Where(p => p.Gamma is not null && !p.AtClip), p => Assert.Equal(p.TargetGamma!.Value, p.Gamma!.Value, 6));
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
        var report = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.Hdr10() with { Reference = GreyReference.AbsoluteWithGamma });
        var mid = report.Points.Single(p => p.StimulusPercent == 50);
        Assert.Equal(-20, mid.LuminanceErrorPercent!.Value, 6);
        Assert.True(mid.DeltaE > 3);
    }
}

public class EotfGreyscaleAnalysisTests
{
    private static readonly Chromaticity D65 = Illuminants.D65;

    private static List<GreyscaleInput> Display(Func<double, double> luminance) =>
        Enumerable.Range(0, 11).Select(i => new GreyscaleInput(i * 10, D65.ToXyz(luminance(i / 10.0)))).ToList();

    [Fact]
    public void A_bt1886_display_meets_the_bt1886_target()
    {
        var readings = Display(v => TransferFunctions.Bt1886Decode(v, 120, 0.02));
        var report = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Sdr, TargetGamma.Bt1886));
        Assert.True(report.MaxDeltaE < 1e-6, $"max {report.MaxDeltaE}");
        Assert.Equal("ΔE ITP", report.DeltaEName);
        // BT.1886 lifts the shadows over a plain 2.4 power curve, so the measured gamma is below 2.4 there.
        Assert.True(report.Points[1].Gamma < 2.4);
    }

    [Fact]
    public void Power_and_srgb_targets_follow_the_shared_chart_curves()
    {
        var readings = Display(v => 100 * Math.Pow(v, 2.2));
        var twoTwo = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Sdr, TargetGamma.Gamma22));
        Assert.True(twoTwo.MaxDeltaE < 1e-6);
        var twoFour = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Sdr, TargetGamma.Gamma24));
        Assert.True(twoFour.Points[5].LuminanceErrorPercent > 0);
        var srgb = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Sdr, TargetGamma.Srgb));
        Assert.Equal(TransferFunctions.SrgbDecode(0.5) * 100, srgb.Points[5].TargetLuminance, 9);
    }

    [Fact]
    public void A_fixed_target_white_scales_the_targets()
    {
        var readings = Display(v => 100 * Math.Pow(v, 2.2));
        var report = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Sdr, TargetGamma.Gamma22, whiteNits: 200));
        Assert.Equal(200 * Math.Pow(0.5, 2.2), report.Points[5].TargetLuminance, 9);
        Assert.Equal(-50, report.Points[5].LuminanceErrorPercent!.Value, 6);
    }

    [Fact]
    public void St2084_in_hdr10_is_pq_with_optional_roll_off()
    {
        var readings = Enumerable.Range(0, 21).Select(i => new GreyscaleInput(i * 5, D65.ToXyz(Math.Min(700, TransferFunctions.PqDecode(i * 0.05))))).ToList();
        var clip = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Hdr10, TargetGamma.St2084, rollOff: false));
        Assert.Equal("ΔE ITP", clip.DeltaEName);
        Assert.True(clip.MaxDeltaE < 1e-6, $"max {clip.MaxDeltaE}");
        var rolled = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Hdr10, TargetGamma.St2084));
        var p70 = rolled.Points.Single(p => p.StimulusPercent == 70);
        Assert.True(p70.TargetLuminance < TransferFunctions.PqDecode(0.7));
    }

    [Fact]
    public void Hlg_targets_reach_the_measured_white()
    {
        var readings = Display(v => 500 * v);
        var report = GreyscaleAnalysis.Analyze(readings, GreyscaleTarget.ForEotf(Tpgc.Core.Patterns.SignalMode.Hlg, TargetGamma.Hlg));
        Assert.Equal(500, report.Points[^1].TargetLuminance, 6);
        Assert.True(report.Points[5].TargetLuminance < 250);
    }
}

public sealed class GreyscaleDeltaEOptionTests
{
    private static readonly Chromaticity D65 = Illuminants.D65;

    private static List<GreyscaleInput> Tinted(double shift)
    {
        var list = new List<GreyscaleInput>();
        for (var i = 0; i <= 10; i++)
        {
            var level = i / 10.0;
            var y = 100 * Math.Pow(level, 2.2);
            // Every grey below white has the same blue tint; white is on target.
            var c = i == 10 ? D65 : new Chromaticity(D65.X - shift, D65.Y - shift);
            list.Add(new GreyscaleInput(i * 10, i == 0 ? new CieXyz(0, 0, 0) : c.ToXyz(y)));
        }
        return list;
    }

    [Theory]
    [InlineData(DeltaEFormula.Itp)]
    [InlineData(DeltaEFormula.Luv76)]
    [InlineData(DeltaEFormula.De2000)]
    [InlineData(DeltaEFormula.De94)]
    [InlineData(DeltaEFormula.Lab76)]
    [InlineData(DeltaEFormula.Cmc)]
    [InlineData(DeltaEFormula.De2000Jnd)]
    public void Every_formula_scores_a_tint_and_nothing_on_target(DeltaEFormula formula)
    {
        var target = new GreyscaleTarget { Gamma = 2.2, Formula = formula };
        Assert.True(GreyscaleAnalysis.Analyze(Tinted(0), target).MaxDeltaE < 1e-6);
        var report = GreyscaleAnalysis.Analyze(Tinted(0.01), target);
        Assert.True(report.Points[5].DeltaE > 0.5, $"{formula} {report.Points[5].DeltaE}");
        Assert.Equal(DeltaEFormulas.Name(formula), report.DeltaEName);
    }

    [Fact]
    public void Grey_world_makes_near_black_tints_count_more()
    {
        var off = GreyscaleAnalysis.Analyze(Tinted(0.01), new GreyscaleTarget { Gamma = 2.2, Formula = DeltaEFormula.De2000 });
        var nearBlack = GreyscaleAnalysis.Analyze(Tinted(0.01), new GreyscaleTarget { Gamma = 2.2, Formula = DeltaEFormula.De2000, GrayWorld = 0.05 });
        Assert.True(nearBlack.Points[1].DeltaE > off.Points[1].DeltaE);
        Assert.EndsWith("GW 0.05)", nearBlack.DeltaELabel);
    }

    [Fact]
    public void Relative_y_judges_each_grey_at_its_own_level()
    {
        // Lab against the white makes a dark tint small; against its own level it is as large as at white.
        var absolute = GreyscaleAnalysis.Analyze(Tinted(0.01), new GreyscaleTarget { Gamma = 2.2, Formula = DeltaEFormula.Lab76 });
        var relative = GreyscaleAnalysis.Analyze(Tinted(0.01), new GreyscaleTarget { Gamma = 2.2, Formula = DeltaEFormula.Lab76, Reference = GreyReference.RelativeY });
        Assert.True(relative.Points[2].DeltaE > absolute.Points[2].DeltaE);
        Assert.Equal(relative.Points[2].DeltaE!.Value, relative.Points[8].DeltaE!.Value, 6);
    }

    [Fact]
    public void Keys_round_trip()
    {
        foreach (var formula in DeltaEFormulas.GreyscaleOrder)
            Assert.Equal(formula, DeltaEFormulas.Parse(DeltaEFormulas.Key(formula), DeltaEFormula.De94));
        Assert.Equal(GreyReference.RelativeY, DeltaEFormulas.ParseGreyReference("absolute"));
        Assert.Equal(GreyReference.AbsoluteWithGamma, DeltaEFormulas.ParseGreyReference("eotf"));
        Assert.Equal(GreyReference.AbsoluteWithoutGamma, DeltaEFormulas.ParseGreyReference(null));
    }
}
