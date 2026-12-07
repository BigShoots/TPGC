using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Generators.PGenerator;

namespace Tpgc.App.ViewModels;

// PGenerator update notice in the status bar.
public partial class MainViewModel
{
    private PGeneratorRemoteGenerator? _updateChecked;

    [ObservableProperty]
    public partial bool UpdateAvailable { get; set; }

    [ObservableProperty]
    public partial string UpdateText { get; set; } = "";

    [ObservableProperty]
    public partial string UpdateTip { get; set; } = "";

    private Uri? _updatePage;

    private void HookStatusExtras() =>
        Generators.Changed += () => Dispatcher.UIThread.Post(() => _ = CheckDeviceUpdateAsync());

    /// <summary>Once per connection, asks a network PGenerator whether a newer release exists.</summary>
    private async Task CheckDeviceUpdateAsync()
    {
        if (Generators.Current is not PGeneratorRemoteGenerator device || !device.IsConnected)
        {
            if (Generators.Current is null) UpdateAvailable = false;
            return;
        }
        if (ReferenceEquals(device, _updateChecked)) return;
        _updateChecked = device;
        var update = await device.CheckUpdateAsync();
        if (!ReferenceEquals(Generators.Current, device) || update is null) return;
        UpdateAvailable = update.Available;
        UpdateText = $"PGenerator {update.Latest} available";
        UpdateTip = $"The PGenerator runs {update.Current}; {update.Latest}"
            + (update.Published.Length > 0 ? $" was released {update.Published}" : " is available")
            + ". Click to open its web page and install the update there (not during a calibration).";
        _updatePage = device.WebPage;
    }

    [RelayCommand]
    private void OpenUpdatePage()
    {
        if (_updatePage is null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = _updatePage.ToString(), UseShellExecute = true });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Services.Toasts.Show($"The PGenerator page could not be opened: {error.Message}", error: true);
        }
    }
}
