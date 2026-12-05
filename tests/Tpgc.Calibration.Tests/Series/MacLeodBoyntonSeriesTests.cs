using System;
using System.Linq;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Xunit;

namespace Tpgc.Calibration.Tests.Series;

public class MacLeodBoyntonSeriesTests
{
    private static MeasurementSeries Build(ColorSet set) =>
        SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = set });

    [Fact]
    public void Hue_circle_has_the_neutral_and_36_equal_luminance_directions_on_a_threshold_circle()
    {
        var series = Build(ColorSet.MbHueCircle);
        Assert.Equal("MacLeod-Boynton hue circle", series.Title);
        var hues = series.Steps.Where(s => s.Name.StartsWith("MB Hue ", StringComparison.Ordinal)).ToList();
        Assert.Equal(36, hues.Count);
        var neutral = series.Steps.Single(s => s.Name == "MB Neutral");
        // Equal luminance: every direction keeps the neutral's Y.
        Assert.All(hues, h => Assert.Equal(neutral.TargetRelativeLuminance!.Value, h.TargetRelativeLuminance!.Value, 3));
        // Equal threshold radius: distances in native MB scaled by 2754/4099 are all the same.
        (double L, double S) Native(SeriesStep s) => ConeChromaticity.Native(s.TargetChromaticity!.Value.ToXyz(1))!.Value;
        var c = Native(neutral);
        var radii = hues.Select(h =>
        {
            var p = Native(h);
            return Math.Sqrt(Math.Pow((p.L - c.L) * ConeChromaticity.OpponentLScale, 2) + Math.Pow((p.S - c.S) * ConeChromaticity.OpponentSScale, 2));
        }).ToList();
        Assert.True(radii.Max() - radii.Min() < radii.Average() * 0.02, $"radii {radii.Min():0.00}..{radii.Max():0.00}");
    }

    [Fact]
    public void Focal_series_has_the_eight_paper_colours_and_flags_those_outside_the_gamut()
    {
        var series = Build(ColorSet.MbFocal);
        var focal = series.Steps.Where(s => s.Name.StartsWith("MB Focal ", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, focal.Count);
        foreach (var name in ConeChromaticity.PaperFocalColours.Select(f => f.Name))
            Assert.Contains(focal, s => s.Name.StartsWith("MB Focal " + name, StringComparison.Ordinal));
        // Patches inside the gamut land on the paper chromaticity.
        foreach (var step in focal.Where(s => !s.Name.Contains("out of gamut")))
        {
            var paper = ConeChromaticity.PaperFocalColours.Single(f => step.Name == "MB Focal " + f.Name);
            var (l, s) = ConeChromaticity.PaperToChart(paper.L, paper.S);
            var mb = ConeChromaticity.FromXy(step.TargetChromaticity!.Value.X, step.TargetChromaticity!.Value.Y)!.Value;
            Assert.Equal(l, mb.L, 3);
            Assert.Equal(s, mb.S, 2);
        }
    }

    [Fact]
    public void Osa_ucs_map_is_64_deterministic_samples_covering_every_region()
    {
        var a = SeriesBuilder.MbOsaUcsSamples();
        var b = SeriesBuilder.MbOsaUcsSamples();
        Assert.Equal(SeriesBuilder.MbOsaUcsPatches, a.Count);
        Assert.Equal(a, b);
        Assert.All(a, p => Assert.True(ConeChromaticity.PaperGamutContains(p.L, p.S)));
        var regions = a.Select(p => p.Name.Split(' ')[1]).Distinct().ToList();
        Assert.Equal(8, regions.Count);
        var series = Build(ColorSet.MbOsaUcs);
        Assert.Equal(64, series.Steps.Count(s => s.Name.StartsWith("1a ", StringComparison.Ordinal)));
    }
}
