using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.App.Services;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Reports;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

/// <summary>What the report keeps of one measured series: its charts, tables and headline figures.</summary>
public sealed class ReportSnapshot
{
    public required string Key { get; init; }
    public required string Label { get; set; }
    public DateTime Measured { get; set; } = DateTime.Now;
    public bool IsColor { get; set; }

    /// <summary>The meter that took the readings, when known.</summary>
    public string Meter { get; set; } = "";
    public int Readings { get; set; }

    /// <summary>The ΔE formula the tables were scored with, for their column headers.</summary>
    public string GreyDeltaEName { get; set; } = "ΔE";
    public string ColorDeltaEName { get; set; } = "ΔE";

    /// <summary>
    /// The analysis settings the greyscale and colour figures were scored with (ΔE formula, balance
    /// formula, EOTF, gamut and white point). A snapshot is not re-scored when they change later, so
    /// the report prints them with each section.
    /// </summary>
    public string GreyAnalysis { get; set; } = "";
    public string ColorAnalysis { get; set; } = "";
    public IReadOnlyList<ReportCard> Cards { get; set; } = [];

    public ChartData? Luminance { get; set; }
    public ChartData? Balance { get; set; }
    public ChartData? Gamma { get; set; }
    public string GammaTitle { get; set; } = "Gamma";
    public ChartData? Eotf { get; set; }
    public BarChartData? GreyError { get; set; }
    public string GreyErrorTitle { get; set; } = "ΔE";
    public string BalanceTitle { get; set; } = "RGB balance (%)";
    public IReadOnlyList<GreyResultRow> GreyRows { get; set; } = [];

    /// <summary>The low and high RGB balance bars of a two-point series, or null.</summary>
    public IReadOnlyList<Tpgc.App.Controls.DeltaBar>? TwoPointLow { get; set; }
    public IReadOnlyList<Tpgc.App.Controls.DeltaBar>? TwoPointHigh { get; set; }
    public string TwoPointLowTitle { get; set; } = "Low";
    public string TwoPointHighTitle { get; set; } = "High";

    public CieChartData? Cie { get; set; }
    public BarChartData? ColorError { get; set; }
    public string ColorErrorTitle { get; set; } = "Colour ΔE";
    public IReadOnlyList<ColorResultRow> ColorRows { get; set; } = [];
    public IReadOnlyList<ColorAverageDisplay> Averages { get; set; } = [];

    /// <summary>The same readings scored with the luminance error, for a before/after report.</summary>
    public ReportSnapshot? WithLuminance { get; set; }

    /// <summary>The same readings scored for the colour alone, for a before/after report.</summary>
    public ReportSnapshot? ColourOnly { get; set; }

    /// <summary>Each greyscale step's ΔE with and without its luminance error, for the Full Auto Cal result charts.</summary>
    public IReadOnlyList<ErrorPart> GreyParts { get; set; } = [];

    /// <summary>Each colour patch's ΔE with and without its luminance error, for the Full Auto Cal result charts.</summary>
    public IReadOnlyList<ErrorPart> ColorParts { get; set; } = [];
}

/// <summary>
/// One bar of a series' ΔE, scored both ways: with the luminance error and with the colour alone.
/// <paramref name="InSummary"/> is false for steps the averages leave out (0% black).
/// </summary>
public sealed record ErrorPart(string Label, double? WithLuminance, double? ColourOnly, bool InSummary, Color? Swatch = null);

/// <summary>One series offered in the report dialog.</summary>
public sealed partial class ReportChoice(ReportSnapshot snapshot) : ObservableObject
{
    public ReportSnapshot Snapshot { get; } = snapshot;
    public string Label => Snapshot.Label;
    public string Detail => $"{Snapshot.Readings} readings · {Snapshot.Measured:HH:mm}";

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = true;
}

/// <summary>The Generate Measurement Report dialog.</summary>
public sealed partial class ReportDialogViewModel : ObservableObject
{
    public ObservableCollection<ReportChoice> Choices { get; } = [];

    /// <summary>True for a PDF (printed by the system browser engine), false for HTML.</summary>
    [ObservableProperty]
    public partial bool Pdf { get; set; }

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    public bool PdfAvailable => HtmlPrinter.Find() is not null;
}

// Generate Report of the PGenerator+ meter card: every series measured this session is kept as a
// snapshot (scored with the analysis settings in force when it was last shown, which each report
// section names) and can be written to one HTML or PDF report with its charts and tables.
public partial class CalibrationPageViewModel
{
    private readonly List<ReportSnapshot> _snapshots = [];
    private string? _runKey;

    /// <summary>When the series on the charts was measured, and with which meter (null or empty when unknown).</summary>
    private DateTime? _runMeasured;
    private string _runMeter = "";
    private string _runLabel = "";

    /// <summary>Opens the report dialog; true when the user chose Generate.</summary>
    public Func<ReportDialogViewModel, Task<bool>>? ShowReportDialog { get; set; }

    /// <summary>Renders the charts of a snapshot to PNG pictures, on the UI thread.</summary>
    public Func<ReportSnapshot, IReadOnlyList<ReportImage>>? RenderReportCharts { get; set; }

    [ObservableProperty]
    public partial string ReportStatus { get; set; } = "";

    private string ColorSeriesKey => $"{SignalKey(Signal)}-color-{SelectedColor?.Key}";

    private string CurrentSeriesKey() => IsColorTab ? ColorSeriesKey : $"{SignalKey(Signal)}-grey-{SelectedGreyscale?.Key}";

    private ReportSnapshot Snapshot(bool color)
    {
        var key = _runKey!;
        var snapshot = _snapshots.FirstOrDefault(s => s.Key == key);
        if (snapshot is null)
        {
            snapshot = new ReportSnapshot { Key = key, Label = _runLabel, IsColor = color, Measured = _runMeasured ?? DateTime.Now };
            _snapshots.Add(snapshot);
        }
        snapshot.Label = _runLabel;
        // A colour series that also carries greys reports as colour, whichever chart updated first.
        if (color) snapshot.IsColor = true;
        // Re-analysing under new settings keeps the time the series was measured.
        if (_runMeasured is { } measured) snapshot.Measured = measured;
        if (_runMeter.Length > 0) snapshot.Meter = _runMeter;
        return snapshot;
    }

    private void CaptureGreySnapshot(GreyscaleReport report, GreyscaleTarget target, IReadOnlyList<GreyscaleLevel> levels)
    {
        if (_runKey is null || _greys.Count == 0 || !HasCharts) return;
        var s = Snapshot(false);
        // Scored against the target curve, a step's ΔE carries its luminance error and DeltaEChroma is the colour alone.
        var both = target.Reference == Tpgc.Core.Color.GreyReference.AbsoluteWithGamma ? report
            : GreyscaleAnalysis.Analyze(_greys, target with { Reference = Tpgc.Core.Color.GreyReference.AbsoluteWithGamma }, levels);
        s.GreyParts = both.Points.Select(p => new ErrorPart(p.StimulusPercent.ToString("0.#", CultureInfo.InvariantCulture),
            p.DeltaE, p.DeltaEChroma ?? p.DeltaE, p.StimulusPercent > 0)).ToList();
        s.Readings = _greys.Count;
        s.Luminance = LuminanceChart;
        s.Balance = BalanceChart;
        s.Gamma = GammaChart;
        s.GammaTitle = SecondChartLabel;
        s.Eotf = EotfChart;
        s.GreyError = ErrorChart;
        s.GreyErrorTitle = GreyDeltaELabel;
        s.BalanceTitle = BalanceChartLabel;
        s.GreyRows = GreyRows.ToList();
        s.GreyDeltaEName = report.DeltaEName;
        s.GreyAnalysis = GreyAnalysisText();
        if (_runKey.EndsWith("-grey-2", StringComparison.Ordinal))
        {
            s.TwoPointLow = TwoPointLowBars;
            s.TwoPointHigh = TwoPointHighBars;
            s.TwoPointLowTitle = $"{TwoPointLowTitle} RGB balance";
            s.TwoPointHighTitle = $"{TwoPointHighTitle} RGB balance";
        }
        var ccts = report.Points.Where(p => p.StimulusPercent > 0 && p.Cct is not null).Select(p => p.Cct!.Value).ToList();
        // Peak and black only from the 100% and 0% steps: a two-point or custom series has neither.
        var white = report.Points.FirstOrDefault(p => Math.Abs(p.StimulusPercent - 100) < 1e-9);
        var black = report.Points.FirstOrDefault(p => p.StimulusPercent <= 0);
        var cards = new List<ReportCard>
        {
            new($"Average {report.DeltaEName} (excl. 0%)", report.AverageDeltaE is { } a ? Inv($"{a:0.00}") : "--"),
            new("Peak luminance", white is not null ? Inv($"{white.Measured.Y:0.0} cd/m²") : "--"),
            new("Black level", black is not null ? Inv($"{Math.Max(0, black.Measured.Y):0.0000} cd/m²") : "--"),
            new("Contrast ratio", white is null || black is null ? "--" : black.Measured.Y <= 0 ? "Infinite" : Inv($"{white.Measured.Y / black.Measured.Y:0}:1")),
            new("Average CCT", ccts.Count > 0 ? Inv($"{ccts.Average():0} K") : "--"),
        };
        if (report.AverageGamma is { } gamma) cards.Add(new("Average gamma", Inv($"{gamma:0.00}")));
        s.Cards = cards;
    }

    private void CaptureColorSnapshot(ColorReport report)
    {
        if (_runKey is null || !HasColors) return;
        var s = Snapshot(true);
        s.Readings = report.Points.Count;
        s.Cie = CieData;
        s.ColorError = DeltaEBars;
        s.ColorErrorTitle = ColorDeltaELabel;
        s.ColorRows = ColorRows.ToList();
        s.ColorDeltaEName = report.DeltaEName;
        s.ColorAnalysis = ColorAnalysisText();
        s.Averages = ColorAverageRows.ToList();
        s.ColorParts = report.Points.Select(p => new ErrorPart(p.Name, p.DeltaELuminance, p.DeltaEChroma, true, Swatch(p.Target))).ToList();
        var luminances = _colorReadings.Select(c => c.Measured.Y).Where(y => y > 0).ToList();
        s.Cards =
        [
            new("Peak luminance", luminances.Count > 0 ? Inv($"{luminances.Max():0.0} cd/m²") : "--"),
            new("Average luminance", luminances.Count > 0 ? Inv($"{luminances.Average():0.0} cd/m²") : "--"),
            new("Readings", _colorReadings.Count.ToString(CultureInfo.InvariantCulture)),
            new($"Average {report.DeltaEName}", report.AverageDeltaE is { } a ? Inv($"{a:0.00}") : "--"),
            new($"Highest {report.DeltaEName}", report.MaxDeltaE is { } m ? Inv($"{m:0.00}") : "--"),
        ];
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>The target a series is scored against: EOTF, gamut and white point.</summary>
    private string TargetText()
    {
        var target = AnalysisTarget(_runSignal);
        var white = target.WhitePoint ?? TargetWhitePoint;
        return Inv($"{EotfLabel(_runSignal)}, {(target.Gamut ?? TargetSpace).Label}, white x {white.X:0.0000} y {white.Y:0.0000}");
    }

    private string GreyAnalysisText()
    {
        var parts = new List<string> { GreyDeltaELabel, "RGB balance " + (SelectedBalanceFormula?.Label ?? "Absolute") };
        if (SelectedGrayWorld is { Key: not "1" } grayWorld) parts.Add("Grey World " + grayWorld.Label);
        parts.Add(TargetText());
        return string.Join("; ", parts);
    }

    private string ColorAnalysisText() => ColorDeltaELabel + "; " + TargetText();

    private bool CanGenerateReport() => !IsBusy && _snapshots.Count > 0;

    /// <summary>Empties the report's list of series (a new session, cleared charts, or a session restored).</summary>
    private void ClearReportSnapshots()
    {
        _snapshots.Clear();
        GenerateReportCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanGenerateReport))]
    private async Task GenerateReportAsync()
    {
        if (ShowReportDialog is null || PickSaveFile is null || RenderReportCharts is null) return;
        var dialog = new ReportDialogViewModel();
        foreach (var s in _snapshots) dialog.Choices.Add(new ReportChoice(s));
        if (!await ShowReportDialog(dialog)) return;
        var chosen = dialog.Choices.Where(c => c.IsChecked).Select(c => c.Snapshot).ToList();
        if (chosen.Count == 0)
        {
            ReportStatus = "No reportable series data found.";
            return;
        }
        var extension = dialog.Pdf ? ".pdf" : ".html";
        var path = await PickSaveFile("tpgc_measurement_report" + extension, extension);
        if (string.IsNullOrEmpty(path)) return;

        ReportStatus = "Writing the report…";
        try
        {
            var sections = chosen.Select(s => Section(s, RenderReportCharts(s))).ToList();
            var html = HtmlReport.Write("Measurement report", $"TPGC · {_meters.CurrentChoice?.Label ?? "meter"}", DateTime.Now, sections);
            if (dialog.Pdf)
            {
                await HtmlPrinter.PrintToPdfAsync(html, path);
            }
            else
            {
                await File.WriteAllTextAsync(path, html);
            }
            ReportStatus = $"Report saved: {Path.GetFileName(path)}.";
            Tpgc.App.Services.Toasts.Show(ReportStatus);
            if (dialog.OpenWhenDone) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ReportStatus = $"The report could not be written: {error.Message}";
            Tpgc.App.Services.Toasts.Show(ReportStatus, error: true);
        }
    }

    private static ReportSection Section(ReportSnapshot s, IReadOnlyList<ReportImage> images)
    {
        var tables = new List<ReportTable>();
        if (!s.IsColor)
        {
            tables.Add(new ReportTable("Greyscale measurements",
                ["Patch", "Y cd/m²", "Target Y", "x", "y", "CCT", "Gamma", "R %", "G %", "B %", s.GreyDeltaEName],
                s.GreyRows.Select(r => (IReadOnlyList<ReportCell>)
                [
                    r.Step + "%", r.Luminance, r.TargetLuminance, r.X, r.Y, r.Cct, r.Gamma, r.Red, r.Green, r.Blue,
                    new ReportCell(r.DeltaE, Hex(r.DeltaEBrush), true),
                ]).ToList()));
        }
        else
        {
            tables.Add(new ReportTable("Series averages",
                ["Group", "n", "Avg Δx", "Avg Δy", "Avg Y cd/m²", "Avg " + s.ColorDeltaEName, "Max " + s.ColorDeltaEName],
                s.Averages.Select(a => (IReadOnlyList<ReportCell>)
                [
                    new ReportCell(a.Group, Bold: a.Weight == FontWeight.SemiBold, Swatch: Hex(a.Swatch)),
                    a.Count, a.AverageDx, a.AverageDy, a.AverageLuminance,
                    new ReportCell(a.AverageDeltaE, Hex(a.AverageBrush), true),
                    new ReportCell(a.MaxDeltaE, Hex(a.MaxBrush), true),
                ]).ToList()));
            tables.Add(new ReportTable("Colour readings",
                ["Patch", "Y cd/m²", "x", "y", "Target x", "Target y", "Target Y", "Δx", "Δy", "Y err %", s.ColorDeltaEName],
                s.ColorRows.Select(r => (IReadOnlyList<ReportCell>)
                [
                    new ReportCell(r.Name, Swatch: Hex(r.TargetSwatch)),
                    r.Luminance, r.X, r.Y, r.TargetX, r.TargetY, r.TargetLuminance, r.Dx, r.Dy, r.LuminanceError,
                    new ReportCell(r.DeltaE, Hex(r.DeltaEBrush), true),
                ]).ToList()));
        }
        var meter = s.Meter.Length > 0 ? " · " + s.Meter : "";
        // Scores are kept as they were when the series was last on the charts: say what they used.
        var analysis = s.IsColor ? s.ColorAnalysis : s.GreyAnalysis;
        var scored = analysis.Length > 0 ? " · Scored with " + analysis : "";
        return new ReportSection(s.Label, $"Measured {s.Measured:yyyy-MM-dd HH:mm} · {s.Readings} readings{meter}{scored}", s.Cards, images, tables);
    }

    private static string? Hex(IBrush? brush) =>
        brush is ISolidColorBrush { Color: var c } && c.A > 0 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : null;
}
