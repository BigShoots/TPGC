using Tpgc.Calibration.Analysis;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

// The charts hold one run at a time. Each series tab keeps its last run here, so going back to the
// tab draws that run again beside its table instead of leaving the charts empty.
public partial class CalibrationPageViewModel
{
    private sealed record PlottedRun(string? Key, string Label, DateTime? Measured, string Meter, string? Id, SignalMode Signal,
        GreyscaleInput[] Greys, ColorInput[] Colors, string? SavedColorSeries);

    // The last run of the greyscale tab and of the colour tab, apart from the one on the charts.
    private readonly PlottedRun?[] _plottedRuns = new PlottedRun?[2];
    private bool _plotIsColor;
    private bool _openingRun;

    private void KeepPlottedRun()
    {
        if (_greys.Count + _colorReadings.Count == 0) return;
        _plottedRuns[_plotIsColor ? 1 : 0] = new(_runKey, _runLabel, _runMeasured, _runMeter, _currentRunId, _runSignal,
            [.. _greys], [.. _colorReadings], _savedColorSeries);
    }

    /// <summary>Called before the charts are emptied for a run of a tab; the run of the other tab stays available.</summary>
    private void BeginPlot(bool color)
    {
        if (_plotIsColor != color) KeepPlottedRun();
        _plotIsColor = color;
        _plottedRuns[color ? 1 : 0] = null;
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

    private void ForgetPlottedRuns() => Array.Clear(_plottedRuns);

    private void ShowPlottedRun(int tab)
    {
        if (tab is not (0 or 1) || _openingRun || IsBusy || IsRunningSeries || _plotIsColor == (tab == 1) || _plottedRuns[tab] is not { } run) return;
        KeepPlottedRun();
        _plotIsColor = tab == 1;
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
        _greys.AddRange(run.Greys);
        _colorReadings.AddRange(run.Colors);
        if (_greys.Count > 0) UpdateCharts();
        UpdateColorCharts();
        // The Sessions window marks the run on the charts.
        _sessionSaved?.Invoke();
    }
}
