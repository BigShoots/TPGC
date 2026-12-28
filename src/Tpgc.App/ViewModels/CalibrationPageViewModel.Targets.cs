using Tpgc.App.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>A choice in a drop-down: what the user sees and the key that is saved.</summary>
public sealed record KeyChoice(string Label, string Key)
{
    public override string ToString() => Label;
}

// The signal, the targets the readings are judged against and the series to measure, as in the
// Targets group and Series Measurements tabs of the PGenerator+ calibration workspace.
public partial class CalibrationPageViewModel
{
    public IReadOnlyList<KeyChoice> SignalChoices { get; } =
    [
        new("SDR", "sdr"),
        new("HDR10", "hdr10"),
        new("HLG", "hlg"),
        new("Dolby Vision", "dv"),
    ];

    public IReadOnlyList<KeyChoice> GamutChoices { get; } =
    [
        new("Auto (match signal)", "auto"),
        new("BT.709", "bt709"),
        new("BT.2020", "bt2020"),
        new("P3-D65", "p3d65"),
        new("DCI-P3", "p3dci"),
    ];

    public IReadOnlyList<KeyChoice> EotfChoices { get; } =
    [
        new("BT.1886 (2.4)", "bt1886"),
        new("Gamma 2.2", "2.2"),
        new("Gamma 2.4", "2.4"),
        new("ST 2084", "st2084"),
        new("sRGB", "srgb"),
        new("HLG", "hlg"),
    ];

    /// <summary>Greyscale series for the selected signal. The 30-point ladder exists for HDR10 only.</summary>
    public ObservableCollection<KeyChoice> GreyscaleChoices { get; } = [];

    /// <summary>Colour series: the loaded custom series and "Custom Series..." first, then the built-in ones.</summary>
    public ObservableCollection<KeyChoice> ColorChoices { get; } = [];

    private static readonly KeyChoice[] BuiltInColorChoices =
    [
        new("ColorChecker Classic + primaries (30)", "classic"),
        new("ColorChecker Classic (24)", "classic24"),
        new("HCFR GCD + primaries (30)", "hcfr"),
        new("HCFR GCD Classic (24)", "hcfr24"),
        new("ColorChecker SG (up to 96)", "sg96"),
        new("SG skin tones (up to 19)", "sgskin"),
        new("HDR content colours (up to 50)", "hdrcontent"),
        new("HDR content colours extended (up to 120)", "hdrcontent120"),
        new("Saturation sweep (24)", "sat"),
        new("HCFR constant luminance saturation sweep (30)", "satcl"),
        new("MacLeod-Boynton hue circle (37)", "mbhue"),
        new("MacLeod-Boynton focal colours (8)", "mbfocal"),
        new("MacLeod-Boynton OSA-UCS map (64)", "mbosa"),
    ];

    [ObservableProperty]
    public partial KeyChoice? SelectedSignal { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedGamut { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedEotf { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedGreyscale { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedColor { get; set; }

    /// <summary>0 for Greyscale, 1 for Color, and 2 for Auto Cal.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGreyscaleTab), nameof(IsColorTab), nameof(ShowGreyTable), nameof(ShowColorTable), nameof(ShowResultReading), nameof(ShowManualMeasurementControls))]
    public partial int SeriesTab { get; set; }

    public bool IsGreyscaleTab => SeriesTab == 0;
    public bool IsColorTab => SeriesTab == 1;

    [ObservableProperty]
    public partial bool CustomWhiteEnabled { get; set; }

    [ObservableProperty]
    public partial double? CustomWhiteX { get; set; }

    [ObservableProperty]
    public partial double? CustomWhiteY { get; set; }

    [ObservableProperty]
    public partial bool HdrRollOff { get; set; } = true;

    [ObservableProperty]
    public partial double MasteringPeakNits { get; set; } = 1000;

    /// <summary>HDR diffuse white: the reference white the PQ targets are scaled to.</summary>
    [ObservableProperty]
    public partial double? HdrDiffuseWhiteNits { get; set; } = HdrDiffuseWhite.Default;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HdrDiffuseWhiteFixed))]
    public partial bool HdrDiffuseWhiteAuto { get; set; } = true;

    public bool HdrDiffuseWhiteFixed => !HdrDiffuseWhiteAuto;

    /// <summary>The diffuse white of the 50 % PQ code as HDR series send it (10-bit limited).</summary>
    private static double NativeDiffuseWhite => HdrDiffuseWhite.Native(10, limited: true);

    /// <summary>The gain on PQ targets from the diffuse white; 1 outside PQ or in Auto.</summary>
    private double DiffuseScale => IsPqTarget ? HdrDiffuseWhite.Scale(HdrDiffuseWhiteAuto, HdrDiffuseWhiteNits, 10, limited: true) : 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetWhiteFixed))]
    public partial bool TargetWhiteFollowsMeasured { get; set; } = true;

    [ObservableProperty]
    public partial double? TargetWhiteNits { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TargetBlackFixed))]
    public partial bool TargetBlackFollowsMeasured { get; set; } = true;

    [ObservableProperty]
    public partial double? TargetBlackNits { get; set; }

    [ObservableProperty]
    public partial string TargetStatus { get; set; } = "";

    public bool TargetWhiteFixed => !TargetWhiteFollowsMeasured;
    public bool TargetBlackFixed => !TargetBlackFollowsMeasured;

    private bool _loadingTargets;

    public SignalMode Signal => (SelectedSignal?.Key ?? "sdr") switch
    {
        "hdr10" => SignalMode.Hdr10,
        "hlg" => SignalMode.Hlg,
        "dv" => SignalMode.DolbyVision,
        _ => SignalMode.Sdr,
    };

    public bool IsHdr => Signal != SignalMode.Sdr;

    /// <summary>True when the roll-off settings apply: a PQ target.</summary>
    public bool IsPqTarget => Eotf == TargetGamma.St2084 && Signal is SignalMode.Hdr10 or SignalMode.DolbyVision;

    public TargetGamma Eotf => (SelectedEotf?.Key ?? "") switch
    {
        "2.2" => TargetGamma.Gamma22,
        "2.4" => TargetGamma.Gamma24,
        "st2084" => TargetGamma.St2084,
        "srgb" => TargetGamma.Srgb,
        "hlg" => TargetGamma.Hlg,
        _ => TargetGamma.Bt1886,
    };

    /// <summary>Target colour space: the chosen one, else the series' Auto gamut (P3 for HDR10 and
    /// Dolby Vision, BT.2020 for HLG, BT.709 for SDR), so the chart and the scoring agree.</summary>
    public RgbColorSpace TargetSpace =>
        (SelectedGamut?.Key is { } key && key != "auto" ? RgbColorSpace.FromKey(key) : null)
        ?? SeriesBuilder.TargetGamut(SignalOptions() with { TargetGamut = null });

    /// <summary>The target white chromaticity: the custom one when enabled and valid, else the colour space white.</summary>
    public Chromaticity TargetWhitePoint => CustomWhiteOverride ?? TargetSpace.White;

    public string WhiteSummary => FormattableString.Invariant($"Target white   x {TargetWhitePoint.X:F6}   y {TargetWhitePoint.Y:F6}");

    private Chromaticity? CustomWhiteOverride =>
        CustomWhiteEnabled && CustomWhiteX is > 0 and < 1 && CustomWhiteY is > 0 and < 1 &&
        CustomWhiteX.Value + CustomWhiteY.Value < 1
            ? new Chromaticity(CustomWhiteX.Value, CustomWhiteY.Value)
            : null;

    private void LoadTargets()
    {
        _loadingTargets = true;
        try
        {
            SelectedSignal = SignalChoices.FirstOrDefault(c => c.Key == _settings.CalibrationSignal) ?? SignalChoices[0];
            RefreshGreyscaleChoices(_settings.GreyscaleSeries);
            RefreshColorChoices(_settings.ColorSeries);
            SelectedGamut = GamutChoices.FirstOrDefault(c => c.Key == _settings.TargetGamut) ?? GamutChoices[0];
            SelectedEotf = EotfChoices.FirstOrDefault(c => c.Key == _settings.TargetEotf) ?? DefaultEotf();
            SelectedGreyscale = GreyscaleChoices.FirstOrDefault(c => c.Key == _settings.GreyscaleSeries) ?? GreyscaleChoices.First(c => c.Key == "21");
            SelectedColor = ColorChoices.FirstOrDefault(c => c.Key == _settings.ColorSeries) ?? ColorChoices.First(c => c.Key == "classic");
            UpdateLoadedCustomNames();
            LoadAnalysis();
            CustomWhiteEnabled = _settings.CustomWhiteEnabled;
            CustomWhiteX = _settings.CustomWhiteX;
            CustomWhiteY = _settings.CustomWhiteY;
            HdrRollOff = _settings.HdrRollOff;
            MasteringPeakNits = _settings.HdrMasteringPeakNits;
            HdrDiffuseWhiteAuto = _settings.HdrDiffuseWhiteAuto;
            HdrDiffuseWhiteNits = HdrDiffuseWhiteAuto || !(_settings.HdrDiffuseWhite > 0) ? NativeDiffuseWhite : _settings.HdrDiffuseWhite;
            TargetWhiteNits = _settings.TargetWhiteNits;
            TargetWhiteFollowsMeasured = _settings.TargetWhiteNits is null;
            TargetBlackNits = _settings.TargetBlackNits;
            TargetBlackFollowsMeasured = _settings.TargetBlackNits is null;
            LoadGreyOptions();
        LoadChartOptions();
        LoadChannelOptions();
        }
        finally
        {
            _loadingTargets = false;
        }
    }

    private KeyChoice DefaultEotf() => EotfChoices.First(c => c.Key == Signal switch
    {
        SignalMode.Hdr10 or SignalMode.DolbyVision => "st2084",
        SignalMode.Hlg => "hlg",
        _ => "bt1886",
    });

    private void RefreshGreyscaleChoices(string? keep = null)
    {
        keep ??= SelectedGreyscale?.Key;
        GreyscaleChoices.Clear();
        AddCustomChoices(GreyscaleChoices, CustomSeriesCategory.Greyscale, keep);
        GreyscaleChoices.Add(new KeyChoice("Greyscale 2 point", "2"));
        GreyscaleChoices.Add(new KeyChoice("Greyscale 11 point", "11"));
        GreyscaleChoices.Add(new KeyChoice("Greyscale 21 point", "21"));
        if (Signal == SignalMode.Hdr10) GreyscaleChoices.Add(new KeyChoice("Greyscale HDR 30 point", "30"));
        GreyscaleChoices.Add(new KeyChoice("Greyscale 101 point", "101"));
        GreyscaleChoices.Add(new KeyChoice(Signal == SignalMode.Sdr ? "Greyscale LG ladder" : "Greyscale LG HDR ladder", LgLadderKey));
        SelectedGreyscale = GreyscaleChoices.FirstOrDefault(c => c.Key == keep) ?? GreyscaleChoices.First(c => c.Key == "21");
    }

    // The HDR content colours have absolute light levels, which only a PQ signal can carry.
    private bool SendsPq => Signal == SignalMode.Hdr10 || (Signal == SignalMode.DolbyVision && DvAbsoluteOutput);

    private void RefreshColorChoices(string? keep = null)
    {
        keep ??= SelectedColor?.Key;
        ColorChoices.Clear();
        AddCustomChoices(ColorChoices, CustomSeriesCategory.Color, keep);
        foreach (var choice in BuiltInColorChoices)
            if (!choice.Key.StartsWith("hdrcontent", StringComparison.Ordinal) || SendsPq) ColorChoices.Add(choice);
        SelectedColor = ColorChoices.FirstOrDefault(c => c.Key == keep) ?? ColorChoices.First(c => c.Key == "classic");
    }

    partial void OnSelectedSignalChanged(KeyChoice? value)
    {
        OnPropertyChanged(nameof(IsHdr));
        OnPropertyChanged(nameof(IsPqTarget));
        if (_loadingTargets) return;
        _pinnedCustomId = null;
        KeepPlotsOfOldSignal();
        RefreshGreyscaleChoices();
        RefreshColorChoices();
        RefreshAutoCalChoices();
        // A new signal brings its own curve, as the WebUI does when the output mode changes.
        SelectedEotf = DefaultEotf();
        SaveTargets();
        RefreshGreyOptions();
        RebuildThumbs();
        ShowPlotsOfSignal();
    }

    partial void OnSelectedEotfChanged(KeyChoice? value)
    {
        OnPropertyChanged(nameof(IsPqTarget));
        TargetsChanged(rebuildColorSeries: true);
    }

    partial void OnSelectedGamutChanged(KeyChoice? value) => TargetsChanged(rebuildColorSeries: true);
    partial void OnSelectedGreyscaleChanged(KeyChoice? value)
    {
        if (InterceptCustomManager(value, color: false)) return;
        if (!WizardLiveCharts) _wizardChartSeries = null;
        UpdateLoadedCustomNames();
        SaveTargets();
        if (!_loadingTargets) RebuildThumbs();
        OnPropertyChanged(nameof(IsTwoPoint));
        OnPropertyChanged(nameof(ShowCustomGreyscale));
    }

    partial void OnSeriesTabChanged(int value)
    {
        if (!WizardLiveCharts) _wizardChartSeries = null;
        OnPropertyChanged(nameof(IsGreyscaleTab));
        OnPropertyChanged(nameof(IsColorTab));
        OnPropertyChanged(nameof(ShowResultReading));
        OnPropertyChanged(nameof(Readings));
        OnPropertyChanged(nameof(IsAutoCalTab));
        if (value == 2) RefreshAutoCalChoices();
        OnPropertyChanged(nameof(ShowAveragesTable));
        ShowPlottedRun(value);
        RebuildThumbs();
        OnPropertyChanged(nameof(IsTwoPoint));
        OnPropertyChanged(nameof(ShowCustomGreyscale));
    }
    partial void OnSelectedColorChanged(KeyChoice? value)
    {
        if (InterceptCustomManager(value, color: true)) return;
        if (!WizardLiveCharts) _wizardChartSeries = null;
        UpdateLoadedCustomNames();
        SaveTargets();
        if (!_loadingTargets)
        {
            // The MacLeod-Boynton series read best on their own diagrams: the hue circle on the
            // cone-opponent axes, where it is round, the paper sets on the MacLeod-Boynton chart.
            if (value?.Key == "mbhue" && CieDiagram != "opp") SelectCieDiagram("opp");
            else if (value?.Key is "mbfocal" or "mbosa" && !CieIsCone) SelectCieDiagram("mb");
            RebuildThumbs();
        }
    }

    private void SelectCieDiagram(string key) =>
        SelectedCieDiagram = CieDiagramChoices.FirstOrDefault(c => c.Key == key) ?? SelectedCieDiagram;

    partial void OnCustomWhiteEnabledChanged(bool value) => TargetsChanged(rebuildColorSeries: true);
    partial void OnCustomWhiteXChanged(double? value) => TargetsChanged(rebuildColorSeries: CustomWhiteEnabled);
    partial void OnCustomWhiteYChanged(double? value) => TargetsChanged(rebuildColorSeries: CustomWhiteEnabled);
    partial void OnHdrRollOffChanged(bool value) => TargetsChanged();
    partial void OnMasteringPeakNitsChanged(double value) => TargetsChanged();
    partial void OnHdrDiffuseWhiteNitsChanged(double? value) => TargetsChanged();

    partial void OnHdrDiffuseWhiteAutoChanged(bool value)
    {
        // Auto shows the native value; switching it off starts from there.
        if (value || !(HdrDiffuseWhiteNits > 0)) HdrDiffuseWhiteNits = NativeDiffuseWhite;
        TargetsChanged();
    }
    partial void OnTargetWhiteNitsChanged(double? value) => TargetsChanged();
    partial void OnTargetBlackNitsChanged(double? value) => TargetsChanged();

    partial void OnTargetWhiteFollowsMeasuredChanged(bool value)
    {
        if (value) TargetWhiteNits = null;
        TargetsChanged();
    }

    partial void OnTargetBlackFollowsMeasuredChanged(bool value)
    {
        if (value) TargetBlackNits = null;
        TargetsChanged();
    }

    /// <summary>Saves the targets and redraws the charts of the readings already taken against them.</summary>
    private void TargetsChanged(bool rebuildColorSeries = false)
    {
        if (_loadingTargets) return;
        SaveTargets();
        OnPropertyChanged(nameof(WhiteSummary));
        if (rebuildColorSeries && IsColorTab) RebuildThumbs();
        UpdateCharts();
        if (IsColorTab || _colorReadings.Count > 0) UpdateColorCharts();
    }

    private void SaveTargets()
    {
        if (_loadingTargets) return;
        _settings.CalibrationSignal = SelectedSignal?.Key ?? "sdr";
        LgConnection?.RefreshManualSignal();
        _settings.TargetGamut = SelectedGamut?.Key ?? "auto";
        _settings.TargetEotf = SelectedEotf?.Key ?? "";
        _settings.GreyscaleSeries = SelectedGreyscale?.Key ?? "21";
        _settings.ColorSeries = SelectedColor?.Key ?? "classic";
        _settings.CustomWhiteEnabled = CustomWhiteEnabled;
        _settings.CustomWhiteX = CustomWhiteX;
        _settings.CustomWhiteY = CustomWhiteY;
        _settings.HdrRollOff = HdrRollOff;
        _settings.HdrDiffuseWhiteAuto = HdrDiffuseWhiteAuto;
        if (HdrDiffuseWhiteNits is > 0) _settings.HdrDiffuseWhite = HdrDiffuseWhiteNits.Value;
        if (MasteringPeakNits is >= 100 and <= 10000) _settings.HdrMasteringPeakNits = MasteringPeakNits;
        _settings.TargetWhiteNits = TargetWhiteFollowsMeasured ? null : TargetWhiteNits;
        _settings.TargetBlackNits = TargetBlackFollowsMeasured ? null : TargetBlackNits;
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            TargetStatus = $"The settings could not be saved: {error.Message}";
        }
    }

    /// <summary>What the greyscale is judged against, from the targets on the page.</summary>
    private GreyscaleTarget AnalysisTarget() => GreyscaleTarget.ForEotf(
        Signal,
        Eotf,
        TargetSpace,
        TargetWhitePoint,
        TargetWhiteFollowsMeasured ? null : TargetWhiteNits,
        TargetBlackFollowsMeasured ? null : TargetBlackNits,
        HdrRollOff,
        MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000) with { PqScale = DiffuseScale, DvMap = ChartDvMap };

    // The map mode the readings on the charts were taken in, else the one the next reading will use.
    private bool _runDvAbsolute = true;
    private DvMapMode ChartDvMap => (_greys.Count + _colorReadings.Count > 0 && _runSignal == SignalMode.DolbyVision ? _runDvAbsolute : DvAbsoluteOutput)
        ? DvMapMode.Absolute : DvMapMode.Relative;

    /// <summary>
    /// The target of a run in <paramref name="signal"/>. A run opened from another signal than the page
    /// is set to is judged by that signal's own curve and gamut, not by the ones chosen for the page.
    /// </summary>
    private GreyscaleTarget AnalysisTarget(SignalMode signal)
    {
        if (signal == Signal) return AnalysisTarget();
        var (eotf, space) = signal switch
        {
            SignalMode.Hdr10 or SignalMode.DolbyVision => (TargetGamma.St2084, RgbColorSpace.P3D65),
            SignalMode.Hlg => (TargetGamma.Hlg, RgbColorSpace.Bt2020),
            _ => (TargetGamma.Bt1886, RgbColorSpace.Bt709),
        };
        return GreyscaleTarget.ForEotf(signal, eotf, space, CustomWhiteOverride ?? space.White, null, null, HdrRollOff,
            MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000) with { DvMap = _runDvAbsolute ? DvMapMode.Absolute : DvMapMode.Relative };
    }

    /// <summary>True when an SDR run is drawn by the TV itself, which takes 10-bit video levels with super-white.</summary>
    private bool TvDrawsSdr => Signal == SignalMode.Sdr && _generators.Current is Tpgc.Lg.Patterns.LgTvPatternGenerator;

    /// <summary>Code range of the series. Dolby Vision follows the patch range of the TV.</summary>
    private SignalRange SeriesRange => Signal == SignalMode.DolbyVision
        ? (ManualDvFull ? SignalRange.Full : SignalRange.Limited)
        : PatchFormat.For(_generators.Current, Signal).Range;

    /// <summary>Code depth of the series.</summary>
    private int SeriesBitDepth => PatchFormat.For(_generators.Current, Signal).BitDepth;

    /// <summary>Signal settings shared by every series: code range and depth of the signal mode.</summary>
    private SeriesOptions SignalOptions() => new()
    {
        Signal = Signal,
        Gamma = Eotf,
        Range = SeriesRange,
        BitDepth = SeriesBitDepth,
        DvFullRange = ManualDvFull,
        DvMapMode = DvAbsoluteOutput ? DvMapMode.Absolute : DvMapMode.Relative,
        MaxLuminance = MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000,
        TargetGamut = SelectedGamut?.Key is { } key && key != "auto" ? key : null,
        CustomWhite = CustomWhiteOverride,
        WrgbDisplay = IsWrgbType(),
    };

    // The display type owns this. A plain "OLED" counts only while an LG OLED that is not a QD-OLED is connected.
    private bool IsWrgbType()
    {
        var key = (SelectedDisplayType?.Key ?? "").ToLowerInvariant();
        var model = _lg?.Session?.ModelName ?? "";
        return key == "oled_generic" || key.Contains("wrgb") || key.Contains("woled")
            || (key == "oled" && model.Contains("oled", StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(model, @"qd[-_\s]*oled", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    /// <summary>The series of the open tab with the signal and targets applied, and its name.</summary>
    private (SeriesOptions Options, string Label) CurrentSeries()
    {
        if (CurrentCustomSeries() is { } custom) return custom;
        var options = SignalOptions();
        if (SeriesTab == 1)
        {
            var color = SelectedColor ?? BuiltInColorChoices[0];
            if (Signal == SignalMode.Hdr10 && color.Key is "classic" or "classic24")
                options = options with { TargetWhiteNits = TargetWhiteFollowsMeasured
                    ? _colorReadings.LastOrDefault(r => r.Step.IsWhiteReference && r.Step.Patch.Signal == Signal).Measured.Y
                    : TargetWhiteNits };
            options = color.Key switch
            {
                "hcfr" => options with { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic },
                "classic24" => options with { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerClassic, ColorPrimaries = false },
                "hcfr24" => options with { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic, ColorPrimaries = false },
                "sg96" => options with { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerSg },
                "sgskin" => options with { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerSgSkin },
                "hdrcontent" => options with { Type = SeriesType.Colors, Colors = ColorSet.HdrContent },
                "hdrcontent120" => options with { Type = SeriesType.Colors, Colors = ColorSet.HdrContentExtended },
                "sat" => options with { Type = SeriesType.Saturations, Saturations = SaturationSet.Sweep },
                "satcl" => options with { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance },
                "mbhue" => options with { Type = SeriesType.Colors, Colors = ColorSet.MbHueCircle, ConeTenDegree = CieDiagram == "mb10" },
                "mbfocal" => options with { Type = SeriesType.Colors, Colors = ColorSet.MbFocal, ConeTenDegree = CieDiagram == "mb10" },
                "mbosa" => options with { Type = SeriesType.Colors, Colors = ColorSet.MbOsaUcs, ConeTenDegree = CieDiagram == "mb10" },
                _ => options with { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerClassic },
            };
            return (options, $"{SelectedSignal?.Label} {color.Label}");
        }
        var grey = SelectedGreyscale ?? GreyscaleChoices.First(c => c.Key == "21");
        options = options with
        {
            Type = SeriesType.Greyscale,
            Greyscale = grey.Key switch
            {
                "2" => GreyscaleSet.TwoPoint,
                "11" => GreyscaleSet.Points11,
                "30" => GreyscaleSet.Points30,
                "101" => GreyscaleSet.Points101,
                LgLadderKey => GreyscaleSet.Lg26,
                _ => GreyscaleSet.Points21,
            },
        };
        options = WithGreyOptions(options);
        return (options, $"{SelectedSignal?.Label} {grey.Label}");
    }

    private bool CanMeasureTarget() => IsConnected && !IsBusy;

    /// <summary>Shows white, reads it and keeps its luminance as a fixed target white.</summary>
    [RelayCommand(CanExecute = nameof(CanMeasureTarget))]
    private Task MeasureTargetWhiteAsync() => MeasureLevelAsync(100, nits =>
    {
        TargetWhiteFollowsMeasured = false;
        TargetWhiteNits = Math.Round(nits, 2);
    });

    /// <summary>Shows black, reads it and keeps its luminance as a fixed target black.</summary>
    [RelayCommand(CanExecute = nameof(CanMeasureTarget))]
    private Task MeasureTargetBlackAsync() => MeasureLevelAsync(0, nits =>
    {
        TargetBlackFollowsMeasured = false;
        TargetBlackNits = Math.Round(nits, 4);
    });

    /// <summary>Copies the chromaticity of the last reading into the custom white point.</summary>
    private async Task MeasureLevelAsync(double percent, Action<double> keep, Action? afterRead = null)
    {
        ErrorText = "";
        if (_generators.Current is null)
        {
            ErrorText = "Start a pattern generator in Devices, Pattern Generator first.";
            return;
        }
        if (_meters.Current is not { } meter) return;
        var series = SeriesBuilder.Build(SignalOptions() with { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points11, WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100), AplPercent = _settings.MeasurementAplPercent });
        var step = series.Steps.FirstOrDefault(s => s.StimulusPercent == percent);
        if (step is null) return;
        IsBusy = true;
        using var stop = new CancellationTokenSource();
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, stop.Cancel);
        try
        {
            await _generators.ShowPatchAsync(step.Patch, stop.Token);
            await Task.Delay(Math.Max(0, SettleMilliseconds), stop.Token);
            var reading = await meter.ReadAsync(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Show(reading);
            keep(reading.Y);
            afterRead?.Invoke();
            TargetStatus = string.Create(CultureInfo.InvariantCulture, $"{(percent > 0 ? "White" : "Black")} measured: {reading.Y:0.####} cd/m².");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            TargetStatus = "Stopped. The target was not changed.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
