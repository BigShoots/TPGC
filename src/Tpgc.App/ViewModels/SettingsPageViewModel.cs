using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

public partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;

    public SettingsPageViewModel(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        DataFolder = AppPaths.DataDirectory;
        var patchGenerator = AppPaths.PatchGeneratorExecutable;
        PatchGeneratorText = patchGenerator is null ? "Missing from this installation" : Path.GetDirectoryName(patchGenerator) ?? patchGenerator;
        var argyll = AppPaths.ArgyllDirectory;
        ArgyllText = argyll ?? "Missing from this installation";
        LoadInterface();
    }

    public override string Title => "Preferences";
    public override string Icon => Icons.Gear;

    public string Version => typeof(SettingsPageViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
    public string DataFolder { get; }
    public string PatchGeneratorText { get; }
    public string ArgyllText { get; }

    [ObservableProperty]
    public partial string SavedText { get; set; } = "";

    public IReadOnlyList<KeyChoice> ZoomChoices { get; } =
    [
        new("75%", "0.75"), new("80%", "0.8"), new("90%", "0.9"), new("100%", "1"), new("110%", "1.1"), new("125%", "1.25"),
    ];

    /// <summary>Scale of the whole interface.</summary>
    [ObservableProperty]
    public partial KeyChoice? SelectedZoom { get; set; }

    public IReadOnlyList<KeyChoice> ThemeChoices { get; } = [new("Dark", ThemeService.Dark), new("Light", ThemeService.Light)];

    /// <summary>Dark or light colours for every window and chart.</summary>
    [ObservableProperty]
    public partial KeyChoice? SelectedTheme { get; set; }

    /// <summary>Calibration charts dim all but the patch selected by hand.</summary>
    [ObservableProperty]
    public partial bool ChartFocus { get; set; }

    private bool _loading;

    private void LoadInterface()
    {
        _loading = true;
        var zoom = _settings.InterfaceZoom.ToString("0.##", CultureInfo.InvariantCulture);
        SelectedZoom = ZoomChoices.FirstOrDefault(c => c.Key == zoom) ?? ZoomChoices.First(c => c.Key == "1");
        ChartFocus = _settings.ChartFocus;
        SelectedTheme = ThemeChoices.First(c => c.Key == ThemeService.Normalize(_settings.Theme));
        _loading = false;
    }

    partial void OnSelectedZoomChanged(KeyChoice? value)
    {
        if (_loading || value is null) return;
        _settings.InterfaceZoom = double.Parse(value.Key, CultureInfo.InvariantCulture);
        UiPreferences.SetZoom(_settings.InterfaceZoom);
        SaveInterface();
    }

    partial void OnSelectedThemeChanged(KeyChoice? value)
    {
        if (_loading || value is null) return;
        _settings.Theme = value.Key;
        ThemeService.Apply(value.Key);
        SaveInterface();
    }

    partial void OnChartFocusChanged(bool value)
    {
        if (_loading) return;
        _settings.ChartFocus = value;
        SaveInterface();
    }

    private void SaveInterface()
    {
        try
        {
            _store.Save(_settings);
            SavedText = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SavedText = $"The settings could not be saved: {error.Message}";
        }
        UiPreferences.Raise();
    }

    /// <summary>Opens the folder that holds settings, sessions and pairing keys.</summary>
    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = DataFolder, UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SavedText = $"The folder could not be opened: {error.Message}";
        }
    }
}
