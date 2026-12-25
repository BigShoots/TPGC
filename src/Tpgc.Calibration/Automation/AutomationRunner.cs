namespace Tpgc.Calibration.Automation;

/// <summary>What a step reports while it runs. Total 0 means the step cannot be counted.</summary>
public sealed record AutomationProgress(string Message, int Completed = 0, int Total = 0, string Unit = "steps");

/// <summary>What a finished step left behind.</summary>
public sealed record AutomationStageResult
{
    public string Message { get; init; } = "";
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<AutomationCheck> Checks { get; init; } = [];
    public IReadOnlyList<AutomationSeriesResult> Results { get; init; } = [];
}

/// <summary>A step that failed in a way the user can act on.</summary>
public sealed class AutomationException(string message) : Exception(message);

/// <summary>The equipment a batch runs on.</summary>
public interface IAutomationHost
{
    /// <summary>Checks the TV, meter and generator. An error keeps the batch from starting.</summary>
    Task<IReadOnlyList<AutomationCheck>> CheckEquipmentAsync(CancellationToken ct);

    /// <summary>Checks one job against the TV, switching signal and picture mode when it has to.</summary>
    Task<IReadOnlyList<AutomationCheck>> CheckJobAsync(AutomationJob job, CancellationToken ct);

    /// <summary>Remembers the signal and picture mode the user had.</summary>
    Task CaptureAsync(CancellationToken ct);

    /// <summary>Runs one step. Results that belong to the job are also set on <paramref name="record"/>.</summary>
    Task<AutomationStageResult> RunAsync(AutomationStage stage, AutomationRunJob record, string runId, IProgress<AutomationProgress> progress, CancellationToken ct);

    /// <summary>
    /// Leaves calibration mode, restores panel protection, and goes back to the captured signal and
    /// mode unless the last one is to stay. Returns what could not be put back, or an empty string.
    /// </summary>
    Task<string> RestoreAsync(bool keepLast, CancellationToken ct);
}

/// <summary>
/// Runs a queue: checks every job, then takes each one through its steps. It can pause between steps,
/// stops at once, and after a failure waits so the step can be tried again.
/// </summary>
public sealed class AutomationRunner(IAutomationHost host, AutomationStore store)
{
    private CancellationTokenSource? _stop;
    private TaskCompletionSource<bool>? _wait;
    private volatile bool _pause;

    public AutomationRun? Current { get; private set; }
    public AutomationProgress? Progress { get; private set; }
    public bool IsBusy => Current?.IsLive == true || Current?.CleanupRequired == true;

    /// <summary>Raised on whatever thread the change happened on.</summary>
    public event Action? Changed;

    /// <summary>Checks the queue and, unless <paramref name="checkOnly"/>, runs it. Returns when the batch has ended.</summary>
    public async Task<AutomationRun> RunAsync(AutomationQueue queue, bool checkOnly)
    {
        if (IsBusy) throw new InvalidOperationException("A batch is already active.");
        if (queue.Jobs.Count == 0) throw new InvalidOperationException("Add a job to this queue first.");
        var run = Current = new AutomationRun
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4],
            QueueName = queue.Name, KeepLast = queue.KeepLast, CheckOnly = checkOnly,
            Jobs = [.. queue.Jobs.Select(j => new AutomationRunJob { Job = j.Copy(false) })],
        };
        Progress = null;
        _pause = false;
        _stop = new CancellationTokenSource();
        Log($"{(checkOnly ? "Checking" : "Starting")} “{run.QueueName}” with {run.Jobs.Count} job{(run.Jobs.Count == 1 ? "" : "s")}");
        bool stopped = false;
        try
        {
            if (!await CheckAsync(run, _stop.Token)) run.Status = AutomationStatus.Failed;
            else if (!checkOnly) stopped = !await JobsAsync(run);
        }
        catch (OperationCanceledException) { stopped = true; }
        catch (Exception error)
        {
            run.Failure = error.Message;
            run.Status = AutomationStatus.Failed;
            Log(error.Message, AutomationCheckLevel.Error);
        }
        await FinishAsync(run, stopped);
        return run;
    }

    private async Task<bool> CheckAsync(AutomationRun run, CancellationToken ct)
    {
        run.Status = AutomationStatus.Checking;
        Save();
        await host.CaptureAsync(ct);
        Report(new("Checking the TV, meter and generator", 0, run.Jobs.Count, "jobs"));
        run.Checks.AddRange(await host.CheckEquipmentAsync(ct));
        if (run.Checks.All(c => c.Level != AutomationCheckLevel.Error))
            for (int i = 0; i < run.Jobs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                run.ActiveJob = i;
                var job = run.Jobs[i].Job;
                Report(new($"Checking {job.Name}", i, run.Jobs.Count, "jobs"));
                if (job.Problem() is { } problem) run.Checks.Add(new("Job settings", AutomationCheckLevel.Error, problem, i));
                else run.Checks.AddRange((await host.CheckJobAsync(job, ct)).Select(c => c with { Job = i }));
            }
        run.ActiveJob = null;
        foreach (var check in run.Checks.Where(c => c.Level >= AutomationCheckLevel.Warning)) Log(check.Message, check.Level, check.Job);
        int errors = run.Checks.Count(c => c.Level == AutomationCheckLevel.Error);
        if (errors == 0)
        {
            Log($"All {run.Jobs.Count} jobs passed their checks", AutomationCheckLevel.Ok);
            return true;
        }
        run.Failure = errors == 1 ? run.Checks.First(c => c.Level == AutomationCheckLevel.Error).Message : $"{errors} checks failed. Nothing was calibrated.";
        return false;
    }

    // Returns false when the batch was stopped.
    private async Task<bool> JobsAsync(AutomationRun run)
    {
        run.Status = AutomationStatus.Running;
        for (int i = 0; i < run.Jobs.Count; i++)
        {
            var job = run.Jobs[i];
            run.ActiveJob = i;
            job.Status = "running";
            Log($"Starting {job.Job.Name}", AutomationCheckLevel.Note, i);
            var stages = AutomationStages.For(job.Job);
            while (stages.Any(s => !job.Done.Contains(s)))
            {
                if (_pause)
                {
                    if (!await WaitAsync(run, AutomationStatus.Paused)) return false;
                    PrepareAgain(job, stages);
                }
                if (await StageAsync(run, job, i, stages.First(s => !job.Done.Contains(s)))) continue;
                if (!await WaitAsync(run, AutomationStatus.Interrupted)) return false;
                PrepareAgain(job, stages);
            }
            job.Status = job.Warnings.Count > 0 || job.QualityPassed == false ? "complete-with-warnings" : "complete";
            job.Finished = DateTimeOffset.Now;
            run.Stage = null;
            Log($"{job.Job.Name} is complete", AutomationCheckLevel.Ok, i);
            Save();
        }
        return true;
    }

    // While a batch waits, anyone may have used the TV, so the job's signal, mode and settings are put
    // in place again. A calibration that was not finished starts over from the reset.
    private static void PrepareAgain(AutomationRunJob job, IReadOnlyList<AutomationStage> stages)
    {
        if (stages.All(s => s == AutomationStage.Save || job.Done.Contains(s))) return;
        job.Done.Remove(AutomationStage.Select);
        job.Done.Remove(AutomationStage.Settings);
        if (!stages.Contains(AutomationStage.Calibrate) || job.Done.Contains(AutomationStage.Calibrate)) return;
        job.Done.Remove(AutomationStage.Reset);
        job.Done.Remove(AutomationStage.PanelLight);
    }

    // Returns false when the step failed; the job then waits to be tried again.
    private async Task<bool> StageAsync(AutomationRun run, AutomationRunJob job, int index, AutomationStage stage)
    {
        var ct = _stop!.Token;
        ct.ThrowIfCancellationRequested();
        (run.Stage, run.StageStarted, run.Failure) = (stage, DateTimeOffset.Now, null);
        (job.Failure, job.FailedAt, job.Status) = (null, null, "running");
        Report(new(AutomationStages.Label(stage)));
        Log(AutomationStages.Label(stage), AutomationCheckLevel.Note, index);
        Save();
        try
        {
            if (stage == AutomationStage.ApplyAll && job.Job.Quality is { Enabled: true, Enforce: true } && job.QualityPassed != true)
                Warn(job, index, "Apply to All Inputs was skipped because the quality limits were not met.");
            else
            {
                var result = await host.RunAsync(stage, job, run.Id, new Relay(Report), ct);
                foreach (var warning in result.Warnings) Warn(job, index, warning);
                // A step that is tried again replaces what its first attempt recorded.
                job.Checks.RemoveAll(c => result.Checks.Any(n => n.Name == c.Name));
                job.Checks.AddRange(result.Checks);
                job.Results.RemoveAll(r => result.Results.Any(n => n.Key == r.Key && n.Before == r.Before));
                job.Results.AddRange(result.Results);
                if (result.Message.Length > 0) Log(result.Message, AutomationCheckLevel.Ok, index);
                if (stage == AutomationStage.After) CheckQuality(job, index);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            (job.Failure, job.FailedAt, job.Status) = (error.Message, stage, "interrupted");
            run.Failure = error.Message;
            Log(error.Message, AutomationCheckLevel.Error, index);
            return false;
        }
        job.Done.Add(stage);
        job.StageSeconds[stage.ToString()] = Math.Round((DateTimeOffset.Now - run.StageStarted!.Value).TotalSeconds, 1);
        Save();
        return true;
    }

    private void CheckQuality(AutomationRunJob job, int index)
    {
        if (!job.Job.Quality.Enabled) return;
        job.QualityPassed = true;
        foreach (var key in job.Job.AfterSeries)
        {
            if (!job.Job.Quality.Limits.TryGetValue(key, out var limit)) continue;
            var result = job.Results.LastOrDefault(r => !r.Before && r.Key == key);
            if (result is { Average: { } average, Maximum: { } maximum } && average <= limit.Average && maximum <= limit.Maximum) continue;
            job.QualityPassed = false;
            Warn(job, index, result is { Average: { } a, Maximum: { } m }
                ? FormattableString.Invariant($"{AutomationSeries.Label(key)} missed its quality limits: average ΔE {a:0.00} (limit {limit.Average:0.##}), highest {m:0.00} (limit {limit.Maximum:0.##}).")
                : $"{AutomationSeries.Label(key)} has no result to check against its quality limits.");
        }
    }

    private void Warn(AutomationRunJob job, int index, string text)
    {
        if (!job.Warnings.Contains(text)) job.Warnings.Add(text);
        Log(text, AutomationCheckLevel.Warning, index);
    }

    // Holds the batch until Resume (true) or Stop (false).
    private async Task<bool> WaitAsync(AutomationRun run, AutomationStatus status)
    {
        _pause = false;
        var wait = _wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        run.Status = status;
        Log(status == AutomationStatus.Paused ? "Paused" : "The batch is waiting. Fix the problem and resume, or stop it.", AutomationCheckLevel.Note, run.ActiveJob);
        Save();
        using var _ = _stop!.Token.Register(() => wait.TrySetResult(false));
        bool resume = await wait.Task;
        _wait = null;
        if (!resume) return false;
        run.Status = AutomationStatus.Running;
        Log("Resumed", AutomationCheckLevel.Note, run.ActiveJob);
        return true;
    }

    private async Task FinishAsync(AutomationRun run, bool stopped)
    {
        bool failed = run.Status == AutomationStatus.Failed;
        run.Status = stopped ? AutomationStatus.Stopping : AutomationStatus.Completing;
        Report(new(run.KeepLast && !stopped && !run.CheckOnly ? "Closing calibration" : "Restoring the original signal and picture mode"));
        Save();
        await RestoreAsync(run, run.KeepLast && !stopped && !run.CheckOnly && !failed);
        foreach (var job in run.Jobs.Where(j => j.Status is "running" or "interrupted")) job.Status = stopped ? "stopped" : "failed";
        run.Finished = DateTimeOffset.Now;
        (run.ActiveJob, run.Stage, run.StageStarted) = (null, null, null);
        run.Status = stopped ? AutomationStatus.Stopped : failed ? AutomationStatus.Failed
            : run.Warnings.Count > 0 || run.Jobs.Any(j => j.Status == "complete-with-warnings") || run.Checks.Any(c => c.Level == AutomationCheckLevel.Warning)
                ? AutomationStatus.CompleteWithWarnings : AutomationStatus.Complete;
        Progress = null;
        Log($"{(run.CheckOnly ? "Readiness check" : "Batch")} {AutomationRun.StatusText(run.Status)}", stopped || failed ? AutomationCheckLevel.Warning : AutomationCheckLevel.Ok);
        Save();
    }

    private async Task RestoreAsync(AutomationRun run, bool keepLast)
    {
        string problem;
        try { problem = await host.RestoreAsync(keepLast, CancellationToken.None); }
        catch (Exception error) { problem = error.Message; }
        run.CleanupRequired = problem.Length > 0;
        run.Warnings.RemoveAll(w => w.StartsWith("Cleanup: ", StringComparison.Ordinal));
        if (problem.Length == 0) return;
        run.Warnings.Add("Cleanup: " + problem);
        Log(problem, AutomationCheckLevel.Warning);
    }

    /// <summary>Pauses once the current step is done.</summary>
    public void Pause()
    {
        if (Current?.Status != AutomationStatus.Running || _pause) return;
        _pause = true;
        Log("Pausing after this step", AutomationCheckLevel.Note, Current.ActiveJob);
    }

    public bool IsPausing => _pause;

    /// <summary>Continues a paused batch, or tries a failed step again.</summary>
    public void Resume()
    {
        _pause = false;
        _wait?.TrySetResult(true);
        Changed?.Invoke();
    }

    /// <summary>Stops the batch, or tries the cleanup again when the last one was not finished.</summary>
    public async Task StopAsync()
    {
        if (Current is { IsLive: true } run)
        {
            if (run.Status is AutomationStatus.Completing or AutomationStatus.Stopping) return;
            run.Status = AutomationStatus.Stopping;
            Log("Stopping", AutomationCheckLevel.Note, run.ActiveJob);
            _stop?.Cancel();
        }
        else if (Current is { CleanupRequired: true } ended)
        {
            await RestoreAsync(ended, false);
            Save();
        }
    }

    /// <summary>Replaces the jobs that have not started. The active and finished ones stay.</summary>
    public void ReplacePending(int first, IEnumerable<AutomationJob> jobs)
    {
        if (Current is not { IsLive: true } run) throw new InvalidOperationException("This batch has ended.");
        if (first <= (run.ActiveJob ?? -1)) throw new InvalidOperationException("A job in this list has started. Load the pending jobs again.");
        run.Jobs.RemoveRange(first, run.Jobs.Count - first);
        run.Jobs.AddRange(jobs.Select(j => new AutomationRunJob { Job = j.Copy(false) }));
        Log($"Pending jobs changed: {run.Jobs.Count - first} to run");
        Save();
    }

    /// <summary>Takes a finished batch off the page; it stays in the history.</summary>
    public void Clear()
    {
        if (IsBusy) return;
        Current = null;
        Changed?.Invoke();
    }

    private sealed class Relay(Action<AutomationProgress> report) : IProgress<AutomationProgress>
    {
        public void Report(AutomationProgress value) => report(value);
    }

    private void Report(AutomationProgress progress)
    {
        Progress = progress;
        Changed?.Invoke();
    }

    private void Log(string message, AutomationCheckLevel level = AutomationCheckLevel.Note, int? job = null)
    {
        if (Current is not { } run) return;
        lock (run.Log)
        {
            run.Log.Add(new(DateTimeOffset.Now, level, job, message));
            if (run.Log.Count > 2000) run.Log.RemoveRange(0, run.Log.Count - 2000);
        }
        Changed?.Invoke();
    }

    private void Save()
    {
        if (Current is not { } run) return;
        try { lock (run.Log) store.SaveRun(run); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!run.Warnings.Contains("This run could not be saved.")) run.Warnings.Add("This run could not be saved.");
        }
        Changed?.Invoke();
    }
}
