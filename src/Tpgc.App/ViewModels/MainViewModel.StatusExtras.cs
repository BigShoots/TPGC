using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Generators.PGenerator;
using Tpgc.Generators.Resolve;

namespace Tpgc.App.ViewModels;

// Status bar extras: the calibration software driving the generator (Resolve) and a PGenerator update notice.
public partial class MainViewModel
{
    private PGeneratorRemoteGenerator? _updateChecked;

    [ObservableProperty]
    public partial bool CalConnected { get; set; }

    [ObservableProperty]
    public partial string CalStatus { get; set; } = "Cal: none";

    [ObservableProperty]
    public partial string CalTip { get; set; } = "Calibration software: not connected. Connect HCFR, DisplayCAL or other Resolve-compatible software from Devices, Pattern Generator.";

    [ObservableProperty]
    public partial bool UpdateAvailable { get; set; }

    [ObservableProperty]
    public partial string UpdateText { get; set; } = "";

    [ObservableProperty]
    public partial string UpdateTip { get; set; } = "";

    private Uri? _updatePage;

    private void HookStatusExtras()
    {
        GeneratorPage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GeneratorPageViewModel.ResolveState) or nameof(GeneratorPageViewModel.ResolveDetail))
                RefreshCalStatus();
        };
        Generators.Changed += () => Dispatcher.UIThread.Post(() => _ = CheckDeviceUpdateAsync());
        RefreshCalStatus();
    }

    private void RefreshCalStatus()
    {
        var state = GeneratorPage.ResolveState;
        CalConnected = state == ResolveState.Connected;
        CalStatus = state switch
        {
            ResolveState.Connected => "Cal: Resolve",
            ResolveState.Connecting => "Cal: connecting",
            _ => "Cal: none",
        };
        CalTip = state == ResolveState.Disconnected
            ? "Calibration software: not connected. Connect HCFR, DisplayCAL or other Resolve-compatible software from Devices, Pattern Generator."
            : $"Resolve ({GeneratorPage.ResolveAddress.Trim()}:{GeneratorPage.ResolvePortText.Trim()}). {GeneratorPage.ResolveDetail}";
    }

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
