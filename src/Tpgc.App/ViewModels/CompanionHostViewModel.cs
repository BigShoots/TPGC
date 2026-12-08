using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>
/// TPGC Companion: this computer shows the patches of a copy of TPGC on another computer. It
/// listens on a port, shows the address to type into that TPGC and the pairing code, and runs the
/// patch window on the chosen display while TPGC is connected.
/// </summary>
public sealed partial class CompanionHostViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly string _version;
    private CompanionHost? _host;

    public CompanionHostViewModel(AppSettings settings, Action save, string version)
    {
        _settings = settings;
        _save = save;
        _version = version;
        Port = settings.CompanionHostPort.ToString(CultureInfo.InvariantCulture);
        RefreshDisplays();
        RefreshPaired();
    }

    public ObservableCollection<DisplayChoice> Displays { get; } = [];

    [ObservableProperty]
    public partial DisplayChoice? SelectedDisplay { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddressesText))]
    public partial string Port { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    public partial bool IsRunning { get; set; }

    public bool CanEdit => !IsRunning;

    [ObservableProperty]
    public partial string StateText { get; set; } = "Stopped";

    [ObservableProperty]
    public partial string DetailText { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode))]
    public partial string Code { get; set; } = "";

    public bool HasCode => Code.Length > 0;

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial string PairedText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasPaired { get; set; }

    /// <summary>What to type into TPGC on the other computer, one address per line.</summary>
    public string AddressesText
    {
        get
        {
            var addresses = BuiltInPatchGenerator.LocalNetworkAddresses();
            if (addresses.Count == 0) return "This computer has no network address. Connect it to the network TPGC's computer is on.";
            var port = ParsedPort is { } p && p != CompanionHost.DefaultPort ? $":{p}" : "";
            return string.Join(Environment.NewLine, addresses.Select(a => a + port));
        }
    }

    private int? ParsedPort =>
        int.TryParse(Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535 ? port : null;

    [RelayCommand]
    private void RefreshDisplays()
    {
        var keep = SelectedDisplay?.Name ?? _settings.CompanionHostDisplay;
        Displays.Clear();
        foreach (var display in DisplayCatalog.List()) Displays.Add(display);
        SelectedDisplay = Displays.FirstOrDefault(d => d.Name == keep)
            ?? Displays.FirstOrDefault(d => !d.IsPrimary)
            ?? Displays.FirstOrDefault();
    }

    private bool CanStart() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        ErrorText = "";
        if (ParsedPort is not { } port)
        {
            ErrorText = "Enter a port from 1 to 65535.";
            return;
        }
        var exe = AppPaths.PatchGeneratorExecutable;
        if (exe is null)
        {
            ErrorText = "The patch window program is missing from this installation. Reinstall TPGC.";
            return;
        }
        _settings.CompanionHostPort = port;
        _settings.CompanionHostDisplay = SelectedDisplay?.Name;
        _save();
        var host = new CompanionHost(new CompanionHostOptions
        {
            Port = port,
            ExecutablePath = exe,
            Display = SelectedDisplay?.Name,
            Version = _version,
            Paired = _settings.CompanionHostPaired.Select(p => new CompanionHostPairing(p.Token, p.Computer)).ToList(),
        });
        host.Changed += () => Dispatcher.UIThread.Post(Sync);
        host.Paired += pairing => Dispatcher.UIThread.Post(() => Remember(pairing));
        try
        {
            host.Start();
        }
        catch (PatternGeneratorException error)
        {
            ErrorText = error.Message;
            _ = host.DisposeAsync().AsTask();
            return;
        }
        _host = host;
        IsRunning = true;
        Sync();
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task StopAsync()
    {
        var host = _host;
        _host = null;
        if (host is not null) await host.DisposeAsync();
        IsRunning = false;
        Sync();
    }

    [RelayCommand]
    private void ForgetPaired()
    {
        _settings.CompanionHostPaired.Clear();
        _save();
        RefreshPaired();
        DetailText = IsRunning ? "Restart (Stop, then Start) so a computer already connected has to pair again." : DetailText;
    }

    private void Sync()
    {
        var host = _host;
        Code = host?.State == CompanionHostState.Pairing ? host.PairingCode : "";
        IsConnected = host?.State == CompanionHostState.Connected;
        var peer = host?.PeerComputer is { Length: > 0 } name ? name : host?.PeerAddress ?? "";
        (StateText, DetailText) = host?.State switch
        {
            CompanionHostState.Listening => ("Waiting for TPGC", "On the other computer, choose TPGC Companion in TPGC's Pattern Generator window, type an address shown below and press Start."),
            CompanionHostState.Pairing => ($"{peer} asks to pair", "Type this code into TPGC on that computer."),
            CompanionHostState.Connected => ($"Connected to TPGC on {peer}", "The patch window opens on the chosen display while TPGC shows patches."),
            _ => ("Stopped", "Press Start so TPGC on another computer can connect."),
        };
    }

    private void Remember(CompanionHostPairing pairing)
    {
        _settings.CompanionHostPaired.RemoveAll(p => pairing.Computer.Length > 0 && string.Equals(p.Computer, pairing.Computer, StringComparison.OrdinalIgnoreCase));
        _settings.CompanionHostPaired.Add(new CompanionHostPairingSetting { Token = pairing.Token, Computer = pairing.Computer, PairedUtc = DateTime.UtcNow });
        _save();
        RefreshPaired();
    }

    private void RefreshPaired()
    {
        HasPaired = _settings.CompanionHostPaired.Count > 0;
        PairedText = HasPaired
            ? "Paired with TPGC on " + string.Join(", ", _settings.CompanionHostPaired.Select(p => p.Computer.Length > 0 ? p.Computer : "an unnamed computer")) + "."
            : "No copy of TPGC is paired yet.";
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is { } host)
        {
            _host = null;
            await host.DisposeAsync();
        }
    }
}
