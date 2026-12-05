using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Lg;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Display;
using Tpgc.Lg.Protocol;

namespace Tpgc.App.ViewModels;

/// <summary>
/// Verify this TV: a read-only scan of the setting keys the capability data knows for this TV in
/// the current input and picture mode, with the evidence for each, and the optional panel-light
/// test that changes panel brightness one step, reads it back and restores it.
/// </summary>
public partial class LgPageViewModel
{
    private readonly Dictionary<string, LgVerificationRow> _verifyRows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _verifiedWrites = new(StringComparer.Ordinal);
    private readonly HashSet<string> _restoredWrites = new(StringComparer.Ordinal);
    private readonly HashSet<string> _restoreFailed = new(StringComparer.Ordinal);
    private string _evidenceContext = "";
    private LgPictureScope? _verifyScope;

    public ObservableCollection<LgVerificationRow> VerifyRows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(VerifyThisTvCommand), nameof(TestPanelLightCommand))]
    public partial bool VerifyBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestPanelLightCommand))]
    public partial bool VerifyComplete { get; set; }

    [ObservableProperty]
    public partial string VerifyHeader { get; set; } = "";

    [ObservableProperty]
    public partial string VerifyMessage { get; set; } = "Verify this TV reads setting capabilities for the current input and picture mode. It does not change settings.";

    [ObservableProperty]
    public partial bool VerifyError { get; set; }

    [ObservableProperty]
    public partial string VerifySummary { get; set; } = "";

    public bool HasVerification => VerifyHeader.Length > 0;

    public string VerifyButtonLabel => VerifyBusy ? "Verifying…" : "Verify this TV";

    partial void OnVerifyHeaderChanged(string value) => OnPropertyChanged(nameof(HasVerification));

    partial void OnVerifyBusyChanged(bool value) => OnPropertyChanged(nameof(VerifyButtonLabel));

    private static string ContextKey(LgPictureScope scope) => $"{scope.TvInput}|{scope.PictureMode}|{scope.SignalMode}";

    /// <summary>Remembers a write this session confirmed by readback, for the evidence column.</summary>
    private void NoteVerifiedWrite(LgPictureScope scope, string key)
    {
        if (ContextKey(scope) != _evidenceContext)
        {
            _evidenceContext = ContextKey(scope);
            _verifiedWrites.Clear();
            _restoredWrites.Clear();
            _restoreFailed.Clear();
        }
        _verifiedWrites.Add(key);
    }

    private bool CanVerify() => IsConnected && !DisplayPending && !IsBusy && !VerifyBusy;

    private bool CanTestPanelLight() => CanVerify() && VerifyComplete && _snapshot?.PanelLight is { Writable: true, WireKey.Length: > 0 };

    private void Collect(IEnumerable<string> keys, JsonObject values, IReadOnlyDictionary<string, LgSettingContract> contracts, LgPanelLightBinding? binding)
    {
        foreach (var key in keys)
        {
            _verifyRows[key] = new LgVerificationRow(key, values[key] is not null,
                LgVerification.Evidence(key, values, contracts, binding, _verifiedWrites, _restoredWrites, _restoreFailed));
        }
        VerifyRows.Clear();
        foreach (var row in _verifyRows.Values) VerifyRows.Add(row);
        VerifySummary = LgVerification.Summary(_verifyRows.Values);
    }

    [RelayCommand(CanExecute = nameof(CanVerify))]
    private async Task VerifyThisTvAsync()
    {
        await RefreshDisplayControlsAsync();
        var snapshot = _snapshot;
        var session = _lg.Session;
        if (snapshot is null || session is null || snapshot.Scope.TvInput.Length == 0 || snapshot.Scope.PictureMode.Length == 0)
        {
            VerifyError = true;
            VerifyMessage = "The current TV input and picture mode could not be confirmed. Refresh before scanning.";
            return;
        }
        var scope = snapshot.Scope;
        var mode = LgJson.TextIfSet(snapshot.Values, "pictureMode");
        if (ContextKey(scope) != _evidenceContext)
        {
            _evidenceContext = ContextKey(scope);
            _verifiedWrites.Clear();
            _restoredWrites.Clear();
            _restoreFailed.Clear();
        }
        _verifyScope = scope;
        _verifyRows.Clear();
        VerifyBusy = true;
        VerifyComplete = false;
        VerifyError = false;
        VerifyHeader = $"{(session.ModelName.Length > 0 ? session.ModelName : "LG TV")} · {(InputText.Length > 0 ? InputText : scope.TvInput)} · {_lg.PictureModeLabel(scope.PictureMode, Signal)} · {scope.SignalMode.ToUpperInvariant()}";
        VerifyMessage = "Reading settings. No values will be changed.";
        try
        {
            Collect(new[] { "pictureMode" }.Concat(LgDisplayControls.Keys), snapshot.Values, snapshot.Contracts, snapshot.PanelLight);
            var keys = LgVerification.ScanKeys(session.Capabilities).Where(k => !_verifyRows.ContainsKey(k)).Take(LgVerification.MaxScanKeys).ToList();
            for (int offset = 0; offset < keys.Count; offset += LgVerification.BatchSize)
            {
                var batch = keys.Skip(offset).Take(LgVerification.BatchSize).ToList();
                var values = await _lg.RunAsync("Reading TV setting capabilities",
                    c => c.GetPictureSettingsAsync(new[] { "pictureMode" }.Concat(batch), scope));
                var now = LgJson.TextIfSet(values, "pictureMode");
                if (mode.Length > 0 && now.Length > 0 && now != mode)
                    throw new LgException("The TV's picture mode changed. Scan stopped.");
                var contracts = LgSettingContracts.For(session.Capabilities, batch, scope.SignalMode, scope.PictureMode);
                Collect(batch, values, contracts, snapshot.PanelLight);
                VerifyMessage = $"{_verifyRows.Count} keys checked; continuing read-only scan.";
            }
            var status = await _lg.GetStatusAsync();
            if (status.InputKey.Length > 0 && status.InputKey != scope.TvInput)
                throw new LgException("The TV input changed. Scan stopped.");
            VerifyComplete = true;
            VerifyMessage = "Read-only scan complete for this TV, firmware, input and picture mode. No settings changed.";
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            VerifyError = true;
            VerifyMessage = "Scan incomplete: " + (error.Message.Length > 0 ? error.Message : "TV read failed");
        }
        finally
        {
            VerifyBusy = false;
        }
    }

    /// <summary>Asks, then changes panel brightness one step, reads it back, restores it and verifies.</summary>
    [RelayCommand(CanExecute = nameof(CanTestPanelLight))]
    private void TestPanelLight()
    {
        Ask("Test panel-light write?",
            "Temporarily change panel brightness by one step, read it back, then restore and verify the original value? No LUTs or picture modes are reset. Do not change the TV input or picture mode during the test.",
            "Run Test",
            RunPanelLightTestAsync);
    }

    private async Task RunPanelLightTestAsync()
    {
        if (_snapshot is not { PanelLight: { Writable: true } binding } snapshot) return;
        var key = binding.WireKey;
        snapshot.Contracts.TryGetValue(key, out var contract);
        var original = snapshot.Values[key];
        if (original is not JsonValue originalValue || !originalValue.TryGetValue<double>(out var start) && !double.TryParse(original.ToString(), out start))
        {
            VerifyError = true;
            VerifyMessage = "The TV did not report a panel-light value to test.";
            return;
        }
        var startValue = (int)Math.Round(start);
        var probe = startValue >= 100 ? startValue - 1 : startValue + 1;
        VerifyBusy = true;
        VerifyError = false;
        VerifyMessage = "Testing panel light and restoring its original value…";
        DisplayPending = true;
        UpdateDisplayBadge();
        try
        {
            var changed = await _lg.WriteDisplayControlAsync(binding.Label, key, JsonValue.Create(probe), contract, snapshot.Scope, original);
            var restore = await _lg.WriteDisplayControlAsync(binding.Label, key, JsonValue.Create(startValue), contract, snapshot.Scope, changed.Readback ?? JsonValue.Create(probe));
            if (changed.Verified && restore.Verified)
            {
                _restoredWrites.Add(key);
                _restoreFailed.Remove(key);
                VerifyMessage = $"{binding.Label} changed to {probe}, read back, and restored to {startValue}.";
            }
            else if (!restore.Verified)
            {
                _restoreFailed.Add(key);
                VerifyError = true;
                VerifyMessage = $"{binding.Label} could not be confirmed back at {startValue}. Check it in the TV menu before continuing.";
            }
            else
            {
                VerifyError = true;
                VerifyMessage = $"The TV did not confirm the test change ({changed.Message}). {binding.Label} is back at {startValue}.";
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _restoreFailed.Add(key);
            VerifyError = true;
            VerifyMessage = $"The test stopped: {error.Message}. Check panel brightness in the TV menu before continuing.";
        }
        finally
        {
            DisplayPending = false;
            VerifyBusy = false;
            UpdateDisplayBadge();
        }
        await RefreshDisplayControlsAsync();
        if (_snapshot is { } now) Collect([key], now.Values, now.Contracts, now.PanelLight);
    }
}
