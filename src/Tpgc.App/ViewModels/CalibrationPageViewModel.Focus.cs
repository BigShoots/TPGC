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

    partial void OnFocusPatchChanged(string? value)
    {
    }

    /// <summary>Dim the rest of each chart when one patch is selected by hand.</summary>
    [ObservableProperty]
    public partial bool ChartFocus { get; set; } = true;

    [ObservableProperty]
    public partial bool ZoomToPatch { get; set; }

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
    [NotifyPropertyChangedFor(nameof(CieExpandGlyph), nameof(CieExpandTip))]
    public partial bool CieExpanded { get; set; }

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
        if (IsGreyscaleTab && step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } level)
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

    private static bool SameReadingStep(SeriesStep a, SeriesStep b) => a.Name == b.Name && a.Kind == b.Kind
        && SamePatch(a.Patch, b.Patch) && a.Patch.Range == b.Patch.Range;

    // A saved patch can have different code values, range or window size from the current
    // generator. The two series still share the same measured level or named color patch.
    private static bool SameSavedPatch(SeriesStep saved, SeriesStep selected) =>
        saved.Kind == selected.Kind && (saved.Kind == SeriesStepKind.Greyscale
            && saved.StimulusPercent is { } s && selected.StimulusPercent is { } t
            ? Math.Abs(s - t) < 1e-6
            : string.Equals(saved.Name, selected.Name, StringComparison.OrdinalIgnoreCase))
        && (saved.SaturationPercent is not { } a || selected.SaturationPercent is not { } b || Math.Abs(a - b) < 1e-6);

    private bool ShowingOtherSavedRun =>
        (IsColorTab ? _savedGreyPatches : _savedColorPatches) is { } other && other.Key == _runKey;

    /// <summary>Inspects the stored result for the selected patch, including a zero measurement.</summary>
    private bool ShowStoredReading(SeriesStep step)
    {
        if (!ShowingOtherSavedRun)
        {
            var reading = _colorReadings.LastOrDefault(r => SameReadingStep(r.Step, step));
            if (reading.Step is not null)
            {
                InspectingReading = ThumbsLocked;
                Live = SeriesReadout(reading.Step, reading.Measured, targetStep: step);
                return true;
            }
        }
        if (SavedPatches is { } saved)
        {
            var reading = saved.Readings.LastOrDefault(r => SameSavedPatch(r.Step, step));
            if (reading.Step is not null)
            {
                InspectingReading = ThumbsLocked;
                Live = SeriesReadout(reading.Step, reading.Measured, saved.Key == _runKey ? null : saved, step);
                return true;
            }
        }
        return false;
    }

    private void ShowSelectedReading(SeriesStep step)
    {
        if (ShowStoredReading(step)) return;
        InspectingReading = ThumbsLocked;
        Live = UnreadPatch(step);
    }

    /// <summary>A click on a greyscale chart selects the step at that stimulus.</summary>
    public Task SelectChartStimulusAsync(double stimulus)
    {
        bool Matches(SeriesStep step) => step.Kind == SeriesStepKind.Greyscale
            && step.StimulusPercent is { } s && Math.Abs(s - stimulus) < 1e-6;
        return SelectFromChartAsync(Matches);
    }

    /// <summary>A click on a bar or chromaticity point selects the patch with that label.</summary>
    public Task SelectChartLabelAsync(string label)
    {
        bool Matches(SeriesStep step) => step.Name == label
            || (IsGreyscaleTab && step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } s
                && s.ToString("0.#", CultureInfo.InvariantCulture) == label);
        return SelectFromChartAsync(Matches);
    }

    private async Task SelectFromChartAsync(Func<SeriesStep, bool> matches)
    {
        var thumb = Thumbs.FirstOrDefault(t => matches(t.Step));
        var recorded = ShowingOtherSavedRun ? null : _colorReadings.LastOrDefault(r => matches(r.Step)).Step;
        recorded ??= SavedPatches?.Readings.LastOrDefault(r => matches(r.Step)).Step;
        // A chart can have points from a saved run whose patches differ from the current strip.
        if (ThumbsLocked || thumb is null || (recorded is not null && !SameReadingStep(thumb.Step, recorded)))
        {
            if (recorded is not null) ShowStoredReading(recorded);
            return;
        }
        if (thumb.IsSelected && SelectedThumbCount == 1)
        {
            ShowSelectedReading(thumb.Step);
            UpdateFocus();
            await ShowThumbAsync(thumb);
            return;
        }
        await ClickThumbAsync(thumb, toggle: false, range: false);
    }
}
