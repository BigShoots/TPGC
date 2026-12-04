using Tpgc.Calibration.Series;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Runner;

/// <summary>How a series is measured.</summary>
public sealed record SeriesRunOptions
{
    /// <summary>Time between a patch being confirmed on screen and the reading.</summary>
    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Extra settle time for the first patch, while the display wakes or changes mode.</summary>
    public TimeSpan FirstPatchExtraDelay { get; init; } = TimeSpan.Zero;

    /// <summary>How many more times a failed reading is tried before the run stops.</summary>
    public int ReadRetries { get; init; } = 2;

    /// <summary>
    /// Black shown between patches for this long, so an OLED panel rests and its
    /// brightness limiter starts each patch from the same state. Zero shows none.
    /// </summary>
    public TimeSpan BlackInsertion { get; init; } = TimeSpan.Zero;

    /// <summary>Removes the last patch when the run ends, however it ends.</summary>
    public bool ClearWhenDone { get; init; } = true;
}

/// <summary>The reading of one step.</summary>
public sealed record SeriesReading(int Index, SeriesStep Step, Measurement Measurement, int Attempts);

/// <summary>What the runner is doing, for a progress display.</summary>
public enum SeriesPhase
{
    ShowingPatch,
    Settling,
    Reading,
    StepDone,
}

public sealed record SeriesProgress(SeriesPhase Phase, int Index, int Count, SeriesStep Step, SeriesReading? Reading = null);

/// <summary>Result of a run: every reading taken, and why it ended.</summary>
public sealed record SeriesResult
{
    public required MeasurementSeries Series { get; init; }
    public required IReadOnlyList<SeriesReading> Readings { get; init; }
    public bool Completed { get; init; }
    public bool Cancelled { get; init; }

    /// <summary>The problem that stopped the run, or null.</summary>
    public string? Error { get; init; }

    public DateTimeOffset Started { get; init; }
    public TimeSpan Duration { get; init; }
}

/// <summary>
/// Measures a series: for each step it shows the patch, waits for the generator to
/// confirm it is on screen, lets the display settle, and takes a reading.
/// </summary>
public sealed class SeriesRunner
{
    private readonly IPatternGenerator _generator;
    private readonly IMeter _meter;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public SeriesRunner(IPatternGenerator generator, IMeter meter, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        _meter = meter ?? throw new ArgumentNullException(nameof(meter));
        _delay = delay ?? Task.Delay;
    }

    /// <summary>
    /// Runs the series. Cancelling, a generator failure or a meter failure ends the run
    /// and returns the readings taken so far; nothing is thrown for those.
    /// </summary>
    public async Task<SeriesResult> RunAsync(
        MeasurementSeries series,
        SeriesRunOptions? options = null,
        IProgress<SeriesProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        options ??= new SeriesRunOptions();
        var readings = new List<SeriesReading>(series.Steps.Count);
        var started = DateTimeOffset.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? error = null;
        var cancelled = false;

        try
        {
            if (!_generator.IsConnected) throw new PatternGeneratorException("The pattern generator is not running.");
            if (!_meter.IsOpen) throw new MeterException("The meter is not connected.");

            for (var index = 0; index < series.Steps.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = series.Steps[index];

                if (index > 0 && options.BlackInsertion > TimeSpan.Zero)
                {
                    await _generator.ShowPatchAsync(Black(step.Patch), cancellationToken).ConfigureAwait(false);
                    await _delay(options.BlackInsertion, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(new SeriesProgress(SeriesPhase.ShowingPatch, index, series.Steps.Count, step));
                await _generator.ShowPatchAsync(step.Patch, cancellationToken).ConfigureAwait(false);

                progress?.Report(new SeriesProgress(SeriesPhase.Settling, index, series.Steps.Count, step));
                var settle = options.SettleDelay + (index == 0 ? options.FirstPatchExtraDelay : TimeSpan.Zero);
                if (settle > TimeSpan.Zero) await _delay(settle, cancellationToken).ConfigureAwait(false);

                progress?.Report(new SeriesProgress(SeriesPhase.Reading, index, series.Steps.Count, step));
                var (measurement, attempts) = await ReadAsync(options.ReadRetries, cancellationToken).ConfigureAwait(false);

                var reading = new SeriesReading(index, step, measurement, attempts);
                readings.Add(reading);
                progress?.Report(new SeriesProgress(SeriesPhase.StepDone, index, series.Steps.Count, step, reading));
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception problem) when (problem is PatternGeneratorException or MeterException)
        {
            error = problem.Message;
        }
        finally
        {
            if (options.ClearWhenDone && _generator.IsConnected)
            {
                try
                {
                    await _generator.ClearAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (PatternGeneratorException)
                {
                    // The run result already says what happened; a failed clear adds nothing.
                }
            }
        }

        return new SeriesResult
        {
            Series = series,
            Readings = readings,
            Completed = !cancelled && error is null && readings.Count == series.Steps.Count,
            Cancelled = cancelled,
            Error = error,
            Started = started,
            Duration = clock.Elapsed,
        };
    }

    private async Task<(Measurement Measurement, int Attempts)> ReadAsync(int retries, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return (await _meter.ReadAsync(cancellationToken).ConfigureAwait(false), attempt);
            }
            catch (MeterException) when (attempt <= retries)
            {
                // Try again; the last failure is the one reported.
            }
        }
    }

    private static PatchRequest Black(PatchRequest like) => like with { R = 0, G = 0, B = 0, Name = "Black" };
}
