using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Calibration;

/// <summary>How one calibration operation treats the TV's calibration mode.</summary>
public sealed record LgCalibrationStepOptions
{
    /// <summary>
    /// True when the caller already holds calibration mode, so the operation
    /// must not send CAL_START. Null (the default) uses
    /// <see cref="LgCalibrationSession.IsActive"/>.
    /// </summary>
    public bool? CalibrationModeActive { get; init; }

    /// <summary>True to stay in calibration mode afterwards (no CAL_END), for a caller that has more to write.</summary>
    public bool KeepCalibrationMode { get; init; }
}

/// <summary>The outcome of a calibration operation.</summary>
public record LgCalibrationResult
{
    /// <summary>True when the operation completed and the TV confirmed it.</summary>
    public bool Ok { get; init; }

    /// <summary>
    /// A stable code for failures: "calibration-capability-unavailable",
    /// "lg-calibration-start-rejected", "lg-calibration-start-unconfirmed",
    /// "lg-calibration-end-unconfirmed", "lg-calibration-permission-denied",
    /// "3d-lut-upload-not-verified", or empty.
    /// </summary>
    public string ErrorCode { get; init; } = string.Empty;

    /// <summary>A message for the operator.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The data command the operation was about, or empty.</summary>
    public string Command { get; init; } = string.Empty;

    /// <summary>The internal picture-mode name the operation addressed.</summary>
    public string CalibrationMode { get; init; } = string.Empty;

    /// <summary>The reply to CAL_START, or a "skipped" placeholder.</summary>
    public LgMessage? StartResponse { get; init; }

    /// <summary>The reply to the data command.</summary>
    public LgMessage? UploadResponse { get; init; }

    /// <summary>The reply to CAL_END, or a "skipped" placeholder.</summary>
    public LgMessage? EndResponse { get; init; }

    /// <summary>True when a known Dolby Vision driver rejection of CAL_START was tolerated.</summary>
    public bool StartTolerated { get; init; }

    /// <summary>True when a known Dolby Vision driver rejection of CAL_END was tolerated.</summary>
    public bool EndTolerated { get; init; }

    /// <summary>True when the TV accepted the data write, whatever happened afterwards.</summary>
    public bool WriteAccepted { get; init; }

    /// <summary>True when the TV is believed to still be in calibration mode after the operation.</summary>
    public bool CalibrationModeHeld { get; init; }

    /// <summary>
    /// True when the TV accepted a write but did not confirm CAL_END. Do not
    /// send another CAL_END from a different connection; restart the TV
    /// before calibrating again.
    /// </summary>
    public bool RecoveryRequired { get; init; }

    /// <summary>True when a projector refused optional data and keeps its own; the rest of the session is complete.</summary>
    public bool Skipped { get; init; }

    /// <summary>How many times CAL_START was sent.</summary>
    public int StartAttempts { get; init; }

    /// <summary>Set when the TV refused the calibration channel for lack of permission.</summary>
    public LgCalibrationPermissionDenial? PermissionDenial { get; init; }
}

/// <summary>One 3D LUT command pair that was tried.</summary>
public sealed record LgLut3dAttempt
{
    /// <summary>The write command.</summary>
    public string UploadCommand { get; init; } = string.Empty;

    /// <summary>The read command.</summary>
    public string GetCommand { get; init; } = string.Empty;

    /// <summary>True when the write was accepted and verified (or verification is known to be unavailable on this TV).</summary>
    public bool Ok { get; init; }

    /// <summary>"exact-readback", "write-accepted-readback-unavailable", or empty.</summary>
    public string VerifyContract { get; init; } = string.Empty;

    /// <summary>Why the readback was unavailable, or empty.</summary>
    public string ReadbackUnavailableReason { get; init; } = string.Empty;

    /// <summary>What happened.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The reply to the write.</summary>
    public LgMessage? UploadResponse { get; init; }

    /// <summary>The reply to the read.</summary>
    public LgMessage? ReadResponse { get; init; }
}

/// <summary>The outcome of a 3D LUT upload.</summary>
public sealed record LgLut3dUploadResult : LgCalibrationResult
{
    /// <summary>True when the LUT was read back identical, or the write was accepted on a TV known not to offer readback.</summary>
    public bool Verified { get; init; }

    /// <summary>"exact-readback" or "write-accepted-readback-unavailable" when verified.</summary>
    public string VerifyContract { get; init; } = string.Empty;

    /// <summary>True when the TV offers no readback and the accepted write is the only evidence.</summary>
    public bool ReadbackUnavailable { get; init; }

    /// <summary>The command pair that worked, or null.</summary>
    public LgLut3dCommandPair? Selected { get; init; }

    /// <summary>Every command pair tried in the last pass.</summary>
    public IReadOnlyList<LgLut3dAttempt> Attempts { get; init; } = Array.Empty<LgLut3dAttempt>();

    /// <summary>How many whole passes were made.</summary>
    public int Passes { get; init; } = 1;

    /// <summary>True when every permitted pass failed in a way that was worth retrying.</summary>
    public bool RetryExhausted { get; init; }
}

/// <summary>The outcome of reading the 1D LUT.</summary>
public sealed record LgLut1dReadResult : LgCalibrationResult
{
    /// <summary>The LUT (three channels of 1024 values), or null.</summary>
    public ushort[]? Lut { get; init; }

    /// <summary>Why no LUT was returned, or empty.</summary>
    public string UnavailableReason { get; init; } = string.Empty;
}

/// <summary>
/// Drives the TV's calibration channel for one picture mode: entering and
/// leaving calibration mode and writing LUTs, matrices, tone-map parameters
/// and the Dolby Vision configuration.
/// </summary>
/// <remarks>
/// <para>
/// A calibration write only takes effect between CAL_START and CAL_END on
/// the same connection. Each upload method can run as a self-contained
/// start/write/end sequence, or inside a session the caller holds (see
/// <see cref="LgCalibrationStepOptions"/>).
/// </para>
/// <para>
/// The TV's internal pattern generator plugs in here: when
/// <see cref="InternalPatternGenerator"/> is set, callers that measure
/// between writes can ask it for patches while this object holds
/// calibration mode on the same connection. See
/// <see cref="ILgInternalPatternGenerator"/>.
/// </para>
/// </remarks>
public sealed partial class LgCalibrationSession
{
    private readonly LgSession _session;

    /// <summary>Creates a calibration session for an internal picture-mode name.</summary>
    /// <param name="session">An open, registered session.</param>
    /// <param name="calibrationMode">The internal name (see <see cref="LgPictureModes.CalibrationMode"/>), for example "hdr_cinema".</param>
    /// <param name="signalMode">"sdr", "hdr10", "hlg" or "dv"; when empty it is inferred from the name.</param>
    /// <param name="activePictureMode">The settings value the name was derived from, for messages.</param>
    public LgCalibrationSession(LgSession session, string calibrationMode, string? signalMode = null, string? activePictureMode = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrEmpty(calibrationMode);
        _session = session;
        CalibrationMode = calibrationMode;
        ActivePictureMode = activePictureMode ?? string.Empty;
        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        SignalMode = signal is "sdr" or "hdr10" or "hlg" or "dv"
            ? signal
            : calibrationMode.StartsWith("dolby_hdr_", StringComparison.Ordinal) ? "dv" : calibrationMode.StartsWith("hdr_", StringComparison.Ordinal) ? "hdr10" : "sdr";
    }

    /// <summary>The session in use.</summary>
    public LgSession Session => _session;

    /// <summary>The internal picture-mode name.</summary>
    public string CalibrationMode { get; }

    /// <summary>The picture-mode name as sent on the wire.</summary>
    public string WirePictureMode => LgCalibrationModeNames.WirePictureMode(CalibrationMode);

    /// <summary>The settings value the calibration mode was derived from, or empty.</summary>
    public string ActivePictureMode { get; }

    /// <summary>The signal type: "sdr", "hdr10", "hlg" or "dv".</summary>
    public string SignalMode { get; }

    /// <summary>True between a confirmed CAL_START and CAL_END sent through this object.</summary>
    public bool IsActive { get; private set; }

    /// <summary>
    /// UNVERIFIED seam: an optional driver for the TV's internal pattern
    /// generator. Nothing in this class calls it; it is carried here so a
    /// measurement loop can reach it alongside the calibration session.
    /// </summary>
    public ILgInternalPatternGenerator? InternalPatternGenerator { get; set; }

    /// <summary>The pause between CAL_START attempts after a transient Dolby Vision driver rejection.</summary>
    public TimeSpan StartRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The pause between a 3D LUT write and its readback.</summary>
    public TimeSpan Lut3dSettleDelay { get; set; } = TimeSpan.FromMilliseconds(350);

    /// <summary>The base pause between whole 3D LUT upload passes; it doubles each pass.</summary>
    public TimeSpan Lut3dRetryDelay { get; set; } = TimeSpan.FromMilliseconds(750);

    /// <summary>The most 3D LUT upload passes that are made.</summary>
    public int Lut3dMaximumPasses { get; set; } = 4;

    [GeneratedRegex(@"^dolby_(?!hdr_)")]
    private static partial Regex ShortDolbyPrefix();

    [GeneratedRegex(@"(?:payload must be|requires an exported payload|not mapped for picture mode|connect\s*/\s*pair .* before|PIN pairing|insufficient permissions)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotRetryable();

    /// <summary>
    /// Creates a calibration session for a picture mode, reading the active
    /// mode from the TV when none is given.
    /// </summary>
    /// <param name="session">An open, registered session.</param>
    /// <param name="pictureMode">A settings value or selection token, or null or empty to use the TV's active mode.</param>
    /// <param name="signalMode">The signal type being shown, or null to infer it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="LgException">The picture mode is not a calibration target on this TV.</exception>
    public static async Task<LgCalibrationSession> ForPictureModeAsync(LgSession session, string? pictureMode = null, string? signalMode = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var active = pictureMode ?? string.Empty;
        if (active.Length == 0)
        {
            active = await new LgTvClient(session).GetCurrentPictureModeAsync(cancellationToken).ConfigureAwait(false);
        }

        var mode = LgPictureModes.CalibrationMode(active, session.Capabilities, signalMode);
        if (mode.Length == 0)
        {
            throw new LgException(active.Length == 0
                ? "The TV did not report its picture mode. Check that it is on and connected, then try again."
                : $"LG calibration mode is not mapped for picture mode '{active}'. Switch to Cinema, Expert, Filmmaker, or Game.") { ErrorCode = "lg-calibration-mode-unmapped" };
        }

        return new LgCalibrationSession(session, mode, signalMode, active);
    }

    /// <summary>
    /// Sends one calibration write and returns the TV's reply (null when
    /// none arrived). This is the primitive the other methods are built on.
    /// </summary>
    /// <param name="id">A label for the request.</param>
    /// <param name="command">The command name (see <see cref="LgCalibrationCommands"/>).</param>
    /// <param name="data">The data block, or null.</param>
    /// <param name="dataOpt">The option value when the data block has none; defaults to 1.</param>
    /// <param name="timeout">How long to wait for the reply.</param>
    /// <param name="includePictureMode">False to omit the picture mode from the request.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public async Task<LgMessage?> SendAsync(string id, string command, LgCalibrationData? data, int? dataOpt, TimeSpan timeout, bool includePictureMode = true, CancellationToken cancellationToken = default)
    {
        var payload = LgCalibrationPayloads.Write(command, _session.Capabilities.LutRange.ToTv(command, data), dataOpt, includePictureMode ? CalibrationMode : null);
        if (command == LgCalibrationCommands.Lut1d)
        {
            _session.NoteLut1dUpload();
        }
        else if (command == LgCalibrationCommands.Start)
        {
            await new LgTvClient(_session).NoteGamutBeforeCalibrationAsync(CalibrationMode, cancellationToken).ConfigureAwait(false);
        }

        var response = await _session.RequestAsync(id, LgCalibrationPayloads.WriteUri, payload, timeout, cancellationToken).ConfigureAwait(false);
        await _session.NoteCalibrationReplyAsync(response, command, timeout, cancellationToken).ConfigureAwait(false);
        return response;
    }

    /// <summary>Sends one calibration read and returns the TV's reply (null when none arrived).</summary>
    public async Task<LgMessage?> GetAsync(string id, string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var response = await _session.RequestAsync(id, LgCalibrationPayloads.ReadUri, LgCalibrationPayloads.Read(command), timeout, cancellationToken).ConfigureAwait(false);
        await _session.NoteCalibrationReplyAsync(response, command, timeout, cancellationToken).ConfigureAwait(false);
        _session.Capabilities.LutRange.FromTv(command, response?.Payload);
        return response;
    }

    /// <summary>
    /// Enters calibration mode. A known transient driver rejection on Dolby
    /// Vision modes is retried up to three times, but only while the TV
    /// still reports the same picture mode (when it can report one).
    /// </summary>
    public Task<LgCalibrationResult> StartAsync(CancellationToken cancellationToken = default) => StartAsync(null, cancellationToken);

    /// <summary>The CAL_START payload a 1D DPG session opens with: zero for SDR, the HDR block otherwise.</summary>
    public LgCalibrationData UploadSessionBlock => SignalMode == "sdr" ? LgCalibrationData.ZeroSessionBlock() : LgCalibrationData.HdrSessionBlock();

    /// <summary>
    /// Turns the TV's de-gamma (2.2) and re-gamma (0.45) stages off inside an open session, as the
    /// first upload of a run does, so every 1D DPG move works on the same transfer. Rejections are
    /// tolerated; returns false when either write was refused.
    /// </summary>
    public async Task<bool> DisableGammaStagesAsync(CancellationToken cancellationToken = default)
    {
        var t4 = _session.Timeout(4);
        var degamma = await SendAsync("1d_dpg_upload_disable_degamma", LgCalibrationCommands.DeGammaEnable, LgCalibrationData.UInt16([0.0]), 1, t4, true, cancellationToken).ConfigureAwait(false);
        var regamma = await SendAsync("1d_dpg_upload_disable_regamma", LgCalibrationCommands.ReGammaEnable, LgCalibrationData.UInt16([0.0]), 1, t4, true, cancellationToken).ConfigureAwait(false);
        return !LgResponses.FailureOrMissing(degamma).Failed && !LgResponses.FailureOrMissing(regamma).Failed;
    }

    /// <summary>Enters calibration mode, sending <paramref name="block"/> with CAL_START when given.</summary>
    public async Task<LgCalibrationResult> StartAsync(LgCalibrationData? block, CancellationToken cancellationToken = default)
    {
        var guard = Guard("session");
        if (guard is not null)
        {
            return guard;
        }

        var timeout = _session.Timeout(4);
        var retryMode = ShortDolbyPrefix().Replace(CalibrationMode, "dolby_hdr_");
        var readForbidden = _session.Generation.PictureModeReadForbidden;
        LgMessage? response = null;
        var observed = string.Empty;
        var attempt = 0;
        while (++attempt <= 3)
        {
            response = await SendAsync("calibration_mode_start_" + attempt.ToString(CultureInfo.InvariantCulture), LgCalibrationCommands.Start, block, 1, timeout, true, cancellationToken).ConfigureAwait(false);
            if (LgResponses.IsCalibrationStartConfirmed(response) || attempt == 3)
            {
                break;
            }

            var failure = LgResponses.Failure(response);
            if (!failure.Failed || !LgResponses.IsTolerableDolbyVisionSessionRejection(response, failure.Message, retryMode))
            {
                break;
            }

            if (!readForbidden)
            {
                observed = await new LgTvClient(_session).CurrentPictureModeAsync("calibration_retry_picture_mode_" + attempt.ToString(CultureInfo.InvariantCulture), timeout, cancellationToken).ConfigureAwait(false);
                if (observed.Length == 0 || LgCalibrationModeNames.WirePictureMode(LgPictureModes.CalibrationMode(observed)) != WirePictureMode)
                {
                    break;
                }
            }

            if (StartRetryDelay > TimeSpan.Zero)
            {
                await Task.Delay(StartRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        attempt = Math.Min(attempt, 3);
        var result = new LgCalibrationResult { CalibrationMode = CalibrationMode, Command = LgCalibrationCommands.Start, StartResponse = response, StartAttempts = attempt };
        var startFailure = LgResponses.Failure(response);
        if (startFailure.Failed && (LgResponses.IsPermissionDenial(response) || startFailure.Message.Contains("insufficient permissions", StringComparison.OrdinalIgnoreCase)))
        {
            return PermissionDenied(result);
        }

        if (!LgResponses.IsCalibrationStartConfirmed(response))
        {
            var detail = startFailure.Message.Length != 0 ? startFailure.Message : "LG TV did not acknowledge CAL_START";
            return result with
            {
                ErrorCode = "lg-calibration-start-rejected",
                Message = $"Unable to enter LG calibration mode for '{ActivePictureMode}' ({WirePictureMode}, {attempt} attempt(s)): {detail}. No calibration data was sent by this request.",
            };
        }

        IsActive = true;
        await SendNotedPanelLightAsync(timeout, cancellationToken).ConfigureAwait(false);
        return result with
        {
            Ok = true,
            CalibrationModeHeld = true,
            Message = "LG calibration mode enabled." + (attempt > 1 ? $" Accepted on attempt {attempt} after a transient driver rejection." : string.Empty),
        };
    }

    private async Task SendNotedPanelLightAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_session.PanelLightToSend is not { } note
            || LgCalibrationModeNames.WirePictureMode(LgPictureModes.CalibrationMode(note.PictureMode)) != WirePictureMode)
        {
            return;
        }

        _session.PanelLightToSend = null;
        // The remote may have changed it since. A TV that cannot report it gets the noted value.
        var now = await _session.RequestAsync("get_noted_panel_light", "settings/getSystemSettings", new JsonObject { ["category"] = "picture", ["keys"] = new JsonArray(note.Key) }, timeout, cancellationToken).ConfigureAwait(false);
        var reported = LgJson.TextIfSet(now?.Payload?["settings"] as JsonObject, note.Key);
        if (reported.Length != 0 && reported != note.Value.ToString(CultureInfo.InvariantCulture))
        {
            return;
        }

        // Best effort: a TV that refuses it keeps the value of the resolution on screen.
        await SetMenuValueAsync(LgCalibrationCommands.BacklightUi, note.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Leaves calibration mode. When the TV does not confirm, the result
    /// asks for recovery: the state of the session on the TV is unknown.
    /// </summary>
    public async Task<LgCalibrationResult> EndAsync(CancellationToken cancellationToken = default)
    {
        var response = await SendAsync("calibration_mode_end", LgCalibrationCommands.End, null, 1, _session.Timeout(4), true, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(response);
        var tolerated = failure.Failed && LgResponses.IsTolerableDolbyVisionSessionRejection(response, failure.Message, CalibrationMode);
        var result = new LgCalibrationResult { CalibrationMode = CalibrationMode, Command = LgCalibrationCommands.End, EndResponse = response, EndTolerated = tolerated };
        if (!LgResponses.IsCalibrationEndConfirmed(response, failure.Failed, tolerated))
        {
            return EndUnconfirmed(result, failure.Message.Length != 0 ? failure.Message : "LG TV did not confirm calibration mode end.");
        }

        IsActive = false;
        return result with { Ok = true, Message = tolerated ? "LG Dolby Vision CAL_END driver rejection tolerated." : "LG calibration mode disabled." };
    }

    /// <summary>
    /// Writes a Dolby Vision tone curve in a calibration session of its own. A TV that refuses calibration mode
    /// still accepts the curve and then ignores it, so the start is checked first. The TV can also miss the reply
    /// that ends calibration mode, and a 2026 C6 never gives a usable one: <paramref name="leftCalibration"/> can then
    /// tell from the picture. Without that proof the whole write, with its own start and end, is sent once more on a
    /// new connection.
    /// </summary>
    /// <param name="lut">The curve, three channels of 1024 values.</param>
    /// <param name="retryWait">The pause before the curve is sent again.</param>
    /// <param name="leftCalibration">Measures whether the TV left calibration mode, or null when that cannot be told.</param>
    /// <param name="log">Takes what the TV answered when the end is not confirmed.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public async Task<LgCalibrationResult> CommitDolbyVisionCurveAsync(IReadOnlyList<double> lut, TimeSpan retryWait,
        Func<CancellationToken, Task<bool>>? leftCalibration = null, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var start = await StartAsync(UploadSessionBlock, cancellationToken).ConfigureAwait(false);
            if (!start.Ok) return start;
            await DisableGammaStagesAsync(cancellationToken).ConfigureAwait(false);
            var upload = await Upload1dLutAsync(lut, new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true }, cancellationToken).ConfigureAwait(false);
            var asked = System.Diagnostics.Stopwatch.GetTimestamp();
            var end = await EndAsync(CancellationToken.None).ConfigureAwait(false);
            var waited = System.Diagnostics.Stopwatch.GetElapsedTime(asked);
            if (!upload.Ok) return upload;
            if (end.ErrorCode != "lg-calibration-end-unconfirmed") return end;
            log?.Invoke(FormattableString.Invariant($"DV curve: end of calibration mode not confirmed after {waited.TotalMilliseconds:0} ms, reply={DescribeReply(end.EndResponse)}"));
            // A start the TV refused means it ignored the curve, whatever the screen shows.
            if (!start.StartTolerated && leftCalibration is not null && await leftCalibration(cancellationToken).ConfigureAwait(false))
            {
                IsActive = false;
                return end with
                {
                    Ok = true,
                    ErrorCode = string.Empty,
                    CalibrationModeHeld = false,
                    RecoveryRequired = false,
                    Message = "A meter reading confirmed that the TV left calibration mode.",
                };
            }

            if (attempt == 2) return end;
            await _session.DropConnectionAsync().ConfigureAwait(false);
            await Task.Delay(retryWait, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string DescribeReply(LgMessage? reply)
    {
        if (reply is null) return "none";
        if (reply.IsClose) return "none, the connection closed";
        return $"{reply.Type} {reply.Payload?.ToJsonString() ?? "without a payload"}";
    }

    /// <summary>
    /// Leaves calibration mode for a picture mode without first requiring the mode to be a
    /// calibration target. CAL_END is always sent: with the picture mode when it maps to a
    /// calibration name, and without one when it is empty or does not map, so ending a session
    /// can never be blocked by an unmapped mode. The TV is not asked for its mode.
    /// </summary>
    /// <param name="session">An open, registered session.</param>
    /// <param name="pictureMode">The picture mode calibration mode was entered for, or empty.</param>
    /// <param name="signalMode">The signal type, or null.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public static async Task<LgCalibrationResult> EndForPictureModeAsync(LgSession session, string? pictureMode, string? signalMode = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var mode = string.IsNullOrEmpty(pictureMode) ? string.Empty : LgPictureModes.CalibrationMode(pictureMode, session.Capabilities, signalMode);
        if (mode.Length != 0)
        {
            return await new LgCalibrationSession(session, mode, signalMode, pictureMode).EndAsync(cancellationToken).ConfigureAwait(false);
        }

        var timeout = session.Timeout(4);
        var response = await session.RequestAsync("calibration_mode_end", LgCalibrationPayloads.WriteUri, LgCalibrationPayloads.Write(LgCalibrationCommands.End, null, 1, null), timeout, cancellationToken).ConfigureAwait(false);
        await session.NoteCalibrationReplyAsync(response, LgCalibrationCommands.End, timeout, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(response);
        var result = new LgCalibrationResult { Command = LgCalibrationCommands.End, EndResponse = response };
        if (!LgResponses.IsCalibrationEndConfirmed(response, failure.Failed, false))
        {
            return EndUnconfirmed(result, failure.Message.Length != 0 ? failure.Message : "LG TV did not confirm calibration mode end.");
        }

        return result with { Ok = true, Message = "LG calibration mode disabled." };
    }

    /// <summary>
    /// Uploads a 1D LUT (three channels of 1024 values; values are clamped
    /// to 0..65535). For SDR the BT.709 identity matrix is written first so
    /// a matrix left behind by an HDR calibration cannot colour the result.
    /// </summary>
    public async Task<LgCalibrationResult> Upload1dLutAsync(IReadOnlyList<double> lut, LgCalibrationStepOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lut);
        if (lut.Count != LgLuts.Lut1dValueCount)
        {
            return Fail(LgCalibrationCommands.Lut1d, "1D DPG upload requires a 3072-value 3-channel x 1024-point uint16 array.");
        }

        var guard = Guard("one_d_lut");
        if (guard is not null)
        {
            return guard;
        }

        options ??= new LgCalibrationStepOptions();
        var active = options.CalibrationModeActive ?? IsActive;
        var clamped = LgLuts.Clamp1d(lut);
        var block = SignalMode == "sdr" ? LgCalibrationData.ZeroSessionBlock() : LgCalibrationData.HdrSessionBlock();
        var t4 = _session.Timeout(4);

        var begin = await BeginAsync("1d_dpg_upload", block, active, SignalMode == "dv", "LG TV did not confirm calibration mode start for 1D DPG upload.", LgCalibrationCommands.Lut1d, cancellationToken).ConfigureAwait(false);
        if (begin.Failure is not null)
        {
            return begin.Failure;
        }

        if (!active)
        {
            await SendAsync("1d_dpg_upload_disable_degamma", LgCalibrationCommands.DeGammaEnable, LgCalibrationData.UInt16([0.0]), 1, t4, true, cancellationToken).ConfigureAwait(false);
            await SendAsync("1d_dpg_upload_disable_regamma", LgCalibrationCommands.ReGammaEnable, LgCalibrationData.UInt16([0.0]), 1, t4, true, cancellationToken).ConfigureAwait(false);
        }

        if (SignalMode == "sdr")
        {
            await SendAsync("1d_dpg_upload_bt709_3by3_gamut", LgCalibrationCommands.Bt709Matrix, LgCalibrationData.IdentityMatrix(), 0, t4, true, cancellationToken).ConfigureAwait(false);
        }

        var upload = await SendAsync("1d_dpg_upload", LgCalibrationCommands.Lut1d, LgCalibrationData.UInt16(clamped), 1, _session.Timeout(12), true, cancellationToken).ConfigureAwait(false);
        var uploadFailure = LgResponses.Failure(upload);
        var uploadFailed = uploadFailure.Failed || upload is null;

        var end = await FinishAsync("1d_dpg_upload_cal_end", block, options.KeepCalibrationMode, active, begin.Confirmed, uploadFailed, SignalMode == "dv", cancellationToken).ConfigureAwait(false);
        var result = new LgCalibrationResult
        {
            CalibrationMode = CalibrationMode,
            Command = LgCalibrationCommands.Lut1d,
            StartResponse = begin.Response,
            UploadResponse = upload,
            EndResponse = end.Response,
            StartTolerated = begin.Tolerated,
            EndTolerated = end.Tolerated,
            StartAttempts = active ? 0 : 1,
        };
        if (uploadFailed)
        {
            return Denied(result with { Message = uploadFailure.Message.Length != 0 ? uploadFailure.Message : "LG TV rejected 1D DPG upload.", CalibrationModeHeld = IsActive });
        }

        result = result with { WriteAccepted = true };
        if (!options.KeepCalibrationMode && !end.Confirmed)
        {
            return EndUnconfirmed(result, end.Message.Length != 0 ? end.Message : "LG TV accepted the 1D DPG write, but did not confirm calibration mode end. The accepted write must not be followed by CAL_END from another connection.");
        }

        if (options.KeepCalibrationMode && !active && !begin.Confirmed)
        {
            return result with
            {
                ErrorCode = "lg-calibration-start-rejected",
                RecoveryRequired = true,
                Message = "LG TV accepted the 1D DPG write after rejecting CAL_START, so a held calibration session cannot be claimed. Restart the TV before another calibration.",
            };
        }

        var min = clamped.Min();
        var max = clamped.Max();
        var average = (int)((clamped.Sum(v => (long)v) / (double)clamped.Length) + 0.5);
        var kind = SignalMode == "sdr" ? "SDR" : SignalMode == "dv" ? "Dolby Vision" : "HDR";
        return result with
        {
            Ok = true,
            CalibrationModeHeld = IsActive,
            Message = $"LG {kind} 1D DPG uploaded ({clamped.Length} values, min={min}, max={max}, avg={average}).",
        };
    }

    /// <summary>
    /// Reads the 1D LUT back inside its own CAL_START/CAL_END pair (or the
    /// held session). Many TVs do not offer this readback; the result then
    /// says why.
    /// </summary>
    public async Task<LgLut1dReadResult> Read1dLutAsync(LgCalibrationStepOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new LgCalibrationStepOptions();
        var active = options.CalibrationModeActive ?? IsActive;
        var block = SignalMode == "sdr" ? LgCalibrationData.ZeroSessionBlock() : LgCalibrationData.HdrSessionBlock();
        LgMessage? start = LgMessage.Skipped();
        if (!active)
        {
            start = await SendAsync("1d_dpg_read_cal_start", LgCalibrationCommands.Start, block, 1, _session.Timeout(4), true, cancellationToken).ConfigureAwait(false);
            var startFailure = LgResponses.Failure(start);
            if (startFailure.Failed || start is null)
            {
                return new LgLut1dReadResult
                {
                    CalibrationMode = CalibrationMode,
                    Command = LgCalibrationCommands.GetLut1d,
                    StartResponse = start,
                    Message = startFailure.Message.Length != 0 ? startFailure.Message : "LG TV rejected calibration mode start for the 1D DPG read.",
                    PermissionDenial = _session.CalibrationPermissionDenial,
                };
            }
        }

        var read = await GetAsync("get_1d_lut", LgCalibrationCommands.GetLut1d, _session.Timeout(8), cancellationToken).ConfigureAwait(false);
        LgMessage? end = LgMessage.Skipped();
        if (!active && !options.KeepCalibrationMode)
        {
            end = await SendAsync("1d_dpg_read_cal_end", LgCalibrationCommands.End, block, 1, _session.Timeout(4), false, cancellationToken).ConfigureAwait(false);
        }
        else if (!active)
        {
            IsActive = true;
        }

        var readFailure = LgResponses.Failure(read);
        var lut = readFailure.Failed || read is null ? null : LgLuts.Decode1d(read.Payload);
        var result = new LgLut1dReadResult { CalibrationMode = CalibrationMode, Command = LgCalibrationCommands.GetLut1d, StartResponse = start, UploadResponse = read, EndResponse = end, CalibrationModeHeld = IsActive, Lut = lut };
        if (lut is null)
        {
            return result with
            {
                UnavailableReason = LgLuts.ReadbackUnavailableReason(read),
                Message = readFailure.Failed || read is null ? (readFailure.Message.Length != 0 ? readFailure.Message : "LG TV rejected 1D LUT readback.") : "LG TV did not return a readable 1D LUT payload.",
            };
        }

        return result with { Ok = true, Message = "LG 1D DPG read." };
    }

    /// <summary>
    /// Uploads a 3D LUT (a complete 17- or 33-point cube of 12-bit values,
    /// blue outermost) and verifies it by reading it back. The grid size
    /// must match the TV. Known command pairs are tried in order; for the
    /// BT.2020 slot the identity BT.2020 matrix is written before and after.
    /// The whole pass is retried with a growing pause when it fails in a way
    /// that may be transient.
    /// </summary>
    /// <param name="lut">The LUT values.</param>
    /// <param name="uploadCommand">The write command to prefer, or null for the built-in order.</param>
    /// <param name="getCommand">The read command that goes with it.</param>
    /// <param name="options">How to treat calibration mode.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgLut3dUploadResult> Upload3dLutAsync(ReadOnlyMemory<ushort> lut, string? uploadCommand = null, string? getCommand = null, LgCalibrationStepOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new LgCalibrationStepOptions();
        LgLut3dUploadResult result = new();
        var passes = 0;
        for (var pass = 1; pass <= Math.Max(1, Lut3dMaximumPasses); pass++)
        {
            passes = pass;
            result = await Upload3dLutOnceAsync(lut, uploadCommand, getCommand, options, cancellationToken).ConfigureAwait(false);
            if (result.Ok && result.Verified)
            {
                return result with { Passes = pass };
            }

            // A new HDMI signal can briefly reject CAL_START. Nothing has been written yet.
            if (pass < Math.Min(3, Lut3dMaximumPasses) && !(options.CalibrationModeActive ?? IsActive)
                && result.ErrorCode == "lg-calibration-start-rejected" && result.PermissionDenial is null
                && _session.Connection.IsOpen && result.Message.Contains("driver error", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (pass >= Lut3dMaximumPasses || !Retryable(result) || _session.CalibrationPermissionDenial is not null || !_session.Connection.IsOpen)
            {
                break;
            }

            var delay = Lut3dRetryDelay * Math.Pow(2, pass - 1);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        if (result.Ok && !result.Verified)
        {
            result = result with
            {
                Ok = false,
                ErrorCode = "3d-lut-upload-not-verified",
                Message = "LG 3D LUT upload was not verified after all permitted attempts: " + (result.Message.Length != 0 ? result.Message : "the TV did not return an exact readback"),
            };
        }

        return result with { Passes = passes, RetryExhausted = passes >= Lut3dMaximumPasses && Retryable(result) };
    }

    /// <summary>Writes the identity 3D LUT of the TV's grid size and verifies it.</summary>
    public Task<LgLut3dUploadResult> Reset3dLutAsync(string? uploadCommand = null, string? getCommand = null, LgCalibrationStepOptions? options = null, CancellationToken cancellationToken = default)
    {
        var size = Lut3dSize();
        if (size == 0)
        {
            return Task.FromResult(new LgLut3dUploadResult
            {
                CalibrationMode = CalibrationMode,
                ErrorCode = "calibration-capability-unavailable",
                Message = "This LG TV does not match a reviewed 2020-or-newer 3D LUT geometry profile. No LUT reset was attempted.",
            });
        }

        return Upload3dLutAsync(LgLuts.Unity3d(size), uploadCommand, getCommand, options, cancellationToken);
    }

    /// <summary>
    /// Writes a 3x3 colour matrix (nine values, row by row) for the BT.709
    /// or BT.2020 slot. Calibration mode must already be held.
    /// </summary>
    public async Task<LgCalibrationResult> SetColorMatrixAsync(bool bt2020, IReadOnlyList<double> matrix, int dataOpt = 1, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        var command = bt2020 ? LgCalibrationCommands.Bt2020Matrix : LgCalibrationCommands.Bt709Matrix;
        if (matrix.Count != 9)
        {
            return Fail(command, "A colour matrix needs exactly nine values.");
        }

        var response = await SendAsync(bt2020 ? "bt2020_3by3_gamut" : "bt709_3by3_gamut", command, LgCalibrationData.Float(matrix), dataOpt, _session.Timeout(6), true, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.FailureOrMissing(response);
        var result = new LgCalibrationResult { CalibrationMode = CalibrationMode, Command = command, UploadResponse = response, CalibrationModeHeld = IsActive };
        return failure.Failed ? Denied(result with { Message = failure.Message.Length != 0 ? failure.Message : "LG TV rejected the colour matrix." }) : result with { Ok = true, WriteAccepted = true, Message = "LG colour matrix written." };
    }

    /// <summary>
    /// Sets one of the picture menu values (brightness, contrast, backlight
    /// or colour) through the calibration channel. Calibration mode must
    /// already be held.
    /// </summary>
    /// <param name="command">One of the <c>*_UI_DATA</c> commands.</param>
    /// <param name="value">The menu value.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgCalibrationResult> SetMenuValueAsync(string command, int value, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync("ui_data", command, LgCalibrationData.UInt16([(double)value]), 1, _session.Timeout(4), true, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.FailureOrMissing(response);
        var result = new LgCalibrationResult { CalibrationMode = CalibrationMode, Command = command, UploadResponse = response, CalibrationModeHeld = IsActive };
        return failure.Failed ? Denied(result with { Message = failure.Message.Length != 0 ? failure.Message : "LG TV rejected the menu value." }) : result with { Ok = true, WriteAccepted = true, Message = "LG menu value written." };
    }

    /// <summary>
    /// Uploads the HDR10 tone-map parameters for a measured peak luminance,
    /// optionally writing a 1D LUT first in the same session. Calibration
    /// mode is always ended afterwards.
    /// </summary>
    /// <param name="peakLuminance">The measured peak in cd/m2; it is rounded and capped at 10000.</param>
    /// <param name="lut1d">A 3072-value 1D LUT to write first, or null.</param>
    /// <param name="options">How to treat calibration mode on entry.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgCalibrationResult> UploadToneMapAsync(double peakLuminance, IReadOnlyList<double>? lut1d = null, LgCalibrationStepOptions? options = null, CancellationToken cancellationToken = default)
    {
        var peak = (int)(peakLuminance + 0.5);
        if (!(peakLuminance > 0) || peak <= 0)
        {
            return Fail(LgCalibrationCommands.ToneMap, "HDR tone-map upload requires a measured peak luminance.");
        }

        peak = Math.Min(peak, 10000);
        var guard = Guard("hdr_tonemap");
        if (guard is not null)
        {
            return guard;
        }

        if (!CalibrationMode.StartsWith("hdr_", StringComparison.Ordinal))
        {
            return Fail(LgCalibrationCommands.ToneMap, "HDR tone-map upload requires an HDR picture mode.");
        }

        options ??= new LgCalibrationStepOptions();
        var active = options.CalibrationModeActive ?? IsActive;
        var block = LgCalibrationData.HdrSessionBlock();
        var t4 = _session.Timeout(4);
        var begin = await BeginAsync("hdr_tone_map", block, active, false, "LG TV did not confirm calibration mode start before HDR tone-map upload.", LgCalibrationCommands.ToneMap, cancellationToken).ConfigureAwait(false);
        if (begin.Failure is not null)
        {
            return begin.Failure;
        }

        var result = new LgCalibrationResult { CalibrationMode = CalibrationMode, Command = LgCalibrationCommands.ToneMap, StartResponse = begin.Response, StartAttempts = active ? 0 : 1 };
        if (lut1d is not null && lut1d.Count == LgLuts.Lut1dValueCount)
        {
            var dpg = await SendAsync("hdr_tone_map_1d_dpg", LgCalibrationCommands.Lut1d, LgCalibrationData.UInt16(lut1d), 1, _session.Timeout(8), true, cancellationToken).ConfigureAwait(false);
            var dpgFailure = LgResponses.Failure(dpg);
            if (dpgFailure.Failed || dpg is null)
            {
                var cleanup = active ? null : await SendEndAsync("hdr_tone_map_cal_end_cleanup", block, true, cancellationToken).ConfigureAwait(false);
                return Denied(result with { UploadResponse = dpg, EndResponse = cleanup, CalibrationModeHeld = IsActive, Message = dpgFailure.Message.Length != 0 ? dpgFailure.Message : "LG TV rejected 1D DPG upload before HDR tone-map upload." });
            }
        }

        var upload = await SendAsync("hdr_tone_map_upload", LgCalibrationCommands.ToneMap, LgCalibrationData.UInt16(ToneMapParameters(peak)), 1, _session.Timeout(6), false, cancellationToken).ConfigureAwait(false);
        var uploadFailure = LgResponses.Failure(upload);
        // A projector may keep its own tone mapping. The LUTs are in place, so a clear refusal
        // finishes the session instead of failing the calibration.
        if (uploadFailure.Failed && upload is not null && _session.Capabilities.IsProjector)
        {
            var skipEnd = await SendEndAsync("hdr_tone_map_cal_end", block, true, cancellationToken).ConfigureAwait(false);
            var skipFailure = LgResponses.Failure(skipEnd);
            result = result with { UploadResponse = upload, EndResponse = skipEnd, Skipped = true };
            if (!LgResponses.IsCalibrationEndConfirmed(skipEnd, skipFailure.Failed, false))
            {
                return EndUnconfirmed(result, skipFailure.Message.Length != 0 ? skipFailure.Message : "The projector refused the tone map and did not confirm calibration mode end.");
            }

            IsActive = false;
            return result with { Ok = true, Message = "The projector refused the HDR tone map, so it keeps its own. The calibration is in place. (" + uploadFailure.Message + ")" };
        }

        if (uploadFailure.Failed || upload is null)
        {
            var cleanup = active ? null : await SendEndAsync("hdr_tone_map_cal_end_cleanup", block, true, cancellationToken).ConfigureAwait(false);
            return Denied(result with { UploadResponse = upload, EndResponse = cleanup, CalibrationModeHeld = IsActive, Message = uploadFailure.Message.Length != 0 ? uploadFailure.Message : "LG TV rejected HDR tone-map upload." });
        }

        var end = await SendEndAsync("hdr_tone_map_cal_end", block, true, cancellationToken).ConfigureAwait(false);
        var endFailure = LgResponses.Failure(end);
        result = result with { UploadResponse = upload, EndResponse = end, WriteAccepted = true };
        if (!LgResponses.IsCalibrationEndConfirmed(end, endFailure.Failed, false))
        {
            return EndUnconfirmed(result, endFailure.Message.Length != 0 ? endFailure.Message : "LG TV accepted the HDR tone-map write, but did not confirm calibration mode end. The accepted write must not be followed by CAL_END from another connection.");
        }

        IsActive = false;
        return result with { Ok = true, Message = $"LG HDR tone map uploaded (peak {peak} cd/m2)." };
    }

    /// <summary>The seven tone-map values sent for a peak luminance: the peak, then three fixed mastering-peak and roll-off pairs.</summary>
    public static double[] ToneMapParameters(int peak) => [peak, 1000, 70, 4000, 60, 10000, 50];

    /// <summary>
    /// Uploads a Dolby Vision display configuration built from measurements.
    /// AI picture and energy saving are switched off first, because they
    /// alter the picture the configuration describes.
    /// </summary>
    public async Task<LgCalibrationResult> UploadDolbyVisionConfigAsync(LgDolbyVisionMeasurements measurements, LgCalibrationStepOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        var guard = Guard("dolby_vision_configuration");
        if (guard is not null)
        {
            return guard;
        }

        options ??= new LgCalibrationStepOptions();
        var active = options.CalibrationModeActive ?? IsActive;
        foreach (var key in new[] { "aiPicture", "energySaving" })
        {
            await _session.RequestAsync("dv_profile_preflight_" + key, "settings/setSystemSettings", new JsonObject { ["category"] = "picture", ["settings"] = new JsonObject { [key] = "off" } }, _session.Timeout(3), cancellationToken).ConfigureAwait(false);
        }

        var descriptor = LgDolbyVisionConfig.Descriptor(
            measurements.ModelInfo.Length != 0 ? measurements : measurements with { ModelInfo = _session.Generation.ModelName },
            CalibrationMode);
        var block = LgCalibrationData.ZeroSessionBlock();
        var begin = await BeginAsync("dv_profile_upload", block, active, true, "LG TV did not confirm calibration mode start before the Dolby Vision profile upload.", LgCalibrationCommands.DolbyVisionConfig, cancellationToken).ConfigureAwait(false);
        if (begin.Failure is not null)
        {
            return begin.Failure;
        }

        var upload = await SendAsync("dv_profile_upload", LgCalibrationCommands.DolbyVisionConfig, LgCalibrationData.Text(descriptor), null, _session.Timeout(8), true, cancellationToken).ConfigureAwait(false);
        var uploadFailure = LgResponses.Failure(upload);
        var uploadFailed = uploadFailure.Failed || upload is null;
        LgMessage? end = active && uploadFailed
            ? LgMessage.Skipped("caller-session-held-after-write-failure")
            : await SendEndAsync("dv_profile_upload_cal_end", block, true, cancellationToken).ConfigureAwait(false);
        var endFailure = LgResponses.Failure(end);
        var endTolerated = endFailure.Failed && LgResponses.IsTolerableDolbyVisionSessionRejection(end, endFailure.Message, CalibrationMode);
        var result = new LgCalibrationResult
        {
            CalibrationMode = CalibrationMode,
            Command = LgCalibrationCommands.DolbyVisionConfig,
            StartResponse = begin.Response,
            UploadResponse = upload,
            EndResponse = end,
            StartTolerated = begin.Tolerated,
            EndTolerated = endTolerated,
            StartAttempts = active ? 0 : 1,
        };
        if (uploadFailed)
        {
            return Denied(result with { CalibrationModeHeld = IsActive, Message = uploadFailure.Message.Length != 0 ? uploadFailure.Message : "LG TV rejected the Dolby Vision profile upload." });
        }

        result = result with { WriteAccepted = true };
        if (!LgResponses.IsCalibrationEndConfirmed(end, endFailure.Failed, endTolerated))
        {
            return EndUnconfirmed(result, endFailure.Message.Length != 0 ? endFailure.Message : "LG TV accepted the Dolby Vision profile write, but did not confirm calibration mode end. The profile cannot be reported as finalised.");
        }

        IsActive = false;
        return result with { Ok = true, Message = "LG Dolby Vision display configuration uploaded." };
    }

    private string? _assumedSizeProblem;
    private bool _assumedSizeChecked;

    /// <summary>What the device answered when asked for its 3D LUT size, for the log; empty until it was asked.</summary>
    public string AssumedLutSizeReport { get; private set; } = string.Empty;

    /// <summary>
    /// The 3D LUT size of projectors and 8K sets is inferred, so before the first write it is asked for the
    /// LUT it holds. A different size stops the write; no answer lets it go ahead, because the
    /// write carries its own size and sets from 2020 and 2021 do not answer. Calibration mode
    /// must be held. Returns the problem, or null to continue.
    /// </summary>
    public async Task<string?> CheckAssumedLutSizeAsync(CancellationToken cancellationToken = default)
    {
        if (_assumedSizeChecked || !_session.Capabilities.LutGridAssumed)
        {
            return _assumedSizeProblem;
        }

        var expected = Lut3dSize();
        var reply = await GetAsync("assumed_3d_lut_size", LgCalibrationCommands.GetLut3d, _session.Timeout(6), cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(reply);
        var values = failure.Failed ? 0 : LgLuts.DeclaredValueCount(reply?.Payload);
        var size = Enumerable.Range(5, 61).FirstOrDefault(n => (long)n * n * n * 3 == values);
        _assumedSizeChecked = true;
        AssumedLutSizeReport = $"expected={expected} reported={size} values={values} type={LgJson.TextIfSet(reply?.Payload, "dataType")} message={failure.Message}";
        if (size != 0 && size != expected)
        {
            _assumedSizeProblem = $"This display holds a {size}-point 3D LUT, but TPGC expected {expected} points. No LUT was written. Send the log to the developer so this size can be added.";
        }

        return _assumedSizeProblem;
    }

    private int Lut3dSize() => _session.Capabilities.LutGrid is 17 or 33 ? _session.Capabilities.LutGrid : 0;

    private async Task<LgLut3dUploadResult> Upload3dLutOnceAsync(ReadOnlyMemory<ushort> lut, string? uploadCommand, string? getCommand, LgCalibrationStepOptions options, CancellationToken cancellationToken)
    {
        var fail = new LgLut3dUploadResult { CalibrationMode = CalibrationMode };
        if (!LgLuts.IsValidLut3d(lut.Span))
        {
            return fail with { Message = "3D LUT payload must be a complete 17x17x17 or 33x33x33 cube with 12-bit RGB values." };
        }

        var payloadSize = LgLuts.Lut3dSizeFromCount(lut.Length);
        var expectedSize = Lut3dSize();
        if (expectedSize == 0)
        {
            return fail with { ErrorCode = "calibration-capability-unavailable", Message = "This LG TV does not match a reviewed 2020-or-newer 3D LUT geometry profile. No LUT write was attempted." };
        }

        if (payloadSize != expectedSize)
        {
            return fail with { Message = $"The {payloadSize}-point 3D LUT payload does not match this TV's reviewed {expectedSize}-point platform geometry. No LUT write was attempted." };
        }

        var active = options.CalibrationModeActive ?? IsActive;
        var t4 = _session.Timeout(4);
        var begin = await BeginAsync("3d_lut_upload", null, active, true, "LG TV did not confirm calibration mode start for 3D LUT upload.", string.Empty, cancellationToken).ConfigureAwait(false);
        if (begin.Failure is not null)
        {
            var f = begin.Failure;
            return fail with { ErrorCode = f.ErrorCode, Message = f.Message, StartResponse = f.StartResponse, EndResponse = f.EndResponse, PermissionDenial = f.PermissionDenial, StartAttempts = f.StartAttempts };
        }

        if (!active)
        {
            await SendAsync("3d_lut_upload_disable_degamma", LgCalibrationCommands.DeGammaEnable, LgCalibrationData.UInt16([0.0]), 1, t4, true, cancellationToken).ConfigureAwait(false);
            await SendAsync("3d_lut_upload_disable_regamma", LgCalibrationCommands.ReGammaEnable, LgCalibrationData.UInt16([0.0]), 1, t4, true, cancellationToken).ConfigureAwait(false);
        }

        if (await CheckAssumedLutSizeAsync(cancellationToken).ConfigureAwait(false) is { } sizeProblem)
        {
            var sizeEnd = !active && begin.Confirmed ? await SendEndAsync("3d_lut_upload_cal_end", null, true, cancellationToken).ConfigureAwait(false) : null;
            return fail with { ErrorCode = "lg-3d-lut-size-mismatch", Message = sizeProblem, StartResponse = begin.Response, EndResponse = sizeEnd, CalibrationModeHeld = IsActive };
        }

        var bt2020 = uploadCommand == LgCalibrationCommands.Bt2020Lut3d;
        if (bt2020)
        {
            var pre = await SendAsync("3d_lut_upload_bt2020_3by3_pre", LgCalibrationCommands.Bt2020Matrix, LgCalibrationData.IdentityMatrix(), 1, _session.Timeout(6), true, cancellationToken).ConfigureAwait(false);
            var preFailure = LgResponses.Failure(pre);
            if (preFailure.Failed || pre is null)
            {
                LgMessage? cleanup = !active && begin.Confirmed
                    ? await SendEndAsync("3d_lut_upload_cal_end", null, true, cancellationToken).ConfigureAwait(false)
                    : LgMessage.Skipped("caller-session-held");
                return fail with
                {
                    StartResponse = begin.Response,
                    UploadResponse = pre,
                    EndResponse = cleanup,
                    CalibrationModeHeld = IsActive,
                    PermissionDenial = _session.CalibrationPermissionDenial,
                    Message = preFailure.Message.Length != 0 ? preFailure.Message : "LG TV rejected HDR BT.2020 3x3 setup before 3D LUT upload.",
                };
            }
        }

        var data = LgCalibrationData.UInt16(lut.Span);
        var attempts = new List<LgLut3dAttempt>();
        LgLut3dAttempt? selected = null;
        LgLut3dCommandPair? selectedPair = null;
        var lastMessage = string.Empty;
        foreach (var candidate in LgLuts.OrderedLut3dCommands(uploadCommand, getCommand))
        {
            var index = (attempts.Count + 1).ToString(CultureInfo.InvariantCulture);
            var attempt = new LgLut3dAttempt { UploadCommand = candidate.Upload, GetCommand = candidate.Get };
            var put = await SendAsync("3d_lut_upload_" + index, candidate.Upload, data, 1, _session.Timeout(10), true, cancellationToken).ConfigureAwait(false);
            var putFailure = LgResponses.Failure(put);
            if (putFailure.Failed || put is null)
            {
                lastMessage = putFailure.Message.Length != 0 ? putFailure.Message : "LG TV rejected 3D LUT upload.";
                attempts.Add(attempt with { UploadResponse = put, Message = lastMessage });
                continue;
            }

            await Task.Delay(Lut3dSettleDelay, cancellationToken).ConfigureAwait(false);
            var read = await GetAsync("3d_lut_upload_verify_" + index, candidate.Get, _session.Timeout(8), cancellationToken).ConfigureAwait(false);
            var readFailure = LgResponses.Failure(read);
            var readLut = readFailure.Failed || read is null ? null : LgLuts.Decode3d(read.Payload, out _);
            var readMessage = readFailure.Failed || read is null
                ? (readFailure.Message.Length != 0 ? readFailure.Message : "LG TV rejected 3D LUT readback.")
                : readLut is null ? "LG TV did not return a readable 17- or 33-point 3D LUT payload." : string.Empty;
            attempt = attempt with { UploadResponse = put, ReadResponse = read };
            if (readLut is not null && LgLuts.Matches(readLut, _session.Capabilities.LutRange.AsStored(LgCalibrationCommands.GetLut3d, lut.Span)))
            {
                attempt = attempt with { Ok = true, VerifyContract = "exact-readback", Message = "3D LUT upload verified by readback." };
            }
            else
            {
                var reason = LgLuts.ReadbackUnavailableReason(read);
                if (readLut is null && reason.Length != 0 && !_session.Capabilities.ReadbackSupported(_session.Generation))
                {
                    attempt = attempt with
                    {
                        Ok = true,
                        VerifyContract = "write-accepted-readback-unavailable",
                        ReadbackUnavailableReason = reason,
                        Message = "3D LUT upload write was accepted; TV readback is unavailable on this generation.",
                    };
                }
                else
                {
                    lastMessage = readMessage.Length != 0 ? readMessage : "3D LUT upload readback did not match the payload.";
                    attempt = attempt with { Message = lastMessage };
                }
            }

            attempts.Add(attempt);
            if (attempt.Ok)
            {
                selected = attempt;
                selectedPair = candidate;
                break;
            }
        }

        var uploaded = selected is not null;
        if (uploaded && bt2020)
        {
            var post = await SendAsync("3d_lut_upload_bt2020_3by3_post", LgCalibrationCommands.Bt2020Matrix, LgCalibrationData.IdentityMatrix(), 1, _session.Timeout(6), true, cancellationToken).ConfigureAwait(false);
            var postFailure = LgResponses.Failure(post);
            if (postFailure.Failed || post is null)
            {
                uploaded = false;
                lastMessage = postFailure.Message.Length != 0 ? postFailure.Message : "LG TV rejected HDR BT.2020 3x3 setup after 3D LUT upload.";
            }
        }

        var end = await FinishAsync("3d_lut_upload_cal_end", null, options.KeepCalibrationMode, active, begin.Confirmed, !uploaded, true, cancellationToken).ConfigureAwait(false);
        var result = fail with
        {
            StartResponse = begin.Response,
            UploadResponse = selected?.UploadResponse,
            EndResponse = end.Response,
            StartTolerated = begin.Tolerated,
            EndTolerated = end.Tolerated,
            Attempts = attempts,
            Command = selectedPair?.Upload ?? string.Empty,
            StartAttempts = active ? 0 : 1,
        };
        if (!uploaded)
        {
            return result with
            {
                CalibrationModeHeld = IsActive,
                PermissionDenial = _session.CalibrationPermissionDenial,
                ErrorCode = _session.CalibrationPermissionDenial is not null ? "lg-calibration-permission-denied" : string.Empty,
                Message = _session.CalibrationPermissionDenial?.Message ?? (lastMessage.Length != 0 ? lastMessage : "LG TV rejected all known 3D LUT upload commands."),
            };
        }

        result = result with { WriteAccepted = true, Selected = selectedPair };
        if (!options.KeepCalibrationMode && !end.Confirmed)
        {
            var unconfirmed = EndUnconfirmed(result, end.Message.Length != 0 ? end.Message : "LG TV accepted and verified the 3D LUT write, but did not confirm calibration mode end. The calibration session remains recorded as held.");
            return result with { ErrorCode = unconfirmed.ErrorCode, Message = unconfirmed.Message, RecoveryRequired = true, CalibrationModeHeld = true };
        }

        if (options.KeepCalibrationMode && !active && !begin.Confirmed)
        {
            return result with
            {
                ErrorCode = "lg-calibration-start-rejected",
                RecoveryRequired = true,
                Message = "LG TV accepted the 3D LUT write after rejecting CAL_START, so a held calibration session cannot be claimed. Restart the TV before another calibration.",
            };
        }

        var unavailable = selected!.VerifyContract == "write-accepted-readback-unavailable";
        return result with
        {
            Ok = true,
            Verified = true,
            VerifyContract = selected.VerifyContract,
            ReadbackUnavailable = unavailable,
            CalibrationModeHeld = IsActive,
            Message = unavailable ? "LG 3D LUT write accepted; readback unavailable on this generation." : "LG 3D LUT uploaded and verified by readback.",
        };
    }

    /// <summary>Option 2 removes stored data. An identity LUT would still override factory data.</summary>
    public async Task<List<string>> ClearFactorySlotsAsync(CancellationToken ct = default)
    {
        if (!IsActive) throw new InvalidOperationException("Start calibration mode before clearing slots.");
        List<string> slots = [LgCalibrationCommands.DeGammaEnable, LgCalibrationCommands.ReGammaEnable,
            LgCalibrationCommands.Bt709Matrix, LgCalibrationCommands.Bt2020Matrix,
            LgCalibrationCommands.Bt709Lut3d, LgCalibrationCommands.Bt2020Lut3d, LgCalibrationCommands.Lut1d];
        if (SignalMode == "hdr10") slots.Add(LgCalibrationCommands.ToneMap);
        var refused = new List<string>();
        var silent = 0;
        foreach (var slot in slots)
        {
            // One slot a TV ignores does not cost the others; two in a row without an answer means it is not listening.
            if (silent >= 2)
            {
                refused.Add(slot);
                continue;
            }

            var data = slot is LgCalibrationCommands.Bt709Matrix or LgCalibrationCommands.Bt2020Matrix
                ? LgCalibrationData.Float([], 2) : LgCalibrationData.UInt16(Array.Empty<double>(), 2);
            var result = await SendAsync("factory_clear_" + slot, slot, data, 2, _session.Timeout(6), true, ct).ConfigureAwait(false);
            silent = result is null ? silent + 1 : 0;
            if (result is null || LgResponses.Failure(result).Failed) refused.Add(slot);
            if (!_session.Connection.IsOpen) throw new InvalidOperationException("TV disconnected while clearing calibration.");
        }
        return refused;
    }

    private static bool Retryable(LgLut3dUploadResult result)
    {
        if (result.Ok && result.Verified)
        {
            return false;
        }

        if (result.PermissionDenial is not null || result.ErrorCode is "lg-calibration-end-unconfirmed" or "lg-calibration-start-rejected" or "calibration-capability-unavailable")
        {
            return false;
        }

        return result.ErrorCode != "lg-3d-lut-size-mismatch" && !NotRetryable().IsMatch(result.Message) && !result.Message.Contains("platform geometry", StringComparison.Ordinal) && !result.Message.Contains("complete 17x17x17", StringComparison.Ordinal);
    }

    private readonly record struct BeginOutcome(LgMessage? Response, bool Confirmed, bool Tolerated, LgCalibrationResult? Failure);

    private readonly record struct FinishOutcome(LgMessage? Response, bool Confirmed, bool Tolerated, string Message);

    private async Task<BeginOutcome> BeginAsync(string idPrefix, LgCalibrationData? block, bool active, bool tolerateDolbyRejection, string unconfirmedMessage, string command, CancellationToken cancellationToken)
    {
        if (active)
        {
            return new BeginOutcome(LgMessage.Skipped(), true, false, null);
        }

        var start = await SendAsync(idPrefix + "_cal_start", LgCalibrationCommands.Start, block, 1, _session.Timeout(4), true, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(start);
        var confirmed = LgResponses.IsCalibrationStartConfirmed(start);
        var rejected = LgResponses.IsCalibrationStartExplicitRejection(start);
        var tolerated = tolerateDolbyRejection && failure.Failed && LgResponses.IsTolerableDolbyVisionSessionRejection(start, failure.Message, CalibrationMode);
        if ((confirmed || tolerated) && start is not null)
        {
            if (confirmed)
            {
                IsActive = true;
            }

            return new BeginOutcome(start, confirmed, tolerated, null);
        }

        // An unanswered CAL_START may still have been applied, so end the
        // session; an explicit rejection means there is nothing to end.
        LgMessage? cleanup = null;
        if (!rejected)
        {
            cleanup = await SendAsync(idPrefix + "_cal_end_after_start_timeout", LgCalibrationCommands.End, block, 1, _session.Timeout(4), true, cancellationToken).ConfigureAwait(false);
        }

        var result = new LgCalibrationResult
        {
            CalibrationMode = CalibrationMode,
            Command = command,
            StartResponse = start,
            EndResponse = cleanup,
            StartAttempts = 1,
            ErrorCode = rejected ? "lg-calibration-start-rejected" : "lg-calibration-start-unconfirmed",
            Message = failure.Message.Length != 0 ? failure.Message : unconfirmedMessage,
        };
        return new BeginOutcome(start, false, false, Denied(result));
    }

    private async Task<FinishOutcome> FinishAsync(string id, LgCalibrationData? block, bool keep, bool active, bool startConfirmed, bool writeFailed, bool tolerateDolbyRejection, CancellationToken cancellationToken)
    {
        if (keep)
        {
            return new FinishOutcome(LgMessage.Skipped(), true, false, string.Empty);
        }

        if (active && writeFailed)
        {
            return new FinishOutcome(LgMessage.Skipped("caller-session-held-after-write-failure"), true, false, string.Empty);
        }

        if (!active && !startConfirmed)
        {
            return new FinishOutcome(LgMessage.Skipped("cal-start-rejected"), true, false, string.Empty);
        }

        var end = await SendEndAsync(id, block, true, cancellationToken).ConfigureAwait(false);
        var failure = LgResponses.Failure(end);
        var tolerated = tolerateDolbyRejection && failure.Failed && LgResponses.IsTolerableDolbyVisionSessionRejection(end, failure.Message, CalibrationMode);
        var confirmed = LgResponses.IsCalibrationEndConfirmed(end, failure.Failed, tolerated);
        if (confirmed)
        {
            IsActive = false;
        }

        return new FinishOutcome(end, confirmed, tolerated, failure.Message);
    }

    private Task<LgMessage?> SendEndAsync(string id, LgCalibrationData? block, bool includePictureMode, CancellationToken cancellationToken)
        => SendAsync(id, LgCalibrationCommands.End, block, 1, _session.Timeout(4), includePictureMode, cancellationToken);

    private LgCalibrationResult? Guard(string feature)
        => _session.Capabilities.Allows(feature)
            ? null
            : new LgCalibrationResult
            {
                CalibrationMode = CalibrationMode,
                ErrorCode = "calibration-capability-unavailable",
                Message = $"No reviewed LG platform contract permits '{feature}' on this TV. No calibration data was changed.",
            };

    private LgCalibrationResult Fail(string command, string message) => new() { CalibrationMode = CalibrationMode, Command = command, Message = message };

    private LgCalibrationResult Denied(LgCalibrationResult result)
        => _session.CalibrationPermissionDenial is { } denial
            ? result with { ErrorCode = "lg-calibration-permission-denied", Message = denial.Message, PermissionDenial = denial }
            : result;

    private LgCalibrationResult PermissionDenied(LgCalibrationResult result)
    {
        var denial = _session.CalibrationPermissionDenial ?? new LgCalibrationPermissionDenial("zero-permission-key", string.Empty, false, LgCalibrationCommands.Start);
        return result with { ErrorCode = "lg-calibration-permission-denied", Message = denial.Message, PermissionDenial = denial };
    }

    private static LgCalibrationResult EndUnconfirmed(LgCalibrationResult result, string message) => result with
    {
        ErrorCode = "lg-calibration-end-unconfirmed",
        Message = message,
        CalibrationModeHeld = true,
        RecoveryRequired = true,
    };
}
