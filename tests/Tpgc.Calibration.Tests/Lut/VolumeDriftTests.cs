using Tpgc.Calibration.Lut;

namespace Tpgc.Calibration.Tests.Lut;

public class VolumeDriftTests
{
    // Anchors are raw readings, so they carry the display black on top of the primary.
    private static DriftAnchor Anchor(double seconds, double gain, double black = 0) => new(
        seconds,
        [95.047 * gain + black, 100 * gain + black, 108.883 * gain + black],
        [41.24 * gain + black, 21.26 * gain + black, 1.93 * gain + black],
        [35.76 * gain + black, 71.52 * gain + black, 11.92 * gain + black],
        [18.05 * gain + black, 7.22 * gain + black, 95.05 * gain + black]);

    [Fact]
    public void A_uniform_dimming_is_scaled_back_to_the_first_anchor()
    {
        var anchors = new[] { Anchor(0, 1.0), Anchor(100, 0.9) };
        // Halfway the display is at 95%: a 50-unit reading of the time is 52.63 at the start.
        var c = VolumeDrift.Correct([20, 50, 30], [0, 0, 0], 50, anchors);
        Assert.Equal(50 / 0.95, c[1], 6);
        Assert.Equal(20 / 0.95, c[0], 6);
    }

    [Fact]
    public void Black_is_taken_off_before_the_correction_and_put_back()
    {
        var anchors = new[] { Anchor(0, 1.0, 0.1), Anchor(10, 0.5, 0.1) };
        var black = new[] { 0.1, 0.1, 0.1 };
        var c = VolumeDrift.Correct([10.1, 10.1, 10.1], black, 10, anchors);
        Assert.Equal(20.1, c[1], 6);
    }

    [Fact]
    public void One_anchor_changes_nothing()
    {
        var c = VolumeDrift.Correct([1, 2, 3], [0, 0, 0], 5, [Anchor(0, 1)]);
        Assert.Equal([1.0, 2, 3], c);
    }

    [Theory]
    [InlineData(-5, 0, 0, 0)]
    [InlineData(150, 100, 200, 0.5)]
    [InlineData(500, 200, 200, 0)]
    public void Readings_use_the_anchors_around_their_time(double t, double a, double b, double f)
    {
        var (first, second, fraction) = VolumeDrift.Bracket([Anchor(200, 1), Anchor(0, 1), Anchor(100, 1)], t);
        Assert.Equal(a, first.Seconds);
        Assert.Equal(b, second.Seconds);
        Assert.Equal(f, fraction, 9);
    }

    [Fact]
    public void All_readings_are_corrected_against_the_measured_black()
    {
        var readings = new List<(LutReading, double)>
        {
            (new LutReading("0/0/0", 0.05, 0.05, 0.05), 0),
            (new LutReading("50/50/50", 9.05, 9.05, 9.05), 100),
        };
        var (output, summary) = VolumeDrift.CorrectAll(readings, [Anchor(0, 1.0, 0.05), Anchor(100, 0.9, 0.05)]);
        Assert.Equal(0.05, output[0].Y, 6);
        Assert.Equal(0.05 + 9.0 / 0.9, output[1].Y, 6);
        Assert.True(summary.Enabled);
        Assert.Equal(2, summary.Anchors);
        Assert.Equal(-10, summary.DeltaPercent, 1);
        Assert.Contains("2 anchors", summary.Describe());
    }

    [Theory]
    [InlineData("hybrid", true)]
    [InlineData("lattice", true)]
    [InlineData("skeleton", true)]
    [InlineData("matrix", false)]
    public void Only_volume_profiles_take_anchors(string method, bool expected) =>
        Assert.Equal(expected, VolumeDrift.AppliesTo(method));
}
