using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Lg;

namespace Tpgc.App.ViewModels;

/// <summary>Connecting to the TV from the LG TV generator card, without opening LG TV settings.</summary>
public partial class GeneratorPageViewModel
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LgConnectCommand))]
    public partial string LgAddress { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LgStateText), nameof(LgIdle))]
    [NotifyCanExecuteChangedFor(nameof(LgConnectCommand), nameof(LgDisconnectCommand))]
    public partial bool LgConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LgStateText), nameof(LgIdle))]
    [NotifyCanExecuteChangedFor(nameof(LgConnectCommand), nameof(LgDisconnectCommand))]
    public partial bool LgConnecting { get; set; }

    /// <summary>Progress or problem text under the TV address.</summary>
    [ObservableProperty]
    public partial string LgDetail { get; set; } = "";

    [ObservableProperty]
    public partial bool LgDetailIsError { get; set; }

    public string LgStateText => LgConnecting ? "Connecting" : LgConnected ? "Connected" : "Not connected";

    /// <summary>True when the address can be edited: not connected and not connecting.</summary>
    public bool LgIdle => !LgConnected && !LgConnecting;

    private void InitLg()
    {
        LgAddress = _settings.LgAddress ?? _lg?.Address ?? "";
        if (_lg is null) return;
        LgConnected = _lg.IsConnected;
        // The LG TV settings window connects and disconnects the same TV; keep this card in step.
        _lg.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            LgConnected = _lg.IsConnected;
            if (LgConnected && _lg.Address.Length > 0) LgAddress = _lg.Address;
            if (LgConnected && !LgConnecting) SetLgDetail("");
        });
        if (LgAddress.Length == 0) _ = FillRememberedLgAddressAsync();
    }

    private async Task FillRememberedLgAddressAsync()
    {
        try
        {
            var remembered = await _lg!.RememberedAddressAsync();
            if (LgAddress.Length == 0) LgAddress = remembered;
        }
        catch (Exception)
        {
            // No remembered TV; the operator types the address.
        }
    }

    private void SetLgDetail(string text, bool error = false)
    {
        LgDetail = text;
        LgDetailIsError = error;
    }

    private bool CanLgConnect() => _lg is not null && LgIdle && LgAddress.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanLgConnect))]
    private async Task LgConnectAsync()
    {
        var address = LgAddress.Trim();
        LgConnecting = true;
        SetLgDetail("Connecting…");
        try
        {
            await _lg!.ConnectAsync(address, () => Dispatcher.UIThread.Post(() =>
                SetLgDetail("Accept the connection request on the TV screen with the remote.")));
            _settings.LgAddress = address;
            try
            {
                _store?.Save(_settings);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                SetLgDetail($"Connected, but the address could not be saved: {error.Message}", true);
                return;
            }
            SetLgDetail("");
        }
        catch (LgException error) when (error.NeedsPinPairing)
        {
            SetLgDetail("This TV asks for PIN pairing. Pair it once with Pair With PIN in LG TV settings.", true);
        }
        catch (Exception error)
        {
            SetLgDetail(error.Message, true);
        }
        finally
        {
            LgConnecting = false;
            LgConnected = _lg!.IsConnected;
        }
    }

    private bool CanLgDisconnect() => _lg is not null && LgConnected && !LgConnecting && ActiveKind?.Id != "lg";

    [RelayCommand(CanExecute = nameof(CanLgDisconnect))]
    private async Task LgDisconnectAsync()
    {
        try
        {
            await _lg!.DisconnectAsync();
        }
        catch (Exception error)
        {
            SetLgDetail(error.Message, true);
        }
        LgConnected = _lg!.IsConnected;
    }
}
