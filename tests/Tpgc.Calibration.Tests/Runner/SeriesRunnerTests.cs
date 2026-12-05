using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Runner;

public class SeriesRunnerTests
{
    private sealed class FakeGenerator : IPatternGenerator
    {
        public List<string> Log { get; } = [];
        public int FailAtShow { get; set; } = -1;
        private int _shows;

        public GeneratorInfo Info { get; } = new("fake", "Fake", GeneratorCapabilities.WindowSize);
        public bool IsConnected { get; set; } = true;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
        {
            if (_shows++ == FailAtShow) throw new PatternGeneratorException("The patch was not shown.");
            Log.Add($"show {patch.R},{patch.G},{patch.B}");
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Log.Add("clear");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeMeter(FakeGenerator generator) : IMeter
    {
        public Queue<bool> Failures { get; } = new();
        public Action? BeforeRead { get; set; }
        public MeterInfo? Info { get; } = new("Fake", MeterKind.Colorimeter);
        public bool IsOpen { get; set; } = true;
        public Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Measurement> ReadAsync(CancellationToken cancellationToken = default)
        {
            BeforeRead?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (Failures.Count > 0 && Failures.Dequeue()) throw new MeterException("The reading failed.");
            generator.Log.Add("read");
            // The reading reports the level of the last patch, so order mistakes show up.
            var last = generator.Log.Last(entry => entry.StartsWith("show "));
            var level = double.Parse(last[5..].Split(',')[0]);
            return Task.FromResult(new Measurement(level, level, level));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static MeasurementSeries Greys(params int[] levels) => new()
    {
        Type = "greyscale",
        Steps = levels.Select(level => new SeriesStep
        {
            Name = $"{level}",
            Kind = SeriesStepKind.Greyscale,
            Patch = new PatchRequest { R = level, G = level, B = level },
        }).ToList(),
    };

    private static (SeriesRunner Runner, FakeGenerator Generator, FakeMeter Meter, List<TimeSpan> Delays) Create()
    {
        var generator = new FakeGenerator();
        var meter = new FakeMeter(generator);
        var delays = new List<TimeSpan>();
        var runner = new SeriesRunner(generator, meter, (time, _) =>
        {
            delays.Add(time);
            generator.Log.Add("wait");
            return Task.CompletedTask;
        });
        return (runner, generator, meter, delays);
    }

    [Fact]
    public async Task Each_step_is_shown_settled_and_read_in_order()
    {
        var (runner, generator, _, delays) = Create();
        var result = await runner.RunAsync(Greys(0, 128, 255));

        Assert.True(result.Completed);
        Assert.Null(result.Error);
        Assert.Equal([0.0, 128.0, 255.0], result.Readings.Select(r => r.Measurement.Y));
        Assert.Equal(
            ["show 0,0,0", "wait", "read", "show 128,128,128", "wait", "read", "show 255,255,255", "wait", "read", "clear"],
            generator.Log);
        Assert.All(delays, delay => Assert.Equal(TimeSpan.FromMilliseconds(500), delay));
    }

    [Fact]
    public async Task First_patch_gets_the_extra_settle_time()
    {
        var (runner, _, _, delays) = Create();
        await runner.RunAsync(Greys(10, 20), new SeriesRunOptions
        {
            SettleDelay = TimeSpan.FromSeconds(1),
            FirstPatchExtraDelay = TimeSpan.FromSeconds(3),
        });
        Assert.Equal([TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1)], delays);
    }

    [Fact]
    public async Task Black_is_shown_between_patches_when_asked()
    {
        var (runner, generator, _, _) = Create();
        await runner.RunAsync(Greys(50, 60), new SeriesRunOptions { BlackInsertion = TimeSpan.FromSeconds(2), ClearWhenDone = false });
        Assert.Equal(
            ["show 50,50,50", "wait", "read", "show 0,0,0", "wait", "show 60,60,60", "wait", "read"],
            generator.Log);
    }

    [Fact]
    public async Task A_failed_reading_is_tried_again()
    {
        var (runner, _, meter, _) = Create();
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(40));
        Assert.True(result.Completed);
        Assert.Equal(3, result.Readings[0].Attempts);
    }

    [Fact]
    public async Task Too_many_failed_readings_stop_the_run_and_keep_earlier_readings()
    {
        var (runner, generator, meter, _) = Create();
        meter.Failures.Enqueue(false);
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(10, 20, 30), new SeriesRunOptions { ReadRetries = 1 });
        Assert.False(result.Completed);
        Assert.False(result.Cancelled);
        Assert.Equal("The reading failed.", result.Error);
        Assert.Single(result.Readings);
        Assert.Equal("clear", generator.Log[^1]);
    }

    [Fact]
    public async Task A_generator_failure_stops_the_run()
    {
        var (runner, generator, _, _) = Create();
        generator.FailAtShow = 1;
        var result = await runner.RunAsync(Greys(10, 20));
        Assert.Equal("The patch was not shown.", result.Error);
        Assert.Single(result.Readings);
    }

    [Fact]
    public async Task Cancelling_returns_what_was_read_and_clears_the_patch()
    {
        var (runner, generator, meter, _) = Create();
        using var cancel = new CancellationTokenSource();
        var reads = 0;
        meter.BeforeRead = () =>
        {
            if (++reads == 2) cancel.Cancel();
        };
        var result = await runner.RunAsync(Greys(10, 20, 30), cancellationToken: cancel.Token);
        Assert.True(result.Cancelled);
        Assert.False(result.Completed);
        Assert.Single(result.Readings);
        Assert.Equal("clear", generator.Log[^1]);
    }

    [Fact]
    public async Task A_run_does_not_start_without_a_generator_or_a_meter()
    {
        var (runner, generator, meter, _) = Create();
        meter.IsOpen = false;
        Assert.Equal("The meter is not connected.", (await runner.RunAsync(Greys(10))).Error);
        meter.IsOpen = true;
        generator.IsConnected = false;
        var result = await runner.RunAsync(Greys(10));
        Assert.Equal("The pattern generator is not running.", result.Error);
        Assert.DoesNotContain(generator.Log, entry => entry.StartsWith("show "));
    }

    [Fact]
    public async Task Progress_reports_every_phase_of_every_step()
    {
        var (runner, _, _, _) = Create();
        var seen = new List<SeriesProgress>();
        await runner.RunAsync(Greys(10, 20), progress: new Immediate(seen.Add));
        Assert.Equal(8, seen.Count);
        Assert.Equal(
            [SeriesPhase.ShowingPatch, SeriesPhase.Settling, SeriesPhase.Reading, SeriesPhase.StepDone],
            seen.Take(4).Select(p => p.Phase));
        Assert.Equal(20, seen[^1].Reading!.Measurement.Y);
        Assert.All(seen, p => Assert.Equal(2, p.Count));
    }

    [Fact]
    public async Task A_grey_patch_is_inserted_after_every_so_many_patches()
    {
        var (runner, generator, _, _) = Create();
        await runner.RunAsync(Greys(100, 110, 120), new SeriesRunOptions
        {
            SettleDelay = TimeSpan.Zero,
            ClearWhenDone = false,
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 2, TimeSpan.FromSeconds(1), 50),
        });
        // 50 percent of 0..255 is code 128; it comes before the third patch only.
        Assert.Equal(
            ["show 100,100,100", "read", "show 110,110,110", "read", "show 128,128,128", "wait", "show 120,120,120", "read"],
            generator.Log);
    }

    [Fact]
    public async Task Dark_patches_are_read_several_times_and_averaged()
    {
        var (runner, generator, _, _) = Create();
        var result = await runner.RunAsync(Greys(2, 200), new SeriesRunOptions
        {
            SettleDelay = TimeSpan.Zero,
            ClearWhenDone = false,
            LowLightSamples = 3,
            LowLightTrigger = 5,
        });
        Assert.Equal(["show 2,2,2", "read", "read", "read", "show 200,200,200", "read"], generator.Log);
        Assert.Equal(2, result.Readings[0].Measurement.Y, 9);
        Assert.Equal(3, result.Readings[0].Attempts);
    }

    [Fact]
    public async Task The_pattern_delay_adds_to_the_settle_time()
    {
        var (runner, _, _, delays) = Create();
        await runner.RunAsync(Greys(10), new SeriesRunOptions { SettleDelay = TimeSpan.FromSeconds(1), PatternDelay = TimeSpan.FromSeconds(2) });
        Assert.Equal([TimeSpan.FromSeconds(3)], delays);
    }

    [Fact]
    public async Task A_stabilization_patch_stays_up_after_the_run()
    {
        var (runner, generator, _, _) = Create();
        await runner.RunAsync(Greys(10), new SeriesRunOptions
        {
            SettleDelay = TimeSpan.Zero,
            IdlePatch = like => SeriesRunner.Grey(like, 25) with { WindowPercent = 100 },
        });
        Assert.Equal(["show 10,10,10", "read", "show 64,64,64"], generator.Log);
    }

    [Fact]
    public void Grey_levels_follow_the_code_range()
    {
        var limited10 = new PatchRequest { R = 0, G = 0, B = 0, InputMax = 1023, Range = SignalRange.Limited };
        Assert.Equal(64, SeriesRunner.Grey(limited10, 0).R);
        Assert.Equal(940, SeriesRunner.Grey(limited10, 100).R);
        Assert.Equal(255, SeriesRunner.Grey(new PatchRequest { R = 0, G = 0, B = 0 }, 100).R);
    }

    private static DriftAnchorSchedule AnchorSteps(int everyPatches) => new(
        [new SeriesStep { Name = "Anchor W", Patch = new PatchRequest { R = 900, G = 900, B = 900 } },
         new SeriesStep { Name = "Anchor R", Patch = new PatchRequest { R = 901, G = 0, B = 0 } }],
        TimeSpan.Zero, everyPatches);

    [Fact]
    public async Task Drift_anchors_are_read_at_the_start_when_due_and_at_the_end()
    {
        var (runner, generator, _, _) = Create();
        var result = await runner.RunAsync(Greys(1, 2, 3, 4, 5), new SeriesRunOptions { Anchors = AnchorSteps(2) });

        Assert.True(result.Completed);
        Assert.Equal(["start", "mid", "mid", "end"], result.Anchors.Select(a => a.Label));
        Assert.All(result.Anchors, a => Assert.Equal([900.0, 901.0], a.Readings.Select(m => m.Y)));
        // Anchors after the 2nd and 4th patches, never after the last one (the end anchor follows).
        var shows = generator.Log.Where(e => e.StartsWith("show ")).Select(e => e[5..].Split(',')[0]).ToList();
        Assert.Equal(["900", "901", "1", "2", "900", "901", "3", "4", "900", "901", "5", "900", "901"], shows);
        Assert.Equal([1.0, 2, 3, 4, 5], result.Readings.Select(r => r.Measurement.Y));
        Assert.True(result.Readings.Zip(result.Readings.Skip(1)).All(p => p.First.At <= p.Second.At));
    }

    [Fact]
    public async Task A_failed_anchor_is_skipped_without_ending_the_run()
    {
        var (runner, _, meter, _) = Create();
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(true);

        var result = await runner.RunAsync(Greys(1, 2), new SeriesRunOptions { Anchors = AnchorSteps(0) });

        Assert.True(result.Completed);
        Assert.Equal(["end"], result.Anchors.Select(a => a.Label));
    }

    private sealed class Immediate(Action<SeriesProgress> action) : IProgress<SeriesProgress>
    {
        public void Report(SeriesProgress value) => action(value);
    }
}
