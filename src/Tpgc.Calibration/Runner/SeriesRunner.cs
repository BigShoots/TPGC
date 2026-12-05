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

    /// <summary>Wait after a new patch appears, before <see cref="SettleDelay"/> starts.</summary>
    public TimeSpan PatternDelay { get; init; } = TimeSpan.Zero;

    /// <summary>A grey patch shown every so often, so an OLED's brightness limiter and panel temperature stay steady.</summary>
    public PatchInsertion? TimeInsertion { get; init; }

    /// <summary>A grey patch shown after every so many measured patches.</summary>
    public PatchInsertion? PatchInsertion { get; init; }

    /// <summary>
    /// Below <see cref="LowLightTrigger"/> cd/m² a patch is read this many times and the readings
    /// averaged in XYZ. One means a single reading.
    /// </summary>
    public int LowLightSamples { get; init; } = 1;

    /// <summary>Luminance below which <see cref="LowLightSamples"/> applies, in cd/m².</summary>
    public double LowLightTrigger { get; init; } = 5;

    /// <summary>
    /// A patch left on screen when the run ends instead of clearing it (a stabilization pattern);
    /// built from the last patch by <see cref="Grey"/>-style code. Null clears as usual.
    /// </summary>
    public Func<PatchRequest, PatchRequest>? IdlePatch { get; init; }

    /// <summary>
    /// Drift anchors: a short set of reference patches read before the first step, again when
    /// one is due, and after the last step, so slow display drift over a long run can be taken
    /// out of the readings. Null reads none.
    /// </summary>
    public DriftAnchorSchedule? Anchors { get; init; }
}

/// <summary>When drift anchors are read and which patches they are.</summary>
/// <param name="Steps">The anchor patches, read in this order each time.</param>
/// <param name="Every">An anchor is due when this long has passed since the last one.</param>
/// <param name="EveryPatches">An anchor is due after this many measured patches since the last one.</param>
public sealed record DriftAnchorSchedule(IReadOnlyList<SeriesStep> Steps, TimeSpan Every, int EveryPatches);

/// <summary>One drift anchor: the readings of the anchor patches and when they were taken.</summary>
/// <param name="Label">"start", "mid" or "end".</param>
/// <param name="At">Time from the start of the run.</param>
/// <param name="Readings">One reading per anchor step, in schedule order.</param>
public sealed record AnchorReading(string Label, TimeSpan At, IReadOnlyList<Measurement> Readings);

/// <summary>When and what to insert between measurement patches.</summary>
/// <param name="Every">For time insertion, how often; ignored for patch insertion.</param>
/// <param name="EveryPatches">For patch insertion, after how many measured patches; ignored for time insertion.</param>
/// <param name="Duration">How long the inserted patch stays up.</param>
/// <param name="LevelPercent">Grey level of the inserted patch, as a percentage of the code range.</param>
public sealed record PatchInsertion(TimeSpan Every, int EveryPatches, TimeSpan Duration, double LevelPercent);

/// <summary>The reading of one step.</summary>
/// <param name="At">When the reading was taken, from the start of the run.</param>
public sealed record SeriesReading(int Index, SeriesStep Step, Measurement Measurement, int Attempts, TimeSpan At = default);

/// <summary>What the runner is doing, for a progress display.</summary>
public enum SeriesPhase
{
    ShowingPatch,
    Settling,
    Reading,
    StepDone,
    Inserting,
    Anchoring,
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

    /// <summary>The drift anchors read during the run, oldest first.</summary>
    public IReadOnlyList<AnchorReading> Anchors { get; init; } = [];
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
        var anchors = new List<AnchorReading>();
        var started = DateTimeOffset.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? error = null;
        var cancelled = false;

        try
        {
            if (!_generator.IsConnected) throw new PatternGeneratorException("The pattern generator is not running.");
            if (!_meter.IsOpen) throw new MeterException("The meter is not connected.");

            var sinceInsert = System.Diagnostics.Stopwatch.StartNew();
            var schedule = options.Anchors is { Steps.Count: > 0 } a && series.Steps.Count > 0 ? a : null;
            var lastAnchorAt = TimeSpan.Zero;
            var lastAnchorIndex = -1;
            async Task AnchorAsync(string label, int index)
            {
                if (await ReadAnchorAsync(schedule!, label, index, series.Steps.Count, clock, options, progress, cancellationToken).ConfigureAwait(false) is { } anchor)
                    anchors.Add(anchor);
                lastAnchorAt = clock.Elapsed;
                lastAnchorIndex = index;
            }
            if (schedule is not null) await AnchorAsync("start", -1).ConfigureAwait(false);

            for (var index = 0; index < series.Steps.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = series.Steps[index];

                // A grey insert when it is due by time, or after every so many patches.
                var timeDue = options.TimeInsertion is { } byTime && byTime.Every > TimeSpan.Zero && index > 0 && sinceInsert.Elapsed >= byTime.Every;
                var patchDue = options.PatchInsertion is { } byPatch && byPatch.EveryPatches > 0 && index > 0 && index % byPatch.EveryPatches == 0;
                var insert = timeDue ? options.TimeInsertion : patchDue ? options.PatchInsertion : null;
                if (insert is not null && insert.Duration > TimeSpan.Zero)
                {
                    progress?.Report(new SeriesProgress(SeriesPhase.Inserting, index, series.Steps.Count, step));
                    await _generator.ShowPatchAsync(Grey(step.Patch, insert.LevelPercent), cancellationToken).ConfigureAwait(false);
                    await _delay(insert.Duration, cancellationToken).ConfigureAwait(false);
                    sinceInsert.Restart();
                }

                if (index > 0 && options.BlackInsertion > TimeSpan.Zero)
                {
                    await _generator.ShowPatchAsync(Black(step.Patch), cancellationToken).ConfigureAwait(false);
                    await _delay(options.BlackInsertion, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(new SeriesProgress(SeriesPhase.ShowingPatch, index, series.Steps.Count, step));
                await _generator.ShowPatchAsync(step.Patch, cancellationToken).ConfigureAwait(false);

                progress?.Report(new SeriesProgress(SeriesPhase.Settling, index, series.Steps.Count, step));
                var settle = options.PatternDelay + options.SettleDelay + (index == 0 ? options.FirstPatchExtraDelay : TimeSpan.Zero);
                if (settle > TimeSpan.Zero) await _delay(settle, cancellationToken).ConfigureAwait(false);

                progress?.Report(new SeriesProgress(SeriesPhase.Reading, index, series.Steps.Count, step));
                var (measurement, attempts) = await ReadAsync(options.ReadRetries, cancellationToken).ConfigureAwait(false);
                if (options.LowLightSamples > 1 && measurement.Y < options.LowLightTrigger)
                {
                    // Dark patches: average more readings in XYZ, which is linear in light.
                    double x = measurement.X, y = measurement.Y, z = measurement.Z;
                    for (var extra = 1; extra < options.LowLightSamples; extra++)
                    {
                        var (more, moreAttempts) = await ReadAsync(options.ReadRetries, cancellationToken).ConfigureAwait(false);
                        x += more.X; y += more.Y; z += more.Z;
                        attempts += moreAttempts;
                    }
                    measurement = new Measurement(x / options.LowLightSamples, y / options.LowLightSamples, z / options.LowLightSamples);
                }

                var reading = new SeriesReading(index, step, measurement, attempts, clock.Elapsed);
                readings.Add(reading);
                progress?.Report(new SeriesProgress(SeriesPhase.StepDone, index, series.Steps.Count, step, reading));

                if (schedule is not null && index < series.Steps.Count - 1
                    && ((schedule.Every > TimeSpan.Zero && clock.Elapsed - lastAnchorAt >= schedule.Every)
                        || (schedule.EveryPatches > 0 && index - lastAnchorIndex >= schedule.EveryPatches)))
                    await AnchorAsync("mid", index).ConfigureAwait(false);
            }
            if (schedule is not null) await AnchorAsync("end", series.Steps.Count).ConfigureAwait(false);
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
            if (options.IdlePatch is { } idle && series.Steps.Count > 0 && _generator.IsConnected)
            {
                try
                {
                    await _generator.ShowPatchAsync(idle(series.Steps[0].Patch), CancellationToken.None).ConfigureAwait(false);
                }
                catch (PatternGeneratorException)
                {
                    // A missing idle patch does not change the readings.
                }
            }
            else if (options.ClearWhenDone && _generator.IsConnected)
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
            Anchors = anchors,
        };
    }

    /// <summary>
    /// Reads one drift anchor. A failed anchor is skipped rather than ending the run (the
    /// correction then works from the anchors that were read); cancelling still ends it.
    /// </summary>
    private async Task<AnchorReading?> ReadAnchorAsync(DriftAnchorSchedule schedule, string label, int index, int count,
        System.Diagnostics.Stopwatch clock, SeriesRunOptions options, IProgress<SeriesProgress>? progress, CancellationToken cancellationToken)
    {
        var values = new List<Measurement>(schedule.Steps.Count);
        try
        {
            foreach (var step in schedule.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new SeriesProgress(SeriesPhase.Anchoring, Math.Clamp(index, 0, Math.Max(0, count - 1)), count, step));
                await _generator.ShowPatchAsync(step.Patch, cancellationToken).ConfigureAwait(false);
                var settle = options.PatternDelay + options.SettleDelay;
                if (settle > TimeSpan.Zero) await _delay(settle, cancellationToken).ConfigureAwait(false);
                values.Add((await ReadAsync(options.ReadRetries, cancellationToken).ConfigureAwait(false)).Measurement);
            }
        }
        catch (Exception problem) when (problem is PatternGeneratorException or MeterException)
        {
            return null;
        }
        return new AnchorReading(label, clock.Elapsed, values);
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

    /// <summary>
    /// A neutral patch at a percentage of the code range of <paramref name="like"/>: 0 is the
    /// black code and 100 the nominal white code (16 and 235 in 8-bit limited range).
    /// </summary>
    public static PatchRequest Grey(PatchRequest like, double percent)
    {
        var shift = Math.Max(0, (int)Math.Round(Math.Log2((like.InputMax + 1) / 256.0)));
        double black = like.Range == SignalRange.Limited ? 16 << shift : 0;
        double white = like.Range == SignalRange.Limited ? 235 << shift : like.InputMax;
        var code = Math.Round(black + Math.Clamp(percent, 0, 100) / 100 * (white - black));
        return like with { R = code, G = code, B = code, Name = $"Grey {percent:0.#}%" };
    }
}
