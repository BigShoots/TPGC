using System;
using System.Linq;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;

namespace Tpgc.App.ViewModels;

public partial class CalibrationPageViewModel
{
    private bool _generatorHooked;
    private PGeneratorRemoteGenerator? _patchFormatDevice;
    private (SignalRange Range, int BitDepth, bool Absolute)? _thumbnailFormat;

    /// <summary>Opens the Pattern Generator window (set by the main view model).</summary>
    public Action? OpenGeneratorWindow { get; set; }

    /// <summary>Called after this page wrote measurement options (patch size, insertion) straight to the settings.</summary>
    public Action? MeasurementSettingsWritten { get; set; }

    /// <summary>Where calibration patches go, for the Calibration card.</summary>
    [ObservableProperty]
    public partial string PatchGeneratorText { get; set; } = "";

    [ObservableProperty]
    public partial bool PatchGeneratorMissing { get; set; }

    private void HookGenerator()
    {
        if (_generatorHooked) return;
        _generatorHooked = true;
        if (_lg is not null)
            _lg.Changed += () => Dispatcher.UIThread.Post(() =>
            {
                if (!AutoCalShowsDv) return;
                DvRangeStatus = "";
                OnPropertyChanged(nameof(DvRangeSummary));
                RefreshThumbnailFormat();
            });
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
        if (AutoCalShowsDv)
        {
            // The TV's own patterns and an HDMI source have their own Dolby Vision range.
            DvRangeStatus = "";
            OnPropertyChanged(nameof(DvRangeSummary));
        }

        var device = current as PGeneratorRemoteGenerator;
        if (_patchFormatDevice != device)
        {
            if (_patchFormatDevice is not null) _patchFormatDevice.PatchFormatChanged -= QueuePatchFormatRefresh;
            _patchFormatDevice = device;
            if (device is not null) device.PatchFormatChanged += QueuePatchFormatRefresh;
        }
        RefreshThumbnailFormat();
        RefreshProfileHandlingGenerator();
    }

    private void QueuePatchFormatRefresh() => Dispatcher.UIThread.Post(RefreshThumbnailFormat);

    partial void OnIsBusyChanged(bool value)
    {
        // Every meter action of this page runs under IsBusy; Output Signal asks before applying under one.
        Tpgc.Calibration.Runner.MeasurementActivity.Shared.Set("calibration", value, "Calibration", StopMeasuring);
        if (!value) RefreshThumbnailFormat();
    }

    /// <summary>Asks whatever this page is measuring to stop: a series or continuous read, Auto Cal, Shadow Fix.</summary>
    private void StopMeasuring()
    {
        _luminanceCts?.Cancel();
        if (_fullSeriesRunning) _fullStopRequested = true;
        _wizardCts?.Cancel();
        _shadowCts?.Cancel();
        if (CanStopRun()) StopRun();
        else _run?.Cancel();
    }

    internal void RefreshThumbnailFormat()
    {
        if (IsBusy || WizardIsRunning || _thumbnailFormat is null || _thumbnailFormat == (SeriesRange, SeriesBitDepth, DvAbsoluteOutput)) return;
        if (Signal == SignalMode.DolbyVision) RefreshColorChoices();

        var selected = Thumbs.Where(thumb => thumb.IsSelected).Select(thumb => thumb.Index).ToHashSet();
        int? anchor = _thumbAnchor?.Index;
        if (_wizardChartSeries is not null) ClearAutoCalChartSeries();
        else RebuildThumbs();
        foreach (var thumb in Thumbs)
        {
            thumb.IsSelected = selected.Contains(thumb.Index);
            if (thumb.Index == anchor) _thumbAnchor = thumb;
        }
        SelectionChanged();
    }

    [RelayCommand]
    private void ChangePatchGenerator() => OpenGeneratorWindow?.Invoke();

    /// <summary>Opens the 3D LUT lattice editor from the custom series manager.</summary>
    public Action? OpenLatticeEditor { get; set; }

    /// <summary>Opens the Meter Profiling workspace, the CCSS/CCMX editor (set by the main view model).</summary>
    public Action? OpenMeterProfiler { get; set; }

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
