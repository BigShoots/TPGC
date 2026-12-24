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
using Tpgc.Generators.MadTpg;
using Tpgc.Generators.Manual;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

public sealed record GeneratorKind(string Id, string Name, string Summary, bool Available);

/// <summary>A PGenerator that answered the search on the local network.</summary>
public sealed record FoundDevice(string Name, string Address)
{
    public override string ToString() => $"{Name} ({Address})";
}

public partial class GeneratorPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly SettingsStore? _store;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _statusTimer;
    private readonly LgService? _lg;

    public GeneratorPageViewModel(GeneratorService generators, SettingsStore? store = null, AppSettings? settings = null, LgService? lg = null)
    {
        _generators = generators;
        _lg = lg;
        _store = store;
        _settings = settings ?? new AppSettings();
        Kinds =
        [
            new("builtin", "TPGC Pattern Generator", "This computer shows the patterns on a display you choose.", true),
            new("companion", "TPGC Companion", "Another computer on the network shows the patterns with TPGC Companion.", true),
            new("pgenerator", "PGenerator", "A PGenerator on the network shows the patterns.", true),
            new("madtpg", "madTPG", "The test pattern generator of madVR shows the patterns.", true),
            new("lg", "LG TV (internal)", "The pattern generator inside the TV shows the patterns. No video connection is needed.", true),
            new("manual", "Manual mode", "You show each patch from your own disc, player or generator; TPGC says which one and waits.", true),
        ];
        SelectedKind = Kinds.FirstOrDefault(k => k.Id == _settings.Generator && k.Available) ?? Kinds[0];
        Fullscreen = _settings.BuiltInFullscreen;
        PGeneratorAddress = _settings.PGeneratorAddress ?? "";
        MadTpgAddress = _settings.MadTpgAddress ?? "";
        InitCompanion();
        InitLgGenerator();
        WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100);
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => RefreshStatus();
        _statusTimer.Start();
        RefreshDisplays();
    }

    public override string Title => "Pattern Generator";
    public override string Icon => Icons.Monitor;

    public ObservableCollection<GeneratorKind> Kinds { get; }
    public ObservableCollection<DisplayChoice> Displays { get; } = [];
    public ObservableCollection<FoundDevice> FoundDevices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBuiltIn), nameof(IsCompanion), nameof(IsPGenerator), nameof(IsMadTpg), nameof(IsLg), nameof(IsManual), nameof(KindUnavailable),
        nameof(KindAvailable), nameof(HdrLabel), nameof(CanEditGeneratorSettings), nameof(PGeneratorRunning))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(SaveGeneratorSettingsCommand))]
    public partial GeneratorKind SelectedKind { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HdrLabel), nameof(CanEditGeneratorSettings), nameof(PGeneratorRunning))]
    [NotifyCanExecuteChangedFor(nameof(MadTpgFullscreenCommand), nameof(MadTpgWindowCommand), nameof(SaveGeneratorSettingsCommand))]
    public partial GeneratorKind? ActiveKind { get; set; }

    public Action? OpenLgSettings { get; set; }

    /// <summary>The LG TV connection card's view model, shared with LG TV settings so both show one connection.</summary>
    public LgPageViewModel? LgConnection { get; set; }
    public Action? OpenPGeneratorOutputSettings { get; set; }

    [RelayCommand]
    private void ShowLgSettings() => OpenLgSettings?.Invoke();

    [RelayCommand]
    private void ShowPGeneratorOutputSettings() => OpenPGeneratorOutputSettings?.Invoke();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BuiltInModeNote))]
    public partial DisplayChoice? SelectedDisplay { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BuiltInModeNote))]
    public partial bool Fullscreen { get; set; } = true;

    /// <summary>How the built-in window shows a patch in the chosen mode.</summary>
    public string BuiltInModeNote => (Fullscreen, IsBuiltIn && DisplayCatalog.SharesApp(SelectedDisplay?.Name)) switch
    {
        (true, true) => "TPGC is on this display too, so the patch window covers it only while a measurement runs. Until then it is a movable window that stays above TPGC. Press Esc in the patch window to stop a measurement. " + ProfileNote,
        (false, true) => "A movable window that stays above TPGC. Place it under the meter and keep it clear of other windows. Press Esc in it to stop a measurement. " + ProfileNote,
        (true, false) => "Borderless fullscreen on the chosen display. The patch is drawn at the window size set for the measurement (or as a constant-APL pattern) on black. Press Esc in it to stop a measurement and leave fullscreen. " + ProfileNote,
        _ => "A movable window that each patch fills. Place it under the meter. " + ProfileNote,
    };

    private const string ProfileNote = "Profile handling on the Calibration tab sets whether the display's ICC profile applies.";

    [ObservableProperty]
    public partial string PGeneratorAddress { get; set; } = "";

    [ObservableProperty]
    public partial string MadTpgAddress { get; set; } = "";

    [ObservableProperty]
    public partial FoundDevice? SelectedFound { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FindPGeneratorsCommand))]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(ShowPatchCommand), nameof(ShowGreyCommand), nameof(ClearPatternCommand))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditGeneratorSettings))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(SaveGeneratorSettingsCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Stopped";

    [ObservableProperty]
    public partial string DetailText { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial int WindowPercent { get; set; } = 10;

    /// <summary>The measurement patch size and delays, shown on this page and saved with the other measurement options.</summary>
    public MeasurementOptionsViewModel? PatchTiming { get; init; }

    [ObservableProperty]
    public partial int GreyLevel { get; set; } = 50;

    /// <summary>
    /// Send the quick-test patches as HDR. With a PGenerator this shows the mode its output is in
    /// (kept in step every half second) and cannot be changed here: the signal mode is set in Output Signal.
    /// </summary>
    [ObservableProperty]
    public partial bool Hdr { get; set; }

    /// <summary>True while a PGenerator runs: the patches follow its output's signal mode.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HdrEditable), nameof(HdrLabel))]
    public partial bool HdrFollowsOutput { get; set; }

    public bool HdrEditable => !HdrFollowsOutput;

    /// <summary>
    /// The signal mode quick-test patches are drawn in. A PGenerator draws in the mode its output
    /// is in, so its patches never switch the output; other generators follow the HDR check box.
    /// </summary>
    private SignalMode PatchSignal() =>
        (_generators.Current as PGeneratorRemoteGenerator)?.CurrentConfig?.Signal ?? (Hdr ? SignalMode.Hdr10 : SignalMode.Sdr);

    public bool IsBuiltIn => SelectedKind.Id == "builtin";
    public bool IsPGenerator => SelectedKind.Id == "pgenerator";
    public bool IsMadTpg => SelectedKind.Id == "madtpg";
    public bool IsLg => SelectedKind.Id == "lg";
    public bool IsManual => SelectedKind.Id == ManualPatternGenerator.Id;

    /// <summary>Where "Manual mode" asks for each patch (the strip under the menu).</summary>
    public IManualPatchPrompt? ManualPrompt { get; set; }

    /// <summary>The open TV connection, or a new one to the TV this computer last used.</summary>
    private async Task<Tpgc.Lg.LgSession> LgSessionAsync()
    {
        if (_lg is null) throw new PatternGeneratorException("Enter the TV's address and connect first.");
        if (_lg.Session is { } open) return open;
        var address = LgConnection?.Address.Trim() is { Length: > 0 } typed ? typed
            : _settings?.LgAddress is { Length: > 0 } saved ? saved : await _lg.RememberedAddressAsync();
        if (address.Length == 0) throw new PatternGeneratorException("Enter the TV's address and connect first.");
        StatusText = "Connecting to the TV…";
        await _lg.ConnectAsync(address);
        return _lg.Session ?? throw new PatternGeneratorException("Enter the TV's address and connect first.");
    }
    public bool KindAvailable => SelectedKind.Available;
    public bool KindUnavailable => !SelectedKind.Available;
    public bool CanEditGeneratorSettings => !IsBusy && ActiveKind != SelectedKind;

    public string HdrLabel => HdrFollowsOutput
        ? "HDR (follows the PGenerator's output; change the signal mode in Output Signal)"
        : (ActiveKind ?? SelectedKind).Id switch
    {
        "pgenerator" => "Send as HDR (follows the PGenerator's output once it runs)",
        "madtpg" => "Send as HDR10 (madVR switches the display)",
        "lg" => "Send 10-bit codes (play the HDR10 or Dolby Vision picture mode clip on the TV first)",
        "manual" => "Ask for HDR10 patches (your source must already output HDR10)",
        _ => "Send as HDR10 (HDR must already be on for the display)",
    };

    partial void OnSelectedFoundChanged(FoundDevice? value)
    {
        if (value is not null) PGeneratorAddress = value.Address;
    }

    [RelayCommand]
    private void RefreshDisplays()
    {
        var keep = SelectedDisplay?.Name ?? _settings.BuiltInDisplay;
        Displays.Clear();
        foreach (var display in DisplayCatalog.List()) Displays.Add(display);
        SelectedDisplay = Displays.FirstOrDefault(d => d.Name == keep)
            ?? Displays.FirstOrDefault(d => !d.IsPrimary)
            ?? Displays.FirstOrDefault();
    }

    private bool CanSearch() => !IsSearching;

    /// <summary>Asks the local network which PGenerators are on it.</summary>
    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task FindPGeneratorsAsync()
    {
        IsSearching = true;
        SearchText = "Searching…";
        try
        {
            var devices = await PGeneratorDiscovery.DiscoverAsync();
            FoundDevices.Clear();
            foreach (var device in devices) FoundDevices.Add(new FoundDevice(device.Name, device.Address.ToString()));
            SearchText = FoundDevices.Count switch
            {
                0 => "None found. Type the address instead.",
                1 => "1 found.",
                _ => $"{FoundDevices.Count} found.",
            };
            // Show the one at the typed address; if that address was not found, offer the first one
            // found instead (selecting it fills in the address), since the typed one is likely stale.
            if (FoundDevices.Count > 0)
                SelectedFound = FoundDevices.FirstOrDefault(d => string.Equals(d.Address, PGeneratorAddress.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? FoundDevices[0];
        }
        catch (Exception error)
        {
            SearchText = error.Message;
        }
        finally
        {
            IsSearching = false;
        }
    }

    private bool CanStart() => _generators.Current is null && !IsRunning && !IsBusy && SelectedKind.Available;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        ErrorText = "";
        IsBusy = true;
        var kind = SelectedKind;
        StatusText = IsBuiltIn ? "Starting…" : "Connecting…";
        try
        {
            switch (kind.Id)
            {
                case "builtin":
                    _generators.Cover.Wanted = Fullscreen;
                    await _generators.StartBuiltInAsync(SelectedDisplay?.Name, Fullscreen);
                    break;
                case "companion":
                    await StartCompanionAsync();
                    break;
                case "pgenerator":
                    await _generators.StartPGeneratorAsync(RequireAddress(PGeneratorAddress, "the PGenerator"));
                    break;
                case "madtpg":
                    await _generators.StartMadTpgAsync(RequireAddress(MadTpgAddress, "the computer running madTPG"));
                    break;
                case "lg":
                    await _generators.StartAsync(new LgTvPatternGenerator(await LgSessionAsync()));
                    break;
                case ManualPatternGenerator.Id:
                    await _generators.StartAsync(new ManualPatternGenerator(ManualPrompt
                        ?? throw new PatternGeneratorException("Manual mode is not available in this window.")));
                    break;
                default:
                    throw new PatternGeneratorException("This generator is not available yet.");
            }
            IsRunning = true;
            SaveSettings(kind);
            RefreshStatus();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped";
            DetailText = "";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            StatusText = "Stopped";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string RequireAddress(string text, string what)
    {
        var address = text.Trim();
        if (address.Length == 0) throw new PatternGeneratorException($"Enter the address of {what}.");
        return address;
    }

    /// <summary>True while madTPG is the connected generator (its Fullscreen and Window buttons work).</summary>
    public bool MadTpgConnected => ActiveKind?.Id == "madtpg";

    [RelayCommand(CanExecute = nameof(MadTpgConnected))]
    private Task MadTpgFullscreenAsync() => MadTpgFullscreenCoreAsync(true);

    [RelayCommand(CanExecute = nameof(MadTpgConnected))]
    private Task MadTpgWindowAsync() => MadTpgFullscreenCoreAsync(false);

    private async Task MadTpgFullscreenCoreAsync(bool fullscreen)
    {
        if (_generators.Current is not MadTpgGenerator madTpg) return;
        ErrorText = "";
        try
        {
            await madTpg.SetFullscreenAsync(fullscreen);
            DetailText = fullscreen ? "madTPG is fullscreen." : "madTPG is in a window.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task StopAsync()
    {
        await _generators.StopAsync();
        RefreshStatus();
    }

    /// <summary>Shows a colour given as "r,g,b" in 8-bit values.</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task ShowPatchAsync(string rgb)
    {
        var parts = rgb.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return SendAsync(parts[0], parts[1], parts[2]);
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task ShowGreyAsync()
    {
        var code = Math.Round(GreyLevel * 255.0 / 100.0);
        return SendAsync(code, code, code);
    }

    private async Task SendAsync(double r, double g, double b)
    {
        ErrorText = "";
        // The quick-test swatches are 8-bit values; in HDR they are sent as the same
        // fraction of the 10-bit code range. A PGenerator's patches use its output's mode.
        var signal = PatchSignal();
        var hdr = signal != SignalMode.Sdr;
        var scale = hdr ? 1023.0 / 255.0 : 1.0;
        try
        {
            await _generators.ShowPatchAsync(new PatchRequest
            {
                R = Math.Round(r * scale),
                G = Math.Round(g * scale),
                B = Math.Round(b * scale),
                InputMax = hdr ? 1023 : 255,
                Signal = signal,
                WindowPercent = Math.Clamp(WindowPercent, 1, 100),
            });
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    private bool CanSaveGeneratorSettings() => !IsLg && CanEditGeneratorSettings;

    [RelayCommand(CanExecute = nameof(CanSaveGeneratorSettings))]
    private void SaveGeneratorSettings()
    {
        ErrorText = "";
        if (SaveSettings()) Toasts.Show("Generator settings saved.");
    }

    private bool SaveSettings(GeneratorKind? startedKind = null)
    {
        if (startedKind is not null) _settings.Generator = startedKind.Id;
        _settings.BuiltInDisplay = SelectedDisplay?.Name;
        _settings.BuiltInFullscreen = Fullscreen;
        _settings.PGeneratorAddress = PGeneratorAddress.Trim().Length > 0 ? PGeneratorAddress.Trim() : null;
        _settings.MadTpgAddress = MadTpgAddress.Trim().Length > 0 ? MadTpgAddress.Trim() : null;
        _settings.CompanionAddress = CompanionAddress.Trim().Length > 0 ? CompanionAddress.Trim() : null;
        try
        {
            _store?.Save(_settings);
            return true;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText = $"The settings could not be saved: {error.Message}";
            return false;
        }
    }

    [ObservableProperty] public partial string NetworkDetails { get; set; } = "";
    [ObservableProperty] public partial string NetworkError { get; set; } = "";
    public bool PGeneratorRunning => ActiveKind?.Id == "pgenerator";
    private PGeneratorDeviceInfo? _lastDeviceInfo;

    [RelayCommand]
    private async Task RefreshNetworkAsync()
    {
        if (_generators.Current is not PGeneratorRemoteGenerator device) return;
        try
        {
            await device.RefreshDeviceAsync();
            RefreshStatus();
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_generators.Current, device))
                NetworkError = "Could not refresh the last known addresses. " + error.Message;
        }
    }

    private static string NetworkSummary(PGeneratorDeviceInfo info)
    {
        static string Label(string name) => name switch
        {
            "eth0" => "Ethernet", "wlan0" => "Wi-Fi", "ap0" => "Wi-Fi hotspot",
            "pan0" => "Bluetooth PAN", "usb0" => "USB Ethernet", _ => name
        };
        var rows = info.Interfaces.Select(pair => $"{Label(pair.Key)}   {pair.Value}").ToList();
        if (!info.Interfaces.ContainsKey("eth0"))
        {
            if (info.Ethernet == "connected") rows.Insert(0, "Ethernet   No IP address");
            if (info.Ethernet == "unplugged") rows.Insert(0, "Ethernet   Not connected");
        }
        return rows.Count == 0 ? "No network addresses reported." : string.Join(Environment.NewLine, rows);
    }

    private void RefreshStatus()
    {
        var current = _generators.Current;
        var id = current?.Info.Id switch
        {
            "pgenerator-remote" => "pgenerator",
            "lg-internal" => "lg",
            var generatorId => generatorId,
        };
        ActiveKind = Kinds.FirstOrDefault(kind => kind.Id == id);
        // Pick up a generator started elsewhere. While it runs, browsing can select any settings page.
        if (current is not null && !IsRunning && !IsBusy)
        {
            if (ActiveKind is { } kind) SelectedKind = kind;
            IsRunning = true;
        }
        HdrFollowsOutput = current is PGeneratorRemoteGenerator;
        if (current is PGeneratorRemoteGenerator { CurrentConfig: { } output }) Hdr = output.Signal != SignalMode.Sdr;
        switch (current)
        {
            case null when WaitingForCompanion:
                break;
            case null:
                if (IsRunning)
                {
                    IsRunning = false;
                    StatusText = "Stopped";
                    DetailText = "";
                }
                break;
            case BuiltInPatchGenerator generator:
            {
                var status = generator.Status;
                var stale = DateTimeOffset.UtcNow - status.LastSeen > TimeSpan.FromSeconds(5);
                var display = status.Display.Length > 0 ? status.Display : "the selected display";
                StatusText = generator.IsRemote
                    ? stale ? "TPGC Companion is not responding" : $"TPGC Companion on {RemoteName(generator)}, {display}"
                    : stale ? "Not responding" : $"Running on {display}";
                var hdr = status.HdrActive ? $"HDR on, peak {status.OutputMaxLuminance:F0} cd/m²" : "HDR off";
                var bits = status.OutputBitsPerColor > 0 ? $", {status.OutputBitsPerColor}-bit output" : "";
                DetailText = $"{hdr}{bits}. Patch generator {status.Version}.";
                break;
            }
            case PGeneratorRemoteGenerator device:
            {
                StatusText = device.IsConnected ? $"Connected to {device.Info.DisplayName}" : "Not connected";
                var info = device.Device;
                if (info is not null && !ReferenceEquals(info, _lastDeviceInfo))
                {
                    _lastDeviceInfo = info;
                    NetworkDetails = NetworkSummary(info);
                    NetworkError = "";
                }
                var config = device.CurrentConfig;
                var parts = new[]
                {
                    info is { Version.Length: > 0 } ? $"Version {info.Version}" : "",
                    info is { Resolution.Length: > 0 } ? info.Resolution : "",
                    config is not null ? $"{SignalName(config.Signal)}, {config.BitDepth}-bit" : "",
                };
                DetailText = string.Join(". ", parts.Where(p => p.Length > 0)) + ".";
                break;
            }
            case LgTvPatternGenerator tv:
                StatusText = tv.IsConnected ? $"Using {tv.Info.DisplayName}" : "Not connected";
                DetailText = "The TV draws the patches itself, in whatever mode it is in.";
                break;
            case ManualPatternGenerator:
                StatusText = "Using manual mode";
                DetailText = "TPGC names each patch in the strip under the menu and waits for you to show it.";
                break;
            case MadTpgGenerator mad:
            {
                StatusText = mad.IsConnected ? $"Connected to {mad.Info.DisplayName}" : "Not connected";
                var version = mad.MadVrVersion.Length > 0 ? $"madVR {mad.MadVrVersion}" : "madVR";
                var levels = mad.BlackLevel is { } black && mad.WhiteLevel is { } white ? $", output levels {black} to {white}" : "";
                DetailText = mad.LastError.Length > 0 && !mad.IsConnected ? mad.LastError : $"{version}{levels}.";
                break;
            }
        }
    }

    private static string SignalName(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };
}
