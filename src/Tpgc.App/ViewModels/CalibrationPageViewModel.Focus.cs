using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Series;

namespace Tpgc.App.ViewModels;

/// <summary>
/// Chart focus and chart clicks: a patch picked by hand (on the strip or on a chart) is shown on
/// the generator, its last reading fills the live panel, and every chart dims all but that step.
/// </summary>
public partial class CalibrationPageViewModel
{
    /// <summary>The stimulus (x value) the greyscale line charts focus on; null for none.</summary>
    [ObservableProperty]
    public partial double? FocusStimulus { get; set; }

    /// <summary>The grey level being read right now, marked on the charts; null between reads.</summary>
    [ObservableProperty]
    public partial double? LiveStimulus { get; set; }

    /// <summary>The bar label of the patch being read right now; null between reads.</summary>
    [ObservableProperty]
    public partial string? LiveBar { get; set; }

    /// <summary>The bar the error charts focus on (a greyscale level or a colour patch name); null for none.</summary>
    [ObservableProperty]
    public partial string? FocusBar { get; set; }

    /// <summary>The colour patch the chromaticity chart rings; null for none.</summary>
    [ObservableProperty]
    public partial string? FocusPatch { get; set; }

    /// <summary>Dim the rest of each chart when one patch is selected by hand.</summary>
    [ObservableProperty]
    public partial bool ChartFocus { get; set; } = true;

    [ObservableProperty]
    public partial bool CieShowTargets { get; set; } = true;

    [ObservableProperty]
    public partial bool CieShowGamut { get; set; } = true;

    [ObservableProperty]
    public partial bool CieShowLocus { get; set; } = true;

    public IReadOnlyList<KeyChoice> CieDiagramChoices { get; } =
    [
        new("CIE 1931 xy", "xy"),
        new("CIE 1976 u′v′", "uv"),
        new("MacLeod-Boynton lMB sMB (2°)", "mb"),
        new("MacLeod-Boynton lMB sMB (10°)", "mb10"),
        new("Cone-opponent (2°)", "opp"),
    ];

    [ObservableProperty]
    public partial KeyChoice? SelectedCieDiagram { get; set; }

    public string CieDiagram => SelectedCieDiagram?.Key ?? "xy";

    public string CieChartLabel => CieDiagram switch
    {
        "uv" => "Chromaticity (CIE 1976 u′v′)",
        "mb" => "MacLeod-Boynton cone chromaticity (CIE 170-2 2°)",
        "mb10" => "MacLeod-Boynton cone chromaticity (CIE 170-2 10°)",
        "opp" => "Cone-opponent chromaticity (CIE 170-2 2°)",
        _ => "Chromaticity (CIE 1931 xy)",
    };

    /// <summary>True for the MacLeod-Boynton and cone-opponent diagrams.</summary>
    public bool CieIsCone => CieDiagram is "mb" or "mb10" or "opp";

    /// <summary>
    /// The cone diagrams are defined on CIE 170-2 cone fundamentals. Readings taken with another
    /// observer are projected as if they were 170-2 values, which is only an approximation.
    /// </summary>
    public string CieConeNote
    {
        get
        {
            if (!CieIsCone) return "";
            var wanted = CieDiagram == "mb10" ? "2015_10" : "2015_2";
            return _settings.MeterObserver == wanted
                ? ""
                : $"Readings use the {ObserverName(_settings.MeterObserver)} observer and are projected approximately. For true cone chromaticity, measure with a spectrometer set to CIE 170-2 {(wanted == "2015_10" ? "10°" : "2°")} (Options, Measurement Options).";
        }
    }

    private static string ObserverName(string key) => key switch
    {
        "1964_10" => "CIE 1964 10°",
        "2015_2" => "CIE 170-2 2°",
        "2015_10" => "CIE 170-2 10°",
        _ => "CIE 1931 2°",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CieRingsActive))]
    public partial bool CieShowRings { get; set; } = true;

    /// <summary>Rings show the luminance error, so they are drawn only when the colour ΔE includes it.</summary>
    public bool CieRingsActive => CieShowRings && ColorIncludeLuminance;

    /// <summary>The chromaticity chart takes the full width of the chart row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CieColumnSpan), nameof(CieExpandGlyph), nameof(CieExpandTip))]
    public partial bool CieExpanded { get; set; }

    public int CieColumnSpan => CieExpanded ? 2 : 1;
    public string CieExpandGlyph => CieExpanded ? "⤡" : "⤢";
    public string CieExpandTip => CieExpanded ? "Collapse the chromaticity chart" : "Expand the chromaticity chart to full width";

    [RelayCommand]
    private void ToggleCieExpand() => CieExpanded = !CieExpanded;

    partial void OnSelectedCieDiagramChanged(KeyChoice? value)
    {
        OnPropertyChanged(nameof(CieDiagram));
        OnPropertyChanged(nameof(CieChartLabel));
        OnPropertyChanged(nameof(CieIsCone));
        OnPropertyChanged(nameof(CieConeNote));
        if (value is null || value.Key == _settings.CieDiagram) return;
        _settings.CieDiagram = value.Key;
        SaveSettingsQuietly();
    }

    partial void OnCieShowRingsChanged(bool value)
    {
        _settings.CieShowRings = value;
        SaveSettingsQuietly();
    }

    private void LoadChartOptions()
    {
        Tpgc.App.Services.UiPreferences.Changed -= OnUiPreferencesChanged;
        Tpgc.App.Services.UiPreferences.Changed += OnUiPreferencesChanged;
        Tpgc.App.Controls.ChartTheme.Changed -= OnChartThemeChanged;
        Tpgc.App.Controls.ChartTheme.Changed += OnChartThemeChanged;
        ChartFocus = _settings.ChartFocus;
        CieShowTargets = _settings.CieShowTargets;
        CieShowGamut = _settings.CieShowGamut;
        CieShowLocus = _settings.CieShowLocus;
        CieShowRings = _settings.CieShowRings;
        SelectedCieDiagram = CieDiagramChoices.FirstOrDefault(c => c.Key == _settings.CieDiagram) ?? CieDiagramChoices[0];
        LoadThreeDOptions();
    }

    private void OnUiPreferencesChanged() => ChartFocus = _settings.ChartFocus;

    /// <summary>Series colours come from the chart theme, so the charts are rebuilt in the new colours.</summary>
    private void OnChartThemeChanged()
    {
        UpdateCharts();
        UpdateColorCharts();
    }

    partial void OnChartFocusChanged(bool value) => UpdateFocus();

    partial void OnCieShowTargetsChanged(bool value)
    {
        _settings.CieShowTargets = value;
        SaveSettingsQuietly();
        BuildCie3D();
    }

    partial void OnCieShowGamutChanged(bool value)
    {
        _settings.CieShowGamut = value;
        SaveSettingsQuietly();
        BuildCie3D();
    }

    partial void OnCieShowLocusChanged(bool value)
    {
        _settings.CieShowLocus = value;
        SaveSettingsQuietly();
        BuildCie3D();
    }

    /// <summary>Focuses the charts on the one patch selected by hand, or clears the focus.</summary>
    private void UpdateFocus()
    {
        var selected = Thumbs.Where(t => t.IsSelected).ToList();
        if (!ChartFocus || IsRunningSeries || selected.Count != 1)
        {
            FocusStimulus = null;
            FocusBar = null;
            FocusPatch = null;
            return;
        }
        var step = selected[0].Step;
        if (step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } level)
        {
            FocusStimulus = level;
            FocusBar = level.ToString("0.#", CultureInfo.InvariantCulture);
            FocusPatch = null;
        }
        else
        {
            FocusStimulus = null;
            FocusBar = step.Name;
            FocusPatch = step.Name;
        }
    }

    /// <summary>Fills the live panel with the last reading of a step, when it has been measured.</summary>
    private void ShowStoredReading(SeriesStep step)
    {
        if (step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } level)
        {
            if (_greys.LastOrDefault(g => Math.Abs(g.StimulusPercent - level) < 1e-6) is { Measured.Sum: > 0 } grey)
                ShowLive(step, grey.Measured);
            return;
        }
        if (_colorReadings.LastOrDefault(r => r.Step.Name == step.Name) is { Measured.Sum: > 0 } color)
            ShowLive(step, color.Measured);
    }

    /// <summary>A click on a greyscale chart: selects the step at that stimulus.</summary>
    public Task SelectChartStimulusAsync(double stimulus) =>
        SelectFromChartAsync(Thumbs.FirstOrDefault(t => t.Step.StimulusPercent is { } s && Math.Abs(s - stimulus) < 1e-6));

    /// <summary>A click on a bar or a chromaticity point: selects the patch with that label.</summary>
    public Task SelectChartLabelAsync(string label)
    {
        var thumb = Thumbs.FirstOrDefault(t => t.Step.Name == label)
            ?? Thumbs.FirstOrDefault(t => t.Step.Kind == SeriesStepKind.Greyscale && t.Step.StimulusPercent is { } s
                && s.ToString("0.#", CultureInfo.InvariantCulture) == label);
        return SelectFromChartAsync(thumb);
    }

    /// <summary>Selects one patch, keeping it selected when it already is (a chart click pins it).</summary>
    private async Task SelectFromChartAsync(PatchThumb? thumb)
    {
        if (thumb is null || ThumbsLocked) return;
        if (thumb.IsSelected && SelectedThumbCount == 1)
        {
            ShowStoredReading(thumb.Step);
            UpdateFocus();
            await ShowThumbAsync(thumb);
            return;
        }
        await ClickThumbAsync(thumb, toggle: false, range: false);
    }
}
