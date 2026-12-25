using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Settings;
using Tpgc.Lg;

namespace Tpgc.App.ViewModels;

/// <summary>An LG TV found on the network, with whether this computer holds a pairing for it.</summary>
public sealed record LgFoundTv(string Name, string Address, bool Saved)
{
    public override string ToString() => $"{Name} ({Address})" + (Saved ? " — saved pairing" : "");
}

/// <summary>An entry of the calibration history.</summary>

public partial class LgPageViewModel : PageViewModel
{
    private readonly LgService _lg;
    private readonly SettingsStore _store;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _commandTimer;
    private TaskCompletionSource<string?>? _pinRequest;
    private CancellationTokenSource? _pairing;
    private bool _suppressModeChange;
    private bool _suppressCalibrationChange;
    private bool _hasSavedKey;

    /// <summary>Restarts the pattern renderer after a picture-mode switch, or null when the generator has none to restart.</summary>
    public Func<Task>? RestartRenderer { get; set; }

    public LgPageViewModel(LgService lg, SettingsStore store, AppSettings settings)
    {
        _lg = lg;
        _store = store;
        _settings = settings;
        SetAddress(settings.LgAddress ?? "", "Stored address");
        if (Address.Length == 0) _ = FillRememberedAddressAsync();
        else _ = UpdateSavedKeyAsync();
        _commandTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _commandTimer.Tick += (_, _) => UpdateCommandBanner();
        _lg.CommandChanged += () => Dispatcher.UIThread.Post(UpdateCommandBanner);
        // Another page (the generator) can connect to the TV; keep this page in step.
        _lg.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (IsConnected == _lg.IsConnected) return;
            IsConnected = _lg.IsConnected;
            if (IsConnected && Address.Trim().Length == 0) Address = _lg.Address;
            UpdateBadge();
            if (IsConnected) _ = ReadStatusQuietlyAsync();
            else ClearTvState();
        });
        UpdateBadge();
        _ = DetectOnStartAsync();
    }

    private async Task FillRememberedAddressAsync()
    {
        var remembered = await _lg.RememberedAddressAsync();
        if (remembered.Length > 0 && Address.Trim().Length == 0) SetAddress(remembered, "Remembered pairing");
        await UpdateSavedKeyAsync();
    }

    public override string Title => "LG TV";
    public override string Icon => Icons.Tv;

    public ObservableCollection<LgFoundTv> FoundTvs { get; } = [];

    public ObservableCollection<LgPictureModeOption> PictureModes { get; } = [];


    [ObservableProperty]
    public partial string Address { get; set; } = "";

    [ObservableProperty]
    public partial LgFoundTv? SelectedFound { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected), nameof(CanChoosePictureMode), nameof(CanToggleCalibration))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(PairWithPinCommand), nameof(DisconnectCommand), nameof(RefreshStatusCommand),
        nameof(RefreshSettingsCommand), nameof(RemoveCalibrationCommand), nameof(ResetPictureModeCommand), nameof(ApplyToAllInputsCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoosePictureMode), nameof(CanToggleCalibration))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(PairWithPinCommand), nameof(DisconnectCommand), nameof(RefreshStatusCommand),
        nameof(FindCommand), nameof(ForgetPairingCommand), nameof(RefreshSettingsCommand), nameof(RemoveCalibrationCommand), nameof(ResetPictureModeCommand), nameof(ApplyToAllInputsCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>The badge: Checking..., Enter PIN, Pairing, Connected, Disconnected, Paired, Ready to Pair or Needs IP.</summary>
    [ObservableProperty]
    public partial string BadgeText { get; set; } = "Checking...";

    /// <summary>"good", "warn" or "idle": the badge colour.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BadgeGood), nameof(BadgeWarn), nameof(BadgeIdle))]
    public partial string BadgeState { get; set; } = "idle";

    public bool BadgeGood => BadgeState == "good";
    public bool BadgeWarn => BadgeState == "warn";
    public bool BadgeIdle => BadgeState == "idle";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Not connected";

    [ObservableProperty]
    public partial string WorkflowHint { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial string NoticeText { get; set; } = "";

    [ObservableProperty]
    public partial string CommandBanner { get; set; } = "";

    [ObservableProperty]
    public partial bool IsPinVisible { get; set; }

    [ObservableProperty]
    public partial string PinText { get; set; } = "";

    [ObservableProperty]
    public partial string ModelText { get; set; } = "";

    [ObservableProperty]
    public partial string SoftwareText { get; set; } = "";

    [ObservableProperty]
    public partial string SignalText { get; set; } = "";

    [ObservableProperty]
    public partial string InputText { get; set; } = "";

    [ObservableProperty]
    public partial bool InputMissing { get; set; }

    /// <summary>The picture mode the TV reported, as its menu value.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCalibrationCommand))]
    public partial string PictureModeValue { get; set; } = "";

    [ObservableProperty]
    public partial LgPictureModeOption? SelectedPictureMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoosePictureMode), nameof(CanToggleCalibration))]
    public partial bool PictureModePending { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleCalibration), nameof(CanChoosePictureMode))]
    public partial bool CalibrationMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleCalibration), nameof(CanChoosePictureMode))]
    public partial bool CalibrationPending { get; set; }

    /// <summary>The signal family of the TV's current mode: "sdr", "hdr10" or "dv".</summary>
    public string Signal { get; private set; } = "";

    /// <summary>The input key, for example "hdmi1", used to scope settings.</summary>
    public string InputKey { get; private set; } = "";

    public bool IsDisconnected => !IsConnected;

    public bool CanChoosePictureMode => IsConnected && !(ManualModeRequired && CalibrationMode)
        && !PictureModePending && !CalibrationPending && !IsBusy && !DisplayPending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleCalibration), nameof(CanChoosePictureMode))]
    public partial bool ManualModeRequired { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleCalibration))]
    public partial bool ManualModeConfirmed { get; set; }

    public bool CanToggleCalibration => IsConnected && !CalibrationPending && !PictureModePending && !IsBusy
        && (CalibrationMode || !ManualModeRequired || ManualModeConfirmed);

    internal void RefreshManualSignal()
    {
        if (ManualModeRequired && !CalibrationMode && Signal != _settings.CalibrationSignal)
            ShowPictureMode("");
    }

    internal string ConfirmedMode(string signal, LgTvStatus? current = null)
    {
        if (!ManualModeRequired || !ManualModeConfirmed || Signal != signal || !IsConnected) return "";
        if (current is not null && (current.Model != LastStatus?.Model || current.InputKey != InputKey
            || current.InputAppId != LastStatus?.InputAppId)) return "";
        return PictureModeValue;
    }

    partial void OnManualModeConfirmedChanged(bool value)
    {
        if (!ManualModeRequired) return;
        if (value && SelectedPictureMode is null) { ManualModeConfirmed = false; return; }
        PictureModeValue = value ? SelectedPictureMode!.Value : "";
    }

    public bool HasCommandBanner => CommandBanner.Length > 0;

    partial void OnCommandBannerChanged(string value) => OnPropertyChanged(nameof(HasCommandBanner));

    partial void OnAddressChanged(string value)
    {
        NoteTypedAddress();
        _ = UpdateSavedKeyAsync();
    }

    partial void OnSelectedFoundChanged(LgFoundTv? value)
    {
        if (value is not null) SetAddress(value.Address, "Found on network");
    }

    private async Task UpdateSavedKeyAsync()
    {
        _hasSavedKey = await _lg.HasSavedKeyAsync(Address);
        UpdateBadge();
    }

    private void UpdateCommandBanner()
    {
        var command = _lg.CurrentCommand;
        if (command.Length == 0)
        {
            CommandBanner = "";
            _commandTimer.Stop();
            return;
        }

        var seconds = (int)(DateTime.UtcNow - _lg.CommandStartedUtc).TotalSeconds;
        CommandBanner = $"{command}… {seconds} s";
        if (!_commandTimer.IsEnabled) _commandTimer.Start();
    }

    private void UpdateBadge()
    {
        string badge, state, hint;
        if (IsPinVisible)
        {
            (badge, state, hint) = ("Enter PIN", "warn", "Enter the PIN shown on the LG TV to finish pairing.");
        }
        else if (_pairing is not null)
        {
            (badge, state, hint) = ("Pairing", "warn", "Asking the TV to show a PIN…");
        }
        else if (IsConnected)
        {
            (badge, state, hint) = ("Connected", "good", "Connected with the saved pairing. Choose a picture mode, or change picture settings under Display Control.");
        }
        else if (Address.Trim().Length == 0)
        {
            (badge, state, hint) = ("Needs IP", "idle", "No LG TV address is available yet. Use Find, or type the TV's address.");
        }
        else if (_hasSavedKey)
        {
            (badge, state, hint) = ("Paired", "good", "Saved LG pairing is available. Connect to use it; the TV does not ask again.");
        }
        else
        {
            (badge, state, hint) = ("Ready to Pair", "warn", "This TV is not paired yet. Connect shows an accept prompt on the TV; Pair With PIN shows a PIN to type here.");
        }

        BadgeText = badge;
        BadgeState = state;
        WorkflowHint = hint;
        StatusText = IsConnected
            ? (_lg.Session is { } session && session.Name.Length > 0 ? $"Connected to {session.Name}" : "Connected")
            : "Not connected";
        if (IsConnected) DetectVisible = false;
        UpdateStatusMeta();
    }

    private bool CanFind() => !IsBusy;

    /// <summary>Looks for LG TVs on the local network.</summary>
    [RelayCommand(CanExecute = nameof(CanFind))]
    private async Task FindAsync()
    {
        IsBusy = true;
        SearchText = "Scanning the local network…";
        try
        {
            var devices = await _lg.DiscoverAsync();
            var saved = await _lg.SavedAddressesAsync();
            FoundTvs.Clear();
            foreach (var device in devices.GroupBy(d => d.Address).Select(g => g.First()))
            {
                FoundTvs.Add(new LgFoundTv(device.Name.Length > 0 ? device.Name : "LG TV", device.Address, saved.Contains(device.Address)));
            }
            SearchText = FoundTvs.Count switch
            {
                0 => "None found. The TV must be on and on the same network. Type its address instead.",
                1 => "1 LG TV found. Choose it to use its address.",
                _ => $"{FoundTvs.Count} LG TVs found. Choose one to use its address.",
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
        ErrorText = NoticeText = "";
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
            await AfterConnectAsync(address);
        }
        catch (LgException error) when (error.NeedsPinPairing)
        {
            ErrorText = "This TV asks for PIN pairing. Use Pair With PIN.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            IsBusy = false;
            UpdateBadge();
        }
    }

    private async Task AfterConnectAsync(string address)
    {
        IsConnected = true;
        _settings.LgAddress = address;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText = $"The settings could not be saved: {error.Message}";
        }
        _hasSavedKey = true;
        await ReadStatusAsync();
    }

    /// <summary>Pairs by PIN: the TV shows a PIN, the operator types it here.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task PairWithPinAsync()
    {
        var address = Address.Trim();
        ErrorText = NoticeText = "";
        if (address.Length == 0)
        {
            ErrorText = "Enter the address of the TV, or use Find.";
            return;
        }
        IsBusy = true;
        _pairing = new CancellationTokenSource();
        UpdateBadge();
        try
        {
            await _lg.PairWithPinAsync(address, WaitForPinAsync,
                () => Dispatcher.UIThread.Post(() => { PinText = ""; IsPinVisible = true; UpdateBadge(); }),
                _pairing.Token);
            await AfterConnectAsync(address);
            NoticeText = "LG TV PIN pairing completed. Later connections use the saved key.";
        }
        catch (OperationCanceledException)
        {
            ErrorText = "PIN pairing cancelled.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            IsPinVisible = false;
            _pinRequest = null;
            _pairing?.Dispose();
            _pairing = null;
            IsBusy = false;
            UpdateBadge();
        }
    }

    private Task<string?> WaitForPinAsync(CancellationToken cancellationToken)
    {
        var request = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => request.TrySetResult(null));
        _pinRequest = request;
        return request.Task;
    }

    [RelayCommand]
    private void SubmitPin()
    {
        var pin = new string(PinText.Where(char.IsDigit).ToArray());
        if (pin.Length is < 4 or > 8)
        {
            ErrorText = "Type the 4 to 8 digit PIN shown on the TV.";
            return;
        }
        ErrorText = "";
        IsPinVisible = false;
        UpdateBadge();
        _pinRequest?.TrySetResult(pin);
    }

    [RelayCommand]
    private void CancelPin()
    {
        _pinRequest?.TrySetResult(null);
        _pairing?.Cancel();
    }

    private bool CanUseTv() => IsConnected && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUseTv))]
    private async Task DisconnectAsync()
    {
        await _lg.DisconnectAsync();
        IsConnected = false;
        ClearTvState();
        UpdateBadge();
    }

    private void ClearTvState()
    {
        ManualModeConfirmed = ManualModeRequired = false;
        LastStatus = null;
        Signal = InputKey = "";
        ModelText = SoftwareText = SignalText = InputText = PictureModeValue = "";
        InputMissing = false;
        _suppressModeChange = true;
        PictureModes.Clear();
        SelectedPictureMode = null;
        _suppressModeChange = false;
        SetCalibrationQuietly(false);
        ClearDisplayControls();
    }

    private bool CanForget() => !IsBusy;

    /// <summary>Asks, then forgets the saved pairing for the TV at the address.</summary>
    [RelayCommand(CanExecute = nameof(CanForget))]
    private void ForgetPairing()
    {
        var address = Address.Trim();
        if (address.Length == 0 && !IsConnected)
        {
            ErrorText = "Choose or type the address of the TV whose pairing to forget.";
            return;
        }
        Ask("Forget pairing?",
            $"The saved pairing key for the TV at {(address.Length > 0 ? address : "this address")} is deleted{(IsConnected ? " and the TV is disconnected" : "")}. The next connection asks on the TV again.",
            "Forget Pairing",
            async () =>
            {
                ErrorText = NoticeText = "";
                try
                {
                    var forgotten = await _lg.ForgetAsync(address);
                    IsConnected = _lg.IsConnected;
                    if (!IsConnected) ClearTvState();
                    _hasSavedKey = false;
                    NoticeText = forgotten ? "Pairing forgotten." : "No saved pairing was found for that address.";
                }
                catch (Exception error)
                {
                    ErrorText = error.Message;
                }
                UpdateBadge();
            });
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
        LastStatus = status;
        StatusTime = DateTimeOffset.UtcNow;
        ModelText = status.Name.Length > 0 && status.Name != status.Model ? $"{status.Model} ({status.Name})" : status.Model;
        SoftwareText = status.Software;
        InputKey = status.InputKey;
        InputMissing = status.Input.Length == 0;
        InputText = InputMissing ? "Not reported by TV" : status.Input;
        ShowPictureMode(status.PictureMode);
        SetCalibrationQuietly(_lg.CalibrationModeActive);
        await RefreshDisplayControlsAsync();
    }

    private LgTvStatus? LastStatus { get; set; }
    private DateTimeOffset StatusTime { get; set; }

    internal LgModeDiagnostic? ModeDiagnostic() => LastStatus is { } tv
        ? new(StatusTime, tv.Model, tv.Software, tv.PictureMode, tv.Signal, _settings.CalibrationSignal,
            Signal, PictureModeValue, _lg.Session?.Generation.PictureModeReadForbidden, PictureModes.Count)
        : null;

    private void ShowPictureMode(string reported)
    {
        ManualModeConfirmed = false;
        ManualModeRequired = reported.Length == 0 && _lg.Session?.Generation.PictureModeReadForbidden == true;
        Signal = LgPictureModeMenu.MenuSignal(reported, _settings.CalibrationSignal);
        var label = Signal switch { "dv" => "Dolby Vision", "hdr10" => "HDR10 or HLG", "hlg" => "HLG", _ => "SDR" };
        SignalText = reported.Length > 0 ? label : $"TV did not report a mode. Showing {label} from Calibration > Targets.";
        PictureModeValue = _lg.CanonicalPictureMode(reported, Signal);
        _suppressModeChange = true;
        try
        {
            PictureModes.Clear();
            foreach (var option in _lg.PictureModeOptions(Signal, PictureModeValue))
            {
                if (ManualModeRequired && LgPictureModes.CalibrationMode(option.Value, _lg.Session?.Capabilities, Signal).Length == 0)
                    continue;
                PictureModes.Add(option);
            }
            SelectedPictureMode = PictureModes.FirstOrDefault(o => o.Value == PictureModeValue);
        }
        finally
        {
            _suppressModeChange = false;
        }
    }

    partial void OnSelectedPictureModeChanged(LgPictureModeOption? value)
    {
        if (_suppressModeChange) return;
        if (ManualModeRequired)
        {
            ManualModeConfirmed = false;
            return;
        }
        if (value is null || value.Value == PictureModeValue) return;
        _ = ChangePictureModeAsync(value);
    }

    private async Task ChangePictureModeAsync(LgPictureModeOption option)
    {
        ErrorText = NoticeText = "";
        PictureModePending = true;
        try
        {
            var result = await _lg.SelectPictureModeAsync(option.Value, Signal, InputKey);
            if (result.Verified)
            {
                NoticeText = $"LG picture mode set to {option.Label}.";
                // The switch resets the TV's HDMI link; resynchronise the pattern renderer, as the reference does,
                // only when the mode really changed (not when the TV was already on it).
                if (RestartRenderer is { } restart && result.Route != "already-active" && !string.Equals(result.Before, result.After, StringComparison.Ordinal))
                {
                    try
                    {
                        await restart();
                    }
                    catch (Exception error)
                    {
                        NoticeText += " The pattern renderer did not restart: " + error.Message;
                    }
                }
            }
            else if (result.Switched)
            {
                // 2021-or-older sets switch on an accepted bridge write but cannot report the mode.
                NoticeText = result.Message.Length > 0 ? result.Message : $"LG accepted {option.Label}; confirm the mode on the TV.";
            }
            else
            {
                var now = result.After.Length > 0 ? $" The TV is on {_lg.PictureModeLabel(result.After, Signal)}." : "";
                ErrorText = (result.Message.Length > 0 ? result.Message : "Unable to change LG picture mode.") + now;
            }
            // Show what the TV reads back, whichever way it went.
            var mode = await _lg.RunAsync("Reading LG picture mode", c => c.GetCurrentPictureModeAsync());
            ShowPictureMode(mode.Length > 0 ? mode : result.After);
            if (_lg.CalibrationModeActive != CalibrationMode) SetCalibrationQuietly(_lg.CalibrationModeActive);
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            ShowPictureMode(PictureModeValue);
        }
        finally
        {
            PictureModePending = false;
        }
        await RefreshDisplayControlsAsync();
    }

    private void SetCalibrationQuietly(bool value)
    {
        _suppressCalibrationChange = true;
        CalibrationMode = value;
        _suppressCalibrationChange = false;
    }

    partial void OnCalibrationModeChanged(bool value)
    {
        if (_suppressCalibrationChange) return;
        _ = ToggleCalibrationAsync(value);
    }

    private async Task ToggleCalibrationAsync(bool enable)
    {
        ErrorText = NoticeText = "";
        if (!IsConnected)
        {
            ErrorText = "Connect the LG TV first.";
            SetCalibrationQuietly(!enable);
            return;
        }
        CalibrationPending = true;
        try
        {
            var mode = PictureModeValue;
            var result = enable
                ? await _lg.StartCalibrationModeAsync(mode, Signal)
                : await _lg.EndCalibrationModeAsync(mode, Signal);
            if (result.Ok)
            {
                NoticeText = result.Message;
            }
            else
            {
                ErrorText = result.Message;
                SetCalibrationQuietly(_lg.CalibrationModeActive);
            }
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            SetCalibrationQuietly(_lg.CalibrationModeActive);
        }
        finally
        {
            CalibrationPending = false;
            RefreshManualSignal();
        }
    }

    // ---- Confirmation prompt (shown inline on the page) ----

    private Func<Task>? _confirmAction;

    [ObservableProperty]
    public partial bool IsConfirmVisible { get; set; }

    [ObservableProperty]
    public partial string ConfirmTitle { get; set; } = "";

    [ObservableProperty]
    public partial string ConfirmText { get; set; } = "";

    [ObservableProperty]
    public partial string ConfirmButtonText { get; set; } = "";

    private void Ask(string title, string text, string button, Func<Task> action)
    {
        ConfirmTitle = title;
        ConfirmText = text;
        ConfirmButtonText = button;
        _confirmAction = action;
        IsConfirmVisible = true;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        var action = _confirmAction;
        _confirmAction = null;
        IsConfirmVisible = false;
        if (action is not null) await action();
    }

    [RelayCommand]
    private void CancelConfirm()
    {
        _confirmAction = null;
        IsConfirmVisible = false;
    }
}
