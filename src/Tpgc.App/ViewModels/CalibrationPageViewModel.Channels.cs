using System.Collections.Generic;
using System.Linq;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;

namespace Tpgc.App.ViewModels;

/// <summary>
/// Per-channel overlays: the gamma and the EOTF of red, green and blue on their own, each
/// channel relative to the same channel of white in the analysis gamut.
/// </summary>
public partial class CalibrationPageViewModel
{
    /// <summary>Overlay the red, green and blue gamma on the gamma chart.</summary>
    [ObservableProperty]
    public partial bool PerChannelGamma { get; set; }

    /// <summary>Overlay the red, green and blue EOTF on the EOTF chart.</summary>
    [ObservableProperty]
    public partial bool EotfPerChannel { get; set; }

    /// <summary>True when the second chart shows the gamma exponent (not the PQ luminance error).</summary>
    [ObservableProperty]
    public partial bool GammaIsExponent { get; set; } = true;

    /// <summary>HDR: the readings reach the panel's peak before 100 %, so Show above peak is offered.</summary>
    [ObservableProperty]
    public partial bool HasPanelClip { get; set; }

    /// <summary>Plot the gamma of the steps at the panel clip as well; the average still leaves them out.</summary>
    [ObservableProperty]
    public partial bool ShowAbovePeak { get; set; }

    /// <summary>The meter and target settings are folded away (PGenerator+ meterConfigToggle).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MeterSettingsExpanded), nameof(MeterToggleGlyph), nameof(MeterToggleTip))]
    public partial bool MeterSettingsCollapsed { get; set; }

    public bool MeterSettingsExpanded => !MeterSettingsCollapsed;
    public string MeterToggleGlyph => MeterSettingsCollapsed ? "▸" : "▾";
    public string MeterToggleTip => MeterSettingsCollapsed ? "Show the meter and target settings" : "Hide the meter and target settings";

    [RelayCommand]
    private void ToggleMeterSettings() => MeterSettingsCollapsed = !MeterSettingsCollapsed;

    partial void OnMeterSettingsCollapsedChanged(bool value)
    {
        _settings.MeterSettingsCollapsed = value;
        SaveSettingsQuietly();
    }

    partial void OnShowAbovePeakChanged(bool value)
    {
        _settings.GammaShowAbovePeak = value;
        SaveSettingsQuietly();
        UpdateCharts();
    }

    private void LoadChannelOptions()
    {
        ShowAbovePeak = _settings.GammaShowAbovePeak;
        MeterSettingsCollapsed = _settings.MeterSettingsCollapsed;
        PerChannelGamma = _settings.PerChannelGamma;
        EotfPerChannel = _settings.EotfPerChannel;
    }

    partial void OnPerChannelGammaChanged(bool value)
    {
        _settings.PerChannelGamma = value;
        SaveSettingsQuietly();
        UpdateCharts();
    }

    partial void OnEotfPerChannelChanged(bool value)
    {
        _settings.EotfPerChannel = value;
        SaveSettingsQuietly();
        UpdateCharts();
    }

    /// <summary>The white the channels are relative to: the brightest step at 100 % or above.</summary>
    private static CieXyz? ChannelWhite(GreyscaleReport report) =>
        report.Points.Where(p => p.StimulusPercent >= 100 && p.Measured.Y > 0).Select(p => (CieXyz?)p.Measured).LastOrDefault();

    /// <summary>Each step's channels relative to white, in stimulus order.</summary>
    private List<(double Stimulus, double? R, double? G, double? B)> ChannelSteps(GreyscaleReport report)
    {
        if (ChannelWhite(report) is not { } white) return [];
        var space = TargetSpace;
        return report.Points.OrderBy(p => p.StimulusPercent)
            .Select(p =>
            {
                var (r, g, b) = ChannelResponse.Relative(p.Measured, white, space);
                return (p.StimulusPercent, r, g, b);
            })
            .ToList();
    }

    private static List<ChartLine> ChannelLines(IEnumerable<(double X, double? R, double? G, double? B)> values) =>
    [
        new ChartLine("Red", ChartTheme.Red, values.Where(v => v.R is not null).Select(v => new Point(v.X, v.R!.Value)).ToList(), Markers: false),
        new ChartLine("Green", ChartTheme.Green, values.Where(v => v.G is not null).Select(v => new Point(v.X, v.G!.Value)).ToList(), Markers: false),
        new ChartLine("Blue", ChartTheme.Blue, values.Where(v => v.B is not null).Select(v => new Point(v.X, v.B!.Value)).ToList(), Markers: false),
    ];

    /// <summary>The red, green and blue gamma exponents, or nothing when the overlay is off.</summary>
    private List<ChartLine> ChannelGammaLines(GreyscaleReport report)
    {
        if (!PerChannelGamma) return [];
        return ChannelLines(ChannelSteps(report).Select(s => (s.Stimulus,
            ChannelResponse.Gamma(s.R, s.Stimulus), ChannelResponse.Gamma(s.G, s.Stimulus), ChannelResponse.Gamma(s.B, s.Stimulus))));
    }

    /// <summary>
    /// The red, green and blue EOTF on the same axis as the measured curve: each channel's share of
    /// its white, as percent of white or scaled to the white luminance in cd/m².
    /// </summary>
    private List<ChartLine> ChannelEotfLines(GreyscaleReport report, bool absolute)
    {
        if (!EotfPerChannel) return [];
        var scale = absolute ? report.WhiteLuminance : 100;
        double? S(double? v) => v * scale;
        return ChannelLines(ChannelSteps(report).Select(s => (s.Stimulus, S(s.R), S(s.G), S(s.B))));
    }
}
