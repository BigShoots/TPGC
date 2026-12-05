using System;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;

namespace Tpgc.App.ViewModels;

public partial class CalibrationPageViewModel
{
    private bool _generatorHooked;

    /// <summary>Opens the Pattern Generator window (set by the main view model).</summary>
    public Action? OpenGeneratorWindow { get; set; }

    /// <summary>Where calibration patches go, for the Calibration card.</summary>
    [ObservableProperty]
    public partial string PatchGeneratorText { get; set; } = "";

    [ObservableProperty]
    public partial bool PatchGeneratorMissing { get; set; }

    private void HookGenerator()
    {
        if (_generatorHooked) return;
        _generatorHooked = true;
        _generators.Changed += () => Dispatcher.UIThread.Post(UpdatePatchGenerator);
        UpdatePatchGenerator();
    }

    private void UpdatePatchGenerator()
    {
        var current = _generators.Current;
        PatchGeneratorMissing = current is null;
        PatchGeneratorText = current is null
            ? "None running"
            : current.Info.DisplayName;
    }

    [RelayCommand]
    private void ChangePatchGenerator() => OpenGeneratorWindow?.Invoke();

    // ---- The 3D LUT and Display Profiler tabs of the Measure card: shortcuts into those workspaces. ----

    /// <summary>Opens the 3D LUT workspace and one of its tools: select, custom, build or tools (set by the main view model).</summary>
    public Action<string>? OpenLutWorkspace { get; set; }

    /// <summary>Opens the Display Profiling workspace (set by the main view model).</summary>
    public Action? OpenDisplayProfiler { get; set; }

    /// <summary>Opens the Meter Profiling workspace, the CCSS/CCMX editor (set by the main view model).</summary>
    public Action? OpenMeterProfiler { get; set; }

    public bool IsLutTab => SeriesTab == 3;
    public bool IsProfilerTab => SeriesTab == 4;

    /// <summary>The greyscale and colour tabs, which measure a series here.</summary>
    public bool IsMeasureTab => SeriesTab is 0 or 1;

    [RelayCommand]
    private void OpenLut(string what) => OpenLutWorkspace?.Invoke(what);

    [RelayCommand]
    private void OpenProfiler() => OpenDisplayProfiler?.Invoke();

    [RelayCommand]
    private void OpenMeterProfiles() => OpenMeterProfiler?.Invoke();

    /// <summary>The Meter profile summary: what can be imported, and for the chosen display type.</summary>
    public string MeterProfileSummary => "Import CCSS, CCMX, TI3, EDR or spectral CSV files and manage custom profiles"
        + (SelectedDisplayType is { } t ? " (for " + t.Label.Split(": ").Last() + ")." : ".");

    /// <summary>What the chosen meter cannot do with the display type list (SpyderX), or empty.</summary>
    public string MeterCapabilityNote =>
        Tpgc.Meters.SpotreadCommandLine.IsSpyderX(SelectedMeter?.Instrument?.UsbId)
            ? "Refresh is automatic (SpyderX native); a manual refresh override is not supported."
            : "";

    partial void OnSelectedMeterChanged(MeterChoice? value)
    {
        OnPropertyChanged(nameof(MeterCapabilityNote));
        // The profile list depends on the meter (SpyderX: no CCSS; CCMX made for another meter).
        if (DisplayTypeChoices.Count > 0 && !_selectingRequestedMeter) LoadCorrectionChoices(SelectedCorrection?.Key ?? "");
    }

    /// <summary>True while the profile list selects the meter a new CCMX was made for.</summary>
    private bool _selectingRequestedMeter;
}
