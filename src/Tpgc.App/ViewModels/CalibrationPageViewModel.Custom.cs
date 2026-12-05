using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

// Custom Series of the PGenerator+ meter card: both series drop-downs offer "Custom Series..." to
// open the manager, and a loaded custom series appears in its drop-down as "Custom Series" with its
// name shown beneath. The series are kept in the settings in the PGenerator+ store format.
public partial class CalibrationPageViewModel
{
    /// <summary>Drop-down key that opens the manager instead of selecting a series.</summary>
    public const string CustomManagerKey = "custom-manager";

    private const string CustomKeyPrefix = "custom:";

    private CustomSeriesLibrary? _customLibraryCache;

    // A series loaded from the manager with "Show all" (or the saved selection at start-up) stays
    // offered even when it is for another mode or range, until the signal changes.
    private int? _pinnedCustomId;

    private CustomSeriesLibrary CustomLibrary => _customLibraryCache ??= CustomSeriesLibrary.Load(_settings.CustomSeriesJson);

    /// <summary>Opens the Custom Series manager as a dialog.</summary>
    public Func<CustomSeriesManagerViewModel, Task>? ShowCustomSeriesManager { get; set; }

    [ObservableProperty]
    public partial string LoadedCustomGreyName { get; set; } = "";

    [ObservableProperty]
    public partial string LoadedCustomColorName { get; set; } = "";

    public bool ShowLoadedCustomGrey => IsGreyscaleTab && LoadedCustomGreyName.Length > 0;
    public bool ShowLoadedCustomColor => IsColorTab && LoadedCustomColorName.Length > 0;

    partial void OnLoadedCustomGreyNameChanged(string value) => OnPropertyChanged(nameof(ShowLoadedCustomGrey));
    partial void OnLoadedCustomColorNameChanged(string value) => OnPropertyChanged(nameof(ShowLoadedCustomColor));

    partial void OnSeriesTabChanged(int oldValue, int newValue)
    {
        OnPropertyChanged(nameof(ShowLoadedCustomGrey));
        OnPropertyChanged(nameof(ShowLoadedCustomColor));
        OnPropertyChanged(nameof(IsLutTab));
        OnPropertyChanged(nameof(IsProfilerTab));
        OnPropertyChanged(nameof(IsMeasureTab));
        OnPropertyChanged(nameof(IsAutoCalTab));
    }

    /// <summary>Signal mode key of the custom series store for the selected signal.</summary>
    private string CustomModeKey => CustomSeriesKeys.Mode(Signal);

    /// <summary>Range key of the output: the code range series are sent in for the selected signal.</summary>
    private string CustomRangeKey => CustomSeriesKeys.Range(SignalOptions().Range);

    private static string CustomKey(int id) => CustomKeyPrefix + id.ToString(CultureInfo.InvariantCulture);

    private static bool IsCustomKey(string? key) => key is not null && key.StartsWith(CustomKeyPrefix, StringComparison.Ordinal);

    /// <summary>The custom series a drop-down key stands for, or null.</summary>
    private CustomPatchSeries? CustomSeriesFor(string? key) =>
        IsCustomKey(key) && int.TryParse(key![CustomKeyPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            ? CustomLibrary.ById(id)
            : null;

    /// <summary>
    /// Puts the custom entries at the top of a series list: the series of <paramref name="keep"/>
    /// when it is a custom one that can be offered, then "Custom Series...".
    /// </summary>
    private void AddCustomChoices(ObservableCollection<KeyChoice> list, CustomSeriesCategory category, string? keep)
    {
        if (CustomSeriesFor(keep) is { } series && series.Category == category
            && (series.Matches(CustomModeKey, CustomRangeKey) || series.Id == _pinnedCustomId || _loadingTargets))
        {
            list.Add(new KeyChoice("Custom Series", CustomKey(series.Id)));
        }
        list.Add(new KeyChoice("Custom Series...", CustomManagerKey));
    }

    /// <summary>Shows the name of the loaded custom series under each drop-down.</summary>
    private void UpdateLoadedCustomNames()
    {
        LoadedCustomGreyName = CustomSeriesFor(SelectedGreyscale?.Key)?.Name ?? "";
        LoadedCustomColorName = CustomSeriesFor(SelectedColor?.Key)?.Name ?? "";
    }

    /// <summary>
    /// A drop-down was set to "Custom Series...": puts the previous series back and opens the
    /// manager for that drop-down's category. True when the change was taken over this way.
    /// </summary>
    private bool InterceptCustomManager(KeyChoice? value, bool color)
    {
        if (value?.Key != CustomManagerKey) return false;
        var previous = color ? _settings.ColorSeries : _settings.GreyscaleSeries;
        Dispatcher.UIThread.Post(async () =>
        {
            var list = color ? ColorChoices : GreyscaleChoices;
            var back = list.FirstOrDefault(c => c.Key == previous) ?? list.First(c => c.Key == (color ? "classic" : "21"));
            if (color) SelectedColor = back;
            else SelectedGreyscale = back;
            await OpenCustomSeriesManagerAsync(color ? CustomSeriesCategory.Color : CustomSeriesCategory.Greyscale);
        });
        return true;
    }

    /// <summary>Opens the manager for a category and follows what was changed in it.</summary>
    public async Task OpenCustomSeriesManagerAsync(CustomSeriesCategory category)
    {
        if (ShowCustomSeriesManager is null) return;
        var manager = new CustomSeriesManagerViewModel(CustomLibrary, category, CustomModeKey, CustomRangeKey, SaveCustomSeries)
        {
            PickSaveFile = PickSaveFile,
            PickOpenFile = PickOpenFile,
            LoadSeries = LoadCustomSeries,
        };
        await ShowCustomSeriesManager(manager);
        // Series may have been renamed, edited or deleted.
        RefreshSeriesChoices();
        RebuildThumbs();
        if (manager.LatticeRequested) OpenLutWorkspace?.Invoke("lattice");
    }

    private void SaveCustomSeries()
    {
        _settings.CustomSeriesJson = CustomLibrary.ToJson();
        SaveSettingsQuietly();
    }

    /// <summary>Selects a custom series in its drop-down (and tab). Returns an error, or null.</summary>
    private string? LoadCustomSeries(int id)
    {
        if (CustomLibrary.ById(id) is not { } series) return "Series not found.";
        if (series.Patches.Count == 0) return "This series has no patches.";
        _pinnedCustomId = id;
        var key = CustomKey(id);
        if (series.Category == CustomSeriesCategory.Color)
        {
            _settings.ColorSeries = key;
            RefreshColorChoices(key);
            SeriesTab = 1;
        }
        else
        {
            _settings.GreyscaleSeries = key;
            RefreshGreyscaleChoices(key);
            SeriesTab = 0;
        }
        UpdateLoadedCustomNames();
        return null;
    }

    /// <summary>
    /// Loads a 3D LUT profiling series into the Color tab: its patches become the custom colour
    /// series "3D LUT &lt;name&gt;" (replaced on the next load), so the thumbnails, charts and the
    /// RGB cube view show it. Nothing is measured, solved or uploaded. Returns an error, or null.
    /// </summary>
    public string? LoadLutSeries(MeasurementSeries series, string name)
    {
        if (IsRunningSeries || IsBusy) return "Stop the running measurement first.";
        if (series.Steps.Count == 0) return "The series has no patches.";
        if (series.Steps.Count > CustomSeriesLibrary.MaxPatches)
            return $"{series.Steps.Count:N0} patches is more than the Calibration workspace holds ({CustomSeriesLibrary.MaxPatches:N0}).";
        var patches = series.Steps.Select((step, i) =>
        {
            var p = step.Patch;
            var scale = p.InputMax > 0 ? 1023.0 / p.InputMax : 1;
            var patch = p.InputMax == 255
                ? CustomSeriesPatch.From8(step.Name, p.R, p.G, p.B)
                : CustomSeriesPatch.From10(step.Name, p.R * scale, p.G * scale, p.B * scale);
            return step.TargetChromaticity is { } t ? patch with { TargetX = t.X, TargetY = t.Y } : patch;
        }).Select((p, i) => p.Sanitized(i)).ToList();
        var title = CustomSeriesLibrary.CleanSeriesName("3D LUT " + name, "3D LUT series");
        var existing = CustomLibrary.Series.FirstOrDefault(s => s.Category == CustomSeriesCategory.Color && s.Name == title);
        var entry = new CustomPatchSeries
        {
            Name = title,
            Category = CustomSeriesCategory.Color,
            Mode = CustomModeKey,
            Range = CustomRangeKey,
            Patches = patches,
        };
        int id;
        if (existing is not null)
        {
            id = existing.Id;
            CustomLibrary.Update(entry with { Id = id });
        }
        else
        {
            id = CustomLibrary.Add(entry).Id;
        }
        SaveCustomSeries();
        if (LoadCustomSeries(id) is { } error) return error;
        RebuildThumbs();
        return null;
    }

    /// <summary>Rebuilds both series lists, keeping the selections that still exist.</summary>
    private void RefreshSeriesChoices()
    {
        RefreshGreyscaleChoices();
        RefreshColorChoices();
    }

    /// <summary>The selected custom series of the open tab with the signal applied, or null for a built-in series.</summary>
    private (SeriesOptions Options, string Label)? CurrentCustomSeries()
    {
        var key = SeriesTab == 1 ? SelectedColor?.Key : SelectedGreyscale?.Key;
        if (CustomSeriesFor(key) is not { } series) return null;
        return (SignalOptions() with { Type = SeriesType.Custom, Custom = series }, $"{SelectedSignal?.Label} {series.Name}");
    }
}
