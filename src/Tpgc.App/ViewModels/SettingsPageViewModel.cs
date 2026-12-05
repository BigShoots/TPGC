using System;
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
    private readonly bool _loading;

    public SettingsPageViewModel(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
        _loading = true;
        PatchWindowPercent = settings.PatchWindowPercent;
        SettleMilliseconds = settings.SettleMilliseconds;
        _loading = false;
        DataFolder = AppPaths.DataDirectory;
        var patchGenerator = AppPaths.PatchGeneratorExecutable;
        PatchGeneratorText = patchGenerator is null ? "Missing from this installation" : Path.GetDirectoryName(patchGenerator) ?? patchGenerator;
        var argyll = AppPaths.ArgyllDirectory;
        ArgyllText = argyll ?? "Missing from this installation";
    }

    public override string Title => "Preferences";
    public override string Icon => Icons.Gear;

    public string Version => typeof(SettingsPageViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
    public string DataFolder { get; }
    public string PatchGeneratorText { get; }
    public string ArgyllText { get; }

    [ObservableProperty]
    public partial int PatchWindowPercent { get; set; }

    [ObservableProperty]
    public partial int SettleMilliseconds { get; set; }

    [ObservableProperty]
    public partial string SavedText { get; set; } = "";

    partial void OnPatchWindowPercentChanged(int value) => Save();

    partial void OnSettleMillisecondsChanged(int value) => Save();

    private void Save()
    {
        // Values copied in from the saved settings are not a change to save.
        if (_loading) return;
        SaveNow();
    }

    private void SaveNow()
    {
        _settings.PatchWindowPercent = Math.Clamp(PatchWindowPercent, 1, 100);
        _settings.SettleMilliseconds = Math.Clamp(SettleMilliseconds, 0, 30000);
        try
        {
            _store.Save(_settings);
            SavedText = "Saved.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SavedText = $"The settings could not be saved: {error.Message}";
        }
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
