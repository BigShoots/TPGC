using Tpgc.Calibration.Runner;
using Xunit;

namespace Tpgc.Calibration.Tests.Runner;

public class MeasurementActivityTests
{
    [Fact]
    public void Tracks_each_page_once_and_names_them()
    {
        var activity = new MeasurementActivity();
        var changes = 0;
        activity.Changed += () => changes++;
        Assert.False(activity.IsMeasuring);

        activity.Set("calibration", true, "Calibration");
        activity.Set("calibration", true, "Calibration");
        activity.Set("lut", true, "3D LUT");
        Assert.True(activity.IsMeasuring);
        Assert.Equal("Calibration and 3D LUT", activity.Describe());
        Assert.Equal(2, changes);

        activity.Set("calibration", false, "Calibration");
        activity.Set("calibration", false, "Calibration");
        Assert.Equal("3D LUT", activity.Describe());
        activity.Set("lut", false, "3D LUT");
        Assert.False(activity.IsMeasuring);
        Assert.Equal("", activity.Describe());
        Assert.Equal(4, changes);
    }

    [Fact]
    public async Task Stop_all_asks_every_run_then_waits_for_them_to_end()
    {
        var activity = new MeasurementActivity();
        var stopped = new List<string>();
        activity.Set("calibration", true, "Calibration", () => stopped.Add("calibration"));
        activity.Set("profiling", true, "Display Profiling", () => throw new ObjectDisposedException("run"));
        activity.Set("meter", true, "Meter Profiling");

        Assert.Equal(2, activity.StopAll());
        Assert.Equal(["calibration"], stopped);

        Assert.False(await activity.WaitUntilIdleAsync(TimeSpan.FromMilliseconds(150)));
        activity.Set("calibration", false, "Calibration");
        activity.Set("profiling", false, "Display Profiling");
        var idle = activity.WaitUntilIdleAsync(TimeSpan.FromSeconds(10));
        activity.Set("meter", false, "Meter Profiling");
        Assert.True(await idle);
    }
}
