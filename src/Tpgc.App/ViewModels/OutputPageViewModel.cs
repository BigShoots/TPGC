using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Settings;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.ViewModels;

/// <summary>A choice in a drop-down with a number as its key.</summary>
public sealed record IntChoice(string Label, int Value)
{
    public override string ToString() => Label;
}

/// <summary>
/// The signal a PGenerator sends: resolution, signal mode, bit depth, pixel encoding,
/// colorimetry, range, the HDR metadata and the Dolby Vision settings. Changes are held here
/// until Apply, which sends them together and waits for the device's renderer to restart.
/// </summary>
public partial class OutputPageViewModel : PageViewModel
{
    private static readonly IntChoice[] AllBitDepths = [new("8-bit", 8), new("10-bit", 10), new("12-bit", 12)];
    private static readonly IntChoice[] AllFormats = [new("RGB", 0), new("YCbCr 4:4:4", 1), new("YCbCr 4:2:2", 2)];
    private static readonly KeyChoice[] AllSignals =
        [new("SDR", "sdr"), new("HDR10 (PQ)", "hdr10"), new("HLG", "hlg"), new("Dolby Vision", "dv")];

    private readonly GeneratorService _generators;
    private PGeneratorRemoteGenerator? _device;
    private PGeneratorCapabilities _caps = PGeneratorCapabilities.Unknown;
    private IReadOnlyList<PGeneratorDisplayMode> _modes = [];
    private PGeneratorOutputForm _form = new();
    private PGeneratorOutputForm _saved = new();
    private bool _syncing;

    private readonly AppSettings? _settings;
    private readonly SettingsStore? _store;

    public OutputPageViewModel(GeneratorService generators, AppSettings? settings = null, SettingsStore? store = null)
    {
        _generators = generators;
        _settings = settings;
        _store = store;
        _generators.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = AttachAsync());
        _ = AttachAsync();
        // A development run can show the Applying Settings overlay (TPGC_DEMO_APPLYING) to check its layout.
        IsApplying = Environment.GetEnvironmentVariable("TPGC_DEMO_APPLYING") == "1";
        _pingTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _pingTimer.Tick += async (_, _) => await PingAsync();
        _pingTimer.Start();
        // While the window is open and holds no edits, the form follows changes made elsewhere
        // (the device's own web page, a run that switched the signal mode, another computer).
        _syncTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _syncTimer.Tick += async (_, _) => await SyncFromDeviceAsync();
        _syncTimer.Start();
        // A development run can show the offline mask (TPGC_DEMO_OFFLINE) to check its layout.
        if (Environment.GetEnvironmentVariable("TPGC_DEMO_OFFLINE") == "1") { IsOffline = true; OfflineText = "Waiting for the PGenerator at the saved address to answer again."; }
    }

    public override string Title => "Output Signal";
    public override string Icon => Icons.Monitor;

    public ObservableCollection<IntChoice> Modes { get; } = [];
    public ObservableCollection<KeyChoice> Signals { get; } = [];
    public ObservableCollection<IntChoice> BitDepths { get; } = [];
    public ObservableCollection<IntChoice> Formats { get; } = [];
    public ObservableCollection<IntChoice> Ranges { get; } = [];

    public ObservableCollection<IntChoice> ColorimetryChoices { get; } = [];
    public IReadOnlyList<IntChoice> EotfChoices { get; } = [new("SDR Gamma", 0), new("HDR Gamma", 1), new("ST.2084 (PQ)", 2), new("HLG", 3)];
    public IReadOnlyList<IntChoice> PrimariesChoices { get; } =
        [new("Custom / BT.709", 0), new("BT.2020 / D65", 1), new("DCI-P3 / D65", 2), new("DCI-P3 / DCI", 3)];
    public IReadOnlyList<KeyChoice> TransportChoices { get; } =
        [new("Standard (RGB 8-bit tunnel)", "standard"), new("Low Latency (YCbCr 4:2:2 12-bit)", "lldv")];
    public IReadOnlyList<IntChoice> MapModeChoices { get; } = [new("Relative (Calibration)", 2), new("Absolute (Mastering)", 1)];

    /// <summary>True when a PGenerator is running, so its output can be set here.</summary>
    [ObservableProperty]
    public partial bool HasDevice { get; set; }

    /// <summary>What sets the output when no PGenerator is running.</summary>
    [ObservableProperty]
    public partial string NoDeviceText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(DefaultsCommand), nameof(ReloadCommand), nameof(UseDisplayLumaCommand))]
    public partial bool Busy { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    public partial bool Changed { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedMode { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedSignal { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedBitDepth { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedFormat { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedColorimetry { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedRange { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedEotf { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedPrimaries { get; set; }

    [ObservableProperty]
    public partial KeyChoice? SelectedTransport { get; set; }

    [ObservableProperty]
    public partial IntChoice? SelectedMapMode { get; set; }

    [ObservableProperty]
    public partial decimal? MaxLuma { get; set; }

    [ObservableProperty]
    public partial decimal? MinLuma { get; set; }

    [ObservableProperty]
    public partial decimal? MaxCll { get; set; }

    [ObservableProperty]
    public partial decimal? MaxFall { get; set; }

    [ObservableProperty]
    public partial bool IsHdr { get; set; }

    [ObservableProperty]
    public partial bool IsDv { get; set; }

    [ObservableProperty]
    public partial string DvDisplayFacts { get; set; } = "";

    [ObservableProperty]
    public partial string DvWarnings { get; set; } = "";

    [ObservableProperty]
    public partial bool HasDvDisplay { get; set; }

    [ObservableProperty]
    public partial string Problems { get; set; } = "";

    private readonly Avalonia.Threading.DispatcherTimer _pingTimer;
    private int _missedPings;
    private bool _pinging;
    private readonly Avalonia.Threading.DispatcherTimer _syncTimer;
    private bool _syncingFromDevice;

    /// <summary>Set by the view while the Output Signal window is open; the form is kept current only then.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value) return;
            _isShown = value;
            if (value) _ = SyncFromDeviceAsync();
        }
    }

    private bool _isShown;

    /// <summary>
    /// Reads the device's settings and takes them into the form when they changed elsewhere. Only while
    /// the window is open, nothing is being applied or read, and the device answers.
    /// </summary>
    private async Task SyncFromDeviceAsync()
    {
        if (!IsShown || _syncingFromDevice || Busy || IsApplying || IsOffline || _device is not { } device) return;
        _syncingFromDevice = true;
        try
        {
            var config = await device.GetConfigAsync();
            if (ReferenceEquals(device, _device)) AdoptDeviceConfig(config);
        }
        catch (Exception)
        {
            // A missed read is caught by the ping, which shows the offline mask.
        }
        finally
        {
            _syncingFromDevice = false;
        }
    }

    /// <summary>A readback elsewhere (a run switching the signal mode, for one) changed the signal, range or depth.</summary>
    private void OnPatchFormatChanged()
    {
        if (_device is { CurrentConfig: { } config } device)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (ReferenceEquals(device, _device)) AdoptDeviceConfig(config); });
    }

    /// <summary>
    /// Takes settings read from the device as the applied state. An untouched form shows them; a form with
    /// edits keeps the edits, and Apply then replaces the device's new settings with them.
    /// </summary>
    private void AdoptDeviceConfig(PGeneratorConfig config)
    {
        if (Busy || IsApplying) return;
        var remote = PGeneratorOutputForm.FromConfig(config);
        if (remote.SameAs(_saved)) return;
        RememberProfile(remote);
        if (!Changed)
        {
            _saved = remote;
            _form = remote.Clone();
            Sync();
            Status = "Read again: the output was changed outside this window.";
            return;
        }
        _saved = remote;
        RefreshDerived();
        Status = "The output was changed outside this window. Apply replaces it with the settings here; Reload shows it.";
    }

    /// <summary>The PGenerator stopped answering: the settings are locked under the offline mask until it returns.</summary>
    [ObservableProperty]
    public partial bool IsOffline { get; set; }

    [ObservableProperty]
    public partial string OfflineText { get; set; } = "";

    /// <summary>Checks every few seconds that the PGenerator still answers; two misses in a row show the mask.</summary>
    private async Task PingAsync()
    {
        if (_pinging || IsApplying || _device is not { } device) return;
        _pinging = true;
        try
        {
            var alive = await device.PingAsync(TimeSpan.FromSeconds(2.5));
            if (!ReferenceEquals(device, _device)) return;
            if (alive)
            {
                _missedPings = 0;
                if (IsOffline)
                {
                    IsOffline = false;
                    Tpgc.App.Services.Toasts.Show("The PGenerator is answering again.");
                    await ReloadAsync();
                }
            }
            else if (++_missedPings >= 2 && !IsOffline)
            {
                OfflineText = $"Waiting for the PGenerator at {device.Where} to answer again. Check that it is powered and on the network.";
                IsOffline = true;
            }
        }
        finally
        {
            _pinging = false;
        }
    }

    /// <summary>The Applying Settings overlay: shown while the PGenerator restarts its renderer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyingTitle))]
    public partial bool IsApplying { get; set; }

    /// <summary>True for a moment after the settings were applied, so the overlay shows a check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyingTitle))]
    public partial bool ApplyDone { get; set; }

    public string ApplyingTitle => ApplyDone ? "Settings applied" : "Applying Settings";

    private async Task AttachAsync()
    {
        switch (_generators.Current)
        {
            case PGeneratorRemoteGenerator device when device.IsConnected:
                if (ReferenceEquals(device, _device)) return;
                if (_device is not null) _device.PatchFormatChanged -= OnPatchFormatChanged;
                _device = device;
                device.PatchFormatChanged += OnPatchFormatChanged;
                HasDevice = true;
                await ReloadAsync();
                break;
            case LgTvPatternGenerator:
                Detach("The TV's own generator draws over the TV's input, so the signal is whatever the source connected to the TV sends.");
                break;
            case null:
                Detach("Start a PGenerator in Devices, Pattern Generator to set its output here.");
                break;
            default:
                Detach("This computer's own output is set by the operating system: resolution and refresh in the display settings, HDR with the Windows HDR switch.");
                break;
        }
    }

    private void Detach(string text)
    {
        IsStopConfirmOpen = false;
        if (_device is not null) _device.PatchFormatChanged -= OnPatchFormatChanged;
        _device = null;
        IsOffline = false;
        _missedPings = 0;
        HasDevice = false;
        NoDeviceText = text;
        Status = "";
    }

    private bool CanAct() => !Busy && _device is not null;

    private const int ModeRetryLimit = 6;
    private int _modeRetries;
    private int _modeGeneration;

    /// <summary>
    /// A display can report no modes for a moment after a restart or a link change, which would leave
    /// Resolution empty: the list is read again quietly, up to six times two seconds apart.
    /// </summary>
    private void ScheduleModeRetry(PGeneratorRemoteGenerator device)
    {
        var generation = ++_modeGeneration;
        if (_modes.Count > 0)
        {
            _modeRetries = 0;
            return;
        }
        if (_modeRetries >= ModeRetryLimit) return;
        _modeRetries++;
        _ = RetryModesAsync(device, generation);
    }

    private async Task RetryModesAsync(PGeneratorRemoteGenerator device, int generation)
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        // Only the newest read may fill the list: a later reload or Apply has its own.
        if (generation != _modeGeneration || !ReferenceEquals(device, _device)) return;
        IReadOnlyList<PGeneratorDisplayMode> modes;
        try
        {
            modes = await device.GetModesAsync();
        }
        catch (Exception)
        {
            modes = [];
        }
        if (generation != _modeGeneration || !ReferenceEquals(device, _device)) return;
        if (modes.Count == 0)
        {
            ScheduleModeRetry(device);
            return;
        }
        _modeRetries = 0;
        _modes = modes;
        if (!Busy) Sync();
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ReloadAsync()
    {
        if (_device is not { } device) return;
        Busy = true;
        ErrorText = "";
        try
        {
            Status = "Reading the PGenerator's settings";
            _caps = await device.GetCapabilitiesAsync();
            _modes = await device.GetModesAsync();
            ScheduleModeRetry(device);
            _saved = PGeneratorOutputForm.FromConfig(await device.GetConfigAsync());
            RememberProfile(_saved);
            _form = _saved.Clone();
            Status = "";
            Sync();
        }
        catch (Exception error)
        {
            Status = "";
            ErrorText = error.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Defaults()
    {
        _form.ResetDefaults(DefaultMode());
        Sync();
        Status = Changed ? "Defaults loaded. Press Apply to use them." : "The output is already at its defaults.";
    }

    /// <summary>1920x1080 at 60 Hz, else at 59.94 Hz, preferring the mode without negative vertical sync.</summary>
    private int? DefaultMode()
    {
        foreach (var hz in new[] { 60.0, 59.94 })
        {
            var matches = _modes.Where(m => m.Resolution == "1920x1080" && Math.Abs(m.RefreshHz - hz) < 0.005).ToList();
            var pick = matches.FirstOrDefault(m => !m.Flags.Contains("nvsync", StringComparison.OrdinalIgnoreCase)) ?? matches.FirstOrDefault();
            if (pick is not null) return pick.Index;
        }
        return null;
    }

    private bool CanApply() => CanAct() && Changed;

    /// <summary>Raised after new settings were applied to the device.</summary>
    public event Action? Applied;

    /// <summary>The inline question shown when Apply is pressed while a page is measuring.</summary>
    [ObservableProperty]
    public partial bool IsStopConfirmOpen { get; set; }

    [ObservableProperty]
    public partial string StopConfirmText { get; set; } = "";

    /// <summary>How long a stopped run may take to end (a meter finishes the reading it started).</summary>
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(60);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (_device is null) return;
        if (_form.Problems() is { Count: > 0 } problems)
        {
            ErrorText = string.Join(" ", problems);
            return;
        }
        // A read measures the signal that is on now; a restart under it would spoil the reading.
        var activity = Tpgc.Calibration.Runner.MeasurementActivity.Shared;
        if (activity.IsMeasuring)
        {
            StopConfirmText = $"A measurement is running ({activity.Describe()}). Stop it and apply?";
            IsStopConfirmOpen = true;
            return;
        }
        await ApplyCoreAsync();
    }

    [RelayCommand]
    private void CancelStopAndApply() => IsStopConfirmOpen = false;

    /// <summary>Stops every run, waits for the meter to finish its reading, then applies.</summary>
    [RelayCommand]
    private async Task StopAndApplyAsync()
    {
        IsStopConfirmOpen = false;
        if (!CanApply()) return;
        var activity = Tpgc.Calibration.Runner.MeasurementActivity.Shared;
        Busy = true;
        ErrorText = "";
        bool idle;
        try
        {
            Status = "Stopping the measurement…";
            activity.StopAll();
            idle = await activity.WaitUntilIdleAsync(StopWait);
        }
        finally
        {
            Busy = false;
        }
        if (!idle)
        {
            Status = "";
            ErrorText = $"The measurement ({activity.Describe()}) has not stopped yet, so nothing was applied. Press Apply again once it has ended.";
            return;
        }
        await ApplyCoreAsync();
    }

    private async Task ApplyCoreAsync()
    {
        if (_device is not { } device) return;
        Busy = true;
        ErrorText = "";
        ApplyDone = false;
        IsApplying = true;
        try
        {
            Status = "Applying; the PGenerator restarts its renderer";
            _saved = PGeneratorOutputForm.FromConfig(await device.SetConfigAsync(_form.ToChange()));
            RememberProfile(_saved);
            // A mode change renegotiates the link, so the modes and capabilities are read again.
            _caps = await device.GetCapabilitiesAsync();
            _modes = await device.GetModesAsync();
            ScheduleModeRetry(device);
            _form = _saved.Clone();
            Status = "Applied.";
            Sync();
            Applied?.Invoke();
            ApplyDone = true;
            await Task.Delay(900);
        }
        catch (Exception error)
        {
            Status = "";
            ErrorText = error.Message;
            Tpgc.App.Services.Toasts.Show($"The output settings were not applied: {error.Message}", error: true);
        }
        finally
        {
            IsApplying = false;
            ApplyDone = false;
            Busy = false;
        }
    }

    private bool CanUseDisplayLuma() => CanAct() && _caps.DvDisplay is { } d && !_form.LumaMatches(d);

    [RelayCommand(CanExecute = nameof(CanUseDisplayLuma))]
    private void UseDisplayLuma()
    {
        if (_caps.DvDisplay is not { } display) return;
        _form.UseDisplayLuma(display);
        Sync();
    }

    private int ModeClock() => _modes.FirstOrDefault(m => m.Index == _form.ModeIndex)?.ClockKhz ?? 0;

    /// <summary>Puts the form's values and the choices that fit them on the page.</summary>
    private void Sync()
    {
        _syncing = true;
        try
        {
            _form.Normalise(_caps, ModeClock());
            var dv = _form.Signal == "dv";
            var maxClock = PGeneratorOutputForm.DvModeClockLimitKhz(_caps);
            Replace(Modes, _modes
                .Where(m => !dv || m.ClockKhz <= maxClock)
                .Select(m => new IntChoice(PGeneratorOutputForm.ModeLabel(m), m.Index)));
            if (dv && Modes.Count > 0 && Modes.All(m => m.Value != _form.ModeIndex)) _form.ModeIndex = Modes[0].Value;

            var signals = PGeneratorOutputForm.AllowedSignals(_caps);
            Replace(Signals, AllSignals.Where(s => signals.Contains(s.Key) || s.Key == _form.Signal));
            Replace(BitDepths, AllBitDepths.Where(b => _form.OfferedBitDepths(_caps, ModeClock()).Contains(b.Value)));
            Replace(Formats, AllFormats.Where(f => _form.OfferedFormats(_caps, ModeClock()).Contains(f.Value)));
            var ycc = _form.ColorFormat is 1 or 2;
            Replace(Ranges, _form.OfferedRanges().Select(r => new IntChoice(PGeneratorOutputForm.RangeLabel(r, _form.BitDepth, ycc), r)));

            SelectedMode = Modes.FirstOrDefault(m => m.Value == _form.ModeIndex);
            SelectedSignal = Signals.FirstOrDefault(s => s.Key == _form.Signal);
            SelectedBitDepth = BitDepths.FirstOrDefault(b => b.Value == _form.BitDepth);
            SelectedFormat = Formats.FirstOrDefault(f => f.Value == _form.ColorFormat);
            Replace(ColorimetryChoices, !dv ? [new IntChoice("BT.709", 2), new IntChoice("BT.2020", 9)]
                : _form.DvTransport == "lldv" || _form.StandardDvColorimetry is null ? [new IntChoice("BT.2020", 9)]
                : [new IntChoice("Default (AVI C=0)", 0), new IntChoice("BT.2020", 9)]);
            SelectedColorimetry = ColorimetryChoices.FirstOrDefault(c => c.Value == _form.AviColorimetry);
            SelectedRange = Ranges.FirstOrDefault(r => r.Value == _form.Range);
            SelectedEotf = EotfChoices.FirstOrDefault(e => e.Value == _form.Eotf);
            SelectedPrimaries = PrimariesChoices.FirstOrDefault(p => p.Value == _form.Primaries);
            SelectedTransport = TransportChoices.FirstOrDefault(t => t.Key == _form.DvTransport);
            SelectedMapMode = MapModeChoices.FirstOrDefault(m => m.Value == _form.DvMapMode);
            MaxLuma = (decimal)_form.MaxLuma;
            MinLuma = (decimal)_form.MinLuma;
            MaxCll = _form.MaxCll;
            MaxFall = _form.MaxFall;
            IsHdr = _form.Signal is "hdr10" or "hlg";
            IsDv = dv;
            RefreshDerived();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshDerived()
    {
        Changed = !_form.SameAs(_saved);
        var display = _caps.DvDisplay;
        HasDvDisplay = display is not null;
        DvDisplayFacts = display is null
            ? ""
            : $"Display (EDID): peak {display.MaxNits:0} cd/m² · black {display.MinNits.ToString("0.####", CultureInfo.InvariantCulture)} cd/m²"
              + (display.Interface.Length > 0 ? " · " + display.Interface : "");
        DvWarnings = display is null ? "" : string.Join("\n", _form.DvWarnings(display));
        Problems = string.Join(" ", _form.Problems());
        UseDisplayLumaCommand.NotifyCanExecuteChanged();
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        var list = items.ToList();
        if (target.SequenceEqual(list)) return;
        target.Clear();
        foreach (var item in list) target.Add(item);
    }

    /// <summary>Copies an edit into the form, then shows the choices that now fit.</summary>
    private void Edit(Action<PGeneratorOutputForm> change)
    {
        if (_syncing) return;
        change(_form);
        Status = "";
        Sync();
    }

    partial void OnSelectedModeChanged(IntChoice? value) { if (value is not null) Edit(f => f.ModeIndex = value.Value); }

    partial void OnSelectedSignalChanged(KeyChoice? value)
    {
        if (value is null || _syncing || value.Key == _form.Signal) return;
        var fromDisplay = _form.ChangeSignal(value.Key, _caps);
        // The last output used for this signal mode is a better start than the fixed defaults.
        if (PGeneratorOutputForm.RemembersProfile(value.Key) && _settings?.OutputProfiles.TryGetValue(value.Key, out var profile) == true)
            _form.ApplyProfile(profile, _caps, ModeClock());
        Sync();
        Status = fromDisplay ? "Dolby Vision Max/Min Luma set to the display's peak and black from its EDID. Press Apply to output them." : "";
    }

    /// <summary>The device's active output is the latest profile used for its signal mode.</summary>
    private void RememberProfile(PGeneratorOutputForm active)
    {
        if (_settings is null || !PGeneratorOutputForm.RemembersProfile(active.Signal)) return;
        var profile = active.Profile();
        if (_settings.OutputProfiles.TryGetValue(active.Signal, out var known) && known.SequenceEqual(profile)) return;
        _settings.OutputProfiles[active.Signal] = profile;
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Remembering the profile is a convenience; the output itself is unaffected.
        }
    }

    partial void OnSelectedBitDepthChanged(IntChoice? value) { if (value is not null) Edit(f => f.BitDepth = value.Value); }
    partial void OnSelectedFormatChanged(IntChoice? value) { if (value is not null) Edit(f => f.ColorFormat = value.Value); }
    partial void OnSelectedColorimetryChanged(IntChoice? value)
    {
        if (value is null) return;
        Edit(f =>
        {
            if (f.Signal != "dv") f.Colorimetry = value.Value;
            else if (f.DvTransport == "standard" && f.StandardDvColorimetry.HasValue)
                f.StandardDvColorimetry = value.Value;
        });
    }
    partial void OnSelectedRangeChanged(IntChoice? value) { if (value is not null) Edit(f => f.Range = value.Value); }
    partial void OnSelectedEotfChanged(IntChoice? value) { if (value is not null) Edit(f => f.Eotf = value.Value); }
    partial void OnSelectedPrimariesChanged(IntChoice? value) { if (value is not null) Edit(f => f.Primaries = value.Value); }
    partial void OnSelectedTransportChanged(KeyChoice? value) { if (value is not null) Edit(f => f.DvTransport = value.Key); }
    partial void OnSelectedMapModeChanged(IntChoice? value) { if (value is not null) Edit(f => f.DvMapMode = value.Value); }
    partial void OnMaxLumaChanged(decimal? value) { if (value is { } v) Edit(f => f.MaxLuma = (double)v); }
    partial void OnMinLumaChanged(decimal? value) { if (value is { } v) Edit(f => f.MinLuma = (double)v); }
    partial void OnMaxCllChanged(decimal? value) { if (value is { } v) Edit(f => f.MaxCll = (int)v); }
    partial void OnMaxFallChanged(decimal? value) { if (value is { } v) Edit(f => f.MaxFall = (int)v); }
}
