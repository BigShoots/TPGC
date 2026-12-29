using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Pairing;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>Settings for opening a registered session with a TV.</summary>
public sealed class LgSessionOptions
{
    private static readonly LgManifestMemo SharedMemo = new();

    /// <summary>
    /// The base timeout. It bounds the connect phase (capped at five seconds)
    /// and seeds every request timeout: each request waits this long plus a
    /// few seconds that depend on how slow the operation is.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long to wait for the viewer to accept an on-screen pairing prompt.</summary>
    public TimeSpan PairTimeout { get; set; } = TimeSpan.FromSeconds(55);

    /// <summary>
    /// When false (the default) an unpaired TV is an error. When true the TV
    /// may show its pairing prompt and the call waits for the viewer.
    /// </summary>
    public bool AllowPairing { get; set; }

    /// <summary>Websocket settings, or null for the defaults.</summary>
    public LgConnectionOptions? Connection { get; set; }

    /// <summary>Where the per-TV choice of registration identity is remembered. Defaults to a process-wide in-memory memo.</summary>
    public ILgManifestMemo ManifestMemo { get; set; } = SharedMemo;

    /// <summary>What each picture mode's Colour Gamut was before calibration mode was opened. Defaults to one that lasts as long as these options.</summary>
    public LgGamutMemory GamutBeforeCalibration { get; set; } = new();

    /// <summary>A field diagnostic: always register with the generic identity, whatever the TV reports.</summary>
    public bool ForceGenericManifest { get; set; }

    /// <summary>The capability database used to classify the TV.</summary>
    public LgCapabilityLibrary Capabilities { get; set; } = LgCapabilityLibrary.Embedded;

    /// <summary>
    /// When set (for example "hdmi2"), opening the session fails unless the
    /// TV is showing that input. Used to make sure a calibration job still
    /// targets the input it was planned for.
    /// </summary>
    public string ExpectedTvInput { get; set; } = string.Empty;

    /// <summary>When set, opening the session fails unless the TV still resolves to this capability profile fingerprint.</summary>
    public string ExpectedProfileHash { get; set; } = string.Empty;

    /// <summary>Called once when the TV starts showing its pairing prompt.</summary>
    public Action? PairingPromptShown { get; set; }

    /// <summary>The pause before the single automatic reconnect attempt.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromMilliseconds(350);

    /// <summary>
    /// How long a session whose connection dropped keeps trying to open it again. Zero never tries.
    /// </summary>
    public TimeSpan RestoreTime { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The pause before the picture mode is asked for again after a read that brought nothing. The TV's
    /// settings service can miss a read while it still works on calibration data it has just been sent.
    /// </summary>
    public TimeSpan PictureModeRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    internal TimeSpan Plus(double seconds) => ConnectTimeout + TimeSpan.FromSeconds(seconds);
}

/// <summary>The facts gathered by a successful connection, in a form suitable for storing.</summary>
public sealed record LgConnectResult
{
    /// <summary>The address the TV was reached at.</summary>
    public string Ip { get; init; } = string.Empty;

    /// <summary>The pairing key to store for later connections. Never write it to a log.</summary>
    public string ClientKey { get; init; } = string.Empty;

    /// <summary>True when the TV showed a pairing prompt or PIN during this connection.</summary>
    public bool PairPrompted { get; init; }

    /// <summary>"wss" or "ws".</summary>
    public string Transport { get; init; } = string.Empty;

    /// <summary>The TCP port that accepted the connection.</summary>
    public int Port { get; init; }

    /// <summary>The TV's hello payload.</summary>
    public JsonObject HelloInfo { get; init; } = new();

    /// <summary>The TV's system information.</summary>
    public JsonObject SystemInfo { get; init; } = new();

    /// <summary>The TV's software information.</summary>
    public JsonObject SoftwareInfo { get; init; } = new();

    /// <summary>The retail model name.</summary>
    public string ModelName { get; init; } = string.Empty;

    /// <summary>The friendly device name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The firmware version.</summary>
    public string SoftwareVersion { get; init; } = string.Empty;

    /// <summary>The registration identity the TV accepted.</summary>
    public LgManifestStyle Manifest { get; init; }

    /// <summary>True when the TV rejected the signed identity and the unsigned one was used instead.</summary>
    public bool RegistrationFallback { get; init; }

    /// <summary>A short message for the operator.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Hides the pairing key when the record is printed or logged.</summary>
    public override string ToString()
        => $"LgConnectResult {{ Ip = {Ip}, ModelName = {ModelName}, Name = {Name}, SoftwareVersion = {SoftwareVersion}, Transport = {Transport}, Port = {Port}, PairPrompted = {PairPrompted}, ClientKey = {(ClientKey.Length != 0 ? "(set)" : "(none)")} }}";
}

/// <summary>Why the TV refused a calibration command for lack of permission.</summary>
/// <param name="Cause">"webos26-calibration-policy" or "zero-permission-key".</param>
/// <param name="Policy">The firmware policy name, or an empty string.</param>
/// <param name="OrdinaryCommandOk">True when an ordinary command still worked with the same key.</param>
/// <param name="Command">The calibration command that was refused.</param>
public sealed record LgCalibrationPermissionDenial(string Cause, string Policy, bool OrdinaryCommandOk, string Command)
{
    /// <summary>A message for the operator explaining the refusal and how to repair it.</summary>
    public string Message => Cause == "webos26-calibration-policy"
        ? $"LG TV is paired and accepts normal commands, but {Command} returned 401: this firmware does not grant calibration access to the identity this key was issued to. Clear the TV's entry for this application under its connected-apps list and pair again."
        : $"LG TV is paired, but this saved key is not authorized for LG calibration yet. Pairing completed, but {Command} returned 401. Clear the TV's entry for this application under its connected-apps list and pair again; a fresh pairing usually restores it.";
}

/// <summary>
/// A registered session with a TV: an open connection, the facts the TV
/// reported about itself, and the request routes (the public <c>ssap://</c>
/// API, the older <c>palm://</c> scheme, and the bridge to internal services).
/// </summary>
public sealed partial class LgSession : IAsyncDisposable
{
    private int _sequence;

    private LgSession(LgConnection connection, LgSessionOptions options)
    {
        Connection = connection;
        Options = options;
    }

    /// <summary>The underlying connection.</summary>
    public LgConnection Connection { get; private set; }

    /// <summary>The options the session was opened with.</summary>
    public LgSessionOptions Options { get; }

    /// <summary>The host name or address of the TV.</summary>
    public string Host => Connection.Host;

    /// <summary>The pairing key in use. Store it; never log it.</summary>
    public string ClientKey { get; private set; } = string.Empty;

    /// <summary>The TV's hello payload.</summary>
    public JsonObject HelloInfo { get; private set; } = new();

    /// <summary>The TV's system information.</summary>
    public JsonObject SystemInfo { get; private set; } = new();

    /// <summary>The TV's software information.</summary>
    public JsonObject SoftwareInfo { get; private set; } = new();

    /// <summary>True when the TV showed its pairing prompt while this session was opened.</summary>
    public bool PairPrompted { get; private set; }

    /// <summary>The registration identity the TV accepted.</summary>
    public LgManifestStyle Manifest { get; private set; } = LgManifestStyle.LegacySigned;

    /// <summary>Why that identity was chosen: "forced", "memo", "hello", "legacy", "zero-permission-legacy-key" or empty.</summary>
    public string ManifestReason { get; private set; } = string.Empty;

    /// <summary>True when the TV rejected the signed identity and the unsigned one was used instead.</summary>
    public bool RegistrationFallback { get; private set; }

    /// <summary>A short message for the operator about how the session was established.</summary>
    public string Message { get; private set; } = string.Empty;

    /// <summary>The TV's generation, derived from its replies.</summary>
    public LgGeneration Generation { get; private set; } = new();

    /// <summary>The TV's effective capability profile.</summary>
    public LgCapabilityProfile Capabilities => Options.Capabilities.Resolve(Generation);

    /// <summary>Set the first time the TV refuses a calibration command for lack of permission; null otherwise.</summary>
    public LgCalibrationPermissionDenial? CalibrationPermissionDenial { get; private set; }

    /// <summary>
    /// The panel-light fallback route that last changed this TV's panel light, tried first next
    /// time (each acknowledged-but-ignored route costs seconds of polling). Empty when none is known.
    /// </summary>
    public string PanelLightRoute { get; internal set; } = string.Empty;

    /// <summary>
    /// The last panel light written through the menu route, until calibration mode next opens. A TV keeps
    /// separate picture settings for 4K and for lower resolutions: a menu write reaches only the one on
    /// screen, a value sent in calibration mode reaches both. Without the second write the TV stays on the
    /// calibration reset's value in the other resolution.
    /// </summary>
    internal (string PictureMode, string Key, int Value)? PanelLightToSend { get; set; }

    /// <summary>
    /// How many 1D LUT uploads have been sent on this connection. A cached copy of the TV's 1D LUT
    /// is stale once this has moved past the count it was taken at.
    /// </summary>
    public int Lut1dUploads { get; private set; }

    internal void NoteLut1dUpload() => Lut1dUploads++;

    /// <summary>The retail model name.</summary>
    public string ModelName => LgIdentity.ModelName(SystemInfo, SoftwareInfo, HelloInfo);

    /// <summary>The friendly device name.</summary>
    public string Name => LgIdentity.Name(SystemInfo, SoftwareInfo, HelloInfo);

    /// <summary>The firmware version.</summary>
    public string SoftwareVersion => LgIdentity.SoftwareVersion(SoftwareInfo);

    /// <summary>The base timeout plus the given number of seconds.</summary>
    public TimeSpan Timeout(double extraSeconds) => Options.Plus(extraSeconds);

    /// <summary>Summarizes the session in a form suitable for <see cref="LgKeyStore.RecordConnectionAsync"/>.</summary>
    public LgConnectResult ToConnectResult() => new()
    {
        Ip = Host,
        ClientKey = ClientKey,
        PairPrompted = PairPrompted,
        Transport = Connection.Scheme,
        Port = Connection.Port,
        HelloInfo = LgJson.CloneObject(HelloInfo),
        SystemInfo = LgJson.CloneObject(SystemInfo),
        SoftwareInfo = LgJson.CloneObject(SoftwareInfo),
        ModelName = ModelName,
        Name = Name,
        SoftwareVersion = SoftwareVersion,
        Manifest = Manifest,
        RegistrationFallback = RegistrationFallback,
        Message = PairPrompted ? "LG TV pairing completed. The TV prompt was accepted." : (Message.Length != 0 ? Message : "LG TV connection succeeded."),
    };

    /// <summary>
    /// Connects, says hello, registers with the stored key (or pairs by
    /// on-screen prompt when allowed), and reads the TV's system and software
    /// information.
    /// </summary>
    /// <param name="host">Host name or address of the TV.</param>
    /// <param name="clientKey">The stored pairing key, or null or empty when the TV has not been paired.</param>
    /// <param name="options">Session settings, or null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <exception cref="LgException">The TV could not be reached, is not paired, or refused the registration.</exception>
    public static async Task<LgSession> OpenAsync(string host, string? clientKey, LgSessionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        options ??= new LgSessionOptions();
        var connection = await LgConnection.TryConnectAsync(host, options.Connection, options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
        var attempts = 1;
        if (connection is null)
        {
            await Task.Delay(options.ReconnectDelay, cancellationToken).ConfigureAwait(false);
            attempts = 2;
            connection = await LgConnection.TryConnectAsync(host, options.Connection, options.Plus(2), cancellationToken).ConfigureAwait(false);
        }

        if (connection is null)
        {
            throw new LgException($"Unable to connect to LG WebOS TV at {host} on ws://3000 or wss://3001 ({attempts} attempts)") { DeliveryState = "not-sent" };
        }

        var session = new LgSession(connection, options) { ClientKey = clientKey ?? string.Empty };
        var needsPin = false;
        try
        {
            session.HelloInfo = await HelloAsync(connection, options.Plus(2), cancellationToken).ConfigureAwait(false);
            session.SystemInfo = await session.ReadInfoAsync("get_sys_info", "system/getSystemInfo", session.SystemInfo, cancellationToken).ConfigureAwait(false);

            var registration = await LgRegistration.RegisterAsync(session, LgPairingType.Prompt, false, cancellationToken).ConfigureAwait(false);
            using var stream = registration.Stream;
            var response = registration.Response;
            if (response.Type == "registered")
            {
                var granted = LgJson.TextIfSet(response.Payload, "client-key");
                if (granted.Length != 0)
                {
                    session.ClientKey = granted;
                }

                session.Message = "Connected using stored LG TV pairing.";
            }
            else if (response.Type == "response" && LgJson.TextIfSet(response.Payload, "pairingType") == "PROMPT")
            {
                if (!options.AllowPairing)
                {
                    throw new LgException("LG TV is not paired. Connect / Pair first");
                }

                // Accepting a simple prompt on a PIN-capable TV yields a key
                // without the calibration permissions, so stop here.
                if (LgRegistrationManifest.HelloSupportsPin(session.HelloInfo))
                {
                    needsPin = true;
                    throw new LgException("LG TV requires PIN pairing. Use Pair With PIN so the TV grants full picture control.") { NeedsPinPairing = true };
                }

                session.PairPrompted = true;
                options.PairingPromptShown?.Invoke();
                var accepted = await stream.ReadAsync(options.PairTimeout, cancellationToken).ConfigureAwait(false);
                if (accepted is null || accepted.IsClose)
                {
                    throw new LgException("Pairing prompt was shown on the TV but was not accepted in time") { PairPrompted = true };
                }

                if (accepted.Type == "error")
                {
                    throw new LgException(accepted.Error.Length != 0 ? accepted.Error : "LG pairing failed") { PairPrompted = true, Response = accepted };
                }

                if (accepted.Type != "registered")
                {
                    throw new LgException("Unexpected LG pairing response") { PairPrompted = true, Response = accepted };
                }

                session.ClientKey = LgJson.TextIfSet(accepted.Payload, "client-key");
                if (session.ClientKey.Length == 0)
                {
                    throw new LgException("TV did not return an LG client key") { PairPrompted = true };
                }

                session.Message = "LG TV pairing accepted on the TV.";
            }
            else
            {
                throw new LgException("Unexpected LG registration response") { Response = response };
            }

            await session.RefreshInfoAsync(cancellationToken).ConfigureAwait(false);
            await session.CheckExpectedContextAsync(cancellationToken).ConfigureAwait(false);
            session._ready = true;
            return session;
        }
        catch (LgException ex) when (needsPin && !ex.NeedsPinPairing)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw new LgException(ex.Message, ex) { NeedsPinPairing = true };
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Sends a request to the TV's public API and waits for the reply.
    /// Returns null when no reply arrives in time.
    /// </summary>
    /// <param name="id">A label for the request. A running number is appended so every request id is unique.</param>
    /// <param name="uri">The API path without its scheme, for example <c>system/getSystemInfo</c>.</param>
    /// <param name="payload">The request payload, or null for an empty object.</param>
    /// <param name="timeout">How long to wait for the reply.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public Task<LgMessage?> RequestAsync(string id, string uri, JsonObject? payload, TimeSpan timeout, CancellationToken cancellationToken = default)
        => RequestCoreAsync(id, "ssap://" + uri, payload, timeout, cancellationToken);

    /// <summary>
    /// Sends a request under the older <c>palm://</c> scheme, which some
    /// pre-2022 TVs route to internal services directly.
    /// </summary>
    public Task<LgMessage?> PalmRequestAsync(string id, string serviceUri, JsonObject? payload, TimeSpan timeout, CancellationToken cancellationToken = default)
        => RequestCoreAsync(id, "palm://" + serviceUri, payload, timeout, cancellationToken);

    // Calibration mode, the pattern on screen and the picture settings all live in the TV, so a request
    // that a dropped connection lost can go out again on a new one.
    private async Task<LgMessage?> RequestCoreAsync(string id, string uri, JsonObject? payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var reply = await Connection.RequestAsync(NextId(id), uri, payload, timeout, cancellationToken).ConfigureAwait(false);
        if (reply is { IsClose: false } || !_ready || _restoring.Value || Connection.IsOpen) return reply;
        if (!await RestoreAsync(cancellationToken).ConfigureAwait(false)) return reply;
        return await Connection.RequestAsync(NextId(id), uri, payload, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes a connection that no longer gets answers. The next request opens a new one, as after a
    /// connection the TV or the network dropped.
    /// </summary>
    public Task DropConnectionAsync() => Connection.CloseAsync(CancellationToken.None);

    /// <summary>Raised after a dropped connection was opened again, with the number of attempts it took.</summary>
    public event Action<int>? Restored;

    private readonly SemaphoreSlim _restoreGate = new(1, 1);
    private readonly AsyncLocal<bool> _restoring = new();
    // True once the session is registered, until it is closed or a dropped connection stays away.
    private volatile bool _ready;

    private async Task<bool> RestoreAsync(CancellationToken cancellationToken)
    {
        await _restoreGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _restoring.Value = true;
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var attempt = 1; _ready; attempt++)
            {
                // Another request may have restored it while this one waited.
                if (Connection.IsOpen) return true;
                if (clock.Elapsed >= Options.RestoreTime) break;
                try
                {
                    if (await Connection.ReconnectAsync(Options.ConnectTimeout, cancellationToken).ConfigureAwait(false))
                    {
                        await HelloAsync(Connection, Options.Plus(2), cancellationToken).ConfigureAwait(false);
                        var registration = await LgRegistration.RegisterAsync(this, LgPairingType.Prompt, false, cancellationToken).ConfigureAwait(false);
                        using var stream = registration.Stream;
                        if (registration.Response.Type == "registered")
                        {
                            Restored?.Invoke(attempt);
                            return true;
                        }
                        // The TV no longer knows the pairing; asking again would only repeat its prompt.
                        break;
                    }
                }
                catch (LgException)
                {
                    // The network may not be fully back yet.
                }
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            _ready = false;
            await Connection.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            return false;
        }
        finally
        {
            _restoring.Value = false;
            _restoreGate.Release();
        }
    }

    /// <summary>
    /// Calls an internal service through the notification bridge. The public
    /// API cannot address internal services directly, but it can create an
    /// on-screen alert whose close action is a service call. This method
    /// creates such an alert and closes it at once, which makes the TV run
    /// the call.
    /// </summary>
    /// <remarks>
    /// The bridge is fire-and-forget: the reply returned here is the TV's
    /// acknowledgement that the alert was closed, never the internal
    /// service's own reply. Confirm the effect by reading state back.
    /// </remarks>
    /// <param name="idPrefix">A label for the two requests the bridge sends.</param>
    /// <param name="serviceUri">The service and method without a scheme, for example <c>com.webos.settingsservice/setSystemSettings</c>.</param>
    /// <param name="parameters">The parameters of the service call.</param>
    /// <param name="timeout">How long to wait for each of the two replies.</param>
    /// <param name="scheme">"luna" (the default) or "palm" for older TVs.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public async Task<LgMessage?> LunaRequestAsync(string idPrefix, string serviceUri, JsonObject? parameters, TimeSpan timeout, string scheme = "luna", CancellationToken cancellationToken = default)
    {
        var create = await RequestAsync(idPrefix + "_create_alert", "system.notifications/createAlert", BuildLunaAlert(serviceUri, parameters, scheme), timeout, cancellationToken).ConfigureAwait(false);
        if (create is null || create.Type == "error")
        {
            return create;
        }

        var alertId = LgJson.TextIfSet(create.Payload, "alertId");
        if (alertId.Length == 0)
        {
            return new LgMessage(new JsonObject
            {
                ["type"] = "error",
                ["error"] = "LG TV did not return an alertId for Luna request",
                ["payload"] = create.Payload?.DeepClone() ?? new JsonObject(),
            });
        }

        var close = await RequestAsync(idPrefix + "_close_alert", "system.notifications/closeAlert", new JsonObject { ["alertId"] = CloseAlertId(alertId) }, timeout, cancellationToken).ConfigureAwait(false);
        return close ?? new LgMessage(new JsonObject
        {
            ["type"] = "error",
            ["error"] = "LG TV did not acknowledge Luna request alert close",
            ["payload"] = new JsonObject(),
        });
    }

    /// <summary>
    /// Builds the alert that carries an internal service call. The call is
    /// attached to the alert's only button and to its close and fail actions.
    /// </summary>
    public static JsonObject BuildLunaAlert(string serviceUri, JsonObject? parameters, string scheme = "luna")
    {
        if (scheme is not ("luna" or "palm"))
        {
            scheme = "luna";
        }

        var target = scheme + "://" + serviceUri;
        parameters ??= new JsonObject();
        return new JsonObject
        {
            ["message"] = " ",
            ["buttons"] = new JsonArray(new JsonObject { ["label"] = string.Empty, ["onClick"] = target, ["params"] = parameters.DeepClone() }),
            ["onclose"] = new JsonObject { ["uri"] = target, ["params"] = parameters.DeepClone() },
            ["onfail"] = new JsonObject { ["uri"] = target, ["params"] = parameters.DeepClone() },
        };
    }

    /// <summary>
    /// Converts the alert id returned when an alert is created into the id
    /// expected when it is closed. Newer firmware returns a public adapter id
    /// (containing ".pub-") but expects the private form; older ids pass unchanged.
    /// </summary>
    public static string CloseAlertId(string alertId)
    {
        var index = alertId.IndexOf(".pub-", StringComparison.Ordinal);
        return index < 0 ? alertId : string.Concat(alertId.AsSpan(0, index), "-", alertId.AsSpan(index + ".pub-".Length));
    }

    /// <summary>Reads the TV's system and software information again and reclassifies its generation.</summary>
    public async Task RefreshInfoAsync(CancellationToken cancellationToken = default)
    {
        SystemInfo = await ReadInfoAsync("get_sys_info_post", "system/getSystemInfo", SystemInfo, cancellationToken).ConfigureAwait(false);
        SoftwareInfo = await ReadInfoAsync("get_sw_info", "com.webos.service.update/getCurrentSWInformation", SoftwareInfo, cancellationToken).ConfigureAwait(false);
        Generation = LgGeneration.FromInfo(SystemInfo, SoftwareInfo, HelloInfo);
    }

    /// <summary>
    /// Records a permission refusal from the calibration channel. The first
    /// refusal is classified (by trying one ordinary command with the same
    /// key) and kept for the life of the session.
    /// </summary>
    internal async Task NoteCalibrationReplyAsync(LgMessage? response, string command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (CalibrationPermissionDenial is not null || !LgResponses.IsPermissionDenial(response))
        {
            return;
        }

        var policy = Capabilities.CalibrationPolicy(Generation);
        var ordinaryOk = false;
        if (policy.Length != 0)
        {
            var probe = await RequestAsync("calibration_permission_ordinary_probe", "audio/getVolume", null, timeout, cancellationToken).ConfigureAwait(false);
            ordinaryOk = probe is not null && !LgResponses.IsPermissionDenial(probe);
        }

        CalibrationPermissionDenial = new LgCalibrationPermissionDenial(
            policy.Length != 0 && ordinaryOk ? "webos26-calibration-policy" : "zero-permission-key",
            policy,
            ordinaryOk,
            string.IsNullOrEmpty(command) ? "CAL_START" : command);
    }

    /// <summary>Closes the connection. Safe to call more than once.</summary>
    public ValueTask DisposeAsync()
    {
        _ready = false;
        return Connection.DisposeAsync();
    }

    internal void ReplaceConnection(LgConnection connection) => Connection = connection;

    internal void ApplyRegistration(JsonObject helloInfo, JsonObject systemInfo, LgManifestStyle manifest, string reason, bool fallback)
    {
        HelloInfo = helloInfo;
        SystemInfo = systemInfo;
        Manifest = manifest;
        ManifestReason = reason;
        RegistrationFallback = fallback;
    }

    internal void SetClientKey(string clientKey) => ClientKey = clientKey;

    internal void MarkPairPrompted() => PairPrompted = true;

    internal static async Task<JsonObject> HelloAsync(LgConnection connection, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var stream = connection.OpenStream("hello", includeUnclaimed: true);
        if (!await connection.SendAsync(LgRegistrationManifest.HelloMessage(), cancellationToken).ConfigureAwait(false))
        {
            throw new LgException("Unable to send hello request");
        }

        var response = await stream.ReadAsync(timeout, cancellationToken).ConfigureAwait(false);
        if (response is null || response.IsClose)
        {
            throw new LgException("No hello response from TV");
        }

        if (response.Type != "hello")
        {
            throw new LgException("Unexpected hello response from TV") { Response = response };
        }

        return LgJson.CloneObject(response.Payload);
    }

    internal async Task<JsonObject> ReadInfoAsync(string id, string uri, JsonObject current, CancellationToken cancellationToken)
    {
        var response = await RequestAsync(id, uri, null, Timeout(2), cancellationToken).ConfigureAwait(false);
        return response is not null && response.Payload is not null && response.Type != "error" && !response.IsClose
            ? LgJson.CloneObject(response.Payload)
            : current;
    }

    private async Task CheckExpectedContextAsync(CancellationToken cancellationToken)
    {
        if (Options.ExpectedProfileHash.Length != 0 && Capabilities.ProfileHash != Options.ExpectedProfileHash)
        {
            throw new LgException("The connected TV compatibility signature differs from the frozen calibration job.") { ErrorCode = "lg-capability-context-changed" };
        }

        if (Options.ExpectedTvInput.Length != 0)
        {
            var source = await new LgTvClient(this).GetCurrentInputAsync(cancellationToken).ConfigureAwait(false);
            if (source.Input != Options.ExpectedTvInput)
            {
                throw new LgException("The active TV input changed or could not be confirmed. No scoped calibration write was started.") { ErrorCode = "lg-input-context-changed" };
            }
        }
    }

    private string NextId(string id) => id + "_" + Interlocked.Increment(ref _sequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
