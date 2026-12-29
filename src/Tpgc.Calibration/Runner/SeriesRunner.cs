using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Runner;

/// <summary>How a series is measured.</summary>
public sealed record SeriesRunOptions
{
    /// <summary>Resolve subsequent ColorChecker grey codes once the actual PQ white is known.</summary>
    public Func<double, IReadOnlyDictionary<string, SeriesStep>>? ResolveWhite { get; init; }

    /// <summary>Time between a patch being confirmed on screen and the reading.</summary>
    public TimeSpan SettleDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Extra settle time for the first patch, while the display wakes or changes mode. A first
    /// step with its own <see cref="SeriesStep.SettleOverride"/> does not get it.
    /// </summary>
    public TimeSpan FirstPatchExtraDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How many stalled or failed readings one run recovers from before it stops. A recovery
    /// starts a new meter session, shows the patch again and reads it once more with twice the
    /// time limit; when that reading fails too the run stops.
    /// </summary>
    public int MaxRecoveries { get; init; } = 5;

    /// <summary>
    /// Black shown between patches for this long, so an OLED panel rests and its
    /// brightness limiter starts each patch from the same state. Zero shows none.
    /// </summary>
    public TimeSpan BlackInsertion { get; init; } = TimeSpan.Zero;

    /// <summary>Black shown before every patch, the first included, for this long. Set from <see cref="PatternDelay"/> by the runner.</summary>
    public TimeSpan BlackBeforePattern { get; init; } = TimeSpan.Zero;

    /// <summary>Removes the last patch when the run ends, however it ends.</summary>
    public bool ClearWhenDone { get; init; } = true;

    /// <summary>
    /// The pattern delay. On a generator that shows black first (<see cref="SeriesRunner.ShowsBlackBeforePattern"/>:
    /// the TPGC Pattern Generator, TPGC Companion and a PGenerator) the screen goes black for this long before
    /// each patch appears; on other generators it is a wait after the patch appears, before <see cref="SettleDelay"/>.
    /// </summary>
    public TimeSpan PatternDelay { get; init; } = TimeSpan.Zero;

    /// <summary>A grey patch shown every so often, so an OLED's brightness limiter and panel temperature stay steady.</summary>
    public PatchInsertion? TimeInsertion { get; init; }

    /// <summary>A grey patch shown after every so many measured patches.</summary>
    public PatchInsertion? PatchInsertion { get; init; }

    /// <summary>Use a full field for timed and patch-count insertions and their black interval.</summary>
    public bool FullFieldInsertion { get; init; }

    /// <summary>Start time and patch-count insertion from the first read, as the LG Auto Cal workers do.</summary>
    public bool InsertionBeforeFirstRead { get; init; }

    /// <summary>Use a percentage of the HDR mastering peak for insertion in LG calibration workflows.</summary>
    public bool HdrInsertionLuminance { get; init; }

    /// <summary>
    /// The meter's low-light integration (spotread -Y a, aa or aaa), used for a step whose
    /// expected luminance is below <see cref="LowLightTrigger"/>. The step is still read once.
    /// Off reads every step with normal integration. Only a meter that can be restarted
    /// unattended (a colorimeter) switches; spectrometers always read normally.
    /// </summary>
    public IntegrationMode LowLightIntegration { get; init; } = IntegrationMode.Off;

    /// <summary>Expected luminance below which <see cref="LowLightIntegration"/> applies, in cd/m².</summary>
    public double LowLightTrigger { get; init; } = 5;

    /// <summary>
    /// The white, in cd/m², that relative step targets are scaled by to give a step's expected
    /// luminance (a fixed target white). Null when it is not known: then only steps with an
    /// absolute target, or a target of zero, can be read in low light.
    /// </summary>
    public double? ExpectedWhiteLuminance { get; init; }

    /// <summary>
    /// Takes the white measured in the series as <see cref="ExpectedWhiteLuminance"/> when none is given, so the
    /// dark steps after it are known and read in low light.
    /// </summary>
    public bool ExpectMeasuredWhite { get; init; }

    /// <summary>The expected luminance of black, in cd/m²; the floor of every expected luminance. Null is zero.</summary>
    public double? ExpectedBlackLuminance { get; init; }

    /// <summary>
    /// Stores the 0 % grey (a black step with a target of zero) as XYZ 0, keeping what the
    /// meter read in <see cref="SeriesReading.RawMeasurement"/>. For OLED panels, whose black
    /// emits no light; see <see cref="IsOledCorrection"/>.
    /// </summary>
    public bool ZeroOledBlack { get; init; }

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

    /// <summary>True when the meter correction file marks an OLED display: its file name contains "oled".</summary>
    public static bool IsOledCorrection(string? correctionFile) =>
        !string.IsNullOrWhiteSpace(correctionFile)
        && Path.GetFileName(correctionFile).Contains("oled", StringComparison.OrdinalIgnoreCase);
}

/// <summary>When drift anchors are read and which patches they are.</summary>
/// <param name="Steps">The anchor patches, read in this order each time.</param>
/// <param name="Every">An anchor is due when this long has passed since the last one.</param>
/// <param name="EveryPatches">An anchor is due after this many measured patches since the last one.</param>
public sealed record DriftAnchorSchedule(IReadOnlyList<SeriesStep> Steps, TimeSpan Every, int EveryPatches)
{
    public bool VerifyWrgb { get; init; }
}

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
/// <param name="Attempts">Readings taken for the step, the kept one included.</param>
public sealed record SeriesReading(int Index, SeriesStep Step, Measurement Measurement, int Attempts, TimeSpan At = default)
{
    /// <summary>
    /// True when a patch that drives light still read exactly zero after it was shown and read
    /// again: a real reading of crushed output. Its XYZ is zero, so it has no chromaticity.
    /// </summary>
    public bool MeasuredZero { get; init; }

    /// <summary>
    /// What the meter read when <see cref="Measurement"/> was replaced (an OLED black stored as
    /// zero); null when the measurement is the meter's own.
    /// </summary>
    public Measurement? RawMeasurement { get; init; }

    /// <summary>The low-light integration the step was read with.</summary>
    public IntegrationMode Integration { get; init; }
}

/// <summary>What the runner is doing, for a progress display.</summary>
public enum SeriesPhase
{
    ShowingPatch,
    Settling,
    Reading,
    StepDone,
    Inserting,
    Anchoring,

    /// <summary>The meter session is being started again: after a stalled reading, or for another low-light integration.</summary>
    Restarting,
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
/// <remarks>
/// <para>A reading that fails or stalls is recovered once: a new meter session is started (a
/// late result of the old one can then not be taken for a later patch), the patch is shown
/// again, and it is read with twice the time limit. A run recovers at most
/// <see cref="SeriesRunOptions.MaxRecoveries"/> times.</para>
/// <para>An exact all-zero reading of a patch that drives light is shown and read again up to
/// twice; when it stays zero it is kept as a measured zero.</para>
/// </remarks>
public sealed class SeriesRunner
{
    /// <summary>Times an exact all-zero reading of a lit patch is shown and read again.</summary>
    public const int ZeroReadRetries = 2;

    /// <summary>Black shown after an inserted patch, before the measurement patch.</summary>
    public static readonly TimeSpan InsertionBlack = TimeSpan.FromMilliseconds(500);

    /// <summary>Wait after the measurement patch follows an insertion, before the settle time.</summary>
    public static readonly TimeSpan AfterInsertion = TimeSpan.FromMilliseconds(400);

    /// <summary>How long the first 100 % patch of a Dolby Vision greyscale is held before it is sent again.</summary>
    public static readonly TimeSpan DvFirstWhiteHold = TimeSpan.FromSeconds(5);

    private const int RestartAttempts = 2;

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
    /// True for the generators whose pattern delay is black before the patch: the TPGC Pattern Generator,
    /// TPGC Companion and a PGenerator. Others (madTPG, the LG TV, manual mode) wait after the patch appears.
    /// </summary>
    public static bool ShowsBlackBeforePattern(IPatternGenerator generator) =>
        generator?.Info.Id is "builtin" or "companion" or "pgenerator-remote";

    /// <summary>The run options with the pattern delay moved to black before each patch, on a generator that does that.</summary>
    private SeriesRunOptions ForGenerator(SeriesRunOptions options) =>
        options.PatternDelay > TimeSpan.Zero && ShowsBlackBeforePattern(_generator)
            ? options with { PatternDelay = TimeSpan.Zero, BlackBeforePattern = options.PatternDelay }
            : options;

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
        options = ForGenerator(options ?? new SeriesRunOptions());
        var readings = new List<SeriesReading>(series.Steps.Count);
        var anchors = new List<AnchorReading>();
        var started = DateTimeOffset.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var run = new Run(series, options, progress, readings, clock, cancellationToken);
        var startIntegration = (_meter as ISeriesMeter)?.Settings?.Integration;
        string? error = null;
        var cancelled = false;

        try
        {
            if (!_generator.IsConnected) throw new PatternGeneratorException("The pattern generator is not running.");
            if (!_meter.IsOpen) await ReconnectAsync(cancellationToken).ConfigureAwait(false);

            var sinceTimeInsert = System.Diagnostics.Stopwatch.StartNew();
            var autoCalInsertions = options.InsertionBeforeFirstRead
                ? new ReadInsertion(options.TimeInsertion, options.PatchInsertion) : null;
            var schedule = options.Anchors is { Steps.Count: > 0 } a && series.Steps.Count > 0 ? a : null;
            var lastAnchorAt = TimeSpan.Zero;
            var lastAnchorIndex = -1;
            async Task AnchorAsync(string label, int index)
            {
                if (await ReadAnchorAsync(run, schedule!, label, index, anchors.LastOrDefault()).ConfigureAwait(false) is { } anchor)
                    anchors.Add(anchor);
                lastAnchorAt = clock.Elapsed;
                lastAnchorIndex = index;
            }
            if (schedule is not null) await AnchorAsync("start", -1).ConfigureAwait(false);

            IReadOnlyDictionary<string, SeriesStep>? resolved = null;
            double? measuredWhite = null;
            for (var index = 0; index < series.Steps.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = series.Steps[index];
                if (resolved != null && resolved.TryGetValue(step.Name, out var adjusted)) step = adjusted;

                // The integration a step needs is known before it is read, from its target.
                var known = measuredWhite is { } w && options.ExpectMeasuredWhite && options.ExpectedWhiteLuminance is null
                    ? options with { ExpectedWhiteLuminance = w } : options;
                var integration = await EnsureIntegrationAsync(run, index, step, LowLightModeFor(step, known)).ConfigureAwait(false);

                // Grey inserts: by time and by patch count, both in the same step when both are
                // due. Only the timed one restarts its clock.
                PatchRequest? insertionBlack = null;
                if (autoCalInsertions is not null)
                {
                    foreach (var insertion in autoCalInsertions.Due())
                        insertionBlack = await InsertAsync(run, index, step, insertion).ConfigureAwait(false);
                }
                else if (index > 0 && options.TimeInsertion is { } byTime && byTime.Every > TimeSpan.Zero && sinceTimeInsert.Elapsed >= byTime.Every)
                {
                    insertionBlack = await InsertAsync(run, index, step, byTime).ConfigureAwait(false);
                    sinceTimeInsert.Restart();
                }
                if (autoCalInsertions is null && index > 0 && options.PatchInsertion is { } byPatch && byPatch.EveryPatches > 0 && index % byPatch.EveryPatches == 0)
                {
                    insertionBlack = await InsertAsync(run, index, step, byPatch).ConfigureAwait(false);
                }

                var blackFor = (index > 0 ? options.BlackInsertion : TimeSpan.Zero) + options.BlackBeforePattern;
                if (blackFor > TimeSpan.Zero)
                {
                    // The black between patches, and the pattern delay on a generator that shows it as black.
                    var black = InsertionBlackPatch(step.Patch);
                    if (insertionBlack is null || insertionBlack != black)
                        await _generator.ShowPatchAsync(black, cancellationToken).ConfigureAwait(false);
                    await _delay(blackFor, cancellationToken).ConfigureAwait(false);
                    if (insertionBlack is not null) insertionBlack = black;
                }

                progress?.Report(new SeriesProgress(SeriesPhase.ShowingPatch, index, series.Steps.Count, step));
                // When the measurement is the same black already on screen, keep it through the settle.
                if (insertionBlack is null || (insertionBlack with { Name = step.Patch.Name }) != step.Patch)
                    await _generator.ShowPatchAsync(step.Patch, cancellationToken).ConfigureAwait(false);
                if (insertionBlack is not null) await _delay(AfterInsertion, cancellationToken).ConfigureAwait(false);

                if (index == 0 && HoldsFirstDvWhite(series, step))
                {
                    // The first Dolby Vision white sets the targets of the whole greyscale; hold
                    // it while the display settles into the mode, then send it again.
                    await _delay(DvFirstWhiteHold, cancellationToken).ConfigureAwait(false);
                    await _generator.ShowPatchAsync(step.Patch, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(new SeriesProgress(SeriesPhase.Settling, index, series.Steps.Count, step));
                var settle = SettleFor(step, index, options);
                if (settle > TimeSpan.Zero) await _delay(settle, cancellationToken).ConfigureAwait(false);

                progress?.Report(new SeriesProgress(SeriesPhase.Reading, index, series.Steps.Count, step));
                var reading = await MeasureAsync(run, index, step, settle, integration).ConfigureAwait(false);
                readings.Add(reading);
                if (step.IsWhiteReference && reading.Measurement.Y > 0) measuredWhite = reading.Measurement.Y;
                if (step.IsWhiteReference && reading.Measurement.Y > 0 && options.ResolveWhite is { } resolve)
                    resolved = resolve(reading.Measurement.Y);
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
            // A session switched to low-light integration goes back to how the run found it, so
            // later single readings use the integration the meter was opened with.
            if (startIntegration is { } original && _meter is ISeriesMeter { Settings: { } now } control
                && now.Integration != original && _meter.IsOpen)
            {
                await RestartAsync(control, now with { Integration = original }, CancellationToken.None).ConfigureAwait(false);
            }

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
    /// The settle time of a step: its own <see cref="SeriesStep.SettleOverride"/> when that is
    /// longer than the run's settle delay, otherwise the settle delay plus, for the first step,
    /// the first patch's extra time. The pattern delay comes first in both cases.
    /// </summary>
    public static TimeSpan SettleFor(SeriesStep step, int index, SeriesRunOptions options)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(options);
        if (step.SettleOverride is { } own && own > options.SettleDelay) return options.PatternDelay + own;
        return options.PatternDelay + options.SettleDelay + (index == 0 ? options.FirstPatchExtraDelay : TimeSpan.Zero);
    }

    /// <summary>
    /// The longest wait for one reading in a series, from the stimulus of the step: 90 s at or
    /// below 1 %, 70 s at or below 5 %, 20 s at or below 20 % and 10 s above. A colour or
    /// profile series of 100 patches or more allows 30 s above 5 %, as a display adapts more
    /// slowly after hundreds of readings.
    /// </summary>
    public static TimeSpan ReadTimeout(SeriesStep step, MeasurementSeries series)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(series);
        var stimulus = TimeoutStimulus(step, series);
        if (stimulus <= 1) return TimeSpan.FromSeconds(90);
        if (stimulus <= 5) return TimeSpan.FromSeconds(70);
        if (IsColorSeries(series) && series.Steps.Count >= 100) return TimeSpan.FromSeconds(30);
        return stimulus <= 20 ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(10);
    }

    /// <summary>
    /// The luminance a step is expected to measure, in cd/m²: its absolute target, otherwise
    /// its relative target times <paramref name="white"/> (never below <paramref name="black"/>).
    /// A relative target of zero is the black itself. Null when it cannot be known.
    /// </summary>
    public static double? ExpectedLuminance(SeriesStep step, double? white, double? black)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.TargetLuminance is { } absolute)
            return double.IsFinite(absolute) && absolute >= 0 ? absolute : null;
        var floor = black is { } b && double.IsFinite(b) && b >= 0 ? b : 0;
        if (step.TargetRelativeLuminance is null && step.ExpectedLuminance is { } code && double.IsFinite(code) && code >= 0)
            return Math.Max(floor, white is { } peak && double.IsFinite(peak) && peak > 0 ? Math.Min(peak, code) : code);
        if ((step.TargetRelativeLuminance ?? step.ExpectedRelativeLuminance) is not { } relative || !double.IsFinite(relative) || relative < 0) return null;
        if (relative == 0) return floor;
        return white is { } w && double.IsFinite(w) && w > 0 ? Math.Max(floor, relative * w) : null;
    }

    /// <summary>
    /// The low-light integration for a step: the chosen mode when the step's expected luminance
    /// is known and strictly below the trigger, otherwise normal integration.
    /// </summary>
    public static IntegrationMode LowLightModeFor(SeriesStep step, SeriesRunOptions options)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(options);
        if (options.LowLightIntegration == IntegrationMode.Off) return IntegrationMode.Off;
        if (!double.IsFinite(options.LowLightTrigger) || options.LowLightTrigger <= 0) return IntegrationMode.Off;
        return ExpectedLuminance(step, options.ExpectedWhiteLuminance, options.ExpectedBlackLuminance) is { } expected
            && expected < options.LowLightTrigger
            ? options.LowLightIntegration
            : IntegrationMode.Off;
    }

    /// <summary>
    /// True when a step's patch is meant to emit light, so an all-zero reading of it is a
    /// meter fault until proven otherwise: not a 0 % stimulus, not a black reference, and not
    /// code 0 on every channel.
    /// </summary>
    public static bool DrivesLight(SeriesStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if ((step.StimulusPercent ?? step.NominalPercent) is { } stimulus && stimulus <= 0) return false;
        if (step.IsBlackReference) return false;
        return !(step.Patch.R == 0 && step.Patch.G == 0 && step.Patch.B == 0);
    }

    /// <summary>True for a reading whose X, Y and Z are all exactly zero.</summary>
    public static bool IsExactZero(Measurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        return Math.Abs(measurement.X) < 1e-12 && Math.Abs(measurement.Y) < 1e-12 && Math.Abs(measurement.Z) < 1e-12;
    }

    /// <summary>
    /// True for the black step an OLED reading is stored as zero for: named "0%" or "Black", or
    /// at a 0 % stimulus, with a target of zero (or none). Reference steps measured ahead of a
    /// series are left alone.
    /// </summary>
    public static bool IsOledBlackStep(SeriesStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Kind == SeriesStepKind.Reference) return false;
        var patch = step.Patch;
        double black = patch.Range == SignalRange.Limited ? (patch.InputMax + 1) / 16.0 : 0;
        if (Math.Max(patch.R, Math.Max(patch.G, patch.B)) > black) return false;
        var name = step.Name.Trim();
        var zero = name.Equals("0%", StringComparison.OrdinalIgnoreCase) || name.Equals("black", StringComparison.OrdinalIgnoreCase)
            || (step.StimulusPercent is { } s && Math.Abs(s) < 0.05) || (step.NominalPercent is { } n && Math.Abs(n) < 0.05);
        return zero && (step.TargetRelativeLuminance is not { } target || Math.Abs(target) <= 1e-9);
    }

    /// <summary>
    /// True when an HDR10 profiling reading of a bright patch (every channel at 65 % drive or
    /// more) is below 20 % of the median white read earlier in the run: a frame from an earlier,
    /// darker patch rather than this one. Such a reading is shown and read once more.
    /// </summary>
    public static bool IsImplausiblyDimHdrProfileReading(MeasurementSeries series, SeriesStep step, Measurement measurement, IReadOnlyList<SeriesReading> earlier)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(measurement);
        ArgumentNullException.ThrowIfNull(earlier);
        if (series.Signal != SignalMode.Hdr10 || !string.Equals(series.Type, "icc", StringComparison.OrdinalIgnoreCase)) return false;
        if (step.Patch.InputMax <= 0 || MinimumDrive(step.Patch) < 0.65) return false;
        if (!double.IsFinite(measurement.Y) || measurement.Y < 0) return false;
        var whites = earlier
            .Where(r => r.Step.Patch.InputMax > 0 && MinimumDrive(r.Step.Patch) >= 0.95 && r.Measurement.Y > 0 && double.IsFinite(r.Measurement.Y))
            .Select(r => r.Measurement.Y)
            .OrderBy(y => y)
            .ToList();
        if (whites.Count == 0) return false;
        return measurement.Y < whites[whites.Count / 2] * 0.20;
    }

    private static double MinimumDrive(PatchRequest patch) => Math.Min(patch.R, Math.Min(patch.G, patch.B)) / patch.InputMax;

    private static bool HoldsFirstDvWhite(MeasurementSeries series, SeriesStep step) =>
        series.Signal == SignalMode.DolbyVision
        && string.Equals(series.Type, "greyscale", StringComparison.OrdinalIgnoreCase)
        && series.Steps.Count > 2
        && (step.NominalPercent ?? step.StimulusPercent) is { } level && Math.Abs(level - 100) < 1e-9;

    private static bool IsColorSeries(MeasurementSeries series) => series.Type.ToLowerInvariant() is "colors" or "colorchecker" or "icc" or "icc-finetune" or "lattice";

    /// <summary>The stimulus percentage a read timeout is chosen by.</summary>
    private static double TimeoutStimulus(SeriesStep step, MeasurementSeries series)
    {
        if (IsColorSeries(series)) return CodePercent(step.Patch);
        if (step.StimulusPercent is { } stimulus) return stimulus;
        if (string.Equals(series.Type, "saturations", StringComparison.OrdinalIgnoreCase) && step.SaturationPercent is { } saturation) return saturation;
        return CodePercent(step.Patch);
    }

    /// <summary>The highest channel of a patch as a percentage of its code range (16-235 scaled to the depth in limited range).</summary>
    private static double CodePercent(PatchRequest patch)
    {
        double max = patch.InputMax > 0 ? patch.InputMax : 255;
        double top = Math.Max(patch.R, Math.Max(patch.G, patch.B));
        double percent;
        if (patch.Range == SignalRange.Limited)
        {
            double black = Math.Floor(16 * (max + 1) / 256 + 0.5), white = Math.Floor(235 * (max + 1) / 256 + 0.5);
            percent = white > black ? (top - black) * 100 / (white - black) : top * 100 / max;
        }
        else
        {
            percent = top * 100 / max;
        }
        return Math.Clamp(percent, 0, 100);
    }

    /// <summary>Everything one run carries between steps.</summary>
    private sealed class Run(MeasurementSeries series, SeriesRunOptions options, IProgress<SeriesProgress>? progress,
        List<SeriesReading> readings, System.Diagnostics.Stopwatch clock, CancellationToken token)
    {
        public MeasurementSeries Series { get; } = series;
        public SeriesRunOptions Options { get; } = options;
        public IProgress<SeriesProgress>? Progress { get; } = progress;
        public IReadOnlyList<SeriesReading> Readings { get; } = readings;
        public System.Diagnostics.Stopwatch Clock { get; } = clock;
        public CancellationToken Token { get; } = token;
        public int Recoveries { get; set; }

        public void Report(SeriesPhase phase, int index, SeriesStep step) =>
            Progress?.Report(new SeriesProgress(phase, Math.Clamp(index, 0, Math.Max(0, Series.Steps.Count - 1)), Series.Steps.Count, step));
    }

    /// <summary>Shows an inserted grey for its duration, then black for <see cref="InsertionBlack"/>.</summary>
    private async Task<PatchRequest> InsertAsync(Run run, int index, SeriesStep step, PatchInsertion insert)
    {
        run.Report(SeriesPhase.Inserting, index, step);
        var field = step.Patch;
        if (run.Options.FullFieldInsertion)
        {
            // Conditioning changes the pattern inside the live window without an HDR presentation reset.
            field = field with { WindowPercent = 100, AplPercent = null, PreserveHdrCalibration = true };
        }
        var black = InsertionBlackPatch(field);
        var phase = "grey";
        try
        {
            var level = run.Options.HdrInsertionLuminance && field.Signal == SignalMode.Hdr10
                ? 100 * TransferFunctions.PqEncode(Math.Clamp(insert.LevelPercent, 0, 100) / 100 * field.MaxLuminance)
                : insert.LevelPercent;
            var policy = run.Options.HdrInsertionLuminance ? null : run.Series.InsertionCodes;
            var grey = ReadInsertion.InsertionPatch(field, level, policy);
            await _generator.ShowPatchAsync(grey, run.Token).ConfigureAwait(false);
            if (insert.Duration > TimeSpan.Zero) await _delay(insert.Duration, run.Token).ConfigureAwait(false);
            // Let the display and meter recover from the bright insert before reading near black.
            phase = "black";
            await _generator.ShowPatchAsync(black, run.Token).ConfigureAwait(false);
        }
        catch (PatternGeneratorException error)
        {
            throw new PatternGeneratorException($"Pattern insertion failed while showing {phase} before {step.Name}. {error.Message}", error);
        }
        await _delay(InsertionBlack, run.Token).ConfigureAwait(false);
        return black;
    }

    /// <summary>
    /// Switches the meter to the integration a step needs, by starting a new session with it.
    /// A meter that cannot be restarted unattended keeps its integration.
    /// </summary>
    /// <returns>The integration the step is read with.</returns>
    private async Task<IntegrationMode> EnsureIntegrationAsync(Run run, int index, SeriesStep step, IntegrationMode wanted)
    {
        if (_meter is not ISeriesMeter { CanRestartUnattended: true, Settings: { } current } control)
            return (_meter as ISeriesMeter)?.Settings?.Integration ?? IntegrationMode.Off;
        if (current.Integration == wanted) return wanted;
        run.Report(SeriesPhase.Restarting, index, step);
        if (await RestartAsync(control, current with { Integration = wanted }, run.Token).ConfigureAwait(false) is { } problem)
        {
            throw new MeterException(
                $"The meter integration mode could not be changed at step {index + 1} ({step.Name}) after {RestartAttempts} attempts. Check the meter's USB connection and run the series again. ({problem})");
        }
        return wanted;
    }

    /// <summary>
    /// Opens a meter again whose session was lost after the last run, so the next run does not need it
    /// to be connected by hand. A spectrometer asks for its white tile, so it is not opened unattended.
    /// </summary>
    private async Task ReconnectAsync(CancellationToken cancellationToken)
    {
        if (_meter is not ISeriesMeter { CanRestartUnattended: true, Settings: { } settings } control)
            throw new MeterException("The meter is not connected.");
        string? problem;
        try
        {
            problem = await RestartAsync(control, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // It was disconnected in the meantime.
            throw new MeterException("The meter is not connected.");
        }
        if (problem is not null)
            throw new MeterException($"The meter connection was lost and could not be opened again. Unplug the meter, plug it back in and connect it again. ({problem})");
    }

    /// <summary>Closes the meter and opens it again with <paramref name="settings"/>; returns the problem, or null when it is open.</summary>
    private static async Task<string?> RestartAsync(ISeriesMeter meter, MeterSettings settings, CancellationToken cancellationToken)
    {
        string? problem = null;
        for (var attempt = 1; attempt <= RestartAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await meter.CloseAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (MeterException)
            {
                // The session is being replaced; a failed goodbye changes nothing.
            }
            try
            {
                await meter.OpenAsync(settings, cancellationToken).ConfigureAwait(false);
                return null;
            }
            catch (MeterException error)
            {
                problem = error.Message;
            }
        }
        return problem ?? "The meter did not become ready.";
    }

    /// <summary>Reads a step, recovering a stalled reading and confirming an all-zero one.</summary>
    private async Task<SeriesReading> MeasureAsync(Run run, int index, SeriesStep step, TimeSpan settle, IntegrationMode integration)
    {
        var timeout = ReadTimeout(step, run.Series);
        var attempts = 1;
        Measurement measurement;
        try
        {
            measurement = await ReadOnceAsync(timeout, run.Token).ConfigureAwait(false);
        }
        catch (MeterException problem) when (!run.Token.IsCancellationRequested)
        {
            measurement = await RecoverAsync(run, index, step, settle, timeout, problem).ConfigureAwait(false);
            attempts++;
        }

        if (IsImplausiblyDimHdrProfileReading(run.Series, step, measurement, run.Readings))
        {
            measurement = await ShowAndReadAsync(run, step, settle, timeout, $"The meter retry did not complete for {step.Name}; the series stopped.").ConfigureAwait(false);
            attempts++;
        }

        var measuredZero = false;
        if (DrivesLight(step) && IsExactZero(measurement))
        {
            for (var retry = 1; retry <= ZeroReadRetries && IsExactZero(measurement); retry++)
            {
                measurement = await ShowAndReadAsync(run, step, settle, timeout,
                    $"The zero-confirmation reading of {step.Name} did not complete; the series stopped.").ConfigureAwait(false);
                attempts++;
            }
            if (IsExactZero(measurement))
            {
                // A panel whose low end is crushed really emits nothing here; that zero is the result to show.
                measuredZero = true;
                measurement = new Measurement(0, 0, 0) { Time = measurement.Time, Duration = measurement.Duration };
            }
        }

        Measurement? raw = null;
        if (run.Options.ZeroOledBlack && IsOledBlackStep(step))
        {
            raw = measurement;
            measurement = new Measurement(0, 0, 0) { Time = measurement.Time, Duration = measurement.Duration };
        }

        return new SeriesReading(index, step, measurement, attempts, run.Clock.Elapsed)
        {
            MeasuredZero = measuredZero,
            RawMeasurement = raw,
            Integration = integration,
        };
    }

    /// <summary>
    /// Recovers a reading that failed or stalled: a new meter session (so a late result of the
    /// old one cannot be taken), the patch shown again, and one more reading with twice the
    /// time limit. Throws when the meter cannot be restarted, the run has used its recoveries,
    /// or the new reading fails too.
    /// </summary>
    private async Task<Measurement> RecoverAsync(Run run, int index, SeriesStep step, TimeSpan settle, TimeSpan timeout, MeterException problem)
    {
        var control = _meter as ISeriesMeter;
        var restartable = control is { CanRestartUnattended: true, Settings: not null };
        // A meter that cannot be restarted is read again only when it is still open.
        if (!restartable && (control is not null || !_meter.IsOpen))
        {
            throw new MeterException(
                $"The reading of {step.Name} did not complete and the meter cannot be restarted unattended; the series stopped. ({problem.Message})", problem);
        }
        run.Recoveries++;
        if (run.Recoveries > run.Options.MaxRecoveries)
        {
            throw new MeterException(
                $"The reading of {step.Name} did not complete (stall {run.Recoveries}, after {run.Options.MaxRecoveries} recoveries in this series); the series stopped. ({problem.Message})", problem);
        }
        var limit = timeout;
        if (restartable)
        {
            run.Report(SeriesPhase.Restarting, index, step);
            if (await RestartAsync(control!, control!.Settings!, run.Token).ConfigureAwait(false) is { } restartProblem)
            {
                throw new MeterException(
                    $"The reading of {step.Name} did not complete and the meter could not be restarted ({restartProblem}); the series stopped.", problem);
            }
            limit = timeout * 2;
        }
        return await ShowAndReadAsync(run, step, settle, limit, $"The meter retry did not complete for {step.Name}; the series stopped.").ConfigureAwait(false);
    }

    /// <summary>Shows the patch again, settles and reads once; a failed reading ends the run with <paramref name="failure"/>.</summary>
    private async Task<Measurement> ShowAndReadAsync(Run run, SeriesStep step, TimeSpan settle, TimeSpan timeout, string failure)
    {
        await _generator.ShowPatchAsync(step.Patch, run.Token).ConfigureAwait(false);
        if (settle > TimeSpan.Zero) await _delay(settle, run.Token).ConfigureAwait(false);
        try
        {
            return await ReadOnceAsync(timeout, run.Token).ConfigureAwait(false);
        }
        catch (MeterException problem) when (!run.Token.IsCancellationRequested)
        {
            throw new MeterException($"{failure} ({problem.Message})", problem);
        }
    }

    private Task<Measurement> ReadOnceAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _meter is ISeriesMeter control ? control.ReadAsync(timeout, cancellationToken) : _meter.ReadAsync(cancellationToken);

    private static bool Agree(Measurement a, Measurement b, double toleranceY, double toleranceXy)
    {
        double sa = a.X + a.Y + a.Z, sb = b.X + b.Y + b.Z;
        if (!(sa > 0 && sb > 0 && a.Y > 0 && b.Y > 0)) return false;
        double dx = a.X / sa - b.X / sb, dy = a.Y / sa - b.Y / sb;
        return Math.Abs(a.Y - b.Y) <= toleranceY * Math.Max(a.Y, b.Y)
            && dx * dx + dy * dy <= toleranceXy * toleranceXy;
    }

    private async Task<AnchorReading?> ReadAnchorAsync(Run run, DriftAnchorSchedule schedule, string label, int index, AnchorReading? previous)
    {
        async Task<Measurement> Read(SeriesStep step)
        {
            run.Token.ThrowIfCancellationRequested();
            run.Report(SeriesPhase.Anchoring, index, step);
            if (run.Options.BlackBeforePattern > TimeSpan.Zero)
            {
                await _generator.ShowPatchAsync(InsertionBlackPatch(step.Patch), run.Token).ConfigureAwait(false);
                await _delay(run.Options.BlackBeforePattern, run.Token).ConfigureAwait(false);
            }
            await _generator.ShowPatchAsync(step.Patch, run.Token).ConfigureAwait(false);
            var settle = run.Options.PatternDelay + run.Options.SettleDelay;
            if (settle > TimeSpan.Zero) await _delay(settle, run.Token).ConfigureAwait(false);
            return await ReadOnceAsync(ReadTimeout(step, run.Series), run.Token).ConfigureAwait(false);
        }

        var values = new List<Measurement>(schedule.Steps.Count);
        try
        {
            foreach (var step in schedule.Steps) values.Add(await Read(step).ConfigureAwait(false));
        }
        catch (Exception problem) when (!schedule.VerifyWrgb && problem is (PatternGeneratorException or MeterException) && !run.Token.IsCancellationRequested)
        {
            return null;
        }

        // First confirm each channel independently. A repeatable change from the
        // previous anchor is valid drift, even if it exceeds the single-read limit.
        for (int i = 0; schedule.VerifyWrgb && i < values.Count; i++)
        {
            var prior = previous?.Readings[i];
            var attempts = new List<Measurement>();
            var sample = values[i];
            while (!(prior is not null && Agree(sample, prior, .12, .010))
                && !attempts.Any(earlier => Agree(sample, earlier, .05, .005)))
            {
                if (attempts.Count == 3)
                    throw new MeterException($"Unstable drift anchor {schedule.Steps[i].Name} after four reads. Check meter placement and connection.");
                attempts.Add(sample);
                sample = await Read(schedule.Steps[i]).ConfigureAwait(false);
            }
            values[i] = sample;
        }
        return new AnchorReading(label, run.Clock.Elapsed, values);
    }

    // The black code of the patch's range (16 in 8-bit limited), not code 0, which is below black in limited range.
    private static PatchRequest Black(PatchRequest like) => Grey(like, 0) with { Name = "Black" };

    /// <summary>Black follows the patch range, including full-range Dolby Vision.</summary>
    public static PatchRequest InsertionBlackPatch(PatchRequest like) =>
        Black(like);

    /// <summary>
    /// A neutral patch at a percentage of the code range of <paramref name="like"/>: 0 is the
    /// black code and 100 the nominal white code (16 and 235 in 8-bit limited range).
    /// </summary>
    public static PatchRequest Grey(PatchRequest like, double percent)
    {
        var shift = Math.Max(0, (int)Math.Round(Math.Log2((like.InputMax + 1) / 256.0)));
        double black = like.Range == SignalRange.Limited ? 16 << shift : 0;
        double white = like.Range == SignalRange.Limited ? 235 << shift : like.InputMax;
        var code = CodeValues.RoundHalfUp(black + Math.Clamp(percent, 0, 100) / 100 * (white - black));
        return like with { R = code, G = code, B = code, Name = $"Grey {percent:0.#}%" };
    }
}
