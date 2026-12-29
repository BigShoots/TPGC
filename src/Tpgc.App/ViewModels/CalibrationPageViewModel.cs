using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia;
using Avalonia.Media;
using Tpgc.App.Controls;
using Tpgc.App.Services;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;
using Tpgc.Meters;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>
/// A choice in the Display type list (a technology key) or the Meter profile list ("" for Auto,
/// "none", or a correction file token). Disabled entries are listed but cannot be picked.
/// </summary>
public sealed record CorrectionChoice(string Label, string Key, bool Enabled = true)
{
    public override string ToString() => Label;
}

/// <summary>One greyscale step in the results table.</summary>
public sealed record GreyResultRow(string Step, string Luminance, string TargetLuminance, string X, string Y, string Cct,
    string Gamma, string Red, string Green, string Blue, string DeltaE, IBrush DeltaEBrush, string Xyz = "");

/// <summary>One colour patch in the results table.</summary>
public sealed record ColorResultRow(string Name, IBrush TargetSwatch, IBrush? ActualSwatch, string Luminance, string X, string Y,
    string TargetX, string TargetY, string TargetLuminance, string LuminanceError, string DeltaE, IBrush DeltaEBrush,
    string Dx = "", string Dy = "", string Cct = "", string Xyz = "");

public sealed record ReadingRow(string Name, string Luminance, string X, string Y, string Cct, string Xyz)
{
    internal double? SeriesOrder { get; init; }
}

public partial class CalibrationPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly MeterService _meters;
    private readonly AppSettings _settings;
    private readonly SessionStore? _sessions;
    private readonly Action? _sessionSaved;
    private readonly SettingsStore? _store;
    private CancellationTokenSource? _run;

    public CalibrationPageViewModel(GeneratorService generators, MeterService meters, AppSettings settings, SessionStore? sessions = null, Action? sessionSaved = null, SettingsStore? store = null, LgService? lg = null)
    {
        _lg = lg;
        _generators = generators;
        _meters = meters;
        _settings = settings;
        _sessions = sessions;
        _sessionSaved = sessionSaved;
        _store = store;
        SettleMilliseconds = settings.SettleMilliseconds;
        WatchResultRows();
        LoadTargets();
        LoadDisplayTypes();
        LoadWhiteChoices();
        SelectedDvRange = DvRangeChoices.FirstOrDefault(c => c.Key == _settings.DvPatchRange) ?? DvRangeChoices[0];
        LoadCorrectionLuts(settings.CorrectionLut);
        LoadProfileHandling(settings.ProfileHandling);
        HookGenerator();
        // Measurement Options changed during a run restart the meter once nothing measures.
        MeasurementActivity.Shared.Changed += () =>
        {
            if (_meterReopenPending && !MeasurementActivity.Shared.IsMeasuring)
                Dispatcher.UIThread.Post(() => _ = ReopenMeterIfOptionsChangedAsync());
        };
        RebuildThumbs();
        OfferLastSession();
        CorrectionCatalog.Shared.Changed += () => Dispatcher.UIThread.Post(() => { LoadCorrectionChoices(SelectedCorrection?.Key ?? ""); LoadWhiteChoices(); });
    }

    public override string Title => "Calibration";
    public override string Icon => Icons.Target;

    public ObservableCollection<MeterChoice> Meters { get; } = [];

    /// <summary>The analysed greyscale steps, one row each.</summary>
    public ObservableCollection<GreyResultRow> GreyRows { get; } = [];

    /// <summary>The analysed colour patches, one row each.</summary>
    public ObservableCollection<ColorResultRow> ColorRows { get; } = [];

    private static string F(double? value, string format) =>
        value is { } v && double.IsFinite(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// Display types the meter can be set up for, with the correction each one uses: the
    /// technology presets and every correction file (see <see cref="CorrectionCatalog"/>).
    /// </summary>
    public ObservableCollection<CorrectionChoice> CorrectionChoices { get; } = [];


    [ObservableProperty]
    public partial CorrectionChoice? SelectedCorrection { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial MeterChoice? SelectedMeter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ReadCommand), nameof(MeasureGreyscaleCommand), nameof(ReadWhitePointCommand), nameof(MeasureTargetWhiteCommand), nameof(MeasureTargetBlackCommand), nameof(ContinuousCommand), nameof(ReadSelectionCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ReadCommand), nameof(MeasureGreyscaleCommand), nameof(ReadWhitePointCommand), nameof(MeasureTargetWhiteCommand), nameof(MeasureTargetBlackCommand), nameof(DetectCommand), nameof(UseSimulatedMeterCommand), nameof(StopRunCommand), nameof(ContinuousCommand), nameof(ClearChartDataCommand), nameof(ExportCsvCommand), nameof(ReadSelectionCommand), nameof(GenerateReportCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRunCommand))]
    public partial bool IsRunningSeries { get; set; }

    /// <summary>Stop was pressed and the meter is finishing the reading it had started.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRunCommand))]
    public partial bool IsStopping { get; set; }

    partial void OnIsRunningSeriesChanged(bool value)
    {
        if (!value) IsStopping = false;
    }

    [ObservableProperty]
    public partial string MeterStatus { get; set; } = "Not connected";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial int SettleMilliseconds { get; set; } = 1000;

    [ObservableProperty]
    public partial string LastLuminance { get; set; } = "";

    [ObservableProperty]
    public partial string LastChromaticity { get; set; } = "";

    [ObservableProperty]
    public partial string LastCct { get; set; } = "";

    [ObservableProperty]
    public partial string LastXyz { get; set; } = "";

    [ObservableProperty]
    public partial ChartData? LuminanceChart { get; set; }

    [ObservableProperty]
    public partial ChartData? BalanceChart { get; set; }

    [ObservableProperty]
    public partial ChartData? GammaChart { get; set; }

    [ObservableProperty]
    public partial BarChartData? ErrorChart { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasCharts { get; set; }

    [ObservableProperty]
    public partial CieChartData? CieData { get; set; }

    [ObservableProperty]
    public partial BarChartData? DeltaEBars { get; set; }

    [ObservableProperty]
    public partial bool HasColors { get; set; }

    [ObservableProperty]
    public partial string ColorSummaryText { get; set; } = "";

    private readonly List<ColorInput> _colorReadings = [];
    private CieXyz? _lastXyz;

    /// <summary>
    /// The measured red, green and blue at full drive (patches whose target is a corner of the
    /// target gamut), or nothing when the series lacks one of them.
    /// </summary>
    private static IReadOnlyList<Point> MeasuredPrimaries(IReadOnlyList<CiePoint> points, RgbColorSpace gamut)
    {
        var corners = new[] { gamut.Red, gamut.Green, gamut.Blue };
        var found = new List<Avalonia.Point>();
        foreach (var corner in corners)
        {
            var hit = points.LastOrDefault(p => p.MeasuredX is not null
                && Math.Abs(p.TargetX - corner.X) < 0.002 && Math.Abs(p.TargetY - corner.Y) < 0.002);
            if (hit?.MeasuredX is not { } mx || hit.MeasuredY is not { } my) return [];
            found.Add(new Point(mx, my));
        }
        return found;
    }

    internal bool IsColorCheckerSeries => SelectedColor?.Key is "classic" or "classic24" or "hcfr" or "hcfr24" or "sg96" or "sgskin" or "hdrcontent" or "hdrcontent120";

    /// <summary>Plots the selected series targets and overlays any matching measurements.</summary>
    private void UpdateColorCie(ColorReport? report)
    {
        var points = new List<CiePoint>();
        RgbColorSpace? runGamut = null;
        if (IsColorTab && _savedColorSeries != ColorSeriesKey)
        {
            var measured = report?.Points.ToDictionary(p => p.Name, StringComparer.Ordinal);
            var readings = ColorPlotInputs().ToDictionary(p => p.Step.Name, StringComparer.Ordinal);
            var white = report?.White?.Y ?? (TargetWhiteFollowsMeasured ? null : TargetWhiteNits)
                ?? (Signal == SignalMode.Sdr ? 100 : 1000);
            foreach (var step in _thumbSeriesSteps)
            {
                if (step.IsBlackReference) continue;
                bool includeWhite = step.IsWhiteReference && (_wizardChartSeries is not null || IsColorCheckerSeries || step.HasAuthoredChromaticity);
                if (!includeWhite && (!ColorAnalysis.IsColor(step) || step.IsWhiteReference)) continue;
                var target = step.TargetChromaticity ?? (includeWhite ? TargetWhitePoint : (Chromaticity?)null);
                if (target is not { } xyTarget) continue;
                double? targetY = step.ScaledTargetLuminance(DiffuseScale) ?? step.TargetRelativeLuminance * white;
                var mark = CieMark(step.Name, xyTarget, targetY);
                if (readings.TryGetValue(step.Name, out var reading) && SamePatch(step.Patch, reading.Step.Patch)
                    && step.Patch.Range == reading.Step.Patch.Range)
                {
                    if (includeWhite && reading.Measured is { Y: > 0, Sum: > 0 } xyz)
                    {
                        var xy = xyz.ToChromaticity();
                        mark = mark with { MeasuredX = xy.X, MeasuredY = xy.Y, MeasuredLuminance = xyz.Y };
                    }
                    else if (measured?.GetValueOrDefault(step.Name) is { } point)
                        mark = CieMark(step.Name, xyTarget, targetY, point);
                }
                points.Add(mark);
            }
        }
        else if (report is not null)
        {
            points.AddRange(report.Points.Select(p => CieMark(p.Name, p.Target, p.TargetLuminance, p)));
            runGamut = GamutOf(points);
        }

        var gamut = IsColorTab && _wizardChartSeries?.Signal == SignalMode.Hdr10 ? RgbColorSpace.Bt2020 : runGamut ?? TargetSpace;
        var measuredNames = points.Where(p => p.MeasuredX is not null).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var latest = _colorReadings.LastOrDefault(r => measuredNames.Contains(r.Step.Name));
        CieData = new CieChartData
        {
            LastMeasuredName = latest.Step?.Name,
            Gamut = [Pt(gamut.Red), Pt(gamut.Green), Pt(gamut.Blue)],
            GamutName = CustomWhiteOverride is { } wp
                ? FormattableString.Invariant($"{gamut.Label.Split(" / ")[0]} / x {wp.X:F4} y {wp.Y:F4}")
                : gamut.Label,
            WhitePoint = Pt(TargetWhitePoint),
            Points = points,
            MeasuredGamut = MeasuredPrimaries(points, gamut),
        };
        BuildCie3D();

        static Point Pt(Chromaticity c) => new(c.X, c.Y);
    }

    private static CiePoint CieMark(string name, Chromaticity target, double? targetY, ColorPoint? reading = null) =>
        new(name, target.X, target.Y, reading?.MeasuredChromaticity?.X, reading?.MeasuredChromaticity?.Y,
            Swatch(target), targetY, reading?.MeasuredChromaticity is not null ? reading.Measured.Y : null);

    /// <summary>Rebuilds the colour results from the patches measured so far.</summary>
    private void UpdateColorCharts()
    {
        var hdr = _runSignal != SignalMode.Sdr;
        var report = ColorAnalysis.Analyze(_colorReadings, hdr, options: ColorOptions());
        _colorReport = report;
        OnPropertyChanged(nameof(ColorHasLuminanceError));
        OnPropertyChanged(nameof(ColorLuminanceIsOptional));
        var colorSplit = report.Options.IncludeLuminance && ColorSeparateLuminance;
        ColorDeltaELabel = colorSplit ? report.DeltaELabel.Replace("+ Luminance)", "+ Luminance, separated)") : report.DeltaELabel;
        HasColors = report.Points.Count > 0;
        var plotInputs = ColorPlotInputs();
        var plot = _previousColorPlot is null ? report : ColorAnalysis.Analyze(plotInputs, hdr, options: ColorOptions());
        UpdateColorCie(plot);
        BuildCube();
        ColorRows.Clear();
        ColorAverageRows.Clear();
        var bars = plot.Points.Select(p => new ChartBar(p.Name, p.DeltaE, p.DeltaE is { } e ? ChartTheme.ErrorColor(e) : ChartTheme.Axis,
            Swatch(p.Target), p.MeasuredChromaticity is { } m ? Swatch(m) : null,
            colorSplit ? p.DeltaEChroma : null, colorSplit && p.DeltaEChroma is { } ce ? ChartTheme.ErrorColor(ce) : null)).ToList();
        // Black references stay out of the colour statistics, but a measured zero belongs on the chart.
        bars.AddRange(plotInputs.Where(r => r.Step.IsBlackReference && r.Measured == default)
            .Select(r => new ChartBar(r.Step.Name, 0, ChartTheme.ErrorColor(0), Colors.Black)));
        DeltaEBars = bars.Count == 0 ? null : new BarChartData
        {
            Bars = bars,
            Guides = BarChartData.ErrorGuides,
            Annotation = report.AverageDeltaE is { } avg
                ? FormattableString.Invariant($"Average {avg:0.00}   Max {report.MaxDeltaE:0.00}")
                : "",
        };
        if (!HasColors)
        {
            ColorSummaryText = "";
            return;
        }
        foreach (var p in report.Points)
        {
            var reading = Row(p.Name, new Measurement(p.Measured.X, p.Measured.Y, p.Measured.Z));
            ColorRows.Add(new ColorResultRow(p.Name, new SolidColorBrush(Swatch(p.Target)),
                p.MeasuredChromaticity is { } mc ? new SolidColorBrush(Swatch(mc)) : null,
                F(p.Measured.Y, "0.000"), F(p.MeasuredChromaticity?.X, "0.0000"), F(p.MeasuredChromaticity?.Y, "0.0000"),
                F(p.Target.X, "0.0000"), F(p.Target.Y, "0.0000"), F(p.TargetLuminance, "0.000"),
                F(p.LuminanceErrorPercent, "+0.0;-0.0;0.0"), F(p.DeltaE, "0.00"),
                p.DeltaE is { } de ? new SolidColorBrush(ChartTheme.ErrorColor(de)) : Brushes.Transparent,
                F(p.MeasuredChromaticity is { } dxc ? dxc.X - p.Target.X : null, "+0.0000;-0.0000;0.0000"),
                F(p.MeasuredChromaticity is { } dyc ? dyc.Y - p.Target.Y : null, "+0.0000;-0.0000;0.0000"),
                reading.Cct, reading.Xyz));
        }
        foreach (var a in ColorAverages.Compute(report))
        {
            ColorAverageRows.Add(new ColorAverageDisplay(a.Group, a.Count.ToString(CultureInfo.InvariantCulture),
                F(a.AverageDx, "0.0000"), F(a.AverageDy, "0.0000"), F(a.AverageLuminance, "0.0"),
                a.AverageDeltaE is { } ad ? ad.ToString("0.00", CultureInfo.InvariantCulture) : "--", ErrorBrush(a.AverageDeltaE),
                a.MaxDeltaE is { } md ? md.ToString("0.00", CultureInfo.InvariantCulture) : "--", ErrorBrush(a.MaxDeltaE),
                a.Swatch is { } sw ? new SolidColorBrush(Swatch(sw)) : Brushes.Transparent,
                a.IsTotal ? FontWeight.SemiBold : FontWeight.Normal));
        }
        ColorSummaryText = report.AverageDeltaE is { } average
            ? FormattableString.Invariant($"{report.Points.Count} patches, {report.DeltaEName} average {average:0.00}, highest {report.MaxDeltaE:0.00}.")
            : $"{report.Points.Count} patches. Colour errors need a white reading first.";
        if (_previousColorPlot is null) CaptureColorSnapshot(report);
    }

    /// <summary>A colour to draw a patch with: the target chromaticity shown as bright as sRGB allows.</summary>
    private static Color Swatch(Chromaticity target)
    {
        var rgb = RgbColorSpace.Bt709.FromXyz(target.ToXyz(1));
        var r = Math.Max(0, rgb.R); var g = Math.Max(0, rgb.G); var b = Math.Max(0, rgb.B);
        var peak = Math.Max(r, Math.Max(g, b));
        if (!(peak > 0)) return Colors.Gray;
        byte Encode(double v) => (byte)Math.Round(255 * TransferFunctions.SrgbEncodeBounded(v / peak));
        return Color.FromRgb(Encode(r), Encode(g), Encode(b));
    }

    private readonly List<GreyscaleInput> _greys = [];
    private SignalMode _runSignal = SignalMode.Sdr;

    [ObservableProperty]
    public partial string SecondChartLabel { get; set; } = "Gamma";

    private IReadOnlyList<GreyscaleLevel> ChartLevels(SignalMode signal)
    {
        var anchors = new SortedDictionary<double, double> { [0] = 0 };
        foreach (var thumb in Thumbs)
        {
            var step = thumb.Step;
            if (step.Patch.Signal == signal && step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } x)
                anchors[x] = step.SignalPercent ?? x;
        }
        foreach (var reading in _greys)
            anchors[reading.StimulusPercent] = reading.SignalPercent ?? reading.StimulusPercent;
        if (anchors.Last().Key <= 100) anchors.TryAdd(100, 100);

        // Sample between patch levels without losing their actual signal codes.
        var levels = new List<GreyscaleLevel>();
        var previous = anchors.First();
        levels.Add(new(previous.Key, previous.Value));
        foreach (var next in anchors.Skip(1))
        {
            int segments = (int)Math.Ceiling(next.Key - previous.Key);
            for (int i = 1; i < segments; i++)
            {
                double part = (double)i / segments;
                levels.Add(new(previous.Key + part * (next.Key - previous.Key),
                    previous.Value + part * (next.Value - previous.Value)));
            }
            levels.Add(new(next.Key, next.Value));
            previous = next;
        }
        return levels;
    }

    /// <summary>Rebuilds the greyscale targets and overlays any readings taken so far.</summary>
    private void UpdateCharts()
    {
        var signal = _greys.Count > 0 ? _runSignal : Signal;
        var autoCalTarget = AutoCalGreyChartTarget(signal);
        var target = autoCalTarget ?? GreyOptions(AnalysisTarget(signal));
        var report = GreyscaleAnalysis.Analyze(_greys, target, ChartLevels(signal));
        _greyReport = report.Points.Count > 0 ? report : null;
        UpdateTwoPointResults(_greyReport);
        var current = report;
        if (_previousGreyPlot is not null)
            report = report with { Points = SeriesPlot.Greys(_previousGreyPlot.Points, current.Points) };
        var greySplit = GreySeparateLuminance && GreyRefIncludesGamma;
        _greyHover = GreyHoverDetails(report, greySplit);
        GreyDeltaELabel = greySplit ? report.DeltaELabel.Replace(")", " + luminance split)") : report.DeltaELabel;
        var pq = target.IsPq;
        HasCharts = current.Points.Count > 1;
        SecondChartLabel = autoCalTarget is not null && signal != SignalMode.Sdr ? "Gamma (calibration mode)"
            : signal == SignalMode.Hlg ? "Gamma (HLG-equivalent)" : signal != SignalMode.Sdr ? "Gamma (PQ-equivalent)" : "Gamma";
        GammaIsExponent = true;

        static IReadOnlyList<Point> Line(GreyscaleReport report, Func<GreyscalePoint, double?> value) =>
            report.Points.Where(p => value(p) is not null).Select(p => new Point(p.StimulusPercent, value(p)!.Value)).ToList();

        var luminanceTarget = report.TargetCurve.Select(p => new Point(p.Stimulus, p.Luminance)).ToList();
        var luminanceMeasured = Line(report, p => p.Measured.Y);
        var zeroLuminanceSteps = luminanceMeasured.Where(p => p.Y == 0).Select(p => p.X).ToArray();
        bool blackMatchesTarget = report.Points.Any(p =>
            p.StimulusPercent == 0 && p.Measured.Y == 0 && p.TargetLuminance == 0);
        var unalignedZeroSteps = blackMatchesTarget
            ? zeroLuminanceSteps.Where(step => step != 0).ToArray()
            : zeroLuminanceSteps;

        // At matching black, extend the plotted lines to the target only. The analysis
        // still has no RGB ratio or gamma measurement at zero light.
        static IReadOnlyList<Point> WithBlackTarget(IReadOnlyList<Point> points, double? reference) =>
            reference is { } y ? [new Point(0, y), .. points] : points;
        var peak = Math.Max(luminanceTarget.Max(p => p.Y), luminanceMeasured.Select(p => p.Y).DefaultIfEmpty(0).Max());
        var top = NiceCeiling(Math.Max(1, peak));
        // Every grey step of the series is laid out from the start, so the charts do not reflow
        // as each reading lands; steps not measured yet are empty.
        var steps = report.Points.Select(p => p.StimulusPercent)
            .Concat(Thumbs.Where(t => t.Step.Kind == SeriesStepKind.Greyscale && t.Step.StimulusPercent is not null).Select(t => t.Step.StimulusPercent!.Value))
            .Distinct().OrderBy(v => v).ToList();
        var xMax = Math.Max(100, steps.DefaultIfEmpty(100).Max());
        var patchSlots = steps.ToArray();
        LuminanceChart = new ChartData
        {
            HoverNotes = _greyHover,
            ZeroLuminanceSteps = zeroLuminanceSteps,
            YMax = top,
            YStep = top / 5,
            XMax = xMax,
            XTicks = steps,
            InteractionSteps = steps,
            Lines =
            [
                new ChartLine(autoCalTarget is null ? TargetLabel(target) : AutoCalTargetLabel(autoCalTarget.Eotf),
                    ChartTheme.Target, luminanceTarget, Dashed: true, Markers: false),
                new ChartLine("Measured", ChartTheme.Measured, luminanceMeasured),
            ],
        };
        // Centred on 100 percent, at least 5 either side, wide enough for every step but black.
        var balances = report.Points
            .Where(p => p.StimulusPercent > 0)
            .SelectMany(p => new[] { p.Red, p.Green, p.Blue })
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToList();
        var halfRange = GreyscaleAnalysis.BalanceHalfRange(balances.Select(v => Math.Abs(v - 100)).DefaultIfEmpty().Max());
        var noise = BalanceNoise(report);
        if (noise.Bars is { Count: > 0 } bars)
        {
            var extent = bars.Max(b => Math.Max(b.HalfR, Math.Max(b.HalfG, b.HalfB)));
            halfRange = Math.Max(halfRange, Math.Min(GreyscaleAnalysis.BalanceHalfRange(extent * 1.1), halfRange * 2));
        }
        UpdateMeterNoiseStatus();
        BalanceChart = new ChartData
        {
            ErrorBars = noise.Bars,
            HoverNotes = _greyHover,
            ZeroLuminanceSteps = unalignedZeroSteps,
            HasBlackTargetEndpoint = blackMatchesTarget,
            ErrorBarLegend = noise.Legend,
            YMin = 100 - halfRange,
            YMax = 100 + halfRange,
            YStep = halfRange <= 5 ? 2.5 : halfRange / 2,
            YFormat = halfRange <= 5 ? "0.0" : "0",
            XMax = xMax,
            PatchSlots = patchSlots,
            Reference = 100,
            Lines =
            [
                new ChartLine("Red", ChartTheme.Red, WithBlackTarget(Line(report, p => p.StimulusPercent > 0 ? p.Red : null), blackMatchesTarget ? 100 : null), Tag: "R"),
                new ChartLine("Green", ChartTheme.Green, WithBlackTarget(Line(report, p => p.StimulusPercent > 0 ? p.Green : null), blackMatchesTarget ? 100 : null), Tag: "G"),
                new ChartLine("Blue", ChartTheme.Blue, WithBlackTarget(Line(report, p => p.StimulusPercent > 0 ? p.Blue : null), blackMatchesTarget ? 100 : null), Tag: "B"),
            ],
        };
        {
            // Gamma as the log-ratio exponent against the measured white, in HDR the PQ- or
            // HLG-equivalent; the dashed line is the same exponent of the target curve per step.
            // Measured steps at the panel clip are hidden unless Show above peak is on, and never averaged.
            var clip = report.ClipOnsetPercent;
            HasPanelClip = clip is not null;
            bool Hidden(double stimulus) => !ShowAbovePeak && clip is { } c && stimulus >= c && stimulus < 100;
            var measuredLine = Line(report, p => Hidden(p.StimulusPercent) ? null : p.Gamma);
            var targetLine = report.TargetCurve.Where(p => p.Gamma is not null)
                .Select(p => new Point(p.Stimulus, p.Gamma!.Value)).ToList();
            double? blackGammaTarget = blackMatchesTarget && targetLine.Count > 0 ? targetLine[0].Y : null;
            var channelGamma = ChannelGammaLines(report)
                .Select(l => l with { Points = l.Points.Where(q => !Hidden(q.X)).ToList() }).ToList();
            var measured = measuredLine.Select(q => q.Y).ToList();
            var targets = targetLine.Select(q => q.Y).ToList();
            // Keep a stray channel near black from stretching the axis beyond a readable range.
            var all = measured.Concat(targets).Concat(channelGamma.SelectMany(l => l.Points).Select(q => q.Y).Where(y => y > 1 && y < 4)).ToList();
            double gLow, gHigh;
            if (pq || signal != SignalMode.Sdr)
            {
                // HDR gamma spans far more than SDR (0.3 to 4 and beyond): fit the axis to the data.
                gLow = Math.Max(0, Math.Floor((all.DefaultIfEmpty(0.8).Min() - 0.2) * 10) / 10);
                gHigh = Math.Ceiling((all.DefaultIfEmpty(3.2).Max() + 0.2) * 10) / 10;
                if (gHigh - gLow < 0.8) gHigh = gLow + 0.8;
            }
            else
            {
                var center = targets.Count > 0 ? targets.Average() : report.TargetGamma;
                var half = 0.3;
                foreach (var v in all) half = Math.Max(half, Math.Abs(v - center) + 0.08);
                half = Math.Ceiling(half * 20) / 20;
                gLow = Math.Max(0, center - half);
                gHigh = center + half;
            }
            // Round grid lines: a step of 0.05, 0.1, 0.2, 0.25, 0.5 or 1 giving about four divisions.
            var gStep = new[] { 0.05, 0.1, 0.2, 0.25, 0.5, 1, 2 }.FirstOrDefault(v => v >= (gHigh - gLow) / 5, 2);
            gLow = Math.Max(0, Math.Floor(gLow / gStep + 1e-9) * gStep);
            gHigh = Math.Ceiling(gHigh / gStep - 1e-9) * gStep;
            var constantTarget = targets.Count > 0 && targets.Max() - targets.Min() < 1e-6;
            var annotation = report.AverageGamma is { } avgGamma ? FormattableString.Invariant($"Average {avgGamma:0.00}") : "";
            if (annotation.Length > 0 && constantTarget) annotation += FormattableString.Invariant($"   Target {targets[0]:0.00}");
            if (annotation.Length > 0 && clip is { } onset)
                annotation += FormattableString.Invariant($"   (panel clip from {onset:0.#}% {(ShowAbovePeak ? "shown, not averaged" : "excluded")})");
            GammaChart = new ChartData
            {
                HoverNotes = _greyHover,
                ZeroLuminanceSteps = blackGammaTarget is not null ? unalignedZeroSteps : zeroLuminanceSteps,
                HasBlackTargetEndpoint = blackGammaTarget is not null,
                YMin = gLow,
                YMax = gHigh,
                YStep = gStep,
                YFormat = "0.00",
                XMax = xMax,
                PatchSlots = patchSlots,
                Annotation = annotation,
                Lines =
                [
                    new ChartLine("Target", ChartTheme.Target, WithBlackTarget(targetLine, blackGammaTarget), Dashed: true, Markers: false),
                    new ChartLine("Gamma", ChartTheme.Gamma, WithBlackTarget(measuredLine, blackGammaTarget)),
                    .. channelGamma.Select(line => line with { Points = WithBlackTarget(line.Points, blackGammaTarget) }),
                ],
            };
        }
        var whitePoint = report.Points.LastOrDefault(p => p.StimulusPercent >= 100) ?? report.Points.LastOrDefault();
        var whiteText = "";
        if (whitePoint is not null && whitePoint.Measured.Y > 0)
        {
            var wc = whitePoint.Measured.ToChromaticity();
            var tw = TargetWhitePoint;
            var dxy = Math.Sqrt(Math.Pow(wc.X - tw.X, 2) + Math.Pow(wc.Y - tw.Y, 2));
            whiteText = (whitePoint.Cct is { } cct ? FormattableString.Invariant($"{cct:0}K   ") : "") + FormattableString.Invariant($"Δxy {dxy:0.0000}");
        }
        ErrorChart = new BarChartData
        {
            Bars = steps.Select(level => report.Points.FirstOrDefault(p => Math.Abs(p.StimulusPercent - level) < 1e-9) is { } p
                ? new ChartBar(p.StimulusPercent.ToString("0.#", CultureInfo.InvariantCulture),
                    p.DeltaE,
                    p.DeltaE is { } e ? ChartTheme.ErrorColor(e) : ChartTheme.Axis,
                    Base: greySplit ? p.DeltaEChroma : null,
                    BaseColor: greySplit && p.DeltaEChroma is { } ce ? ChartTheme.ErrorColor(ce) : null,
                    Detail: ErrorBarDetail(p))
                : new ChartBar(level.ToString("0.#", CultureInfo.InvariantCulture), null, ChartTheme.Axis)).ToList(),
            Guides = BarChartData.ErrorGuides,
            Annotation = whiteText,
            RightAnnotation = report.MinDeltaE is { } minimumError && report.AverageDeltaE is { } averageError && report.MaxDeltaE is { } maximumError
                ? FormattableString.Invariant($"Min: {minimumError:0.00}  Avg: {averageError:0.00}  Max: {maximumError:0.00}  excl. 0%")
                : "",
        };
        UpdateEotf(report, steps, xMax, zeroLuminanceSteps);
        report = current;
        GreyRows.Clear();
        foreach (var p in report.Points)
        {
            var c = p.Measured.Y > 0 ? p.Measured.ToChromaticity() : (Chromaticity?)null;
            GreyRows.Add(new GreyResultRow(p.StimulusPercent.ToString("0.#", CultureInfo.InvariantCulture),
                F(p.Measured.Y, p.Measured.Y < 1 ? "0.0000" : "0.000"), F(p.TargetLuminance, p.TargetLuminance < 1 ? "0.0000" : "0.000"),
                F(c?.X, "0.0000"), F(c?.Y, "0.0000"), F(p.Cct, "0"), p.AtClip ? "clip" : F(p.Gamma, "0.00"),
                F(p.Red, "0.0"), F(p.Green, "0.0"), F(p.Blue, "0.0"),
                // The 0% reading has its own bar and row and is excluded from the summary.
                F(p.DeltaE, "0.00"),
                p.DeltaE is { } de ? new SolidColorBrush(ChartTheme.ErrorColor(de)) : Brushes.Transparent, FormatResultXyz(p.Measured)));
        }

        if (report.Points.Count == 0)
        {
            SummaryText = "";
            return;
        }
        if (!HasCharts)
        {
            var point = report.Points[0];
            SummaryText = FormattableString.Invariant($"Measured {point.StimulusPercent:0.##}% at {point.Measured.Y:0.0000} cd/m².");
            return;
        }

        var parts = new List<string> { $"White {report.WhiteLuminance:F1} cd/m²", $"black {report.BlackLuminance:F4} cd/m²" };
        if (report.Contrast is { } contrast) parts.Add($"contrast {contrast:F0}:1");
        if (report.AverageGamma is { } gamma) parts.Add($"average gamma {gamma:F2}");
        if (report.AverageDeltaE is { } average && report.MaxDeltaE is { } max) parts.Add($"{report.DeltaEName} average {average:F2}, highest {max:F2}");
        SummaryText = string.Join(", ", parts) + ".";
        if (_previousGreyPlot is null) CaptureGreySnapshot(report, target, ChartLevels(signal));
    }

    private readonly LgService? _lg;

    /// <summary>
    /// With the TV's own pattern generator, reminds the user to play the picture mode clip for the
    /// signal and choose the picture mode (signal, HDR10 mastering peak); false cancels. Set by the main window.
    /// </summary>
    public Func<SignalMode, double?, Task<bool>>? ConfirmTvPictureModeAsync { get; set; }

    private async Task<bool> TvPictureModeReadyAsync() =>
        AutomationActive || ConfirmTvPictureModeAsync is not { } confirm || await confirm(Signal, IsHdr ? MasteringPeakNits : null);

    /// <summary>
    /// With the TV's own generator the TV keeps the mode of what it is playing, so a series in
    /// another signal mode would be measured in the wrong mode. Returns why, or null when it fits
    /// or cannot be told.
    /// </summary>
    private async Task<string?> TvModeProblemAsync()
    {
        if (_lg is null || !_lg.IsConnected || _generators.Current?.Info.Id != "lg-internal") return null;
        try
        {
            var status = await _lg.GetStatusAsync();
            var tv = status.Signal;
            var wanted = Signal switch
            {
                SignalMode.Hdr10 or SignalMode.Hlg => "hdr10",
                SignalMode.DolbyVision => "dv",
                _ => "sdr",
            };
            if (tv.Length == 0 || tv == wanted) return null;
            static string Name(string s) => s switch { "hdr10" => "HDR", "dv" => "Dolby Vision", _ => "SDR" };
            return $"The TV is in {Name(tv)} (picture mode {status.PictureMode}) but the series is {SelectedSignal?.Label}. "
                + $"Play {Name(wanted)} on the TV, or change the signal on this page.";
        }
        catch (Exception)
        {
            // A TV that does not answer is no reason to refuse the run.
            return null;
        }
    }

    private static string AutoCalTargetLabel(TargetGamma gamma) => gamma switch
    {
        TargetGamma.Gamma22 => "Target (Gamma 2.2)",
        TargetGamma.Srgb => "Target (sRGB)",
        _ => "Target (BT.1886)",
    };

    // The curve a run of this signal is judged by: the page's, or the signal's own when the page is set to another.
    private string EotfLabel(SignalMode signal) => signal == Signal ? SelectedEotf?.Label ?? "target" : signal switch
    {
        SignalMode.Hdr10 or SignalMode.DolbyVision => "ST 2084",
        SignalMode.Hlg => "HLG",
        _ => "BT.1886 (2.4)",
    };

    private string TargetLabel(GreyscaleTarget target)
    {
        var name = EotfLabel(target.Mode);
        if (target.Mode == SignalMode.DolbyVision) return target.DvMap == DvMapMode.Absolute ? "Target (ST 2084, absolute)" : "Target (gamma 2.2, relative)";
        if (target.IsPq) return target.RollOff ? $"Target ({name}, roll-off from {target.MasteringPeakNits:F0})" : $"Target ({name}, clipped)";
        return $"Target ({name})";
    }

    /// <summary>Rounds up to 1, 2, 2.5 or 5 times a power of ten, so axis steps are round numbers.</summary>
    private static double NiceCeiling(double value)
    {
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var factor in new[] { 1, 2, 2.5, 5, 10 })
        {
            if (value <= factor * magnitude) return factor * magnitude;
        }
        return 10 * magnitude;
    }

    public bool IsDisconnected => !IsConnected;

    /// <summary>The last search found no instrument: the page offers the simulated meter.</summary>
    [ObservableProperty]
    public partial bool NoMeterFound { get; set; }

    /// <summary>Picks the simulated meter and connects to it, for trying the app without hardware.</summary>
    [RelayCommand(CanExecute = nameof(CanDetect))]
    private async Task UseSimulatedMeterAsync()
    {
        if (Meters.FirstOrDefault(m => m.IsSimulated) is not { } simulated) return;
        if (IsConnected) await DisconnectCommand.ExecuteAsync(null);
        SelectedMeter = simulated;
        await ConnectCommand.ExecuteAsync(null);
        NoMeterFound = false;
    }

    private bool CanDetect() => !IsBusy;

    /// <summary>Looks for instruments connected to this computer.</summary>
    [RelayCommand(CanExecute = nameof(CanDetect))]
    private async Task DetectAsync()
    {
        ErrorText = "";
        IsBusy = true;
        MeterStatus = IsConnected ? MeterStatus : "Looking for meters…";
        try
        {
            var previous = SelectedMeter;
            var (choices, problem) = await _meters.DetectAsync();
            var instruments = choices.Where(choice => !choice.IsSimulated).ToList();
            var selected = Tpgc.Meters.MeterSelection.After(instruments.Select(choice => choice.Instrument!).ToList(), previous?.Instrument, IsConnected);
            Meters.Clear();
            foreach (var choice in choices) Meters.Add(choice);
            SelectedMeter = selected switch
            {
                null => null,
                Tpgc.Meters.MeterSelection.Simulated => choices.FirstOrDefault(choice => choice.IsSimulated),
                { } place => instruments[place],
            };
            if (!IsConnected)
            {
                var found = choices.Count(c => !c.IsSimulated);
                NoMeterFound = found == 0;
                MeterStatus = found switch
                {
                    0 => problem is null ? "No meter found." : "Meter scan failed.",
                    1 => "1 meter found.",
                    _ => $"{found} meters found.",
                };
            }
            if (problem is not null) ErrorText = problem;
        }
        catch (Exception error)
        {
            StartupLog.Failure("Meter scan failed", error);
            if (!IsConnected) MeterStatus = "Meter scan failed.";
            ErrorText = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanConnect() => !IsBusy && !IsConnected && SelectedMeter is not null;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (SelectedMeter is not { } choice) return;
        await OpenMeterAsync(choice, reopening: false);
    }

    /// <summary>The Measurement Options a meter session was started with: a change to any restarts it.</summary>
    private sealed record MeterSessionOptions(double? RefreshHz, string Observer, bool DisableAio);

    private MeterSessionOptions? _meterSessionOptions;
    private bool _meterReopenPending;

    /// <summary>
    /// The refresh rate handed to the meter: Match Display (the default) uses the running PGenerator's
    /// active mode and falls back to the meter's own detection when that is not known.
    /// </summary>
    private async Task<MeterSessionOptions> WantedMeterSessionOptionsAsync()
    {
        double? displayHz = null;
        if (string.IsNullOrWhiteSpace(_settings.MeterRefreshRate) && _generators.Current is Tpgc.Generators.PGenerator.PGeneratorRemoteGenerator { IsConnected: true } device)
        {
            try
            {
                displayHz = await device.GetActiveRefreshAsync();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Not known: the meter detects the rate itself.
            }
        }
        return new MeterSessionOptions(MeterRefreshSetting.Resolve(_settings.MeterRefreshRate, displayHz), _settings.MeterObserver, _settings.MeterDisableAio);
    }

    /// <summary>
    /// Restarts the connected meter when the refresh rate, observer or AIO option it was started with has
    /// changed (the refresh can change with the PGenerator's mode under Match Display). Never during a
    /// measurement: then it waits until the page is idle.
    /// </summary>
    public async Task ReopenMeterIfOptionsChangedAsync()
    {
        if (!IsConnected || _meters.CurrentChoice is null || _meterSessionOptions is null) return;
        if (IsBusy || MeasurementActivity.Shared.IsMeasuring)
        {
            _meterReopenPending = true;
            return;
        }
        _meterReopenPending = false;
        var wanted = await WantedMeterSessionOptionsAsync();
        if (wanted == _meterSessionOptions) return;
        // A run may have started while the rate was read.
        if (IsBusy || MeasurementActivity.Shared.IsMeasuring)
        {
            _meterReopenPending = true;
            return;
        }
        if (_meters.CurrentChoice is { } choice && IsConnected) await OpenMeterAsync(choice, reopening: true);
    }

    private async Task OpenMeterAsync(MeterChoice choice, bool reopening)
    {
        ErrorText = "";
        IsBusy = true;
        MeterStatus = reopening ? "Restarting the meter with the new Measurement Options…" : "Connecting…";
        try
        {
            var typeKey = SelectedDisplayType?.Key ?? DefaultDisplayType;
            var profile = SelectedCorrection?.Key ?? "";
            var options = await WantedMeterSessionOptionsAsync();
            var selection = CorrectionCatalog.Shared.Library.Select(typeKey, profile, choice.Instrument?.Kind, choice.Instrument?.UsbId, options.Observer, options.RefreshHz);
            var correction = selection.CorrectionFile;
            await _meters.OpenAsync(choice, selection.ToMeterSettings(), disableAio: options.DisableAio);
            _meterSessionOptions = options;
            _openedCorrection = (typeKey, profile);
            _settings.MeterDisplayType = typeKey;
            _settings.MeterCorrection = profile.Length > 0 ? profile : null;
            try
            {
                _store?.Save(_settings);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                ErrorText = $"The settings could not be saved: {error.Message}";
            }
            IsConnected = true;
            StartupLog.Write($"meter connected: {(choice.IsSimulated ? "simulated" : choice.Label)} display type={typeKey}");
            MeterCanCalibrate = _meters.CanCalibrate;
            if (correction is not null) MeterStatus = $"Connected: {choice.Label}, correction {System.IO.Path.GetFileNameWithoutExtension(correction)}";
            else MeterStatus = $"Connected: {choice.Label}";
            if (reopening) Toasts.Show("The meter restarted with the new Measurement Options.");

        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            StartupLog.Write($"meter not connected: {(choice.IsSimulated ? "simulated" : choice.Label)}: {error.GetType().Name}: {error.Message.ReplaceLineEndings(" ")}");
            MeterStatus = "Not connected";
            // A failed restart leaves no meter open.
            if (reopening) IsConnected = _meters.Current is not null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUseMeter() => IsConnected && !IsBusy;

    /// <summary>True when the connected meter has a calibration of its own (white tile or covered sensor).</summary>
    [ObservableProperty]
    public partial bool MeterCanCalibrate { get; set; }

    /// <summary>Runs the meter's own calibration; the meter setup strip asks for each step.</summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task CalibrateMeterAsync()
    {
        ErrorText = "";
        IsBusy = true;
        ProgressText = "Calibrating the meter…";
        try
        {
            await _meters.CalibrateAsync();
            ProgressText = "Meter calibrated.";
        }
        catch (OperationCanceledException)
        {
            ProgressText = "Meter calibration cancelled.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            ProgressText = "";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task DisconnectAsync()
    {
        await _meters.CloseAsync();
        IsConnected = false;
        MeterCanCalibrate = false;
        MeterStatus = "Not connected";
    }

    /// <summary>
    /// Reads whatever is under the meter now. With one patch selected in the strip the reading is
    /// that patch's: it is shown if it is not up already, given the settle time when the screen
    /// has just changed, and merged into the charts as a series reading of that step. A grey or
    /// colour read before any white has been measured reads the white of the series first.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task ReadAsync()
    {
        if (!await TvPictureModeReadyAsync()) return;
        FollowLiveReading();
        ErrorText = "";
        IsBusy = true;
        ProgressText = "Reading…";
        var showForRead = false;
        PatchRequest? shownFor = null;
        var readings = Readings;
        var session = BeginManualSession();
        try
        {
            var step = _generators.Current is null ? null : SingleSelectedThumb()?.Step;
            showForRead = MeasurementPatchOnlyWhileRead && step is not null;
            if (step is not null && ManualRead.WhiteFirst(step, _thumbSeriesSteps, HaveWhiteReading()) is { } white)
            {
                ProgressText = $"No white has been measured yet: reading {white.Name} first…";
                shownFor = white.Patch;
                await ReadStepOnceAsync(white, showForRead, readings, session, CancellationToken.None);
                step = _thumbSeriesSteps.FirstOrDefault(s => s.Name == step.Name) ?? step;
                ProgressText = $"Reading {step.Name}…";
            }
            if (step is not null)
            {
                shownFor = step.Patch;
                await ReadStepOnceAsync(step, showForRead, readings, session, CancellationToken.None);
            }
            else
            {
                await SettleBeforeManualReadAsync(null, CancellationToken.None);
                var measurement = await _meters.ReadAsync();
                Show(measurement);
                var name = _generators.LastPatch?.Name ?? "Reading";
                session.AddUnassigned(name, _generators.LastPatch, measurement);
                readings.Insert(0, Row(name, measurement));
            }
            ProgressText = "";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            ProgressText = "";
        }
        finally
        {
            session.Save(this);
            if (showForRead && shownFor is not null) await ShowStabilizationAsync(shownFor);
            IsBusy = false;
        }
    }

    /// <summary>Measures grey from 0 to 100 percent in steps of 10 through the selected generator.</summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private Task MeasureGreyscaleAsync() => RunSeriesAsync(null, _settings.KeepSeriesChartData);

    // Previous readings are a drawing layer only. The runner, snapshots and tables always
    // work from this pass, including when the user stops part way through a series.
    private GreyscaleReport? _previousGreyPlot;
    private ColorInput[]? _previousColorPlot;

    private IReadOnlyList<ColorInput> ColorPlotInputs() => _previousColorPlot is null
        ? _colorReadings : SeriesPlot.Colours(_previousColorPlot, _colorReadings);

    /// <summary>Runs the chosen series, or only the named steps of it, merged into the readings already shown.</summary>
    private async Task RunSeriesAsync(IReadOnlyCollection<string>? only, bool keepPlot = false)
    {
        ErrorText = "";
        if (_generators.Current is null)
        {
            ErrorText = "Start a pattern generator in Devices, Pattern Generator first.";
            return;
        }
        if (_meters.Current is not { } meter) return;
        if (!await TvPictureModeReadyAsync()) return;
        if (await TvModeProblemAsync() is { } problem)
        {
            ErrorText = problem;
            return;
        }

        ClearAutoCalChartSeries();
        ResetLiveReading();
        IsBusy = true;
        IsRunningSeries = true;
        UpdateFocus();
        var readings = Readings;
        var (seriesOptions, seriesLabel) = CurrentSeries();
        MeasurementSeries series;
        try
        {
            seriesOptions = seriesOptions with { WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100), AplPercent = _settings.MeasurementAplPercent };
            series = SeriesBuilder.Build(seriesOptions);
        }
        catch (ArgumentException error)
        {
            ErrorText = error.Message;
            IsBusy = false;
            IsRunningSeries = false;
            return;
        }
        _run = new CancellationTokenSource();
        if (only is null) BeginPlot(IsColorTab, series.Signal);
        var key = CurrentSeriesKey();
        if (keepPlot && key == _runKey && _runSignal == series.Signal && SeriesPlot.Matches(series.Steps, _colorReadings))
        {
            if (IsColorTab) _previousColorPlot = _colorReadings.ToArray();
            else _previousGreyPlot = _greyReport;
        }
        _runKey = key;
        _runLabel = seriesLabel;
        _runMeasured = DateTime.Now;
        _runMeter = _meters.CurrentChoice?.Label ?? "";
        if (only is null)
        {
            ClearSavedPatches();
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
        }
        _savedColorSeries = null;
        _lastSeriesCompleted = false;
        _runSignal = series.Signal;
        _runDvAbsolute = DvAbsoluteOutput;
        series = series with { Title = seriesLabel };
        // Colour rows keep the order of the full series, whichever steps a run measures.
        var order = new Dictionary<string, int>();
        for (var i = 0; i < series.Steps.Count; i++) order.TryAdd(series.Steps[i].Name, i);
        if (only is not null) series = series with { Steps = SelectionSteps(series, only) };
        if (IsGreyscaleTab && _greys.Count == 0) UpdateCharts();
        if (IsColorTab)
        {
            if (_colorReadings.Count == 0) UpdateColorCharts();
            else UpdateColorCie(_colorReport);
        }
        ResetThumbStates();
        var progress = new Progress<SeriesProgress>(update =>
        {
            ProgressPercent = 100.0 * (update.Index + (update.Phase == SeriesPhase.StepDone ? 1 : 0)) / update.Count;
            ProgressText = update.Phase switch
            {
                SeriesPhase.StepDone => $"{update.Step.Name} measured ({update.Index + 1} of {update.Count})",
                SeriesPhase.Reading => $"Reading {update.Step.Name} ({update.Index + 1} of {update.Count})",
                SeriesPhase.Inserting => $"Showing pattern insertion before {update.Step.Name} ({update.Index + 1} of {update.Count})",
                SeriesPhase.Restarting => $"Restarting the meter for {update.Step.Name} ({update.Index + 1} of {update.Count})",
                _ => $"Showing {update.Step.Name} ({update.Index + 1} of {update.Count})",
            };
            // Keep the last measured patch visible while the generator advances.
            if (update.Phase == SeriesPhase.ShowingPatch && IsColorTab && LiveBar == null) LiveBar = update.Step.Name;
            if (update.Phase == SeriesPhase.Reading)
            {
                SetThumbState(update.Step.Name, ThumbState.Reading);
                LiveStimulus ??= update.Step.Kind == SeriesStepKind.Greyscale ? update.Step.StimulusPercent : null;
                LiveBar ??= LiveStimulus?.ToString("0.#", CultureInfo.InvariantCulture) ?? update.Step.Name;
            }
            else if (update.Phase == SeriesPhase.StepDone)
            {
                SetThumbState(update.Step.Name, ThumbState.Done);
                LiveStimulus = update.Step.Kind == SeriesStepKind.Greyscale ? update.Step.StimulusPercent : null;
                LiveBar = LiveStimulus?.ToString("0.#", CultureInfo.InvariantCulture) ?? update.Step.Name;
            }
            if (update.Reading is { } reading)
            {
                Show(reading.Measurement);
                // Grey levels are listed from dark to bright even though white is measured first.
                var key = reading.Step.Kind == SeriesStepKind.Greyscale && reading.Step.StimulusPercent is { } level
                    ? level
                    : 1000.0 + (order.TryGetValue(reading.Step.Name, out var position) ? position : update.Index);
                MergeReading(readings, reading.Step, reading.Measurement, key);
            }
        });
        try
        {
            using var cover = _generators.Cover.Begin(PatchCoverage.Cover, () =>
            {
                if (_fullSeriesRunning) WizardStop();
                else StopRun();
            });
            var runner = new SeriesRunner(_generators.Selected, meter);
            var runOptions = RunOptions(series.Signal != SignalMode.Sdr);
            if (UsesPqChecker(seriesOptions) && TargetWhiteFollowsMeasured)
                runOptions = runOptions with { ResolveWhite = y => CheckerGreys(seriesOptions, y) };
            var result = await Task.Run(() => runner.RunAsync(series, runOptions, progress, _run.Token));
            // Progress reports are queued to this thread; let them arrive before the summary replaces them.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            _lastSeriesCompleted = result.Completed;
            if (result.Error is not null) ErrorText = result.Error;
            if (result.Readings.Count > 0 && _sessions is not null) SaveRun(result, only is not null, order.Count);
            if (result.Completed && _settings.SeriesBeep) Beep();
            GenerateReportCommand.NotifyCanExecuteChanged();
            ProgressText = result.Completed
                ? $"Done: {result.Readings.Count} patches in {result.Duration.TotalSeconds:F0} s."
                : result.Cancelled ? $"Stopped after {result.Readings.Count} of {series.Steps.Count} patches." : "Stopped.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            _run.Dispose();
            _run = null;
            LiveStimulus = null;
            LiveBar = null;
            var redrawGrey = _previousGreyPlot is not null;
            var redrawColor = _previousColorPlot is not null;
            _previousGreyPlot = null;
            _previousColorPlot = null;
            IsRunningSeries = false;
            IsBusy = false;
            if (redrawGrey) UpdateCharts();
            if (redrawColor) UpdateColorCharts();
        }
    }

    private bool CanStopRun() => IsRunningSeries && !IsStopping;

    /// <summary>Asks the run to stop. A meter cannot drop a reading half way, so the strip under the buttons waits for it.</summary>
    [RelayCommand(CanExecute = nameof(CanStopRun))]
    private void StopRun()
    {
        if (_run is null) return;
        IsStopping = true;
        _run.Cancel();
    }

    /// <summary>How a series is shown and read, from the Measurement Options.</summary>
    private SeriesRunOptions RunOptions(bool hdr) => MeasurementRunOptions.From(_settings, hdr, _meters.CurrentSettings?.CorrectionFile);

    private static void Beep()
    {
        try
        {
            if (OperatingSystem.IsWindows()) Console.Beep(880, 250);
        }
        catch (Exception)
        {
            // No sound device; the status line still says the run is done.
        }
    }

    private void Show(Measurement measurement)
    {
        var row = Row("", measurement);
        _lastXyz = new CieXyz(measurement.X, measurement.Y, measurement.Z);
        LastLuminance = $"{row.Luminance} cd/m²";
        LastChromaticity = row.X.Length > 0 ? $"x {row.X}   y {row.Y}" : "";
        LastCct = row.Cct.Length > 0 ? $"{row.Cct} K" : "";
        LastXyz = row.Xyz;
        ShowLive("", _lastXyz.Value);
        RecordNoise(_lastXyz.Value);
        if (NoiseSource == MeterNoiseSource.Measured && HasCharts) UpdateCharts();
    }

    internal static ReadingRow Row(string name, Measurement measurement)
    {
        var xyz = new CieXyz(measurement.X, measurement.Y, measurement.Z);
        var sum = measurement.X + measurement.Y + measurement.Z;
        var x = sum > 0 ? measurement.X / sum : 0;
        var y = sum > 0 ? measurement.Y / sum : 0;
        var cct = sum > 0 ? ColorTemperature.McCamy(x, y) : null;
        var luminance = measurement.Y >= 10 ? measurement.Y.ToString("F2") : measurement.Y.ToString("F4");
        return new ReadingRow(
            name,
            luminance,
            sum > 0 ? x.ToString("F4") : "",
            sum > 0 ? y.ToString("F4") : "",
            cct is { } kelvin && kelvin is > 1000 and < 25000 ? kelvin.ToString("F0") : "",
            FormatResultXyz(xyz));
    }

    private static string FormatResultXyz(CieXyz xyz) => $"X {xyz.X:F3}   Y {xyz.Y:F3}   Z {xyz.Z:F3}";
}
