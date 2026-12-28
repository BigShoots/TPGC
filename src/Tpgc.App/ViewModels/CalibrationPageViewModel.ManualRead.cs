using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

// Reads made by hand against the patch selected in the strip (Read Once and Continuous): the
// settle time after a patch change, the white read first when none is kept, and the merge of the
// reading into the charts at that step, as a series run does.
public partial class CalibrationPageViewModel
{
    /// <summary>Every step of the series the strip shows, references included, in series order.</summary>
    private IReadOnlyList<SeriesStep> _thumbSeriesSteps = [];

    /// <summary>Counts selection changes, so a continuous sample read across one is dropped.</summary>
    private int _selectionVersion;

    private PatchThumb? SingleSelectedThumb() => Thumbs.Where(t => t.IsSelected).ToList() is [var only] ? only : null;

    /// <summary>True when a white the analysis scales from has been measured.</summary>
    private bool HaveWhiteReading() =>
        _greys.Any(g => g.StimulusPercent >= 100) || _colorReadings.Any(r => r.Step.IsWhiteReference);

    /// <summary>
    /// Waits what is left of the settle time (the meter delay, or the step's own longer settle) since the
    /// picture last changed. Nothing when the patch has been up long enough. The pattern delay is for
    /// measured series only, so single and continuous reads leave it out.
    /// </summary>
    private async Task SettleBeforeManualReadAsync(SeriesStep? step, CancellationToken token)
    {
        var options = RunOptions((step?.Patch.Signal ?? _generators.LastPatch?.Signal ?? SignalMode.Sdr) != SignalMode.Sdr) with { PatternDelay = TimeSpan.Zero };
        var settle = step is not null ? SeriesRunner.SettleFor(step, 1, options) : options.SettleDelay;
        var wait = ManualRead.SettleRemaining(settle, _generators.ScreenChangedAt, DateTime.UtcNow);
        if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
    }

    /// <summary>Puts the step's patch up when it is not up already (or always, when patches show only while read).</summary>
    private async Task ShowStepForReadAsync(SeriesStep step, bool showForRead, CancellationToken token)
    {
        if (_generators.Current is null) return;
        if (showForRead || _generators.LastPatch != step.Patch) await _generators.Selected.ShowPatchAsync(step.Patch, token);
    }

    private sealed class SessionRunBuffer(SessionRecord run)
    {
        private readonly List<SessionReading> _patches = [];
        private readonly Queue<SessionReading> _unassigned = new();

        public void Add(SeriesStep step, Measurement measurement)
        {
            var reading = SessionReading.FromReading(new SeriesReading(0, step, measurement, 1));
            var index = _patches.FindIndex(r => r.Name == reading.Name);
            if (index >= 0) _patches[index] = reading;
            else _patches.Add(reading);
        }

        public void AddUnassigned(string name, PatchRequest? patch, Measurement measurement)
        {
            var step = new SeriesStep
            {
                Name = name,
                Kind = SeriesStepKind.Reference,
                Patch = patch ?? new PatchRequest { Signal = run.Signal, R = 0, G = 0, B = 0 },
            };
            _unassigned.Enqueue(SessionReading.FromReading(new SeriesReading(0, step, measurement, 1)));
            if (_unassigned.Count > 500) _unassigned.Dequeue();
        }

        public void Save(CalibrationPageViewModel owner, bool merge = true)
        {
            if (_patches.Count > 0) owner.SaveSessionRecord(run with { Readings = _patches.ToArray() }, merge);
            if (_unassigned.Count > 0) owner.SaveSessionRecord(run with
            {
                Title = $"{SignalName(run.Signal)} Manual meter readings",
                SeriesKey = null,
                Readings = _unassigned.ToArray(),
            }, merge: false);
        }
    }

    private SessionRunBuffer BeginManualSession()
    {
        var (options, label) = CurrentSeries();
        return new SessionRunBuffer(new SessionRecord
        {
            Title = label,
            SeriesKey = SeriesBuilder.KeyOf(options) is { Length: > 0 } key ? key : null,
            Type = options.Type == SeriesType.Saturations ? "saturations" : IsColorTab ? "colors" : "greyscale",
            Signal = options.Signal,
            Started = DateTimeOffset.Now,
            Completed = true,
            Generator = _generators.Current?.Info.DisplayName ?? "",
            Meter = _meters.CurrentChoice?.Label ?? "",
        });
    }

    /// <summary>Shows, settles, reads and merges one step (Read Once).</summary>
    private async Task ReadStepOnceAsync(SeriesStep step, bool showForRead, ObservableCollection<ReadingRow> readings, SessionRunBuffer session, CancellationToken token)
    {
        await ShowStepForReadAsync(step, showForRead, token);
        await SettleBeforeManualReadAsync(step, token);
        var before = ThumbStateOf(step.Name);
        SetThumbState(step.Name, ThumbState.Reading);
        Measurement measurement;
        try
        {
            measurement = await _meters.ReadAsync(token);
        }
        catch
        {
            SetThumbState(step.Name, before);
            throw;
        }
        session.Add(step, measurement);
        Show(measurement);
        MergeManualReading(readings, step, measurement);
    }

    private ThumbState ThumbStateOf(string name) => Thumbs.FirstOrDefault(t => t.Step.Name == name)?.State ?? ThumbState.Idle;

    /// <summary>A reading made by hand, stored at its step like a series reading.</summary>
    private void MergeManualReading(ObservableCollection<ReadingRow> readings, SeriesStep step, Measurement measurement)
    {
        if (_runKey is null)
        {
            // The first reading of the charts: the run is the series the strip shows.
            var (_, label) = CurrentSeries();
            _runKey = CurrentSeriesKey();
            _runLabel = label;
            _runMeasured = DateTime.Now;
            _runMeter = _meters.CurrentChoice?.Label ?? "";
        }
        _runSignal = step.Patch.Signal;
        _runDvAbsolute = DvAbsoluteOutput;
        if (IsColorTab) _savedColorSeries = null;
        MergeReading(readings, step, measurement, ManualRead.RowKey(step, _thumbSeriesSteps));
        SetThumbState(step.Name, ThumbState.Done);
        GenerateReportCommand.NotifyCanExecuteChanged();
        ExportCsvCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Stores a reading of <paramref name="step"/>: its row of the readings table at
    /// <paramref name="key"/>, its grey level or colour patch (replacing an earlier reading of the
    /// same step), the charts redrawn and the live panel scored against the step's target.
    /// </summary>
    private void MergeReading(ObservableCollection<ReadingRow> readings, SeriesStep step, Measurement measurement, double key)
    {
        var xyz = new CieXyz(measurement.X, measurement.Y, measurement.Z);
        StoreSeriesReading(readings, Row(step.Name, measurement), key);
        if (step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } stimulus)
        {
            _greys.RemoveAll(g => Math.Abs(g.StimulusPercent - stimulus) < 1e-9);
            _greys.Add(new GreyscaleInput(stimulus, xyz, step.SignalPercent,
                step.HasAuthoredLuminance ? step.TargetLuminance : null,
                step.HasAuthoredChromaticity ? step.TargetChromaticity : null));
            UpdateCharts();
        }
        _colorReadings.RemoveAll(r => r.Step.Name == step.Name);
        _colorReadings.Add(new ColorInput(step, xyz));
        if (IsColorTab && step.IsWhiteReference && step.Patch.Signal == Tpgc.Core.Patterns.SignalMode.Hdr10)
            UpdateCheckerGreys(xyz.Y);
        if (ColorAnalysis.IsColor(step) || (IsColorTab && (step.IsWhiteReference || step.IsBlackReference))) UpdateColorCharts();
        ShowLive(step, xyz);
    }

    /// <summary>
    /// Reads again and again until stopped, like the meter's continuous mode. Each reading belongs
    /// to the patch selected in the strip when it started: that patch is shown (only while read,
    /// when so set), settled after a change and the reading merged at its step. The strip stays
    /// clickable; a sample read while the selection changed is dropped. Other meter actions wait.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task ContinuousAsync()
    {
        if (!await TvPictureModeReadyAsync()) return;
        FollowLiveReading();
        ErrorText = "";
        IsBusy = true;
        IsRunningSeries = true;
        IsContinuous = true;
        _run = new CancellationTokenSource();
        var token = _run.Token;
        // The strip and charts are used during a continuous read, so TPGC is not covered.
        using var cover = _generators.Cover.Begin(PatchCoverage.Shared, () => _run?.Cancel());
        var count = 0;
        var dropped = 0;
        ProgressText = "Starting continuous measurement…";
        var session = BeginManualSession();
        PatchRequest? shownFor = null;
        var showForRead = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var version = _selectionVersion;
                var readings = Readings;
                var step = _generators.Current is null ? null : SingleSelectedThumb()?.Step;
                showForRead = MeasurementPatchOnlyWhileRead && step is not null;
                if (step is not null)
                {
                    await ShowStepForReadAsync(step, showForRead, token);
                    shownFor = step.Patch;
                }
                await SettleBeforeManualReadAsync(step, token);
                if (version != _selectionVersion) continue;
                var before = step is null ? ThumbState.Idle : ThumbStateOf(step.Name);
                if (step is not null) SetThumbState(step.Name, ThumbState.Reading);
                try
                {
                    var measurement = await _meters.ReadAsync(token);
                    token.ThrowIfCancellationRequested();
                    var current = _generators.Current is null ? null : SingleSelectedThumb()?.Step;
                    if (!ManualRead.StillCurrent(step, current, version, _selectionVersion))
                    {
                        // The meter saw part of another patch; the next pass reads the one selected now.
                        dropped++;
                        continue;
                    }

                    count++;
                    Show(measurement);
                    if (step is not null)
                    {
                        session.Add(step, measurement);
                        MergeManualReading(readings, step, measurement);
                    }
                    else
                    {
                        var name = $"{_generators.LastPatch?.Name ?? "Reading"} #{count}";
                        session.AddUnassigned(name, _generators.LastPatch, measurement);
                        readings.Insert(0, Row(name, measurement));
                        while (readings.Count > 500) readings.RemoveAt(readings.Count - 1);
                    }
                    ProgressText = step is not null
                        ? $"Continuous: {count} readings, now {step.Name}. Pick another patch to follow it; Stop ends it."
                        : $"Continuous: {count} readings. Stop ends it.";
                }
                finally
                {
                    if (step is not null && ThumbStateOf(step.Name) == ThumbState.Reading) SetThumbState(step.Name, before);
                    if (showForRead && shownFor is not null && !token.IsCancellationRequested)
                    {
                        await ShowStabilizationAsync(shownFor);
                        showForRead = false;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            session.Save(this);
            if (showForRead && shownFor is not null) await ShowStabilizationAsync(shownFor);
            ProgressText = count > 0
                ? $"Continuous reading stopped after {count} readings{(dropped > 0 ? $" ({dropped} dropped as the patch changed mid-read)" : "")}."
                : "";
            _run.Dispose();
            _run = null;
            IsContinuous = false;
            IsRunningSeries = false;
            IsBusy = false;
        }
    }
}
