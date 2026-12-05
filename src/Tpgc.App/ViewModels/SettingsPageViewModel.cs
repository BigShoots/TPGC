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

    public SettingsPageViewModel(SettingsStore store, AppSettings settings)
    {
        _store = store;
        _settings = settings;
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
    public partial string SavedText { get; set; } = "";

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
