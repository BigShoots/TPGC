using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

public partial class CalibrationPageViewModel
{
    /// <summary>The calibration session the prompt offers to continue, or for a run from before sessions, that run's id.</summary>
    private string? _promptSessionId;
    private string? _promptRunId;

    /// <summary>Told when a saved run is opened here, so the Sessions window can mark it current.</summary>
    public Action<SessionRecord?>? SessionOpened { get; set; }

    /// <summary>The "continue the last run?" prompt shown when Calibration opens with saved runs.</summary>
    [ObservableProperty]
    public partial bool SessionPromptVisible { get; set; }

    [ObservableProperty]
    public partial string SessionPromptText { get; set; } = "";

    /// <summary>The name typed for a new session in the prompt; empty uses <see cref="NewSessionNameHint"/>.</summary>
    [ObservableProperty]
    public partial string NewSessionName { get; set; } = "";

    /// <summary>The default name a new session started now would get, shown in the empty name box.</summary>
    [ObservableProperty]
    public partial string NewSessionNameHint { get; set; } = "";

    /// <summary>
    /// Offers the saved current session (the one new runs go to), or when it has no runs yet, the
    /// session of the newest run. A run from before sessions is offered alone.
    /// </summary>
    private void OfferLastSession()
    {
        if (_sessions is null) return;
        _promptSessionId = null;
        _promptRunId = null;
        NewSessionName = "";
        NewSessionNameHint = DefaultSessionName();
        var runs = _sessions.LoadSession(_settings.CurrentSession);
        if (runs.Count == 0)
        {
            if (_sessions.List().FirstOrDefault() is not { } newest) return;
            runs = _sessions.LoadSession(newest.Session);
            if (runs.Count == 0)
            {
                _promptRunId = newest.Id;
                SessionPromptText = string.Create(CultureInfo.CurrentCulture,
                    $"Last run: {newest.Title} ({newest.Started.ToLocalTime():yyyy-MM-dd HH:mm}, {newest.ReadingCount} readings, {SignalName(newest.Signal)}). Continue with it, or start a new session with empty charts?");
                SessionPromptVisible = true;
                return;
            }
        }
        var last = runs[^1];
        _promptSessionId = last.Session;
        var count = runs.Count == 1 ? "1 run" : $"{runs.Count} runs";
        var name = SessionNameOf(runs);
        SessionPromptText = string.Create(CultureInfo.CurrentCulture,
            $"Last session{(name.Length > 0 ? $" \"{name}\"" : "")}: {count}, newest {last.Title} ({last.Started.ToLocalTime():yyyy-MM-dd HH:mm}, {last.Readings.Count} readings, {SignalName(last.Signal)}). Continue with it, or start a new session with empty charts?");
        SessionPromptVisible = true;
    }

    private static string SignalName(SignalMode signal) => SessionNames.ModeLabel(signal);

    /// <summary>The newest session name the runs of a session carry, or empty.</summary>
    private static string SessionNameOf(IEnumerable<SessionRecord> runs) =>
        runs.Select(r => r.SessionName).LastOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? "";

    /// <summary>"2026-12-07 HDR10 OLED65C2": today, the signal mode on the Calibration page and the connected LG TV's model, when known.</summary>
    public string DefaultSessionName() => SessionNames.Default(DateTime.Now, Signal, _lg?.Session?.ModelName);

    /// <summary>The saved run on the charts, which a partial re-read is merged into.</summary>
    private string? _currentRunId;

    /// <summary>The saved run on the charts (the Sessions window keeps it from being deleted).</summary>
    internal string? CurrentRunId => _currentRunId;

    /// <summary>Forgets a deleted run, so a later re-read is saved as a new run instead of into a missing one.</summary>
    internal void ForgetDeletedRun(string id)
    {
        if (_currentRunId == id) _currentRunId = null;
    }

    /// <summary>The calibration session new runs are saved under, started on first use.</summary>
    private string CurrentSession()
    {
        if (_settings.CurrentSession.Length == 0) SetCurrentSession(NewSessionId(), DefaultSessionName());
        return _settings.CurrentSession;
    }

    /// <summary>The id of the session new runs go to (empty before the first run or session).</summary>
    internal string CurrentSessionId => _settings.CurrentSession;

    /// <summary>
    /// The name of the current session. A session from before names takes the name its runs carry,
    /// else a default from the day it started.
    /// </summary>
    private string CurrentSessionName()
    {
        var id = CurrentSession();
        if (_settings.CurrentSessionName.Length > 0) return _settings.CurrentSessionName;
        var name = _sessions?.SessionName(id) ?? "";
        if (name.Length == 0)
        {
            var started = DateTime.TryParseExact(id.Length >= 15 ? id[..15] : id, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc) ? utc.ToLocalTime() : DateTime.Now;
            name = SessionNames.Default(started, Signal, _lg?.Session?.ModelName);
        }
        SetCurrentSession(id, name);
        return name;
    }

    /// <summary>Takes a session rename from the Sessions window: the current session's runs to come get the new name too.</summary>
    internal void SessionRenamed(string session, string name)
    {
        if (session.Length > 0 && session == _settings.CurrentSession) SetCurrentSession(session, name);
    }

    private static string NewSessionId() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);

    private void SetCurrentSession(string id, string name)
    {
        if (_settings.CurrentSession == id && _settings.CurrentSessionName == name) return;
        _settings.CurrentSession = id;
        _settings.CurrentSessionName = name;
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            // The session id only groups runs; the runs themselves are saved.
        }
    }

    private readonly Queue<(SessionRecord Record, string? MergeId, int? SeriesPoints)> _pendingSessionRuns = new();

    /// <summary>Saves a finished or stopped run. A selection can also be the first run of a session.</summary>
    /// <param name="seriesPoints">How many points the whole series has (a selection reads fewer); null when unknown.</param>
    private void SaveRun(SeriesResult result, bool partial, int? seriesPoints = null) =>
        SaveSessionRecord(SessionRecord.FromResult(result, _generators.Current?.Info.DisplayName ?? "", _meters.CurrentChoice?.Label ?? ""), partial, seriesPoints);

    private void SaveSessionRecord(SessionRecord record, bool merge, int? seriesPoints = null)
    {
        if (_sessions is null || record.Readings.Count == 0) return;
        var session = CurrentSession();
        if (record.Signal == SignalMode.DolbyVision) record = record with { DvAbsolute = record.DvAbsolute ?? _runDvAbsolute };
        _pendingSessionRuns.Enqueue((record with { Session = session, SessionName = CurrentSessionName() }, merge ? _currentRunId : null, seriesPoints));
        if (SavePendingSessionRuns() is { } problem) ErrorText = problem;
    }

    // Keep each unsaved run in memory until its atomic write succeeds. Closing can retry the same
    // writes without duplicating a run that was already saved.
    private string? SavePendingSessionRuns()
    {
        if (_sessions is null) return null;
        while (_pendingSessionRuns.TryPeek(out var pending))
        {
            try
            {
                var record = pending.Record;
                if (pending.MergeId is { } id && _sessions.Load(id) is { } current && current.AcceptsReread(record, pending.SeriesPoints))
                {
                    record = current.Merge(record.Readings);
                }
                _currentRunId = _sessions.Save(record).Id;
                _pendingSessionRuns.Dequeue();
                _sessionSaved?.Invoke();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return $"The session could not be saved. {error.Message}";
            }
        }
        return null;
    }

    /// <summary>Waits for an active measurement to finish saving before closing the devices.</summary>
    internal async Task<bool> FinishMeasurementForCloseAsync()
    {
        var measurement = new[] { ContinuousCommand, ReadSelectionCommand, MeasureGreyscaleCommand, ReadCommand }
            .FirstOrDefault(command => command.IsRunning);
        if (measurement?.ExecutionTask is { } running)
        {
            if (IsRunningSeries) StopRun();
            await running;
            return true;
        }
        return !IsBusy && !WizardIsRunning;
    }

    internal string? SaveSessionForClose()
    {
        SaveAutoCalSession();
        return SavePendingSessionRuns();
    }

    [RelayCommand]
    private void SessionPromptContinue()
    {
        SessionPromptVisible = false;
        if (_sessions is null) return;
        // Every run of the session, oldest first: each becomes a report section, the newest stays on the charts.
        IReadOnlyList<SessionRecord> runs = _promptSessionId is { Length: > 0 } session ? _sessions.LoadSession(session)
            : _promptRunId is { } id && _sessions.Load(id) is { } single ? [single] : [];
        if (runs.Count > 0) RestoreSession(runs, runs[^1], "Continued");
    }

    /// <summary>
    /// Opens the whole session of a saved run (the Sessions window's Open), as Continue does: every
    /// run of the session is restored for the report and the chosen run is left on the charts.
    /// A run from before sessions opens alone. Returns false while a measurement is running.
    /// </summary>
    public bool OpenSavedSession(SessionRecord record)
    {
        var runs = _sessions?.LoadSession(record.Session) ?? [];
        if (!runs.Any(r => r.Id == record.Id)) runs = [.. runs, record];
        return RestoreSession(runs, record, "Opened");
    }

    private bool RestoreSession(IReadOnlyList<SessionRecord> runs, SessionRecord shown, string verb)
    {
        if (IsBusy || IsRunningSeries)
        {
            ErrorText = "A saved session can't be opened while a measurement is running.";
            return false;
        }
        // The report holds this session only: drop the series of whatever was open before.
        ClearReportSnapshots();
        ClearReadingRows();
        ClearSavedPatches();
        ForgetPlottedRuns();
        _greys.Clear();
        _colorReadings.Clear();
        // The run to show goes last, so it stays on the charts.
        foreach (var run in runs.Where(r => r.Id != shown.Id).Append(shown))
        {
            if (!OpenSession(run, keepOtherReadings: true)) return false;
        }
        _snapshots.Sort((a, b) => a.Measured.CompareTo(b.Measured));
        if (shown.Session.Length > 0) SetCurrentSession(shown.Session, SessionNameOf(runs.Where(r => r.Session == shown.Session)));
        SessionOpened?.Invoke(shown);
        if (runs.Count > 1)
            ProgressText = string.Create(CultureInfo.CurrentCulture, $"{verb} the session: {runs.Count} runs restored, \"{shown.Title}\" on the charts; every run is in the report.");
        return true;
    }

    [RelayCommand]
    private void SessionPromptNew()
    {
        SessionPromptVisible = false;
        StartNewSession(NewSessionName);
    }

    [RelayCommand]
    private void SessionPromptLater() => SessionPromptVisible = false;

    /// <summary>
    /// Empties the charts for a new session; every run stays saved. The session takes the name given,
    /// or when that is empty, <see cref="DefaultSessionName"/>. False while measuring.
    /// </summary>
    public bool StartNewSession(string? name = null)
    {
        if (IsBusy || IsRunningSeries) return false;
        if (ClearChartDataCommand.CanExecute(null)) ClearChartDataCommand.Execute(null);
        ClearReportSnapshots();
        ClearFullComparison();
        var named = SessionNames.Clean(name);
        if (named.Length == 0) named = DefaultSessionName();
        SetCurrentSession(NewSessionId(), named);
        _currentRunId = null;
        ProgressText = $"New session \"{named}\": the charts are empty. Every run is saved to the Sessions list as it finishes.";
        SessionOpened?.Invoke(null);
        return true;
    }

    // Continuing a session can restore both kinds of series. Keep their patch details available
    // independently of which run last populated the chart analysis.
    private sealed record SavedPatchRun(string Key, IReadOnlyList<ColorInput> Readings,
        GreyscaleReport? Grey, ColorReport? Color);

    private SavedPatchRun? _savedGreyPatches;
    private SavedPatchRun? _savedColorPatches;
    private SavedPatchRun? SavedPatches => IsColorTab ? _savedColorPatches : _savedGreyPatches;

    private void ClearSavedPatches()
    {
        _savedGreyPatches = null;
        _savedColorPatches = null;
    }

    private string? _savedColorSeries;
    internal bool ShowingSavedColorSeries => _savedColorSeries == ColorSeriesKey;

    /// <summary>
    /// Shows a saved run in the charts and tables as if it had just been measured (the Sessions
    /// window's Open). Returns false while a measurement is running.
    /// </summary>
    public bool OpenSession(SessionRecord record) => OpenSession(record, keepOtherReadings: false);

    private bool OpenSession(SessionRecord record, bool keepOtherReadings)
    {
        if (IsBusy || IsRunningSeries)
        {
            ErrorText = "A saved run can't be opened while a measurement is running.";
            return false;
        }
        ErrorText = "";
        ClearAutoCalChartSeries();
        ResetLiveReading();
        if (!keepOtherReadings)
        {
            ClearReadingRows();
            ClearSavedPatches();
            ForgetPlottedRuns();
            _greys.Clear();
            _colorReadings.Clear();
        }
        // Use the run's category. Color runs can include neutral patches and white/black references.
        bool color = record.Type switch
        {
            "greyscale" => false,
            "" or "custom" => record.Readings.Any(r => r.Kind is not (SeriesStepKind.Greyscale or SeriesStepKind.Reference)),
            _ => true,
        };
        // Select the series the run was made with, so the patch strip and the charts have its patches.
        if (color) SelectedColor = ColorChoices.FirstOrDefault(c => c.Key == record.SeriesKey) ?? SelectedColor;
        else SelectedGreyscale = GreyscaleChoices.FirstOrDefault(c => c.Key == record.SeriesKey) ?? SelectedGreyscale;
        BeginPlot(color, record.Signal);
        _savedColorSeries = color ? ColorSeriesKey : null;
        var readings = ReadingRows(color);
        readings.Clear();
        _greys.Clear();
        GreyRows.Clear();
        ColorRows.Clear();
        ColorAverageRows.Clear();
        _colorReadings.Clear();
        _greyReport = null;
        _colorReport = null;
        HasCharts = false;
        HasColors = false;
        SummaryText = "";
        _runSignal = record.Signal;
        _runDvAbsolute = record.DvAbsolute ?? !record.IsAutoCal;
        _runLabel = record.Title;
        // Its own report entry: an opened run must not replace the snapshot of the live series.
        _runKey = "saved-" + (record.Id.Length > 0 ? record.Id : record.Started.ToString("O", CultureInfo.InvariantCulture));
        _runMeasured = record.Started.LocalDateTime;
        _runMeter = record.Meter;
        _currentRunId = record.Id.Length > 0 ? record.Id : null;
        int index = 0;
        var seen = new Dictionary<string, int>();
        foreach (var r in record.Readings)
        {
            var step = new SeriesStep
            {
                Name = r.Name,
                Kind = r.Kind,
                StimulusPercent = r.StimulusPercent,
                SaturationPercent = r.SaturationPercent,
                SignalPercent = r.SignalPercent,
                NominalPercent = r.NominalPercent,
                Patch = new PatchRequest
                {
                    R = r.R, G = r.G, B = r.B, InputMax = r.InputMax, WindowPercent = r.WindowPercent > 0 ? r.WindowPercent : 10, Signal = record.Signal,
                    Range = r.Range ?? SignalRange.Full,
                    MaxLuminance = r.MaxLuminance is > 0 ? r.MaxLuminance.Value : 1000,
                },
                TargetChromaticity = r.TargetX is { } tx && r.TargetY is { } ty ? new Chromaticity(tx, ty) : null,
                TargetRelativeLuminance = r.TargetRelativeLuminance,
                TargetLuminance = SeriesBuilder.SentCornerLuminance(record.Signal, r) ?? r.TargetLuminance,
                HasAuthoredLuminance = r.HasAuthoredLuminance,
                HasAuthoredChromaticity = r.HasAuthoredChromaticity,
                IsWhiteReference = r.IsWhiteReference,
                IsBlackReference = r.IsBlackReference,
            };
            var measurement = new Measurement(r.X, r.Y, r.Z);
            var xyz = new CieXyz(r.X, r.Y, r.Z);
            if (!seen.TryGetValue(r.Name, out var position)) seen[r.Name] = position = index;
            var key = !color && r.Kind == SeriesStepKind.Greyscale && r.StimulusPercent is { } level ? level : 1000.0 + position;
            StoreSeriesReading(readings, Row(r.Name, measurement), key);
            if (r.Kind == SeriesStepKind.Greyscale && r.StimulusPercent is { } stimulus)
            {
                _greys.RemoveAll(g => System.Math.Abs(g.StimulusPercent - stimulus) < 1e-9);
                _greys.Add(new GreyscaleInput(stimulus, xyz, step.SignalPercent,
                    step.HasAuthoredLuminance ? step.TargetLuminance : null,
                    step.HasAuthoredChromaticity ? step.TargetChromaticity : null));
            }
            _colorReadings.RemoveAll(c => c.Step.Name == r.Name);
            _colorReadings.Add(new ColorInput(step, xyz));
            index++;
        }
        _openingRun = true;
        SeriesTab = color ? 1 : 0;
        _openingRun = false;
        if (_greys.Count > 0) UpdateCharts();
        UpdateColorCharts();
        var patches = new SavedPatchRun(_runKey, _colorReadings.ToArray(), _greyReport, _colorReport);
        if (color) _savedColorPatches = patches;
        else _savedGreyPatches = patches;
        GenerateReportCommand.NotifyCanExecuteChanged();
        ProgressText = string.Create(CultureInfo.CurrentCulture, $"Opened \"{record.Title}\" ({record.Readings.Count} readings, {record.Started.ToLocalTime():yyyy-MM-dd HH:mm}).");
        return true;
    }
}
