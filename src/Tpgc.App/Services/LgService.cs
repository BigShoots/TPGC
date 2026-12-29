using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Tpgc.Lg;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Discovery;
using Tpgc.Lg.Display;
using Tpgc.Lg.Pairing;
using Tpgc.Lg.Protocol;

namespace Tpgc.App.Services;

/// <summary>What the TV says about itself and what it is showing.</summary>
/// <param name="Model">The retail model name.</param>
/// <param name="Name">The TV's own name.</param>
/// <param name="Software">The firmware version.</param>
/// <param name="PictureMode">The picture mode as the TV reports it.</param>
/// <param name="Signal">"sdr", "hdr10" (HDR10 or HLG), "dv", or empty.</param>
/// <param name="Input">The input as shown to the operator.</param>
/// <param name="InputKey">The input key used to scope settings, for example "hdmi1", or empty.</param>
/// <param name="InputAppId">The webOS app id of the foreground input.</param>
public sealed record LgTvStatus(string Model, string Name, string Software, string PictureMode, string Signal, string Input, string InputKey = "", string InputAppId = "");

/// <summary>Everything the display-control grid needs from one read of the TV.</summary>
public sealed record LgDisplayControlSnapshot(
    JsonObject Values,
    IReadOnlyDictionary<string, string> UnsupportedKeys,
    IReadOnlyDictionary<string, LgSettingContract> Contracts,
    LgPanelLightBinding PanelLight,
    LgPictureScope Scope,
    string SharedSettingsNote);

/// <summary>
/// Owns the connection to the LG TV. The LG Display page, Auto Cal and the TV's
/// internal pattern generator all use this one connection.
/// </summary>
public sealed class LgService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _lane = new(1, 1);
    private readonly LgKeyStore _keys;
    private readonly LgGamutMemory _gamut;
    private LgCalibrationSession? _calibration;

    public LgService(string dataDirectory)
    {
        var folder = Path.Combine(dataDirectory, "lg");
        Directory.CreateDirectory(folder);
        _keys = new LgKeyStore(Path.Combine(folder, "clients.json"));
        _gamut = new LgGamutMemory(Path.Combine(folder, "gamut-before-calibration.json"));
    }

    public LgSession? Session { get; private set; }

    public LgTvClient? Client { get; private set; }

    public string Address { get; private set; } = "";

    public bool IsConnected => Session is not null;

    /// <summary>True while this application holds the TV in calibration mode.</summary>
    public bool CalibrationModeActive => _calibration?.IsActive == true;

    /// <summary>The picture mode calibration mode was entered for, or empty.</summary>
    public string CalibrationPictureMode => _calibration?.IsActive == true ? _calibration.ActivePictureMode : "";

    /// <summary>
    /// The picture mode this connection last asked the TV to switch to, or empty. It goes with the
    /// connection: a new connection (or none) starts empty.
    /// </summary>
    public string LastRequestedPictureMode => Client?.LastRequestedPictureMode ?? "";

    /// <summary>The LG command in progress, or empty when the TV lane is idle.</summary>
    public string CurrentCommand { get; private set; } = "";

    /// <summary>When the current command started.</summary>
    public DateTime CommandStartedUtc { get; private set; }

    /// <summary>Raised after the connection is opened or closed.</summary>
    public event Action? Changed;

    /// <summary>Runs before the TV link closes, while it still works (the TV pattern generator switches its pattern off).</summary>
    public Func<Task>? BeforeClose { get; set; }

    /// <summary>Raised when an LG command starts or finishes.</summary>
    public event Action? CommandChanged;

    /// <summary>
    /// Address of the TV this computer last connected to, from the pairing keys; empty when
    /// no TV has been paired yet.
    /// </summary>
    public async Task<string> RememberedAddressAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var clients = await _keys.LoadAsync(cancellationToken);
            var last = LgJson.TextIfSet(clients, "ip");
            if (last.Length > 0) return last;
            return (await _keys.ListAsync(cancellationToken)).Select(e => e.LastIp).FirstOrDefault(ip => ip.Length > 0) ?? "";
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>True when a pairing key is saved for the TV at this address.</summary>
    public async Task<bool> HasSavedKeyAsync(string address, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        try
        {
            return (await _keys.FindClientKeyForAddressAsync(address.Trim(), cancellationToken)).Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The addresses of TVs with a saved pairing.</summary>
    public async Task<IReadOnlyCollection<string>> SavedAddressesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return (await _keys.ListAsync(cancellationToken)).Where(e => e.ClientKey.Length > 0 && e.LastIp.Length > 0).Select(e => e.LastIp).ToHashSet();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Looks for LG TVs on the local network.</summary>
    public Task<IReadOnlyList<LgDiscoveredDevice>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        LgDiscovery.DiscoverAsync(cancellationToken: cancellationToken);

    /// <summary>
    /// Connects to the TV at the given address. A TV that has not been paired with this
    /// computer shows a prompt on its screen; <paramref name="promptShown"/> is called
    /// when it does, and the call returns once the user has accepted on the TV.
    /// </summary>
    public async Task ConnectAsync(string address, Action? promptShown = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await CloseCoreAsync();
            var key = await _keys.FindClientKeyForAddressAsync(address, cancellationToken);
            var session = await LgSession.OpenAsync(address, key.Length > 0 ? key : null, new LgSessionOptions
            {
                AllowPairing = true,
                PairingPromptShown = promptShown,
                GamutBeforeCalibration = _gamut,
            }, cancellationToken);
            await AdoptAsync(session, address, cancellationToken);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Pairs with the TV by PIN, saves the new key and connects with it.
    /// <paramref name="pinProvider"/> is called once the TV shows its PIN and
    /// returns the digits the operator typed, or null to give up.
    /// </summary>
    public async Task PairWithPinAsync(string address, Func<CancellationToken, Task<string?>> pinProvider, Action? pinShown = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await CloseCoreAsync();
            var existing = await _keys.FindClientKeyForAddressAsync(address, cancellationToken);
            var paired = await LgPairing.PairWithPinAsync(address, existing.Length > 0 ? existing : null, pinProvider, new LgSessionOptions(),
                new LgPinPairingOptions { PinShown = pinShown }, cancellationToken);
            try
            {
                await _keys.RecordConnectionAsync(paired, cancellationToken);
            }
            catch (IOException)
            {
                // The key is still used for this connection.
            }

            var session = await LgSession.OpenAsync(address, paired.ClientKey, new LgSessionOptions { GamutBeforeCalibration = _gamut }, cancellationToken);
            await AdoptAsync(session, address, cancellationToken);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task AdoptAsync(LgSession session, string address, CancellationToken cancellationToken)
    {
        try
        {
            await _keys.RecordConnectionAsync(session.ToConnectResult(), cancellationToken);
        }
        catch (IOException)
        {
            // The TV is connected; a key that could not be saved only means another prompt next time.
        }

        Session = session;
        Client = new LgTvClient(session);
        Address = address;
        var g = session.Generation;
        StartupLog.Write($"LG connected model={g.ModelName} platform={g.PlatformModel} webOS={g.WebOsRelease} firmware={g.SoftwareVersion} "
            + $"profile={session.Capabilities.ProfileId} projector={session.Capabilities.IsProjector} 3D LUT={session.Capabilities.LutGrid}{(session.Capabilities.LutGridAssumed ? " (assumed)" : "")}");
    }

    /// <summary>
    /// Forgets the saved pairing for the TV at an address (or the connected TV),
    /// disconnecting first when it is the connected one. Returns false when no
    /// pairing was saved for it.
    /// </summary>
    public async Task<bool> ForgetAsync(string address, CancellationToken cancellationToken = default)
    {
        address = address.Trim();
        string uuid = "", mac = "";
        if (Session is { } open && (address.Length == 0 || address == Address))
        {
            (uuid, mac) = LgIdentity.DeviceIdentity(open.HelloInfo, open.SoftwareInfo);
        }

        if (uuid.Length == 0 && mac.Length == 0)
        {
            var entry = (await _keys.ListAsync(cancellationToken)).FirstOrDefault(e => e.LastIp == address);
            if (entry is null) return false;
            (uuid, mac) = (entry.Uuid, entry.Mac);
        }

        if (IsConnected && (address.Length == 0 || address == Address)) await DisconnectAsync();
        await _keys.ForgetAsync(uuid, mac, cancellationToken);
        Changed?.Invoke();
        return true;
    }

    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await CloseCoreAsync();
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task CloseCoreAsync()
    {
        if (Session is null) return;
        if (BeforeClose is { } beforeClose)
        {
            try
            {
                await beforeClose().WaitAsync(TimeSpan.FromSeconds(8));
            }
            catch (Exception)
            {
                // Best effort: the TV may already be unreachable.
            }
        }
        // A calibration session this app holds is ended before the link goes, so the TV is never left
        // in calibration mode with no record of it (and Apply to All Inputs cannot copy a half-calibrated mode).
        if (_calibration is { IsActive: true } held)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await held.EndAsync(limit.Token);
            }
            catch (Exception)
            {
                // Best effort: the link may already be gone.
            }
        }
        var old = Session;
        Session = null;
        Client = null;
        Address = "";
        _calibration = null;
        await old.DisposeAsync();
    }

    /// <summary>
    /// Takes over a calibration session a workflow left open (Full Auto Cal holds one across its stages), so
    /// <see cref="CalibrationModeActive"/> reports it and later stages write into it instead of opening their own.
    /// </summary>
    public void AdoptCalibration(LgCalibrationSession calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        if (calibration.IsActive) _calibration = calibration;
        Changed?.Invoke();
    }

    /// <summary>
    /// Runs one TV command on the single TV lane, publishing its label for the
    /// busy banner while it runs.
    /// </summary>
    public async Task<T> RunAsync<T>(string label, Func<LgTvClient, Task<T>> command, CancellationToken cancellationToken = default)
    {
        var client = Client ?? throw new LgException("The TV is not connected.");
        await _lane.WaitAsync(cancellationToken);
        CurrentCommand = label;
        CommandStartedUtc = DateTime.UtcNow;
        CommandChanged?.Invoke();
        try
        {
            return await command(client);
        }
        finally
        {
            CurrentCommand = "";
            _lane.Release();
            CommandChanged?.Invoke();
        }
    }

    /// <summary>Reads the picture mode, signal and input the TV is on now.</summary>
    public async Task<LgTvStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new LgException("The TV is not connected.");
        var client = Client!;
        var mode = await client.GetCurrentPictureModeAsync(cancellationToken);
        var signal = LgPictureModes.SignalFor(mode);
        var input = await client.GetCurrentInputAsync(cancellationToken);
        var inputName = input.Label.Length > 0 ? input.Label : input.Input.Length > 0 ? input.Input : input.InputId;
        if (input.Display.Length > 0) inputName = input.Display;
        return new LgTvStatus(session.ModelName, session.Name, session.SoftwareVersion, mode, signal, inputName, input.Input, input.AppId);
    }

    /// <summary>The picture modes to offer for a signal, labelled as the TV's menu names them.</summary>
    public IReadOnlyList<LgPictureModeOption> PictureModeOptions(string signal, string current)
    {
        var session = Session;
        return LgPictureModeMenu.Options(session?.ModelName, session?.Capabilities, signal, current);
    }

    /// <summary>The menu value for a mode the TV reported (for example "dolbyHdrCinema" becomes "dolbyVisionFilmMaker").</summary>
    public string CanonicalPictureMode(string mode, string signal) => LgPictureModeMenu.Canonical(mode, signal, Session?.Capabilities);

    /// <summary>The label for a mode.</summary>
    public string PictureModeLabel(string mode, string signal) => LgPictureModeMenu.Label(mode, signal, Session?.Capabilities);

    /// <summary>
    /// Selects a picture mode and returns the TV's answer. A label that names no mode of this
    /// signal is refused ("unknown-picture-mode-label") and nothing is sent.
    /// </summary>
    public Task<LgPictureModeSelection> SelectPictureModeAsync(string mode, string signal, string tvInput, CancellationToken cancellationToken = default) =>
        RunAsync("Changing LG picture mode", c => c.SelectPictureModeByLabelAsync(mode, tvInput, signal, cancellationToken), cancellationToken);

    /// <summary>
    /// Enters calibration mode for a picture mode. The TV keeps calibration
    /// mode until it is ended here or the TV changes mode.
    /// </summary>
    public Task<LgCalibrationResult> StartCalibrationModeAsync(string pictureMode, string signal, CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new LgException("The TV is not connected.");
        return RunAsync("Entering LG calibration mode", async _ =>
        {
            var calibration = await LgCalibrationSession.ForPictureModeAsync(session, pictureMode, signal, cancellationToken);
            var result = await calibration.StartAsync(cancellationToken);
            if (result.Ok) _calibration = calibration;
            StartupLog.Write($"LG calibration mode on: ok={result.Ok} mode={calibration.CalibrationMode}");
            return result;
        }, cancellationToken);
    }

    /// <summary>Leaves calibration mode for the picture mode it was entered for (or the current one).</summary>
    public Task<LgCalibrationResult> EndCalibrationModeAsync(string pictureMode, string signal, CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new LgException("The TV is not connected.");
        return RunAsync("Leaving LG calibration mode", async _ =>
        {
            // CAL_END is never blocked: an unknown or unmapped mode is ended without a picture mode.
            var result = _calibration is { } held
                ? await held.EndAsync(cancellationToken)
                : await LgCalibrationSession.EndForPictureModeAsync(session, pictureMode, signal, cancellationToken);
            if (result.Ok) _calibration = null;
            StartupLog.Write($"LG calibration mode off: ok={result.Ok}");
            return result;
        }, cancellationToken);
    }

    /// <summary>
    /// Reads the picture mode and the display-control settings in the TV's
    /// current context, with the contracts that decide how each is shown.
    /// </summary>
    public Task<LgDisplayControlSnapshot> ReadDisplayControlsAsync(LgPictureScope scope, CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new LgException("The TV is not connected.");
        return RunAsync("Reading LG picture settings", async c =>
        {
            var errors = new Dictionary<string, string>(StringComparer.Ordinal);
            var keys = new[] { "pictureMode" }.Concat(LgDisplayControls.Keys).ToArray();
            var values = await c.GetPictureSettingsAsync(keys, scope, null, errors, cancellationToken);
            var contracts = LgSettingContracts.For(session.Capabilities, LgDisplayControls.Keys, scope.SignalMode, scope.PictureMode);
            var binding = LgDisplayControls.PanelLight(session.ModelName, session.Generation.GenerationId, values, contracts);
            return new LgDisplayControlSnapshot(values, errors, contracts, binding, scope, SharedSettingsNote(session.Capabilities, scope.SignalMode));
        }, cancellationToken);
    }

    private static string SharedSettingsNote(LgCapabilityProfile profile, string signal)
    {
        var shared = ((profile.Data["settings"] as JsonObject)?["mode_availability"] as JsonObject)?["shared_settings"] as JsonObject;
        var with = LgJson.TextIfSet(shared, LgSignal.Normalize(signal));
        return with.Length == 0 ? "" : $"{signal.ToUpperInvariant()} modes share their settings with the {with.ToUpperInvariant()} modes of the same name on this TV.";
    }

    /// <summary>Writes one display-control setting and verifies it by readback.</summary>
    public Task<LgVerifiedSettingWrite> WriteDisplayControlAsync(string label, string key, JsonNode value, LgSettingContract? contract, LgPictureScope scope, JsonNode? observed, CancellationToken cancellationToken = default) =>
        RunAsync("Changing " + label, c => c.WriteSettingVerifiedAsync(key, value, contract, scope, observed, cancellationToken), cancellationToken);

    /// <summary>
    /// Sends the output to the other resolution (4K or 1080p) for a moment and returns what brings it back, or
    /// null when the pattern generator cannot do that.
    /// </summary>
    public Func<CancellationToken, Task<Func<Task>?>>? VisitOtherResolution { get; set; }

    // Calibration mode sets the gamut to Wide in both resolutions; a menu write reaches only the one on screen.
    private async Task<bool> RestoreGamutAtOtherResolutionAsync(LgPictureScope scope, string gamut)
    {
        if (VisitOtherResolution is null) return false;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        Func<Task>? back = null;
        var done = false;
        try
        {
            back = await VisitOtherResolution(limit.Token);
            if (back is null) return false;
            for (var attempt = 1; attempt <= 3 && !done; attempt++)
            {
                if (attempt > 1) await Task.Delay(TimeSpan.FromSeconds(2), limit.Token);
                done = await RunAsync("Setting Colour Gamut for the other resolution", c => c.SetGamutAtOtherResolutionAsync(scope, gamut, limit.Token), limit.Token);
            }
        }
        catch (Exception error)
        {
            StartupLog.Failure("LG Colour Gamut could not be set for the other resolution", error);
        }
        finally
        {
            if (back is not null)
            {
                try { await back(); }
                catch (Exception error) { StartupLog.Failure("The output could not return to the resolution of the calibration", error); }
            }
        }

        StartupLog.Write($"LG Colour Gamut for the other resolution: {(done ? gamut : "not set")}");
        return done;
    }

    /// <summary>
    /// Puts the TV's Colour Gamut back to what it was before the calibration; the TV sets it to Wide itself.
    /// Does nothing while a calibration session is open. Never throws: a calibration is not failed for it.
    /// </summary>
    /// <returns>A sentence for the user when the TV kept another value, otherwise empty.</returns>
    public async Task<string> RestoreGamutAsync(string signal)
    {
        if (!IsConnected || CalibrationModeActive || signal is "dv" or "") return "";
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var tv = await GetStatusAsync(limit.Token);
            var scope = new LgPictureScope { TvInput = tv.InputKey, PictureMode = tv.PictureMode, SignalMode = signal };
            var before = Client?.GamutBeforeCalibration(scope) ?? "";
            var note = await RunAsync("Putting Colour Gamut back", c => c.RestoreGamutAsync(scope, limit.Token), limit.Token);
            StartupLog.Write("LG Colour Gamut after calibration: " + (note.Length > 0 ? note : "as before"));
            if (before.Length == 0 || note.Length > 0) return note;
            return await RestoreGamutAtOtherResolutionAsync(scope, before) ? ""
                : $"The TV keeps separate settings for 4K and for 1080p. Check that Colour Gamut is on {char.ToUpperInvariant(before[0])}{before[1..]} in the one you did not calibrate in.";
        }
        catch (Exception error)
        {
            StartupLog.Failure("LG Colour Gamut could not be put back", error);
            return "";
        }
    }

    /// <summary>
    /// Resets the picture settings of the current picture mode to the TV's defaults. Without a mode
    /// the TV is asked; a TV that cannot say resets the mode this connection last switched to, or
    /// the reference's fallbacks.
    /// </summary>
    public Task<LgPictureResetResult> ResetPictureModeAsync(LgPictureScope scope, CancellationToken cancellationToken = default)
    {
        if (CalibrationModeActive) throw new LgException("Turn calibration mode off before resetting the picture mode.");
        return RunAsync("Resetting LG picture mode", c => c.ResetPictureSettingsAsync(scope, cancellationToken), cancellationToken);
    }

    /// <summary>Copies the active picture mode's settings to every other input. Cannot be undone.</summary>
    public Task<LgApplyAllInputsResult> ApplyToAllInputsAsync(CancellationToken cancellationToken = default)
    {
        if (CalibrationModeActive) throw new LgException("Calibration mode is still on. Turn it off before applying picture settings to all inputs.");
        return RunAsync("Applying picture settings to all inputs", c => c.ApplyToAllInputsAsync(cancellationToken), cancellationToken);
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
