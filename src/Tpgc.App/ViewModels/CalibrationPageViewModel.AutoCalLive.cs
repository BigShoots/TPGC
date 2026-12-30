using System;
using System.Globalization;
using System.Linq;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Calibration.Greyscale;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.ViewModels;

public partial class CalibrationPageViewModel
{
    private MeasurementSeries? _wizardChartSeries;
    private SessionRunBuffer? _autoCalSession;

    private void SaveAutoCalSession()
    {
        var session = _autoCalSession;
        _autoCalSession = null;
        session?.Save(this, merge: false);
    }

    private void BeginAutoCalCharts(MeasurementSeries series, bool color)
    {
        SaveAutoCalSession();
        BeginPlot(color, series.Signal);
        _wizardChartSeries = series;
        _autoCalSession = new SessionRunBuffer(new SessionRecord
        {
            Title = series.Title,
            IsAutoCal = true,
            DvAbsolute = series.Signal == SignalMode.DolbyVision ? false : null,
            Type = color ? "colors" : "greyscale",
            Signal = series.Signal,
            Started = DateTimeOffset.Now,
            Generator = _generators.Current?.Info.DisplayName ?? "",
            Meter = _meters.CurrentChoice?.Label ?? "",
        });
        _runSignal = series.Signal;
        // Calibration runs in the Relative map mode.
        _runDvAbsolute = false;
        _runKey = $"{SignalKey(series.Signal)}-autocal-{(color ? "color" : "grey")}";
        _runLabel = series.Title;
        _runMeasured = DateTime.Now;
        _runMeter = _meters.CurrentChoice?.Label ?? "";
        ReadingRows(color).Clear();
        ResetLiveReading();
        LiveStimulus = null;
        LiveBar = null;
        if (color)
        {
            _savedColorPatches = null;
            _colorReadings.Clear();
            _colorReport = null;
            _savedColorSeries = null;
            ColorRows.Clear();
            ColorAverageRows.Clear();
        }
        else
        {
            _savedGreyPatches = null;
            _greys.Clear();
            // Steps of the greyscale before this one that the ladder does not have, such as 100% in SDR.
            _colorReadings.Clear();
            GreyRows.Clear();
        }
        if (SeriesTab == (color ? 1 : 0)) RebuildThumbs();
        else SeriesTab = color ? 1 : 0;
        // The run before this one must not stay on screen until the first reading lands.
        if (color) UpdateColorCharts();
        else UpdateCharts();
    }

    /// <summary>Takes the previous readings off the charts. Their runs and report sections stay saved.</summary>
    private void EmptyCharts()
    {
        ClearSavedPatches();
        ClearReadingRows();
        ResetLiveReading();
        _greys.Clear();
        _colorReadings.Clear();
        GreyRows.Clear();
        ColorRows.Clear();
        ColorAverageRows.Clear();
        _savedColorSeries = null;
        _greyReport = null;
        _colorReport = null;
        HasCharts = HasColors = false;
        SummaryText = "";
        UpdateCharts();
        UpdateColorCharts();
    }

    private void ClearAutoCalChartSeries()
    {
        SaveAutoCalSession();
        if (_wizardChartSeries is null) return;
        _wizardChartSeries = null;
        RebuildThumbs();
    }

    private void BeginAutoCalGreyscale(LgGreyscaleOptions options)
    {
        var order = LgGreyscaleLadder.Order(options, LgGreyscaleLadder.Anchors(options));
        var steps = order.Prepend(LgGreyscaleLadder.Black(options)).DistinctBy(s => s.Ire)
            .Select(s => AutoCalGreyStep(s, options)).ToList();
        BeginAutoCalCharts(new MeasurementSeries { Type = "greyscale", Signal = Signal, Title = $"{SignalName(Signal)} Auto Cal greyscale", Steps = steps }, false);
    }

    private SeriesStep AutoCalGreyStep(LgGreyscaleStep step, LgGreyscaleOptions options)
    {
        var name = FormattableString.Invariant($"{step.Ire:0.##}%");
        return new SeriesStep
        {
            Name = name,
            Kind = SeriesStepKind.Greyscale,
            StimulusPercent = step.Ire,
            SignalPercent = step.TargetStimulus * 100 / LgGreyscaleLadder.SignalPeak(options),
            Patch = GreyPatch(step, options) with { Name = name },
            IsWhiteReference = step.IsPeak,
            IsBlackReference = step.IsBlack,
        };
    }

    private GreyscaleTarget? AutoCalGreyChartTarget(SignalMode signal)
    {
        if (_wizardChartSeries?.Type != "greyscale" || _wizardOptions is not { } options) return null;
        var gamma = options.TargetGamma switch
        {
            "2.2" => TargetGamma.Gamma22,
            "srgb" => TargetGamma.Srgb,
            _ => TargetGamma.Bt1886,
        };
        var peakPercent = LgGreyscaleLadder.SignalPeak(options);
        var peak = _greys.LastOrDefault(p => p.StimulusPercent == peakPercent).Measured.Y;
        return GreyscaleTarget.ForEotf(signal, gamma, TargetSpace, new Chromaticity(options.WhiteX, options.WhiteY),
            options.TargetWhiteLuminance ?? (peak > 0 ? peak : options.FallbackWhiteLuminance),
            options.IsHdr ? 0 : options.TargetBlackLuminance ?? 0) with
        {
            Formula = DeltaEFormula.Itp,
            Reference = DeltaEFormulas.ParseGreyReference(SelectedGreyReference?.Key),
        };
    }

    private void PlotAutoCalGrey(LgGreyscaleStep level, CieXyz xyz)
    {
        if (_wizardOptions is not { } options) return;
        var step = AutoCalGreyStep(level, options);
        SetThumbState(step.Name, ThumbState.Done);
        LiveStimulus = step.StimulusPercent;
        LiveBar = level.Ire.ToString("0.#", CultureInfo.InvariantCulture);
        var measurement = new Measurement(xyz.X, xyz.Y, xyz.Z);
        _autoCalSession?.Add(step, measurement);
        MergeReading(ReadingRows(false), step, measurement, level.Ire);
    }

    private void OnAutoCalProfileProgress(MeasurementSeries series, SeriesProgress? update)
    {
        if (update is null)
        {
            // Profiling measures the LG calibration pipeline, which uses a relative 2.2 curve in HDR.
            var target = CalibrationTargetContext.Create(new CalibrationTargetRequest
            {
                Caller = TargetCaller.Chart,
                Mode = series.Signal,
                Gamma = series.Signal == SignalMode.Sdr ? Eotf : TargetGamma.Gamma22,
            });
            var gamut = series.Signal == SignalMode.Hdr10 ? RgbColorSpace.Bt2020 : TargetSpace;
            var steps = series.Steps.Select(step =>
            {
                var p = step.Patch;
                double Code(double channel) => LgPatternCommands.ToTenBit(channel, p.InputMax, p.Range) / 1023.0;
                var expected = target?.ExpectedXyz(new LinearRgb(Code(p.R), Code(p.G), Code(p.B)), gamut, 1);
                return step with
                {
                    Kind = step.IsWhiteReference || step.IsBlackReference ? SeriesStepKind.Reference : SeriesStepKind.ColorChecker,
                    TargetChromaticity = expected is { Sum: > 0 } xyz ? xyz.ToChromaticity() : null,
                    TargetRelativeLuminance = expected?.Y,
                    TargetLuminance = null,
                };
            }).ToList();
            BeginAutoCalCharts(series with { Steps = steps }, true);
            return;
        }

        if (_wizardChartSeries is not { } active || update.Index < 0 || update.Index >= active.Steps.Count) return;
        var step = active.Steps[update.Index];
        int current = Math.Max(1, update.Index + 1);
        double fraction = (update.Index + (update.Reading is null ? 0 : 1)) / (double)update.Count;
        WizardProgress = _wizardFull ? 55 + 20 * fraction : 100 * fraction;
        if (_wizardCts?.IsCancellationRequested != true)
            SetWizardStatus(update.Phase == SeriesPhase.Inserting
                ? $"Pattern insertion before {step.Name} ({current} of {update.Count})"
                : $"Measuring {step.Name} ({current} of {update.Count})");
        if (update.Reading != null || LiveBar == null) LiveBar = step.Name;
        if (update.Reading is { } reading)
        {
            SetThumbState(step.Name, ThumbState.Done);
            _autoCalSession?.Add(step, reading.Measurement);
            MergeReading(ReadingRows(true), step, reading.Measurement, 1000 + update.Index);
        }
        else if (update.Phase == SeriesPhase.Reading) SetThumbState(step.Name, ThumbState.Reading);
    }
}
