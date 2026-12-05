using System.Linq;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class ColorAveragesTests
{
    private static ColorPoint Point(string name, SeriesStepKind kind, double tx, double ty, double mx, double my, double y, double? de) => new()
    {
        Name = name,
        Kind = kind,
        Target = new Chromaticity(tx, ty),
        MeasuredChromaticity = new Chromaticity(mx, my),
        Measured = new Chromaticity(mx, my).ToXyz(y),
        DeltaE = de,
    };

    [Fact]
    public void Saturation_sweep_is_grouped_by_colour_with_an_overall_row()
    {
        var report = new ColorReport
        {
            Points =
            [
                Point("Red 50%", SeriesStepKind.Saturation, 0.5, 0.3, 0.51, 0.31, 20, 1),
                Point("Red 100%", SeriesStepKind.Saturation, 0.64, 0.33, 0.62, 0.33, 40, 3),
                Point("Green 100%", SeriesStepKind.Saturation, 0.3, 0.6, 0.3, 0.6, 140, 0.5),
            ],
        };
        var rows = ColorAverages.Compute(report);
        Assert.Equal(["Red", "Green", "Overall"], rows.Select(r => r.Group));
        var red = rows[0];
        Assert.Equal(2, red.Count);
        Assert.Equal(2, red.AverageDeltaE!.Value, 6);
        Assert.Equal(3, red.MaxDeltaE!.Value, 6);
        Assert.Equal(0.015, red.AverageDx!.Value, 6);
        Assert.Equal(0.005, red.AverageDy!.Value, 6);
        Assert.Equal(30, red.AverageLuminance!.Value, 6);
        Assert.True(rows[2].IsTotal);
        Assert.Equal(3, rows[2].Count);
    }

    [Fact]
    public void Other_series_get_one_average_row()
    {
        var report = new ColorReport
        {
            Points =
            [
                Point("Dark skin", SeriesStepKind.ColorChecker, 0.4, 0.35, 0.41, 0.35, 10, 2),
                Point("Light skin", SeriesStepKind.ColorChecker, 0.38, 0.35, 0.38, 0.35, 35, null),
            ],
        };
        var rows = ColorAverages.Compute(report);
        var row = Assert.Single(rows);
        Assert.Equal("Average", row.Group);
        Assert.Equal(1, row.Count);
        Assert.Equal(22.5, row.AverageLuminance!.Value, 6);
    }

    [Fact]
    public void Empty_report_has_no_rows() => Assert.Empty(ColorAverages.Compute(new ColorReport()));
}
