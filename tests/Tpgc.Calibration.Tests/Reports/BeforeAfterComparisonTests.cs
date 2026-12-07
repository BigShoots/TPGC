using System.Linq;
using Tpgc.Calibration.Reports;
using Xunit;

namespace Tpgc.Calibration.Tests.Reports;

public class BeforeAfterComparisonTests
{
    private static ComparisonItem Grey(string step, double? value) =>
        new("Greyscale", step, value, !BeforeAfterComparison.IsBlackStep(step));

    [Fact]
    public void Pairs_steps_by_name_in_post_cal_order()
    {
        var before = new[] { Grey("100", 4.0), Grey("0", 9.0), Grey("50", 2.0) };
        var after = new[] { Grey("0", 1.0), Grey("50", 0.5), Grey("100", 0.8) };

        var pairs = BeforeAfterComparison.Pair(before, after);

        Assert.Equal(["0", "50", "100"], pairs.Select(p => p.Label));
        Assert.Equal([9.0, 2.0, 4.0], pairs.Select(p => p.Before!.Value));
        Assert.Equal([1.0, 0.5, 0.8], pairs.Select(p => p.After!.Value));
    }

    [Fact]
    public void Pairs_only_within_a_series()
    {
        var before = new[] { new ComparisonItem("ColorChecker", "White", 3.0), new ComparisonItem("Sat Sweep", "White", 5.0) };
        var after = new[] { new ComparisonItem("ColorChecker", "White", 0.4), new ComparisonItem("Sat Sweep", "White", 0.6) };

        var pairs = BeforeAfterComparison.Pair(before, after);

        Assert.Equal(3.0, pairs[0].Before);
        Assert.Equal(5.0, pairs[1].Before);
    }

    [Fact]
    public void Keeps_steps_only_one_side_measured()
    {
        var before = new[] { Grey("10", 3.0), Grey("20", 2.5), new ComparisonItem("Other", "x", 1.0) };
        var after = new[] { Grey("10", 0.7), Grey("30", 0.9) };

        var pairs = BeforeAfterComparison.Pair(before, after);

        Assert.Equal(["10", "30", "20", "x"], pairs.Select(p => p.Label));
        Assert.Null(pairs[1].Before);
        Assert.Null(pairs[2].After);
        Assert.Equal(2.5, pairs[2].Before);
    }

    [Fact]
    public void Repeated_names_pair_in_order()
    {
        var before = new[] { new ComparisonItem("S", "Grey", 1.0), new ComparisonItem("S", "Grey", 2.0) };
        var after = new[] { new ComparisonItem("S", "Grey", 0.1), new ComparisonItem("S", "Grey", 0.2) };

        var pairs = BeforeAfterComparison.Pair(before, after);

        Assert.Equal(2, pairs.Count);
        Assert.Equal([1.0, 2.0], pairs.Select(p => p.Before!.Value));
    }

    [Fact]
    public void Without_a_pre_cal_every_pair_has_no_before()
    {
        var pairs = BeforeAfterComparison.Pair(null, [Grey("50", 0.5)]);

        var only = Assert.Single(pairs);
        Assert.Null(only.Before);
        var summary = BeforeAfterComparison.Summarize(pairs);
        Assert.Null(summary.AverageBefore);
        Assert.Equal("Avg 0.50   Max 0.50", summary.Text(hasBefore: false));
    }

    [Fact]
    public void Summary_leaves_out_the_black_step_and_unmeasured_patches_as_the_report_does()
    {
        var before = new[] { Grey("0", 20.0), Grey("50", 2.0), Grey("100", 4.0) };
        var after = new[] { Grey("0", 10.0), Grey("50", 0.5), Grey("100", null) };

        var summary = BeforeAfterComparison.Summarize(BeforeAfterComparison.Pair(before, after));

        Assert.Equal(3.0, summary.AverageBefore!.Value, 9);
        Assert.Equal(4.0, summary.MaxBefore);
        Assert.Equal(0.5, summary.AverageAfter);
        Assert.Equal(0.5, summary.MaxAfter);
        Assert.Equal("Avg 3.00 → 0.50   Max 4.00 → 0.50", summary.Text(hasBefore: true));
    }

    [Fact]
    public void Swatch_comes_from_either_side()
    {
        var pairs = BeforeAfterComparison.Pair([new ComparisonItem("C", "Red", 2, Swatch: "#FF0000")], [new ComparisonItem("C", "Red", 1)]);
        Assert.Equal("#FF0000", pairs[0].Swatch);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("0%", true)]
    [InlineData("2.5", false)]
    [InlineData("100", false)]
    [InlineData("Dark Skin", false)]
    public void Black_step_is_the_zero_percent_step(string label, bool black) =>
        Assert.Equal(black, BeforeAfterComparison.IsBlackStep(label));
}
