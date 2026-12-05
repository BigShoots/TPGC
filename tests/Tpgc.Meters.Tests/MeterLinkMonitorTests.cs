using Tpgc.Meters;
using Xunit;

namespace Tpgc.Meters.Tests;

public class MeterLinkMonitorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Two_drops_within_the_window_are_unstable_and_old_drops_age_out()
    {
        var monitor = new MeterLinkMonitor();
        int changes = 0;
        monitor.Changed += () => changes++;
        monitor.Record("The measurement tool stopped", T0);
        Assert.False(monitor.IsUnstable(T0));
        monitor.Record("No answer", T0.AddMinutes(4));
        Assert.True(monitor.IsUnstable(T0.AddMinutes(4)));
        Assert.Contains("2 times", monitor.Describe(T0.AddMinutes(4)));
        Assert.Contains("No answer", monitor.Describe(T0.AddMinutes(4)));
        // The first drop leaves the 10 minute window.
        Assert.False(monitor.IsUnstable(T0.AddMinutes(11)));
        Assert.Equal(1, monitor.RecentDrops(T0.AddMinutes(11)));
        monitor.Reset();
        Assert.Equal(0, monitor.RecentDrops(T0.AddMinutes(11)));
        Assert.Equal("", monitor.Describe(T0));
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Only_lost_links_count()
    {
        Assert.True(MeterLinkMonitor.IsLinkFailure(new MeterProcessExitedException("gone", null)));
        Assert.True(MeterLinkMonitor.IsLinkFailure(new MeterTimeoutException("slow")));
        Assert.False(MeterLinkMonitor.IsLinkFailure(new MeterReadFailedException("bad reading")));
        Assert.False(MeterLinkMonitor.IsLinkFailure(new OperationCanceledException()));
    }
}
