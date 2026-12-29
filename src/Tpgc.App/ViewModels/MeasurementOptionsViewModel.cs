using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.Core.Meters;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

/// <summary>
/// How patches are shown and read during a series: patch size, delays, the meter's refresh rate,
/// observer and AIO mode, the low-light integration, pattern insertion, the stabilization patch and
/// the finish beep. Every change is saved at once and used by the next run; a connected meter restarts
/// for a new refresh rate, observer or AIO option.
/// </summary>
public partial class MeasurementOptionsViewModel : PageViewModel
{
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private bool _loading;

    public MeasurementOptionsViewModel(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        Reload();
    }

    /// <summary>
    /// Shows the saved options again, without saving: for options other pages wrote straight to the settings
    /// (the display technology and the setup wizard on the Calibration tab, Display Profiling), so a later
    /// change here does not save the old values back.
    /// </summary>
    public void Reload()
    {
        var settings = _settings;
        _loading = true;
        PatchWindowPercent = SavedPatchSize();
        MeterDelaySeconds = settings.SettleMilliseconds / 1000.0;
        PatternDelaySeconds = settings.PatternDelayMilliseconds / 1000.0;
        // Stored as the PGenerator web page stores it: "" is Match Display (the default), "auto" the meter's own detection.
        RefreshRate = RefreshChoices.FirstOrDefault(c => c.Key == (settings.MeterRefreshRate ?? "").Trim())
            ?? RefreshChoices.First(c => c.Key == MeterRefreshSetting.MatchDisplay);
        Observer = ObserverChoices.FirstOrDefault(c => c.Key == settings.MeterObserver) ?? ObserverChoices[0];
        LowLightEnabled = settings.LowLightEnabled;
        LowLightSamples = SampleChoices.FirstOrDefault(c => c.Value == settings.LowLightSamples) ?? SampleChoices[1];
        LowLightTrigger = settings.LowLightTrigger;
        DisableAio = settings.MeterDisableAio;
        PatternInsertion = settings.PatternInsertion;
        TimeInsertEnabled = settings.TimeInsertEnabled;
        TimeInsertSecondsSdr = settings.TimeInsertSecondsSdr;
        TimeInsertSecondsHdr = settings.TimeInsertSecondsHdr;
        TimeInsertDuration = settings.TimeInsertDurationSeconds;
        TimeInsertLevel = settings.TimeInsertLevel;
        PatchInsertEnabledSdr = settings.PatchInsertEnabledSdr;
        PatchInsertEnabledHdr = settings.PatchInsertEnabledHdr;
        PatchInsertEvery = settings.PatchInsertEvery;
        PatchInsertDuration = settings.PatchInsertDurationSeconds;
        PatchInsertLevel = settings.PatchInsertLevel;
        StabilizationEnabled = settings.StabilizationEnabled;
        StabilizationStimulus = settings.StabilizationStimulus;
        StabilizationMeasurementOnly = settings.StabilizationMeasurementOnly;
        StabilizationWindow = (settings.StabilizationAplPreset > 0 ? PatchSizeChoices.FirstOrDefault(c => c.Value == AplCode + settings.StabilizationAplPreset) : null)
            ?? WindowChoices.FirstOrDefault(c => c.Value == settings.StabilizationWindowPercent) ?? WindowChoices[^1];
        SeriesBeep = settings.SeriesBeep;
        KeepSeriesChartData = settings.KeepSeriesChartData;
        _loading = false;
    }

    // The custom size is any window from 1 to 100 % on black, typed in beside the drop-down.
    private const int CustomCode = -1;

    private IntChoice SavedPatchSize()
    {
        CustomPatchPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100);
        if (_settings.PatchAplPreset > 0 && PatchSizeChoices.FirstOrDefault(c => c.Value == AplCode + _settings.PatchAplPreset) is { } apl) return apl;
        return MeasurementPatchSizeChoices.FirstOrDefault(c => c.Value == _settings.PatchWindowPercent)
            ?? MeasurementPatchSizeChoices.First(c => c.Value == CustomCode);
    }

    /// <summary>The measurement patch sizes: the standard windows, the APL presets and a custom window.</summary>
    public IReadOnlyList<IntChoice> MeasurementPatchSizeChoices => field ??= [.. PatchSizeChoices, new("Custom size", CustomCode)];

    /// <summary>The window, in percent of the screen, used when the patch size is Custom size.</summary>
    [ObservableProperty] public partial int CustomPatchPercent { get; set; } = 10;

    public bool IsCustomPatchSize => PatchWindowPercent?.Value == CustomCode;

    partial void OnPatchWindowPercentChanged(IntChoice? value) => OnPropertyChanged(nameof(IsCustomPatchSize));

    public override string Title => "Measurement Options";
    public override string Icon => Icons.Gear;

    public IReadOnlyList<IntChoice> WindowChoices { get; } =
    [
        new("2% window", 2), new("5% window", 5), new("10% window", 10), new("18% window", 18),
        new("25% window", 25), new("50% window", 50), new("75% window", 75), new("100% full field", 100),
    ];

    // APL presets are coded as 1000 + APL: 5 % and 10 % are the window on black, 18 % and up a
    // 10 % window on a grey surround that keeps the average picture level constant.
    private const int AplCode = 1000;

    /// <summary>The measurement patch sizes: the windows, then the APL presets.</summary>
    public IReadOnlyList<IntChoice> PatchSizeChoices { get; } =
    [
        new("2% window", 2), new("5% window", 5), new("10% window", 10), new("18% window", 18),
        new("25% window", 25), new("50% window", 50), new("75% window", 75), new("100% full field", 100),
        new("5% APL (window on black)", AplCode + 5), new("10% APL (window on black)", AplCode + 10),
        new("18% APL (window on grey)", AplCode + 18), new("25% APL (window on grey)", AplCode + 25),
        new("50% APL (window on grey)", AplCode + 50),
    ];

    public IReadOnlyList<KeyChoice> RefreshChoices { get; } =
    [
        new("Auto (meter detects)", MeterRefreshSetting.Auto), new("Match display (default)", MeterRefreshSetting.MatchDisplay), new("23.976 Hz", "23.976"), new("24 Hz", "24"), new("25 Hz", "25"),
        new("29.97 Hz", "29.97"), new("30 Hz", "30"), new("50 Hz", "50"), new("59.94 Hz", "59.94"),
        new("60 Hz", "60"), new("100 Hz", "100"), new("120 Hz", "120"),
    ];

    /// <summary>Observers spotread accepts. Colorimeters always use the standard observer.</summary>
    public IReadOnlyList<KeyChoice> ObserverChoices { get; } =
    [
        new("CIE 1931 2° (standard)", "1931_2"), new("CIE 1964 10°", "1964_10"),
        new("CIE 170-2 (2015) 2°", "2015_2"), new("CIE 170-2 (2015) 10°", "2015_10"),
    ];

    /// <summary>The averaging modes of the Low Light Handler, saved as their number of reads (2, 3, 5).</summary>
    public IReadOnlyList<IntChoice> SampleChoices { get; } = [new("2 reads (a)", 2), new("3 reads (aa)", 3), new("5 reads (aaa)", 5)];

    [ObservableProperty] public partial IntChoice? PatchWindowPercent { get; set; }
    [ObservableProperty] public partial double MeterDelaySeconds { get; set; }
    [ObservableProperty] public partial double PatternDelaySeconds { get; set; }
    [ObservableProperty] public partial KeyChoice? RefreshRate { get; set; }
    [ObservableProperty] public partial KeyChoice? Observer { get; set; }
    [ObservableProperty] public partial bool LowLightEnabled { get; set; }
    [ObservableProperty] public partial IntChoice? LowLightSamples { get; set; }
    [ObservableProperty] public partial double LowLightTrigger { get; set; }
    [ObservableProperty] public partial bool DisableAio { get; set; }
    [ObservableProperty] public partial bool PatternInsertion { get; set; }
    [ObservableProperty] public partial bool TimeInsertEnabled { get; set; }
    [ObservableProperty] public partial double TimeInsertSecondsSdr { get; set; }
    [ObservableProperty] public partial double TimeInsertSecondsHdr { get; set; }
    [ObservableProperty] public partial double TimeInsertDuration { get; set; }
    [ObservableProperty] public partial double TimeInsertLevel { get; set; }
    [ObservableProperty] public partial bool PatchInsertEnabledSdr { get; set; }
    [ObservableProperty] public partial bool PatchInsertEnabledHdr { get; set; }
    [ObservableProperty] public partial int PatchInsertEvery { get; set; }
    [ObservableProperty] public partial double PatchInsertDuration { get; set; }
    [ObservableProperty] public partial double PatchInsertLevel { get; set; }
    [ObservableProperty] public partial bool StabilizationEnabled { get; set; }
    [ObservableProperty] public partial double StabilizationStimulus { get; set; }
    [ObservableProperty] public partial bool StabilizationMeasurementOnly { get; set; }
    [ObservableProperty] public partial IntChoice? StabilizationWindow { get; set; }
    [ObservableProperty] public partial bool SeriesBeep { get; set; }
    [ObservableProperty] public partial bool KeepSeriesChartData { get; set; }
    [ObservableProperty] public partial string SavedText { get; set; } = "";

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName == nameof(SavedText)) return;
        Save();
    }

    /// <summary>Raised when the refresh rate, observer or AIO option changes: the meter session depends on them.</summary>
    public event Action? MeterSessionOptionsChanged;

    private void Save()
    {
        var session = (_settings.MeterRefreshRate, _settings.MeterObserver, _settings.MeterDisableAio);
        var size = PatchWindowPercent?.Value ?? 10;
        if (size == CustomCode) size = Math.Clamp(CustomPatchPercent, 1, 100);
        _settings.PatchAplPreset = size > AplCode ? size - AplCode : 0;
        // 5 % and 10 % APL are that window on black; the grey-surround presets use a 10 % window.
        _settings.PatchWindowPercent = size > AplCode ? size - AplCode <= 10 ? size - AplCode : 10 : size;
        _settings.SettleMilliseconds = (int)Math.Round(Math.Clamp(MeterDelaySeconds, 0, 30) * 1000);
        _settings.PatternDelayMilliseconds = (int)Math.Round(Math.Clamp(PatternDelaySeconds, 0, AppSettings.MaxPatternDelayMilliseconds / 1000.0) * 1000);
        _settings.MeterRefreshRate = RefreshRate?.Key ?? "";
        _settings.MeterObserver = Observer?.Key ?? "1931_2";
        _settings.LowLightEnabled = LowLightEnabled;
        _settings.LowLightSamples = LowLightSamples?.Value ?? 3;
        _settings.LowLightTrigger = Math.Clamp(LowLightTrigger, 0.1, 1000);
        _settings.MeterDisableAio = DisableAio;
        _settings.PatternInsertion = PatternInsertion;
        _settings.TimeInsertEnabled = TimeInsertEnabled;
        _settings.TimeInsertSecondsSdr = Math.Clamp(TimeInsertSecondsSdr, 1, 3600);
        _settings.TimeInsertSecondsHdr = Math.Clamp(TimeInsertSecondsHdr, 1, 3600);
        _settings.TimeInsertDurationSeconds = Math.Clamp(TimeInsertDuration, 0, 600);
        _settings.TimeInsertLevel = Math.Clamp(TimeInsertLevel, 0, 100);
        _settings.PatchInsertEnabledSdr = PatchInsertEnabledSdr;
        _settings.PatchInsertEnabledHdr = PatchInsertEnabledHdr;
        _settings.PatchInsertEvery = Math.Clamp(PatchInsertEvery, 1, 999);
        _settings.PatchInsertDurationSeconds = Math.Clamp(PatchInsertDuration, 0, 600);
        _settings.PatchInsertLevel = Math.Clamp(PatchInsertLevel, 0, 100);
        _settings.StabilizationEnabled = StabilizationEnabled;
        _settings.StabilizationStimulus = Math.Clamp(StabilizationStimulus, 0, 100);
        var stabilization = StabilizationWindow?.Value ?? 100;
        _settings.StabilizationAplPreset = stabilization > AplCode ? stabilization - AplCode : 0;
        _settings.StabilizationWindowPercent = stabilization > AplCode ? stabilization - AplCode <= 10 ? stabilization - AplCode : 10 : stabilization;
        _settings.StabilizationMeasurementOnly = StabilizationMeasurementOnly;
        _settings.SeriesBeep = SeriesBeep;
        _settings.KeepSeriesChartData = KeepSeriesChartData;
        try
        {
            _store.Save(_settings);
            SavedText = "Saved. The next run uses these options.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SavedText = $"The settings could not be saved: {error.Message}";
        }
        if (session != (_settings.MeterRefreshRate, _settings.MeterObserver, _settings.MeterDisableAio)) MeterSessionOptionsChanged?.Invoke();
    }
}
