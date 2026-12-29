using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>The outcome of writing one picture setting and reading it back.</summary>
public sealed record LgVerifiedSettingWrite
{
    /// <summary>True only when the TV read back the value that was written.</summary>
    public bool Verified { get; init; }

    /// <summary>True when the TV accepted the write, whether or not the readback matched.</summary>
    public bool Accepted { get; init; }

    /// <summary>The value the TV read back, or null.</summary>
    public JsonNode? Readback { get; init; }

    /// <summary>The picture mode the TV read back with it, or empty.</summary>
    public string PictureMode { get; init; } = string.Empty;

    /// <summary>What happened, for the operator.</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>The outcome of resetting the picture settings of a picture mode.</summary>
public sealed record LgPictureResetResult
{
    /// <summary>True when brightness and contrast were both brought back to a default by one of the reset routes.</summary>
    public bool Ok { get; init; }

    /// <summary>A short code for a refusal, for example "calibration-capability-unavailable", or empty.</summary>
    public string ErrorCode { get; init; } = string.Empty;

    /// <summary>The picture mode that was reset.</summary>
    public string PictureMode { get; init; } = string.Empty;

    /// <summary>The settings the TV accepted a reset for.</summary>
    public IReadOnlyList<string> KeysReset { get; init; } = Array.Empty<string>();

    /// <summary>The settings the TV refused to reset, with its reasons.</summary>
    public IReadOnlyDictionary<string, string> KeysRefused { get; init; } = new Dictionary<string, string>();

    /// <summary>The settings that were left out: the capability database forbids writing them here, or neither it nor the TV lists them.</summary>
    public IReadOnlyList<string> KeysSkipped { get; init; } = Array.Empty<string>();

    /// <summary>The white-balance and luminance-adjustment menu settings the TV accepted a reset for.</summary>
    public IReadOnlyList<string> WhiteBalanceKeysReset { get; init; } = Array.Empty<string>();

    /// <summary>The white-balance menu settings the TV refused to reset, with its reasons.</summary>
    public IReadOnlyDictionary<string, string> WhiteBalanceKeysRefused { get; init; } = new Dictionary<string, string>();

    /// <summary>True when the TV accepted a panel-light reset.</summary>
    public bool PanelLightReset { get; init; }

    /// <summary>The menu values (brightness, contrast) written through the calibration channel with the reference recipe's levels.</summary>
    public IReadOnlyList<string> MenuValuesWritten { get; init; } = Array.Empty<string>();

    /// <summary>The settings cleared by deleting the mode's stored values.</summary>
    public IReadOnlyList<string> KeysDeleted { get; init; } = Array.Empty<string>();

    /// <summary>The settings written with the factory defaults the TV reported.</summary>
    public IReadOnlyList<string> FactoryDefaultsApplied { get; init; } = Array.Empty<string>();

    /// <summary>The settings written with the reference recipe's levels because no other route reset them.</summary>
    public IReadOnlyList<string> RecipeLevelsApplied { get; init; } = Array.Empty<string>();

    /// <summary>True when the calibration session opened for the menu values was not confirmed closed.</summary>
    public bool CalibrationExitUnconfirmed { get; init; }

    /// <summary>
    /// Where the reset's picture mode came from: "requested", "tv", "last-requested",
    /// "ddc-calibration" or "signal-default".
    /// </summary>
    public string PictureModeSource { get; init; } = string.Empty;

    /// <summary>The picture-mode probe made when no mode was given, or null.</summary>
    public LgPictureModeProbe? Probe { get; init; }

    /// <summary>What happened, for the operator.</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>The outcome of "apply picture settings to all inputs".</summary>
public sealed record LgApplyAllInputsResult
{
    /// <summary>True when the request was delivered (the TV or the bridge accepted it).</summary>
    public bool Ok { get; init; }

    /// <summary>True when the TV reported the action as done after a fresh start.</summary>
    public bool Confirmed { get; init; }

    /// <summary>True when the public settings route acknowledged the request.</summary>
    public bool Acknowledged { get; init; }

    /// <summary>True when this TV does not let the action's state be read, so it cannot be confirmed.</summary>
    public bool ConfirmationUnavailable { get; init; }

    /// <summary>"ssap" or "luna", or empty when nothing was sent.</summary>
    public string Route { get; init; } = string.Empty;

    /// <summary>The picture mode that was active.</summary>
    public string ActivePictureMode { get; init; } = string.Empty;

    /// <summary>A short code for a refusal, for example "apply-all-inputs-unsupported".</summary>
    public string ErrorCode { get; init; } = string.Empty;

    /// <summary>What happened, for the operator.</summary>
    public string Message { get; init; } = string.Empty;
}

public sealed partial class LgTvClient
{
    /// <summary>The picture settings a reset covers when the TV does not list its own.</summary>
    public static IReadOnlyList<string> PictureResetDefaultKeys { get; } =
    [
        "brightness", "contrast", "blackLevel", "blackLevelAdjust",
        "backlight", "oledLight", "oledPixelBrightness", "energySaving", "peakBrightness",
        "color", "colorDepth", "tint", "sharpness", "hSharpness", "vSharpness",
        "gamma", "colorTemperature", "colorGamut", "dynamicContrast", "dynamicColor",
        "localDimming", "noiseReduction", "mpegNoiseReduction", "smoothGradation",
        "superResolution", "realCinema", "eyeComfortMode", "blackFrameInsertion",
        "truMotion", "truMotionMode", "deJudder", "deBlur",
    ];

    /// <summary>How many times "apply to all inputs" polls the TV for the action's state.</summary>
    public int ApplyAllInputsPolls { get; set; } = 12;

    /// <summary>The pause between those polls.</summary>
    public TimeSpan ApplyAllInputsPollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest the polling may take.</summary>
    public TimeSpan ApplyAllInputsReadbackWindow { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Writes one picture setting and counts it as done only when the TV
    /// reads the same value back in the same scope. The value is checked
    /// against the setting's contract first; a contract that forbids
    /// writing refuses without sending anything.
    /// </summary>
    /// <param name="key">The setting key.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="contract">The setting's contract in this context, or null to write without checks.</param>
    /// <param name="scope">Where to write.</param>
    /// <param name="observed">The value last read, used to keep the other entries of a map-valued setting.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgVerifiedSettingWrite> WriteSettingVerifiedAsync(string key, JsonNode value, LgSettingContract? contract, LgPictureScope scope, JsonNode? observed = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(scope);
        if (contract is not null && contract.WriteBlocked)
        {
            return new LgVerifiedSettingWrite { Message = contract.WriteDecision == "not_applicable" ? $"{key} does not apply to the current signal." : $"{key} cannot be changed on this TV in this picture mode." };
        }

        var toSend = value.DeepClone();
        if (contract is not null)
        {
            var normalized = LgSettingValues.Normalize(contract.Control, value, observed);
            if (!normalized.IsValid)
            {
                return new LgVerifiedSettingWrite { Message = $"{key}: {normalized.Error}." };
            }

            toSend = normalized.Value?.DeepClone() ?? toSend;
        }

        // Integers go out as JSON numbers even when the TV reports them as text
        // (sharpness "10"), as the reference does; the readback check treats "10" and 10 alike.
        var write = await SetPictureSettingsAsync(new JsonObject { [key] = toSend.DeepClone() }, scope, [key, "pictureMode"], cancellationToken).ConfigureAwait(false);
        if (!write.Accepted)
        {
            return new LgVerifiedSettingWrite { Message = write.Message.Length != 0 ? write.Message : $"The TV refused the change to {key}." };
        }

        var readback = write.Readback[key];
        var mode = LgJson.TextIfSet(write.Readback, "pictureMode");
        var agree = contract is not null
            ? LgSettingValues.Agree(contract.Control, toSend, readback)
            : readback is not null && LgJson.ContentEquals(toSend, readback);
        if (!agree && readback is not null && contract is null)
        {
            agree = LgJson.Text(toSend) == LgJson.Text(readback);
        }

        // Set by a finished run or by the user: what was noted before the calibration is used up.
        if (key == "colorGamut" && (agree || readback is null))
        {
            _session.Options.GamutBeforeCalibration.Clear(_session.Host, mode.Length != 0 ? mode : scope.PictureMode);
        }

        return new LgVerifiedSettingWrite
        {
            Accepted = true,
            Verified = agree,
            Readback = readback?.DeepClone(),
            PictureMode = mode,
            Message = agree
                ? $"{key} set to {Shown(readback)}."
                : readback is null
                    ? "The TV accepted the command but did not report the new value."
                    : $"The TV accepted the command but reads back {Shown(readback)}.",
        };
    }

    /// <summary>
    /// Notes the TV's Colour Gamut before calibration mode is opened: the TV sets it to Wide itself when
    /// it opens and leaves it there. Never throws for a TV that does not answer.
    /// </summary>
    internal async Task NoteGamutBeforeCalibrationAsync(string calibrationMode, CancellationToken cancellationToken)
    {
        // The control does not exist in Dolby Vision.
        if (calibrationMode.Contains("dolby", StringComparison.OrdinalIgnoreCase)) return;
        LgMessage? reply;
        try
        {
            reply = await _session.RequestAsync("get_gamut_before_calibration", "settings/getSystemSettings",
                new JsonObject { ["category"] = "picture", ["keys"] = new JsonArray("pictureMode", "colorGamut") },
                TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is LgException or IOException or System.Net.WebSockets.WebSocketException)
        {
            // The calibration start that follows reports a lost connection.
            return;
        }

        var settings = reply?.Payload?["settings"] as JsonObject;
        var mode = LgJson.TextIfSet(settings, "pictureMode") is { Length: > 0 } active ? active : calibrationMode;
        if (mode.Length == 0 || mode.Contains("dolby", StringComparison.OrdinalIgnoreCase)) return;
        _session.Options.GamutBeforeCalibration.Note(_session.Host, mode, LgJson.TextIfSet(settings, "colorGamut"));
    }

    /// <summary>
    /// Puts the TV's Colour Gamut back to what it was before the calibration. Opening calibration mode makes
    /// the TV set it to Wide, and closing it leaves it there; the calibration data decides the colours either
    /// way. Call it once the last calibration session has closed. Does nothing when no calibration start was
    /// noted since the gamut was last set.
    /// </summary>
    /// <returns>A sentence for the user when the TV kept another value, otherwise empty.</returns>
    public async Task<string> RestoreGamutAsync(LgPictureScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        // The control does not exist in Dolby Vision.
        if (LgSignal.Normalize(scope.SignalMode) == "dv") return "";
        var before = _session.Options.GamutBeforeCalibration.Before(_session.Host, scope.PictureMode);
        if (before.Length == 0) return "";
        var contract = LgSettingContracts.For(_session.Capabilities, ["colorGamut"], scope.SignalMode, scope.PictureMode).GetValueOrDefault("colorGamut");
        var write = await WriteSettingVerifiedAsync("colorGamut", JsonValue.Create(before), contract, scope, null, cancellationToken).ConfigureAwait(false);
        return write.Verified || write.Readback is null ? "" : $"The TV's Colour Gamut is still {Shown(write.Readback)}. Set it to {before} in the TV menu.";
    }

    /// <summary>How long the TV gets after a picture mode change at the other resolution.</summary>
    internal TimeSpan OtherResolutionSettle { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>What the TV's Colour Gamut was before the calibration, or empty when nothing is noted.</summary>
    public string GamutBeforeCalibration(LgPictureScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return LgSignal.Normalize(scope.SignalMode) == "dv" ? "" : _session.Options.GamutBeforeCalibration.Before(_session.Host, scope.PictureMode);
    }

    /// <summary>
    /// Sets the Colour Gamut of the calibrated picture mode while the TV shows the other resolution. A TV keeps
    /// separate picture settings, the picture mode included, for 4K and for lower resolutions. The mode the
    /// viewer uses at this resolution is put back.
    /// </summary>
    /// <returns>True when the TV took the value and still reports it a little later.</returns>
    public async Task<bool> SetGamutAtOtherResolutionAsync(LgPictureScope scope, string gamut, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(gamut);
        var was = await GetCurrentPictureModeAsync(cancellationToken).ConfigureAwait(false);
        var change = scope.PictureMode.Length != 0 && !string.Equals(was, scope.PictureMode, StringComparison.OrdinalIgnoreCase);
        if (change)
        {
            var selected = await SelectPictureModeAsync(scope.PictureMode, scope.TvInput, scope.SignalMode, cancellationToken).ConfigureAwait(false);
            if (!selected.Verified && !selected.Switched) return false;
        }

        try
        {
            // For a few seconds after the mode changes the TV still works on the settings of the resolution it
            // came from, and a write there reads back as done.
            if (change) await Task.Delay(OtherResolutionSettle, cancellationToken).ConfigureAwait(false);
            var contract = LgSettingContracts.For(_session.Capabilities, ["colorGamut"], scope.SignalMode, scope.PictureMode).GetValueOrDefault("colorGamut");
            var write = await WriteSettingVerifiedAsync("colorGamut", JsonValue.Create(gamut), contract, scope, null, cancellationToken).ConfigureAwait(false);
            if (!write.Accepted || (!write.Verified && write.Readback is not null)) return false;
            await Task.Delay(OtherResolutionSettle / 2, cancellationToken).ConfigureAwait(false);
            var later = LgJson.TextIfSet(await GetPictureSettingsAsync(["colorGamut"], scope, cancellationToken: cancellationToken).ConfigureAwait(false), "colorGamut");
            return later.Length == 0 || string.Equals(later, gamut, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (change && was.Length != 0) await SelectPictureModeAsync(was, scope.TvInput, scope.SignalMode, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static string Shown(JsonNode? value) => value is JsonObject map && map["unknown"] is { } active
        ? LgJson.Text(active)
        : value is JsonObject or JsonArray ? value.ToJsonString() : LgJson.Text(value);

    /// <summary>
    /// Resets the picture settings of a picture mode the way the reference
    /// does. Only settings the capability database lists for this TV, or
    /// that the TV itself reported, are reset; the picture mode itself never
    /// is. The main reset, the white-balance menu reset and the panel-light
    /// reset each walk the settings route with the full scope, then narrower
    /// scopes and the internal-service bridge, falling back to one key at a
    /// time when the TV refuses a batch because of one key. On SDR the
    /// reference recipe's brightness and contrast are also written through
    /// the calibration channel inside their own CAL_START/CAL_END. When
    /// brightness or contrast still was not reset, the mode's stored values
    /// are deleted, then the TV's factory defaults are written, then the
    /// recipe's levels. Calibration data (LUTs) is not wiped.
    /// </summary>
    /// <param name="scope">
    /// The picture mode, input and signal to reset. Without a mode the TV is asked for it; a TV that
    /// cannot say resets the mode this connection last switched to (see
    /// <see cref="LastRequestedPictureMode"/>), else the mode of the latest 1D LUT white-balance
    /// write for the signal, else the signal's default mode.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgPictureResetResult> ResetPictureSettingsAsync(LgPictureScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var profile = _session.Capabilities;
        if (!profile.Allows("one_d_lut"))
        {
            return new LgPictureResetResult
            {
                ErrorCode = "calibration-capability-unavailable",
                Message = "No reviewed LG platform contract permits 'one_d_lut' on this TV. No calibration data was changed.",
            };
        }

        var timeout = _session.Timeout(3);
        var input = NormalizeTvInput(scope.TvInput);
        var signal = (scope.SignalMode ?? string.Empty).ToLowerInvariant();
        var mode = scope.PictureMode ?? string.Empty;
        var source = "requested";
        LgPictureModeProbe? probe = null;
        if (mode.Length == 0)
        {
            // As the reference: the TV's own answer first (sets that cannot report it are not
            // asked), then the mode this connection last asked for, the mode of the latest 1D LUT
            // white-balance write, and the signal's default mode.
            probe = await ProbePictureModeAsync(null, signal, LastRequestedPictureMode, cancellationToken).ConfigureAwait(false);
            if (probe.TvPictureMode.Length != 0)
            {
                (mode, source) = (probe.TvPictureMode, "tv");
            }
            else
            {
                (mode, source) = ResolvePictureModeFallback(null, signal);
            }
        }

        var dimensions = ResetDimensions(input, mode);
        var fromTv = await ResetKeysFromTvAsync(dimensions, input, mode, signal, _session.Timeout(2), cancellationToken).ConfigureAwait(false);
        var seen = new HashSet<string>(fromTv, StringComparer.Ordinal);
        var candidates = fromTv.Concat(PictureResetDefaultKeys).Concat(PanelLightKeys).Concat(PictureResetWhiteBalanceKeys)
            .Where(k => k.Length != 0).Distinct(StringComparer.Ordinal).ToList();
        var contracts = LgSettingContracts.For(profile, candidates, signal, mode);
        bool Allowed(string key) => contracts.TryGetValue(key, out var c) && !c.WriteBlocked
            && (c.WriteState is "inventory" or "verified_in_context" || seen.Contains(key));
        var skipped = candidates.Where(k => !Allowed(k)).ToList();
        var keys = ResetKeys(candidates).Where(Allowed).ToList();
        var panelKeys = PanelLightKeys.Where(Allowed).ToList();
        var whiteBalanceKeys = PictureResetWhiteBalanceKeys.Where(Allowed).ToList();
        var levels = RecipeLevels(profile.Recipe(signal.Length != 0 ? signal : "sdr"));

        // The main reset: the first batch the TV accepts ends it.
        var succeeded = new List<string>();
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var lastMessage = string.Empty;
        foreach (var (path, luna, payload) in ResetAttempts(keys, dimensions, input, mode, signal))
        {
            if (keys.Count == 0)
            {
                break;
            }

            var (ok, message) = await TryResetAsync("reset_picture_settings", path, luna, payload, timeout, cancellationToken).ConfigureAwait(false);
            if (ok)
            {
                AddMissing(succeeded, keys);
                break;
            }

            lastMessage = message.Length != 0 ? message : lastMessage.Length != 0 ? lastMessage : "LG TV rejected picture reset.";
            if (!ResetKeyRefusal().IsMatch(message))
            {
                continue;
            }

            var any = false;
            foreach (var key in keys.Where(k => !succeeded.Contains(k)).ToList())
            {
                var (singleOk, singleMessage) = await TryResetAsync("reset_picture_settings", path, luna, SingleKey(payload, key), timeout, cancellationToken).ConfigureAwait(false);
                if (singleOk)
                {
                    succeeded.Add(key);
                    any = true;
                }
                else
                {
                    refused.TryAdd(key, singleMessage.Length != 0 ? singleMessage : message.Length != 0 ? message : "LG TV rejected this reset key.");
                    lastMessage = singleMessage.Length != 0 ? singleMessage : lastMessage;
                }
            }

            if (any)
            {
                break;
            }
        }

        // The white-balance menu reset runs on its own, until every key is done.
        var whiteBalanceDone = new List<string>();
        var whiteBalanceRefused = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, luna, payload) in ResetAttempts(whiteBalanceKeys, dimensions, input, mode, signal))
        {
            if (whiteBalanceKeys.Count == 0 || whiteBalanceDone.Count == whiteBalanceKeys.Count)
            {
                break;
            }

            var (ok, message) = await TryResetAsync("reset_picture_white_balance", path, luna, payload, timeout, cancellationToken).ConfigureAwait(false);
            if (ok)
            {
                AddMissing(whiteBalanceDone, whiteBalanceKeys);
                break;
            }

            if (!WhiteBalanceResetRefusal().IsMatch(message))
            {
                continue;
            }

            foreach (var key in whiteBalanceKeys.Where(k => !whiteBalanceDone.Contains(k)).ToList())
            {
                var (singleOk, singleMessage) = await TryResetAsync("reset_picture_white_balance", path, luna, SingleKey(payload, key), timeout, cancellationToken).ConfigureAwait(false);
                if (singleOk)
                {
                    whiteBalanceDone.Add(key);
                }
                else
                {
                    whiteBalanceRefused.TryAdd(key, singleMessage.Length != 0 ? singleMessage : message.Length != 0 ? message : "LG TV rejected this reset key.");
                }
            }
        }

        // Panel light is reset in every scope, with one key at a time after a refused batch.
        var panelReset = false;
        foreach (var (path, luna, payload) in ResetAttempts(panelKeys, dimensions, input, mode, signal))
        {
            if (panelKeys.Count == 0)
            {
                break;
            }

            if ((await TryResetAsync("reset_picture_panel_light", path, luna, payload, timeout, cancellationToken).ConfigureAwait(false)).Ok)
            {
                panelReset = true;
                continue;
            }

            foreach (var key in panelKeys)
            {
                panelReset |= (await TryResetAsync("reset_picture_panel_light", path, luna, SingleKey(payload, key), timeout, cancellationToken).ConfigureAwait(false)).Ok;
            }
        }

        // On SDR the reference recipe's brightness and contrast go through the calibration
        // channel inside their own session, which some sets accept when native writes are refused.
        var menuValues = new List<string>();
        var exitUnconfirmed = false;
        if (signal is "" or "sdr" && (Allowed("brightness") || Allowed("contrast"))
            && LgPictureModes.CalibrationMode(mode, profile, "sdr") is { Length: > 0 } calibrationMode)
        {
            var calibration = new LgCalibrationSession(_session, calibrationMode, "sdr", mode);
            if ((await calibration.StartAsync(cancellationToken).ConfigureAwait(false)).Ok)
            {
                try
                {
                    foreach (var (key, command) in new[] { ("brightness", LgCalibrationCommands.BrightnessUi), ("contrast", LgCalibrationCommands.ContrastUi) })
                    {
                        if (Allowed(key) && levels.TryGetValue(key, out var level)
                            && (await calibration.SetMenuValueAsync(command, level, cancellationToken).ConfigureAwait(false)).Ok)
                        {
                            menuValues.Add(key);
                        }
                    }
                }
                finally
                {
                    exitUnconfirmed = !(await calibration.EndAsync(CancellationToken.None).ConfigureAwait(false)).Ok;
                }
            }
        }

        bool Reset(string key) => succeeded.Contains(key);
        var deleted = new List<string>();
        if (!Reset("brightness") || !Reset("contrast"))
        {
            deleted = await DeleteSettingsResetAsync(keys, dimensions, input, mode, signal, timeout, cancellationToken).ConfigureAwait(false);
        }

        var factoryApplied = new List<string>();
        if ((!Reset("brightness") && !deleted.Contains("brightness")) || (!Reset("contrast") && !deleted.Contains("contrast")))
        {
            var factory = await FactoryDefaultValuesAsync(keys, dimensions, timeout, cancellationToken).ConfigureAwait(false);
            if (factory.Count != 0)
            {
                factoryApplied = await ApplyResetSettingsAsync("apply_factory_defaults", factory, input, mode, signal, timeout, cancellationToken).ConfigureAwait(false);
            }
        }

        var recipeApplied = new List<string>();
        if ((!Reset("brightness") && !deleted.Contains("brightness") && !factoryApplied.Contains("brightness"))
            || (!Reset("contrast") && !deleted.Contains("contrast") && !factoryApplied.Contains("contrast")))
        {
            // Reference preparation values, not guessed manufacturer defaults.
            var builtIn = new JsonObject();
            foreach (var key in new[] { "brightness", "contrast" })
            {
                if (Allowed(key) && levels.TryGetValue(key, out var level))
                {
                    builtIn[key] = level;
                }
            }

            if (builtIn.Count != 0)
            {
                recipeApplied = await ApplyResetSettingsAsync("apply_recipe_defaults", builtIn, input, mode, signal, timeout, cancellationToken).ConfigureAwait(false);
            }
        }

        bool Restored(string key) => Reset(key) || deleted.Contains(key) || factoryApplied.Contains(key) || recipeApplied.Contains(key) || menuValues.Contains(key);
        var basicOk = Restored("brightness") && Restored("contrast");
        foreach (var key in succeeded)
        {
            refused.Remove(key);
        }

        foreach (var key in whiteBalanceDone)
        {
            whiteBalanceRefused.Remove(key);
        }

        var result = new LgPictureResetResult
        {
            Ok = basicOk,
            PictureMode = mode,
            KeysReset = succeeded,
            KeysRefused = refused,
            KeysSkipped = skipped,
            WhiteBalanceKeysReset = whiteBalanceDone,
            WhiteBalanceKeysRefused = whiteBalanceRefused,
            PanelLightReset = panelReset,
            MenuValuesWritten = menuValues,
            KeysDeleted = deleted,
            FactoryDefaultsApplied = factoryApplied,
            RecipeLevelsApplied = recipeApplied,
            CalibrationExitUnconfirmed = exitUnconfirmed,
            PictureModeSource = source,
            Probe = probe,
        };
        var exitNote = exitUnconfirmed ? " The calibration session opened for the menu values was not confirmed closed; turn calibration mode off before measuring." : string.Empty;

        // Where webOS forbids the reset on a set whose calibration is cleared another way,
        // the refusal is not blocking; otherwise a missing brightness/contrast reset is.
        var forbidden = ResetForbidden().IsMatch(lastMessage);
        var blocking = !(profile.ResetMethod == "ddc_cal_identity" && (forbidden || _session.Generation.DdcOnlyWhiteBalance));
        if (!basicOk && blocking)
        {
            return result with
            {
                ErrorCode = "picture-reset-rejected",
                Message = (lastMessage.Length != 0 ? lastMessage : "LG TV rejected the brightness/contrast reset keys for this picture mode.") + exitNote,
            };
        }

        var summary = keys.Count != 0 && succeeded.Count == keys.Count ? "LG picture mode reset complete."
            : deleted.Count != 0 ? "LG picture mode defaults restored."
            : factoryApplied.Count != 0 ? "LG picture mode factory defaults applied."
            : recipeApplied.Count != 0 ? "LG picture mode core defaults applied."
            : menuValues.Count != 0 && basicOk ? "LG picture mode core defaults applied via calibration UI data."
            : "LG picture mode reset partially complete; the TV did not accept every reset key.";
        if (refused.Count != 0)
        {
            summary += $" The TV refused {refused.Count} ({string.Join(", ", refused.Keys)}).";
        }

        if (whiteBalanceKeys.Count != 0 && whiteBalanceDone.Count == 0)
        {
            summary += " The TV did not reset the white balance menu.";
        }

        return result with
        {
            ErrorCode = basicOk ? string.Empty : "picture-reset-partial",
            Message = summary + " Not every resulting default could be verified; check the TV settings before calibrating." + exitNote,
        };
    }

    /// <summary>The white-balance and luminance-adjustment menu settings the reset clears in a pass of their own.</summary>
    public static IReadOnlyList<string> PictureResetWhiteBalanceKeys { get; } =
    [
        "whiteBalanceMethod", "whiteBalancePoint", "whiteBalanceIre", "whiteBalanceIre10pt",
        "whiteBalanceCodeValue", "whiteBalanceCodeValue10pt", "whiteBalanceLuminance", "whiteBalanceColorTemperature",
        "whiteBalanceRed", "whiteBalanceGreen", "whiteBalanceBlue",
        "whiteBalanceRed10pt", "whiteBalanceGreen10pt", "whiteBalanceBlue10pt",
        "whiteBalanceRedGain", "whiteBalanceGreenGain", "whiteBalanceBlueGain",
        "whiteBalanceRedOffset", "whiteBalanceGreenOffset", "whiteBalanceBlueOffset",
        "adjustingLuminance", "adjustingLuminance10pt",
    ];

    /// <summary>
    /// Copies the active picture mode's settings to every other input. This
    /// cannot be undone, and the TV never reports which inputs changed: the
    /// best evidence is the action's state moving from "picture" to "done".
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgApplyAllInputsResult> ApplyToAllInputsAsync(CancellationToken cancellationToken = default)
    {
        var profile = _session.Capabilities;
        if (profile.ApplyAllInputsSupport() != LgSupport.Supported)
        {
            return new LgApplyAllInputsResult { ErrorCode = "apply-all-inputs-unsupported", Message = "Apply to All Inputs is not available on this LG generation." };
        }

        var operation = profile.OperationContract("apply_all_inputs");
        var wireKey = LgJson.TextIfSet(operation, "wire_key") is { Length: > 0 } wk ? wk : "applyToAllInput";
        var value = operation["value"]?.DeepClone() ?? JsonValue.Create("picture");
        var timeout = _session.Timeout(2);
        var active = await GetCurrentPictureModeAsync(cancellationToken).ConfigureAwait(false);
        var payload = new JsonObject { ["category"] = "picture", ["settings"] = new JsonObject { [wireKey] = value } };

        var route = "ssap";
        var response = await _session.RequestAsync("apply_all_inputs_ssap", "settings/setSystemSettings", payload, timeout, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(response);
        var ssapError = response is null ? "no response from TV" : failure.Failed ? failure.Message : string.Empty;
        if (ssapError.Length != 0)
        {
            route = "luna";
            response = await _session.LunaRequestAsync("apply_all_inputs_luna", SettingsBridgePath, (JsonObject)payload.DeepClone(), timeout, "luna", cancellationToken).ConfigureAwait(false);
            var lunaFailure = LgResponses.Failure(response);
            var lunaError = response is null ? "no response from TV" : lunaFailure.Failed ? lunaFailure.Message : string.Empty;
            if (lunaError.Length != 0)
            {
                return new LgApplyAllInputsResult
                {
                    ActivePictureMode = active,
                    ErrorCode = "apply-all-inputs-rejected",
                    Message = $"LG TV rejected Apply to All Inputs (settings route: {ssapError}; alert bridge: {lunaError}).",
                };
            }
        }

        string readback = string.Empty, readbackError = string.Empty;
        var transitionSeen = false;
        var deadline = DateTime.UtcNow + ApplyAllInputsReadbackWindow;
        var readTimeout = timeout < TimeSpan.FromSeconds(2) ? timeout : TimeSpan.FromSeconds(2);
        for (var poll = 1; poll <= ApplyAllInputsPolls && DateTime.UtcNow < deadline; poll++)
        {
            await Task.Delay(ApplyAllInputsPollInterval, cancellationToken).ConfigureAwait(false);
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            var reply = await _session.RequestAsync("apply_all_inputs_poll_" + poll.ToString(CultureInfo.InvariantCulture), "settings/getSystemSettings",
                new JsonObject { ["category"] = "picture", ["keys"] = new JsonArray(JsonValue.Create(wireKey)) }, readTimeout, cancellationToken).ConfigureAwait(false);
            var readFailure = LgResponses.Failure(reply);
            if (reply is null)
            {
                readback = string.Empty;
            }
            else if (readFailure.Failed)
            {
                readback = string.Empty;
                readbackError = readFailure.Message.Length != 0 ? readFailure.Message : "read rejected";
            }
            else
            {
                readback = LgJson.Text((reply.Payload?["settings"] as JsonObject)?[wireKey]);
            }

            if (readback == "picture")
            {
                transitionSeen = true;
            }

            if (readback == "done" || readbackError.Length != 0)
            {
                break;
            }
        }

        var (confirmed, acknowledged, message) = ApplyAllInputsOutcome(active, route, readback, readbackError, transitionSeen);
        return new LgApplyAllInputsResult
        {
            Ok = true,
            Confirmed = confirmed,
            Acknowledged = acknowledged,
            ConfirmationUnavailable = !confirmed && ApplyAllReadbackUnavailable().IsMatch(readbackError),
            Route = route,
            ActivePictureMode = active,
            Message = message,
        };
    }

    /// <summary>
    /// Words the result of an "apply to all inputs" dispatch. Confirmed only
    /// when a fresh "picture" state was seen and then "done".
    /// </summary>
    public static (bool Confirmed, bool Acknowledged, string Message) ApplyAllInputsOutcome(string? active, string route, string? readback, string? readbackError, bool transitionSeen)
    {
        readback ??= string.Empty;
        readbackError ??= string.Empty;
        var confirmed = transitionSeen && readback == "done";
        var acknowledged = route == "ssap";
        var read = readback.Length != 0 ? $"read back '{readback}'"
            : readbackError.Length != 0 ? $"this set does not allow the applyToAllInput readback: {readbackError}"
            : "no readback";
        var subject = string.IsNullOrEmpty(active) ? "the active picture mode" : $"'{active}'";
        string message;
        if (confirmed)
        {
            message = $"LG TV accepted Apply to All Inputs for {subject} and reports the all-inputs action as done.";
        }
        else if (route is "ssap" or "luna" && ApplyAllReadbackUnavailable().IsMatch(readbackError))
        {
            message = $"Apply to All Inputs sent for {subject}; confirmation is unavailable on this TV.";
        }
        else if (acknowledged)
        {
            message = $"LG TV accepted Apply to All Inputs for {subject} but did not report the action as done ({read}); check another input to confirm.";
        }
        else
        {
            message = $"Apply to All Inputs for {subject} was dispatched over the alert bridge, but the TV did not report the action as done ({read}); check another input to confirm.";
        }

        return (confirmed, acknowledged, message);
    }

    /// <summary>Removes the picture mode, white balance and luminance-adjustment keys and duplicates.</summary>
    public static IReadOnlyList<string> ResetKeys(IEnumerable<string> keys)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var key in keys)
        {
            if (string.IsNullOrEmpty(key) || key == "pictureMode"
                || key.StartsWith("whiteBalance", StringComparison.OrdinalIgnoreCase)
                || key.StartsWith("adjustingLuminance", StringComparison.OrdinalIgnoreCase)
                || !seen.Add(key))
            {
                continue;
            }

            list.Add(key);
        }

        return list;
    }

    private static List<JsonObject?> ResetDimensions(string input, string mode)
    {
        var dimensions = new List<JsonObject?>();
        if (input.Length != 0 && mode.Length != 0)
        {
            dimensions.Add(new JsonObject { ["input"] = input, ["pictureMode"] = mode, ["_3dStatus"] = "2d" });
        }

        if (mode.Length != 0)
        {
            dimensions.Add(new JsonObject { ["pictureMode"] = mode });
        }

        dimensions.Add(null);
        return dimensions;
    }

    /// <summary>The reset ladder: each scope on the settings route (and the bridge when scoped), then the scoped categories on both.</summary>
    private static List<(string Path, bool Luna, JsonObject Payload)> ResetAttempts(IReadOnlyList<string> keys, IEnumerable<JsonObject?> dimensions, string input, string mode, string signal)
    {
        var attempts = new List<(string Path, bool Luna, JsonObject Payload)>();
        foreach (var dimension in dimensions)
        {
            var payload = new JsonObject { ["category"] = "picture", ["keys"] = KeyArray(keys) };
            if (dimension is not null)
            {
                payload["dimension"] = dimension.DeepClone();
            }

            attempts.Add(("settings/resetSystemSettings", false, payload));
            if (dimension is not null)
            {
                attempts.Add(("com.webos.settingsservice/resetSystemSettings", true, (JsonObject)payload.DeepClone()));
            }
        }

        foreach (var category in ScopedCategories(input, mode, signal))
        {
            var payload = new JsonObject { ["category"] = category, ["keys"] = KeyArray(keys) };
            attempts.Add(("settings/resetSystemSettings", false, payload));
            attempts.Add(("com.webos.settingsservice/resetSystemSettings", true, (JsonObject)payload.DeepClone()));
        }

        return attempts;
    }

    /// <summary>The write ladder for default values: every scope over the settings route, then the same over the bridge.</summary>
    private static List<(string Path, bool Luna, JsonObject Payload)> ApplyResetPayloads(JsonObject settings, string input, string mode, string signal)
    {
        var shapes = new List<JsonObject>();
        if (input.Length != 0 && mode.Length != 0)
        {
            shapes.Add(new JsonObject { ["category"] = "picture", ["dimension"] = new JsonObject { ["input"] = input, ["pictureMode"] = mode, ["_3dStatus"] = "2d" } });
        }

        if (mode.Length != 0)
        {
            shapes.Add(new JsonObject { ["category"] = "picture", ["dimension"] = new JsonObject { ["pictureMode"] = mode } });
        }

        shapes.Add(new JsonObject { ["category"] = "picture" });
        shapes.AddRange(ScopedCategories(input, mode, signal).Select(c => new JsonObject { ["category"] = c }));
        var attempts = new List<(string Path, bool Luna, JsonObject Payload)>();
        foreach (var luna in new[] { false, true })
        {
            foreach (var shape in shapes)
            {
                var payload = LgJson.CloneObject(shape);
                payload["settings"] = settings.DeepClone();
                attempts.Add((luna ? "com.webos.settingsservice/setSystemSettings" : "settings/setSystemSettings", luna, payload));
            }
        }

        return attempts;
    }

    private static JsonObject SingleKey(JsonObject payload, string key)
    {
        var single = LgJson.CloneObject(payload);
        single["keys"] = new JsonArray(JsonValue.Create(key));
        return single;
    }

    private static void AddMissing(List<string> target, IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (!target.Contains(key))
            {
                target.Add(key);
            }
        }
    }

    /// <summary>The integer levels a recipe sets, by wire key.</summary>
    private static Dictionary<string, int> RecipeLevels(JsonObject? recipe)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var setting in recipe?["settings"] as JsonArray ?? new JsonArray())
        {
            if (setting is JsonObject entry && LgJson.TextIfSet(entry, "wire_key") is { Length: > 0 } key
                && entry["value"] is JsonValue value && value.TryGetValue<int>(out var level))
            {
                levels[key] = level;
            }
        }

        return levels;
    }

    /// <summary>Deletes the mode's stored values so the TV falls back to its defaults; stops once brightness and contrast are gone.</summary>
    private async Task<List<string>> DeleteSettingsResetAsync(IReadOnlyList<string> keys, IEnumerable<JsonObject?> dimensions, string input, string mode, string signal, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deleted = new List<string>();
        if (keys.Count == 0)
        {
            return deleted;
        }

        var bases = dimensions.Select(d =>
        {
            var payload = new JsonObject { ["category"] = "picture", ["keys"] = KeyArray(keys) };
            if (d is not null)
            {
                payload["dimension"] = d.DeepClone();
            }

            return payload;
        }).ToList();
        bases.AddRange(ScopedCategories(input, mode, signal).Select(c => new JsonObject { ["category"] = c, ["keys"] = KeyArray(keys) }));
        (string Path, bool Luna)[] paths =
        [
            ("settings/deleteSystemSettings", false),
            ("com.webos.service.settings/deleteSystemSettings", false),
            ("com.webos.settingsservice/deleteSystemSettings", true),
            ("com.webos.service.settings/deleteSystemSettings", true),
        ];
        foreach (var payload in bases)
        {
            foreach (var (path, luna) in paths)
            {
                var (ok, message) = await TryResetAsync("delete_picture_settings", path, luna, payload, timeout, cancellationToken).ConfigureAwait(false);
                if (ok)
                {
                    AddMissing(deleted, keys);
                    return deleted;
                }

                if (!WhiteBalanceResetRefusal().IsMatch(message))
                {
                    continue;
                }

                foreach (var key in keys.Where(k => !deleted.Contains(k)).ToList())
                {
                    if ((await TryResetAsync("delete_picture_settings", path, luna, SingleKey(payload, key), timeout, cancellationToken).ConfigureAwait(false)).Ok)
                    {
                        deleted.Add(key);
                    }
                }

                if (deleted.Contains("brightness") && deleted.Contains("contrast"))
                {
                    return deleted;
                }
            }
        }

        return deleted;
    }

    /// <summary>Asks the TV for each setting's factory default, per scope, on both settings services.</summary>
    private async Task<JsonObject> FactoryDefaultValuesAsync(IReadOnlyList<string> keys, IReadOnlyList<JsonObject?> dimensions, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var defaults = new JsonObject();
        foreach (var key in keys)
        {
            foreach (var uri in new[] { "settings/getSystemSettingFactoryValue", "com.webos.service.settings/getSystemSettingFactoryValue" })
            {
                if (defaults.ContainsKey(key))
                {
                    break;
                }

                foreach (var dimension in dimensions)
                {
                    var payload = new JsonObject { ["category"] = "picture", ["key"] = key };
                    if (dimension is not null)
                    {
                        payload["dimension"] = dimension.DeepClone();
                    }

                    var response = await _session.RequestAsync("get_factory_default_" + key, uri, payload, timeout, cancellationToken).ConfigureAwait(false);
                    if (LgResponses.FailureOrMissing(response).Failed || response?.Payload?["settings"] is not JsonObject settings || !settings.ContainsKey(key))
                    {
                        continue;
                    }

                    defaults[key] = settings[key]?.DeepClone();
                    break;
                }
            }
        }

        return defaults;
    }

    /// <summary>Writes default values: the whole set over the write ladder, then each default key on its own.</summary>
    private async Task<List<string>> ApplyResetSettingsAsync(string id, JsonObject settings, string input, string mode, string signal, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var applied = new List<string>();
        foreach (var (path, luna, payload) in ApplyResetPayloads(settings, input, mode, signal))
        {
            if ((await TryResetAsync(id, path, luna, payload, timeout, cancellationToken).ConfigureAwait(false)).Ok)
            {
                AddMissing(applied, settings.Select(p => p.Key));
                return applied;
            }
        }

        foreach (var key in PictureResetDefaultKeys.Where(settings.ContainsKey))
        {
            var single = new JsonObject { [key] = settings[key]?.DeepClone() };
            foreach (var (path, luna, payload) in ApplyResetPayloads(single, input, mode, signal))
            {
                if ((await TryResetAsync(id, path, luna, payload, timeout, cancellationToken).ConfigureAwait(false)).Ok)
                {
                    applied.Add(key);
                    break;
                }
            }
        }

        return applied;
    }

    private async Task<IReadOnlyList<string>> ResetKeysFromTvAsync(IEnumerable<JsonObject?> dimensions, string input, string mode, string signal, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var payloads = dimensions.Select(d =>
        {
            var payload = new JsonObject { ["category"] = "picture" };
            if (d is not null)
            {
                payload["dimension"] = d.DeepClone();
            }

            return payload;
        }).ToList();
        payloads.AddRange(ScopedCategories(input, mode, signal).Select(c => new JsonObject { ["category"] = c }));
        foreach (var payload in payloads)
        {
            var response = await _session.RequestAsync("get_picture_reset_keys", "settings/getSystemSettings", payload, timeout, cancellationToken).ConfigureAwait(false);
            if (LgResponses.Failure(response).Failed || response?.Payload?["settings"] is not JsonObject settings)
            {
                continue;
            }

            var keys = ResetKeys(settings.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
            if (keys.Count != 0)
            {
                return keys;
            }
        }

        // Some TVs refuse to enumerate picture settings but respond to named keys.
        var core = await GetPictureSettingsAsync(PictureResetDefaultKeys.Concat(PanelLightKeys).Distinct(),
            new LgPictureScope { TvInput = input, PictureMode = mode, SignalMode = signal },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return ResetKeys(core.Select(p => p.Key));
    }

    private async Task<(bool Ok, string Message)> TryResetAsync(string id, string path, bool luna, JsonObject payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var response = luna
            ? await _session.LunaRequestAsync(id + "_luna", path, payload, timeout, "luna", cancellationToken).ConfigureAwait(false)
            : await _session.RequestAsync(id, path, payload, timeout, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.FailureOrMissing(response);
        return (!failure.Failed, failure.Message);
    }

    [GeneratedRegex(@"(?:doesn'?t support the key|not support|undefined|-1000|Application error|key\(s\))", RegexOptions.IgnoreCase)]
    private static partial Regex ResetKeyRefusal();

    [GeneratedRegex(@"(?:doesn'?t support the key|not support|undefined|-1000|Application error|invalid key|no result|key\(s\))", RegexOptions.IgnoreCase)]
    private static partial Regex WhiteBalanceResetRefusal();

    [GeneratedRegex(@"Not allowed to call method|resetSystemSettings", RegexOptions.IgnoreCase)]
    private static partial Regex ResetForbidden();

    [GeneratedRegex(@"Some keys are not allowed for the request\.\s*\(\s*applyToAllInput\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex ApplyAllReadbackUnavailable();
}
