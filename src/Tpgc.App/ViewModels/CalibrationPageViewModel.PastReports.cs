using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Sessions;

namespace Tpgc.App.ViewModels;

/// <summary>One earlier Full Auto Cal report in the list.</summary>
public sealed class PastReportRow(PastReport report, string detail)
{
    public PastReport Report { get; } = report;
    public string Title => Report.Made.LocalDateTime.ToString("f", CultureInfo.CurrentCulture);
    public string Detail { get; } = detail;
}

/// <summary>The Full Auto Cal reports dialog.</summary>
public sealed partial class PastReportsViewModel(PastReports reports, IEnumerable<PastReportRow> rows, bool includeLuminance,
    Action<bool> includeLuminanceChanged) : ObservableObject
{
    /// <summary>Asks where to save a report: the suggested name in, the path or null out.</summary>
    public Func<string, Task<string?>>? PickSaveFile { get; set; }

    public ObservableCollection<PastReportRow> Rows { get; } = [.. rows];
    public bool IsEmpty => Rows.Count == 0;

    [ObservableProperty]
    public partial bool IncludeLuminance { get; set; } = includeLuminance;

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    partial void OnIncludeLuminanceChanged(bool value) => includeLuminanceChanged(value);

    [RelayCommand]
    private void Open(PastReportRow row) => Try(() =>
        Process.Start(new ProcessStartInfo(reports.PathOf(row.Report, IncludeLuminance)) { UseShellExecute = true }));

    [RelayCommand]
    private async Task SaveAsync(PastReportRow row)
    {
        if (PickSaveFile is null) return;
        var path = await PickSaveFile($"tpgc_full_autocal_report_{row.Report.Made.LocalDateTime:yyyyMMdd_HHmm}.html");
        if (string.IsNullOrEmpty(path)) return;
        Try(() =>
        {
            File.Copy(reports.PathOf(row.Report, IncludeLuminance), path, overwrite: true);
            Status = "Saved: " + Path.GetFileName(path);
        });
    }

    private void Try(Action action)
    {
        Status = "";
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Status = "The report could not be opened: " + error.Message;
        }
    }
}

// The before/after reports of Full Auto Cal: with or without the luminance error, and the earlier ones again.
public partial class CalibrationPageViewModel
{
    private static readonly PastReports PastReports = new(Path.Combine(AppPaths.DataDirectory, "reports"));

    /// <summary>Opens the list of earlier reports.</summary>
    public Func<PastReportsViewModel, Task>? ShowPastReports { get; set; }

    /// <summary>Whether the before/after report counts the luminance error. Follows the greyscale charts until it is chosen.</summary>
    public bool ReportIncludeLuminance
    {
        get => _settings.ReportIncludeLuminance ?? GreyRefIncludesGamma;
        set
        {
            if (_settings.ReportIncludeLuminance == value) return;
            _settings.ReportIncludeLuminance = value;
            try
            {
                _store?.Save(_settings);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                StartupLog.Failure("The report setting could not be saved", error);
            }
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private Task OpenPastReportsAsync() => ShowPastReports?.Invoke(PastReportsDialog()) ?? Task.CompletedTask;

    public PastReportsViewModel PastReportsDialog()
    {
        var rows = PastReports.List().Select(r => new PastReportRow(r, string.Join(" · ", new[]
        {
            SignalLabelOf(r.Signal),
            r.PictureMode.Length > 0 ? _lg?.PictureModeLabel(r.PictureMode, SignalKey(r.Signal)) ?? r.PictureMode : "",
            r.Display,
            r.Before ? "before and after" : "after only",
        }.Where(t => t.Length > 0))));
        return new PastReportsViewModel(PastReports, rows, ReportIncludeLuminance, v => ReportIncludeLuminance = v);
    }

    /// <summary>
    /// A copy of the series on the charts, with the same readings scored with the luminance error and for
    /// the colour alone. The charts and the settings end up as they were.
    /// </summary>
    private ReportSnapshot ScoredBothWays(ReportSnapshot snapshot, string key, string label)
    {
        var copy = CopySnapshot(snapshot, key, label);
        var (grey, colour, loading) = (SelectedGreyReference, ColorIncludeLuminance, _loadingAnalysis);
        void Score(KeyChoice? reference, bool luminance)
        {
            // Not a choice of the user: nothing is saved.
            _loadingAnalysis = true;
            SelectedGreyReference = reference;
            ColorIncludeLuminance = luminance;
            _loadingAnalysis = loading;
            UpdateCharts();
            UpdateColorCharts();
        }
        try
        {
            Score(GreyReferenceChoices.First(c => c.Key == "eotf"), true);
            copy.WithLuminance = CopySnapshot(snapshot, key, label);
            Score(grey?.Key == "eotf" ? GreyReferenceChoices.First(c => c.Key == "relative") : grey, false);
            copy.ColourOnly = CopySnapshot(snapshot, key, label);
        }
        finally
        {
            Score(grey, colour);
        }
        return copy;
    }
}
