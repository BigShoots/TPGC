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

// Chart views and actions around the measured data: the EOTF view and log scales, continuous
// reading, clearing the charts and exporting the readings as CSV.
public partial class CalibrationPageViewModel
{
    /// <summary>The lower left greyscale chart: 0 shows gamma, 1 the EOTF.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGammaChart), nameof(ShowEotfChart))]
    public partial int GammaView { get; set; }

    public bool ShowGammaChart => GammaView == 0;

    public bool ShowEotfChart => GammaView == 1;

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
    private void UpdateEotf(GreyscaleReport report, System.Collections.Generic.IReadOnlyList<double> steps)
    {
        var measuredWhite = Math.Max(report.WhiteLuminance, 1e-6);
        var targetWhite = report.Points.Where(p => p.StimulusPercent >= 100).Select(p => p.TargetLuminance).DefaultIfEmpty(measuredWhite).Max();
        if (!(targetWhite > 0)) targetWhite = measuredWhite;
        double Measured(GreyscalePoint p) => EotfAbsolute ? p.Measured.Y : 100 * p.Measured.Y / measuredWhite;
        double Target(GreyscalePoint p) => EotfAbsolute ? p.TargetLuminance : 100 * p.TargetLuminance / targetWhite;

        var top = EotfAbsolute ? NiceCeiling(Math.Max(measuredWhite, targetWhite)) : 100;
        var channels = ChannelEotfLines(report, EotfAbsolute);
        var positives = report.Points.SelectMany(p => new[] { Measured(p), Target(p) })
            .Concat(channels.SelectMany(l => l.Points).Select(p => p.Y)).Where(v => v > 0).ToList();
        var floor = positives.Count == 0 ? top / 1000 : Math.Pow(10, Math.Floor(Math.Log10(positives.Min())));
        EotfChart = new ChartData
        {
            HoverNotes = _greyHover,
            YMin = EotfLogScale ? floor : 0,
            YMax = top,
            YStep = top / 5,
            LogY = EotfLogScale,
            XTicks = steps,
            ValueFormat = EotfAbsolute ? "0.####" : "0.###",
            Annotation = EotfAbsolute ? "cd/m²" : "% of white",
            Lines =
            [
                new ChartLine("Target", ChartTheme.Target, report.Points.Select(p => new Point(p.StimulusPercent, Target(p))).ToList(), Dashed: true, Markers: false),
                new ChartLine("Measured", ChartTheme.Measured, report.Points.Select(p => new Point(p.StimulusPercent, Measured(p))).ToList()),
                .. channels,
            ],
        };

        if (LuminanceLogScale && LuminanceChart is { } luminance)
        {
            var lows = report.Points.SelectMany(p => new[] { p.Measured.Y, p.TargetLuminance }).Where(v => v > 0).ToList();
            var low = lows.Count == 0 ? luminance.YMax / 1000 : Math.Pow(10, Math.Floor(Math.Log10(lows.Min())));
            LuminanceChart = luminance with { LogY = true, YMin = low };
        }
    }

    /// <summary>Removes every reading and chart, keeping the settings.</summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private void ClearChartData()
    {
        Readings.Clear();
        _rowKeys.Clear();
        ResetThumbStates();
        _greys.Clear();
        _colorReadings.Clear();
        GreyRows.Clear();
        ColorRows.Clear();
        ColorAverageRows.Clear();
        HasCharts = false;
        HasColors = false;
        LuminanceChart = BalanceChart = GammaChart = EotfChart = null;
        GreyChartMinWidth = 0;
        ErrorChart = null;
        CieData = null;
        DeltaEBars = null;
        _greyReport = null;
        UpdateTwoPointResults(null);
        SummaryText = "";
        ColorSummaryText = "";
        ProgressText = "";
        ExportStatus = "";
    }

    private bool CanClear() => !IsBusy;

    /// <summary>Reads again and again until stopped, like the meter's continuous mode.</summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task ContinuousAsync()
    {
        ErrorText = "";
        IsBusy = true;
        IsRunningSeries = true;
        IsContinuous = true;
        _run = new CancellationTokenSource();
        var count = 0;
        try
        {
            while (!_run.Token.IsCancellationRequested)
            {
                var measurement = await _meters.ReadAsync(_run.Token);
                count++;
                Show(measurement);
                Readings.Insert(0, Row($"{_generators.LastPatch?.Name ?? "Reading"} #{count}", measurement));
                while (Readings.Count > 500) Readings.RemoveAt(Readings.Count - 1);
                ProgressText = $"Continuous: {count} readings. Stop ends it.";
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
            ProgressText = count > 0 ? $"Continuous reading stopped after {count} readings." : "";
            _run.Dispose();
            _run = null;
            IsContinuous = false;
            IsRunningSeries = false;
            IsBusy = false;
        }
    }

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
            var target = GreyOptions(AnalysisTarget() with { Mode = _runSignal });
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
