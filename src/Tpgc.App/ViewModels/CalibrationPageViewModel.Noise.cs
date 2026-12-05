using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

// Meter noise on the RGB balance (the PGenerator+ "Meter noise" select): the connected meter's
// repeatability as whiskers around 100 on the balance chart, in the hover read-out and under the
// live bars. Auto uses the meter's model; Measured refines a step from repeat reads of it.
public partial class CalibrationPageViewModel
{
    public IReadOnlyList<KeyChoice> MeterNoiseChoices { get; } =
        [new("Auto (meter model)", "auto"), new("Measured", "measured"), new("Off", "off")];

    [ObservableProperty]
    public partial KeyChoice? SelectedMeterNoise { get; set; }

    /// <summary>Beside the select: the model in use, or how many steps have a measured spread.</summary>
    [ObservableProperty]
    public partial string MeterNoiseStatus { get; set; } = "";

    [ObservableProperty]
    public partial string MeterNoiseStatusTip { get; set; } = "";

    public bool HasMeterNoiseStatus => MeterNoiseStatus.Length > 0;

    partial void OnMeterNoiseStatusChanged(string value) => OnPropertyChanged(nameof(HasMeterNoiseStatus));

    private readonly MeterNoiseHistory _noiseHistory = new();

    private MeterNoiseSource NoiseSource => SelectedMeterNoise?.Key switch
    {
        "measured" => MeterNoiseSource.Measured,
        "off" => MeterNoiseSource.Off,
        _ => MeterNoiseSource.Auto,
    };

    /// <summary>The model of the meter that takes the readings: the connected one, else the one picked.</summary>
    private MeterNoiseModel NoiseModel
    {
        get
        {
            var choice = _meters.CurrentChoice ?? SelectedMeter;
            if (choice is null) return MeterNoise.Models["generic"];
            var instrument = choice.Instrument;
            var type = instrument?.Kind switch
            {
                MeterKind.Colorimeter => "colorimeter",
                MeterKind.Spectrometer => "spectro",
                _ => null,
            };
            return MeterNoise.Model(instrument?.Model ?? choice.Label, instrument?.UsbId, type, choice.IsSimulated);
        }
    }

    private static string NoiseKey(double stimulus) => stimulus.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// What a repeat-read spread means: the view, the target and the meter with its correction.
    /// When any of them changes the bursts are dropped, so no spread mixes two of them.
    /// </summary>
    private string NoiseContext()
    {
        var t = GreyOptions(AnalysisTarget() with { Mode = _runSignal });
        return string.Join("|", t.BalanceFormula, t.Reference, t.Curve, t.Eotf, t.Gamma.ToString(CultureInfo.InvariantCulture),
            t.Gamut?.Key, t.WhitePoint?.ToString(), (_meters.CurrentChoice ?? SelectedMeter)?.Label,
            _settings.MeterDisplayType, _settings.MeterCorrection);
    }

    /// <summary>Adds a reading to the burst of the greyscale step whose patch is on screen.</summary>
    private void RecordNoise(CieXyz measured)
    {
        try
        {
            // Only while a generator is showing the patch: a stopped one leaves a stale last patch.
            if (_generators.Current is null || _generators.LastPatch is not { } patch) return;
            var step = Thumbs.Select(t => t.Step).FirstOrDefault(s => s.Kind == SeriesStepKind.Greyscale && s.StimulusPercent is not null && SamePatch(s.Patch, patch));
            if (step?.StimulusPercent is not { } stimulus) return;
            _noiseHistory.SyncContext(NoiseContext());
            _noiseHistory.Record(NoiseKey(stimulus), measured, DateTime.UtcNow);
        }
        catch (ArgumentException)
        {
            // No valid target to judge against: nothing to record.
        }
        UpdateMeterNoiseStatus();
    }

    private static bool SamePatch(PatchRequest a, PatchRequest b) =>
        Math.Abs(a.R - b.R) < 1e-6 && Math.Abs(a.G - b.G) < 1e-6 && Math.Abs(a.B - b.B) < 1e-6
        && a.InputMax == b.InputMax && a.WindowPercent == b.WindowPercent && a.Signal == b.Signal;

    /// <summary>The band of one greyscale point in the plotted units of the balance chart.</summary>
    private MeterNoiseBand? NoiseBand(GreyscaleReport report, GreyscalePoint point)
    {
        if (NoiseSource == MeterNoiseSource.Off || point.BalanceNoise is not { } basis) return null;
        var reads = _settings.LowLightEnabled
            ? MeterNoise.AveragedReads(basis.Y, Math.Clamp(_settings.LowLightSamples, 2, 5), _settings.LowLightTrigger)
            : 1;
        (double, double, double, int)? measured = null;
        if (NoiseSource == MeterNoiseSource.Measured)
            measured = _noiseHistory.Sigma(NoiseKey(point.StimulusPercent), s => GreyscaleAnalysis.SampleBalance(report, point.StimulusPercent, s));
        return MeterNoise.Band(NoiseSource, basis, NoiseModel, reads, measured);
    }

    /// <summary>The meter-noise line of the hover read-out and the live panel.</summary>
    private static string NoiseNote(MeterNoiseBand? band, double? r, double? g, double? b)
    {
        if (band is null) return "";
        var within = band.Within(r, g, b);
        var names = new List<string>();
        if (within.R) names.Add("R");
        if (within.G) names.Add("G");
        if (within.B) names.Add("B");
        return $"Meter noise ±{MeterNoise.Format(band.Max)} ({band.Note})" + (names.Count > 0 ? $": {string.Join(", ", names)} within noise" : "");
    }

    /// <summary>Error bars and hover notes for the balance chart.</summary>
    private (IReadOnlyList<ChartErrorBar>? Bars, IReadOnlyDictionary<double, string>? Notes, string Legend) BalanceNoise(GreyscaleReport report)
    {
        if (NoiseSource == MeterNoiseSource.Off) return (null, null, "");
        var bars = new List<ChartErrorBar>();
        var notes = new Dictionary<double, string>();
        bool anyMeasured = false, anyModel = false;
        foreach (var point in report.Points.Where(p => p.StimulusPercent > 0))
        {
            if (NoiseBand(report, point) is not { } band) continue;
            bars.Add(new ChartErrorBar(point.StimulusPercent, 100, band.R, band.G, band.B));
            notes[point.StimulusPercent] = NoiseNote(band, point.Red, point.Green, point.Blue);
            if (band.Measured) anyMeasured = true;
            else anyModel = true;
        }
        if (bars.Count == 0) return (null, null, "");
        var model = NoiseModel.Short;
        var source = anyMeasured ? anyModel ? $"measured + {model} model" : "measured" : $"{model} model";
        return (bars, notes, $"↕ meter noise, k={MeterNoise.K} ({source})");
    }

    private void UpdateMeterNoiseStatus()
    {
        var model = NoiseModel;
        var detail = $"σ = {model.A.ToString(CultureInfo.InvariantCulture)} cd/m² + {(model.B * 100).ToString("0.00", CultureInfo.InvariantCulture)}% of Y per reading";
        switch (NoiseSource)
        {
            case MeterNoiseSource.Auto:
                MeterNoiseStatus = $"{model.Short} model";
                MeterNoiseStatusTip = $"Noise from the {model.Label} model: {detail}, shown at k={MeterNoise.K} (about 95 %).";
                break;
            case MeterNoiseSource.Measured:
            {
                var n = 0;
                if (_greyReport is { } report)
                {
                    foreach (var key in _noiseHistory.Keys.ToList())
                    {
                        var point = report.Points.FirstOrDefault(p => NoiseKey(p.StimulusPercent) == key);
                        if (point is not null && _noiseHistory.Sigma(key, s => GreyscaleAnalysis.SampleBalance(report, point.StimulusPercent, s)) is not null) n++;
                    }
                }
                MeterNoiseStatus = n > 0 ? $"{n} {(n == 1 ? "step" : "steps")} measured" : $"{model.Short} model";
                MeterNoiseStatusTip = (n > 0 ? $"Measured repeatability is live for {n} step{(n == 1 ? "" : "s")}. " : "No step has enough repeat reads yet. ")
                    + $"A step is measured after {MeterNoiseHistory.MinBurst} or more consecutive reads of the same patch (the first is dropped as warm-up), "
                    + $"for example Continuous on a selected thumbnail; other steps use the {model.Label} model ({detail}), and a measured step is never shown below it.";
                break;
            }
            default:
                MeterNoiseStatus = "";
                MeterNoiseStatusTip = "";
                break;
        }
    }

    partial void OnSelectedMeterNoiseChanged(KeyChoice? value)
    {
        UpdateMeterNoiseStatus();
        AnalysisChanged();
    }
}
