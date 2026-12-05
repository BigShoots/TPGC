using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Lg.Discovery;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The "LG TV detected" prompt and the status meta line. When no TV has been paired yet, a
/// network search runs once at start; a TV it finds is offered for pairing until the operator
/// pairs it or chooses Not Now, which is remembered for that TV.
/// </summary>
public partial class LgPageViewModel
{
    // UI-test hook: TPGC_DEMO_LG_DETECT=1 offers a made-up TV without searching the network.
    private static readonly bool DemoDetect = Environment.GetEnvironmentVariable("TPGC_DEMO_LG_DETECT") == "1";

    private LgFoundTv? _detected;
    private string _addressSource = "";
    private bool _settingAddress;

    [ObservableProperty]
    public partial bool DetectVisible { get; set; }

    [ObservableProperty]
    public partial string DetectText { get; set; } = "";

    [ObservableProperty]
    public partial string DetectConnectLabel { get; set; } = "Pair With PIN";

    /// <summary>Connection details, " | " separated: TV, model, software, address source, pairing, transport.</summary>
    [ObservableProperty]
    public partial string StatusMeta { get; set; } = "";

    public bool HasStatusMeta => StatusMeta.Length > 0;

    partial void OnStatusMetaChanged(string value) => OnPropertyChanged(nameof(HasStatusMeta));

    /// <summary>Sets the address and remembers where it came from.</summary>
    private void SetAddress(string address, string source)
    {
        _settingAddress = true;
        try
        {
            Address = address;
        }
        finally
        {
            _settingAddress = false;
        }
        _addressSource = address.Trim().Length > 0 ? source : "";
        UpdateStatusMeta();
    }

    private void NoteTypedAddress()
    {
        if (_settingAddress) return;
        _addressSource = Address.Trim().Length > 0 ? "Manual address" : "";
    }

    private void UpdateStatusMeta()
    {
        var parts = new List<string>();
        if (IsConnected && _lg.Session is { } session)
        {
            if (session.Name.Length > 0) parts.Add(session.Name);
            if (session.ModelName.Length > 0 && session.ModelName != session.Name) parts.Add(session.ModelName);
            if (session.SoftwareVersion.Length > 0) parts.Add("SW " + session.SoftwareVersion);
        }
        if (_addressSource.Length > 0) parts.Add(_addressSource);
        if (_hasSavedKey) parts.Add("Client key saved");
        if (IsConnected && _lg.Session is { } s)
        {
            var result = s.ToConnectResult();
            if (result.Transport.Length > 0) parts.Add($"{result.Transport.ToUpperInvariant()} port {result.Port}");
            parts.Add(result.PairPrompted ? "Paired this session" : "Saved pairing");
        }
        else if (_hasSavedKey)
        {
            parts.Add("Disconnected");
        }
        StatusMeta = string.Join(" | ", parts);
    }

    /// <summary>Searches the network once when nothing has been paired, and offers what it finds.</summary>
    private async Task DetectOnStartAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (IsConnected) return;
            IReadOnlyList<LgDiscoveredDevice> devices;
            if (DemoDetect)
            {
                devices = [new LgDiscoveredDevice("lgtv.local", "ssdp", "[LG] webOS TV OLED65C2")];
            }
            else
            {
                if ((await _lg.SavedAddressesAsync()).Count > 0) return;
                devices = await _lg.DiscoverAsync();
            }
            var found = devices.FirstOrDefault();
            if (found is null || IsConnected) return;
            var key = "ssdp:" + found.Address;
            if (_settings.LgDismissedDetections.Contains(key)) return;
            var name = found.Name.Length > 0 ? found.Name : "LG TV";
            _detected = new LgFoundTv(name, found.Address, false);
            if (!FoundTvs.Any(t => t.Address == found.Address)) FoundTvs.Add(_detected);
            if (Address.Trim().Length == 0) SelectedFound = FoundTvs.First(t => t.Address == found.Address);
            var saved = await _lg.HasSavedKeyAsync(found.Address);
            DetectConnectLabel = saved ? "Connect" : "Pair With PIN";
            DetectText = devices.Count > 1
                ? $"{name} and {devices.Count - 1} more LG TV(s) detected on the network. Choose a TV from the Found list or type its address, then pair."
                : $"{name} detected on the network at {found.Address}. Pair it to calibrate, or choose Not Now.";
            DetectVisible = true;
            Toasts.Show($"{name} found on the network. Open Devices › LG TV to pair it.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A failed background search is not worth an error: Find reports problems when asked.
        }
    }

    /// <summary>Hides the prompt and does not offer this TV again.</summary>
    [RelayCommand]
    private void DetectNotNow()
    {
        DetectVisible = false;
        if (_detected is null) return;
        var key = "ssdp:" + _detected.Address;
        if (!_settings.LgDismissedDetections.Contains(key)) _settings.LgDismissedDetections.Add(key);
        try
        {
            _store.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText = $"The settings could not be saved: {error.Message}";
        }
    }

    /// <summary>Uses the detected TV's address and connects (saved pairing) or pairs by PIN.</summary>
    [RelayCommand]
    private async Task DetectConnectAsync()
    {
        if (_detected is null) return;
        DetectVisible = false;
        SetAddress(_detected.Address, "Found on network");
        await UpdateSavedKeyAsync();
        if (DemoDetect) return;
        if (_hasSavedKey)
        {
            if (ConnectCommand.CanExecute(null)) await ConnectCommand.ExecuteAsync(null);
        }
        else if (PairWithPinCommand.CanExecute(null))
        {
            await PairWithPinCommand.ExecuteAsync(null);
        }
    }
}
