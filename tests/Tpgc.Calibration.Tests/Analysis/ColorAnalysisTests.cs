using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Analysis;

public class ColorAnalysisTests
{
    /// <summary>Readings of a display that shows every target exactly, with white at the given luminance.</summary>
    private static List<ColorInput> Perfect(MeasurementSeries series, double whiteY) => series.Steps.Select(step =>
    {
        if (step.IsWhiteReference) return new ColorInput(step, Illuminants.D65.ToXyz(whiteY));
        if (step.TargetChromaticity is { } target && step.TargetLuminance is { } absolute)
            return new ColorInput(step, target.ToXyz(absolute));
        if (step.TargetChromaticity is { } target2 && step.TargetRelativeLuminance is { } relative)
            return new ColorInput(step, target2.ToXyz(relative * whiteY));
        return new ColorInput(step, new CieXyz(0, 0, 0));
    }).ToList();

    [Fact]
    public void A_display_that_shows_every_target_has_no_error()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerClassic, Gamma = TargetGamma.Gamma22 });
        var report = ColorAnalysis.Analyze(Perfect(series, 120), hdr: false);

        Assert.Equal(22, report.Points.Count(p => p.Kind == SeriesStepKind.ColorChecker));
        Assert.Equal("ΔE 2000", report.DeltaEName);
        Assert.NotNull(report.White);
        Assert.True(report.MaxDeltaE < 1e-6, $"max {report.MaxDeltaE}");
        Assert.All(report.Points.Where(p => p.LuminanceErrorPercent is not null), p => Assert.Equal(0, p.LuminanceErrorPercent!.Value, 6));
        Assert.DoesNotContain(report.Points, p => p.Name is "White" or "Black");
    }

    [Fact]
    public void A_wrong_hue_shows_as_colour_error_and_a_wrong_level_as_luminance_error()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.Sweep, Gamma = TargetGamma.Gamma22 });
        var readings = Perfect(series, 100);
        var at = readings.FindIndex(r => r.Step.Kind == SeriesStepKind.Saturation && r.Step.SaturationPercent == 100);
        var step = readings[at].Step;
        var shifted = new Chromaticity(step.TargetChromaticity!.Value.X + 0.02, step.TargetChromaticity.Value.Y);
        readings[at] = new ColorInput(step, shifted.ToXyz(readings[at].Measured.Y * 0.9));

        var report = ColorAnalysis.Analyze(readings, hdr: false, options: new ColorDeltaEOptions { IncludeLuminance = true });
        var point = report.Points.Single(p => p.Name == step.Name);
        Assert.True(point.DeltaE > 2, $"dE {point.DeltaE}");
        // By default only the colour is scored.
        Assert.Equal(point.DeltaEChroma, ColorAnalysis.Analyze(readings, hdr: false).Points.Single(p => p.Name == step.Name).DeltaE);
        Assert.EndsWith("Chroma Only)", ColorAnalysis.Analyze(readings, hdr: false).DeltaELabel);
        Assert.True(point.DeltaEChroma > 1 && point.DeltaEChroma < point.DeltaE);
        Assert.Equal(-10, point.LuminanceErrorPercent!.Value, 6);
        Assert.Equal(point.DeltaE, report.MaxDeltaE);
    }

    [Theory]
    [InlineData(DeltaEFormula.De2000)]
    [InlineData(DeltaEFormula.Itp)]
    [InlineData(DeltaEFormula.Luv76)]
    [InlineData(DeltaEFormula.Lab76)]
    public void A_lit_patch_that_reads_black_is_scored_as_a_total_miss(DeltaEFormula formula)
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.Sweep, Gamma = TargetGamma.Gamma22 });
        var readings = Perfect(series, 100);
        var at = readings.FindIndex(r => r.Step.Kind == SeriesStepKind.Saturation && r.Step.SaturationPercent == 100);
        var step = readings[at].Step;
        readings[at] = new ColorInput(step, new CieXyz(0, 0, 0));

        var report = ColorAnalysis.Analyze(readings, hdr: false, options: new ColorDeltaEOptions { Formula = formula, IncludeLuminance = true });
        var point = report.Points.Single(p => p.Name == step.Name);
        Assert.NotNull(point.DeltaE);
        Assert.True(double.IsFinite(point.DeltaE!.Value) && point.DeltaE > 5, $"dE {point.DeltaE}");
        Assert.Equal(point.DeltaE, report.MaxDeltaE);
        Assert.Equal(-100, point.LuminanceErrorPercent!.Value, 6);
        // It has no colour of its own, so the chroma-only score is left empty.
        Assert.Null(point.DeltaEChroma);
    }

    [Fact]
    public void Hdr_uses_delta_e_itp_and_without_a_white_there_is_no_error()
    {
        var series = SeriesBuilder.Build(new SeriesOptions
        {
            Type = SeriesType.Colors,
            Colors = ColorSet.ColorCheckerClassic,
            Signal = SignalMode.Hdr10,
            Gamma = TargetGamma.St2084,
            Range = SignalRange.Limited,
            BitDepth = 10,
        });
        var itp = new ColorDeltaEOptions { Formula = DeltaEFormula.Itp, IncludeLuminance = true };
        var perfect = ColorAnalysis.Analyze(Perfect(series, 100), hdr: true, options: itp);
        Assert.Equal("ΔE ITP", perfect.DeltaEName);
        Assert.True(perfect.MaxDeltaE < 1e-6, $"max {perfect.MaxDeltaE}");

        // PQ targets are absolute: a white reading of any level leaves them alone.
        var red = series.Steps.Single(s => s.Name == "Red");
        Assert.Equal(red.TargetRelativeLuminance!.Value * 1000, red.TargetLuminance!.Value, 9);
        var dimWhite = Perfect(series, 100).Select(r => r.Step.IsWhiteReference ? r with { Measured = Illuminants.D65.ToXyz(700) } : r);
        Assert.True(ColorAnalysis.Analyze(dimWhite, hdr: true).MaxDeltaE < 1e-6);
        // Greyscale steps keep their own PQ targets.
        Assert.All(SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Greyscale, Signal = SignalMode.Hdr10, Gamma = TargetGamma.St2084 }).Steps,
            s => Assert.Null(s.TargetLuminance));
    }

    [Fact]
    public void Sdr_without_a_white_reading_has_no_error()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerClassic, Gamma = TargetGamma.Gamma22 });
        var noWhite = ColorAnalysis.Analyze(Perfect(series, 100).Where(r => !r.Step.IsWhiteReference && r.Step.Kind != SeriesStepKind.Reference && !r.Step.Name.StartsWith("Gray")), hdr: false);
        Assert.All(noWhite.Points, p => Assert.Null(p.DeltaE));
        Assert.Null(noWhite.AverageDeltaE);
    }
}
