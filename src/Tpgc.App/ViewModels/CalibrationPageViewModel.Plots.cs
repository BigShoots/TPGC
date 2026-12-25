using Tpgc.Calibration.Analysis;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

// The charts hold one run at a time. Each series tab keeps its last run here for every signal mode, so
// going back to the tab or the mode draws that run again. Readings never carry over to another mode.
public partial class CalibrationPageViewModel
{
    private sealed record PlottedRun(string? Key, string Label, DateTime? Measured, string Meter, string? Id, SignalMode Signal,
        GreyscaleInput[] Greys, ColorInput[] Colors, string? SavedColorSeries, ReadingRow[] Rows, SavedPatchRun? Patches, bool DvAbsolute);

    // The last run of the greyscale tab and of the colour tab in each signal mode, apart from the one on the charts.
    private readonly Dictionary<(SignalMode Signal, bool Color), PlottedRun> _plottedRuns = [];
    private bool _plotIsColor;
    private bool _openingRun;

    private void KeepPlottedRun()
    {
        if (_greys.Count + _colorReadings.Count == 0) return;
        _plottedRuns[(_runSignal, _plotIsColor)] = new(_runKey, _runLabel, _runMeasured, _runMeter, _currentRunId, _runSignal,
            [.. _greys], [.. _colorReadings], _savedColorSeries, [.. ReadingRows(_plotIsColor)], _plotIsColor ? _savedColorPatches : _savedGreyPatches, _runDvAbsolute);
    }

    /// <summary>Called before the charts are emptied for a run of a tab; the run of the other tab stays available.</summary>
    private void BeginPlot(bool color, SignalMode signal)
    {
        if (_plotIsColor != color || _runSignal != signal) KeepPlottedRun();
        _plotIsColor = color;
        _plottedRuns.Remove((signal, color));
    }

    /// <summary>The page is changing to another signal mode: the readings leave the charts before the targets change under them.</summary>
    private void KeepPlotsOfOldSignal()
    {
        if (_openingRun || IsRunningSeries) return;
        KeepPlottedRun();
        EmptyCharts();
    }

    /// <summary>The new mode's own last run comes back, or its charts start empty.</summary>
    private void ShowPlotsOfSignal()
    {
        if (_openingRun || IsRunningSeries) return;
        if (SeriesTab is 0 or 1) _plotIsColor = SeriesTab == 1;
        foreach (var color in new[] { false, true })
        {
            if (!_plottedRuns.TryGetValue((Signal, color), out var kept)) continue;
            foreach (var row in kept.Rows) ReadingRows(color).Add(row);
            if (color) _savedColorPatches = kept.Patches;
            else _savedGreyPatches = kept.Patches;
        }
        _runSignal = Signal;
        _currentRunId = null;
        if (_plottedRuns.TryGetValue((Signal, _plotIsColor), out var run)) DrawPlottedRun(run);
        else _sessionSaved?.Invoke();
    }

    /// <summary>
    /// The page's own signal and targets are back after a run made with others. The readings would match none of
    /// the targets of the page, so the diagram keeps those of the run, as for a saved run, until another series is chosen.
    /// </summary>
    private void KeepRunOnCharts()
    {
        if (_colorReadings.Count == 0) return;
        _savedColorSeries = ColorSeriesKey;
        UpdateColorCie(_colorReport);
    }

    /// <summary>The gamut whose three corners a run has targets for, or null.</summary>
    private static Tpgc.Core.Color.RgbColorSpace? GamutOf(IReadOnlyList<Controls.CiePoint> points) =>
        Tpgc.Core.Color.RgbColorSpace.Standard.FirstOrDefault(space => new[] { space.Red, space.Green, space.Blue }
            .All(c => points.Any(p => Math.Abs(p.TargetX - c.X) < 0.002 && Math.Abs(p.TargetY - c.Y) < 0.002)));

    private void ForgetPlottedRuns() => _plottedRuns.Clear();

    private void ForgetPlottedRuns(SignalMode signal)
    {
        _plottedRuns.Remove((signal, false));
        _plottedRuns.Remove((signal, true));
    }

    private void ShowPlottedRun(int tab)
    {
        if (tab is not (0 or 1) || _openingRun || IsBusy || IsRunningSeries || _plotIsColor == (tab == 1) || !_plottedRuns.TryGetValue((_runSignal, tab == 1), out var run)) return;
        KeepPlottedRun();
        _plotIsColor = tab == 1;
        DrawPlottedRun(run);
    }

    private void DrawPlottedRun(PlottedRun run)
    {
        _greys.Clear();
        _colorReadings.Clear();
        GreyRows.Clear();
        ColorRows.Clear();
        ColorAverageRows.Clear();
        _greyReport = null;
        _colorReport = null;
        HasCharts = HasColors = false;
        SummaryText = "";
        (_runKey, _runLabel, _runMeasured, _runMeter, _currentRunId, _runSignal, _savedColorSeries) =
            (run.Key, run.Label, run.Measured, run.Meter, run.Id, run.Signal, run.SavedColorSeries);
        _runDvAbsolute = run.DvAbsolute;
        _greys.AddRange(run.Greys);
        _colorReadings.AddRange(run.Colors);
        if (_greys.Count > 0) UpdateCharts();
        UpdateColorCharts();
        // The Sessions window marks the run on the charts.
        _sessionSaved?.Invoke();
    }
}
