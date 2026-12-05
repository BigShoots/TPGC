using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Runner;

public class ManualReadTests
{
    private static SeriesStep Grey(double level, bool white = false) => new()
    {
        Name = $"{level}%",
        Kind = SeriesStepKind.Greyscale,
        StimulusPercent = level,
        IsWhiteReference = white,
        Patch = new PatchRequest { R = level, G = level, B = level, InputMax = 100 },
    };

    private static SeriesStep Colour(string name, SeriesStepKind kind = SeriesStepKind.Primary, bool white = false) => new()
    {
        Name = name,
        Kind = kind,
        IsWhiteReference = white,
        Patch = new PatchRequest { R = 100, G = 0, B = 0, InputMax = 100 },
    };

    [Fact]
    public void Settle_counts_from_the_last_screen_change()
    {
        var changed = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
        var settle = TimeSpan.FromMilliseconds(1500);
        Assert.Equal(settle, ManualRead.SettleRemaining(settle, changed, changed));
        Assert.Equal(TimeSpan.FromMilliseconds(1000), ManualRead.SettleRemaining(settle, changed, changed.AddMilliseconds(500)));
        Assert.Equal(TimeSpan.Zero, ManualRead.SettleRemaining(settle, changed, changed.AddSeconds(2)));
        // Nothing shown yet, or no settle configured: no wait.
        Assert.Equal(TimeSpan.Zero, ManualRead.SettleRemaining(settle, null, changed));
        Assert.Equal(TimeSpan.Zero, ManualRead.SettleRemaining(TimeSpan.Zero, changed, changed));
        // A clock that steps back never waits longer than the full settle.
        Assert.Equal(settle, ManualRead.SettleRemaining(settle, changed, changed.AddSeconds(-5)));
    }

    [Fact]
    public void A_grey_read_before_any_white_reads_the_series_white_first()
    {
        var series = new[] { Grey(0), Grey(50), Grey(100, white: true) };
        Assert.Same(series[2], ManualRead.WhiteFirst(series[1], series, haveWhite: false));
        Assert.Same(series[2], ManualRead.WhiteFirst(series[0], series, haveWhite: false));
        Assert.Null(ManualRead.WhiteFirst(series[1], series, haveWhite: true));
        // The white itself needs no white first.
        Assert.Null(ManualRead.WhiteFirst(series[2], series, haveWhite: false));
    }

    [Fact]
    public void Without_a_flagged_reference_the_brightest_full_grey_is_the_white()
    {
        var series = new[] { Grey(0), Grey(50), Grey(100) };
        Assert.Same(series[2], ManualRead.WhiteFirst(series[1], series, haveWhite: false));
        Assert.True(ManualRead.IsWhite(series[2]));
        Assert.Null(ManualRead.WhiteFirst(series[1], [Grey(0), Grey(50)], haveWhite: false));
    }

    [Fact]
    public void A_colour_read_before_any_white_reads_the_reference_white_first()
    {
        var white = Colour("White", SeriesStepKind.Reference, white: true);
        var red = Colour("Red");
        Assert.Same(white, ManualRead.WhiteFirst(red, [white, red], haveWhite: false));
        Assert.Null(ManualRead.WhiteFirst(red, [white, red], haveWhite: true));
    }

    [Fact]
    public void Rows_sort_greys_by_level_and_colours_after_them_in_series_order()
    {
        var white = Colour("White", SeriesStepKind.Reference, white: true);
        var red = Colour("Red");
        var green = Colour("Green");
        var series = new[] { white, red, green };
        Assert.Equal(25, ManualRead.RowKey(Grey(25), series));
        Assert.Equal(1000, ManualRead.RowKey(white, series));
        Assert.Equal(1002, ManualRead.RowKey(green, series));
        Assert.Equal(1003, ManualRead.RowKey(Colour("Elsewhere"), series));
    }

    [Fact]
    public void A_continuous_sample_is_kept_only_when_the_selection_held_through_the_read()
    {
        var a = Grey(50);
        var b = Grey(60);
        Assert.True(ManualRead.StillCurrent(a, a, 3, 3));
        Assert.True(ManualRead.StillCurrent(null, null, 3, 3));
        Assert.False(ManualRead.StillCurrent(a, b, 3, 4));
        Assert.False(ManualRead.StillCurrent(a, null, 3, 4));
        Assert.False(ManualRead.StillCurrent(null, a, 3, 4));
        // Clicked away and back mid-read: the patch was re-shown, so the sample is mixed.
        Assert.False(ManualRead.StillCurrent(a, a, 3, 5));
    }
}
