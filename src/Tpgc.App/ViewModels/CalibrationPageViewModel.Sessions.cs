using System;
using System.Collections.Generic;
using System.Linq;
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
    private string? _promptSessionId;

    /// <summary>Told when a saved run is opened here, so the Sessions window can mark it current.</summary>
    public Action<SessionRecord?>? SessionOpened { get; set; }

    /// <summary>The "continue the last run?" prompt shown when Calibration opens with saved runs.</summary>
    [ObservableProperty]
    public partial bool SessionPromptVisible { get; set; }

    [ObservableProperty]
    public partial string SessionPromptText { get; set; } = "";

    private void OfferLastSession()
    {
        if (_sessions?.List().FirstOrDefault() is not { } last) return;
        _promptSessionId = last.Id;
        SessionPromptText = string.Create(CultureInfo.CurrentCulture,
            $"Last run: {last.Title} ({last.Started.ToLocalTime():yyyy-MM-dd HH:mm}, {last.ReadingCount} readings, {SignalName(last.Signal)}). Continue with it, or start a new session with empty charts?");
        SessionPromptVisible = true;
    }

    private static string SignalName(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };

    /// <summary>The saved run on the charts, which a partial re-read is merged into.</summary>
    private string? _currentRunId;

    /// <summary>The calibration session new runs are saved under, started on first use.</summary>
    private string CurrentSession()
    {
        if (_settings.CurrentSession.Length == 0) SetCurrentSession(NewSessionId());
        return _settings.CurrentSession;
    }

    private static string NewSessionId() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);

    private void SetCurrentSession(string id)
    {
        if (_settings.CurrentSession == id) return;
        _settings.CurrentSession = id;
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            // The session id only groups runs; the runs themselves are saved.
        }
    }

    /// <summary>Saves a finished run under the current session; a partial re-read updates the run on the charts instead.</summary>
    private void SaveRun(SeriesResult result, bool partial)
    {
        try
        {
            var record = SessionRecord.FromResult(result, _generators.Current?.Info.DisplayName ?? "", _meters.CurrentChoice?.Label ?? "")
                with { Session = CurrentSession() };
            if (partial && _currentRunId is { } id && _sessions!.Load(id) is { } current)
                record = current.Merge(record.Readings);
            else if (partial)
                return;
            _currentRunId = _sessions!.Save(record).Id;
            _sessionSaved?.Invoke();
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText = "The run could not be saved: " + error.Message;
        }
    }

    [RelayCommand]
    private void SessionPromptContinue()
    {
        SessionPromptVisible = false;
        if (_promptSessionId is not { } id || _sessions?.Load(id) is not { } last) return;
        // Every run of the last session, oldest first: each becomes a report section, the newest stays on the charts.
        var runs = new List<SessionRecord> { last };
        if (last.Session.Length > 0)
        {
            foreach (var summary in _sessions.List().Skip(1).Take(200))
            {
                if (_sessions.Load(summary.Id) is not { } older || older.Session != last.Session) break;
                runs.Insert(0, older);
            }
            SetCurrentSession(last.Session);
        }
        foreach (var run in runs)
        {
            if (!OpenSession(run)) return;
        }
        SessionOpened?.Invoke(last);
        if (runs.Count > 1)
            ProgressText = string.Create(CultureInfo.CurrentCulture, $"Continued the session: {runs.Count} runs restored, \"{last.Title}\" on the charts; every run is in the report.");
    }

    [RelayCommand]
    private void SessionPromptNew()
    {
        SessionPromptVisible = false;
        StartNewSession();
    }

    [RelayCommand]
    private void SessionPromptLater() => SessionPromptVisible = false;

    /// <summary>Empties the charts for a new session; every run stays saved. False while measuring.</summary>
    public bool StartNewSession()
    {
        if (IsBusy || IsRunningSeries) return false;
        if (ClearChartDataCommand.CanExecute(null)) ClearChartDataCommand.Execute(null);
        SetCurrentSession(NewSessionId());
        _currentRunId = null;
        ProgressText = "New session: the charts are empty. Every run is saved to the Sessions list as it finishes.";
        SessionOpened?.Invoke(null);
        return true;
    }

    /// <summary>
    /// Shows a saved run in the charts and tables as if it had just been measured (the Sessions
    /// window's Open). Returns false while a measurement is running.
    /// </summary>
    public bool OpenSession(SessionRecord record)
    {
        if (IsBusy || IsRunningSeries)
        {
            ErrorText = "A saved run can't be opened while a measurement is running.";
            return false;
        }
        ErrorText = "";
        Readings.Clear();
        _rowKeys.Clear();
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
                TargetLuminance = r.TargetLuminance,
                IsWhiteReference = r.IsWhiteReference,
                IsBlackReference = r.IsBlackReference,
            };
            var measurement = new Measurement(r.X, r.Y, r.Z);
            var xyz = new CieXyz(r.X, r.Y, r.Z);
            if (!seen.TryGetValue(r.Name, out var position)) seen[r.Name] = position = index;
            var key = r.Kind == SeriesStepKind.Greyscale && r.StimulusPercent is { } level ? level : 1000.0 + position;
            var row = Row(r.Name, measurement);
            var existing = _rowKeys.FindIndex(k => System.Math.Abs(k - key) < 1e-9);
            if (existing >= 0) Readings[existing] = row;
            else
            {
                var at = _rowKeys.FindIndex(k => k > key);
                if (at < 0) at = _rowKeys.Count;
                _rowKeys.Insert(at, key);
                Readings.Insert(at, row);
            }
            if (r.Kind == SeriesStepKind.Greyscale && r.StimulusPercent is { } stimulus)
            {
                _greys.RemoveAll(g => System.Math.Abs(g.StimulusPercent - stimulus) < 1e-9);
                _greys.Add(new GreyscaleInput(stimulus, xyz, step.SignalPercent));
            }
            _colorReadings.RemoveAll(c => c.Step.Name == r.Name);
            _colorReadings.Add(new ColorInput(step, xyz));
            index++;
        }
        if (_greys.Count > 0) UpdateCharts();
        if (_colorReadings.Exists(c => ColorAnalysis.IsColor(c.Step))) UpdateColorCharts();
        GenerateReportCommand.NotifyCanExecuteChanged();
        ProgressText = string.Create(CultureInfo.CurrentCulture, $"Opened \"{record.Title}\" ({record.Readings.Count} readings, {record.Started.ToLocalTime():yyyy-MM-dd HH:mm}).");
        return true;
    }
}
