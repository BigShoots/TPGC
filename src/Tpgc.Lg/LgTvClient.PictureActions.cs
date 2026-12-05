using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
    /// <summary>True when the TV accepted a reset of at least one setting.</summary>
    public bool Ok { get; init; }

    /// <summary>The settings the TV accepted a reset for.</summary>
    public IReadOnlyList<string> KeysReset { get; init; } = Array.Empty<string>();

    /// <summary>The settings the TV refused to reset, with its reasons.</summary>
    public IReadOnlyDictionary<string, string> KeysRefused { get; init; } = new Dictionary<string, string>();

    /// <summary>The settings that were left out because the capability database forbids writing them here.</summary>
    public IReadOnlyList<string> KeysSkipped { get; init; } = Array.Empty<string>();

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

        // Some TVs hold integers as text (sharpness "10"); keep the TV's own form so a
        // write and its undo leave the setting exactly as it was.
        if (observed is JsonValue seen && seen.TryGetValue<string>(out var seenText)
            && long.TryParse(seenText, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            && toSend is JsonValue number && number.TryGetValue<long>(out var integer))
        {
            toSend = JsonValue.Create(integer.ToString(CultureInfo.InvariantCulture));
        }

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

    private static string Shown(JsonNode? value) => value is JsonObject map && map["unknown"] is { } active
        ? LgJson.Text(active)
        : value is JsonObject or JsonArray ? value.ToJsonString() : LgJson.Text(value);

    /// <summary>
    /// Resets the picture settings of a picture mode to the TV's defaults.
    /// The TV is asked which settings the scope holds; white balance,
    /// luminance adjustment and the picture mode itself are never reset here,
    /// and settings the capability database forbids writing are left out.
    /// The settings route is tried first with the full scope, then
    /// narrower scopes and the internal-service bridge; when the TV refuses
    /// the batch because of one key, each key is reset on its own.
    /// </summary>
    /// <param name="scope">The picture mode, input and signal to reset.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgPictureResetResult> ResetPictureSettingsAsync(LgPictureScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var timeout = _session.Timeout(3);
        var input = NormalizeTvInput(scope.TvInput);
        var mode = scope.PictureMode;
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

        var fromTv = await ResetKeysFromTvAsync(dimensions, input, mode, scope.SignalMode, timeout, cancellationToken).ConfigureAwait(false);
        var candidates = ResetKeys(fromTv.Concat(PictureResetDefaultKeys));
        var contracts = LgSettingContracts.For(_session.Capabilities, candidates, scope.SignalMode, mode);
        var skipped = candidates.Where(k => contracts[k].WriteBlocked).ToList();
        var keys = candidates.Except(skipped).ToList();
        if (keys.Count == 0)
        {
            return new LgPictureResetResult { KeysSkipped = skipped, Message = "No picture settings in this mode may be reset on this TV." };
        }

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

        foreach (var category in ScopedCategories(input, mode, scope.SignalMode))
        {
            var payload = new JsonObject { ["category"] = category, ["keys"] = KeyArray(keys) };
            attempts.Add(("settings/resetSystemSettings", false, payload));
            attempts.Add(("com.webos.settingsservice/resetSystemSettings", true, (JsonObject)payload.DeepClone()));
        }

        var succeeded = new List<string>();
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var lastMessage = string.Empty;
        foreach (var (path, luna, payload) in attempts)
        {
            var (ok, message) = await TryResetAsync(path, luna, payload, timeout, cancellationToken).ConfigureAwait(false);
            if (ok)
            {
                succeeded.AddRange(keys.Where(k => !succeeded.Contains(k)));
                refused.Clear();
                break;
            }

            lastMessage = message.Length != 0 ? message : lastMessage;
            if (!ResetKeyRefusal().IsMatch(message))
            {
                continue;
            }

            foreach (var key in keys.Where(k => !succeeded.Contains(k)))
            {
                var single = LgJson.CloneObject(payload);
                single["keys"] = new JsonArray(JsonValue.Create(key));
                var (singleOk, singleMessage) = await TryResetAsync(path, luna, single, timeout, cancellationToken).ConfigureAwait(false);
                if (singleOk)
                {
                    succeeded.Add(key);
                    refused.Remove(key);
                }
                else if (!refused.ContainsKey(key))
                {
                    refused[key] = singleMessage.Length != 0 ? singleMessage : "The TV refused to reset this setting.";
                }
            }

            if (succeeded.Count != 0)
            {
                break;
            }
        }

        if (succeeded.Count == 0)
        {
            return new LgPictureResetResult
            {
                KeysRefused = refused,
                KeysSkipped = skipped,
                Message = "The TV refused the picture reset" + (lastMessage.Length != 0 ? $": {lastMessage}" : "."),
            };
        }

        foreach (var key in succeeded)
        {
            refused.Remove(key);
        }

        var partial = refused.Count != 0;
        return new LgPictureResetResult
        {
            Ok = true,
            KeysReset = succeeded,
            KeysRefused = refused,
            KeysSkipped = skipped,
            Message = partial
                ? $"Picture settings reset for {succeeded.Count} settings; the TV refused {refused.Count} ({string.Join(", ", refused.Keys)}). White balance calibration was not touched."
                : $"Picture settings reset to the TV's defaults ({succeeded.Count} settings). White balance calibration was not touched.",
        };
    }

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

        return [];
    }

    private async Task<(bool Ok, string Message)> TryResetAsync(string path, bool luna, JsonObject payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var response = luna
            ? await _session.LunaRequestAsync("reset_picture_settings_luna", path, payload, timeout, "luna", cancellationToken).ConfigureAwait(false)
            : await _session.RequestAsync("reset_picture_settings", path, payload, timeout, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.FailureOrMissing(response);
        return (!failure.Failed, failure.Message);
    }

    [GeneratedRegex(@"(?:doesn'?t support the key|not support|undefined|-1000|Application error|key\(s\)|not allowed)", RegexOptions.IgnoreCase)]
    private static partial Regex ResetKeyRefusal();

    [GeneratedRegex(@"Some keys are not allowed for the request\.\s*\(\s*applyToAllInput\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex ApplyAllReadbackUnavailable();
}
