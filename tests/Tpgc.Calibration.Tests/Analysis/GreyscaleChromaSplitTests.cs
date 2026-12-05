using System.Linq;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class GreyscaleChromaSplitTests
{
    private static GreyscaleInput Grey(double level, double y) => new(level, Illuminants.D65.ToXyz(y));

    [Fact]
    public void With_gamma_a_neutral_grey_that_is_too_dark_has_no_colour_part()
    {
        var target = new GreyscaleTarget { Curve = GreyscaleCurve.Power, Gamma = 2.4, Reference = GreyReference.AbsoluteWithGamma, Formula = DeltaEFormula.De2000 };
        var report = GreyscaleAnalysis.Analyze([Grey(0, 0), Grey(50, 15), Grey(100, 100)], target);
        var mid = report.Points.Single(p => p.StimulusPercent == 50);
        Assert.True(mid.DeltaE > 1);
        Assert.NotNull(mid.DeltaEChroma);
        Assert.True(mid.DeltaEChroma < 0.01);
    }

    [Fact]
    public void Without_gamma_there_is_no_split()
    {
        var target = new GreyscaleTarget { Curve = GreyscaleCurve.Power, Gamma = 2.4, Reference = GreyReference.AbsoluteWithoutGamma };
        var report = GreyscaleAnalysis.Analyze([Grey(0, 0), Grey(50, 15), Grey(100, 100)], target);
        Assert.All(report.Points, p => Assert.Null(p.DeltaEChroma));
    }
}
