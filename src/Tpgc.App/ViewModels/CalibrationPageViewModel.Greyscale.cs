using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

// Greyscale series settings of the PGenerator+ meter card: the 2pt levels (stimulus and the code
// it sends) and the custom greyscale values bar (use, edit, export and import per signal mode).
public partial class CalibrationPageViewModel
{
    private GreyscaleProfiles? _greyProfilesCache;
    private bool _syncingTwoPoint;

    private GreyscaleProfiles GreyProfiles => _greyProfilesCache ??= GreyscaleProfiles.Load(_settings.GreyProfilesJson);

    /// <summary>Opens the custom greyscale editor as a dialog; true when it was saved.</summary>
    public Func<GreyProfileEditorViewModel, Task<bool>>? ShowGreyEditor { get; set; }

    /// <summary>Picks a file to open: title and patterns such as "*.json".</summary>
    public Func<string, string[], Task<string?>>? PickOpenFile { get; set; }

    public bool IsTwoPoint => SeriesTab == 0 && SelectedGreyscale?.Key == "2";
    public bool ShowCustomGreyscale => SeriesTab == 0 && SelectedGreyscale?.Key is not ("2" or LgLadderKey) && !IsCustomKey(SelectedGreyscale?.Key);

    /// <summary>
    /// Key of the LG ladder series (the LG AutoCal slots: 26 in SDR, 20 in HDR10 and Dolby Vision).
    /// Manual RGB on it writes the TV's 1D LUT white balance, as the reference does.
    /// </summary>
    internal const string LgLadderKey = "lg26";

    [ObservableProperty]
    public partial double TwoPointLow { get; set; } = 30;

    [ObservableProperty]
    public partial double TwoPointHigh { get; set; } = 100;

    [ObservableProperty]
    public partial int TwoPointLowCode { get; set; }

    [ObservableProperty]
    public partial int TwoPointHighCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomGreyValuesLabel))]
    public partial bool UseCustomGreyscale { get; set; }

    public string CustomGreyValuesLabel => UseCustomGreyscale ? "Custom values (on)" : "Custom values...";

    [ObservableProperty]
    public partial string GreyProfileStatus { get; set; } = "";

    /// <summary>The highest code of the active signal, for the code boxes.</summary>
    public int CodeMax => (1 << GreyBitDepth) - 1;

    private int GreyBitDepth => SeriesBitDepth;
    private bool GreyLimited => SeriesRange == SignalRange.Limited;

    /// <summary>The signal-mode key of the profile file, in the PGenerator+ form.</summary>
    public string GreyModeSignature =>
        $"{SignalKey(Signal)}|fmt:0|bpc:{GreyBitDepth}|range:{(GreyLimited ? 1 : 2)}";

    public string GreyModeLabel => GreyProfiles.ApplyToAllModes
        ? "All modes"
        : $"{SelectedSignal?.Label ?? "SDR"} · RGB · {GreyBitDepth}-bit · {(GreyLimited ? "Limited" : "Full")}";

    private static string SignalKey(SignalMode mode) => mode switch
    {
        SignalMode.Hdr10 => "hdr10",
        SignalMode.Hlg => "hlg",
        SignalMode.DolbyVision => "dv",
        _ => "sdr",
    };

    private void LoadGreyOptions()
    {
        _syncingTwoPoint = true;
        TwoPointLow = Math.Clamp(_settings.TwoPointLow, 0, 99);
        TwoPointHigh = Math.Clamp(_settings.TwoPointHigh, 1, 100);
        _syncingTwoPoint = false;
        RefreshGreyOptions();
        RebuildThumbs();
    }

    /// <summary>Follows a change of signal, series or tab: codes, mode label and the custom switch.</summary>
    private void RefreshGreyOptions()
    {
        _syncingTwoPoint = true;
        TwoPointLowCode = CodeFor(TwoPointLow);
        TwoPointHighCode = CodeFor(TwoPointHigh);
        _syncingTwoPoint = false;
        UseCustomGreyscaleLoaded(GreyProfiles.IsEnabled(GreyProfiles.ActiveKey(GreyModeSignature)));
        OnPropertyChanged(nameof(IsTwoPoint));
        OnPropertyChanged(nameof(ShowCustomGreyscale));
        OnPropertyChanged(nameof(GreyModeLabel));
        OnPropertyChanged(nameof(CodeMax));
    }

    private bool _loadingCustomGrey;

    private void UseCustomGreyscaleLoaded(bool value)
    {
        _loadingCustomGrey = true;
        UseCustomGreyscale = value;
        _loadingCustomGrey = false;
    }

    private (int Min, int Max) CodeRange()
    {
        var shift = GreyBitDepth - 8;
        return GreyLimited ? (16 << shift, 235 << shift) : (0, CodeMax);
    }

    private int CodeFor(double percent)
    {
        var (min, max) = CodeRange();
        return (int)Math.Round(min + Math.Clamp(percent, 0, 100) / 100 * (max - min), MidpointRounding.AwayFromZero);
    }

    private double PercentFor(int code)
    {
        var (min, max) = CodeRange();
        return Math.Round(Math.Clamp((code - min) * 100.0 / (max - min), 0, 100), 1);
    }

    partial void OnTwoPointLowChanged(double value)
    {
        if (_syncingTwoPoint) return;
        _syncingTwoPoint = true;
        TwoPointLowCode = CodeFor(value);
        _syncingTwoPoint = false;
        SaveTwoPoint();
    }

    partial void OnTwoPointHighChanged(double value)
    {
        if (_syncingTwoPoint) return;
        _syncingTwoPoint = true;
        TwoPointHighCode = CodeFor(value);
        _syncingTwoPoint = false;
        SaveTwoPoint();
    }

    partial void OnTwoPointLowCodeChanged(int value)
    {
        if (_syncingTwoPoint) return;
        _syncingTwoPoint = true;
        TwoPointLow = Math.Min(99, PercentFor(value));
        _syncingTwoPoint = false;
        SaveTwoPoint();
    }

    partial void OnTwoPointHighCodeChanged(int value)
    {
        if (_syncingTwoPoint) return;
        _syncingTwoPoint = true;
        TwoPointHigh = Math.Max(1, PercentFor(value));
        _syncingTwoPoint = false;
        SaveTwoPoint();
    }

    private void SaveTwoPoint()
    {
        if (_loadingTargets) return;
        _settings.TwoPointLow = TwoPointLow;
        _settings.TwoPointHigh = TwoPointHigh;
        SaveSettingsQuietly();
        RebuildThumbs();
        UpdateTwoPointResults(_greyReport);
    }

    partial void OnUseCustomGreyscaleChanged(bool value)
    {
        if (_loadingCustomGrey) return;
        GreyProfiles.SetEnabled(GreyProfiles.ActiveKey(GreyModeSignature), value);
        SaveGreyProfiles();
        RebuildThumbs();
    }

    private void SaveGreyProfiles()
    {
        _settings.GreyProfilesJson = GreyProfiles.ToJson();
        SaveSettingsQuietly();
        OnPropertyChanged(nameof(GreyModeLabel));
    }

    private void SaveSettingsQuietly()
    {
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GreyProfileStatus = $"The settings could not be saved: {error.Message}";
        }
    }

    /// <summary>The points of the greyscale series in use: 11, 21, 30 or 101.</summary>
    private int GreyPoints() => SelectedGreyscale?.Key switch
    {
        "11" => 11,
        "30" => 30,
        "101" => 101,
        _ => 21,
    };

    private IReadOnlyList<double> SlotsFor(int points) => SeriesBuilder.GreyscaleSlots(SignalOptions() with
    {
        Type = SeriesType.Greyscale,
        Greyscale = points switch { 11 => GreyscaleSet.Points11, 30 => GreyscaleSet.Points30, 101 => GreyscaleSet.Points101, _ => GreyscaleSet.Points21 },
    });

    /// <summary>Adds the 2pt levels and the custom greyscale values to a greyscale series.</summary>
    private SeriesOptions WithGreyOptions(SeriesOptions options)
    {
        options = options with { TwoPointLow = TwoPointLow, TwoPointHigh = TwoPointHigh };
        // The two-point levels and the LG ladder have fixed slots: no custom values apply.
        if (options.Greyscale is GreyscaleSet.TwoPoint or GreyscaleSet.Lg26) return options;
        var key = GreyProfiles.ActiveKey(GreyModeSignature);
        if (!GreyProfiles.IsEnabled(key)) return options;
        var points = GreyPoints();
        var slots = SeriesBuilder.GreyscaleSlots(options);
        var entries = GreyProfiles.Entries(key, points, slots);
        options = options with { CustomStimulus = entries.Select(e => e.Stimulus).ToList() };
        if (entries.Any(e => e.HasChannelValues))
        {
            options = options with
            {
                CustomStimulusR = entries.Select(e => e.R).ToList(),
                CustomStimulusG = entries.Select(e => e.G).ToList(),
                CustomStimulusB = entries.Select(e => e.B).ToList(),
            };
        }
        return options;
    }

    [RelayCommand]
    private async Task EditGreyValuesAsync()
    {
        if (ShowGreyEditor is null) return;
        var editor = new GreyProfileEditorViewModel(GreyProfiles, GreyModeSignature, GreyModeLabel,
            GreyPoints() == 11 ? 11 : 21, SlotsFor);
        if (await ShowGreyEditor(editor))
        {
            SaveGreyProfiles();
            RefreshGreyOptions();
            RebuildThumbs();
            GreyProfileStatus = "Custom greyscale values saved.";
        }
    }

    [RelayCommand]
    private async Task ExportGreyProfileAsync()
    {
        if (PickSaveFile is null) return;
        var path = await PickSaveFile("pgenerator-greyscale-profile.json", ".json");
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            await File.WriteAllTextAsync(path, GreyProfiles.ToJson());
            GreyProfileStatus = $"Exported to {Path.GetFileName(path)}.";
            Tpgc.App.Services.Toasts.Show(GreyProfileStatus);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GreyProfileStatus = $"The file could not be written: {error.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportGreyProfileAsync()
    {
        if (PickOpenFile is null) return;
        var path = await PickOpenFile("Import greyscale profile", ["*.json"]);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            _greyProfilesCache = GreyscaleProfiles.Parse(await File.ReadAllTextAsync(path));
            SaveGreyProfiles();
            RefreshGreyOptions();
            GreyProfileStatus = "Greyscale profile imported.";
        }
        catch (FormatException error)
        {
            GreyProfileStatus = $"Not a greyscale profile file: {error.Message}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GreyProfileStatus = $"The file could not be read: {error.Message}";
        }
    }
}

/// <summary>One row of the custom greyscale editor: the labelled step and the stimulus sent for it.</summary>
public sealed partial class GreyEditRow(double slot, double stimulus) : ObservableObject
{
    public double Slot { get; } = slot;
    public string Step => GreyscaleProfiles.SlotKey(Slot) + "%";
    public string Default => GreyscaleProfiles.SlotKey(Slot) + "%";

    [ObservableProperty]
    public partial double Stimulus { get; set; } = stimulus;
}

/// <summary>The Custom Greyscale Values dialog: 11 or 21 points, for this mode or for all modes.</summary>
public sealed partial class GreyProfileEditorViewModel : ObservableObject
{
    private readonly GreyscaleProfiles _profiles;
    private readonly string _signature;
    private readonly Func<int, IReadOnlyList<double>> _slots;

    public GreyProfileEditorViewModel(GreyscaleProfiles profiles, string signature, string modeLabel, int points,
        Func<int, IReadOnlyList<double>> slots)
    {
        _profiles = profiles;
        _signature = signature;
        _slots = slots;
        ModeLabel = modeLabel;
        ApplyToAllModes = profiles.ApplyToAllModes;
        Points = points;
        Load();
    }

    public string ModeLabel { get; }

    public System.Collections.ObjectModel.ObservableCollection<GreyEditRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is11), nameof(Is21))]
    public partial int Points { get; set; }

    public bool Is11 => Points == 11;
    public bool Is21 => Points == 21;

    [ObservableProperty]
    public partial bool ApplyToAllModes { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    private string Key => ApplyToAllModes ? GreyscaleProfiles.AllModes : _signature;

    partial void OnPointsChanged(int value) => Load();
    partial void OnApplyToAllModesChanged(bool value) => Load();

    [RelayCommand]
    private void SetPoints(string points) => Points = points == "11" ? 11 : 21;

    private void Load()
    {
        Rows.Clear();
        var slots = _slots(Points);
        foreach (var entry in _profiles.Entries(Key, Points, slots)) Rows.Add(new GreyEditRow(entry.Slot, entry.Stimulus));
        ErrorText = "";
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        foreach (var row in Rows) row.Stimulus = row.Slot;
        ErrorText = "";
    }

    /// <summary>Stores the values; false (with a message) when they go down from one step to the next.</summary>
    public bool Save()
    {
        var values = Rows.Select(r => Math.Clamp(double.IsFinite(r.Stimulus) ? r.Stimulus : r.Slot, 0, 100)).ToList();
        for (var i = 1; i < values.Count; i++)
        {
            if (values[i] < values[i - 1])
            {
                ErrorText = $"Values must go up from one step to the next ({Rows[i].Step} is below {Rows[i - 1].Step}).";
                return false;
            }
        }
        _profiles.ApplyToAllModes = ApplyToAllModes;
        _profiles.Save(Key, Points, Rows.Select(r => r.Slot).ToList(), values);
        return true;
    }
}
