using Tpgc.Calibration.Runner;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Runner;

public class ReadInsertionTests
{
    private static readonly PatchInsertion ByTime = new(TimeSpan.FromSeconds(5), 0, TimeSpan.FromSeconds(5), 25);
    private static readonly PatchInsertion ByPatch = new(TimeSpan.Zero, 2, TimeSpan.FromSeconds(1), 10);

    [Fact]
    public void Time_insertion_runs_first_and_then_after_its_interval_patch_insertion_every_n_reads()
    {
        var now = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        var schedule = new ReadInsertion(ByTime, ByPatch, () => now);
        Assert.Equal([ByTime], schedule.Due());
        now = now.AddSeconds(2);
        Assert.Equal([ByPatch], schedule.Due());
        now = now.AddSeconds(2);
        Assert.Empty(schedule.Due());
        now = now.AddSeconds(2);
        Assert.Equal([ByTime, ByPatch], schedule.Due());
        Assert.Empty(new ReadInsertion(null, null).Due());
    }

    [Fact]
    public async Task An_insertion_is_a_full_field_grey_then_black_then_the_settle()
    {
        var shown = new List<PatchRequest>();
        var waits = new List<TimeSpan>();
        var schedule = new ReadInsertion(ByTime, null, strategy: CodeStrategy.Hdr20Codes);
        var like = new PatchRequest { R = 512, G = 512, B = 512, InputMax = 1023, Range = SignalRange.Limited, WindowPercent = 10, AplPercent = 20, Signal = SignalMode.Hdr10 };
        var ran = await schedule.RunAsync((p, _) => { shown.Add(p); return Task.CompletedTask; }, like, CancellationToken.None,
            (t, _) => { waits.Add(t); return Task.CompletedTask; });
        Assert.True(ran);
        Assert.Equal(2, shown.Count);
        Assert.All(shown, p => Assert.Equal((100, (int?)null), (p.WindowPercent, p.AplPercent)));
        Assert.Equal(284, shown[0].R); // The LG HDR20 table's 25% rung (10-bit limited).
        Assert.All(shown, p => Assert.True(p.PreserveHdrCalibration));
        Assert.Equal(64, shown[1].R);
        Assert.Equal([TimeSpan.FromSeconds(5), SeriesRunner.InsertionBlack, SeriesRunner.AfterInsertion], waits);
        Assert.False(await schedule.RunAsync((_, _) => Task.CompletedTask, like, CancellationToken.None, (_, _) => Task.CompletedTask));
    }
}
