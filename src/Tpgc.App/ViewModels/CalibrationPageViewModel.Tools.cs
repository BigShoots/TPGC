using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.Calibration.Analysis;

namespace Tpgc.App.ViewModels;

// Chart views and actions around the measured data: the EOTF view and log scales, clearing the charts and exporting the readings as CSV.
public partial class CalibrationPageViewModel
{
    /// <summary>The selected tab in the luminance chart.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLuminanceChart), nameof(ShowEotfChart))]
    public partial int LuminanceView { get; set; }

    public bool ShowLuminanceChart => !ShowEotfChart;

    public bool ShowEotfChart => LuminanceView == 1;

    [ObservableProperty]
    public partial ChartData? EotfChart { get; set; }

    /// <summary>Plot the EOTF in cd/m² instead of percent of white.</summary>
    [ObservableProperty]
    public partial bool EotfAbsolute { get; set; }

    [ObservableProperty]
    public partial bool EotfLogScale { get; set; }

    [ObservableProperty]
    public partial bool LuminanceLogScale { get; set; }

    /// <summary>True while the meter reads over and over.</summary>
    [ObservableProperty]
    public partial bool IsContinuous { get; set; }

    /// <summary>Set by the view: asks where to save a file, given a suggested name and extension.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    partial void OnEotfAbsoluteChanged(bool value) => UpdateCharts();
    partial void OnEotfLogScaleChanged(bool value) => UpdateCharts();
    partial void OnLuminanceLogScaleChanged(bool value) => UpdateCharts();

    /// <summary>
    /// The EOTF view: measured output against the target curve, as percent of white or in cd/m²,
    /// on a linear or logarithmic axis. Also puts the luminance chart on a log axis when asked.
    /// </summary>
    private void UpdateEotf(GreyscaleReport report, System.Collections.Generic.IReadOnlyList<double> steps, double xMax,
        System.Collections.Generic.IReadOnlyList<double> zeroLuminanceSteps)
    {
        var measuredWhite = Math.Max(report.WhiteLuminance, 1e-6);
        var targetWhite = report.TargetWhiteLuminance > 0 ? report.TargetWhiteLuminance : measuredWhite;
        var measured = report.Points.Select(p => new Point(p.StimulusPercent,
            EotfAbsolute ? p.Measured.Y : 100 * p.Measured.Y / measuredWhite)).ToList();
        var target = report.TargetCurve.Select(p => new Point(p.Stimulus,
            EotfAbsolute ? p.Luminance : 100 * p.Luminance / targetWhite)).ToList();
        var channels = ChannelEotfLines(report, EotfAbsolute);
        var values = target.Concat(measured).Concat(channels.SelectMany(line => line.Points)).Select(p => p.Y).ToList();
        var top = EotfAbsolute ? NiceCeiling(Math.Max(1, values.Max())) : 100;
        var positives = values.Where(v => v > 0).ToList();
        var floor = positives.Count == 0 ? top / 1000 : Math.Pow(10, Math.Floor(Math.Log10(positives.Min())));
        EotfChart = new ChartData
        {
            HoverNotes = _greyHover,
            ZeroLuminanceSteps = zeroLuminanceSteps,
            YMin = EotfLogScale ? floor : 0,
            YMax = top,
            YStep = top / 5,
            LogY = EotfLogScale,
            XMax = xMax,
            XTicks = steps,
            InteractionSteps = steps,
            ValueFormat = EotfAbsolute ? "0.####" : "0.###",
            Annotation = EotfAbsolute ? "cd/m²" : "% of white",
            Lines =
            [
                new ChartLine("Target", ChartTheme.Target, target, Dashed: true, Markers: false),
                new ChartLine("Measured", ChartTheme.Measured, measured),
                .. channels,
            ],
        };

        if (LuminanceLogScale && LuminanceChart is { } luminance)
        {
            var lows = luminance.Lines.SelectMany(line => line.Points).Select(p => p.Y).Where(v => v > 0).ToList();
            var low = lows.Count == 0 ? luminance.YMax / 1000 : Math.Pow(10, Math.Floor(Math.Log10(lows.Min())));
            LuminanceChart = luminance with { LogY = true, YMin = low };
        }
    }

    /// <summary>Removes every reading and chart, keeping the settings.</summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private void ClearChartData()
    {
        ClearAutoCalChartSeries();
        ClearReadingRows();
        ClearSavedPatches();
        ForgetPlottedRuns();
        // Cleared charts leave nothing for the report either.
        ClearReportSnapshots();
        ResetThumbStates();
        ResetLiveReading();
        _greys.Clear();
        _colorReadings.Clear();
        _savedColorSeries = null;
        GreyRows.Clear();
        ColorRows.Clear();
        ColorAverageRows.Clear();
        HasCharts = false;
        HasColors = false;
        UpdateCharts();
        UpdateColorCharts();
        ProgressText = "";
        ExportStatus = "";
    }

    private bool CanClear() => !IsBusy;

    [ObservableProperty]
    public partial string ExportStatus { get; set; } = "";

    /// <summary>Saves every reading of the last run with its analysis, in the PGenerator+ CSV layout.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportCsvAsync()
    {
        if (_colorReadings.Count == 0 || PickSaveFile is null) return;
        var name = $"tpgc_measurements_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var path = await PickSaveFile(name, ".csv");
        if (path is null) return;
        try
        {
            // Auto Cal readings are taken in calibration mode, where HDR follows gamma 2.2: as on the charts.
            var target = AutoCalGreyChartTarget(_runSignal) ?? GreyOptions(AnalysisTarget(_runSignal));
            var csv = MeasurementCsv.Write(_colorReadings.ToList(), target, _runSignal != Tpgc.Core.Patterns.SignalMode.Sdr, TargetWhitePoint);
            await File.WriteAllTextAsync(path, csv);
            ExportStatus = $"Saved {_colorReadings.Count} readings to {Path.GetFileName(path)}.";
            Tpgc.App.Services.Toasts.Show(ExportStatus);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ExportStatus = $"The file could not be saved: {error.Message}";
        }
    }

    private bool CanExport() => !IsBusy && _colorReadings.Count > 0;
}
