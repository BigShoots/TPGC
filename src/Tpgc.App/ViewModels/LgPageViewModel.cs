using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

public partial class LgPageViewModel : PageViewModel
{
    private readonly LgService _lg;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;

    public LgPageViewModel(LgService lg, SettingsStore store, AppSettings settings)
    {
        _lg = lg;
        _store = store;
        _settings = settings;
        Address = settings.LgAddress ?? "";
        if (Address.Length == 0) _ = FillRememberedAddressAsync();
        // Another page (the generator) can connect to the TV; keep this page in step.
        _lg.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (IsConnected == _lg.IsConnected) return;
            IsConnected = _lg.IsConnected;
            StatusText = IsConnected ? "Connected" : "Not connected";
            if (IsConnected && Address.Trim().Length == 0) Address = _lg.Address;
            if (IsConnected) _ = ReadStatusQuietlyAsync();
        });
    }

    private async Task FillRememberedAddressAsync()
    {
        var remembered = await _lg.RememberedAddressAsync();
        if (remembered.Length > 0 && Address.Trim().Length == 0) Address = remembered;
    }

    public override string Title => "LG Display";
    public override string Icon => Icons.Tv;

    public ObservableCollection<FoundDevice> FoundTvs { get; } = [];

    [ObservableProperty]
    public partial string Address { get; set; } = "";

    [ObservableProperty]
    public partial FoundDevice? SelectedFound { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(RefreshStatusCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(RefreshStatusCommand), nameof(FindCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Not connected";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial string ModelText { get; set; } = "";

    [ObservableProperty]
    public partial string SoftwareText { get; set; } = "";

    [ObservableProperty]
    public partial string PictureModeText { get; set; } = "";

    [ObservableProperty]
    public partial string SignalText { get; set; } = "";

    [ObservableProperty]
    public partial string InputText { get; set; } = "";

    public bool IsDisconnected => !IsConnected;

    partial void OnSelectedFoundChanged(FoundDevice? value)
    {
        if (value is not null) Address = value.Address;
    }

    private bool CanFind() => !IsBusy;

    /// <summary>Looks for LG TVs on the local network.</summary>
    [RelayCommand(CanExecute = nameof(CanFind))]
    private async Task FindAsync()
    {
        IsBusy = true;
        SearchText = "Searching…";
        try
        {
            var devices = await _lg.DiscoverAsync();
            FoundTvs.Clear();
            foreach (var device in devices.GroupBy(d => d.Address).Select(g => g.First()))
            {
                FoundTvs.Add(new FoundDevice(device.Name.Length > 0 ? device.Name : "LG TV", device.Address));
            }
            SearchText = FoundTvs.Count switch
            {
                0 => "None found. The TV must be on and on the same network. Type its address instead.",
                1 => "1 found.",
                _ => $"{FoundTvs.Count} found.",
            };
            if (FoundTvs.Count > 0 && Address.Trim().Length == 0) SelectedFound = FoundTvs[0];
        }
        catch (Exception error)
        {
            SearchText = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanConnect() => !IsBusy && !IsConnected;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        var address = Address.Trim();
        ErrorText = "";
        if (address.Length == 0)
        {
            ErrorText = "Enter the address of the TV, or use Find.";
            return;
        }
        IsBusy = true;
        StatusText = "Connecting…";
        try
        {
            await _lg.ConnectAsync(address, () => Dispatcher.UIThread.Post(() =>
                StatusText = "Accept the connection request on the TV screen with the remote."));
            IsConnected = true;
            StatusText = "Connected";
            _settings.LgAddress = address;
            try
            {
                _store.Save(_settings);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                ErrorText = $"The settings could not be saved: {error.Message}";
            }
            await ReadStatusAsync();
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            StatusText = "Not connected";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUseTv() => IsConnected && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUseTv))]
    private async Task DisconnectAsync()
    {
        await _lg.DisconnectAsync();
        IsConnected = false;
        StatusText = "Not connected";
        ModelText = SoftwareText = PictureModeText = SignalText = InputText = "";
    }

    [RelayCommand(CanExecute = nameof(CanUseTv))]
    private async Task RefreshStatusAsync()
    {
        ErrorText = "";
        IsBusy = true;
        try
        {
            await ReadStatusAsync();
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ReadStatusQuietlyAsync()
    {
        try { await ReadStatusAsync(); }
        catch (Exception error) { ErrorText = error.Message; }
    }

    private async Task ReadStatusAsync()
    {
        var status = await _lg.GetStatusAsync();
        ModelText = status.Name.Length > 0 && status.Name != status.Model ? $"{status.Model} ({status.Name})" : status.Model;
        SoftwareText = status.Software;
        PictureModeText = status.PictureMode.Length > 0 ? status.PictureMode : "Not reported";
        SignalText = status.Signal switch
        {
            "dv" => "Dolby Vision",
            "hdr10" => "HDR10 or HLG",
            "sdr" => "SDR",
            _ => "Unknown",
        };
        InputText = status.Input.Length > 0 ? status.Input : "Not reported";
    }
}
