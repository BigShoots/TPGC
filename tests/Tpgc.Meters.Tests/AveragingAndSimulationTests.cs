using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Meters.Tests;

/// <summary>
/// Expected values in this class were produced by the reference Python helper
/// (average_record and parse_spotread_result) with the same inputs.
/// </summary>
public class MeterAveragingTests
{
    [Fact]
    public void Three_readings_average_like_the_reference()
    {
        MeterRecord record = MeterAveraging.Average(
        [
            new Measurement(95.047, 100.0, 108.883),
            new Measurement(94.9, 99.7, 109.2),
            new Measurement(95.3, 100.4, 108.1),
        ], requestedSampleCount: 3);

        Assert.Equal(95.08233333333334, record.X);
        Assert.Equal(100.03333333333335, record.Y);
        Assert.Equal(108.72766666666666, record.Z);
        Assert.Equal(0.3129321031672024, record.x);
        Assert.Equal(0.3292266848046691, record.y);
        Assert.Equal(100.03333333333335, record.Luminance);
        Assert.Equal(6491, record.Cct);
        Assert.Equal(3, record.SampleCount);
    }

    [Fact]
    public void Sum_does_not_depend_on_order_or_magnitude()
    {
        MeterRecord record = MeterAveraging.Average(
        [
            new Measurement(0.1, 0.2, 0.3),
            new Measurement(0.2, 0.1, 0.3),
            new Measurement(0.3, 0.3, 0.1),
            new Measurement(1e-9, 1e16, -1e16),
            new Measurement(0.7, -1e16, 1e16),
        ]);

        Assert.Equal(0.26000000019999997, record.X);
        Assert.Equal(0.12, record.Y);
        Assert.Equal(0.13999999999999999, record.Z);
        Assert.Equal(0.5000000001923077, record.x);
        Assert.Equal(0.2307692306804734, record.y);
        Assert.Equal(5816, record.Cct);
        Assert.Equal(5, record.SampleCount);
    }

    [Fact]
    public void Black_has_no_chromaticity_or_colour_temperature()
    {
        MeterRecord record = MeterAveraging.Average([new Measurement(0, 0, 0)]);

        Assert.Equal(0.0, record.x);
        Assert.Equal(0.0, record.y);
        Assert.Equal(0, record.Cct);
        Assert.Equal(1, record.SampleCount);
    }

    [Theory]
    [InlineData(0.3127, 0.3290, 6505)]
    [InlineData(0.4476, 0.4074, 2856)]
    [InlineData(0.2, 0.1858, 0)]
    [InlineData(0.25, 0.25, 20922)]
    [InlineData(0.6, 0.35, 1822)]
    [InlineData(0.3320, 0.5, 5520)]
    [InlineData(0.3, 0.0, 0)]
    public void Colour_temperature_matches_the_reference(double x, double y, int expected)
    {
        Assert.Equal(expected, MeterAveraging.CctFromXy(x, y));
    }

    [Fact]
    public void Bad_input_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => MeterAveraging.Average([]));
        Assert.Throws<ArgumentException>(() => MeterAveraging.Average([new Measurement(1, double.NaN, 1)]));
        Assert.Throws<ArgumentException>(() => MeterAveraging.Average([new Measurement(1, double.PositiveInfinity, 1)]));
        Assert.Throws<ArgumentException>(() => MeterAveraging.Average([new Measurement(1, 1, 1)], requestedSampleCount: 2));
        Assert.Throws<ArgumentException>(() => MeterAveraging.Average([new Measurement(1, 1, 1)], requestedSampleCount: 0));
        Assert.Throws<ArgumentException>(
            () => MeterAveraging.Average(Enumerable.Repeat(new Measurement(1, 1, 1), 101).ToArray()));
        Assert.Equal(100, MeterAveraging.Average(Enumerable.Repeat(new Measurement(1, 1, 1), 100).ToArray()).SampleCount);
    }

    [Fact]
    public void Average_measurement_adds_up_durations()
    {
        Measurement mean = MeterAveraging.AverageMeasurement(
        [
            new Measurement(1, 2, 3) { Duration = TimeSpan.FromSeconds(1) },
            new Measurement(3, 4, 5) { Duration = TimeSpan.FromSeconds(2) },
        ]);

        Assert.Equal(2.0, mean.X);
        Assert.Equal(3.0, mean.Y);
        Assert.Equal(4.0, mean.Z);
        Assert.Equal(TimeSpan.FromSeconds(3), mean.Duration);
    }

    [Fact]
    public void Exact_sum_is_correctly_rounded()
    {
        Assert.Equal(1.0, MeterAveraging.ExactSum([0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1]));
        Assert.Equal(2.0, MeterAveraging.ExactSum([1e100, 1.0, -1e100, 1.0]));
        Assert.Equal(0.0, MeterAveraging.ExactSum([]));
    }

    [Fact]
    public void Last_result_line_wins_and_printed_chromaticity_is_kept()
    {
        SpotreadResult result = SpotreadResultParser.ParseLast(
            "junk\r\n Result is XYZ: 1.0 2.0 3.0\n\x1b[1m Result is XYZ: 95.047000 100.000000 108.883000, Yxy: 100.000000 0.312727 0.329023\r\n");

        Assert.Equal(95.047, result.X);
        Assert.Equal(100.0, result.Y);
        Assert.Equal(108.883, result.Z);
        Assert.Equal(100.0, result.Luminance);
        Assert.Equal(0.312727, result.x);
        Assert.Equal(0.329023, result.y);
        Assert.Equal(6503, result.Cct);
    }

    [Fact]
    public void Result_without_chromaticity_derives_it()
    {
        SpotreadResult result = SpotreadResultParser.ParseLast(" Result is XYZ: 41.24 21.26 1.93\n");

        Assert.Equal(0.6400744994567747, result.x);
        Assert.Equal(0.3299705106316933, result.y);
        Assert.Equal(21.26, result.Luminance);
        Assert.Equal(2655, result.Cct);
    }

    [Fact]
    public void Zero_result_and_bad_results_are_handled()
    {
        SpotreadResult zero = SpotreadResultParser.ParseLast(" Result is XYZ: 0.000000 0.000000 0.000000, Yxy: 0.000000 0.000000 0.000000\n");
        Assert.Equal(0, zero.Cct);
        Assert.Equal(0.0, zero.Y);

        Assert.Throws<FormatException>(() => SpotreadResultParser.ParseLast("no result here"));
        Assert.Throws<FormatException>(() => SpotreadResultParser.ParseLast(" Result is XYZ: nan 1.0 1.0\n"));
        Assert.Throws<FormatException>(() => SpotreadResultParser.ParseLast(" Result is XYZ: 1.0 inf 1.0\n"));
    }

    [Fact]
    public void Incomplete_line_is_not_a_result_yet()
    {
        Assert.False(SpotreadResultParser.TryParseLastComplete(" Result is XYZ: 95.0 100.0 108.8", out _, out _));
        Assert.True(SpotreadResultParser.TryParseLastComplete(" Result is XYZ: 95.0 100.0 108.8\nnext", out SpotreadResult? result, out int end));
        Assert.Equal(108.8, result!.Z);
        Assert.Equal(" Result is XYZ: 95.0 100.0 108.8\n".Length, end);
    }

    [Fact]
    public void Control_sequences_split_across_pieces_are_removed()
    {
        var cleaner = new TerminalTextCleaner();
        string text = cleaner.Clean("abc\x1b") + cleaner.Clean("[1;3") + cleaner.Clean("2mdef\r\n") + cleaner.Clean("\x1b[0mghi");
        Assert.Equal("abcdef\nghi", text);
    }

    [Fact]
    public void Prompts_are_told_apart()
    {
        Assert.True(SpotreadPrompts.IsRefreshCalibration(Transcript.RefreshCalibration));
        Assert.False(SpotreadPrompts.IsReferenceCalibration(Transcript.RefreshCalibration));
        Assert.False(SpotreadPrompts.IsDarkCalibration(Transcript.RefreshCalibration));

        Assert.True(SpotreadPrompts.IsDarkCalibration(Transcript.DarkCalibration));
        Assert.True(SpotreadPrompts.IsReferenceCalibration(Transcript.WhiteTile));
        Assert.False(SpotreadPrompts.IsDarkCalibration(Transcript.WhiteTile));

        Assert.False(SpotreadPrompts.IsReferenceCalibration(Transcript.Prompt));
        Assert.False(SpotreadPrompts.IsDarkCalibration(Transcript.Prompt));
        Assert.False(SpotreadPrompts.IsRefreshCalibration(Transcript.Prompt.Replace("refresh rate", "rate")));
        Assert.Contains(SpotreadPrompts.Ready, Transcript.Prompt);
    }
}

public class SimulatedMeterTests
{
    private static readonly MeterSettings Settings = new() { DisplayType = "l" };

    [Fact]
    public async Task Exact_meter_returns_what_the_display_gives_for_the_current_patch()
    {
        PatchRequest? current = null;
        await using var meter = new SimulatedMeter(
            () => current,
            patch => patch is null ? new Measurement(0, 0, 0) : new Measurement(patch.R, patch.G, patch.B));

        Assert.False(meter.IsOpen);
        Assert.Null(meter.Info);
        await Assert.ThrowsAsync<MeterException>(() => meter.ReadAsync());

        await meter.OpenAsync(Settings);
        Assert.True(meter.IsOpen);
        Assert.Equal(MeterKind.Colorimeter, meter.Info!.Kind);

        Assert.Equal(0.0, (await meter.ReadAsync()).Y);
        current = new PatchRequest { R = 10, G = 20, B = 30 };
        Measurement reading = await meter.ReadAsync();
        Assert.Equal((10.0, 20.0, 30.0), (reading.X, reading.Y, reading.Z));
        Assert.Equal(2, meter.ReadCount);

        await meter.CloseAsync();
        Assert.False(meter.IsOpen);
        await Assert.ThrowsAsync<MeterException>(() => meter.ReadAsync());
    }

    [Fact]
    public async Task Noise_is_repeatable_with_a_seed_and_stays_near_the_true_value()
    {
        var options = SimulatedMeterOptions.Realistic with { Seed = 42, ReadDelay = TimeSpan.Zero, OpenDelay = TimeSpan.Zero };
        Measurement truth = new(95.047, 100.0, 108.883);

        async Task<List<Measurement>> RunAsync()
        {
            await using var meter = new SimulatedMeter(() => null, _ => truth, options);
            await meter.OpenAsync(Settings);
            var readings = new List<Measurement>();
            for (int i = 0; i < 50; i++)
            {
                readings.Add(await meter.ReadAsync());
            }

            return readings;
        }

        List<Measurement> first = await RunAsync();
        List<Measurement> second = await RunAsync();

        Assert.Equal(first.Select(r => r.Y), second.Select(r => r.Y));
        Assert.Contains(first, r => r.Y != truth.Y);
        Assert.All(first, r => Assert.InRange(r.Y, 95.0, 105.0));
        Assert.InRange(MeterAveraging.Average(first).Y, 99.0, 101.0);
        Assert.InRange(MeterAveraging.Average(first).x, 0.310, 0.316);
    }

    [Fact]
    public async Task Delay_is_applied_and_can_be_cancelled()
    {
        var options = new SimulatedMeterOptions { ReadDelay = TimeSpan.FromMilliseconds(120) };
        await using var meter = new SimulatedMeter(() => null, _ => new Measurement(1, 1, 1), options);
        await meter.OpenAsync(Settings);

        Measurement reading = await meter.ReadAsync();
        Assert.True(reading.Duration >= TimeSpan.FromMilliseconds(80));

        var slow = new SimulatedMeterOptions { ReadDelay = TimeSpan.FromSeconds(30) };
        await using var slowMeter = new SimulatedMeter(() => null, _ => new Measurement(1, 1, 1), slow);
        await slowMeter.OpenAsync(Settings);
        using var cancel = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slowMeter.ReadAsync(cancel.Token));
        Assert.True(slowMeter.IsOpen);

        Task<Measurement> pending = slowMeter.ReadAsync();
        await Task.Delay(50);
        await slowMeter.CloseAsync();
        await Assert.ThrowsAsync<MeterException>(() => pending);
    }

    [Fact]
    public void Built_in_display_behaves_like_an_uncalibrated_panel()
    {
        Measurement black = SimulatedDisplay.Measure(new PatchRequest { R = 0, G = 0, B = 0 });
        Measurement grey = SimulatedDisplay.Measure(new PatchRequest { R = 128, G = 128, B = 128 });
        Measurement white = SimulatedDisplay.Measure(new PatchRequest { R = 255, G = 255, B = 255 });
        Measurement red = SimulatedDisplay.Measure(new PatchRequest { R = 255, G = 0, B = 0 });
        Measurement none = SimulatedDisplay.Measure(null);

        Assert.InRange(black.Y, 0.05, 0.2);
        Assert.Equal(black.Y, none.Y);
        Assert.InRange(white.Y, 200, 240);
        Assert.True(black.Y < grey.Y && grey.Y < white.Y);

        MeterRecord whitePoint = MeterAveraging.Derive(white.X, white.Y, white.Z);
        Assert.InRange(whitePoint.x, 0.30, 0.33);
        Assert.InRange(whitePoint.y, 0.31, 0.34);
        MeterRecord redPoint = MeterAveraging.Derive(red.X, red.Y, red.Z);
        Assert.InRange(redPoint.x, 0.60, 0.66);

        Measurement limitedWhite = SimulatedDisplay.Measure(new PatchRequest { R = 940, G = 940, B = 940, InputMax = 1023, Range = SignalRange.Limited });
        Assert.InRange(limitedWhite.Y, white.Y * 0.98, white.Y);

        Measurement hdrWhite = SimulatedDisplay.Measure(new PatchRequest { R = 1023, G = 1023, B = 1023, InputMax = 1023, Signal = SignalMode.Hdr10 });
        Measurement hdrMid = SimulatedDisplay.Measure(new PatchRequest { R = 520, G = 520, B = 520, InputMax = 1023, Signal = SignalMode.Hdr10 });
        Measurement hlgWhite = SimulatedDisplay.Measure(new PatchRequest { R = 1023, G = 1023, B = 1023, InputMax = 1023, Signal = SignalMode.Hlg });
        Assert.InRange(hdrWhite.Y, 600, 800);
        Assert.InRange(hdrMid.Y, 80, 120);
        Assert.InRange(hlgWhite.Y, 700, 800);
    }
}
