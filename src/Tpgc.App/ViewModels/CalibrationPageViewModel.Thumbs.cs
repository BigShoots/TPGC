using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

public enum ThumbState
{
    Idle,
    Reading,
    Done,
}

/// <summary>One tile of the patch strip: a step of the selected series.</summary>
public sealed partial class PatchThumb : ObservableObject
{
    public PatchThumb(SeriesStep step, int index, Color color)
    {
        Step = step;
        Index = index;
        DisplayColor = color;
        Fill = new SolidColorBrush(color);
        // Dark text on light tiles, light text on dark ones.
        var light = 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B > 140;
        LabelBrush = new SolidColorBrush(light ? Color.Parse("#121314") : Color.Parse("#E7E7E7"));
    }

    public SeriesStep Step { get; }
    public int Index { get; }
    public string Label => Step.Name;
    public Color DisplayColor { get; }
    public IBrush Fill { get; }
    public IBrush LabelBrush { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReading), nameof(IsDone))]
    public partial ThumbState State { get; set; }

    public bool IsReading => State == ThumbState.Reading;
    public bool IsDone => State == ThumbState.Done;
}

// The patch thumbnails of the PGenerator+ meter card: one tile per step of the selected series.
// Clicking shows that patch; Ctrl-click adds or removes it; Shift-click selects a range.
// Read selection measures only the selected tiles and merges them into the charts.
public partial class CalibrationPageViewModel
{
    private PatchThumb? _thumbAnchor;

    public ObservableCollection<PatchThumb> Thumbs { get; } = [];

    public int SelectedThumbCount => Thumbs.Count(t => t.IsSelected);

    public bool HasThumbs => Thumbs.Count > 0;

    public bool HasMultipleSelectedThumbs => SelectedThumbCount > 1;

    public string MeasurePatchLabel => SelectedThumbCount > 1 ? $"Measure selection ({SelectedThumbCount})" : "Measure patch";

    public ICommand MeasurePatchCommand => SelectedThumbCount > 1 ? ReadSelectionCommand : ReadCommand;

    /// <summary>Rebuilds the strip for the series now chosen.</summary>
    private static bool UsesPqChecker(SeriesOptions options) =>
        options.Signal == SignalMode.Hdr10 && options.Type == SeriesType.Colors && options.Colors == ColorSet.ColorCheckerClassic;

    private static IReadOnlyDictionary<string,SeriesStep> CheckerGreys(SeriesOptions options, double white) =>
        SeriesBuilder.Build(options with { TargetWhiteNits = white }).Steps
            .Where(s => ColorCheckerPatches.ClassicNeutrals.Any(n => n.Name == s.Name))
            .ToDictionary(s => s.Name);

    private void UpdateCheckerGreys(double white)
    {
        var (options, _) = CurrentSeries();
        if (!UsesPqChecker(options) || !TargetWhiteFollowsMeasured || _wizardChartSeries != null || white <= 0) return;
        var resolved = CheckerGreys(options with { WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100),
            AplPercent = _settings.MeasurementAplPercent }, white);
        _thumbSeriesSteps = _thumbSeriesSteps.Select(s => resolved.GetValueOrDefault(s.Name, s)).ToList();
        for (int i = 0; i < Thumbs.Count; i++)
        {
            var t = Thumbs[i];
            if (!resolved.TryGetValue(t.Step.Name, out var next)) continue;
            Thumbs[i] = new PatchThumb(next, t.Index, PatchColor(next.Patch)) { IsSelected = t.IsSelected, State = t.State };
            if (_thumbAnchor == t) _thumbAnchor = Thumbs[i];
        }
    }

    private void RebuildThumbs()
    {
        _thumbnailFormat = (SeriesRange, SeriesBitDepth, DvAbsoluteOutput);
        Thumbs.Clear();
        _thumbAnchor = null;
        _thumbSeriesSteps = [];
        try
        {
            var (options, _) = CurrentSeries();
            var series = _wizardChartSeries ?? SeriesBuilder.Build(options with { WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100), AplPercent = _settings.MeasurementAplPercent });
            _thumbSeriesSteps = series.Steps;
            var steps = series.Steps.Where(s => s.Kind != SeriesStepKind.Reference).ToList();
            // Greyscale reads from dark to bright on the strip whatever order it is measured in.
            if (steps.All(s => s.Kind == SeriesStepKind.Greyscale && s.StimulusPercent is not null))
                steps = steps.OrderBy(s => s.NominalPercent ?? s.StimulusPercent).ToList();
            var index = 0;
            foreach (var step in steps) Thumbs.Add(new PatchThumb(step, index++, PatchColor(step.Patch)));
        }
        catch (ArgumentException)
        {
            // The signal settings give no series; the strip stays empty.
        }
        BuildCube();
        if (IsGreyscaleTab) UpdateCharts();
        if (IsColorTab) UpdateColorCie(_colorReport);
        SelectionChanged();
    }

    /// <summary>What the patch looks like on this screen, near enough for a tile.</summary>
    internal static Color PatchColor(PatchRequest patch)
    {
        double low = 0, high = patch.InputMax;
        if (patch.Range == SignalRange.Limited)
        {
            var scale = (patch.InputMax + 1) / 256.0;
            low = 16 * scale;
            high = 235 * scale;
        }
        byte C(double v) => (byte)Math.Round(Math.Clamp((v - low) / (high - low), 0, 1) * 255);
        return Color.FromRgb(C(patch.R), C(patch.G), C(patch.B));
    }

    /// <summary>
    /// A drag across the strip: selects the run from the tile pressed to the tile under the
    /// pointer, on top of <paramref name="baseSelection"/> (the selection kept with Ctrl).
    /// </summary>
    public void DragSelectThumbs(PatchThumb anchor, PatchThumb current, IReadOnlyCollection<PatchThumb> baseSelection)
    {
        if (ThumbsLocked || !Thumbs.Contains(anchor)) return;
        var (from, to) = anchor.Index <= current.Index ? (anchor.Index, current.Index) : (current.Index, anchor.Index);
        foreach (var t in Thumbs) t.IsSelected = (t.Index >= from && t.Index <= to) || baseSelection.Contains(t);
        _thumbAnchor = anchor;
        _selectionVersion++;
        NotifyThumbCountChanged();
    }

    /// <summary>The drag is over: the selection is final.</summary>
    public void EndThumbDrag()
    {
        SelectionChanged();
        if (SelectedThumbCount == 1 && Thumbs.FirstOrDefault(t => t.IsSelected) is { } only) ShowSelectedReading(only.Step);
    }

    /// <summary>A click on a tile: plain, with Ctrl (toggle) or with Shift (range).</summary>
    public async Task ClickThumbAsync(PatchThumb thumb, bool toggle, bool range)
    {
        if (!Thumbs.Contains(thumb)) return;
        if (ThumbsLocked)
        {
            ShowStoredReading(thumb.Step);
            return;
        }
        if (range && _thumbAnchor is { } anchor && Thumbs.Contains(anchor))
        {
            var (from, to) = anchor.Index <= thumb.Index ? (anchor.Index, thumb.Index) : (thumb.Index, anchor.Index);
            foreach (var t in Thumbs)
            {
                if (t.Index >= from && t.Index <= to) t.IsSelected = true;
                else if (!toggle) t.IsSelected = false;
            }
        }
        else if (toggle)
        {
            thumb.IsSelected = !thumb.IsSelected;
            _thumbAnchor = thumb;
        }
        else
        {
            var only = thumb.IsSelected && SelectedThumbCount == 1;
            foreach (var t in Thumbs) t.IsSelected = false;
            thumb.IsSelected = !only;
            _thumbAnchor = thumb;
        }
        SelectionChanged();
        if (thumb.IsSelected) ShowSelectedReading(thumb.Step);
        else if (SingleSelectedThumb() is { } remaining) ShowSelectedReading(remaining.Step);
        else if (SelectedThumbCount == 0) FollowLiveReading();
        if (thumb.IsSelected) await ShowThumbAsync(thumb);
        else if (SelectedThumbCount == 0 && !MeasurementPatchOnlyWhileRead && _generators.LastPatch == thumb.Step.Patch)
        {
            try { await _generators.ClearAsync(); }
            catch (Exception error) { ErrorText = error.Message; }
        }
    }

    /// <summary>
    /// True while the strip ignores clicks: a meter action is running. Continuous reading leaves it
    /// free, as it follows the patch selected.
    /// </summary>
    private bool ThumbsLocked => IsBusy && !IsContinuous;

    /// <summary>True when the stabilization patch stays up and patches are shown only while read.</summary>
    private bool MeasurementPatchOnlyWhileRead => _settings.StabilizationEnabled && _settings.StabilizationMeasurementOnly;

    /// <summary>The neutral idle patch in the signal of <paramref name="like"/>.</summary>
    private PatchRequest StabilizationPatch(PatchRequest like) =>
        SeriesRunner.Grey(like, _settings.StabilizationStimulus) with
        {
            WindowPercent = Math.Clamp(_settings.StabilizationWindowPercent, 1, 100),
            AplPercent = _settings.StabilizationAplPercent,
            Name = "Stabilization",
        };

    private async Task ShowStabilizationAsync(PatchRequest like)
    {
        if (_generators.Current is null) return;
        try
        {
            await _generators.Selected.ShowPatchAsync(StabilizationPatch(like));
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    private async Task ShowThumbAsync(PatchThumb thumb)
    {
        if (_generators.Current is null) return;
        try
        {
            if (MeasurementPatchOnlyWhileRead)
            {
                await _generators.Selected.ShowPatchAsync(StabilizationPatch(thumb.Step.Patch));
                ProgressText = $"{thumb.Label} selected. The stabilization patch stays up until it is read.";
                return;
            }
            await _generators.Selected.ShowPatchAsync(thumb.Step.Patch);
            ProgressText = $"Showing {thumb.Label}.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    [RelayCommand]
    private void ClearThumbSelection()
    {
        foreach (var t in Thumbs) t.IsSelected = false;
        SelectionChanged();
        FollowLiveReading();
    }

    private void SelectionChanged()
    {
        _selectionVersion++;
        UpdateFocus();
        NotifyThumbCountChanged();
        OnPropertyChanged(nameof(HasThumbs));
        ReadSelectionCommand.NotifyCanExecuteChanged();
    }

    private void NotifyThumbCountChanged()
    {
        OnPropertyChanged(nameof(SelectedThumbCount));
        OnPropertyChanged(nameof(HasMultipleSelectedThumbs));
        OnPropertyChanged(nameof(MeasurePatchLabel));
        OnPropertyChanged(nameof(MeasurePatchCommand));
    }

    private bool CanReadSelection() => CanUseMeter() && Thumbs.Any(t => t.IsSelected);

    [RelayCommand(CanExecute = nameof(CanReadSelection))]
    private Task ReadSelectionAsync() =>
        RunSeriesAsync(Thumbs.Where(t => t.IsSelected).Select(t => t.Step.Name).ToHashSet());

    /// <summary>
    /// The steps of a selection run: the selected ones, plus the white (and black) the analysis
    /// scales from when no earlier reading of them is kept.
    /// </summary>
    private List<SeriesStep> SelectionSteps(MeasurementSeries series, IReadOnlyCollection<string> names)
    {
        var haveWhite = HaveWhiteReading();
        var haveBlack = _greys.Any(g => g.StimulusPercent <= 0) || _colorReadings.Any(r => r.Step.IsBlackReference);
        return series.Steps.Where(s => names.Contains(s.Name)
            || (!haveWhite && s.IsWhiteReference)
            || (!haveBlack && s.IsBlackReference)).ToList();
    }

    private void SetThumbState(string name, ThumbState state)
    {
        foreach (var t in Thumbs)
            if (t.Step.Name == name) t.State = state;
    }

    private void ResetThumbStates()
    {
        foreach (var t in Thumbs) t.State = ThumbState.Idle;
    }
}
