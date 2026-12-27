using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Lg;
using Tpgc.Lg.Display;
using Tpgc.Lg.Protocol;

namespace Tpgc.App.ViewModels;

/// <summary>Display Control: the picture-settings grid and the picture-mode actions.</summary>
public partial class LgPageViewModel
{
    private LgDisplayControlSnapshot? _snapshot;

    public ObservableCollection<LgDisplayControlCellViewModel> DisplayControls { get; } = [];

    /// <summary>"Idle", "Busy", "Ready", "Refresh" or "Connect".</summary>
    [ObservableProperty]
    public partial string DisplayBadge { get; set; } = "Connect";

    [ObservableProperty]
    public partial string DisplayStatus { get; set; } = "Connect display";

    [ObservableProperty]
    public partial bool DisplayStatusIsError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoosePictureMode))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSettingsCommand), nameof(RemoveCalibrationCommand), nameof(ResetPictureModeCommand), nameof(ApplyToAllInputsCommand))]
    public partial bool DisplayPending { get; set; }

    [ObservableProperty]
    public partial bool DisplayLoaded { get; set; }

    private bool CanRefreshSettings() => IsConnected && !DisplayPending && !IsBusy;

    private bool CanRunModeAction() => IsConnected && !DisplayPending && !IsBusy && !PictureModePending && !CalibrationPending;

    [RelayCommand(CanExecute = nameof(CanRefreshSettings))]
    // Read the active input and picture mode before scoping a refresh to the TV settings.
    private Task RefreshSettingsAsync() => RefreshStatusAsync();

    private void ClearDisplayControls()
    {
        _snapshot = null;
        DisplayControls.Clear();
        DisplayLoaded = false;
        DisplayStatusIsError = false;
        DisplayStatus = "Connect display";
        UpdateDisplayBadge();
    }

    private void UpdateDisplayBadge()
    {
        DisplayBadge = DisplayPending ? "Busy" : !IsConnected ? "Connect" : DisplayLoaded ? "Ready" : "Refresh";
        VerifyThisTvCommand.NotifyCanExecuteChanged();
        TestPanelLightCommand.NotifyCanExecuteChanged();
    }

    private LgPictureScope CurrentScope() => new()
    {
        TvInput = InputKey,
        PictureMode = LgPictureModes.SettingsValue(PictureModeValue, Signal) is { Length: > 0 } sv ? sv : PictureModeValue,
        SignalMode = Signal,
    };

    private async Task RefreshDisplayControlsAsync()
    {
        if (!IsConnected || DisplayPending) return;
        DisplayPending = true;
        DisplayStatusIsError = false;
        DisplayStatus = "Reading picture controls…";
        UpdateDisplayBadge();
        try
        {
            var snapshot = await _lg.ReadDisplayControlsAsync(CurrentScope());
            _snapshot = snapshot;
            // A scoped reply can describe a different input. Keep the unscoped status
            // authoritative, using the secondary read only when the first was empty.
            if (PictureModeValue.Length == 0 && LgJson.TextIfSet(snapshot.Values, "pictureMode") is { Length: > 0 } mode)
                ShowPictureMode(mode);

            ShowGrid(true);
            DisplayLoaded = true;
            DisplayStatus = "Picture controls loaded." + (snapshot.SharedSettingsNote.Length > 0 ? " " + snapshot.SharedSettingsNote : "");
        }
        catch (Exception error)
        {
            DisplayStatusIsError = true;
            DisplayStatus = error.Message.Length > 0 ? error.Message : "Unable to read display controls.";
        }
        finally
        {
            DisplayPending = false;
            UpdateDisplayBadge();
            OnPropertyChanged(nameof(CanChoosePictureMode));
        }
    }

    private void ShowGrid(bool loaded)
    {
        if (_snapshot is null) return;
        var cells = LgDisplayControls.Build(_snapshot.Values, _snapshot.Contracts, _snapshot.PanelLight, _snapshot.UnsupportedKeys, loaded);
        // Keep existing cell objects where the layout is unchanged so open lists and focus survive.
        if (DisplayControls.Select(c => c.Key).SequenceEqual(cells.Select(c => c.Key))
            && DisplayControls.Zip(cells).All(p => p.First.Cell.Kind == p.Second.Kind))
        {
            foreach (var (vm, cell) in DisplayControls.Zip(cells)) vm.Load(cell);
            return;
        }

        DisplayControls.Clear();
        foreach (var cell in cells) DisplayControls.Add(new LgDisplayControlCellViewModel(cell, (vm, value) => _ = CommitAsync(vm, value)));
    }

    private async Task CommitAsync(LgDisplayControlCellViewModel cell, string chosen)
    {
        if (_snapshot is null || !IsConnected) return;
        if (DisplayPending)
        {
            cell.Load(cell.Cell);
            return;
        }

        var snapshot = _snapshot;
        var value = LgDisplayControls.ValueToSend(cell.Cell, chosen);
        snapshot.Contracts.TryGetValue(cell.Key, out var contract);
        DisplayPending = true;
        UpdateDisplayBadge();
        foreach (var other in DisplayControls) other.IsEnabled = false;
        ErrorText = NoticeText = "";
        var refresh = false;
        try
        {
            var result = await _lg.WriteDisplayControlAsync(cell.Label, cell.Key, value, contract, snapshot.Scope, snapshot.Values[cell.Key]);
            if (result.Verified)
            {
                snapshot.Values[cell.Key] = result.Readback?.DeepClone() ?? value.DeepClone();
                NoteVerifiedWrite(snapshot.Scope, cell.Key);
                NoticeText = $"{cell.Label} updated.";
            }
            else
            {
                ErrorText = result.Message.Length > 0 ? result.Message : $"Unable to update {cell.Label}.";
                refresh = true;
            }
        }
        catch (Exception error)
        {
            ErrorText = $"Unable to update {cell.Label}: {error.Message}";
            refresh = true;
        }
        finally
        {
            DisplayPending = false;
            UpdateDisplayBadge();
            // A refused value goes back to what the TV last reported.
            ShowGrid(true);
        }

        if (refresh) await RefreshDisplayControlsAsync();
    }

    /// <summary>Asks, then resets the current picture mode's settings to the TV's defaults.</summary>
    private bool CanRemoveCalibration() => CanRunModeAction() && Signal == "sdr" && PictureModeValue.Length > 0 && !_lg.CalibrationModeActive;

    [RelayCommand(CanExecute = nameof(CanRemoveCalibration))]
    private void RemoveCalibration()
    {
        var mode = PictureModeValue;
        if (Signal != "sdr" || string.IsNullOrEmpty(mode) || _lg.CalibrationModeActive)
        {
            ErrorText = "Select an SDR picture mode and exit calibration mode first.";
            return;
        }
        Ask("Remove SDR calibration?", $"Remove the stored calibration for {mode}? This restores factory colour data and replaces the current LUTs. Picture controls stay as they are.",
            "Remove Calibration", () => RemoveStoredCalibrationAsync(mode));
    }

    private async Task RemoveStoredCalibrationAsync(string mode)
    {
        if (Signal != "sdr" || mode != PictureModeValue || _lg.CalibrationModeActive) return;
        DisplayPending = true;
        ErrorText = NoticeText = "";
        try
        {
            var refused = await _lg.RunAsync("Removing SDR calibration", async _ =>
            {
                var cal = await Tpgc.Lg.Calibration.LgCalibrationSession.ForPictureModeAsync(_lg.Session!, mode, "sdr");
                var start = await cal.StartAsync(cal.UploadSessionBlock);
                if (!start.Ok) throw new InvalidOperationException(start.Message);
                try { return await cal.ClearFactorySlotsAsync(); }
                finally
                {
                    if (!(await cal.EndAsync()).Ok)
                        throw new InvalidOperationException("Calibration exit unconfirmed. Check the TV before continuing.");
                }
            });
            if (refused.Count == 0) NoticeText = "The TV accepted the factory calibration reset.";
            else ErrorText = "Incomplete reset. The TV refused " + string.Join(", ", refused);
        }
        catch (Exception e) { ErrorText = e.Message; }
        finally { DisplayPending = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRunModeAction))]
    private void ResetPictureMode()
    {
        var mode = PictureModeValue;
        var label = SelectedPictureMode?.Label ?? _lg.PictureModeLabel(mode, Signal);
        Ask("Reset picture mode?",
            $"Restore the TV's default picture settings for {label} on this input? Brightness, contrast, panel light, colour, sharpness, gamma, the white balance menu and the other picture controls go back to the TV's defaults; on SDR the reference brightness and contrast are also written through calibration mode. Calibration data stored in the TV (1D and 3D LUTs) stays; on SDR you are asked about it next.",
            "Reset Picture Mode",
            async () =>
            {
                ErrorText = NoticeText = "";
                DisplayPending = true;
                UpdateDisplayBadge();
                var answered = false;
                try
                {
                    var result = await _lg.ResetPictureModeAsync(CurrentScope());
                    answered = result.ErrorCode != "calibration-capability-unavailable";
                    if (result.Ok) NoticeText = result.Message;
                    else ErrorText = result.Message;
                }
                catch (Exception error)
                {
                    ErrorText = error.Message;
                }
                finally
                {
                    DisplayPending = false;
                }
                await RefreshDisplayControlsAsync();
                // The TV keeps its LUTs through a picture reset and uses them again when calibration mode opens.
                // The mode is the one shown here, so sets that cannot report theirs (2020 and 2021) are asked too.
                if (answered && mode == PictureModeValue && CanRemoveCalibration())
                    Ask("Remove the stored calibration too?", $"Picture settings are reset. The TV still holds the 1D and 3D LUTs stored in {label} and uses them again when calibration mode opens. Removing them cannot be undone.",
                        "Remove Calibration", () => RemoveStoredCalibrationAsync(mode));
            });
    }

    /// <summary>Reads the live mode, warns, then copies its settings to every other input.</summary>
    [RelayCommand(CanExecute = nameof(CanRunModeAction))]
    private async Task ApplyToAllInputsAsync()
    {
        ErrorText = NoticeText = "";
        string mode;
        try
        {
            mode = await _lg.RunAsync("Reading LG picture mode", c => c.GetCurrentPictureModeAsync());
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            return;
        }

        var label = mode.Length > 0 ? _lg.PictureModeLabel(mode, Signal) : "the current picture mode";
        Ask("Apply to all inputs?",
            $"The settings of {label} on this input are copied to {label} on every other input. Their own settings for that mode are overwritten and cannot be restored, and the TV never reports which inputs changed.",
            "Apply to All Inputs",
            async () =>
            {
                ErrorText = NoticeText = "";
                DisplayPending = true;
                UpdateDisplayBadge();
                try
                {
                    var result = await _lg.ApplyToAllInputsAsync();
                    if (result.Ok && (result.Confirmed || result.Acknowledged || result.ConfirmationUnavailable)) NoticeText = result.Message;
                    else ErrorText = result.Message;
                }
                catch (Exception error)
                {
                    ErrorText = error.Message;
                }
                finally
                {
                    DisplayPending = false;
                    UpdateDisplayBadge();
                }
            });
    }
}
