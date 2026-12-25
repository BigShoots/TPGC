using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Automation;
using Tpgc.Calibration.Runner;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The Automation page: queues of TV setups that are calibrated one after the other, saved recipes,
/// the running batch and the history (PGenerator+ Automation workspace).
/// </summary>
public sealed partial class AutomationPageViewModel : PageViewModel
{
    private readonly LgService _lg;
    private readonly AutomationStore _store;
    private readonly AutomationRunner _runner;
    private readonly DispatcherTimer _clock;
    private AutomationQueue _queue = new();
    private AutomationQueue _saved = new();
    private IReadOnlyList<AutomationRun> _runs = [];
    private int? _editingFrom;
    private bool _refreshPending;
    private bool _loadingQueue;
    private int _logCount;
    private string _logRun = "";

    public AutomationPageViewModel(CalibrationPageViewModel calibration, LgService lg, string dataDirectory)
    {
        (Calibration, _lg) = (calibration, lg);
        _store = new AutomationStore(dataDirectory);
        _runner = new AutomationRunner(calibration, _store);
        _runner.Changed += QueueRefresh;
        calibration.AutomationRunFolder = _store.RunFolder;
        calibration.AutomationStopRequested = () => _ = StopAsync();
        calibration.PropertyChanged += OnCalibrationChanged;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => RefreshProgress();
        try
        {
            _store.CloseAbandonedRuns();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupLog.Failure("Automation history could not be updated", error);
        }
        RefreshQueues();
        // Open where the user was: the draft, else a queue of their own, else the reference setups.
        var draft = _store.Draft;
        var first = draft ?? _store.Queues.FirstOrDefault() ?? ReferenceQueue();
        Open(first, draft is not null ? _store.Queues.FirstOrDefault(q => q.Id == draft.Id) ?? (draft.Id == AutomationReference.QueueId ? ReferenceQueue() : new AutomationQueue { Name = draft.Name }) : first);
        RefreshRecipes();
        RefreshHistory();
        Refresh();
    }

    public override string Title => "Automation";
    public override string Icon => Icons.Grid;

    /// <summary>The page whose charts show what is being measured.</summary>
    public CalibrationPageViewModel Calibration { get; }

    /// <summary>Asks the page to stay while a batch runs, even when the TV drops out.</summary>
    public bool IsLive => _runner.IsBusy;

    /// <summary>The batch started or ended.</summary>
    public event Action? LiveChanged;

    // ---- Dialogs the view provides ----

    public Func<AutomationJobEditorViewModel, Task<AutomationJob?>>? ShowJobEditor { get; set; }
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string Notice { get; set; } = "";

    [ObservableProperty] public partial bool NoticeIsError { get; set; }
    public bool HasNotice => Notice.Length > 0;

    private void Tell(string text, bool error = false) => (Notice, NoticeIsError) = (text, error);

    /// <summary>0 Queue, 1 Saved Recipes, 2 Live Run, 3 History.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQueueTab), nameof(IsRecipesTab), nameof(IsLiveTab), nameof(IsHistoryTab))]
    public partial int Tab { get; set; }

    public bool IsQueueTab => Tab == 0;
    public bool IsRecipesTab => Tab == 1;
    public bool IsLiveTab => Tab == 2;
    public bool IsHistoryTab => Tab == 3;

    partial void OnTabChanged(int value)
    {
        Notice = "";
        if (value == 3) RefreshHistory();
    }

    // ---- Queue ----

    public ObservableCollection<KeyChoice> Queues { get; } = [];

    [ObservableProperty] public partial KeyChoice? SelectedQueue { get; set; }

    public ObservableCollection<AutomationJobRow> Jobs { get; } = [];

    public IReadOnlyList<KeyChoice> FinishPolicies { get; } =
    [
        new("Restore original signal and picture mode where readable", "restore"),
        new("Leave the final calibrated mode selected", "keep"),
    ];

    [ObservableProperty] public partial KeyChoice? FinishPolicy { get; set; }

    [ObservableProperty] public partial string JobsHeading { get; set; } = "";
    [ObservableProperty] public partial string SaveState { get; set; } = "";
    [ObservableProperty] public partial string SaveQueueLabel { get; set; } = "Save queue";
    [ObservableProperty] public partial bool CanSaveQueue { get; set; }
    [ObservableProperty] public partial bool HasNoJobs { get; set; }
    [ObservableProperty] public partial bool CanReorder { get; set; }
    [ObservableProperty] public partial string QueueTabLabel { get; set; } = "Queue";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotEditingPending))]
    public partial bool EditingPending { get; set; }

    public bool NotEditingPending => !EditingPending;
    [ObservableProperty] public partial bool CanStart { get; set; }

    private bool IsReference => _queue.Id == AutomationReference.QueueId;
    private bool IsDirty => !AutomationJson.Same(_queue, _saved);

    private AutomationQueue ReferenceQueue() => AutomationReference.Queue(Calibration.SelectedDisplayType?.Key ?? "", Calibration.SelectedCorrection?.Key ?? "");

    private string ModeLabel(AutomationJob job) => _lg.PictureModeLabel(job.PictureMode, job.Signal);

    private void RefreshQueues()
    {
        _loadingQueue = true;
        Queues.Clear();
        Queues.Add(new(AutomationReference.QueueName, AutomationReference.QueueId));
        foreach (var queue in _store.Queues) Queues.Add(new(queue.Name, queue.Id));
        SelectedQueue = Queues.FirstOrDefault(q => q.Key == _queue.Id);
        _loadingQueue = false;
    }

    private void Open(AutomationQueue queue, AutomationQueue? saved = null)
    {
        _queue = AutomationJson.Clone(queue);
        _saved = AutomationJson.Clone(saved ?? queue);
        _loadingQueue = true;
        SelectedQueue = Queues.FirstOrDefault(q => q.Key == _queue.Id);
        FinishPolicy = FinishPolicies[_queue.KeepLast ? 1 : 0];
        _loadingQueue = false;
        QueueChanged(false);
    }

    partial void OnSelectedQueueChanged(KeyChoice? oldValue, KeyChoice? newValue)
    {
        if (_loadingQueue || newValue is null || newValue.Key == _queue.Id) return;
        _ = SwitchQueueAsync(newValue);
    }

    private async Task SwitchQueueAsync(KeyChoice choice)
    {
        if (!await MayLeaveQueueAsync())
        {
            _loadingQueue = true;
            SelectedQueue = Queues.FirstOrDefault(q => q.Key == _queue.Id);
            _loadingQueue = false;
            return;
        }
        Open(choice.Key == AutomationReference.QueueId ? ReferenceQueue() : _store.Queues.First(q => q.Id == choice.Key));
        SaveDraft();
        Notice = "";
    }

    private async Task<bool> MayLeaveQueueAsync()
    {
        if (EditingPending)
        {
            Tell("Save or stop editing the pending jobs first.", true);
            return false;
        }
        return !IsDirty || Confirm is null || await Confirm("Discard changes?", $"“{_queue.Name}” has changes that are not saved.", "Discard");
    }

    partial void OnFinishPolicyChanged(KeyChoice? value)
    {
        if (_loadingQueue || value is null) return;
        _queue.KeepLast = value.Key == "keep";
        QueueChanged();
    }

    // Shows the queue again; a draft of it is kept so nothing is lost when TPGC closes.
    private void QueueChanged(bool save = true)
    {
        var recipes = _store.Recipes;
        Jobs.Clear();
        for (int i = 0; i < _queue.Jobs.Count; i++) Jobs.Add(Row(_queue.Jobs[i], i + 1, recipes, _editingFrom is { } from && i < from));
        HasNoJobs = Jobs.Count == 0;
        CanReorder = Jobs.Count > 1;
        QueueTabLabel = Jobs.Count > 0 ? $"Queue {Jobs.Count}" : "Queue";
        JobsHeading = $"{Jobs.Count} job{(Jobs.Count == 1 ? "" : "s")} in {_queue.Name}";
        bool dirty = IsDirty;
        SaveState = EditingPending ? "Editing pending jobs"
            : IsReference ? dirty ? "Reference copy · unsaved changes" : "Reference settings · copy this queue to make your own"
            : _queue.Id.Length == 0 ? "Not saved yet" : dirty ? "Unsaved changes" : "Saved queue";
        SaveQueueLabel = IsReference ? "Copy queue" : _queue.Id.Length == 0 ? "Save queue" : "Save changes";
        CanSaveQueue = !EditingPending && (IsReference || _queue.Id.Length == 0 || dirty);
        CanStart = Jobs.Count > 0 && !_runner.IsBusy;
        if (save && !EditingPending) SaveDraft();
    }

    private AutomationJobRow Row(AutomationJob job, int number, IReadOnlyList<AutomationJob> recipes, bool locked)
    {
        var drift = AutomationReference.Drift(job, recipes);
        return new(job, number, ModeLabel(job), drift?.Lines ?? [], drift?.Source ?? "", drift?.IsRecipe == true, locked);
    }

    private bool TrySave(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Tell("Could not save: " + error.Message, true);
            return false;
        }
    }

    private void SaveDraft() => TrySave(() => _store.Draft = _queue);

    [RelayCommand]
    private async Task DeleteQueueAsync()
    {
        if (IsReference)
        {
            Tell("The reference settings are built in and stay in the list.");
            return;
        }
        if (_queue.Id.Length > 0 && Confirm is not null && !await Confirm("Delete queue?", $"“{_saved.Name}” will be deleted. Finished runs stay in the history.", "Delete")) return;
        if (!TrySave(() => { if (_queue.Id.Length > 0) _store.DeleteQueue(_queue.Id); })) return;
        Open(_store.Queues.FirstOrDefault() ?? ReferenceQueue());
        SaveDraft();
        RefreshQueues();
        Tell("Queue deleted.");
    }

    // One small form names a new, copied or renamed queue.
    private string _naming = "";
    [ObservableProperty] public partial bool NamingOpen { get; set; }
    [ObservableProperty] public partial string NamingTitle { get; set; } = "";
    [ObservableProperty] public partial string NamingText { get; set; } = "";

    [RelayCommand]
    private async Task NewQueueAsync()
    {
        if (await MayLeaveQueueAsync()) Ask("new", "New queue", "TV calibration queue");
    }

    [RelayCommand]
    private void RenameQueue()
    {
        if (IsReference) SaveCopy();
        else Ask("rename", "Rename queue", _queue.Name);
    }

    [RelayCommand]
    private void SaveCopy() => Ask("copy", "Save a copy", IsReference ? "My calibration queue" : _queue.Name + " (copy)");

    private void Ask(string action, string title, string text) => (_naming, NamingTitle, NamingText, NamingOpen) = (action, title, text, true);

    [RelayCommand]
    private void CancelNaming() => NamingOpen = false;

    [RelayCommand]
    private void AcceptNaming()
    {
        var name = NamingText.Trim();
        if (name.Length == 0)
        {
            Tell("Enter a queue name.", true);
            return;
        }
        NamingOpen = false;
        var next = _naming == "new" ? new AutomationQueue() : AutomationJson.Clone(_queue);
        next.Name = name;
        if (_naming == "copy") next.Id = "";
        Keep(next, _naming switch { "new" => "Queue created. Add a job below.", "copy" => "Copy saved.", _ => "Queue renamed." });
    }

    [RelayCommand]
    private void SaveQueue()
    {
        if (IsReference) SaveCopy();
        else if (_queue.Id.Length == 0) Ask("copy", "Save queue", _queue.Name);
        else Keep(_queue, "Queue saved.");
    }

    private void Keep(AutomationQueue queue, string done)
    {
        AutomationQueue? saved = null;
        if (!TrySave(() => saved = _store.SaveQueue(queue))) return;
        Open(saved!);
        SaveDraft();
        RefreshQueues();
        Tell(done);
    }

    [RelayCommand]
    private void DiscardChanges()
    {
        Open(_saved);
        SaveDraft();
        Tell("Changes discarded.");
    }

    // ---- Jobs ----

    private AutomationJob NewJob()
    {
        // The signal the page is on, with the mode the TV would most likely be calibrated in.
        var signal = Calibration.SelectedSignal?.Key is "hdr10" or "dv" or "hlg" ? Calibration.SelectedSignal!.Key : "sdr";
        var job = AutomationReference.New(signal, "", "");
        (job.DisplayType, job.MeterProfile) = (Calibration.SelectedDisplayType?.Key ?? "", Calibration.SelectedCorrection?.Key ?? "");
        return job;
    }

    private async Task<AutomationJob?> EditAsync(AutomationJob job, string title, string save, bool recipe)
    {
        if (ShowJobEditor is null) return null;
        var editor = new AutomationJobEditorViewModel(job, Calibration, _lg, title, save, recipe);
        var edited = await ShowJobEditor(editor);
        if (edited is not null && !recipe && editor.AlsoSaveRecipe)
        {
            var copy = edited.Copy();
            if (TrySave(() => _store.SaveRecipe(copy)))
            {
                edited.SourceRecipe = copy.Id;
                RefreshRecipes();
            }
        }
        return edited;
    }

    [RelayCommand]
    private async Task AddJobAsync()
    {
        if (await EditAsync(NewJob(), "Add job", "Add to Queue", false) is not { } job) return;
        _queue.Jobs.Add(job);
        QueueChanged();
        Tell($"{job.Name} added.");
    }

    private int IndexOf(AutomationJobRow row) => _queue.Jobs.FindIndex(j => j.Id == row.Job.Id);

    [RelayCommand]
    private async Task ConfigureJobAsync(AutomationJobRow row)
    {
        if (row.Locked || await EditAsync(row.Job, "Configure job", "Save Job", false) is not { } job) return;
        int index = IndexOf(row);
        if (index < 0) return;
        _queue.Jobs[index] = job;
        QueueChanged();
    }

    [RelayCommand]
    private void DuplicateJob(AutomationJobRow row)
    {
        int index = IndexOf(row);
        if (index < 0) return;
        var copy = row.Job.Copy();
        copy.Name += " (copy)";
        _queue.Jobs.Insert(Math.Max(index + 1, _editingFrom ?? 0), copy);
        QueueChanged();
    }

    [RelayCommand]
    private void RemoveJob(AutomationJobRow row)
    {
        int index = IndexOf(row);
        if (index < 0 || row.Locked) return;
        _queue.Jobs.RemoveAt(index);
        QueueChanged();
    }

    [RelayCommand]
    private void MoveJobUp(AutomationJobRow row) => MoveJob(IndexOf(row), IndexOf(row) - 1);

    [RelayCommand]
    private void MoveJobDown(AutomationJobRow row) => MoveJob(IndexOf(row), IndexOf(row) + 1);

    /// <summary>Moves a job, by its menu or by dragging. Jobs that have started stay where they are.</summary>
    public void MoveJob(int from, int to)
    {
        int first = _editingFrom ?? 0;
        if (from < first || to < first || from >= _queue.Jobs.Count || to >= _queue.Jobs.Count || from == to) return;
        var job = _queue.Jobs[from];
        _queue.Jobs.RemoveAt(from);
        _queue.Jobs.Insert(to, job);
        QueueChanged();
    }

    // ---- Recipes ----

    public ObservableCollection<AutomationJobRow> Recipes { get; } = [];
    public ObservableCollection<KeyChoice> RecipeChoices { get; } = [];
    [ObservableProperty] public partial KeyChoice? SelectedRecipe { get; set; }
    [ObservableProperty] public partial bool HasRecipes { get; set; }

    private void RefreshRecipes()
    {
        var selected = SelectedRecipe?.Key;
        Recipes.Clear();
        RecipeChoices.Clear();
        foreach (var recipe in _store.Recipes)
        {
            Recipes.Add(Row(recipe, Recipes.Count + 1, [], false));
            RecipeChoices.Add(new($"{recipe.Name} · {recipe.SignalLabel}", recipe.Id));
        }
        HasRecipes = Recipes.Count > 0;
        SelectedRecipe = RecipeChoices.FirstOrDefault(r => r.Key == selected) ?? RecipeChoices.FirstOrDefault();
    }

    [RelayCommand]
    private void AddFromRecipe()
    {
        if (_store.Recipes.FirstOrDefault(r => r.Id == SelectedRecipe?.Key) is not { } recipe) return;
        var job = recipe.Copy();
        job.SourceRecipe = recipe.Id;
        _queue.Jobs.Add(job);
        QueueChanged();
        Tell($"{job.Name} added.");
    }

    [RelayCommand]
    private Task NewRecipeAsync() => KeepRecipeAsync(NewJob(), "New recipe");

    [RelayCommand]
    private Task EditRecipeAsync(AutomationJobRow row) => KeepRecipeAsync(row.Job, "Edit recipe");

    private async Task KeepRecipeAsync(AutomationJob job, string title)
    {
        if (await EditAsync(job, title, "Save Recipe", true) is not { } recipe || !TrySave(() => _store.SaveRecipe(recipe))) return;
        RefreshRecipes();
        QueueChanged(false);
        Tell($"Recipe “{recipe.Name}” saved.");
    }

    [RelayCommand]
    private void DuplicateRecipe(AutomationJobRow row)
    {
        var copy = row.Job.Copy();
        copy.Name += " (copy)";
        if (TrySave(() => _store.SaveRecipe(copy))) RefreshRecipes();
    }

    [RelayCommand]
    private async Task DeleteRecipeAsync(AutomationJobRow row)
    {
        if (Confirm is not null && !await Confirm("Delete recipe?", $"“{row.Name}” will be deleted. Jobs made from it stay in their queues.", "Delete")) return;
        if (!TrySave(() => _store.DeleteRecipe(row.Job.Id))) return;
        RefreshRecipes();
        QueueChanged(false);
    }

    // ---- Running ----

    [RelayCommand]
    private Task RunQueueAsync() => StartAsync(false);

    [RelayCommand]
    private Task CheckReadinessAsync() => StartAsync(true);

    private async Task StartAsync(bool checkOnly)
    {
        if (_runner.IsBusy || _queue.Jobs.Count == 0) return;
        if (MeasurementActivity.Shared.IsMeasuring)
        {
            Tell($"{MeasurementActivity.Shared.Describe()} is measuring. Wait for it to finish or stop it.", true);
            return;
        }
        if (!checkOnly && Calibration.ConfirmFirstAutoCalAsync is { } welcome && _queue.Jobs.Any(j => j.AutoCal) && !await welcome()) return;
        if (_runner.IsBusy) return;
        Tell("");
        if (!checkOnly) Tab = 2;
        MeasurementActivity.Shared.Set("automation", true, "Automation", () => _ = _runner.StopAsync());
        _clock.Start();
        try
        {
            await _runner.RunAsync(_queue, checkOnly);
        }
        catch (Exception error)
        {
            StartupLog.Failure("Automation stopped", error);
            Tell(error.Message, true);
        }
        finally
        {
            _clock.Stop();
            MeasurementActivity.Shared.Set("automation", false, "Automation");
            StopEditingPending();
            RefreshHistory();
            Refresh();
        }
    }

    [RelayCommand]
    private void Pause() => _runner.Pause();

    [RelayCommand]
    private void Resume()
    {
        StopEditingPending();
        _runner.Resume();
    }

    [RelayCommand]
    private Task StopAsync() => _runner.StopAsync();

    /// <summary>Loads the running batch into the queue tab; only jobs that have not started can change.</summary>
    [RelayCommand]
    private async Task EditPendingAsync()
    {
        if (_runner.Current is not { IsLive: true } run || !await MayLeaveQueueAsync()) return;
        SaveDraft();
        _editingFrom = (run.ActiveJob ?? -1) + 1;
        EditingPending = true;
        Open(new AutomationQueue { Name = run.QueueName, KeepLast = run.KeepLast, Jobs = [.. run.Jobs.Select(j => j.Job)] });
        Tab = 0;
        Tell("Active and completed jobs are locked.");
    }

    [RelayCommand]
    private void SavePending()
    {
        if (_editingFrom is not { } from) return;
        try
        {
            if (_queue.Jobs.Skip(from).FirstOrDefault(j => j.Problem() is not null) is { } bad) throw new InvalidOperationException($"{bad.Name}: {bad.Problem()}");
            _runner.ReplacePending(from, _queue.Jobs.Skip(from));
        }
        catch (InvalidOperationException error)
        {
            Tell(error.Message, true);
            return;
        }
        StopEditingPending();
        Tab = 2;
        Tell("Pending jobs saved.");
    }

    [RelayCommand]
    private void StopEditingPending()
    {
        if (!EditingPending) return;
        (_editingFrom, EditingPending) = (null, false);
        var draft = _store.Draft ?? ReferenceQueue();
        Open(draft, _store.Queues.FirstOrDefault(q => q.Id == draft.Id) ?? (draft.Id == AutomationReference.QueueId ? ReferenceQueue() : null));
    }

    [RelayCommand]
    private void ClearLast()
    {
        _runner.Clear();
        Refresh();
    }

    [RelayCommand]
    private void ViewResults()
    {
        if (_runner.Current is not { } run) return;
        if (run.IsLive) Tab = 2;
        else OpenRun(_runs.FirstOrDefault(r => r.Id == run.Id) ?? run);
    }

    // ---- Progress ----

    [ObservableProperty] public partial string Badge { get; set; } = "Idle";
    [ObservableProperty] public partial bool ShowsProgress { get; set; }
    [ObservableProperty] public partial bool RunIsLive { get; set; }
    [ObservableProperty] public partial bool RunHasEnded { get; set; }
    [ObservableProperty] public partial bool EndedWasCheck { get; set; }
    [ObservableProperty] public partial string ProgressTitle { get; set; } = "";
    [ObservableProperty] public partial string ProgressMessage { get; set; } = "";
    [ObservableProperty] public partial string StageLabel { get; set; } = "";
    [ObservableProperty] public partial string StageCount { get; set; } = "";
    [ObservableProperty] public partial double StagePercent { get; set; }
    [ObservableProperty] public partial bool StageUncounted { get; set; }
    [ObservableProperty] public partial bool ShowsQueueBar { get; set; }
    [ObservableProperty] public partial string QueueCount { get; set; } = "";
    [ObservableProperty] public partial double QueuePercent { get; set; }
    [ObservableProperty] public partial IReadOnlyList<AutomationReadout> Readouts { get; set; } = [];
    [ObservableProperty] public partial string LiveState { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> Problems { get; set; } = [];
    [ObservableProperty] public partial string ProblemsTitle { get; set; } = "";
    [ObservableProperty] public partial bool HasProblems { get; set; }
    [ObservableProperty] public partial bool ProblemsOpen { get; set; }
    [ObservableProperty] public partial bool NeedsAttention { get; set; }
    [ObservableProperty] public partial bool CanPause { get; set; }
    [ObservableProperty] public partial string PauseLabel { get; set; } = "Pause After Stage";
    [ObservableProperty] public partial bool CanResume { get; set; }
    [ObservableProperty] public partial bool CanStop { get; set; }
    [ObservableProperty] public partial string StopLabel { get; set; } = "Stop";
    [ObservableProperty] public partial bool CanEditPending { get; set; }

    // The runner reports from the UI thread and from meter threads, several times a second.
    private void QueueRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _refreshPending = false;
            Refresh();
        }, DispatcherPriority.Background);
    }

    private bool _wasLive;

    private void Refresh()
    {
        RefreshProgress();
        RefreshLog();
        RefreshLiveJobs();
        CanStart = _queue.Jobs.Count > 0 && !_runner.IsBusy;
        if (_wasLive == IsLive) return;
        _wasLive = IsLive;
        LiveChanged?.Invoke();
    }

    private static string Capital(string text) => text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : text;

    private void RefreshProgress()
    {
        var run = _runner.Current;
        ShowsProgress = run is not null;
        RunIsLive = run?.IsLive == true;
        RunHasEnded = run is { IsLive: false };
        Badge = run is null ? "Idle" : Capital(AutomationRun.StatusText(run.Status));
        CanPause = run?.Status == AutomationStatus.Running && !_runner.IsPausing;
        PauseLabel = _runner.IsPausing ? "Pausing After This Stage" : "Pause After Stage";
        CanResume = run?.Status is AutomationStatus.Paused or AutomationStatus.Interrupted;
        CanStop = run is { IsLive: true, Status: not (AutomationStatus.Stopping or AutomationStatus.Completing) } || run is { IsLive: false, CleanupRequired: true };
        StopLabel = run is { IsLive: false, CleanupRequired: true } ? "Retry cleanup" : "Stop";
        CanEditPending = RunIsLive && !run!.CheckOnly && !EditingPending && run.Status is AutomationStatus.Running or AutomationStatus.Paused or AutomationStatus.Interrupted
            && (run.ActiveJob ?? -1) + 1 < run.Jobs.Count;
        if (run is null)
        {
            (Problems, HasProblems, NeedsAttention) = ([], false, false);
            return;
        }

        int done = run.Jobs.Count(j => j.IsComplete);
        bool checking = run.Status == AutomationStatus.Checking;
        if (run.IsLive)
        {
            ProgressTitle = checking ? "Checking the whole queue" + (run.ActiveJob is { } c ? $" · Job {c + 1} of {run.Jobs.Count}" : "")
                : (run.ActiveJob is { } i ? $"Job {i + 1} of {run.Jobs.Count}: {run.Jobs[i].Job.Name}" : run.QueueName) + " · " + AutomationRun.StatusText(run.Status);
            var progress = _runner.Progress;
            ProgressMessage = progress?.Message ?? "";
            StageLabel = checking ? "Initial checks" : run.Stage is { } stage ? AutomationStages.Label(stage) : "Preparing";
            bool held = run.Status is AutomationStatus.Paused or AutomationStatus.Interrupted;
            bool counted = !held && progress is { Total: > 0 };
            StageUncounted = !held && !counted;
            StagePercent = counted ? 100.0 * progress!.Completed / progress.Total : 0;
            StageCount = held ? Capital(AutomationRun.StatusText(run.Status)) : !counted ? "In progress"
                : progress!.Unit == "%" ? $"{StagePercent:0}%" : $"{progress.Completed} of {progress.Total} {progress.Unit}";
            var stages = run.StageCount;
            ShowsQueueBar = !run.CheckOnly && !checking;
            QueueCount = $"{stages.Done} of {stages.Total} stages";
            QueuePercent = stages.Total > 0 ? 100.0 * stages.Done / stages.Total : 0;
            var now = DateTimeOffset.Now;
            var left = AutomationEstimate.For(run, _runs, now, counted ? StagePercent / 100 : 0);
            var waiting = run.Status == AutomationStatus.Paused ? ", paused" : ", estimating";
            Readouts =
            [
                new(AutomationEstimate.Clock(now - run.Created), "elapsed"),
                new(run.StageStarted is { } started && !checking ? AutomationEstimate.Clock(now - started) : "—", "this stage"),
                new(left is null ? "—" : AutomationEstimate.Range(left.Job), checking ? "checks left" : "this job left" + (left is null ? waiting : "")),
                new(left is null ? "—" : AutomationEstimate.Range(left.Batch), "whole batch left" + (left is null ? waiting : "")),
            ];
            LiveState = checking ? "" : $"{done} of {run.Jobs.Count} jobs complete" + (left is { FromHistory: true } ? " · Estimates use timings from earlier runs" : "");
        }
        else
        {
            EndedWasCheck = run.CheckOnly;
            ProgressTitle = (run.CheckOnly ? "Last readiness check " : "Last batch ") + AutomationRun.StatusText(run.Status) + " · " + run.QueueName;
            ProgressMessage = run.CheckOnly ? "This checked the queue only. No calibration was performed. Go to Queue and select Run queue to calibrate."
                : "No calibration is running. Jobs and results are saved in History.";
        }

        var problems = new List<string>();
        if (run.Failure is { } failure) problems.Add(failure);
        string Where(int? job) => job is { } j && run.Jobs.Count > 1 ? $"Job {j + 1}: " : "";
        problems.AddRange(run.Checks.Where(c => c.Level == AutomationCheckLevel.Error && c.Message != run.Failure).Select(c => Where(c.Job) + c.Message));
        problems.AddRange(run.Jobs.SelectMany((j, i) => j.Failure is { } f && f != run.Failure ? [Where(i) + f] : Array.Empty<string>()));
        bool error = problems.Count > 0 || run.Status is AutomationStatus.Failed or AutomationStatus.Interrupted;
        problems.AddRange(run.Checks.Where(c => c.Level == AutomationCheckLevel.Warning).Select(c => Where(c.Job) + c.Message));
        problems.AddRange(run.Jobs.SelectMany((j, i) => j.Warnings.Select(w => Where(i) + w)));
        problems.AddRange(run.Warnings);
        problems.AddRange(run.Checks.Where(c => c.Level == AutomationCheckLevel.Note).Select(c => Where(c.Job) + c.Message));
        problems = [.. problems.Distinct()];
        if (error && !NeedsAttention) ProblemsOpen = true;
        NeedsAttention = error;
        HasProblems = problems.Count > 0;
        ProblemsTitle = (error ? "Problems requiring attention" : "Warnings and manual checks") + $" ({problems.Count})";
        if (!problems.SequenceEqual(Problems)) Problems = problems;
    }

    // ---- Live charts and activity ----

    public bool LiveIsColor => Calibration.IsColorTab;
    public bool LiveIsGrey => !Calibration.IsColorTab;

    private void OnCalibrationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CalibrationPageViewModel.IsColorTab)) return;
        OnPropertyChanged(nameof(LiveIsColor));
        OnPropertyChanged(nameof(LiveIsGrey));
    }

    public ObservableCollection<AutomationLogRow> Log { get; } = [];
    [ObservableProperty] public partial string LogSummary { get; set; } = "";
    [ObservableProperty] public partial bool HasNoLog { get; set; } = true;

    /// <summary>New lines keep the log at its end; scrolling up in it turns this off.</summary>
    [ObservableProperty] public partial bool FollowLog { get; set; } = true;

    [RelayCommand]
    private void JumpToLatest()
    {
        FollowLog = false;
        FollowLog = true;
    }

    private void RefreshLog()
    {
        var run = _runner.Current;
        if (run?.Id != _logRun)
        {
            Log.Clear();
            (_logRun, _logCount) = (run?.Id ?? "", 0);
        }
        if (run is not null)
        {
            AutomationLogEntry[] entries;
            lock (run.Log) entries = [.. run.Log];
            // The runner drops the oldest lines of a very long log.
            if (entries.Length < _logCount || (entries.Length == _logCount && entries.Length >= 2000))
            {
                Log.Clear();
                _logCount = 0;
            }
            foreach (var e in entries.Skip(_logCount)) Log.Add(new(e.Time.ToLocalTime().ToString("HH:mm:ss"), (e.Job is { } j && run.Jobs.Count > 1 ? $"Job {j + 1} | " : "") + e.Message, e.Level));
            _logCount = entries.Length;
        }
        HasNoLog = Log.Count == 0;
        LogSummary = Log.Count > 0 ? Log[^1].Text : "";
    }

    // ---- Live run and history ----

    public ObservableCollection<AutomationRunJobRow> LiveJobs { get; } = [];
    [ObservableProperty] public partial AutomationRunJobRow? SelectedLiveJob { get; set; }
    [ObservableProperty] public partial AutomationJobDetailViewModel? LiveDetail { get; set; }
    [ObservableProperty] public partial string LiveTally { get; set; } = "";
    [ObservableProperty] public partial bool HasNoLiveRun { get; set; } = true;
    [ObservableProperty] public partial bool FollowsLive { get; set; } = true;

    private bool _fillingJobs;

    private void RefreshLiveJobs()
    {
        var run = _runner.Current is { CheckOnly: false } r ? r : null;
        HasNoLiveRun = run is null;
        LiveTally = run?.Tally() ?? "";
        int index = FollowsLive ? run?.ActiveJob ?? SelectedLiveJob?.Index ?? 0 : SelectedLiveJob?.Index ?? 0;
        _fillingJobs = true;
        SelectedLiveJob = Fill(LiveJobs, run, index);
        _fillingJobs = false;
        LiveDetail = Detail(run, SelectedLiveJob?.Index, LiveDetail);
    }

    private static AutomationRunJobRow? Fill(ObservableCollection<AutomationRunJobRow> list, AutomationRun? run, int selected)
    {
        list.Clear();
        for (int i = 0; i < (run?.Jobs.Count ?? 0); i++) list.Add(new(run!, i, run!.IsLive && run.ActiveJob == i));
        return selected < list.Count ? list[selected] : list.FirstOrDefault();
    }

    private AutomationJobDetailViewModel? Detail(AutomationRun? run, int? index, AutomationJobDetailViewModel? shown)
    {
        if (run is null || index is not { } i || i >= run.Jobs.Count) return null;
        return shown?.Signature == AutomationJobDetailViewModel.SignatureOf(run, i) ? shown : new(run, i, _store.RunFolder(run.Id), ModeLabel(run.Jobs[i].Job));
    }

    partial void OnSelectedLiveJobChanged(AutomationRunJobRow? value)
    {
        if (_fillingJobs || value is null) return;
        FollowsLive = value.IsCurrent;
        LiveDetail = Detail(value.Run, value.Index, LiveDetail);
    }

    [RelayCommand]
    private void BackToLive()
    {
        FollowsLive = true;
        RefreshLiveJobs();
    }

    public ObservableCollection<AutomationHistoryRow> History { get; } = [];
    [ObservableProperty] public partial bool HasNoHistory { get; set; } = true;
    [ObservableProperty] public partial AutomationRun? OpenedRun { get; set; }
    [ObservableProperty] public partial string OpenedTitle { get; set; } = "";
    [ObservableProperty] public partial string OpenedTally { get; set; } = "";
    public ObservableCollection<AutomationRunJobRow> OpenedJobs { get; } = [];
    [ObservableProperty] public partial AutomationRunJobRow? SelectedOpenedJob { get; set; }
    [ObservableProperty] public partial AutomationJobDetailViewModel? OpenedDetail { get; set; }
    public bool HasOpenedRun => OpenedRun is not null;
    public bool ShowsHistoryList => OpenedRun is null;

    partial void OnOpenedRunChanged(AutomationRun? value)
    {
        OnPropertyChanged(nameof(HasOpenedRun));
        OnPropertyChanged(nameof(ShowsHistoryList));
    }

    [RelayCommand]
    private void RefreshHistory()
    {
        _runs = _store.Runs();
        History.Clear();
        foreach (var run in _runs) History.Add(new(run, run.Id == OpenedRun?.Id));
        HasNoHistory = History.Count == 0;
    }

    [RelayCommand]
    private void OpenHistory(AutomationHistoryRow row) => OpenRun(row.Run);

    private void OpenRun(AutomationRun run)
    {
        OpenedRun = run;
        OpenedTitle = run.Title();
        OpenedTally = run.Tally();
        Tab = 3;
        SelectedOpenedJob = Fill(OpenedJobs, run, 0);
    }

    partial void OnSelectedOpenedJobChanged(AutomationRunJobRow? value) => OpenedDetail = Detail(value?.Run, value?.Index, OpenedDetail);

    [RelayCommand]
    private void CloseHistory() => OpenedRun = null;

    [RelayCommand]
    private async Task DeleteHistoryAsync(AutomationHistoryRow row)
    {
        if (row.Run.Id == _runner.Current?.Id && _runner.IsBusy)
        {
            Tell("This batch is still running.", true);
            return;
        }
        if (Confirm is not null && !await Confirm("Delete run?", "The run, its charts and its report will be deleted. The calibration on the TV and the saved sessions stay.", "Delete")) return;
        if (!TrySave(() => _store.DeleteRun(row.Run.Id))) return;
        if (OpenedRun?.Id == row.Run.Id) OpenedRun = null;
        RefreshHistory();
    }

    /// <summary>Makes a queue of the jobs of a finished run.</summary>
    [RelayCommand]
    private async Task CopyRunToQueueAsync()
    {
        if (OpenedRun is not { } run || !await MayLeaveQueueAsync()) return;
        var queue = new AutomationQueue { Name = run.QueueName, KeepLast = run.KeepLast, Jobs = [.. run.Jobs.Select(j => j.Job.Copy())] };
        Open(queue, new AutomationQueue { Name = run.QueueName });
        SaveDraft();
        Tab = 0;
        Tell("The jobs of this run are in a new queue. Save it to keep it.");
    }

    /// <summary>The TV was connected or lost: mode names and controls follow it.</summary>
    public void TvChanged()
    {
        if (!EditingPending) QueueChanged(false);
        RefreshRecipes();
    }
}
