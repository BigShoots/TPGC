using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Calibration.Greyscale;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>What the TV is currently showing.</summary>
public sealed record LgInputInfo
{
    /// <summary>True when the TV reported a foreground source.</summary>
    public bool Available { get; init; }

    /// <summary>The input key ("hdmi1" to "hdmi4"), or empty when an app is in the foreground.</summary>
    public string Input { get; init; } = string.Empty;

    /// <summary>The TV's input id ("HDMI_1" to "HDMI_4"), or empty.</summary>
    public string InputId { get; init; } = string.Empty;

    /// <summary>The label the owner gave the input, or empty.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>A name for display, for example "HDMI 2 - Player" or "App - Live TV".</summary>
    public string Display { get; init; } = string.Empty;

    /// <summary>The foreground application id.</summary>
    public string AppId { get; init; } = string.Empty;

    /// <summary>Why nothing is available, or empty.</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>One entry of the TV's external input list.</summary>
/// <param name="Id">The input id, for example "HDMI_2".</param>
/// <param name="Label">The label shown on the TV.</param>
/// <param name="AppId">The application id that represents the input.</param>
/// <param name="Connected">True when the TV reports a device on the input.</param>
public sealed record LgExternalInput(string Id, string Label, string AppId, bool Connected);

/// <summary>One route tried while selecting a picture mode.</summary>
/// <param name="Route">"ssap", "luna", "luna-scoped", or on 2021-or-older sets "palm-bridge", "luna-bridge", "palm-bridge-scoped" or "luna-bridge-scoped".</param>
/// <param name="Failed">True when the TV rejected the request or did not answer.</param>
/// <param name="Error">The TV's error text, or empty.</param>
/// <param name="Readback">The last picture mode the TV reported after the attempt, or empty.</param>
public sealed record LgPictureModeAttempt(string Route, bool Failed, string Error, string Readback);

/// <summary>The outcome of selecting a picture mode.</summary>
public sealed record LgPictureModeSelection
{
    /// <summary>The mode that was requested.</summary>
    public string Requested { get; init; } = string.Empty;

    /// <summary>True only when the TV read the requested mode back.</summary>
    public bool Verified { get; init; }

    /// <summary>The route that worked, "already-active", or empty.</summary>
    public string Route { get; init; } = string.Empty;

    /// <summary>
    /// True when the TV accepted the switch even though it could not prove it by readback
    /// (2021-or-older sets, whose bridge write does switch the mode but which may never report it).
    /// </summary>
    public bool Switched { get; init; }

    /// <summary>True when the switch was accepted but not verified: confirm the mode on the TV.</summary>
    public bool ManualConfirmationRequired { get; init; }

    /// <summary>The mode before the request, or empty when the TV does not report it.</summary>
    public string Before { get; init; } = string.Empty;

    /// <summary>The last mode read back, or empty.</summary>
    public string After { get; init; } = string.Empty;

    /// <summary>How many readback polls were made.</summary>
    public int Polls { get; init; }

    /// <summary>How many polls returned a value.</summary>
    public int Readbacks { get; init; }

    /// <summary>"legacy-dv-input-scope-unavailable" when nothing was sent, otherwise empty.</summary>
    public string BlockedReason { get; init; } = string.Empty;

    /// <summary>Every route tried, in order.</summary>
    public IReadOnlyList<LgPictureModeAttempt> Attempts { get; init; } = Array.Empty<LgPictureModeAttempt>();

    /// <summary>"picture-mode-route-unproven", "picture-mode-readback-lost", "picture-mode-not-applied", "unknown-picture-mode-label", or empty when verified or switched.</summary>
    public string ErrorCode { get; init; } = string.Empty;

    /// <summary>An explanation for the operator when the mode was not verified, otherwise empty.</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>The scope of a picture-settings read or write.</summary>
public sealed record LgPictureScope
{
    /// <summary>The input key ("hdmi1" to "hdmi4", optionally with "_pc"), or empty when unknown.</summary>
    public string TvInput { get; init; } = string.Empty;

    /// <summary>The active picture mode as the settings service spells it, or empty.</summary>
    public string PictureMode { get; init; } = string.Empty;

    /// <summary>"sdr", "hdr10", "hlg" or "dv"; empty is treated as SDR.</summary>
    public string SignalMode { get; init; } = string.Empty;

    /// <summary>The settings category. Anything other than a plain token falls back to "picture".</summary>
    public string Category { get; init; } = "picture";
}

/// <summary>One way of sending a picture-settings write.</summary>
/// <param name="Path">The service path, without a scheme.</param>
/// <param name="ViaBridge">True when the write goes through the internal-service bridge.</param>
/// <param name="Payload">The request payload.</param>
public sealed record LgPictureWriteCandidate(string Path, bool ViaBridge, JsonObject Payload);

/// <summary>The outcome of a picture-settings write.</summary>
public sealed record LgPictureWriteResult
{
    /// <summary>True when a route accepted the write.</summary>
    public bool Accepted { get; init; }

    /// <summary>"ssap.settings" or "luna.settings": the route that accepted the write.</summary>
    public string Route { get; init; } = string.Empty;

    /// <summary>The payload of the accepted write; its category and dimension are the scope to read back from.</summary>
    public JsonObject Payload { get; init; } = new();

    /// <summary>
    /// True when the TV did not positively acknowledge the write. Writes sent
    /// through the bridge are always unacknowledged by the settings service
    /// itself; trust only the readback.
    /// </summary>
    public bool Unacknowledged { get; init; }

    /// <summary>True when the refusal was a permission denial on every route.</summary>
    public bool PermissionDenied { get; init; }

    /// <summary>The TV's error text when the write was not accepted.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The values read back in the scope of the accepted write (only the keys asked for).</summary>
    public JsonObject Readback { get; init; } = new();

    /// <summary>The last reply received.</summary>
    public LgMessage? Response { get; init; }

    /// <summary>
    /// A short code when the write was refused before or after sending: "ddc-only-white-balance",
    /// "non-writable-picture-mode", "panel-light-rejected", or empty.
    /// </summary>
    public string ErrorCode { get; init; } = string.Empty;
}

/// <summary>What the TV says its picture mode is, compared with what the caller wants.</summary>
/// <param name="TvPictureMode">The mode read from the TV, or empty when unknown.</param>
/// <param name="Readable">True when the TV reported a mode.</param>
/// <param name="TvMatches">False only when the TV reported a different mode from the wanted one.</param>
/// <param name="LastWrittenMatches">False only when the mode last written by the application differs from the wanted one.</param>
public sealed record LgPictureModeProbe(string TvPictureMode, bool Readable, bool TvMatches, bool LastWrittenMatches);

/// <summary>The outcome of one panel-protection control.</summary>
/// <param name="Name">The control name from the capability database.</param>
/// <param name="ServiceUri">The internal service method that was called.</param>
/// <param name="Dispatched">True when the bridge carried the request. The TV offers no acknowledgement or readback.</param>
/// <param name="Error">The bridge's error text, or empty.</param>
public sealed record LgPanelProtectionResult(string Name, string ServiceUri, bool Dispatched, string Error);

/// <summary>
/// Everyday control of a paired TV: information, inputs, picture modes and
/// picture settings. Every method uses the session it was created with and
/// leaves the session open.
/// </summary>
public sealed partial class LgTvClient
{
    private const string SettingsBridgePath = "com.webos.settingsservice/setSystemSettings";
    private readonly LgSession _session;

    /// <summary>Creates a client for an open session.</summary>
    public LgTvClient(LgSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>The session in use.</summary>
    public LgSession Session => _session;

    /// <summary>
    /// The picture mode this client last asked the TV to switch to (accepted or verified), or empty.
    /// It is what was asked for, not proof: on 2021-and-older sets the switch cannot be read back,
    /// and there it is the only record of the mode the panel was asked to show. The client lives
    /// for one connection, so a new connection starts with none.
    /// </summary>
    public string LastRequestedPictureMode { get; private set; } = string.Empty;

    /// <summary>How many readback polls follow each picture-mode route.</summary>
    public int PictureModePolls { get; set; } = 12;

    /// <summary>The pause before each picture-mode readback poll.</summary>
    public TimeSpan PictureModePollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The overall time allowed for selecting a picture mode.</summary>
    public TimeSpan PictureModeDeadline { get; set; } = TimeSpan.FromSeconds(20);

    [GeneratedRegex(@"(?:^|[._-])hdmi[_-]?([1-4])(?:$|[._-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HdmiApp();

    [GeneratedRegex(@"^hdmi[1-4](?:_pc)?$")]
    private static partial Regex TvInputKey();

    [GeneratedRegex(@"\A[A-Za-z0-9$_.-]{1,200}\z")]
    private static partial Regex CategoryToken();

    [GeneratedRegex(@"HDMI[_\s-]*([1-4])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HdmiId();

    [GeneratedRegex(@"HDMI\s*([1-4])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HdmiLabel();

    [GeneratedRegex(@"hdmi([1-4])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HdmiAppLoose();

    [GeneratedRegex(@"(?:doesn'?t support the key|not support|undefined|-1000|Application error)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScopeFallbackError();

    [GeneratedRegex(@"no\s+matched\s+extended\s+item", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoMatchedItem();

    [GeneratedRegex(@"[^A-Za-z0-9_]")]
    private static partial Regex UnsafeIdCharacter();

    /// <summary>Reads the TV's system information (model name, features).</summary>
    public async Task<JsonObject?> GetSystemInfoAsync(CancellationToken cancellationToken = default)
        => PayloadOrNull(await _session.RequestAsync("get_sys_info", "system/getSystemInfo", null, _session.Timeout(2), cancellationToken).ConfigureAwait(false));

    /// <summary>Reads the TV's software information (firmware version, platform name, device id).</summary>
    public async Task<JsonObject?> GetSoftwareInfoAsync(CancellationToken cancellationToken = default)
        => PayloadOrNull(await _session.RequestAsync("get_sw_info", "com.webos.service.update/getCurrentSWInformation", null, _session.Timeout(2), cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Reads which source is in the foreground. An HDMI input is recognised
    /// from the foreground application id; its label comes from the external
    /// input list.
    /// </summary>
    public async Task<LgInputInfo> GetCurrentInputAsync(CancellationToken cancellationToken = default)
    {
        var timeout = _session.Timeout(2);
        var response = await _session.RequestAsync("get_foreground_app", "com.webos.applicationManager/getForegroundAppInfo", null, timeout, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(response);
        if (failure.Failed || response?.Payload is null)
        {
            return new LgInputInfo { Message = failure.Message.Length != 0 ? failure.Message : "LG TV did not report its current input." };
        }

        var payload = response.Payload;
        var appId = FirstSet(payload, "appId", "app_id", "id");
        var title = FirstSet(payload, "title", "name");
        var match = HdmiApp().Match(appId);
        var number = match.Success ? match.Groups[1].Value : null;
        var inputId = number is null ? string.Empty : "HDMI_" + number;
        var label = string.Empty;
        if (number is not null)
        {
            foreach (var device in await GetExternalInputsAsync("get_external_inputs_for_current", cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(device.Id, inputId, StringComparison.OrdinalIgnoreCase) || string.Equals(device.AppId, appId, StringComparison.OrdinalIgnoreCase))
                {
                    label = device.Label;
                    break;
                }
            }
        }

        var display = string.Empty;
        if (number is not null)
        {
            display = "HDMI " + number;
            var normal = Regex.Replace(label.ToLowerInvariant(), @"[\s_-]+", string.Empty);
            if (label.Length != 0 && normal != "hdmi" + number)
            {
                display += " - " + label;
            }
        }
        else if (title.Length != 0)
        {
            display = "App - " + title;
        }
        else if (appId.Length != 0)
        {
            display = "App - " + appId;
        }

        return new LgInputInfo
        {
            Available = display.Length != 0,
            Input = number is null ? string.Empty : "hdmi" + number,
            InputId = inputId,
            Label = label,
            Display = display,
            AppId = appId,
            Message = display.Length != 0 ? string.Empty : "LG TV returned no foreground source.",
        };
    }

    /// <summary>Lists the TV's external inputs.</summary>
    public Task<IReadOnlyList<LgExternalInput>> GetExternalInputsAsync(CancellationToken cancellationToken = default)
        => GetExternalInputsAsync("get_external_inputs", cancellationToken);

    /// <summary>
    /// Finds the TV's input id for a target such as "hdmi2". When the list
    /// does not contain it the conventional id ("HDMI_2") is returned; with
    /// no target, the first connected HDMI input, then the first HDMI input,
    /// then "HDMI_1".
    /// </summary>
    public async Task<string> ResolveInputIdAsync(string? targetInput, CancellationToken cancellationToken = default)
    {
        var target = (targetInput ?? string.Empty).ToLowerInvariant();
        var wanted = target.Length >= 5 && target.StartsWith("hdmi", StringComparison.Ordinal) && target[4] is >= '1' and <= '4' ? "HDMI_" + target[4] : string.Empty;
        string firstHdmi = string.Empty, firstConnected = string.Empty;
        foreach (var device in await GetExternalInputsAsync("get_external_inputs", cancellationToken).ConfigureAwait(false))
        {
            var match = HdmiId().Match(device.Id);
            if (!match.Success)
            {
                match = HdmiLabel().Match(device.Label);
            }

            if (!match.Success)
            {
                match = HdmiAppLoose().Match(device.AppId);
            }

            if (!match.Success)
            {
                continue;
            }

            var normal = device.Id.Length != 0 ? device.Id : "HDMI_" + match.Groups[1].Value;
            if (firstHdmi.Length == 0)
            {
                firstHdmi = normal;
            }

            if (device.Connected && firstConnected.Length == 0)
            {
                firstConnected = normal;
            }

            if (wanted.Length != 0 && string.Equals(normal, wanted, StringComparison.OrdinalIgnoreCase))
            {
                return normal;
            }
        }

        return wanted.Length != 0 ? wanted : firstConnected.Length != 0 ? firstConnected : firstHdmi.Length != 0 ? firstHdmi : "HDMI_1";
    }

    /// <summary>
    /// Switches the TV to an HDMI input. The input-switch request is tried
    /// first; when the TV rejects it the input's application is launched instead.
    /// </summary>
    /// <returns>The input id that was requested, and whether the TV accepted either request.</returns>
    public async Task<(bool Accepted, string InputId)> SwitchInputAsync(string? targetInput, CancellationToken cancellationToken = default)
    {
        var timeout = _session.Timeout(2);
        var inputId = await ResolveInputIdAsync(targetInput, cancellationToken).ConfigureAwait(false);
        var response = await _session.RequestAsync("switch_input", "tv/switchInput", new JsonObject { ["inputId"] = inputId }, timeout, cancellationToken).ConfigureAwait(false);
        if (LgResponses.IsOk(response))
        {
            return (true, inputId);
        }

        var match = HdmiId().Match(inputId);
        if (match.Success)
        {
            response = await _session.RequestAsync("launch_input", "com.webos.applicationManager/launch", new JsonObject { ["id"] = "com.webos.app.hdmi" + match.Groups[1].Value }, timeout, cancellationToken).ConfigureAwait(false);
            if (LgResponses.IsOk(response))
            {
                return (true, inputId);
            }
        }

        return (false, inputId);
    }

    /// <summary>
    /// Reads the active picture mode as the settings service spells it.
    /// Returns an empty string when the TV does not report it; some
    /// generations never do.
    /// </summary>
    public async Task<string> GetCurrentPictureModeAsync(CancellationToken cancellationToken = default)
    {
        var timeout = _session.Timeout(2);
        // Older sets may expose the active mode only through the same read used
        // after a bridge switch. This query does not change the picture mode.
        if (_session.Generation.PictureModeReadForbidden)
        {
            var mode = await PalmPictureModeAsync("get_active_picture_mode_palm", timeout, cancellationToken).ConfigureAwait(false);
            if (mode.Length > 0) return mode;
        }
        var active = await CurrentPictureModeAsync("get_calibration_picture_mode", timeout, cancellationToken).ConfigureAwait(false);
        for (var retry = 1; active.Length == 0 && retry <= 3 && !_session.Generation.PictureModeReadForbidden; retry++)
        {
            await Task.Delay(_session.Options.PictureModeRetryDelay, cancellationToken).ConfigureAwait(false);
            active = await CurrentPictureModeAsync("get_calibration_picture_mode_" + retry.ToString(CultureInfo.InvariantCulture), timeout, cancellationToken).ConfigureAwait(false);
        }
        return active;
    }

    /// <summary>After an HDMI restart, allow the same TV and input to return to the selected mode.</summary>
    public async Task WaitForSignalLockAsync(string signal, string pictureMode, string input, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            while (true)
            {
                var actual = await GetCurrentPictureModeAsync(limit.Token).ConfigureAwait(false);
                if (actual.Length == 0) throw new LgException("The TV did not report its current picture mode.");
                if (input.Length > 0)
                {
                    var source = await GetCurrentInputAsync(limit.Token).ConfigureAwait(false);
                    if (!string.Equals(input, source.Input, StringComparison.OrdinalIgnoreCase))
                        throw new LgException("The TV input changed or could not be verified. Check the input before continuing.");
                }
                if (LgPictureModes.SignalCompatible(actual, signal)
                    && LgPictureModes.TokensAgree(pictureMode, actual, signal, Session.Capabilities)) return;
                await Task.Delay(TimeSpan.FromSeconds(2), limit.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new LgException($"The TV did not return to {pictureMode} within 35 seconds. Check the signal and picture mode.");
        }
    }

    /// <summary>
    /// Infers the signal type the TV is showing from its active picture mode:
    /// "dv", "hdr10" (HDR10 or HLG) or "sdr". Empty when the mode is unknown.
    /// </summary>
    public async Task<string> GetCurrentSignalAsync(CancellationToken cancellationToken = default)
        => LgPictureModes.SignalFor(await GetCurrentPictureModeAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Reads the mode the TV is actually in and compares it, and the mode
    /// the application last wrote, with the wanted mode. TVs that cannot
    /// report their mode are not asked.
    /// </summary>
    /// <param name="wantedPictureMode">The mode the caller wants.</param>
    /// <param name="signalMode">The signal type being shown.</param>
    /// <param name="lastWrittenPictureMode">The mode last written, or null for <see cref="LastRequestedPictureMode"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<LgPictureModeProbe> ProbePictureModeAsync(string? wantedPictureMode, string? signalMode, string? lastWrittenPictureMode = null, CancellationToken cancellationToken = default)
    {
        lastWrittenPictureMode ??= LastRequestedPictureMode;
        var profile = _session.Capabilities;
        var readable = !_session.Generation.PictureModeReadForbidden;
        var mode = readable ? await CurrentPictureModeAsync("get_picture_mode_for_reset", _session.Timeout(2), cancellationToken).ConfigureAwait(false) : string.Empty;
        return new LgPictureModeProbe(
            mode,
            mode.Length != 0,
            LgPictureModes.TokensAgree(wantedPictureMode, mode, signalMode, profile),
            LgPictureModes.TokensAgree(wantedPictureMode, lastWrittenPictureMode, signalMode, profile));
    }

    /// <summary>
    /// Selects a picture mode and proves it by reading the mode back. The
    /// public settings route is tried first, then the internal-service
    /// bridge. Dolby Vision modes on 2018 to 2022 platforms use only the
    /// bridge, scoped to the active HDMI input, and need
    /// <paramref name="tvInput"/>. Sets that take white balance only as a 1D
    /// upload (2021 and older) use the bridge under palm:// then luna://, bare
    /// then input-scoped; an accepted write there counts as switched
    /// (<see cref="LgPictureModeSelection.Switched"/>) even when the set cannot
    /// read the mode back.
    /// </summary>
    /// <param name="pictureMode">The settings value to select (see <see cref="LgPictureModes.SettingsValue"/>).</param>
    /// <param name="tvInput">The active input key, for example "hdmi2", or empty.</param>
    /// <param name="signalMode">The signal type being shown.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgPictureModeSelection> SelectPictureModeAsync(string pictureMode, string? tvInput = null, string? signalMode = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(pictureMode);
        var selection = await SelectPictureModeCoreAsync(pictureMode, tvInput, signalMode, cancellationToken).ConfigureAwait(false);
        if (selection.Verified || selection.Switched)
        {
            LastRequestedPictureMode = selection.Requested.Length != 0 ? selection.Requested : pictureMode;
        }

        return selection;
    }

    private async Task<LgPictureModeSelection> SelectPictureModeCoreAsync(string pictureMode, string? tvInput, string? signalMode, CancellationToken cancellationToken)
    {
        var timeout = _session.Timeout(2);
        var input = NormalizeTvInput(tvInput);
        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        if (_session.Generation.DdcOnlyWhiteBalance)
        {
            return await SelectPictureModeOnBridgeAsync(pictureMode, input, timeout, cancellationToken).ConfigureAwait(false);
        }

        var readbackTimeout = timeout < TimeSpan.FromSeconds(3) ? timeout : TimeSpan.FromSeconds(3);
        var deadline = DateTime.UtcNow + PictureModeDeadline;
        var before = await CurrentPictureModeAsync("get_picture_mode_before", readbackTimeout, cancellationToken).ConfigureAwait(false);
        var attempts = new List<LgPictureModeAttempt>();
        var result = new LgPictureModeSelection { Requested = pictureMode, Before = before, Attempts = attempts };
        if (SameMode(before, pictureMode))
        {
            return result with { Verified = true, Route = "already-active", After = before };
        }

        var legacy = LgPictureModes.LegacyDolbyVisionRouteRequired(_session.Generation, pictureMode, signal);
        if (legacy && input.Length == 0)
        {
            return Explain(result with { BlockedReason = "legacy-dv-input-scope-unavailable" });
        }

        var payload = new JsonObject { ["category"] = "picture", ["settings"] = new JsonObject { ["pictureMode"] = pictureMode } };
        var routes = new List<(string Label, Func<Task<LgMessage?>> Send)>();
        if (legacy)
        {
            var scoped = new JsonObject
            {
                ["category"] = "picture",
                ["settings"] = new JsonObject { ["pictureMode"] = pictureMode },
                ["current_app"] = true,
                ["dimension"] = new JsonObject { ["input"] = input, ["_3dStatus"] = "2d" },
            };
            routes.Add(("luna-scoped", () => _session.LunaRequestAsync("set_picture_mode_luna_scoped", SettingsBridgePath, scoped, timeout, "luna", cancellationToken)));
        }
        else
        {
            routes.Add(("ssap", () => _session.RequestAsync("set_picture_mode_ssap", "settings/setSystemSettings", payload, timeout, cancellationToken)));
            routes.Add(("luna", () => _session.LunaRequestAsync("set_picture_mode_luna", SettingsBridgePath, payload, timeout, "luna", cancellationToken)));
        }

        int polls = 0, readbacks = 0;
        var lastAfter = string.Empty;
        foreach (var (label, send) in routes)
        {
            var response = await send().ConfigureAwait(false);
            var failure = LgResponses.Failure(response);
            var failed = failure.Failed;
            var message = failure.Message;
            if (response is null)
            {
                failed = true;
                message = "no response from TV";
            }

            // The bridge performs the write when the alert closes, so a
            // failed close may still have switched the mode: poll regardless.
            var after = string.Empty;
            if (!failed || label.StartsWith("luna", StringComparison.Ordinal))
            {
                for (var poll = 0; poll < PictureModePolls && DateTime.UtcNow <= deadline; poll++)
                {
                    await Task.Delay(PictureModePollInterval, cancellationToken).ConfigureAwait(false);
                    polls++;
                    var read = await CurrentPictureModeAsync("get_picture_mode_poll_" + polls.ToString(CultureInfo.InvariantCulture), readbackTimeout, cancellationToken).ConfigureAwait(false);
                    if (read.Length != 0)
                    {
                        after = read;
                        readbacks++;
                    }

                    if (SameMode(after, pictureMode))
                    {
                        break;
                    }
                }
            }

            attempts.Add(new LgPictureModeAttempt(label, failed, message, after));
            if (after.Length != 0)
            {
                lastAfter = after;
            }

            if (SameMode(after, pictureMode))
            {
                return result with { Verified = true, Route = label, After = after, Polls = polls, Readbacks = readbacks };
            }

            if ((failed && NoMatchedItem().IsMatch(message)) || DateTime.UtcNow > deadline)
            {
                break;
            }
        }

        return Explain(result with { After = lastAfter, Polls = polls, Readbacks = readbacks });
    }

    /// <summary>The pause after an accepted bridge picture-mode write on a 2021-or-older set, before the readback.</summary>
    public TimeSpan BridgeSwitchSettle { get; set; } = TimeSpan.FromMilliseconds(650);

    /// <summary>
    /// Selects a picture mode given any spelling of it (a menu label, a selection token or a
    /// settings value). A label that does not name a mode available for the signal is refused
    /// with "unknown-picture-mode-label" and nothing is sent.
    /// </summary>
    /// <param name="label">The mode as the caller names it.</param>
    /// <param name="tvInput">The active input key, for example "hdmi2", or empty.</param>
    /// <param name="signalMode">The signal type being shown, or empty when unknown.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public Task<LgPictureModeSelection> SelectPictureModeByLabelAsync(string label, string? tvInput = null, string? signalMode = null, CancellationToken cancellationToken = default)
    {
        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        if (signal is not ("sdr" or "hdr10" or "hlg" or "dv"))
        {
            signal = string.Empty;
        }

        var value = LgPictureModes.SettingsValue(label, signal, _session.Capabilities);
        if (value.Length == 0)
        {
            var hint = signal.Length != 0
                ? $"Switch the generator to the matching signal (for example SDR for ISF Dark Room) or pick a {signal} picture mode (for example {string.Join(", ", LgPictureModes.SignalExamples(signal))})."
                : "Use one of the picture-mode list values (for example SDR Expert Dark, HDR Cinema, HDR Filmmaker).";
            return Task.FromResult(new LgPictureModeSelection
            {
                Requested = label ?? string.Empty,
                ErrorCode = "unknown-picture-mode-label",
                Message = $"LG picture mode '{label}' is not available in the current signal mode{(signal.Length != 0 ? $" ({signal})" : string.Empty)}. {hint} Nothing was sent.",
            });
        }

        return SelectPictureModeAsync(value, tvInput, signalMode, cancellationToken);
    }

    /// <summary>
    /// Picture-mode switching on sets that take white balance only as a 1D upload (2021 and
    /// older): the public settings route cannot switch or report the mode there, so the
    /// internal-service bridge is used under the older palm:// scheme, then luna://, first
    /// without and then with the input scope. An accepted bridge write does perform the
    /// switch on these sets; the readback only upgrades it to verified where the set answers.
    /// </summary>
    private async Task<LgPictureModeSelection> SelectPictureModeOnBridgeAsync(string pictureMode, string input, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var before = await PalmPictureModeAsync("get_picture_mode_palm_pre", timeout, cancellationToken).ConfigureAwait(false);
        var bare = new JsonObject { ["category"] = "picture", ["settings"] = new JsonObject { ["pictureMode"] = pictureMode } };
        var routes = new List<(string Label, string Scheme, JsonObject Payload)> { ("palm-bridge", "palm", bare), ("luna-bridge", "luna", bare) };
        if (input.Length != 0)
        {
            var scoped = new JsonObject
            {
                ["category"] = "picture",
                ["settings"] = new JsonObject { ["pictureMode"] = pictureMode },
                ["current_app"] = true,
                ["dimension"] = new JsonObject { ["input"] = input, ["_3dStatus"] = "2d" },
            };
            routes.Add(("palm-bridge-scoped", "palm", scoped));
            routes.Add(("luna-bridge-scoped", "luna", scoped));
        }

        var attempts = new List<LgPictureModeAttempt>();
        var result = new LgPictureModeSelection { Requested = pictureMode, Before = before, Attempts = attempts };
        var readbacks = 0;
        foreach (var (label, scheme, payload) in routes)
        {
            var response = await _session.LunaRequestAsync("set_picture_mode_" + label.Replace('-', '_'), SettingsBridgePath, (JsonObject)payload.DeepClone(), timeout, scheme, cancellationToken).ConfigureAwait(false);
            var failure = LgResponses.Failure(response);
            var failed = failure.Failed || response is null;
            if (!failed && BridgeSwitchSettle > TimeSpan.Zero)
            {
                await Task.Delay(BridgeSwitchSettle, cancellationToken).ConfigureAwait(false);
            }

            var after = await PalmPictureModeAsync("get_picture_mode_post_" + label.Replace('-', '_'), timeout, cancellationToken).ConfigureAwait(false);
            if (after.Length == 0)
            {
                after = await CurrentPictureModeAsync("get_picture_mode_post_" + label.Replace('-', '_') + "_ssap", timeout, cancellationToken).ConfigureAwait(false);
            }

            if (after.Length != 0)
            {
                readbacks++;
            }

            attempts.Add(new LgPictureModeAttempt(label, failed, failed ? (failure.Message.Length != 0 ? failure.Message : "no response from TV") : string.Empty, after));
            if (failed)
            {
                continue;
            }

            var verified = after.Length != 0 && SameMode(after, pictureMode);
            return result with
            {
                Verified = verified,
                Switched = true,
                ManualConfirmationRequired = !verified,
                Route = label,
                After = after,
                Polls = attempts.Count,
                Readbacks = readbacks,
                Message = verified ? string.Empty : $"LG accepted the '{pictureMode}' picture-mode command but cannot report the active mode on this generation. Confirm the mode on the TV before calibration.",
            };
        }

        return result with
        {
            Polls = attempts.Count,
            Readbacks = readbacks,
            After = attempts.LastOrDefault(a => a.Readback.Length != 0)?.Readback ?? string.Empty,
            ErrorCode = "picture-mode-not-applied",
            Message = $"This LG TV refused the '{pictureMode}' picture-mode command on every bridge route ({string.Join("; ", attempts.Select(a => $"{a.Route}: {a.Error}"))}). Select the mode with the TV remote, then continue.",
        };
    }

    private async Task<string> PalmPictureModeAsync(string id, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var response = await _session.PalmRequestAsync(id, "com.webos.settingsservice/getSystemSettings", new JsonObject { ["category"] = "picture", ["keys"] = new JsonArray("pictureMode") }, timeout, cancellationToken).ConfigureAwait(false);
        if (response is null || LgResponses.Failure(response).Failed)
        {
            return string.Empty;
        }

        return response.Payload?["settings"] is JsonObject settings ? LgJson.TextIfSet(settings, "pictureMode") : string.Empty;
    }

    /// <summary>
    /// Lists, in the order they are tried, the read requests that can return
    /// picture settings for a scope: the scoped categories first, then the
    /// plain category with a full dimension, a mode-only dimension, and no
    /// dimension. An unknown input is never replaced by a guess.
    /// </summary>
    public static IReadOnlyList<JsonObject> ReadbackPayloads(IEnumerable<string> keys, string? pictureMode, string? tvInput, string? signalMode)
    {
        var keyList = keys.ToArray();
        var mode = pictureMode ?? string.Empty;
        var input = tvInput ?? string.Empty;
        var payloads = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string category, JsonObject? dimension)
        {
            if (!seen.Add(category + "|" + (dimension is null ? string.Empty : LgJson.Canonical(dimension))))
            {
                return;
            }

            var entry = new JsonObject { ["category"] = category, ["keys"] = new JsonArray(keyList.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()) };
            if (dimension is not null)
            {
                entry["dimension"] = dimension;
            }

            payloads.Add(entry);
        }

        if (input.Length != 0 && mode.Length != 0)
        {
            foreach (var category in ScopedCategories(input, mode, signalMode))
            {
                Add(category, null);
            }

            Add("picture", new JsonObject { ["input"] = input, ["pictureMode"] = mode, ["_3dStatus"] = "2d" });
        }

        if (mode.Length != 0)
        {
            Add("picture", new JsonObject { ["pictureMode"] = mode });
        }

        Add("picture", null);
        return payloads;
    }

    /// <summary>
    /// Lists, in the order they are tried, the write requests for picture
    /// settings in a scope: four shapes over the public route, then the same
    /// four through the internal-service bridge.
    /// </summary>
    public static IReadOnlyList<LgPictureWriteCandidate> ApplyPayloads(JsonObject settings, string? pictureMode, string? tvInput, string? signalMode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var mode = pictureMode ?? string.Empty;
        var input = tvInput ?? string.Empty;
        var candidates = new List<LgPictureWriteCandidate>();
        foreach (var (path, bridge) in new[] { ("settings/setSystemSettings", false), (SettingsBridgePath, true) })
        {
            if (input.Length != 0 && mode.Length != 0)
            {
                candidates.Add(new LgPictureWriteCandidate(path, bridge, new JsonObject
                {
                    ["category"] = "picture",
                    ["dimension"] = new JsonObject { ["input"] = input, ["pictureMode"] = mode, ["_3dStatus"] = "2d" },
                    ["settings"] = settings.DeepClone(),
                }));
            }

            if (mode.Length != 0)
            {
                candidates.Add(new LgPictureWriteCandidate(path, bridge, new JsonObject
                {
                    ["category"] = "picture",
                    ["dimension"] = new JsonObject { ["pictureMode"] = mode },
                    ["settings"] = settings.DeepClone(),
                }));
            }

            candidates.Add(new LgPictureWriteCandidate(path, bridge, new JsonObject { ["category"] = "picture", ["settings"] = settings.DeepClone() }));
            foreach (var category in ScopedCategories(input, mode, signalMode))
            {
                candidates.Add(new LgPictureWriteCandidate(path, bridge, new JsonObject { ["category"] = category, ["settings"] = settings.DeepClone() }));
            }
        }

        return candidates;
    }

    /// <summary>The category suffixes that select a signal type's copy of a picture mode, most specific first.</summary>
    public static IReadOnlyList<string> SignalSuffixes(string? signalMode) => (signalMode ?? string.Empty).ToLowerInvariant() switch
    {
        "" or "sdr" => ["sdr", "x"],
        "hdr10" => ["hdr10", "hdr", "x"],
        "hlg" => ["hlg", "hdr", "x"],
        "dv" or "dolby" => ["dolby", "dv", "x"],
        var other => [other, "x"],
    };

    /// <summary>
    /// The scoped category names for an input and picture mode, for example
    /// <c>picture$hdmi1.filmMaker.2d.sdr</c>. Empty when either is unknown.
    /// </summary>
    public static IReadOnlyList<string> ScopedCategories(string? tvInput, string? pictureMode, string? signalMode)
    {
        if (string.IsNullOrEmpty(tvInput) || string.IsNullOrEmpty(pictureMode))
        {
            return [];
        }

        return SignalSuffixes(signalMode).Where(s => s.Length != 0).Select(s => $"picture${tvInput}.{pictureMode}.2d.{s}").Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Reads picture settings. The TV is asked for all keys at once in each
    /// candidate scope; keys it leaves out are asked for one at a time, and
    /// the search stops as soon as every key has a value.
    /// </summary>
    /// <param name="keys">The setting names to read.</param>
    /// <param name="scope">Where to read from.</param>
    /// <param name="writeScope">When given (the payload of an accepted write), read only from that write's category and dimension.</param>
    /// <param name="readErrors">When given, receives the reason for each key that had to be read individually.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<JsonObject> GetPictureSettingsAsync(IEnumerable<string> keys, LgPictureScope? scope = null, JsonObject? writeScope = null, IDictionary<string, string>? readErrors = null, CancellationToken cancellationToken = default)
    {
        scope ??= new LgPictureScope();
        var keyList = keys.ToArray();
        var settings = new JsonObject();
        var category = NormalizeCategory(scope.Category);
        if (_session.Generation.DdcOnlyWhiteBalance && category.StartsWith("picture", StringComparison.Ordinal))
        {
            // These sets keep white balance in the calibration 1D LUT and do not report the
            // picture mode, colour temperature or white balance over the settings service.
            foreach (var key in keyList.Where(DdcOnlyUnreadable))
            {
                if (readErrors is not null)
                {
                    readErrors[key] = "Not read on this LG generation: white balance lives in the calibration 1D LUT.";
                }
            }

            keyList = keyList.Where(k => !DdcOnlyUnreadable(k)).ToArray();
        }

        if (keyList.Length == 0)
        {
            return settings;
        }

        var timeout = _session.Timeout(2);
        IReadOnlyList<JsonObject> payloads;
        if (writeScope is not null)
        {
            var only = new JsonObject { ["category"] = LgJson.Text(writeScope, "category"), ["keys"] = KeyArray(keyList) };
            if (writeScope["dimension"] is JsonObject dimension)
            {
                only["dimension"] = dimension.DeepClone();
            }

            payloads = [only];
        }
        else if (category != "picture")
        {
            payloads = [new JsonObject { ["category"] = category, ["keys"] = KeyArray(keyList) }];
        }
        else
        {
            payloads = ReadbackPayloads(keyList, scope.PictureMode, NormalizeTvInput(scope.TvInput), scope.SignalMode);
        }

        foreach (var payload in payloads)
        {
            var response = await _session.RequestAsync("get_picture_settings", "settings/getSystemSettings", payload, timeout, cancellationToken).ConfigureAwait(false);
            if (!LgResponses.Failure(response).Failed && response?.Payload?["settings"] is JsonObject found)
            {
                foreach (var pair in found)
                {
                    if (!settings.ContainsKey(pair.Key))
                    {
                        settings[pair.Key] = pair.Value?.DeepClone();
                    }
                }
            }

            foreach (var key in keyList)
            {
                if (settings.ContainsKey(key))
                {
                    continue;
                }

                var single = LgJson.CloneObject(payload);
                single["keys"] = new JsonArray(JsonValue.Create(key));
                var reply = await _session.RequestAsync("get_picture_settings_" + UnsafeIdCharacter().Replace(key, "_"), "settings/getSystemSettings", single, timeout, cancellationToken).ConfigureAwait(false);
                var failure = LgResponses.Failure(reply);
                var values = reply?.Payload?["settings"] as JsonObject;
                if (readErrors is not null)
                {
                    readErrors[key] = failure.Failed ? (failure.Message.Length != 0 ? failure.Message : "Read request failed") : values is not null ? "No value returned by TV" : "Invalid read response";
                }

                if (!failure.Failed && values is not null && values.ContainsKey(key))
                {
                    settings[key] = values[key]?.DeepClone();
                    readErrors?.Remove(key);
                }
            }

            if (keyList.All(settings.ContainsKey))
            {
                break;
            }
        }

        return settings;
    }

    /// <summary>The panel-light settings, written and verified with their own route ladder.</summary>
    public static IReadOnlyList<string> PanelLightKeys { get; } = ["backlight", "oledLight", "oledPixelBrightness"];

    /// <summary>How many times a panel-light fallback route is polled for the new value before it is called ineffective.</summary>
    public int PanelLightRoutePolls { get; set; } = 8;

    /// <summary>The pause between those polls, and between panel-light readback attempts.</summary>
    public TimeSpan PanelLightPollInterval { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>How many times a panel-light write is read back before it is reported unverified.</summary>
    public int PanelLightReadbackAttempts { get; set; } = 14;

    [GeneratedRegex(@"^(?:expert1|expert2|isfexpert1|isfexpert2|technicolorexpert|filmmaker|filmmakermode|cinema|cinemahome|game|hdr_cinema|hdr_cinema_bright|hdr_filmmaker|hdr_filmmakermode|hdr_game|hdr_technicolorexpert|dolby_hdr_[a-z_]+)$")]
    private static partial Regex WhiteBalanceModes();

    [GeneratedRegex(@"\A-?\d+(?:\.\d+)?\z")]
    private static partial Regex PlainNumber();

    /// <summary>True for the white-balance keys: whiteBalance* and adjustingLuminance*.</summary>
    public static bool IsWhiteBalanceKey(string key)
        => key.StartsWith("whiteBalance", StringComparison.Ordinal) || key.StartsWith("adjustingLuminance", StringComparison.Ordinal);

    /// <summary>
    /// True when the TV accepts native white-balance writes in this picture mode: the Expert,
    /// ISF, Filmmaker, Cinema, Technicolor and Game modes and every Dolby Vision mode, judged by
    /// the mode's calibration name.
    /// </summary>
    public static bool WhiteBalanceWritableMode(string? pictureMode, LgCapabilityProfile? profile = null, string? signalMode = null)
    {
        var calibration = LgPictureModes.CalibrationMode(pictureMode, profile, signalMode);
        var name = (calibration.Length != 0 ? calibration : pictureMode ?? string.Empty).ToLowerInvariant();
        return name.Length != 0 && WhiteBalanceModes().IsMatch(name);
    }

    /// <summary>
    /// Writes picture settings. The public settings route is tried first with the scope's
    /// picture mode and input as the dimension (panel light goes without one). When the TV
    /// answers that it does not support the key in that form, the full dimension, the scoped
    /// category and then the same two through the internal-service bridge are tried. When the
    /// TV refuses for lack of permission, the bridge is tried with the scoped category.
    /// Panel light has its own ladder (see <see cref="PanelLightKeys"/>): a fallback route is
    /// accepted only once the TV's active picture settings hold the new value, and the route
    /// that worked is tried first next time.
    /// White-balance writes carry the active picture mode inside the settings, are refused
    /// outside the modes that accept them, and are refused on generations that take white
    /// balance only as a 1D LUT upload. Keys whose contract asks for it add current_app.
    /// </summary>
    /// <param name="settings">The setting names and values to write.</param>
    /// <param name="scope">Where to write.</param>
    /// <param name="readbackKeys">Keys to read back in the scope of the accepted write, or null to skip the readback.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgPictureWriteResult> SetPictureSettingsAsync(JsonObject settings, LgPictureScope? scope = null, IEnumerable<string>? readbackKeys = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        scope ??= new LgPictureScope();
        var timeout = _session.Timeout(2);
        var category = NormalizeCategory(scope.Category);
        var input = NormalizeTvInput(scope.TvInput);
        var mode = scope.PictureMode;
        var toApply = (JsonObject)settings.DeepClone();
        var keys = toApply.Select(p => p.Key).ToList();
        var whiteBalance = keys.Any(IsWhiteBalanceKey);
        var panelLightOnly = category == "picture" && keys.Count != 0 && keys.All(k => PanelLightKeys.Contains(k, StringComparer.Ordinal));
        if (whiteBalance && _session.Generation.DdcOnlyWhiteBalance)
        {
            // These sets take white balance only as a 1D LUT upload in calibration mode: a full
            // 22-point write (method and the R, G and B tables) is turned into that upload.
            if (LgDdcWhiteBalance.HasRgbTables(toApply))
            {
                var ddc = await SetDdcWhiteBalanceAsync(toApply, scope, null, false, cancellationToken).ConfigureAwait(false);
                return ddc.ToPictureWriteResult(category);
            }

            return new LgPictureWriteResult
            {
                ErrorCode = "ddc-only-white-balance",
                Message = "This LG TV (2021 or older) takes white balance only as a 1D LUT uploaded in calibration mode. Send the white-balance method with the full red, green and blue tables so the 1D LUT can be built. Nothing was sent.",
                Payload = new JsonObject { ["category"] = category, ["settings"] = toApply.DeepClone() },
            };
        }

        var contracts = LgSettingContracts.For(_session.Capabilities, keys, scope.SignalMode, mode);
        if (whiteBalance && mode.Length != 0)
        {
            // The mode list predates live proof: a mode the capability data records as verified,
            // with none of the white-balance keys hidden in it, is writable too.
            var writable = WhiteBalanceWritableMode(mode, _session.Capabilities, scope.SignalMode)
                || keys.Where(IsWhiteBalanceKey).All(k => contracts.TryGetValue(k, out var c) && c.Availability == "available");
            if (!writable)
            {
                return new LgPictureWriteResult
                {
                    ErrorCode = "non-writable-picture-mode",
                    Message = $"LG TV is on picture mode '{mode}'. White-balance writes are only accepted on Expert/ISF/Filmmaker/Cinema modes; switch the TV to one of those before adjusting RGB. Nothing was sent.",
                    Payload = new JsonObject { ["category"] = category, ["settings"] = toApply.DeepClone() },
                };
            }

            toApply["pictureMode"] = mode;
        }

        var payload = new JsonObject { ["category"] = category, ["settings"] = toApply.DeepClone() };
        if (keys.Any(k => contracts.TryGetValue(k, out var c) && LgJson.IsTruthy((c.Control["write"] as JsonObject)?["current_app"])))
        {
            payload["current_app"] = true;
        }

        if (category == "picture" && mode.Length != 0 && !panelLightOnly)
        {
            var dimension = new JsonObject { ["pictureMode"] = mode };
            if (input.Length != 0)
            {
                dimension["input"] = input;
                dimension["_3dStatus"] = "2d";
            }

            payload["dimension"] = dimension;
        }

        var route = "ssap.settings";
        var response = await _session.RequestAsync("set_picture_settings", "settings/setSystemSettings", payload, timeout, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return new LgPictureWriteResult { Message = "LG TV did not acknowledge picture settings update", Payload = payload };
        }

        var failure = LgResponses.Failure(response);
        var failed = failure.Failed;
        var message = failure.Message;
        if (failed && panelLightOnly)
        {
            var ladder = await PanelLightFallbackAsync(toApply, input, mode, timeout, cancellationToken).ConfigureAwait(false);
            if (ladder.Accepted)
            {
                failed = false;
                message = string.Empty;
                response = ladder.Response!;
                payload = ladder.Payload!;
                route = ladder.Route;
            }
            else if (ladder.Message.Length != 0)
            {
                message = ladder.Message;
            }
        }

        if (failed && !panelLightOnly && category == "picture" && input.Length != 0 && mode.Length != 0 && ScopeFallbackError().IsMatch(message))
        {
            var scopedCategory = $"picture${input}.{mode}.2d.x";
            JsonObject Full() => new()
            {
                ["category"] = "picture",
                ["dimension"] = new JsonObject { ["input"] = input, ["pictureMode"] = mode, ["_3dStatus"] = "2d" },
                ["settings"] = toApply.DeepClone(),
            };
            JsonObject Scoped() => new() { ["category"] = scopedCategory, ["settings"] = toApply.DeepClone() };
            var fallbacks = new[]
            {
                new LgPictureWriteCandidate("settings/setSystemSettings", false, Full()),
                new LgPictureWriteCandidate("settings/setSystemSettings", false, Scoped()),
                new LgPictureWriteCandidate(SettingsBridgePath, true, Full()),
                new LgPictureWriteCandidate(SettingsBridgePath, true, Scoped()),
            };
            foreach (var fallback in fallbacks)
            {
                var reply = fallback.ViaBridge
                    ? await _session.LunaRequestAsync("set_picture_settings_scoped_fallback", fallback.Path, fallback.Payload, timeout, "luna", cancellationToken).ConfigureAwait(false)
                    : await _session.RequestAsync("set_picture_settings_scoped_fallback", fallback.Path, fallback.Payload, timeout, cancellationToken).ConfigureAwait(false);
                if (reply is not null && !LgResponses.Failure(reply).Failed)
                {
                    failed = false;
                    message = string.Empty;
                    response = reply;
                    payload = fallback.Payload;
                    route = fallback.ViaBridge ? "luna.settings" : "ssap.settings";
                    break;
                }
            }
        }

        if (failed && !panelLightOnly && message.Contains("insufficient permissions", StringComparison.OrdinalIgnoreCase))
        {
            var bridgePayload = payload;
            if (category == "picture" && input.Length != 0 && mode.Length != 0)
            {
                bridgePayload = new JsonObject { ["category"] = $"picture${input}.{mode}.2d.x", ["settings"] = toApply.DeepClone() };
            }

            var reply = await _session.LunaRequestAsync("set_picture_settings_luna", SettingsBridgePath, bridgePayload, timeout, "luna", cancellationToken).ConfigureAwait(false);
            if (reply is not null && !LgResponses.Failure(reply).Failed)
            {
                failed = false;
                route = "luna.settings";
                payload = bridgePayload;
                response = reply;
            }
            else
            {
                return new LgPictureWriteResult
                {
                    PermissionDenied = true,
                    Message = "This LG client key cannot use the normal or bridged picture-settings write path. Pair with PIN once to obtain a fresh key; later connections will reuse it.",
                    Payload = payload,
                    Response = response,
                };
            }
        }

        if (failed)
        {
            if (panelLightOnly)
            {
                return new LgPictureWriteResult
                {
                    ErrorCode = "panel-light-rejected",
                    Message = "LG TV rejected the panel-light control for this picture mode" + (message.Length != 0 ? $" ({message})." : "."),
                    Payload = payload,
                    Response = response,
                    PermissionDenied = LgResponses.IsPermissionDenial(response),
                };
            }

            return new LgPictureWriteResult { Message = message, Payload = payload, Response = response, PermissionDenied = LgResponses.IsPermissionDenial(response) };
        }

        var readback = new JsonObject();
        if (readbackKeys is not null)
        {
            readback = panelLightOnly
                ? await PanelLightReadbackAsync(readbackKeys.ToArray(), toApply, payload, timeout, cancellationToken).ConfigureAwait(false)
                : await GetPictureSettingsAsync(readbackKeys, scope, payload, null, cancellationToken).ConfigureAwait(false);
        }

        if (panelLightOnly && mode.Length != 0 && toApply.FirstOrDefault() is { Key: { } lightKey } && int.TryParse(LgJson.Text(toApply[lightKey]), out var light) && light is >= 0 and <= 100)
        {
            _session.PanelLightToSend = (mode, lightKey, light);
        }

        return new LgPictureWriteResult
        {
            Accepted = true,
            Route = route,
            Payload = payload,
            Unacknowledged = route == "luna.settings" || LgResponses.FailureOrUnacknowledged(response).Failed,
            Readback = readback,
            Response = response,
        };
    }

    /// <summary>
    /// The panel-light fallback routes, in order: the bridge with the full dimension, with the
    /// mode only and with none, then the scoped category over the public route and the bridge.
    /// The route that last worked on this TV goes first. A route that answers is accepted only
    /// when the plain active read then holds the value (polled, as some sets apply the write a
    /// second or more after acknowledging it), or the value cannot be read at all.
    /// </summary>
    private async Task<(bool Accepted, string Route, JsonObject? Payload, LgMessage? Response, string Message)> PanelLightFallbackAsync(JsonObject toApply, string input, string mode, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var routes = new List<(string Label, bool Luna, JsonObject Payload)>();
        if (input.Length != 0 && mode.Length != 0)
        {
            routes.Add(("luna-dimension", true, new JsonObject
            {
                ["category"] = "picture",
                ["dimension"] = new JsonObject { ["input"] = input, ["pictureMode"] = mode, ["_3dStatus"] = "2d" },
                ["settings"] = toApply.DeepClone(),
            }));
        }

        if (mode.Length != 0)
        {
            routes.Add(("luna-mode-dimension", true, new JsonObject
            {
                ["category"] = "picture",
                ["dimension"] = new JsonObject { ["pictureMode"] = mode },
                ["settings"] = toApply.DeepClone(),
            }));
        }

        routes.Add(("luna-picture", true, new JsonObject { ["category"] = "picture", ["settings"] = toApply.DeepClone() }));
        if (input.Length != 0 && mode.Length != 0)
        {
            var scoped = $"picture${input}.{mode}.2d.x";
            routes.Add(("ssap-scoped", false, new JsonObject { ["category"] = scoped, ["settings"] = toApply.DeepClone() }));
            routes.Add(("luna-scoped", true, new JsonObject { ["category"] = scoped, ["settings"] = toApply.DeepClone() }));
        }

        var preferred = _session.PanelLightRoute;
        if (preferred.Length != 0 && routes.Any(r => r.Label == preferred))
        {
            routes = routes.Where(r => r.Label == preferred).Concat(routes.Where(r => r.Label != preferred)).ToList();
        }

        var keys = toApply.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
        var message = string.Empty;
        foreach (var (label, luna, payload) in routes)
        {
            var reply = luna
                ? await _session.LunaRequestAsync("set_picture_settings_panel_light_fallback", SettingsBridgePath, payload, timeout, "luna", cancellationToken).ConfigureAwait(false)
                : await _session.RequestAsync("set_picture_settings_scoped", "settings/setSystemSettings", payload, timeout, cancellationToken).ConfigureAwait(false);
            if (reply is null || LgResponses.Failure(reply).Failed)
            {
                continue;
            }

            var now = new JsonObject();
            var noEffect = new List<string>();
            for (var poll = 0; poll < PanelLightRoutePolls; poll++)
            {
                if (poll != 0 && PanelLightPollInterval > TimeSpan.Zero)
                {
                    await Task.Delay(PanelLightPollInterval, cancellationToken).ConfigureAwait(false);
                }

                var read = await _session.RequestAsync("get_panel_light_after_fallback_" + poll.ToString(CultureInfo.InvariantCulture), "settings/getSystemSettings",
                    new JsonObject { ["category"] = "picture", ["keys"] = KeyArray(keys) }, timeout, cancellationToken).ConfigureAwait(false);
                now = read?.Payload?["settings"] as JsonObject ?? new JsonObject();
                noEffect = keys.Where(k => PlainNumeric(now[k]) is { } seen && PlainNumeric(toApply[k]) is { } wanted && Math.Abs(seen - wanted) > 0.01).ToList();
                if (noEffect.Count == 0)
                {
                    break;
                }
            }

            if (noEffect.Count != 0)
            {
                message = "LG TV accepted the panel-light write but the active setting stayed at " + string.Join(", ", noEffect.Select(k => $"{k}={LgJson.Text(now[k])}"));
                continue;
            }

            _session.PanelLightRoute = label;
            return (true, luna ? "luna.settings" : "ssap.settings", payload, reply, string.Empty);
        }

        return (false, string.Empty, null, null, message);
    }

    /// <summary>
    /// Reads a panel-light write back, key by key, in the write's scope and in the plain active
    /// scope (on some sets a read in the write's dimension keeps the old value after the TV has
    /// applied the write), retrying until every written value is seen.
    /// </summary>
    private async Task<JsonObject> PanelLightReadbackAsync(string[] keys, JsonObject toApply, JsonObject writePayload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var payloads = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(JsonObject source)
        {
            var category = LgJson.TextIfSet(source, "category");
            var dimension = source["dimension"] as JsonObject;
            if (category.Length == 0 || !seen.Add(category + "|" + (dimension is null ? string.Empty : LgJson.Canonical(dimension))))
            {
                return;
            }

            var entry = new JsonObject { ["category"] = category };
            if (dimension is not null)
            {
                entry["dimension"] = dimension.DeepClone();
            }

            payloads.Add(entry);
        }

        Add(writePayload);
        Add(new JsonObject { ["category"] = "picture" });
        bool Holds(JsonObject after, string key) => after.ContainsKey(key)
            && (!toApply.ContainsKey(key) || Math.Abs((PlainNumeric(after[key]) ?? 0) - (PlainNumeric(toApply[key]) ?? 0)) <= 0.1);

        var settings = new JsonObject();
        var attempts = Math.Max(1, PanelLightReadbackAttempts);
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            settings = new JsonObject();
            foreach (var basePayload in payloads)
            {
                foreach (var key in keys)
                {
                    if (Holds(settings, key))
                    {
                        continue;
                    }

                    var single = LgJson.CloneObject(basePayload);
                    single["keys"] = new JsonArray(JsonValue.Create(key));
                    var reply = await _session.RequestAsync("get_picture_panel_light_after_" + UnsafeIdCharacter().Replace(key, "_") + "_" + attempt.ToString(CultureInfo.InvariantCulture),
                        "settings/getSystemSettings", single, timeout, cancellationToken).ConfigureAwait(false);
                    if (!LgResponses.Failure(reply).Failed && reply?.Payload?["settings"] is JsonObject values && values.ContainsKey(key))
                    {
                        settings[key] = values[key]?.DeepClone();
                    }
                }
            }

            if (settings.Count != 0 && toApply.All(p => Holds(settings, p.Key)))
            {
                break;
            }

            if (attempt < attempts - 1 && PanelLightPollInterval > TimeSpan.Zero)
            {
                await Task.Delay(PanelLightPollInterval, cancellationToken).ConfigureAwait(false);
            }
        }

        return settings;
    }

    /// <summary>Keys a TV that takes white balance only as a 1D upload is never asked for over the settings service.</summary>
    public static bool DdcOnlyUnreadable(string key)
        => key is "pictureMode" or "colorTemperature" || key.StartsWith("whiteBalance", StringComparison.Ordinal) || key == "adjustingLuminance";

    private static double? PlainNumeric(JsonNode? node)
    {
        if (node is not JsonValue)
        {
            return null;
        }

        var text = LgJson.Text(node);
        return PlainNumber().IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>Raises the volume one step.</summary>
    public Task<bool> VolumeUpAsync(CancellationToken cancellationToken = default) => SimpleAsync("volume_up", "audio/volumeUp", null, cancellationToken);

    /// <summary>Lowers the volume one step.</summary>
    public Task<bool> VolumeDownAsync(CancellationToken cancellationToken = default) => SimpleAsync("volume_down", "audio/volumeDown", null, cancellationToken);

    /// <summary>Toggles mute. Returns the mute state that was requested, or null when the TV rejected the request.</summary>
    public async Task<bool?> ToggleMuteAsync(CancellationToken cancellationToken = default)
    {
        var status = await _session.RequestAsync("audio_status", "audio/getStatus", null, _session.Timeout(2), cancellationToken).ConfigureAwait(false);
        var payload = status?.Payload;
        var muted = payload?["mute"] ?? payload?["muted"];
        var next = muted is null || !LgJson.IsTruthy(muted);
        return await SimpleAsync("audio_mute", "audio/setMute", new JsonObject { ["mute"] = next }, cancellationToken).ConfigureAwait(false) ? next : null;
    }

    /// <summary>Presses Enter on the TV's on-screen keyboard or dialog.</summary>
    public Task<bool> SendEnterKeyAsync(CancellationToken cancellationToken = default) => SimpleAsync("send_enter", "com.webos.service.ime/sendEnterKey", null, cancellationToken);

    /// <summary>
    /// Turns the OLED static-brightness limiters on or off (they dim a
    /// pattern that stays on screen and corrupt long measurements). Only
    /// reviewed platforms are sent anything. The TV offers no readback, so a
    /// dispatched request is the only evidence available.
    /// </summary>
    /// <exception cref="LgException">The capability database does not list this control for the TV; nothing was sent.</exception>
    public async Task<IReadOnlyList<LgPanelProtectionResult>> SetPanelProtectionAsync(bool enable, CancellationToken cancellationToken = default)
    {
        var profile = _session.Capabilities;
        if (profile.PanelProtectionSupport() != LgSupport.Supported)
        {
            throw new LgException("Panel protection (TPC/GSR) control is not reviewed for this LG TV. Nothing was sent.") { ErrorCode = "panel-protection-unsupported" };
        }

        var results = new List<LgPanelProtectionResult>();
        if (profile.OperationContract("panel_protection")["controls"] is JsonObject controls)
        {
            foreach (var name in controls.Select(p => p.Key).Order(StringComparer.Ordinal))
            {
                if (controls[name] is not JsonObject control || LgJson.TextIfSet(control, "luna_uri").Length == 0)
                {
                    continue;
                }

                var uri = LgJson.Text(control, "luna_uri");
                var key = LgJson.TextIfSet(control, "payload_key") is { Length: > 0 } k ? k : "enable";
                var response = await _session.LunaRequestAsync("panel_protection_" + name, StripScheme(uri), new JsonObject { [key] = enable }, _session.Timeout(2), "luna", cancellationToken).ConfigureAwait(false);
                var failure = LgResponses.FailureOrMissing(response);
                results.Add(new LgPanelProtectionResult(name, uri, !failure.Failed, failure.Failed ? failure.Message : string.Empty));
            }
        }

        return results;
    }

    internal async Task<string> CurrentPictureModeAsync(string id, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var response = await _session.RequestAsync(id, "settings/getSystemSettings", new JsonObject { ["category"] = "picture", ["keys"] = new JsonArray("pictureMode") }, timeout, cancellationToken).ConfigureAwait(false);
        return response?.Payload?["settings"] is JsonObject settings ? LgJson.TextIfSet(settings, "pictureMode") : string.Empty;
    }

    internal static string NormalizeTvInput(string? tvInput)
    {
        var input = (tvInput ?? string.Empty).ToLowerInvariant();
        return TvInputKey().IsMatch(input) ? input : string.Empty;
    }

    internal static string NormalizeCategory(string? category)
        => string.IsNullOrEmpty(category) || !CategoryToken().IsMatch(category) ? "picture" : category;

    private static string StripScheme(string uri)
    {
        var index = uri.IndexOf("://", StringComparison.Ordinal);
        return index < 0 ? uri : uri[(index + 3)..];
    }

    private static JsonArray KeyArray(IEnumerable<string> keys) => new(keys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray());

    private static bool SameMode(string left, string right) => string.Equals(left.ToLowerInvariant(), right.ToLowerInvariant(), StringComparison.Ordinal);

    private static JsonObject? PayloadOrNull(LgMessage? response)
        => response is not null && response.Type != "error" && !response.IsClose && response.Payload is not null ? LgJson.CloneObject(response.Payload) : null;

    private static string FirstSet(JsonObject payload, params string[] names)
    {
        foreach (var name in names)
        {
            var value = LgJson.TextIfSet(payload, name);
            if (value.Length != 0)
            {
                return value;
            }
        }

        return string.Empty;
    }

    private async Task<bool> SimpleAsync(string id, string uri, JsonObject? payload, CancellationToken cancellationToken)
        => LgResponses.IsOk(await _session.RequestAsync(id, uri, payload, _session.Timeout(2), cancellationToken).ConfigureAwait(false));

    private async Task<IReadOnlyList<LgExternalInput>> GetExternalInputsAsync(string id, CancellationToken cancellationToken)
    {
        var response = await _session.RequestAsync(id, "tv/getExternalInputList", null, _session.Timeout(2), cancellationToken).ConfigureAwait(false);
        var list = new List<LgExternalInput>();
        if (response?.Payload?["devices"] is JsonArray devices)
        {
            foreach (var node in devices)
            {
                if (node is not JsonObject device)
                {
                    continue;
                }

                var connected = device["connected"];
                var connectedText = connected is null ? string.Empty : LgJson.Text(connected);
                list.Add(new LgExternalInput(
                    FirstSet(device, "id", "inputId"),
                    FirstSet(device, "label", "name"),
                    LgJson.TextIfSet(device, "appId"),
                    connectedText == "1" || connectedText.Equals("true", StringComparison.OrdinalIgnoreCase)));
            }
        }

        return list;
    }

    private static LgPictureModeSelection Explain(LgPictureModeSelection select)
    {
        var requested = select.Requested;
        if (select.BlockedReason == "legacy-dv-input-scope-unavailable")
        {
            return select with
            {
                ErrorCode = "picture-mode-route-unproven",
                Message = "Dolby Vision picture-mode switching on 2022 and earlier LG TVs requires the active HDMI input scope, but no input was available. No picture-mode write was sent. Select the mode with the TV remote, then refresh.",
            };
        }

        var was = select.Before.Length != 0 ? $" (it was on '{select.Before}' before the request)" : string.Empty;
        var where = select.After.Length != 0 ? $" (TV still reports '{select.After}')" : was;
        if (select.Polls > 0 && select.Readbacks == 0)
        {
            return select with
            {
                ErrorCode = "picture-mode-readback-lost",
                Message = $"LG TV stopped answering the picture-mode readback after the change to '{requested}' was sent{was}. Check the TV connection, then refresh to see which mode it is on.",
            };
        }

        var unmatched = select.Attempts.Where(a => NoMatchedItem().IsMatch(a.Error)).ToArray();
        if (select.Attempts.Count != 0 && unmatched.Length == select.Attempts.Count)
        {
            return select with
            {
                ErrorCode = "picture-mode-not-applied",
                Message = $"LG TV rejected picture mode '{requested}'{where}: {unmatched[0].Error}. Either the TV is not showing the matching SDR/HDR/Dolby Vision signal on the active input, or this set will not switch to that mode over the network -- use the TV remote to select it, then refresh.",
            };
        }

        var parts = select.Attempts.Select(a =>
        {
            var route = a.Route.StartsWith("luna", StringComparison.Ordinal) ? "alert-bridge fallback" : "settings route";
            return a.Failed ? $"{route}: {(a.Error.Length != 0 ? a.Error : "failed")}" : $"{route} accepted the change but the mode did not take";
        }).ToArray();
        return select with
        {
            ErrorCode = "picture-mode-not-applied",
            Message = $"LG TV did not switch to picture mode '{requested}'{where}{(parts.Length != 0 ? "; " + string.Join("; ", parts) : string.Empty)}. Check the TV is showing the matching SDR/HDR/Dolby Vision signal on the active input.",
        };
    }
}
