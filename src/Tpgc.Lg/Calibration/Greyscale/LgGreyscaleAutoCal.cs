using System.Globalization;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>What the greyscale Auto Cal needs from the outside: patches with readings, and 1D DPG uploads.</summary>
public interface ILgGreyscaleDevice
{
    /// <summary>Shows the step's patch, waits for it to settle and returns one meter reading (absolute XYZ in cd/m²).</summary>
    Task<CieXyz> ReadAsync(LgGreyscaleStep step, CancellationToken cancellationToken);

    /// <summary>Uploads a 3072-value 1D DPG table, staying in calibration mode. Throws when the TV rejects it.</summary>
    Task UploadAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken);
}

/// <summary>A read the meter could not make: nothing usable came back.</summary>
public sealed class LgGreyscaleReadException(string message, bool belowFloor) : Exception(message)
{
    /// <summary>True when every sample was below the meter floor (no device error behind it).</summary>
    public bool BelowFloor { get; } = belowFloor;
}

/// <summary>A snapshot of a run for the progress display.</summary>
public sealed record LgGreyscaleProgress
{
    /// <summary>sample, reading, writing, adjusting, smoothing or complete.</summary>
    public string Phase { get; init; } = "";

    /// <summary>A line for the operator.</summary>
    public string Message { get; init; } = "";

    /// <summary>The step in work, or null.</summary>
    public LgGreyscaleStep? Step { get; init; }

    /// <summary>The 1-based position of the step in the order.</summary>
    public int StepNumber { get; init; }

    /// <summary>The number of steps in the order.</summary>
    public int TotalSteps { get; init; }

    /// <summary>The attempt within the step.</summary>
    public int Attempt { get; init; }

    /// <summary>The latest reading, or null.</summary>
    public CieXyz? Reading { get; init; }

    /// <summary>The target luminance of the step.</summary>
    public double? TargetLuminance { get; init; }

    /// <summary>Delta E of the latest reading.</summary>
    public double? DeltaE { get; init; }

    /// <summary>The best Delta E of the step so far.</summary>
    public double? BestDeltaE { get; init; }

    /// <summary>The white reference in cd/m².</summary>
    public double WhiteReference { get; init; }
}

/// <summary>How one anchor ended.</summary>
public sealed record LgGreyscaleAnchorResult(LgGreyscaleStep Step, CieXyz Reading, double TargetLuminance, double DeltaE, int Iterations, bool Converged, bool Skipped);

/// <summary>The outcome of a greyscale Auto Cal.</summary>
public sealed record LgGreyscaleResult
{
    /// <summary>The curve left on the TV (3072 values).</summary>
    public int[] Dpg { get; init; } = [];

    /// <summary>The measured white the body was graded against, in cd/m².</summary>
    public double WhiteReference { get; init; }

    /// <summary>The measured 0 % black, in cd/m².</summary>
    public double BlackLuminance { get; init; }

    /// <summary>The largest committed Delta E over the anchors.</summary>
    public double FinalDeltaE { get; init; }

    /// <summary>converged, max_inner, cancelled, upload_failed, pattern_failed, read_failed, white_no_reading or restore_upload_failed.</summary>
    public string ExitReason { get; init; } = "";

    /// <summary>True when the run finished (converged or used its budgets) with the curve uploaded.</summary>
    public bool Completed => ExitReason is "converged" or "max_inner";

    /// <summary>A message for the operator.</summary>
    public string Message { get; init; } = "";

    /// <summary>Each anchor as it ended, in calibration order.</summary>
    public IReadOnlyList<LgGreyscaleAnchorResult> Anchors { get; init; } = [];

    /// <summary>Total meter-and-upload iterations.</summary>
    public int Iterations { get; init; }

    /// <summary>True when the low-end smoothing was applied and uploaded.</summary>
    public bool LowEndSmoothed { get; init; }

    /// <summary>Anchors skipped as unmeasurable near black.</summary>
    public IReadOnlyList<string> SkippedAnchors { get; init; } = [];
}

/// <summary>
/// The LG greyscale Auto Cal: drives the TV's 1D DPG table from meter readings until every
/// greyscale anchor reaches the target Delta E ITP. SDR follows the 26-point ladder with a
/// chromaticity-only white peak; HDR10 and Dolby Vision follow the 20-point HDR ladder under the
/// measured peak. Entering and leaving calibration mode, the pre-flight resets and the final
/// commit belong to the caller.
/// </summary>
public sealed class LgGreyscaleAutoCal
{
    private readonly LgGreyscaleOptions _options;
    private readonly ILgGreyscaleDevice _device;
    private int[] _cur = LgDpgCurve.Identity();
    private List<LgDpgAnchor> _done = [];
    private double _whiteRef;
    private int _iterations;
    private int _stepNumber;
    private int _totalSteps;
    private bool _sawValidRead;

    // Every valid read of the current anchor with the LUT values it was taken at.
    private readonly List<(double Y, double[] Lut)> _anchorReads = [];
    private readonly List<LgGreyscaleAnchorResult> _anchors = [];
    private readonly List<string> _skipped = [];
    private int[] _seeds = [];

    /// <summary>Creates a run.</summary>
    public LgGreyscaleAutoCal(LgGreyscaleOptions options, ILgGreyscaleDevice device)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _device = device ?? throw new ArgumentNullException(nameof(device));
    }

    /// <summary>Receives progress snapshots.</summary>
    public IProgress<LgGreyscaleProgress>? Progress { get; set; }

    /// <summary>The unit of the retry pauses (one second on hardware; zero in tests).</summary>
    public TimeSpan RetryDelayUnit { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The luminance check of each grey and the touch-up at the end, which PGenerator+ does not have.
    /// Without them a run makes the same reads and uploads as PGenerator+.
    /// </summary>
    public bool LuminanceTouchUp { get; set; } = true;

    /// <summary>Optional status lines for a log.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>The steps of the run in calibration order.</summary>
    public IReadOnlyList<LgGreyscaleStep> Order => LgGreyscaleLadder.Order(_options, LgGreyscaleLadder.Anchors(_options));

    /// <summary>Runs the greyscale. Cancellation returns a result with exit reason "cancelled".</summary>
    public async Task<LgGreyscaleResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var order = Order;
        _totalSteps = order.Count;
        _seeds = _options.IsHdr ? [] : [LgGreyscaleLadder.Anchors(_options)[0].DpgIndex];
        string exit = "converged";
        double black = 0;
        double committedMax = 0;
        bool smoothed = false;
        string message;
        try
        {
            // 0 % black reference (shown in the report; the target uses the configured black).
            var blackStep = LgGreyscaleLadder.Black(_options);
            Report("reading", "Reading 0% black reference", blackStep, null);
            var blackXyz = await ReadOnceAsync(blackStep, cancellationToken).ConfigureAwait(false);
            black = _options.IsHdr ? (blackXyz.Y <= 0.03 ? 0 : blackXyz.Y) : Math.Max(0, blackXyz.Y);

            Report("writing", "Uploading the identity 1D DPG baseline", null, null);
            await UploadAsync(_cur, cancellationToken).ConfigureAwait(false);

            var peak = order[0];
            Report("reading", "Reading 100% to seed the white reference", peak, null);
            try
            {
                var w = await ReadStepAsync(peak, cancellationToken).ConfigureAwait(false);
                if (w.Y > 0) _whiteRef = w.Y;
            }
            catch (LgGreyscaleReadException)
            {
                // Falls back to the configured white below.
            }
            if (!(_whiteRef > 0))
            {
                if (_options.FallbackWhiteLuminance is > 0) _whiteRef = _options.FallbackWhiteLuminance.Value;
                else return Finish("white_no_reading", black, 0, false, "The white reference could not be read. Check the meter is aimed at the patch.");
            }

            for (int n = 0; n < order.Count; n++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = order[n];
                _stepNumber = n + 1;
                bool white = step.IsPeak;
                var snapshot = (Curve: (int[])_cur.Clone(), Done: _done.ToList());
                _anchorReads.Clear();
                AnchorOutcome outcome;
                try
                {
                    outcome = _options.IsHdr
                        ? await HdrAnchorAsync(step, HdrBudget(step), white, cancellationToken).ConfigureAwait(false)
                        : await SdrAnchorAsync(step, SdrBudget(step), cancellationToken).ConfigureAwait(false);
                }
                catch (LgGreyscaleReadException error) when (CanSkip(step, error))
                {
                    _cur = snapshot.Curve;
                    _done = snapshot.Done;
                    _skipped.Add(step.Label);
                    Log?.Invoke($"{step.Label}: unmeasurable near black, carried forward uncorrected.");
                    await UploadAsync(_cur, cancellationToken).ConfigureAwait(false);
                    _anchors.Add(new LgGreyscaleAnchorResult(step, default, ExpectedY(step), double.NaN, 0, false, true));
                    continue;
                }
                if (outcome.UploadFailed)
                {
                    exit = "upload_failed";
                    break;
                }
                if (white)
                {
                    if (!(outcome.BestReading?.Y > 0))
                        return Finish("white_no_reading", black, committedMax, false, "The white peak did not give a usable reading.");
                    _whiteRef = outcome.BestReading.Value.Y;
                    if (_options.IsHdr && step.IsWhiteRecal) Regrade();
                }
                _done.Add(LgDpgAnchor.Pin(step.DpgIndex));
                committedMax = Math.Max(committedMax, outcome.BestDe ?? 0);
                if (!outcome.Converged && exit == "converged") exit = "max_inner";
                _anchors.Add(new LgGreyscaleAnchorResult(step, outcome.BestReading ?? default, outcome.TargetLuminance, outcome.BestDe ?? double.NaN, outcome.Iterations, outcome.Converged, false));
                if (outcome.BestReading is { } committed)
                    Report("sample", "", step, committed);
            }

            bool upload = exit is "converged" or "max_inner";
            if (upload && LuminanceTouchUp && _options.Signal != LgGreyscaleSignal.DolbyVision)
            {
                var ladder = (int[])_cur.Clone();
                try
                {
                    await TouchUpAsync(order, cancellationToken).ConfigureAwait(false);
                }
                catch (LgGreyscaleReadException error)
                {
                    // The ladder itself is complete; a meter that fails now costs only the touch-up.
                    Log?.Invoke("Greyscale touch-up stopped: " + error.Message);
                    _cur = ladder;
                    await UploadAsync(_cur, cancellationToken).ConfigureAwait(false);
                }
                committedMax = _anchors.Where(a => !a.Skipped && double.IsFinite(a.DeltaE)).Select(a => a.DeltaE).DefaultIfEmpty(committedMax).Max();
            }
            bool smooth = upload && _options.Signal != LgGreyscaleSignal.DolbyVision && !_options.FullWorkflow;
            if (smooth)
            {
                var (sm, changed) = LgDpgCurve.SmoothLowEnd(_cur);
                if (changed > 0)
                {
                    Report("smoothing", $"Smoothing the low end ({changed} entries)", null, null);
                    try
                    {
                        await UploadAsync(sm, cancellationToken).ConfigureAwait(false);
                        _cur = sm;
                        smoothed = true;
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        Log?.Invoke("The smoothed curve was not accepted; the unsmoothed curve stays: " + error.Message);
                    }
                }
            }
            message = exit switch
            {
                "converged" => string.Create(CultureInfo.InvariantCulture, $"Greyscale converged: {_anchors.Count(a => !a.Skipped)} points, max ΔE ITP {committedMax:0.00} (target {_options.EffectiveTargetDeltaE:0.0#})."),
                "max_inner" => string.Create(CultureInfo.InvariantCulture, $"Greyscale finished: some points used their full budget. Max ΔE ITP {committedMax:0.00} (target {_options.EffectiveTargetDeltaE:0.0#})."),
                _ => "The 1D DPG upload failed three times in a row. The TV may have left calibration mode.",
            };
            if (_skipped.Count > 0) message += $" Skipped near black: {string.Join(", ", _skipped)}.";
            return Finish(exit, black, committedMax, smoothed, message);
        }
        catch (OperationCanceledException)
        {
            return Finish("cancelled", black, committedMax, false, "Greyscale Auto Cal stopped.");
        }
        catch (PatchDisplayException error)
        {
            return Finish("pattern_failed", black, committedMax, false, error.Message);
        }
        catch (LgGreyscaleReadException error)
        {
            return Finish("read_failed", black, committedMax, false, error.Message);
        }
        catch (LgGreyscaleUploadException error)
        {
            return Finish("upload_failed", black, committedMax, false, error.Message);
        }
    }

    private LgGreyscaleResult Finish(string exit, double black, double finalDe, bool smoothed, string message) => new()
    {
        Dpg = (int[])_cur.Clone(),
        WhiteReference = _whiteRef,
        BlackLuminance = black,
        FinalDeltaE = finalDe,
        ExitReason = exit,
        Message = message,
        Anchors = _anchors.ToList(),
        Iterations = _iterations,
        LowEndSmoothed = smoothed,
        SkippedAnchors = _skipped.ToList(),
    };

    // HDR: the recalibrated white moves every earlier target with it.
    private void Regrade()
    {
        for (int i = 0; i < _anchors.Count; i++)
        {
            var a = _anchors[i];
            if (a.Skipped || a.Step.IsPeak) continue;
            double tl = LgGreyscaleMath.TargetLuminance(_options, a.Step, _whiteRef);
            _anchors[i] = a with { TargetLuminance = tl, DeltaE = LgGreyscaleMath.DeltaE(_options, a.Reading, tl) };
        }
    }

    private int SdrBudget(LgGreyscaleStep step)
    {
        if (step.IsPeak) return 12;
        if (step.Ire < 5) return 12;
        if (step.Ire >= 99) return 8;
        return 10;
    }

    private static int HdrBudget(LgGreyscaleStep step)
    {
        if (step.IsPeak) return 16;
        if (step.Ire <= 2) return 14;
        if (step.Ire <= 5) return 12;
        if (step.Ire >= 80) return 10;
        return 8;
    }

    private double ExpectedY(LgGreyscaleStep step) => LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef);

    private bool CanSkip(LgGreyscaleStep step, LgGreyscaleReadException error)
    {
        if (!(_sawValidRead && error.BelowFloor && step.Ire > 0 && step.Ire <= 2.5
              && ExpectedY(step) <= LgGreyscaleMath.MeterFloor * 2.0)) return false;
        // A patch that stayed flat while its LUT moved is not showing the code being corrected:
        // that is a signal fault, so the run stops instead of hiding it as "left uncorrected".
        if (LgGreyscaleMath.Unresponsive(_anchorReads) is { } fault)
        {
            Log?.Invoke($"{step.Label}: {fault}.");
            return false;
        }
        return true;
    }

    private void Report(string phase, string message, LgGreyscaleStep? step, CieXyz? reading, int attempt = 0, double? target = null, double? de = null, double? best = null) =>
        Progress?.Report(new LgGreyscaleProgress
        {
            Phase = phase,
            Message = message,
            Step = step,
            StepNumber = _stepNumber,
            TotalSteps = _totalSteps,
            Attempt = attempt,
            Reading = reading,
            TargetLuminance = target,
            DeltaE = de,
            BestDeltaE = best,
            WhiteReference = _whiteRef,
        });

    private async Task UploadAsync(IReadOnlyList<int> dpg, CancellationToken ct)
    {
        Exception? last = null;
        for (int t = 1; t <= 4; t++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await _device.UploadAsync(dpg, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                last = error;
                Log?.Invoke($"1D DPG upload attempt {t}/4 failed: {error.Message}");
                if (t < 4) await Pause(0.6 * t, ct).ConfigureAwait(false);
            }
        }
        throw new LgGreyscaleUploadException("1D DPG upload failed: " + (last?.Message ?? "no reply"));
    }

    private async Task<bool> TryUploadAsync(IReadOnlyList<int> dpg, CancellationToken ct)
    {
        try
        {
            await UploadAsync(dpg, ct).ConfigureAwait(false);
            return true;
        }
        catch (LgGreyscaleUploadException)
        {
            return false;
        }
    }

    private Task Pause(double units, CancellationToken ct) =>
        RetryDelayUnit > TimeSpan.Zero ? Task.Delay(TimeSpan.FromTicks((long)(RetryDelayUnit.Ticks * units)), ct) : Task.CompletedTask;

    private sealed class PatchDisplayException(LgGreyscaleStep step, PatternGeneratorException error)
        : Exception($"Could not show the {step.Label} patch. {error.Message}", error);

    private async Task<CieXyz> ReadDeviceAsync(LgGreyscaleStep step, CancellationToken ct)
    {
        try
        {
            var reading = await _device.ReadAsync(step, ct).ConfigureAwait(false);
            if (double.IsFinite(reading.Sum) && (step.IsBlack || reading.Y > 0))
                Report("sample", "", step, reading);
            return reading;
        }
        catch (PatternGeneratorException error)
        {
            throw new PatchDisplayException(step, error);
        }
    }

    private async Task<CieXyz> ReadOnceAsync(LgGreyscaleStep step, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await ReadDeviceAsync(step, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not (OperationCanceledException or PatchDisplayException) && attempt < 5)
            {
                await Pause(1 + attempt, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// One graded read. Shadows (at or below 10 %) take the median of up to two valid samples
    /// (one above 5.1 %), discarding sub-floor and no-data reads; other levels retry transient
    /// errors up to five times.
    /// </summary>
    private async Task<CieXyz> ReadStepAsync(LgGreyscaleStep step, CancellationToken ct)
    {
        if (step.Ire <= 10)
        {
            int wanted = step.Ire <= 5.1 ? 2 : 1;
            var valid = new List<CieXyz>();
            string? lastError = null;
            for (int attempt = 1; attempt <= wanted + 2 && valid.Count < wanted; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var xyz = await ReadDeviceAsync(step, ct).ConfigureAwait(false);
                    if (Usable(xyz)) valid.Add(xyz);
                }
                catch (Exception error) when (error is not (OperationCanceledException or PatchDisplayException))
                {
                    lastError = error.Message;
                }
                if (valid.Count < wanted && attempt < wanted + 2) await Pause(0.4, ct).ConfigureAwait(false);
            }
            if (valid.Count == 0)
            {
                throw lastError is null
                    ? new LgGreyscaleReadException($"No usable meter reading at {step.Label}: check meter alignment", belowFloor: true)
                    : new LgGreyscaleReadException($"No usable meter reading at {step.Label}: check meter alignment: {lastError}", belowFloor: false);
            }
            _sawValidRead = true;
            var median = Median(valid);
            _anchorReads.Add((median.Y, DpgAt(step.DpgIndex)));
            return median;
        }

        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var xyz = await ReadDeviceAsync(step, ct).ConfigureAwait(false);
                if (xyz.Y > 0 && double.IsFinite(xyz.X + xyz.Y + xyz.Z))
                {
                    _sawValidRead = true;
                    _anchorReads.Add((xyz.Y, DpgAt(step.DpgIndex)));
                    return xyz;
                }
                if (attempt >= 5) throw new LgGreyscaleReadException($"Meter returned an unusable all-zero reading at {step.Label}; check the meter is aimed at the patch, awake, and still connected.", belowFloor: false);
            }
            catch (Exception error) when (error is not (OperationCanceledException or LgGreyscaleReadException or PatchDisplayException))
            {
                if (attempt >= 5) throw new LgGreyscaleReadException($"No usable meter measurement at {step.Label}: {error.Message}", belowFloor: false);
            }
            await Pause(1 + attempt, ct).ConfigureAwait(false);
        }
    }

    private static bool Usable(CieXyz xyz)
    {
        if (!(xyz.Y > 0) || !double.IsFinite(xyz.X + xyz.Y + xyz.Z)) return false;
        double sum = xyz.X + xyz.Y + xyz.Z;
        if (xyz.Y < 0.5 && sum > 0 && Math.Abs(xyz.X / sum - 0.333333) < 0.0002 && Math.Abs(xyz.Y / sum - 0.333333) < 0.0002) return false;
        return true;
    }

    private static CieXyz Median(List<CieXyz> values)
    {
        static double Med(IEnumerable<double> v)
        {
            var s = v.OrderBy(x => x).ToArray();
            return s.Length % 2 == 1 ? s[s.Length / 2] : (s[s.Length / 2 - 1] + s[s.Length / 2]) / 2;
        }
        return new CieXyz(Med(values.Select(v => v.X)), Med(values.Select(v => v.Y)), Med(values.Select(v => v.Z)));
    }

    private sealed class AnchorOutcome
    {
        public bool Converged;
        public double? BestDe;
        public CieXyz? BestReading;
        public double TargetLuminance;
        public int Iterations;
        public bool UploadFailed;
    }

    /// <summary>How close to its target luminance a grey has to be, from <see cref="LuminanceFromIre"/> up.</summary>
    private const double LuminanceTolerance = 0.004;
    private const double LuminanceFromIre = 10;
    // After this many attempts a grey that only misses the luminance tolerance is finished by the touch-up.
    private const int LuminanceAttempts = 6;

    // A small ΔE still allows about 1 % of luminance, which adds up with what the panel does later.
    private bool OnLuminance(LgGreyscaleStep step, bool white, double y, double target, int attempt) =>
        !LuminanceTouchUp || white || step.Ire < LuminanceFromIre || attempt >= LuminanceAttempts || !(target > 0)
        || Math.Abs(y / target - 1) <= LuminanceTolerance;

    private static string AttemptText(LgGreyscaleStep step, int attempt, int budget, double de, double y, double target) =>
        string.Create(CultureInfo.InvariantCulture, $"{step.Label} | Attempt {attempt}/{budget} | ΔE {de:0.000}")
        + (step.IsPeak || !(target > 0) ? "" : string.Create(CultureInfo.InvariantCulture, $" | luminance error {100 * (y / target - 1):+0.0;-0.0;0.0}%"));

    private sealed class TouchPoint(LgGreyscaleStep step)
    {
        public LgGreyscaleStep Step { get; } = step;
        public double[] Gain = [1, 1, 1];
        public double[] BestGain = [1, 1, 1];
        public double BestDe = double.MaxValue;
        public double BestTarget;
        public CieXyz Best;
    }

    /// <summary>
    /// The end of the ladder: the panel has drifted since the first greys were set, so white is read
    /// again and every grey from 10 % up is checked against it, with the legal 100 % white that the
    /// super-white ladder only passes between two points. Greys that are off are corrected together,
    /// up to three times, and each keeps its best measured position.
    /// </summary>
    private async Task TouchUpAsync(IReadOnlyList<LgGreyscaleStep> order, CancellationToken ct)
    {
        const int passes = 3;
        var points = order.Where(s => !s.IsPeak && s.Ire >= LuminanceFromIre).DistinctBy(s => s.DpgIndex).ToList();
        if (LgGreyscaleLadder.LegalWhite(_options) is { } legal && points.All(p => p.DpgIndex != legal.DpgIndex)) points.Add(legal);
        if (points.Count == 0) return;
        var peak = order[0];
        Report("reading", "Touch-up | Reading white again", peak, null);
        var white = Median([await ReadStepAsync(peak, ct).ConfigureAwait(false), await ReadStepAsync(peak, ct).ConfigureAwait(false)]);
        if (!(white.Y > 0) || Math.Abs(white.Y / _whiteRef - 1) > 0.1)
        {
            Log?.Invoke(string.Create(CultureInfo.InvariantCulture, $"Greyscale touch-up skipped: white read {white.Y:0.00} after {_whiteRef:0.00} cd/m²."));
            return;
        }
        Log?.Invoke(string.Create(CultureInfo.InvariantCulture, $"Greyscale touch-up: white {_whiteRef:0.00} to {white.Y:0.00} cd/m²"));
        _whiteRef = white.Y;

        var start = (int[])_cur.Clone();
        var onTv = start;
        var touch = points.OrderByDescending(p => p.Ire).Select(p => new TouchPoint(p)).ToList();
        var pins = order.Where(s => !s.IsPeak).Select(s => LgDpgAnchor.Pin(s.DpgIndex)).ToList();
        int[] Curve(Func<TouchPoint, double[]> gain) => LgDpgCurve.BuildSdr(start,
            pins.Concat(touch.Select(t => new LgDpgAnchor(t.Step.DpgIndex, gain(t)[0], gain(t)[1], gain(t)[2]))), [peak.DpgIndex]);
        var todo = touch.ToList();
        for (int pass = 0; pass <= passes && todo.Count > 0; pass++)
        {
            if (pass > 0)
            {
                var next = Curve(t => t.Gain);
                Report("writing", $"Touch-up | Pass {pass} of up to {passes} | Correcting {todo.Count} greys", null, null);
                if (!await TryUploadAsync(next, ct).ConfigureAwait(false)) break;
                onTv = next;
            }
            var off = new List<TouchPoint>();
            foreach (var t in todo)
            {
                ct.ThrowIfCancellationRequested();
                var reading = await ReadStepAsync(t.Step, ct).ConfigureAwait(false);
                double target = LgGreyscaleMath.TargetLuminance(_options, t.Step, _whiteRef);
                if (!(target > 0) || !(reading.Y > 0)) continue;
                double de = LgGreyscaleMath.DeltaE(_options, reading, target);
                double error = reading.Y / target - 1;
                Report("reading", "Touch-up | " + AttemptText(t.Step, pass + 1, passes + 1, de, reading.Y, target), t.Step, reading, pass + 1, target, de);
                if (de < t.BestDe) (t.BestDe, t.BestGain, t.Best, t.BestTarget) = (de, (double[])t.Gain.Clone(), reading, target);
                if (Math.Abs(error) <= LuminanceTolerance && de <= LgGreyscaleMath.Limits(_options, t.Step.Ire).Target) continue;
                off.Add(t);
                var gain = LgGreyscaleMath.BodyGain(_options, reading, target, p3: _options.IsHdr);
                t.Gain = [.. t.Gain.Select((g, c) => Math.Clamp(g * Math.Pow(gain[c], 1 / 2.2), 0.94, 1.06))];
            }
            Log?.Invoke($"Greyscale touch-up pass {pass}: {off.Count} of {todo.Count} greys off by more than {100 * LuminanceTolerance:0.0}%");
            todo = off;
        }

        var final = Curve(t => t.BestGain);
        if (!final.AsSpan().SequenceEqual(onTv) && !await TryUploadAsync(final, ct).ConfigureAwait(false))
        {
            Log?.Invoke("The touched-up curve was not accepted; the last one that was stays.");
            final = onTv;
        }
        _cur = final;
        for (int i = 0; i < _anchors.Count; i++)
        {
            var a = _anchors[i];
            if (a.Skipped || touch.FirstOrDefault(t => t.Step.DpgIndex == a.Step.DpgIndex && t.Best.Y > 0) is not { } t) continue;
            _anchors[i] = a with { Reading = t.Best, TargetLuminance = t.BestTarget, DeltaE = t.BestDe };
        }
    }

    private double[] DpgAt(int idx) => [_cur[idx], _cur[idx + 1024], _cur[idx + 2048]];

    // SDR inner loop (one anchor).
    private async Task<AnchorOutcome> SdrAnchorAsync(LgGreyscaleStep step, int budget, CancellationToken ct)
    {
        var o = new AnchorOutcome();
        double ire = step.Ire;
        int idx = step.DpgIndex;
        bool isPeak = step.IsPeak;
        bool isWhiteBody = !isPeak && ire >= 99;
        var limits = LgGreyscaleMath.Limits(_options, ire);
        const double lowIre = 5, highIre = 85;
        const int revertBudget = 4;
        double initialMs = isPeak ? 0.5 : 1.0, ms = initialMs;
        double gamma = 2.2;
        double? bestDe = null, prevDe = null;
        var bestDpg = (int[])_cur.Clone();
        var bestDone = _done.ToList();
        CieXyz? bestReading = null;
        int reverts = 0, escalations = 0, uploadStreak = 0;
        bool outOfSync = false, pending = false;
        double acceptedDe = 0;
        int[]? acceptedDpg = null;
        List<LgDpgAnchor>? acceptedDone = null;
        double? yPrev = null;
        double[]? dpgPrev = null;
        int errSignPrev = 0, flips = 0;
        double oscDamp = 1;
        int? lockIdx = null;
        bool firstPeak = true;
        double tl = 0;

        for (int i = 1; i <= budget; i++)
        {
            ct.ThrowIfCancellationRequested();
            _iterations++;
            o.Iterations++;
            var reading = await ReadStepAsync(step, ct).ConfigureAwait(false);
            double y = reading.Y;
            tl = isPeak ? y : LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef);
            if (!(tl > 0)) tl = _whiteRef;
            if (isPeak && y > 0) _whiteRef = y;
            double de = isPeak ? LgGreyscaleMath.ChromaDeltaE(_options, reading) : LgGreyscaleMath.DeltaE(_options, reading, tl);
            Report("reading", AttemptText(step, i, budget, de, y, tl), step, reading, i, tl, de, bestDe);

            if (yPrev is > 0 && dpgPrev is not null && dpgPrev.All(v => v > 0))
            {
                double yRatio = y / yPrev.Value;
                var now = DpgAt(idx);
                var r = new double[3];
                for (int c = 0; c < 3; c++) r[c] = now[c] / dpgPrev[c];
                if (yRatio > 0 && r.All(v => v > 0 && Math.Abs(Math.Log(v)) > 0.015) && Math.Abs(Math.Log(yRatio)) > 0.05)
                {
                    var g = r.Select(v => Math.Log(yRatio) / Math.Log(v)).ToArray();
                    if (g.All(v => v > 1 && v < 7)) gamma = 0.3 * g.Average() + 0.7 * gamma;
                }
            }
            gamma = Math.Clamp(gamma, 1.5, 5.5);
            double dampExp = 1 / gamma;
            yPrev = y;
            dpgPrev = DpgAt(idx);
            bool convNow = de <= limits.Target;
            if (convNow) o.Converged = true;

            if (!pending)
            {
                if (bestDe is null || de < bestDe)
                {
                    bestDe = de;
                    bestDpg = (int[])_cur.Clone();
                    bestDone = _done.ToList();
                    bestReading = reading;
                    reverts = 0;
                    ms = Math.Min(ms * 2, initialMs);
                }
                else if ((ire < lowIre || ire >= highIre) && prevDe is not null && de > prevDe && reverts < revertBudget)
                {
                    _cur = (int[])bestDpg.Clone();
                    _done = bestDone.ToList();
                    outOfSync = true;
                    reverts++;
                    if (ms > 0.001) ms *= 0.5;
                    Report("adjusting", $"{step.Label} | Attempt {i} | Result worsened (ΔE {de:0.000}); restoring best {bestDe:0.000} and reducing step size", step, reading, i, tl, de, bestDe);
                    if (ire < lowIre && bestDe <= limits.Target && reverts >= 2) break;
                    if (reverts >= revertBudget)
                    {
                        if (ire < lowIre && bestDe > limits.Target * 4 && escalations < 2)
                        {
                            escalations++;
                            reverts = 0;
                            ms = initialMs;
                        }
                        else break;
                    }
                }
                prevDe = de;
            }

            bool onLuminance = OnLuminance(step, isPeak, y, tl, i);
            if (!pending && onLuminance && de < limits.Acceptance)
            {
                o.Converged = true;
                break;
            }
            if (!pending && onLuminance && de < limits.Skip)
            {
                o.Converged = true;
                break;
            }
            bool refine = convNow && !pending && onLuminance && de >= limits.Acceptance && i <= 3;
            if (refine)
            {
                pending = true;
                acceptedDe = de;
                acceptedDpg = (int[])_cur.Clone();
                acceptedDone = _done.ToList();
            }
            else if (pending)
            {
                if (de < acceptedDe)
                {
                    bestDe = de;
                    bestReading = reading;
                }
                else
                {
                    _cur = acceptedDpg!;
                    _done = acceptedDone!;
                    if (await TryUploadAsync(_cur, ct).ConfigureAwait(false))
                    {
                        var again = await ReadStepAsync(step, ct).ConfigureAwait(false);
                        double againDe = isPeak ? LgGreyscaleMath.ChromaDeltaE(_options, again) : LgGreyscaleMath.DeltaE(_options, again, tl);
                        bestDe = againDe;
                        bestReading = again;
                    }
                    else bestDe = acceptedDe;
                }
                bestDpg = (int[])_cur.Clone();
                bestDone = _done.ToList();
                break;
            }
            if (convNow && !pending && onLuminance) break;

            // Gains.
            double[] g3;
            if (isPeak)
            {
                var rgb = LgGreyscaleMath.PeakRgb(reading, _options, false);
                int lk;
                if (lockIdx is { } held) lk = held;
                else
                {
                    lk = 0;
                    for (int c = 1; c < 3; c++) if (rgb[c] < rgb[lk]) lk = c;
                }
                g3 = new double[3];
                for (int c = 0; c < 3; c++)
                {
                    double g = rgb[c] > 0 ? rgb[lk] / rgb[c] : 1;
                    g3[c] = c == lk ? 1 : Math.Max(g, 0.5);
                    if (!double.IsFinite(g3[c])) g3[c] = 1;
                }
                // Lock for the next attempt: keep it while within 1 % of the minimum; on the first
                // attempt prefer red when it is within 1 % of the minimum.
                int min = 0;
                for (int c = 1; c < 3; c++) if (rgb[c] < rgb[min]) min = c;
                if (lockIdx is { } prev && rgb[prev] <= rgb[min] * 1.01) min = prev;
                else if (firstPeak && rgb[0] <= rgb[min] * 1.01) min = 0;
                lockIdx = min;
                firstPeak = false;
            }
            else
            {
                g3 = LgGreyscaleMath.BodyGain(_options, reading, tl, p3: false);
                if (ire < lowIre && tl > LgGreyscaleMath.MeterFloor && y <= LgGreyscaleMath.MeterFloor) g3 = [2.0, 2.0, 2.0];
            }

            double floor = isPeak ? 0.6 : ire < lowIre ? 0.5 : 0.8;
            var s = new double[3];
            if (isPeak)
            {
                for (int c = 0; c < 3; c++) s[c] = Math.Max(1 + (LgGreyscaleMath.Damp(g3[c], floor, dampExp) - 1) * ms, floor);
                int smallest = g3[0] <= g3[1] && g3[0] <= g3[2] ? 0 : g3[1] <= g3[0] && g3[1] <= g3[2] ? 1 : 2;
                for (int c = 0; c < 3; c++) s[c] = Math.Min(s[c], c == smallest ? 1.25 : 1.0);
                for (int c = 0; c < 3; c++) if (g3[c] < 1 && s[c] < g3[c]) s[c] = g3[c];
            }
            else
            {
                double exp = dampExp;
                if (y > 0 && tl > 0 && ire >= lowIre && g3.Max() - g3.Min() < 0.03 && y / tl > 1.012) exp = Math.Max(0.9, dampExp);
                double err = tl - y;
                int sign = err > 0 ? 1 : err < 0 ? -1 : 0;
                if (sign != 0 && errSignPrev != 0) flips = sign != errSignPrev ? flips + 1 : 0;
                if (sign != 0) errSignPrev = sign;
                bool oscillating = flips >= 2;
                double gRescue = Math.Min(gamma, 3.0);
                bool stuck = ire >= lowIre && i >= 3 && de > limits.Target && gRescue > 2.6 && gamma <= 3.5 && !isWhiteBody && !oscillating && oscDamp >= 1;
                double stuckMult = stuck ? Math.Min(1 + 0.5 * ((gRescue - 2.6) / 0.4), 1.5) : 1;
                for (int c = 0; c < 3; c++) s[c] = Math.Max(1 + (LgGreyscaleMath.Damp(g3[c], floor, exp) - 1) * ms * stuckMult, floor);
                double ceiling = ire < lowIre ? 2.0 : 1.25;
                if (stuck) ceiling = Math.Max(ceiling, Math.Clamp(1.25 + 0.25 * ((gRescue - 2.6) / 0.4), 1.25, 1.5));
                if ((oscillating || oscDamp < 1) && !isWhiteBody)
                {
                    if (oscillating) oscDamp = Math.Max(oscDamp * 0.5, 0.125);
                    double oscCeiling = Math.Max(1 + (ceiling - 1) * oscDamp, 1.02);
                    ceiling = Math.Min(ceiling, oscCeiling);
                    double oscFloor = Math.Max(1 - (1 - floor) * oscDamp, floor);
                    for (int c = 0; c < 3; c++) s[c] = Math.Max(s[c], oscFloor);
                }
                for (int c = 0; c < 3; c++) s[c] = Math.Min(s[c], ceiling);
                if (isWhiteBody)
                    for (int c = 0; c < 3; c++) if (g3[c] < 1 && s[c] < g3[c]) s[c] = g3[c];
            }

            var move = new LgDpgAnchor(idx, s[0], s[1], s[2]);
            _cur = LgDpgCurve.BuildSdr(_cur, _done.Append(move), _seeds);
            Report("writing", $"{step.Label} | Attempt {i} | Uploading R×{s[0]:0.000} G×{s[1]:0.000} B×{s[2]:0.000}", step, reading, i, tl, de, bestDe);
            if (!await TryUploadAsync(_cur, ct).ConfigureAwait(false))
            {
                if (++uploadStreak >= 3)
                {
                    o.UploadFailed = true;
                    break;
                }
                continue;
            }
            uploadStreak = 0;
            _done.Add(move);
        }

        if (bestDe is not null && !pending && !o.UploadFailed)
        {
            bool differs = !_cur.AsSpan().SequenceEqual(bestDpg);
            if (differs || outOfSync)
            {
                _cur = (int[])bestDpg.Clone();
                _done = bestDone.ToList();
                if (!await TryUploadAsync(_cur, ct).ConfigureAwait(false)) o.UploadFailed = true;
            }
        }
        o.BestDe = bestDe;
        o.BestReading = bestReading;
        o.TargetLuminance = isPeak ? bestReading?.Y ?? tl : LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef);
        return o;
    }

    // HDR10 and Dolby Vision anchor loop.
    // HDR white is graded with the full Delta E ITP against the target white at its own measured
    // luminance; only the SDR peak uses the chroma-only form.
    private double WhiteDeltaE(CieXyz reading) => LgGreyscaleMath.DeltaE(_options, reading, reading.Y);

    private async Task<AnchorOutcome> HdrAnchorAsync(LgGreyscaleStep step, int budget, bool isWhite, CancellationToken ct)
    {
        var o = new AnchorOutcome();
        double ire = step.Ire;
        int idx = step.DpgIndex;
        const double lowIre = 5, veryLowIre = 2, highIre = 80;
        var limits = LgGreyscaleMath.Limits(_options, ire);
        double gamma = Math.Clamp(LgGreyscaleMath.ExpectedGamma(_options.Signal, ire), 1.5, 3.0);
        double ms = 1, initialMs = 1;
        double? bestDe = null, prevDe = null;
        var bestDpg = (int[])_cur.Clone();
        var bestDone = _done.ToList();
        CieXyz? bestReading = null;
        int reverts = 0, escalations = 0, uploadStreak = 0;
        bool outOfSync = false, pending = false;
        double acceptedDe = 0;
        int[]? acceptedDpg = null;
        List<LgDpgAnchor>? acceptedDone = null;
        double? yPrev = null;
        double[]? dpgPrev = null;
        int? lockIdx = null;
        double[]? k = null;
        int[] kCount = [0, 0, 0];
        double[]? learnM = null, learnD = null;
        double lastSpan = 0;
        double tl = 0;

        // Probe read, with a geometric probe-up when the anchor sits under the meter floor.
        var probe = await ReadStepAsync(step, ct).ConfigureAwait(false);
        double probeTarget = Math.Max(LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef), LgGreyscaleMath.MeterFloor);
        bool probeUp = false;
        if (probe.Y < probeTarget && probe.Y < LgGreyscaleMath.MeterFloor * 10)
        {
            probeUp = true;
            var baseCurve = (int[])_cur.Clone();
            double gLo = 1, gHi = 0;
            double? bestG = null, bestY = null;
            CieXyz? bestRd = null;
            async Task<double?> Try(double g)
            {
                _cur = LgDpgCurve.BuildHdr(baseCurve, _done.Append(new LgDpgAnchor(idx, g, g, g)));
                if (!await TryUploadAsync(_cur, ct).ConfigureAwait(false)) return null;
                var rd = await ReadStepAsync(step, ct).ConfigureAwait(false);
                if (bestY is null || Math.Abs(rd.Y - probeTarget) < Math.Abs(bestY.Value - probeTarget))
                {
                    bestG = g;
                    bestY = rd.Y;
                    bestRd = rd;
                }
                return rd.Y;
            }
            double gain = 2;
            for (int p = 1; p <= 6; p++)
            {
                var yy = await Try(gain).ConfigureAwait(false);
                if (yy is null) break;
                if (yy >= probeTarget)
                {
                    gHi = gain;
                    break;
                }
                gLo = gain;
                gain *= 2;
            }
            if (gHi > 0 && bestY > probeTarget * 1.5)
            {
                for (int b = 1; b <= 3; b++)
                {
                    if (bestY >= probeTarget * 0.7 && bestY <= probeTarget * 1.5) break;
                    double mid = Math.Sqrt(gLo * gHi);
                    if (mid <= gLo + 1e-9 || mid >= gHi - 1e-9) break;
                    var yy = await Try(mid).ConfigureAwait(false);
                    if (yy is null) break;
                    if (yy >= probeTarget) gHi = mid;
                    else gLo = mid;
                }
            }
            if (bestG is { } bg)
            {
                _cur = LgDpgCurve.BuildHdr(baseCurve, _done.Append(new LgDpgAnchor(idx, bg, bg, bg)));
                await TryUploadAsync(_cur, ct).ConfigureAwait(false);
                if (bestRd is { } brd) probe = brd;
            }
        }
        CieXyz? reuse = !probeUp && probe.Y > 0 ? probe : null;

        for (int i = 1; i <= budget; i++)
        {
            ct.ThrowIfCancellationRequested();
            _iterations++;
            o.Iterations++;
            CieXyz reading;
            if (i == 1 && reuse is { } pr)
            {
                double ptl = isWhite ? pr.Y : LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef);
                double pde = isWhite ? WhiteDeltaE(pr) : LgGreyscaleMath.DeltaE(_options, pr, ptl);
                reading = pde > limits.Target ? pr : await ReadStepAsync(step, ct).ConfigureAwait(false);
            }
            else reading = await ReadStepAsync(step, ct).ConfigureAwait(false);
            double y = reading.Y;
            tl = isWhite ? y : LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef);
            if (!(tl > 0)) tl = _whiteRef;
            double de = isWhite ? WhiteDeltaE(reading) : LgGreyscaleMath.DeltaE(_options, reading, tl);
            Report("reading", AttemptText(step, i, budget, de, y, tl), step, reading, i, tl, de, bestDe);

            if (yPrev is > 0 && dpgPrev is not null && dpgPrev.All(v => v > 0))
            {
                double yRatio = y / yPrev.Value;
                var now = DpgAt(idx);
                var r = new double[3];
                for (int c = 0; c < 3; c++) r[c] = now[c] / dpgPrev[c];
                if (yRatio > 0 && r.All(v => v > 0 && Math.Abs(Math.Log(v)) > 0.05) && Math.Abs(Math.Log(yRatio)) > 0.05)
                {
                    var g = r.Select(v => Math.Log(yRatio) / Math.Log(v)).ToArray();
                    if (g.All(v => v > 1 && v < 4)) gamma = 0.3 * g.Average() + 0.7 * gamma;
                }
            }
            gamma = Math.Clamp(gamma, 1.5, 3.0);
            double dampExp = 1 / gamma;
            yPrev = y;
            dpgPrev = DpgAt(idx);
            bool convNow = de <= limits.Target;
            if (convNow) o.Converged = true;

            if (!pending)
            {
                if (bestDe is null || de < bestDe)
                {
                    bestDe = de;
                    bestDpg = (int[])_cur.Clone();
                    bestDone = _done.ToList();
                    bestReading = reading;
                    reverts = 0;
                    ms = Math.Min(ms * 2, initialMs);
                }
                else if (isWhite && de > bestDe + 0.08 && lastSpan > 0.004)
                {
                    _cur = (int[])bestDpg.Clone();
                    _done = bestDone.ToList();
                    reverts++;
                    ms = Math.Max(ms * 0.5, 0.125);
                    if (reverts >= 4 || ms <= 0.13)
                    {
                        if (await TryUploadAsync(_cur, ct).ConfigureAwait(false))
                        {
                            var verify = await ReadStepAsync(step, ct).ConfigureAwait(false);
                            bestReading = verify;
                        }
                        else o.UploadFailed = true;
                        outOfSync = false;
                        bestDpg = (int[])_cur.Clone();
                        break;
                    }
                    outOfSync = true;
                }
                else if (!isWhite && (ire <= lowIre || ire >= highIre) && prevDe is not null && de > prevDe + 0.12)
                {
                    _cur = (int[])bestDpg.Clone();
                    _done = bestDone.ToList();
                    outOfSync = true;
                    reverts++;
                    if (ms > 0.001) ms *= 0.5;
                    int revertBudget = ire < veryLowIre ? 4 : 3;
                    if (ire <= lowIre && bestDe <= limits.Target && reverts >= 2) break;
                    if (reverts >= revertBudget)
                    {
                        if (ire <= lowIre && bestDe > limits.Target * 4 && escalations < 2)
                        {
                            escalations++;
                            reverts = 0;
                            ms = initialMs;
                        }
                        else break;
                    }
                }
                prevDe = de;
            }

            bool onLuminance = OnLuminance(step, isWhite, y, tl, i);
            if (!pending && onLuminance && de < limits.Skip)
            {
                o.Converged = true;
                break;
            }
            if (!pending && onLuminance && de < limits.Acceptance)
            {
                pending = true;
                acceptedDe = de;
                acceptedDpg = (int[])_cur.Clone();
                acceptedDone = _done.ToList();
            }
            else if (pending)
            {
                if (de < acceptedDe)
                {
                    bestDe = de;
                    bestReading = reading;
                }
                else
                {
                    _cur = acceptedDpg!;
                    _done = acceptedDone!;
                    if (await TryUploadAsync(_cur, ct).ConfigureAwait(false))
                    {
                        var again = await ReadStepAsync(step, ct).ConfigureAwait(false);
                        bestDe = isWhite ? WhiteDeltaE(again) : LgGreyscaleMath.DeltaE(_options, again, tl);
                        bestReading = again;
                    }
                    else bestDe = acceptedDe;
                }
                bestDpg = (int[])_cur.Clone();
                bestDone = _done.ToList();
                break;
            }
            if (convNow && !pending && onLuminance) break;

            double[] g3;
            if (isWhite)
            {
                var rgb = LgGreyscaleMath.PeakRgb(reading, _options, true);
                var dpgNow = DpgAt(idx);
                k ??= [gamma, gamma, gamma];
                // Learn each channel's response: observed light ratio over commanded DPG ratio.
                if (learnM is not null && learnD is not null)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        if (learnM[c] > 0 && learnD[c] > 0 && rgb[c] > 0 && dpgNow[c] > 0)
                        {
                            double cmd = dpgNow[c] / learnD[c], obs = rgb[c] / learnM[c];
                            if (cmd > 0 && obs > 0 && Math.Abs(Math.Log(cmd)) > 0.005)
                            {
                                double kk = Math.Log(obs) / Math.Log(cmd);
                                if (double.IsFinite(kk) && kk > 0 && kk < 1e6)
                                {
                                    kk = Math.Clamp(kk, 0.3, 4.0);
                                    k[c] = kCount[c] > 0 ? 0.5 * kk + 0.5 * k[c] : kk;
                                    kCount[c]++;
                                }
                            }
                        }
                    }
                }
                learnM = rgb;
                learnD = dpgNow;
                if (lockIdx is null)
                {
                    int lk = 0;
                    for (int c = 1; c < 3; c++) if (rgb[c] < rgb[lk]) lk = c;
                    lockIdx = lk;
                }
                int lock3 = lockIdx.Value;
                g3 = [1, 1, 1];
                double lockValue = rgb[lock3];
                if (lockValue > 0)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        if (c == lock3 || !(rgb[c] > 0)) continue;
                        double need = lockValue / rgb[c];
                        if (Math.Abs(need - 1) < 0.002) continue;
                        double g = Math.Pow(need, 1 / k[c]);
                        if (!double.IsFinite(g)) g = 1;
                        g = Math.Clamp(g, 0.5, 2.0);
                        if (dpgNow[c] > 0) g = Math.Min(g, 32767.0 / dpgNow[c]);
                        g3[c] = g;
                    }
                }
                double span = g3.Max(v => Math.Abs(v - 1));
                double resid = 0;
                if (lockValue > 0)
                    for (int c = 0; c < 3; c++)
                        if (c != lock3 && rgb[c] > 0) resid = Math.Max(resid, Math.Abs(rgb[c] / lockValue - 1));
                bool stop = (resid <= 0.004 && de > limits.Target) || (span < 0.002 && resid > 0.004 && de > limits.Target);
                if (stop)
                {
                    if (bestDe is not null)
                    {
                        _cur = (int[])bestDpg.Clone();
                        _done = bestDone.ToList();
                    }
                    if (await TryUploadAsync(_cur, ct).ConfigureAwait(false))
                    {
                        var verify = await ReadStepAsync(step, ct).ConfigureAwait(false);
                        bestReading = verify;
                    }
                    else o.UploadFailed = true;
                    bestDpg = (int[])_cur.Clone();
                    outOfSync = false;
                    break;
                }
            }
            else
            {
                g3 = LgGreyscaleMath.BodyGain(_options, reading, tl, p3: true);
            }

            double floor = isWhite ? 0.6 : ire <= lowIre ? 0.5 : 0.8;
            double mult = ire >= highIre ? 2.0 : 1.0;
            var s = new double[3];
            for (int c = 0; c < 3; c++)
            {
                s[c] = isWhite ? 1 + (g3[c] - 1) * ms : 1 + (LgGreyscaleMath.Damp(g3[c], floor, dampExp) - 1) * ms * mult;
                s[c] = Math.Clamp(s[c], floor, 1.25);
            }
            if (isWhite) lastSpan = s.Max(v => Math.Abs(v - 1));

            _cur = LgDpgCurve.BuildHdr(_cur, _done.Append(new LgDpgAnchor(idx, s[0], s[1], s[2])));
            Report("writing", $"{step.Label} | Attempt {i} | Uploading R×{s[0]:0.000} G×{s[1]:0.000} B×{s[2]:0.000}", step, reading, i, tl, de, bestDe);
            if (!await TryUploadAsync(_cur, ct).ConfigureAwait(false))
            {
                if (++uploadStreak >= 3)
                {
                    o.UploadFailed = true;
                    break;
                }
                continue;
            }
            uploadStreak = 0;
        }

        if (bestDe is not null && !pending && !o.UploadFailed)
        {
            bool differs = !_cur.AsSpan().SequenceEqual(bestDpg);
            if (differs || outOfSync)
            {
                _cur = (int[])bestDpg.Clone();
                _done = bestDone.ToList();
                if (!await TryUploadAsync(_cur, ct).ConfigureAwait(false)) o.UploadFailed = true;
            }
        }
        o.BestDe = bestDe;
        o.BestReading = bestReading;
        o.TargetLuminance = isWhite ? bestReading?.Y ?? tl : LgGreyscaleMath.TargetLuminance(_options, step, _whiteRef);
        return o;
    }
}

/// <summary>The 1D DPG upload failed every retry.</summary>
public sealed class LgGreyscaleUploadException(string message) : Exception(message);
