using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;

namespace Tpgc.App.ViewModels;

// How the readings are scored: the analysis controls above the greyscale and colour charts of
// the PGenerator+ calibration workspace (Grey ref, Grey World, Grey ΔE, Color ΔE and
// Include luminance error). Changing one rescores what is on the charts; nothing is measured again.
public partial class CalibrationPageViewModel
{
    public IReadOnlyList<KeyChoice> GreyReferenceChoices { get; } =
    [
        new("Relative Y", DeltaEFormulas.Key(GreyReference.RelativeY)),
        new("Absolute Y w/gamma", DeltaEFormulas.Key(GreyReference.AbsoluteWithGamma)),
        new("Absolute Y w/o gamma", DeltaEFormulas.Key(GreyReference.AbsoluteWithoutGamma)),
    ];

    public IReadOnlyList<KeyChoice> GrayWorldChoices { get; } =
        [new("Off", "1"), new("Gray (0.15)", "0.15"), new("Near-black (0.05)", "0.05")];

    public IReadOnlyList<KeyChoice> BalanceFormulaChoices { get; } =
        [new("Absolute", "absolute"), new("Perceptual", "perceptual"), new("Chromaticity", "hcfr")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BalanceChartLabel), nameof(BalanceShortLabel))]
    public partial KeyChoice? SelectedBalanceFormula { get; set; }

    /// <summary>The heading of the RGB balance chart. It says so when dark greys are magnified, as the lines then look far worse than the ΔE.</summary>
    public string BalanceChartLabel => SelectedBalanceFormula?.Key switch
    {
        "perceptual" => "RGB balance (%), Perceptual: dark greys magnified up to 20x",
        "hcfr" => "RGB balance (%), Chromaticity",
        _ => "RGB balance (%), Absolute",
    };

    /// <summary>The same heading where the formula is already shown beside it.</summary>
    public string BalanceShortLabel => SelectedBalanceFormula?.Key == "perceptual" ? "RGB balance (%), dark greys magnified" : "RGB balance (%)";

    public IReadOnlyList<KeyChoice> GreyFormulaChoices { get; } =
        DeltaEFormulas.GreyscaleOrder.Select(f => new KeyChoice(DeltaEFormulas.Name(f), DeltaEFormulas.Key(f))).ToList();

    public IReadOnlyList<KeyChoice> ColorFormulaChoices { get; } =
        DeltaEFormulas.ColorOrder.Select(f => new KeyChoice(DeltaEFormulas.Name(f), DeltaEFormulas.Key(f))).ToList();

    [ObservableProperty]
    public partial KeyChoice? SelectedGreyReference { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedGrayWorld { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedGreyFormula { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedColorFormula { get; set; }

    [ObservableProperty]
    public partial bool ColorIncludeLuminance { get; set; }

    /// <summary>Split the greyscale ΔE bars into colour and luminance (Absolute Y w/gamma only).</summary>
    [ObservableProperty]
    public partial bool GreySeparateLuminance { get; set; }

    /// <summary>Split the colour ΔE bars into colour and luminance (with Include luminance only).</summary>
    [ObservableProperty]
    public partial bool ColorSeparateLuminance { get; set; }

    /// <summary>True when the greyscale reference counts the luminance error (Absolute Y w/gamma).</summary>
    public bool GreyRefIncludesGamma => SelectedGreyReference?.Key == "eotf";

    /// <summary>
    /// Counts the luminance error in the greyscale ΔE and RGB balance: the same choice as Grey ref,
    /// where only Absolute Y w/gamma has it. Auto Cal's charts follow it too; its solver does not.
    /// </summary>
    public bool GreyIncludeLuminance
    {
        get => GreyRefIncludesGamma;
        set
        {
            if (value == GreyRefIncludesGamma) return;
            var key = DeltaEFormulas.Key(value ? GreyReference.AbsoluteWithGamma : GreyReference.AbsoluteWithoutGamma);
            SelectedGreyReference = GreyReferenceChoices.First(c => c.Key == key);
        }
    }

    /// <summary>The colour ΔE holds a luminance part to split off.</summary>
    public bool ColorHasLuminanceError => ColorIncludeLuminance || IsAutoCalColorProfile;

    /// <summary>Auto Cal's own colour readings always include luminance, so there is nothing to choose then.</summary>
    public bool ColorLuminanceIsOptional => !IsAutoCalColorProfile;

    /// <summary>The greyscale error chart's title, for example "ΔE ITP (Absolute Y w/o gamma)".</summary>
    [ObservableProperty]
    public partial string GreyDeltaELabel { get; set; } = "Colour error";

    /// <summary>The colour error chart's title, for example "ΔE 2000 (Color Accuracy, Chroma Only)".</summary>
    [ObservableProperty]
    public partial string ColorDeltaELabel { get; set; } = "Colour error";

    private bool _loadingAnalysis;

    private void LoadAnalysis()
    {
        _loadingAnalysis = true;
        try
        {
            SelectedGreyReference = GreyReferenceChoices.FirstOrDefault(c => c.Key == _settings.GreyReference) ?? GreyReferenceChoices[2];
            var gw = _settings.GrayWorld.ToString(CultureInfo.InvariantCulture);
            SelectedGrayWorld = GrayWorldChoices.FirstOrDefault(c => c.Key == gw) ?? GrayWorldChoices[0];
            SelectedGreyFormula = GreyFormulaChoices.FirstOrDefault(c => c.Key == _settings.GreyDeltaE) ?? GreyFormulaChoices[0];
            SelectedColorFormula = ColorFormulaChoices.FirstOrDefault(c => c.Key == _settings.ColorDeltaE) ?? ColorFormulaChoices.First(c => c.Key == "de2000");
            ColorIncludeLuminance = _settings.ColorIncludeLuminance;
            GreySeparateLuminance = _settings.GreySeparateLuminance;
            SelectedBalanceFormula = BalanceFormulaChoices.FirstOrDefault(c => c.Key == _settings.RgbBalanceFormula) ?? BalanceFormulaChoices[0];
            ColorSeparateLuminance = _settings.ColorSeparateLuminance;
            LoadTwoPointFormula();
            SelectedMeterNoise = MeterNoiseChoices.FirstOrDefault(c => c.Key == _settings.MeterNoiseSource) ?? MeterNoiseChoices[0];
        }
        finally
        {
            _loadingAnalysis = false;
        }
    }

    /// <summary>The greyscale target with the scoring chosen on the page.</summary>
    private GreyscaleTarget GreyOptions(GreyscaleTarget target) => target with
    {
        Formula = DeltaEFormulas.Parse(SelectedGreyFormula?.Key, DeltaEFormula.Itp),
        Reference = DeltaEFormulas.ParseGreyReference(SelectedGreyReference?.Key),
        BalanceFormula = SelectedBalanceFormula?.Key switch
        {
            "perceptual" => RgbBalanceFormula.Perceptual,
            "hcfr" => RgbBalanceFormula.Chromaticity,
            _ => RgbBalanceFormula.Absolute,
        },
        GrayWorld = double.TryParse(SelectedGrayWorld?.Key, NumberStyles.Float, CultureInfo.InvariantCulture, out var gw) ? gw : 1,
    };

    private bool IsAutoCalColorProfile => IsColorTab && _wizardChartSeries is { Type: not "greyscale" };

    /// <summary>The colour scoring used for the selected series or the active profile.</summary>
    private ColorDeltaEOptions ColorOptions() => new()
    {
        Formula = DeltaEFormulas.Parse(SelectedColorFormula?.Key, DeltaEFormula.Itp),
        IncludeLuminance = ColorIncludeLuminance || IsAutoCalColorProfile,
        TargetWhite = TargetWhitePoint,
        AbsoluteTargetScale = DiffuseScale,
    };

    private void AnalysisChanged()
    {
        if (_loadingAnalysis) return;
        _settings.GreyReference = SelectedGreyReference?.Key ?? "relative";
        _settings.GrayWorld = double.TryParse(SelectedGrayWorld?.Key, NumberStyles.Float, CultureInfo.InvariantCulture, out var gw) ? gw : 1;
        _settings.GreyDeltaE = SelectedGreyFormula?.Key ?? "deitp";
        _settings.ColorDeltaE = SelectedColorFormula?.Key ?? "de2000";
        _settings.ColorIncludeLuminance = ColorIncludeLuminance;
        _settings.GreySeparateLuminance = GreySeparateLuminance;
        _settings.RgbBalanceFormula = SelectedBalanceFormula?.Key ?? "absolute";
        _settings.ColorSeparateLuminance = ColorSeparateLuminance;
        _settings.MeterNoiseSource = SelectedMeterNoise?.Key ?? "auto";
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            TargetStatus = $"The settings could not be saved: {error.Message}";
        }
        UpdateCharts();
        UpdateColorCharts();
    }

    partial void OnSelectedGreyReferenceChanged(KeyChoice? value)
    {
        OnPropertyChanged(nameof(GreyRefIncludesGamma));
        OnPropertyChanged(nameof(GreyIncludeLuminance));
        AnalysisChanged();
    }

    partial void OnGreySeparateLuminanceChanged(bool value) => AnalysisChanged();
    partial void OnSelectedBalanceFormulaChanged(KeyChoice? value) => AnalysisChanged();
    partial void OnColorSeparateLuminanceChanged(bool value) => AnalysisChanged();
    partial void OnSelectedGrayWorldChanged(KeyChoice? value) => AnalysisChanged();
    partial void OnSelectedGreyFormulaChanged(KeyChoice? value) => AnalysisChanged();
    partial void OnSelectedColorFormulaChanged(KeyChoice? value) => AnalysisChanged();
    partial void OnColorIncludeLuminanceChanged(bool value)
    {
        OnPropertyChanged(nameof(CieRingsActive));
        AnalysisChanged();
    }
}
