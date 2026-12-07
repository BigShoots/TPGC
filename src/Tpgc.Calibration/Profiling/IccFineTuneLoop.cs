using System.Globalization;

namespace Tpgc.Calibration.Profiling;

/// <summary>State of one step of the fine-tune progress list.</summary>
public enum FineTuneStepState
{
    Pending,
    Active,
    Done,
    Error,
    Skipped,
}

/// <summary>Keys of the fine-tune progress steps, in display order.</summary>
public static class FineTuneSteps
{
    public const string Apply = "apply";
    public const string Grey = "grey";
    public const string Color = "color";
    public const string Tune = "tune";
    public const string Evaluate = "evaluate";
    public const string Finalize = "finalize";

    /// <summary>Every step with its label.</summary>
    public static IReadOnlyList<(string Key, string Label)> All { get; } =
    [
        (Apply, "Apply the profile on the target computer"),
        (Grey, "Read the grey ladder through the applied profile"),
        (Color, "Read colour patches through the applied profile"),
        (Tune, "Compute corrections and update the profile"),
        (Evaluate, "Evaluate convergence"),
        (Finalize, "Keep the best measured pass"),
    ];
}

/// <summary>Told what a fine-tune session is doing, for the progress dialog.</summary>
public interface IFineTuneObserver
{
    /// <summary>A pass starts: every step but Finalize (and a skipped colour step) goes back to pending.</summary>
    void Pass(int pass);

    void Step(string key, FineTuneStepState state, string? detail = null);

    /// <summary>A line for the session history under the steps.</summary>
    void Note(string text);

    /// <summary>The session stopped: the active step is marked failed with this message.</summary>
    void Error(string message);
}

/// <summary>A grey-ladder patch: a level and its 10-bit code.</summary>
public sealed record FineTunePatch(double Percent, int Code, int InputMax = 1023)
{
    public string Name => Percent.ToString("0.##", CultureInfo.InvariantCulture) + "%";
}

/// <summary>What the session needs from the application: applying profiles and measuring through them.</summary>
public interface IFineTuneHost
{
    /// <summary>Installs a profile on the target computer and applies it to the display.</summary>
    Task InstallAsync(string profilePath, CancellationToken cancellationToken);

    /// <summary>Reads grey patches through the applied profile; progress is the number of patches read.</summary>
    Task<IReadOnlyList<FineTuneReading>> ReadGreyAsync(IReadOnlyList<FineTunePatch> patches, IProgress<int>? progress, CancellationToken cancellationToken);

    /// <summary>Reads the colour chart through the applied profile, with its targets.</summary>
    Task<IReadOnlyList<FineTuneColorReading>> ReadColorsAsync(IProgress<int>? progress, CancellationToken cancellationToken);

    /// <summary>Patches in the colour chart.</summary>
    int ColorPatchCount { get; }
}

/// <summary>Options of a fine-tune session.</summary>
public sealed record FineTuneLoopOptions
{
    /// <summary>Most passes in a session.</summary>
    public int MaxPasses { get; init; } = 4;

    /// <summary>Grey tolerance in ΔE ITP.</summary>
    public double TargetDe { get; init; } = 1.0;

    /// <summary>Colour tolerance in ΔE2000.</summary>
    public double TargetColorDe { get; init; } = 2.0;

    /// <summary>The profile is HDR10. The grey ladder starts with checks against its measured peak and PQ roll-off.</summary>
    public bool Hdr { get; init; } = true;

    /// <summary>Colour patches are read and corrected as well as the grey ladder.</summary>
    public bool TuneColor { get; init; } = true;

    /// <summary>A session id; a new one is made when null.</summary>
    public string? SessionId { get; init; }
}

/// <summary>One measured pass of a session.</summary>
public sealed record FineTunePass(int Pass, FineTuneResult Result)
{
    public FineTuneBeforeDe De => Result.BeforeDe;
    public double Worst => Result.WorstDe;
    public double Score => Result.SelectionScore > 0 ? Result.SelectionScore : Result.WorstDe;
    public double? ColorMean => Result.ColorDe?.Mean;
    public bool Converged => Result.Converged;

    /// <summary>The pass kept by finalize.</summary>
    public bool Selected { get; init; }
}

/// <summary>How a session ended.</summary>
public sealed record FineTuneLoopResult
{
    public bool Ok { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }

    /// <summary>The parent profile file name.</summary>
    public string Parent { get; init; } = "";

    /// <summary>Result of the kept pass, with the final file name.</summary>
    public FineTuneResult? Result { get; init; }

    public FineTuneFinalizeResult? Selection { get; init; }
    public IReadOnlyList<FineTunePass> Passes { get; init; } = [];

    /// <summary>The profile kept, or an empty string when nothing was written.</summary>
    public string File => Selection?.File ?? Result?.File ?? "";
}

/// <summary>
/// A fine-tune session, after the PGenerator+ WebUI: each pass applies the current profile on
/// the target computer, reads the grey ladder (HDR: peak and two PQ probes first) and the colour
/// chart through it, writes a corrected copy, and checks convergence. A session ends when a pass
/// converges, stops improving, or the pass budget runs out; the best measured pass is then kept
/// and applied again. A failure or cancel after a measured pass still restores the best checkpoint.
/// </summary>
public sealed class IccFineTuneLoop
{
    /// <summary>The grey ladder in percent, 66% first as the HDR pipeline canary.</summary>
    public static IReadOnlyList<int> LadderPercents { get; } =
        [66, 0, 5, 10, 15, 20, 25, 30, 40, 50, 55, 58, 60, 62, 64, 68, 70, 72, 74, 75, 76, 78, 80, 85, 90, 95, 100];

    private const double DefaultMasteringNits = 1000;
    private static readonly double[] HdrProbeLevels = [100, 50, 66];

    private readonly IFineTuneHost _host;
    private readonly IFineTuneObserver _observer;
    private readonly Func<FineTuneRequest, CancellationToken, Task<FineTuneResult>> _tune;
    private readonly Func<string, string, FineTuneFinalizeResult> _finalize;
    private readonly string _outputDirectory;

    /// <param name="outputDirectory">Where the tuned profile and the session checkpoints are written.</param>
    /// <param name="profileCheck">The before/after self-check of each pass, or null for none.</param>
    /// <param name="tune">Replaces the engine pass (tests).</param>
    /// <param name="finalize">Replaces the engine finalize (tests).</param>
    public IccFineTuneLoop(IFineTuneHost host, IFineTuneObserver observer, string outputDirectory,
        IccFineTuneProfileCheck? profileCheck = null,
        Func<FineTuneRequest, CancellationToken, Task<FineTuneResult>>? tune = null,
        Func<string, string, FineTuneFinalizeResult>? finalize = null)
    {
        _host = host;
        _observer = observer;
        _outputDirectory = outputDirectory;
        _tune = tune ?? ((request, ct) => IccFineTune.RunAsync(request, outputDirectory, profileCheck, ct));
        _finalize = finalize ?? ((session, stem) => IccFineTune.FinalizeSession(outputDirectory, session, stem));
    }

    /// <summary>The grey patches of the ladder at 10-bit codes.</summary>
    public static IReadOnlyList<FineTunePatch> Ladder() =>
        LadderPercents.Select(p => new FineTunePatch(p, (int)Math.Round(p * 1023 / 100.0, MidpointRounding.AwayFromZero))).ToList();

    /// <summary>
    /// The output stem of a session: the parent stem without a "-FineTuned" suffix, plus
    /// "-FineTuned"; characters a stem cannot hold become underscores so every pass writes the same file.
    /// </summary>
    public static string SessionStem(string parentFileName)
    {
        var stem = Path.GetFileName(parentFileName);
        if (stem.EndsWith(".icc", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        stem = System.Text.RegularExpressions.Regex.Replace(stem, @"-FineTuned(?:-\d+)?$", "");
        stem = System.Text.RegularExpressions.Regex.Replace(stem, @"[^A-Za-z0-9._()-]", "_").Replace("..", "_");
        if (stem.Length > 70) stem = stem[..70];
        if (stem.Length == 0) stem = "profile";
        return stem + "-FineTuned";
    }

    /// <summary>A new session id: 32 hex digits.</summary>
    public static string NewSessionId() => Guid.NewGuid().ToString("N");

    private static void CheckHdrProbes(IReadOnlyList<FineTunePatch> patches, IReadOnlyList<FineTuneReading> readings,
        IDictionary<double, double> baseline)
    {
        if (readings.Count != patches.Count)
            throw new FineTuneStopException("The HDR grey checks did not finish.");

        double peak = readings[0].Y;
        double mastering = readings[0].MaxLuma is > 0 and <= 10000 ? readings[0].MaxLuma!.Value : DefaultMasteringNits;
        bool firstPass = baseline.Count == 0;
        for (int i = 0; i < patches.Count; i++)
        {
            var patch = patches[i];
            double nits = readings[i].Y;
            if (readings[i].Error || !double.IsFinite(nits) || nits <= 0)
                throw new FineTuneStopException($"The {patch.Name} HDR grey check did not return a usable luminance reading.");

            if (firstPass)
            {
                if (i > 0)
                {
                    double expected = IccFineTune.HdrGreyTarget(patch.Code / (double)patch.InputMax, mastering, peak);
                    if (Math.Abs(nits / expected - 1) > 0.12)
                        throw new FineTuneStopException(FormattableString.Invariant(
                            $"The {patch.Name} grey check read {nits:0} cd/m². The PQ roll-off target is {expected:0} cd/m² with the measured {peak:0} cd/m² peak and {mastering:0} cd/m² mastering level."));
                }
                baseline[patch.Percent] = nits;
            }
            else if (nits < baseline[patch.Percent] * 0.90)
            {
                throw new FineTuneStopException(FormattableString.Invariant(
                    $"The display pipeline degraded between passes ({patch.Name} grey fell from {baseline[patch.Percent]:0} to {nits:0} cd/m²). Keeping the best measured pass."));
            }
        }
    }

    /// <summary>
    /// Whether the session should stop after the latest pass, and the step message saying why. A pass that regressed by more than 3% against the best earlier score measures the damped recovery
    /// candidate next; grey and colour both within 3% of the previous pass is a stall.
    /// </summary>
    public static (bool Stop, string Message) Evaluate(IReadOnlyList<FineTunePass> passes, int pass, int maxPasses)
    {
        var now = passes[^1];
        if (now.Converged) return (true, "Converged — the applied profile meets the tolerance everywhere");
        if (passes.Count > 1)
        {
            var was = passes[^2];
            var prior = passes.Take(passes.Count - 1).Select(p => p.Score).Where(double.IsFinite).DefaultIfEmpty(double.NaN).Min();
            if (double.IsFinite(now.Score) && double.IsFinite(prior) && now.Score > prior * 1.03)
            {
                return pass < maxPasses
                    ? (false, $"This pass regressed — measuring the damped recovery candidate in pass {pass + 1}")
                    : (true, "Pass budget reached after a regression — keeping the best measured pass");
            }
            bool greyStalled = !double.IsFinite(now.Worst) || !double.IsFinite(was.Worst) || now.Worst > was.Worst * 0.97;
            bool colourStalled = now.ColorMean is not { } col || was.ColorMean is not { } colWas || col > colWas * 0.97;
            if (greyStalled && colourStalled) return (true, "No meaningful improvement over the last pass — stopping and keeping the best pass");
        }
        return pass < maxPasses
            ? (false, $"Still improving — continuing to pass {pass + 1}")
            : (true, "Pass budget reached — keeping the best measured pass");
    }

    private static string Fixed(double value) => double.IsFinite(value) ? value.ToString("0.00", CultureInfo.InvariantCulture) : "--";

    /// <summary>Runs a session on <paramref name="parentPath"/>.</summary>
    public async Task<FineTuneLoopResult> RunAsync(string parentPath, FineTuneLoopOptions options, CancellationToken cancellationToken)
    {
        var parentName = Path.GetFileName(parentPath);
        var stem = SessionStem(parentName);
        var tunedPath = Path.Combine(_outputDirectory, stem + ".icc");
        var session = options.SessionId ?? NewSessionId();
        var passes = new List<FineTunePass>();
        var currentPath = parentPath;
        bool sessionStarted = false, finalized = false;
        var baseline = new Dictionary<double, double>();
        var ladder = Ladder();
        var probes = options.Hdr ? HdrProbeLevels.Select(level => ladder.Single(p => p.Percent == level)).ToArray() : [];
        var remaining = options.Hdr ? ladder.Except(probes).ToArray() : [];
        try
        {
            for (int pass = 1; pass <= options.MaxPasses; pass++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Pass 1 needs authority for a useful correction; later passes are residual edits.
                double damping = pass == 1 ? 0.5 : 0.35;
                _observer.Pass(pass);
                var currentName = Path.GetFileName(currentPath);
                _observer.Step(FineTuneSteps.Apply, FineTuneStepState.Active, $"Installing {currentName} on the target computer and applying it to the display");
                await _host.InstallAsync(currentPath, cancellationToken).ConfigureAwait(false);
                _observer.Step(FineTuneSteps.Apply, FineTuneStepState.Done, $"Installed {currentName}");

                _observer.Step(FineTuneSteps.Grey, FineTuneStepState.Active, "Starting the grey ladder reads...");
                var readings = new List<FineTuneReading>(ladder.Count);
                int offset = 0;
                var greyProgress = new SyncProgress(n => _observer.Step(FineTuneSteps.Grey, FineTuneStepState.Active,
                    $"Reading level {Math.Min(ladder.Count, offset + n)}/{ladder.Count}"));
                if (options.Hdr)
                {
                    var check = await _host.ReadGreyAsync(probes, greyProgress, cancellationToken).ConfigureAwait(false);
                    CheckHdrProbes(probes, check, baseline);
                    _observer.Note(FormattableString.Invariant(
                        $"Pass {pass} HDR grey checks. White {check[0].Y:0.0}, 50% {check[1].Y:0.0}, 66% {check[2].Y:0.0} cd/m²."));
                    readings.AddRange(check);
                    offset = probes.Length;
                    readings.AddRange(await _host.ReadGreyAsync(remaining, greyProgress, cancellationToken).ConfigureAwait(false));
                }
                else
                {
                    readings.AddRange(await _host.ReadGreyAsync(ladder, greyProgress, cancellationToken).ConfigureAwait(false));
                }
                if (readings.Count == 0) throw new FineTuneStopException("Fine-tune reads did not complete");
                if (options.Hdr) readings = readings.Select(r => r with { MaxLuma = r.MaxLuma ?? DefaultMasteringNits }).ToList();
                _observer.Step(FineTuneSteps.Grey, FineTuneStepState.Done, $"Measured {readings.Count} grey levels");

                IReadOnlyList<FineTuneColorReading> colours = [];
                if (options.TuneColor)
                {
                    _observer.Step(FineTuneSteps.Color, FineTuneStepState.Active, "Starting the colour patch reads...");
                    int total = _host.ColorPatchCount;
                    try
                    {
                        colours = await _host.ReadColorsAsync(new SyncProgress(n => _observer.Step(FineTuneSteps.Color, FineTuneStepState.Active,
                            $"Reading patch {n}/{total}")), cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        // As in the WebUI, a failed colour read continues with grey corrections only.
                        colours = [];
                    }
                    _observer.Step(FineTuneSteps.Color, FineTuneStepState.Done, colours.Count > 0
                        ? $"Measured {colours.Count} colour patches" : "No colour readings — continuing with grey corrections only");
                }

                _observer.Step(FineTuneSteps.Tune, FineTuneStepState.Active,
                    FormattableString.Invariant($"Computing corrections and writing {stem}.icc (damping {damping})"));
                var result = await _tune(new FineTuneRequest
                {
                    ParentPath = currentPath,
                    Readings = readings,
                    ColorReadings = colours,
                    Damping = damping,
                    OutputStem = stem,
                    SessionId = session,
                    Pass = pass,
                    TargetDe = options.TargetDe,
                    TargetColorDe = options.TargetColorDe,
                }, cancellationToken).ConfigureAwait(false);
                if (result.Status != "ok") throw new FineTuneStopException(result.Message ?? "Fine-tuning failed");
                sessionStarted = true;
                var entry = new FineTunePass(pass, result);
                passes.Add(entry);
                var summary = "worst grey " + Fixed(entry.Worst) + " dE" + (entry.ColorMean is { } cm ? ", colour mean " + Fixed(cm) : "");
                _observer.Step(FineTuneSteps.Tune, FineTuneStepState.Done, "Corrections computed — measured " + summary);
                _observer.Note($"Pass {pass}: {summary}" + (entry.Converged ? " (converged)" : ""));

                _observer.Step(FineTuneSteps.Evaluate, FineTuneStepState.Active, "Checking convergence...");
                var (stop, message) = Evaluate(passes, pass, options.MaxPasses);
                _observer.Step(FineTuneSteps.Evaluate, FineTuneStepState.Done, message);
                if (stop) break;
                currentPath = tunedPath;
            }
            if (!sessionStarted) throw new FineTuneStopException("Fine-tune session produced no measured checkpoint");

            _observer.Step(FineTuneSteps.Finalize, FineTuneStepState.Active, "Restoring the best measured profile from the session checkpoints...");
            var selected = _finalize(session, stem);
            if (selected.Status != "ok") throw new FineTuneStopException(selected.Message ?? "Could not restore the best measured profile");
            var selectedFile = selected.File.Length > 0 ? selected.File : stem + ".icc";
            _observer.Step(FineTuneSteps.Finalize, FineTuneStepState.Active, $"Reapplying {selectedFile} so the display reloads the selected state...");
            await _host.InstallAsync(Path.Combine(_outputDirectory, selectedFile), cancellationToken).ConfigureAwait(false);
            finalized = true;
            _observer.Step(FineTuneSteps.Finalize, FineTuneStepState.Done, $"Kept and reapplied pass {selected.BestPass ?? 0} as {selectedFile}");
            var marked = passes.Select(p => p with { Selected = p.Pass == selected.BestPass }).ToList();
            var kept = marked.FirstOrDefault(p => p.Selected)?.Result ?? marked[^1].Result;
            return new FineTuneLoopResult
            {
                Ok = true,
                Parent = parentName,
                Result = kept with { File = selectedFile },
                Selection = selected,
                Passes = marked,
            };
        }
        // Every failure a run can meet restores the best checkpoint: hardware, files, the profile
        // itself, and the profile check's process failing to start.
        catch (Exception error) when (error is OperationCanceledException or FineTuneStopException or IOException or InvalidOperationException
                                      or UnauthorizedAccessException or IccProfileException or TimeoutException
                                      or System.ComponentModel.Win32Exception
                                      or Tpgc.Core.Patterns.PatternGeneratorException or Tpgc.Core.Meters.MeterException)
        {
            bool cancelled = error is OperationCanceledException;
            var message = cancelled ? "Fine-tune cancelled" : error.Message;
            _observer.Error(message);
            FineTuneFinalizeResult? restored = null;
            if (sessionStarted && !finalized)
            {
                // A failed later read must not leave the unverified candidate of the last pass as the tuned file.
                _observer.Step(FineTuneSteps.Finalize, FineTuneStepState.Active, "Restoring the best measured checkpoint...");
                try
                {
                    restored = _finalize(session, stem);
                    _observer.Step(FineTuneSteps.Finalize, restored.Status == "ok" ? FineTuneStepState.Done : FineTuneStepState.Error,
                        restored.Status == "ok" ? $"Best measured checkpoint restored as {restored.File}" : restored.Message);
                }
                catch (Exception restoreError) when (restoreError is IOException or IccProfileException or UnauthorizedAccessException)
                {
                    _observer.Step(FineTuneSteps.Finalize, FineTuneStepState.Error, restoreError.Message);
                }
            }
            return new FineTuneLoopResult { Ok = false, Cancelled = cancelled, Error = message, Parent = parentName, Passes = passes, Selection = restored };
        }
    }

    private sealed class FineTuneStopException(string message) : Exception(message);

    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
