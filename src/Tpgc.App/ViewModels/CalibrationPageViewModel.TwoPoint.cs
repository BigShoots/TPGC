using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;

namespace Tpgc.App.ViewModels;

// The two-point greyscale result footer: the low and high patch each as RGB balance bars plus a
// ΔE bar, with a ΔE formula of its own (PGenerator+ meterTwoPointDeltaEForm).
public partial class CalibrationPageViewModel
{
    [ObservableProperty]
    public partial KeyChoice? SelectedTwoPointFormula { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DeltaBar>? TwoPointLowBars { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<DeltaBar>? TwoPointHighBars { get; set; }

    [ObservableProperty]
    public partial string TwoPointLowTitle { get; set; } = "Low";

    [ObservableProperty]
    public partial string TwoPointHighTitle { get; set; } = "High";

    partial void OnSelectedTwoPointFormulaChanged(KeyChoice? value)
    {
        if (value is null) return;
        _settings.TwoPointDeltaE = value.Key;
        if (!_loadingAnalysis) SaveSettingsQuietly();
        UpdateTwoPointResults(_greyReport);
    }

    private void LoadTwoPointFormula() =>
        SelectedTwoPointFormula = GreyFormulaChoices.FirstOrDefault(c => c.Key == _settings.TwoPointDeltaE) ?? GreyFormulaChoices[0];

    /// <summary>Rebuilds the low and high result bars from the greyscale report.</summary>
    private void UpdateTwoPointResults(GreyscaleReport? report)
    {
        var low = TwoPointLow;
        var high = TwoPointHigh;
        TwoPointLowTitle = $"Low {Pct(low)}";
        TwoPointHighTitle = $"High {Pct(high)}";
        if (report is null || report.Points.Count == 0)
        {
            TwoPointLowBars = Empty();
            TwoPointHighBars = Empty();
            return;
        }
        var formula = DeltaEFormulas.Parse(SelectedTwoPointFormula?.Key, DeltaEFormula.Itp);
        // The chart report uses the analysis ΔE; the footer may ask for another formula.
        var source = report;
        if (formula != report.Target.Formula && _greys.Count > 0)
        {
            try
            {
                source = GreyscaleAnalysis.Analyze(_greys, report.Target with { Formula = formula });
            }
            catch (ArgumentException)
            {
                source = report;
            }
        }
        TwoPointLowBars = Bars(source.Points.FirstOrDefault(p => Math.Abs(p.StimulusPercent - low) < 0.05));
        TwoPointHighBars = Bars(source.Points.FirstOrDefault(p => Math.Abs(p.StimulusPercent - high) < 0.05));

        static IReadOnlyList<DeltaBar> Empty()
        {
            var bars = BalanceBars.Rgb(null, null, null).ToList();
            bars.Add(new DeltaBar("ΔE", null, ChartTheme.Muted, "--"));
            return bars;
        }

        static IReadOnlyList<DeltaBar> Bars(GreyscalePoint? p)
        {
            if (p is null) return Empty();
            var bars = BalanceBars.Rgb(p.Red, p.Green, p.Blue).ToList();
            bars.Add(p.DeltaE is { } e
                ? new DeltaBar("ΔE", e, ChartTheme.ErrorColor(e), e.ToString("0.00", CultureInfo.InvariantCulture))
                : new DeltaBar("ΔE", null, ChartTheme.Muted, "--"));
            return bars;
        }

        static string Pct(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + " %";
    }
}
