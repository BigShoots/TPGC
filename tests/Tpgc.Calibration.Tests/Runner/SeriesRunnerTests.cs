using Tpgc.Calibration.Profiling;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Runner;

public class SeriesRunnerTests
{
    private sealed class FakeGenerator : IPatternGenerator
    {
        public List<string> Log { get; } = [];
        public List<PatchRequest> Patches { get; } = [];
        public int FailAtShow { get; set; } = -1;
        private int _shows;

        public GeneratorInfo Info { get; set; } = new("fake", "Fake", GeneratorCapabilities.WindowSize);
        public bool IsConnected { get; set; } = true;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
        {
            if (_shows++ == FailAtShow) throw new PatternGeneratorException("The patch was not shown.");
            Patches.Add(patch);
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

    /// <summary>A plain meter: no time limit, no restart. It stays open after a failed reading.</summary>
    private class FakeMeter(FakeGenerator generator) : IMeter
    {
        protected FakeGenerator Generator { get; } = generator;
        public Queue<bool> Failures { get; } = new();
        public Action? BeforeRead { get; set; }

        /// <summary>Replaces the reading of a patch level, for zero and dim readings.</summary>
        public Func<double, Measurement?>? Respond { get; set; }

        public MeterInfo? Info { get; } = new("Fake", MeterKind.Colorimeter);
        public bool IsOpen { get; set; } = true;
        public virtual Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public virtual Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Measurement> ReadAsync(CancellationToken cancellationToken = default) => Read(null, cancellationToken);

        protected Task<Measurement> Read(TimeSpan? timeout, CancellationToken cancellationToken)
        {
            BeforeRead?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsOpen) throw new MeterException("The meter is not open.");
            if (Failures.Count > 0 && Failures.Dequeue())
            {
                OnFailure();
                throw new MeterException("The reading failed.");
            }
            Generator.Log.Add(timeout is { } limit ? $"read {limit.TotalSeconds:0}s" : "read");
            // The reading reports the level of the last patch, so order mistakes show up.
            var last = Generator.Log.Last(entry => entry.StartsWith("show "));
            var level = double.Parse(last[5..].Split(',')[0]);
            return Task.FromResult(Respond?.Invoke(level) ?? new Measurement(level, level, level));
        }

        protected virtual void OnFailure() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A meter like spotread: readings with a time limit, a failed reading ends the session, and it can be reopened.</summary>
    private sealed class FakeSeriesMeter(FakeGenerator generator) : FakeMeter(generator), ISeriesMeter
    {
        public MeterSettings? Settings { get; private set; } = new() { DisplayType = "l" };
        public bool CanRestartUnattended { get; set; } = true;
        public int FailOpens { get; set; }

        public override Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailOpens > 0)
            {
                FailOpens--;
                Generator.Log.Add("open failed");
                throw new MeterException("No device found.");
            }
            Settings = settings;
            IsOpen = true;
            Generator.Log.Add($"open {settings.Integration}");
            return Task.CompletedTask;
        }

        public override Task CloseAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = false;
            Generator.Log.Add("close");
            return Task.CompletedTask;
        }

        protected override void OnFailure() => IsOpen = false;

        public Task<Measurement> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => Read(timeout, cancellationToken);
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

    /// <summary>Greys with relative targets (level / 255), as an SDR greyscale has.</summary>
    private static MeasurementSeries TargetGreys(params int[] levels) => new()
    {
        Type = "greyscale",
        Steps = levels.Select(level => new SeriesStep
        {
            Name = $"{level}",
            Kind = SeriesStepKind.Greyscale,
            TargetRelativeLuminance = level / 255.0,
            Patch = new PatchRequest { R = level, G = level, B = level },
        }).ToList(),
    };

    private static readonly SeriesRunOptions Quick = new() { SettleDelay = TimeSpan.Zero, FirstPatchExtraDelay = TimeSpan.Zero, ClearWhenDone = false };

    private static (SeriesRunner Runner, FakeGenerator Generator, FakeMeter Meter, List<TimeSpan> Delays) Create()
    {
        var generator = new FakeGenerator();
        var meter = new FakeMeter(generator);
        return (Runner(generator, meter, out var delays), generator, meter, delays);
    }

    private static (SeriesRunner Runner, FakeGenerator Generator, FakeSeriesMeter Meter, List<TimeSpan> Delays) CreateSeries()
    {
        var generator = new FakeGenerator();
        var meter = new FakeSeriesMeter(generator);
        return (Runner(generator, meter, out var delays), generator, meter, delays);
    }

    private static SeriesRunner Runner(FakeGenerator generator, IMeter meter, out List<TimeSpan> delays)
    {
        var waits = new List<TimeSpan>();
        delays = waits;
        return new SeriesRunner(generator, meter, (time, _) =>
        {
            waits.Add(time);
            generator.Log.Add("wait");
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Pq_checker_greys_store_the_same_code_the_generator_received()
    {
        var (runner, generator, _, _) = Create();
        var options = new SeriesOptions { Signal=SignalMode.Hdr10, Type=SeriesType.Colors, Gamma=TargetGamma.St2084, BitDepth=10, MaxLuminance=1000 };
        var series = SeriesBuilder.Build(options);
        var actual = SeriesBuilder.Build(options with { TargetWhiteNits=400 });
        var name = ColorCheckerPatches.ClassicNeutrals.First().Name;
        var grey = actual.Steps.First(s=>s.Name==name);
        var result = await runner.RunAsync(series,new SeriesRunOptions { ResolveWhite = _ => new Dictionary<string,SeriesStep>{{name,grey}} });
        Assert.True(result.Completed);
        Assert.NotEqual(series.Steps.First(s=>s.Name==name).Patch,grey.Patch);
        Assert.Equal(grey.Patch,result.Readings.First(r=>r.Step.Name==name).Step.Patch);
        Assert.Contains(grey.Patch,generator.Patches);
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
        // The default settle is one second; the first patch gets two seconds more.
        Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)], delays);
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
    public async Task A_step_with_a_longer_settle_of_its_own_uses_it_without_the_first_patch_extra()
    {
        var (runner, _, _, delays) = Create();
        var series = Greys(10, 20, 30);
        series = series with
        {
            Steps =
            [
                series.Steps[0] with { SettleOverride = TimeSpan.FromSeconds(6) },
                series.Steps[1] with { SettleOverride = TimeSpan.FromMilliseconds(500) },
                series.Steps[2] with { SettleOverride = TimeSpan.FromMilliseconds(3200) },
            ],
        };
        await runner.RunAsync(series, new SeriesRunOptions { SettleDelay = TimeSpan.FromSeconds(1), PatternDelay = TimeSpan.FromSeconds(1) });
        // A shorter override than the run's settle delay is ignored.
        Assert.Equal([TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(4200)], delays);
    }

    [Fact]
    public void The_lg_autocal_ladder_settles_longer_on_its_top_and_dark_rungs()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), SeriesBuilder.LgAutoCalSettle(100));
        Assert.Equal(TimeSpan.FromSeconds(6), SeriesBuilder.LgAutoCalSettle(2.5));
        Assert.Equal(TimeSpan.FromSeconds(6), SeriesBuilder.LgAutoCalSettle(10));
        Assert.Equal(TimeSpan.FromMilliseconds(3200), SeriesBuilder.LgAutoCalSettle(25));
        Assert.Null(SeriesBuilder.LgAutoCalSettle(0));
        Assert.Null(SeriesBuilder.LgAutoCalSettle(50));
        Assert.Null(SeriesBuilder.LgAutoCalSettle(109));

        var ladder = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Lg26 });
        Assert.Equal(TimeSpan.FromSeconds(6), ladder.Steps.First(s => s.NominalPercent is > 0 and <= 10).SettleOverride);
        Assert.Equal(TimeSpan.FromSeconds(3), ladder.Steps.First(s => s.NominalPercent == 100).SettleOverride);
        Assert.Null(ladder.Steps.First(s => s.NominalPercent == 0).SettleOverride);
        // Only the SDR ladder has them.
        Assert.All(SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points21 }).Steps, s => Assert.Null(s.SettleOverride));
        Assert.All(SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Lg26, Signal = SignalMode.Hdr10, BitDepth = 10, Range = SignalRange.Limited, Gamma = TargetGamma.St2084 }).Steps,
            s => Assert.Null(s.SettleOverride));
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
    public async Task Black_between_limited_range_patches_is_the_limited_black_code()
    {
        var (runner, generator, _, _) = Create();
        var greys = Greys(50, 60);
        var series = new MeasurementSeries
        {
            Type = greys.Type,
            Steps = greys.Steps.Select(step => new SeriesStep
            {
                Name = step.Name, Kind = step.Kind, Patch = step.Patch with { Range = SignalRange.Limited },
            }).ToList(),
        };
        await runner.RunAsync(series, new SeriesRunOptions { BlackInsertion = TimeSpan.FromSeconds(2), ClearWhenDone = false });
        Assert.Contains("show 16,16,16", generator.Log);
        Assert.DoesNotContain("show 0,0,0", generator.Log);
    }

    [Fact]
    public async Task A_failed_reading_of_an_open_meter_is_shown_and_read_again()
    {
        var (runner, generator, meter, _) = Create();
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(40), Quick);
        Assert.True(result.Completed);
        Assert.Equal(2, result.Readings[0].Attempts);
        Assert.Equal(["show 40,40,40", "show 40,40,40", "read"], generator.Log);
    }

    [Fact]
    public async Task A_second_failure_of_the_same_patch_stops_the_run_and_keeps_earlier_readings()
    {
        var (runner, generator, meter, _) = Create();
        meter.Failures.Enqueue(false);
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(10, 20, 30));
        Assert.False(result.Completed);
        Assert.False(result.Cancelled);
        Assert.Contains("retry did not complete for 20", result.Error);
        Assert.Contains("The reading failed.", result.Error);
        Assert.Single(result.Readings);
        Assert.Equal("clear", generator.Log[^1]);
    }

    [Fact]
    public async Task A_stalled_reading_restarts_the_meter_shows_the_patch_again_and_reads_with_twice_the_time()
    {
        var (runner, generator, meter, _) = CreateSeries();
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(200), Quick);

        Assert.True(result.Completed);
        Assert.Equal(2, result.Readings[0].Attempts);
        // 200 of 255 is above 20 %: 10 s, doubled for the reading on the new session.
        Assert.Equal(["show 200,200,200", "close", "open Off", "show 200,200,200", "read 20s"], generator.Log);
    }

    [Fact]
    public async Task A_run_recovers_at_most_the_allowed_number_of_stalls()
    {
        var (runner, _, meter, _) = CreateSeries();
        meter.Failures.Enqueue(false);
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(false);
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(10, 20, 30), Quick with { MaxRecoveries = 1 });

        Assert.False(result.Completed);
        Assert.Equal(2, result.Readings.Count);
        Assert.Contains("stall 2, after 1 recoveries", result.Error);
    }

    [Fact]
    public async Task Five_recoveries_are_allowed_by_default()
    {
        var (runner, _, meter, _) = CreateSeries();
        for (var i = 0; i < 5; i++)
        {
            meter.Failures.Enqueue(true);
            meter.Failures.Enqueue(false);
        }
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(1, 2, 3, 4, 5, 6), Quick);

        Assert.Equal(5, result.Readings.Count);
        Assert.Contains("after 5 recoveries", result.Error);
    }

    [Fact]
    public async Task A_meter_that_cannot_be_restarted_stops_the_run()
    {
        var (runner, generator, meter, _) = CreateSeries();
        meter.CanRestartUnattended = false;
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(10), Quick);

        Assert.False(result.Completed);
        Assert.Contains("cannot be restarted unattended", result.Error);
        Assert.DoesNotContain("open Off", generator.Log);
    }

    [Fact]
    public async Task A_meter_that_does_not_come_back_stops_the_run_after_two_attempts()
    {
        var (runner, generator, meter, _) = CreateSeries();
        meter.Failures.Enqueue(true);
        meter.FailOpens = 2;
        var result = await runner.RunAsync(Greys(10), Quick);

        Assert.False(result.Completed);
        Assert.Contains("could not be restarted (No device found.)", result.Error);
        Assert.Equal(2, generator.Log.Count(e => e == "open failed"));
    }

    [Fact]
    public async Task A_failed_reading_after_the_restart_stops_the_run()
    {
        var (runner, _, meter, _) = CreateSeries();
        meter.Failures.Enqueue(true);
        meter.Failures.Enqueue(true);
        var result = await runner.RunAsync(Greys(10), Quick);

        Assert.False(result.Completed);
        Assert.Contains("retry did not complete for 10", result.Error);
    }

    [Fact]
    public async Task Each_reading_gets_the_time_limit_of_its_stimulus()
    {
        var (runner, generator, _, _) = CreateSeries();
        // 0 %, 3 %, 15.7 % and 50 % of the code range.
        await runner.RunAsync(Greys(0, 8, 40, 128), Quick);
        Assert.Equal(["read 90s", "read 70s", "read 20s", "read 10s"], generator.Log.Where(e => e.StartsWith("read")));
    }

    [Fact]
    public void Read_time_limits_follow_the_stimulus_and_long_colour_series_wait_longer()
    {
        static SeriesStep Step(double r, double g, double b, int inputMax = 255, SignalRange range = SignalRange.Full, double? stimulus = null) => new()
        {
            Name = "p",
            StimulusPercent = stimulus,
            Patch = new PatchRequest { R = r, G = g, B = b, InputMax = inputMax, Range = range },
        };
        var grey = new MeasurementSeries { Type = "greyscale", Steps = [] };
        Assert.Equal(TimeSpan.FromSeconds(90), SeriesRunner.ReadTimeout(Step(0, 0, 0, stimulus: 1), grey));
        Assert.Equal(TimeSpan.FromSeconds(70), SeriesRunner.ReadTimeout(Step(0, 0, 0, stimulus: 5), grey));
        Assert.Equal(TimeSpan.FromSeconds(20), SeriesRunner.ReadTimeout(Step(0, 0, 0, stimulus: 20), grey));
        Assert.Equal(TimeSpan.FromSeconds(10), SeriesRunner.ReadTimeout(Step(0, 0, 0, stimulus: 20.5), grey));

        // Colour series go by the highest drive code; limited range counts from code 64 of 1023.
        var colors = new MeasurementSeries { Type = "colors", Steps = [] };
        Assert.Equal(TimeSpan.FromSeconds(90), SeriesRunner.ReadTimeout(Step(64, 64, 64, 1023, SignalRange.Limited, stimulus: 80), colors));
        Assert.Equal(TimeSpan.FromSeconds(10), SeriesRunner.ReadTimeout(Step(255, 0, 0), colors));
        var profile = new MeasurementSeries { Type = "icc", Steps = Enumerable.Repeat(Step(255, 0, 0), 120).ToList() };
        Assert.Equal(TimeSpan.FromSeconds(30), SeriesRunner.ReadTimeout(Step(255, 0, 0), profile));
        Assert.Equal(TimeSpan.FromSeconds(70), SeriesRunner.ReadTimeout(Step(10, 0, 0), profile));
    }

    [Fact]
    public async Task An_all_zero_reading_of_a_lit_patch_is_shown_and_read_again()
    {
        var (runner, generator, meter, _) = Create();
        var zeros = 2;
        meter.Respond = level => level > 0 && zeros-- > 0 ? new Measurement(0, 0, 0) : null;
        var result = await runner.RunAsync(Greys(50), Quick with { SettleDelay = TimeSpan.FromSeconds(1) });

        Assert.Equal(50, result.Readings[0].Measurement.Y);
        Assert.False(result.Readings[0].MeasuredZero);
        Assert.Equal(3, result.Readings[0].Attempts);
        Assert.Equal(["show 50,50,50", "wait", "read", "show 50,50,50", "wait", "read", "show 50,50,50", "wait", "read"], generator.Log);
    }

    [Fact]
    public async Task A_persistent_zero_is_kept_as_a_measured_zero_without_chromaticity()
    {
        var (runner, generator, meter, _) = Create();
        meter.Respond = _ => new Measurement(-0.0, 0, 0);
        var result = await runner.RunAsync(Greys(50), Quick);

        var reading = Assert.Single(result.Readings);
        Assert.True(result.Completed);
        Assert.True(reading.MeasuredZero);
        Assert.Equal(1 + SeriesRunner.ZeroReadRetries, reading.Attempts);
        Assert.Equal(0, reading.Measurement.X + reading.Measurement.Y + reading.Measurement.Z);
        Assert.Equal(3, generator.Log.Count(e => e == "read"));
    }

    [Fact]
    public async Task A_zero_reading_of_black_is_accepted_at_once()
    {
        var (runner, generator, meter, _) = Create();
        meter.Respond = _ => new Measurement(0, 0, 0);
        var series = Greys(16);
        series = series with { Steps = [series.Steps[0] with { StimulusPercent = 0 }] };
        var result = await runner.RunAsync(series, Quick);
        var zeroCode = await Create().Runner.RunAsync(Greys(0), Quick);

        Assert.False(result.Readings[0].MeasuredZero);
        Assert.Equal(1, result.Readings[0].Attempts);
        Assert.Equal(1, zeroCode.Readings[0].Attempts);
        Assert.Single(generator.Log, e => e == "read");
    }

    [Fact]
    public void Only_exact_zeros_count_as_zero_readings()
    {
        Assert.True(SeriesRunner.IsExactZero(new Measurement(0, 0, 0)));
        Assert.False(SeriesRunner.IsExactZero(new Measurement(0, 0.0001, 0)));
        var black = new SeriesStep { Name = "Black", IsBlackReference = true, Patch = new PatchRequest { R = 16, G = 16, B = 16 } };
        Assert.False(SeriesRunner.DrivesLight(black));
        Assert.True(SeriesRunner.DrivesLight(black with { IsBlackReference = false }));
    }

    [Fact]
    public async Task Oled_black_is_stored_as_zero_and_the_raw_reading_is_kept()
    {
        var (runner, _, meter, _) = Create();
        meter.Respond = level => new Measurement(0.0004, level + 0.0005, 0.0006);
        var series = new MeasurementSeries
        {
            Type = "greyscale",
            Steps =
            [
                new SeriesStep { Name = "0%", Kind = SeriesStepKind.Greyscale, StimulusPercent = 0, TargetRelativeLuminance = 0, Patch = new PatchRequest { R = 16, G = 16, B = 16, Range = SignalRange.Limited } },
                new SeriesStep { Name = "50%", Kind = SeriesStepKind.Greyscale, StimulusPercent = 50, TargetRelativeLuminance = 0.2, Patch = new PatchRequest { R = 126, G = 126, B = 126 } },
            ],
        };

        var oled = await runner.RunAsync(series, Quick with { ZeroOledBlack = true });
        var black = oled.Readings[0];
        Assert.Equal(0, black.Measurement.Y);
        Assert.Equal(0, black.Measurement.X + black.Measurement.Z);
        Assert.Equal(16.0005, black.RawMeasurement!.Y, 9);
        Assert.Null(oled.Readings[1].RawMeasurement);
        Assert.Equal(126.0005, oled.Readings[1].Measurement.Y, 9);

        var lcd = await Create().Runner.RunAsync(series, Quick);
        Assert.Equal(16, lcd.Readings[0].Measurement.Y);
        Assert.Null(lcd.Readings[0].RawMeasurement);
    }

    [Fact]
    public void Oled_is_recognised_from_the_correction_file_name_and_only_a_zero_target_black_is_zeroed()
    {
        Assert.True(SeriesRunOptions.IsOledCorrection(Path.Combine("ccss", "WRGB_OLED_LG.ccss")));
        Assert.True(SeriesRunOptions.IsOledCorrection("QD-Oled_Generic.ccss"));
        Assert.False(SeriesRunOptions.IsOledCorrection(Path.Combine("oled", "LCD_White_LED.ccss")));
        Assert.False(SeriesRunOptions.IsOledCorrection(null));

        var step = new SeriesStep { Name = "Black", Patch = new PatchRequest { R = 0, G = 0, B = 0 }, TargetRelativeLuminance = 0 };
        Assert.True(SeriesRunner.IsOledBlackStep(step));
        Assert.False(SeriesRunner.IsOledBlackStep(step with { Patch = step.Patch with { R = 255 } }));
        Assert.False(SeriesRunner.IsOledBlackStep(step with { Patch = step.Patch with { B = 1 } }));
        Assert.True(SeriesRunner.IsOledBlackStep(step with { Name = "0", StimulusPercent = 0, TargetRelativeLuminance = null }));
        Assert.False(SeriesRunner.IsOledBlackStep(step with { TargetRelativeLuminance = 0.031 }));
        Assert.False(SeriesRunner.IsOledBlackStep(step with { Kind = SeriesStepKind.Reference }));
        Assert.False(SeriesRunner.IsOledBlackStep(step with { Name = "5%", StimulusPercent = 5 }));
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
    public async Task A_generator_failure_stops_the_run()
    {
        var (runner, generator, _, _) = Create();
        generator.FailAtShow = 1;
        var result = await runner.RunAsync(Greys(10, 20));
        Assert.Equal("The patch was not shown.", result.Error);
        Assert.Single(result.Readings);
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
    public async Task An_inserted_grey_is_cleared_to_black_and_the_patch_gets_extra_time()
    {
        var (runner, generator, _, delays) = Create();
        await runner.RunAsync(Greys(100, 110, 120), Quick with
        {
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 2, TimeSpan.FromSeconds(1), 50),
        });
        // 50 percent of 0..255 is code 128; it comes before the third patch only.
        Assert.Equal(
            ["show 100,100,100", "read", "show 110,110,110", "read",
             "show 128,128,128", "wait", "show 0,0,0", "wait", "show 120,120,120", "wait", "read"],
            generator.Log);
        Assert.Equal([TimeSpan.FromSeconds(1), SeriesRunner.InsertionBlack, SeriesRunner.AfterInsertion], delays);
        Assert.Equal(TimeSpan.FromMilliseconds(500), SeriesRunner.InsertionBlack);
        Assert.Equal(TimeSpan.FromMilliseconds(400), SeriesRunner.AfterInsertion);
    }

    [Fact]
    public async Task Hdr_black_is_measured_after_insertion_without_showing_the_same_patch_twice()
    {
        var (runner, generator, _, delays) = Create();
        var series = Greys(940, 64);
        series = series with
        {
            Steps = series.Steps.Select(step => step with
            {
                Patch = step.Patch with { Signal = SignalMode.Hdr10, InputMax = 1023, Range = SignalRange.Limited },
            }).ToList(),
        };
        var result = await runner.RunAsync(series, Quick with
        {
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 1, TimeSpan.FromSeconds(1), 10),
        });

        Assert.True(result.Completed);
        Assert.Equal([940, 64], result.Readings.Select(reading => reading.Measurement.Y));
        Assert.Equal([940, 152, 64], generator.Patches.Select(patch => patch.R));
        Assert.Equal([TimeSpan.FromSeconds(1), SeriesRunner.InsertionBlack, SeriesRunner.AfterInsertion], delays);
    }

    [Fact]
    public async Task Hdr_series_inserts_full_field_grey_at_the_configured_signal_level_before_restoring_the_measurement_window()
    {
        var (runner, generator, _, delays) = Create();
        var series = Greys(300, 400);
        series = series with
        {
            Steps = series.Steps.Select(step => step with
            {
                Patch = step.Patch with
                {
                    Signal = SignalMode.Hdr10, InputMax = 1023, Range = SignalRange.Limited,
                    WindowPercent = 10, MaxLuminance = 1000,
                },
            }).ToList(),
        };

        var result = await runner.RunAsync(series, Quick with
        {
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 1, TimeSpan.FromSeconds(1), 10),
            FullFieldInsertion = true,
        });

        const int grey = 152;
        Assert.True(result.Completed);
        Assert.Equal([300, grey, 64, 400], generator.Patches.Select(patch => patch.R));
        Assert.Equal([10, 100, 100, 10], generator.Patches.Select(patch => patch.WindowPercent));
        Assert.Equal([300, 400], result.Readings.Select(reading => reading.Measurement.Y));
        Assert.Equal(["show 300,300,300", "read", $"show {grey},{grey},{grey}", "wait",
            "show 64,64,64", "wait", "show 400,400,400", "wait", "read"], generator.Log);
        Assert.Equal([TimeSpan.FromSeconds(1), SeriesRunner.InsertionBlack, SeriesRunner.AfterInsertion], delays);
    }

    [Fact]
    public async Task A_timed_and_a_patch_insert_due_together_are_both_shown_in_the_same_step()
    {
        var (runner, generator, _, _) = Create();
        await runner.RunAsync(Greys(100, 110), Quick with
        {
            TimeInsertion = new PatchInsertion(TimeSpan.FromTicks(1), 0, TimeSpan.FromSeconds(5), 25),
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 1, TimeSpan.FromSeconds(1), 50),
        });
        Assert.Equal(
            ["show 100,100,100", "read",
             "show 64,64,64", "wait", "show 0,0,0", "wait",
             "show 128,128,128", "wait", "show 0,0,0", "wait",
             "show 110,110,110", "wait", "read"],
            generator.Log);
    }

    [Fact]
    public async Task Auto_cal_applies_both_insertions_before_the_first_read_and_restores_the_window()
    {
        var (runner, generator, _, delays) = Create();
        var series = Greys(255);
        var result = await runner.RunAsync(series, Quick with
        {
            TimeInsertion = new PatchInsertion(TimeSpan.FromSeconds(45), 0, TimeSpan.FromSeconds(5), 25),
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 1, TimeSpan.FromSeconds(1), 10),
            InsertionBeforeFirstRead = true,
            FullFieldInsertion = true,
        });

        Assert.True(result.Completed);
        Assert.Equal([64, 0, 26, 0, 255], generator.Patches.Select(p => p.R));
        Assert.Equal([100, 100, 100, 100, 10], generator.Patches.Select(p => p.WindowPercent));
        Assert.Equal([TimeSpan.FromSeconds(5), SeriesRunner.InsertionBlack, TimeSpan.FromSeconds(1),
            SeriesRunner.InsertionBlack, SeriesRunner.AfterInsertion], delays);
    }

    [Theory]
    [InlineData("10", null)]
    [InlineData("apl_18", 18)]
    public async Task Icc_full_field_insertions_leave_the_measurement_window_and_apl_intact(string patchSize, int? apl)
    {
        var (runner, generator, _, _) = Create();
        var category = IccCatalog.Category("windows-hdr");
        var series = IccMeasurement.ToSeries([new(1, 1, 1, "white"), new(0.5, 0.5, 0.5, "grey")],
            category, patchSize, 1000, "ICC");
        var result = await runner.RunAsync(series, Quick with
        {
            FullFieldInsertion = true,
            TimeInsertion = new PatchInsertion(TimeSpan.FromTicks(1), 0, TimeSpan.Zero, 25),
            PatchInsertion = new PatchInsertion(TimeSpan.Zero, 1, TimeSpan.Zero, 50),
        });

        Assert.True(result.Completed);
        Assert.Equal(new[] { 10, 100, 100, 100, 100, 10 }, generator.Patches.Select(p => p.WindowPercent));
        Assert.Equal(new int?[] { apl, null, null, null, null, apl }, generator.Patches.Select(p => p.AplPercent));
        Assert.All(generator.Patches, p => Assert.Equal(SignalMode.Hdr10, p.Signal));
        Assert.Equal(new[] { false, true, true, true, true, false }, generator.Patches.Select(p => p.PreserveHdrCalibration));
        Assert.Equal(2, result.Readings.Count);
    }

    [Theory]
    [InlineData(false, DvMapMode.Relative, 256, 3760)]
    [InlineData(true, DvMapMode.Relative, 0, 4095)]
    [InlineData(true, DvMapMode.Absolute, 256, 3760)]
    public void Dv_series_range_is_independent_of_link_depth(bool full, DvMapMode mode, int black, int white)
    {
        var series = SeriesBuilder.Build(new SeriesOptions
        {
            Signal = SignalMode.DolbyVision, DvMapMode = mode, DvFullRange = full, BitDepth = 8
        });
        Assert.Equal(black, series.Steps.Min(s => s.Patch.R));
        Assert.Equal(white, series.Steps.Max(s => s.Patch.R));
        Assert.All(series.Steps, s => Assert.Equal(4095, s.Patch.InputMax));
    }

    [Theory]
    [InlineData(SignalRange.Full,0)]
    [InlineData(SignalRange.Limited,256)]
    public async Task Dv_insertion_follows_range(SignalRange range, int code)
    {
        var (runner, generator, _, _) = Create();
        var dv = new PatchRequest { R = 0, G = 0, B = 0, InputMax = 4095, Signal = SignalMode.DolbyVision, Range = range };
        var series = new MeasurementSeries
        {
            Type = "colors",
            Signal = SignalMode.DolbyVision,
            Steps = [new SeriesStep { Name = "a", Patch = dv with { R = 3000, G = 3000, B = 3000 } }, new SeriesStep { Name = "b", Patch = dv with { R = 2000, G = 0, B = 0 } }],
        };
        await runner.RunAsync(series, Quick with { PatchInsertion = new PatchInsertion(TimeSpan.Zero, 1, TimeSpan.Zero, 0) });
        Assert.Contains($"show {code},{code},{code}", generator.Log);
    }

    [Fact]
    public async Task The_first_dolby_vision_white_of_a_greyscale_is_held_and_sent_again()
    {
        var (runner, generator, _, delays) = Create();
        var patch = new PatchRequest { R = 0, G = 0, B = 0, InputMax = 4095, Signal = SignalMode.DolbyVision };
        var series = new MeasurementSeries
        {
            Type = "greyscale",
            Signal = SignalMode.DolbyVision,
            Steps = new[] { (100, 3760), (0, 256), (50, 2008) }
                .Select(s => new SeriesStep { Name = $"{s.Item1}%", Kind = SeriesStepKind.Greyscale, NominalPercent = s.Item1, StimulusPercent = s.Item1, Patch = patch with { R = s.Item2, G = s.Item2, B = s.Item2 } })
                .ToList(),
        };
        await runner.RunAsync(series, Quick);
        Assert.Equal(["show 3760,3760,3760", "wait", "show 3760,3760,3760", "read"], generator.Log.Take(4));
        Assert.Equal([SeriesRunner.DvFirstWhiteHold], delays);
        Assert.Equal(TimeSpan.FromSeconds(5), SeriesRunner.DvFirstWhiteHold);

        // An HDR10 greyscale is not held.
        var (hdrRunner, hdrGenerator, _, _) = Create();
        await hdrRunner.RunAsync(series with { Signal = SignalMode.Hdr10 }, Quick);
        Assert.Equal(["show 3760,3760,3760", "read"], hdrGenerator.Log.Take(2));
    }

    [Fact]
    public async Task A_dim_hdr_profile_reading_of_a_bright_patch_is_shown_and_read_once_more()
    {
        var (runner, generator, meter, _) = Create();
        var patch = new PatchRequest { R = 0, G = 0, B = 0, InputMax = 1023, Signal = SignalMode.Hdr10 };
        var series = new MeasurementSeries
        {
            Type = "icc",
            Signal = SignalMode.Hdr10,
            Steps =
            [
                new SeriesStep { Name = "w", Patch = patch with { R = 1023, G = 1023, B = 1023 } },
                new SeriesStep { Name = "c", Patch = patch with { R = 800, G = 800, B = 700 } },
                new SeriesStep { Name = "d", Patch = patch with { R = 600, G = 1023, B = 1023 } },
            ],
        };
        var dimLeft = 1;
        meter.Respond = level =>
        {
            // One stale, dark frame for the bright patch; the 600 patch really is dim.
            if (level == 800 && dimLeft-- > 0) return new Measurement(10, 10, 10);
            return level == 600 ? new Measurement(5, 5, 5) : null;
        };
        var result = await runner.RunAsync(series, Quick);

        Assert.Equal(800, result.Readings[1].Measurement.Y);
        Assert.Equal(2, result.Readings[1].Attempts);
        // Below 65 % drive on one channel: not checked, even though it is dim.
        Assert.Equal(5, result.Readings[2].Measurement.Y);
        Assert.Equal(1, result.Readings[2].Attempts);
        Assert.Equal(2, generator.Log.Count(e => e == "show 800,800,700"));

        // SDR profiles are not checked.
        var (sdrRunner, _, sdrMeter, _) = Create();
        sdrMeter.Respond = level => level == 800 ? new Measurement(10, 10, 10) : null;
        var sdr = await sdrRunner.RunAsync(series with { Signal = SignalMode.Sdr }, Quick);
        Assert.Equal(1, sdr.Readings[1].Attempts);
        Assert.Equal(10, sdr.Readings[1].Measurement.Y);
    }

    [Fact]
    public void A_dim_profile_reading_is_judged_against_the_median_white()
    {
        var patch = new PatchRequest { R = 0, G = 0, B = 0, InputMax = 1023 };
        var series = new MeasurementSeries { Type = "icc", Signal = SignalMode.Hdr10, Steps = [] };
        SeriesReading White(double y) => new(0, new SeriesStep { Name = "w", Patch = patch with { R = 1000, G = 1000, B = 1000 } }, new Measurement(y, y, y), 1);
        var bright = new SeriesStep { Name = "b", Patch = patch with { R = 700, G = 700, B = 700 } };
        SeriesReading[] whites = [White(1000), White(10), White(900)];

        Assert.True(SeriesRunner.IsImplausiblyDimHdrProfileReading(series, bright, new Measurement(170, 170, 170), whites));
        Assert.False(SeriesRunner.IsImplausiblyDimHdrProfileReading(series, bright, new Measurement(190, 190, 190), whites));
        Assert.False(SeriesRunner.IsImplausiblyDimHdrProfileReading(series, bright, new Measurement(1, 1, 1), []));
    }

    [Fact]
    public async Task Dark_target_steps_are_read_once_in_low_light_integration_and_the_meter_goes_back_after()
    {
        var (runner, generator, meter, _) = CreateSeries();
        var result = await runner.RunAsync(TargetGreys(200, 3, 2), Quick with
        {
            LowLightIntegration = IntegrationMode.Aa,
            LowLightTrigger = 5,
            ExpectedWhiteLuminance = 300,
        });

        Assert.True(result.Completed);
        // 3/255 x 300 is 3.5 cd/m2, below the trigger; the switch happens before the patch is shown.
        Assert.Equal(
            ["show 200,200,200", "read 10s",
             "close", "open Aa", "show 3,3,3", "read 70s",
             "show 2,2,2", "read 90s",
             "close", "open Off"],
            generator.Log);
        Assert.Equal([IntegrationMode.Off, IntegrationMode.Aa, IntegrationMode.Aa], result.Readings.Select(r => r.Integration));
        Assert.All(result.Readings, r => Assert.Equal(1, r.Attempts));
        Assert.Equal(IntegrationMode.Off, meter.Settings!.Integration);
        Assert.Equal("l", meter.Settings.DisplayType);
    }

    [Fact]
    public async Task Without_a_known_white_only_zero_target_steps_use_low_light()
    {
        var (runner, generator, _, _) = CreateSeries();
        var result = await runner.RunAsync(TargetGreys(3, 0, 128), Quick with { LowLightIntegration = IntegrationMode.A });
        Assert.Equal([IntegrationMode.Off, IntegrationMode.A, IntegrationMode.Off], result.Readings.Select(r => r.Integration));
        Assert.Equal(["open A", "open Off"], generator.Log.Where(e => e.StartsWith("open")));
    }

    [Fact]
    public async Task Low_light_is_not_used_by_a_meter_that_cannot_restart_or_when_it_is_off()
    {
        var (runner, generator, meter, _) = CreateSeries();
        meter.CanRestartUnattended = false;
        await runner.RunAsync(TargetGreys(0, 1), Quick with { LowLightIntegration = IntegrationMode.Aaa, ExpectedWhiteLuminance = 100 });
        Assert.DoesNotContain(generator.Log, e => e.StartsWith("open"));

        var (offRunner, offGenerator, _, _) = CreateSeries();
        await offRunner.RunAsync(TargetGreys(0, 1), Quick with { ExpectedWhiteLuminance = 100 });
        Assert.DoesNotContain(offGenerator.Log, e => e.StartsWith("open"));
    }

    [Fact]
    public async Task A_failed_integration_change_stops_the_run()
    {
        var (runner, _, meter, _) = CreateSeries();
        meter.FailOpens = 2;
        var result = await runner.RunAsync(TargetGreys(0), Quick with { LowLightIntegration = IntegrationMode.Aa });
        Assert.False(result.Completed);
        Assert.Contains("integration mode could not be changed at step 1 (0)", result.Error);
    }

    [Fact]
    public void Expected_luminance_comes_from_the_absolute_or_the_relative_target()
    {
        var step = new SeriesStep { Name = "s", Patch = new PatchRequest { R = 0, G = 0, B = 0 } };
        Assert.Equal(12, SeriesRunner.ExpectedLuminance(step with { TargetLuminance = 12, TargetRelativeLuminance = 0.5 }, 100, null));
        Assert.Equal(50, SeriesRunner.ExpectedLuminance(step with { TargetRelativeLuminance = 0.5 }, 100, null));
        Assert.Equal(0.05, SeriesRunner.ExpectedLuminance(step with { TargetRelativeLuminance = 0.0001 }, 100, 0.05));
        Assert.Equal(0.05, SeriesRunner.ExpectedLuminance(step with { TargetRelativeLuminance = 0 }, null, 0.05));
        Assert.Null(SeriesRunner.ExpectedLuminance(step with { TargetRelativeLuminance = 0.5 }, null, null));
        Assert.Null(SeriesRunner.ExpectedLuminance(step, 100, null));

        var options = new SeriesRunOptions { LowLightIntegration = IntegrationMode.Aa, LowLightTrigger = 5, ExpectedWhiteLuminance = 100 };
        Assert.Equal(IntegrationMode.Aa, SeriesRunner.LowLightModeFor(step with { TargetRelativeLuminance = 0.049 }, options));
        // Strictly below the trigger.
        Assert.Equal(IntegrationMode.Off, SeriesRunner.LowLightModeFor(step with { TargetRelativeLuminance = 0.05 }, options));
        Assert.Equal(IntegrationMode.Off, SeriesRunner.LowLightModeFor(step with { TargetLuminance = 4 }, options with { LowLightTrigger = 0 }));
    }

    [Fact]
    public async Task The_pattern_delay_adds_to_the_settle_time()
    {
        var (runner, _, _, delays) = Create();
        await runner.RunAsync(Greys(10), new SeriesRunOptions { SettleDelay = TimeSpan.FromSeconds(1), PatternDelay = TimeSpan.FromSeconds(2) });
        Assert.Equal([TimeSpan.FromSeconds(5)], delays);
    }

    [Theory]
    [InlineData("builtin")]
    [InlineData("companion")]
    [InlineData("pgenerator-remote")]
    public async Task On_tpgc_and_pgenerator_the_pattern_delay_is_black_before_each_patch(string id)
    {
        var (runner, generator, _, delays) = Create();
        generator.Info = new GeneratorInfo(id, id, GeneratorCapabilities.WindowSize);
        await runner.RunAsync(Greys(10, 50), Quick with { SettleDelay = TimeSpan.FromSeconds(1), PatternDelay = TimeSpan.FromSeconds(2) });
        Assert.Equal(["show 0,0,0", "show 10,10,10", "read", "show 0,0,0", "show 50,50,50", "read"],
            Shows(generator.Log));
        // Black for the pattern delay, then only the meter delay once the patch is up.
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1)], delays);
    }

    [Fact]
    public async Task On_other_generators_the_pattern_delay_waits_after_the_patch()
    {
        var (runner, generator, _, delays) = Create();
        generator.Info = new GeneratorInfo("madtpg", "madTPG", GeneratorCapabilities.WindowSize);
        await runner.RunAsync(Greys(10, 50), Quick with { SettleDelay = TimeSpan.FromSeconds(1), PatternDelay = TimeSpan.FromSeconds(2) });
        Assert.DoesNotContain("show 0,0,0", generator.Log);
        Assert.Equal([TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3)], delays);
    }

    private static List<string> Shows(List<string> log) => log.Where(l => l.StartsWith("show ", StringComparison.Ordinal) || l == "read").ToList();

    [Fact]
    public async Task A_stabilization_patch_stays_up_after_the_run()
    {
        var (runner, generator, _, _) = Create();
        await runner.RunAsync(Greys(10), new SeriesRunOptions
        {
            SettleDelay = TimeSpan.Zero,
            FirstPatchExtraDelay = TimeSpan.Zero,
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

    [Fact]
    public async Task Verified_anchor_rejects_stale_first_read_and_aborts_if_unstable()
    {
        var (runner, _, meter, _) = Create();
        var options = Quick with { Anchors = AnchorSteps(5) with { VerifyWrgb = true } };
        int count = 0;
        meter.Respond = r => new Measurement(r, ++count == 1 ? 10 : r, r);
        var result = await runner.RunAsync(Greys(1,2), options);
        Assert.True(result.Completed);
        Assert.Equal(900, result.Anchors[0].Readings[0].Y);
        meter.Respond = r => new Measurement(r, 0, r);
        result = await runner.RunAsync(Greys(1,2), options);
        Assert.False(result.Completed);
        Assert.Empty(result.Readings);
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

        var result = await runner.RunAsync(Greys(1, 2), new SeriesRunOptions { Anchors = AnchorSteps(0) });

        Assert.True(result.Completed);
        Assert.Equal(["end"], result.Anchors.Select(a => a.Label));
    }

    private sealed class Immediate(Action<SeriesProgress> action) : IProgress<SeriesProgress>
    {
        public void Report(SeriesProgress value) => action(value);
    }
}
