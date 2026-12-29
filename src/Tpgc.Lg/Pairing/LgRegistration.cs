using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Pairing;

/// <summary>The TV's first answer to a registration request, and the listener that will receive any later answer.</summary>
internal readonly record struct LgRegistrationReply(LgMessageStream Stream, LgMessage Response);

/// <summary>
/// Registers a connection with the TV, choosing the registration identity the
/// TV's generation needs and falling back once when the TV refuses it.
/// </summary>
/// <remarks>
/// Older generations grant calibration access only to the signed identity.
/// Firmware that reports release 11 or later is offered the identity chosen
/// from its hello reply. A TV that rejects the signed identity outright gets
/// one retry on a fresh connection with the unsigned identity. A TV that
/// accepts the signed identity but then refuses an ordinary command with the
/// resulting key gets one retry with the generic identity, and that choice
/// is remembered for the TV.
/// </remarks>
internal static partial class LgRegistration
{
    [GeneratedRegex(@"pairing[^a-z]*(?:denied|rejected|cancel)|(?:denied|cancel)[^a-z]*pairing|user[^a-z]*(?:denied|cancel)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PairingDeclined();

    // "403 Pairing rejected: blacklisted certificate detected": the TV's firmware no longer accepts
    // the certificate of the identity that was sent. It arrives before any prompt, so it is not the
    // viewer declining, although it says "Pairing rejected".
    [GeneratedRegex(@"blacklist|black-list|revoked", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CertificateBlacklisted();

    private static bool IsDeclined(string error) => !CertificateBlacklisted().IsMatch(error) && PairingDeclined().IsMatch(error);

    /// <summary>
    /// Sends the registration request and returns the TV's first answer,
    /// which is either "registered" or a "response" announcing a pairing
    /// prompt. Updates the session with the identity that was accepted.
    /// </summary>
    public static async Task<LgRegistrationReply> RegisterAsync(LgSession session, LgPairingType pairingType, bool forcePairing, CancellationToken cancellationToken)
    {
        var options = session.Options;
        var wait = options.Plus(2);
        var hello = session.HelloInfo;
        var system = session.SystemInfo;
        var memo = options.ManifestMemo;
        var memoKey = LgManifestMemo.KeyFor(session.Host, LgJson.TextIfSet(system, "modelName"));

        LgManifestStyle? forced = options.ForceGenericManifest ? LgManifestStyle.Generic : null;
        var remembered = memo.Load(memoKey);
        var helloStyle = LgRegistrationManifest.StyleFromHello(hello);
        LgManifestStyle? fromHello = helloStyle is LgManifestStyle.Generic or LgManifestStyle.TestRemote ? helloStyle : null;
        var direct = forced ?? remembered ?? fromHello;
        var reason = forced is not null ? "forced" : remembered is not null ? "memo" : fromHello is not null ? "hello" : "legacy";

        if (direct is LgManifestStyle.Unsigned or LgManifestStyle.Generic or LgManifestStyle.TestRemote)
        {
            var style = direct.Value;
            var (stream, response) = await SendRegisterAsync(session, pairingType, forcePairing, style, wait, "Unable to send LG registration request", cancellationToken).ConfigureAwait(false);
            if (response is null || response.IsClose || response.Type == "error")
            {
                stream.Dispose();
                memo.Clear(memoKey);
                // A firmware that stops accepting this identity's certificate still takes one without a certificate.
                if (forced is null && style == LgManifestStyle.TestRemote && response is { IsClose: false } && CertificateBlacklisted().IsMatch(response.Error))
                {
                    return await RetryAsync(session, pairingType, forcePairing, LgManifestStyle.Generic, memoKey, response.Error, cancellationToken).ConfigureAwait(false);
                }

                throw new LgException(response is not null && !response.IsClose ? (response.Error.Length != 0 ? response.Error : "LG registration failed") : "No LG registration response") { Response = response };
            }

            memo.Store(memoKey, style, reason, persist: false);
            session.ApplyRegistration(hello, system, style, reason, style == LgManifestStyle.Unsigned);
            return new LgRegistrationReply(stream, response);
        }

        var (legacyStream, legacy) = await SendRegisterAsync(session, pairingType, forcePairing, LgManifestStyle.LegacySigned, wait, "Unable to send LG registration request", cancellationToken).ConfigureAwait(false);
        if (legacy is null || legacy.IsClose)
        {
            legacyStream.Dispose();
            throw new LgException("No LG registration response");
        }

        if (legacy.Type != "error")
        {
            // Only a completed registration has a key to try; a pairing prompt
            // is still waiting for the viewer.
            if (legacy.Type == "registered")
            {
                var probe = await session.RequestAsync("registration_permission_probe", "audio/getVolume", null, wait, cancellationToken).ConfigureAwait(false);
                if (LgResponses.IsPermissionDenial(probe))
                {
                    legacyStream.Dispose();
                    return await RetryAsync(session, pairingType, forcePairing, LgManifestStyle.Generic, memoKey, "LG accepted the signed registration manifest but the key has no permissions", cancellationToken).ConfigureAwait(false);
                }
            }

            memo.Store(memoKey, LgManifestStyle.LegacySigned, "legacy", persist: false);
            session.ApplyRegistration(hello, system, LgManifestStyle.LegacySigned, "legacy", false);
            return new LgRegistrationReply(legacyStream, legacy);
        }

        legacyStream.Dispose();
        var legacyError = legacy.Error.Length != 0 ? legacy.Error : "LG rejected the signed registration manifest";

        // A pairing the viewer declined must not be retried: the retry would
        // show the prompt a second time for a single action.
        if (IsDeclined(legacyError))
        {
            throw new LgException(legacyError) { Response = legacy };
        }

        // The test remote identity has another certificate and keeps the calibration permissions,
        // so a blacklisted certificate tries it before the unsigned one.
        if (CertificateBlacklisted().IsMatch(legacyError))
        {
            try
            {
                return await RetryAsync(session, pairingType, forcePairing, LgManifestStyle.TestRemote, memoKey, legacyError, cancellationToken).ConfigureAwait(false);
            }
            catch (LgException error) when (error.Response?.Type == "error" && !IsDeclined(error.Message))
            {
                // The TV answered and refused this one as well.
            }
        }

        return await RetryAsync(session, pairingType, forcePairing, LgManifestStyle.Unsigned, memoKey, legacyError, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LgRegistrationReply> RetryAsync(LgSession session, LgPairingType pairingType, bool forcePairing, LgManifestStyle style, string memoKey, string firstError, CancellationToken cancellationToken)
    {
        var options = session.Options;
        var wait = options.Plus(2);
        var generic = style == LgManifestStyle.Generic;
        var label = LgRegistrationManifest.StyleName(style);
        var blacklisted = CertificateBlacklisted().IsMatch(firstError);

        if (!await session.Connection.ReconnectAsync(wait, cancellationToken).ConfigureAwait(false))
        {
            throw new LgException(generic && !blacklisted
                ? "LG issued a zero-permission key for the signed registration manifest and the generic retry could not reconnect."
                : $"LG rejected the signed registration manifest and the {label} retry could not reconnect.");
        }

        JsonObject hello;
        try
        {
            hello = await LgSession.HelloAsync(session.Connection, wait, cancellationToken).ConfigureAwait(false);
        }
        catch (LgException)
        {
            throw new LgException($"LG did not acknowledge the {label} registration retry hello");
        }

        var system = await session.ReadInfoAsync($"get_sys_info_{label}_retry", "system/getSystemInfo", generic ? new JsonObject() : session.SystemInfo, cancellationToken).ConfigureAwait(false);
        var (stream, response) = await SendRegisterAsync(session, pairingType, forcePairing, style, wait, $"Unable to send {label} LG registration retry", cancellationToken).ConfigureAwait(false);
        if (response is null || response.IsClose)
        {
            stream.Dispose();
            throw new LgException($"No response to {label} LG registration retry");
        }

        if (response.Type == "error")
        {
            stream.Dispose();
            throw new LgException(response.Error.Length != 0 ? response.Error : "LG registration failed", new LgException(firstError)) { Response = response };
        }

        if (blacklisted)
        {
            // Remembered, so the blacklisted certificate is not sent first on every connection.
            options.ManifestMemo.Store(memoKey, style, "certificate-blacklisted", persist: true);
            session.ApplyRegistration(hello, system, style, "certificate-blacklisted", style == LgManifestStyle.Unsigned);
        }
        else if (generic)
        {
            options.ManifestMemo.Store(memoKey, LgManifestStyle.Generic, "zero-permission-legacy-key", persist: true);
            session.ApplyRegistration(hello, system, LgManifestStyle.Generic, "zero-permission-legacy-key", false);
        }
        else
        {
            options.ManifestMemo.Store(memoKey, LgManifestStyle.Unsigned, "unsigned-fallback", persist: false);
            session.ApplyRegistration(hello, system, LgManifestStyle.Unsigned, string.Empty, true);
        }

        return new LgRegistrationReply(stream, response);
    }

    private static async Task<(LgMessageStream Stream, LgMessage? Response)> SendRegisterAsync(LgSession session, LgPairingType pairingType, bool forcePairing, LgManifestStyle style, TimeSpan wait, string sendError, CancellationToken cancellationToken)
    {
        var stream = session.Connection.OpenStream(LgRegistrationManifest.RegisterMessageId, includeUnclaimed: true);
        try
        {
            if (!await session.Connection.SendAsync(LgRegistrationManifest.RegisterMessage(session.ClientKey, pairingType, forcePairing, style), cancellationToken).ConfigureAwait(false))
            {
                throw new LgException(sendError);
            }

            return (stream, await ReadRegistrationAsync(stream, wait, cancellationToken).ConfigureAwait(false));
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Reads the next message that belongs to the registration exchange,
    /// skipping late replies to earlier requests. Returns null on timeout.
    /// </summary>
    public static async Task<LgMessage?> ReadRegistrationAsync(LgMessageStream stream, TimeSpan timeout, CancellationToken cancellationToken, string? alsoAcceptId = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return null;
            }

            var message = await stream.ReadAsync(remaining, cancellationToken).ConfigureAwait(false);
            if (message is null)
            {
                return null;
            }

            var id = message.Id;
            if (message.IsClose || id is null || id == LgRegistrationManifest.RegisterMessageId || (alsoAcceptId is not null && id == alsoAcceptId) || message.Type == "registered")
            {
                return message;
            }
        }
    }
}

/// <summary>Settings for pairing by PIN.</summary>
public sealed class LgPinPairingOptions
{
    /// <summary>The pairing style to request. A plain prompt is not valid here and is treated as PIN.</summary>
    public LgPairingType PairingType { get; set; } = LgPairingType.Pin;

    /// <summary>How long to wait for the viewer to type the PIN (or accept a prompt, for the mixed styles).</summary>
    public TimeSpan PinWaitTimeout { get; set; } = TimeSpan.FromSeconds(150);

    /// <summary>Called once when the TV is showing its PIN or prompt.</summary>
    public Action? PinShown { get; set; }
}

/// <summary>Pairs with a TV and returns the facts worth storing.</summary>
public static class LgPairing
{
    /// <summary>The message id of the request that submits the PIN.</summary>
    public const string SetPinMessageId = "set_pin";

    /// <summary>
    /// Connects with the stored key, or pairs through the TV's on-screen
    /// prompt when there is none, then closes the connection.
    /// </summary>
    /// <param name="host">Host name or address of the TV.</param>
    /// <param name="clientKey">The stored pairing key, or null or empty.</param>
    /// <param name="options">Session settings. Pairing is always allowed by this call.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <exception cref="LgException">The TV could not be reached, declined, or requires PIN pairing (see <see cref="LgException.NeedsPinPairing"/>).</exception>
    public static async Task<LgConnectResult> ConnectAsync(string host, string? clientKey, LgSessionOptions? options = null, CancellationToken cancellationToken = default)
    {
        options = WithPairing(options);
        await using var session = await LgSession.OpenAsync(host, clientKey, options, cancellationToken).ConfigureAwait(false);
        return session.ToConnectResult();
    }

    /// <summary>
    /// Pairs by PIN: asks the TV to display a PIN, obtains the digits from
    /// <paramref name="pinProvider"/>, submits them and waits for the TV to
    /// issue a key. The connection is closed before the method returns.
    /// </summary>
    /// <param name="host">Host name or address of the TV.</param>
    /// <param name="clientKey">A previously stored key, or null or empty.</param>
    /// <param name="pinProvider">Called when the TV is showing its PIN. Return the digits the viewer read from the screen, or null to give up.</param>
    /// <param name="options">Session settings, or null for the defaults.</param>
    /// <param name="pinOptions">PIN pairing settings, or null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <exception cref="LgException">The TV could not be reached, did not enter pairing mode, or did not confirm the PIN.</exception>
    public static async Task<LgConnectResult> PairWithPinAsync(string host, string? clientKey, Func<CancellationToken, Task<string?>> pinProvider, LgSessionOptions? options = null, LgPinPairingOptions? pinOptions = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        ArgumentNullException.ThrowIfNull(pinProvider);
        options ??= new LgSessionOptions();
        pinOptions ??= new LgPinPairingOptions();
        var pairingType = pinOptions.PairingType == LgPairingType.Prompt ? LgPairingType.Pin : pinOptions.PairingType;
        var pinOnly = pairingType == LgPairingType.Pin;

        await using var session = await LgSession.OpenUnregisteredAsync(host, clientKey, options, cancellationToken).ConfigureAwait(false);
        var registration = await LgRegistration.RegisterAsync(session, pairingType, true, cancellationToken).ConfigureAwait(false);
        using var stream = registration.Stream;
        var response = registration.Response;
        var key = session.ClientKey;

        if (response.Type == "registered")
        {
            key = LgJson.TextIfSet(response.Payload, "client-key");
            if (key.Length == 0)
            {
                throw new LgException("TV did not return an LG client key");
            }
        }
        else if (response.Type == "response")
        {
            var announced = LgJson.TextIfSet(response.Payload, "pairingType").ToUpperInvariant();
            if (announced is not ("PIN" or "COMBINED" or "LGSWITCH-PIN") && !(!pinOnly && announced == "PROMPT"))
            {
                throw new LgException("TV did not enter pairing mode") { Response = response };
            }

            session.MarkPairPrompted();
            pinOptions.PinShown?.Invoke();
            var (pin, registeredKey) = await WaitForPinOrAcceptanceAsync(stream, pinProvider, pinOptions.PinWaitTimeout, cancellationToken).ConfigureAwait(false);
            if (registeredKey is not null)
            {
                key = registeredKey;
            }
            else
            {
                key = await SubmitPinAsync(session, stream, pin!, key, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            throw new LgException("TV did not enter PIN pairing mode") { Response = response };
        }

        session.SetClientKey(key);
        session.MarkPairPrompted();
        await session.RefreshInfoAsync(cancellationToken).ConfigureAwait(false);
        return session.ToConnectResult() with { Message = pinOnly ? "LG TV PIN pairing completed." : "LG TV pairing completed." };
    }

    private static LgSessionOptions WithPairing(LgSessionOptions? options)
    {
        options ??= new LgSessionOptions();
        if (options.AllowPairing)
        {
            return options;
        }

        return new LgSessionOptions
        {
            ConnectTimeout = options.ConnectTimeout,
            PairTimeout = options.PairTimeout,
            AllowPairing = true,
            Connection = options.Connection,
            ManifestMemo = options.ManifestMemo,
            ForceGenericManifest = options.ForceGenericManifest,
            Capabilities = options.Capabilities,
            ExpectedTvInput = options.ExpectedTvInput,
            ExpectedProfileHash = options.ExpectedProfileHash,
            PairingPromptShown = options.PairingPromptShown,
            ReconnectDelay = options.ReconnectDelay,
        };
    }

    private static async Task<(string? Pin, string? RegisteredKey)> WaitForPinOrAcceptanceAsync(LgMessageStream stream, Func<CancellationToken, Task<string?>> pinProvider, TimeSpan pinWait, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pinTask = pinProvider(linked.Token);
        try
        {
            var deadline = DateTime.UtcNow + pinWait;
            while (DateTime.UtcNow < deadline)
            {
                var pending = await LgRegistration.ReadRegistrationAsync(stream, TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
                if (pending is not null)
                {
                    if (pending.IsClose)
                    {
                        throw new LgException("LG PIN pairing session closed while waiting for the TV PIN");
                    }

                    if (pending.Type == "error")
                    {
                        throw new LgException(pending.Error.Length != 0 ? pending.Error : "LG pairing failed") { PairPrompted = true, Response = pending };
                    }

                    if (pending.Type == "registered")
                    {
                        var key = LgJson.TextIfSet(pending.Payload, "client-key");
                        if (key.Length == 0)
                        {
                            throw new LgException("TV did not return an LG client key") { PairPrompted = true };
                        }

                        return (null, key);
                    }
                }

                if (pinTask.IsCompleted)
                {
                    var digits = new string(((await pinTask.ConfigureAwait(false)) ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
                    if (digits.Length != 0)
                    {
                        return (digits, null);
                    }

                    break;
                }
            }

            throw new LgException("LG pairing timed out before the TV prompt was accepted or a PIN was entered") { PairPrompted = true };
        }
        finally
        {
            linked.Cancel();
            _ = pinTask.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }

    private static async Task<string> SubmitPinAsync(LgSession session, LgMessageStream stream, string pin, string key, CancellationToken cancellationToken)
    {
        var submit = new JsonObject
        {
            ["id"] = SetPinMessageId,
            ["type"] = "request",
            ["uri"] = "ssap://pairing/setPin",
            ["payload"] = new JsonObject { ["pin"] = pin },
        };
        if (!await session.Connection.SendAsync(submit, cancellationToken).ConfigureAwait(false))
        {
            throw new LgException("Unable to submit PIN to LG TV") { PairPrompted = true };
        }

        var pairTimeout = session.Options.PairTimeout > TimeSpan.Zero ? session.Options.PairTimeout : session.Options.Plus(12);
        var deadline = DateTime.UtcNow + pairTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var wait = deadline - DateTime.UtcNow;
            if (wait < TimeSpan.FromMilliseconds(500))
            {
                wait = TimeSpan.FromMilliseconds(500);
            }

            var response = await LgRegistration.ReadRegistrationAsync(stream, wait, cancellationToken, SetPinMessageId).ConfigureAwait(false);
            if (response is null)
            {
                continue;
            }

            if (response.IsClose)
            {
                break;
            }

            if (response.Type == "error")
            {
                throw new LgException(response.Error.Length != 0 ? response.Error : "LG PIN pairing failed") { PairPrompted = true, Response = response };
            }

            if (response.Type == "registered")
            {
                var granted = LgJson.TextIfSet(response.Payload, "client-key");
                if (granted.Length == 0)
                {
                    throw new LgException("TV did not return an LG client key") { PairPrompted = true };
                }

                return granted;
            }

            if (response.Type != "response" || response.Id != SetPinMessageId)
            {
                continue;
            }

            var fromReply = LgJson.TextIfSet(response.Payload, "client-key");
            if (fromReply.Length != 0)
            {
                key = fromReply;
            }

            if (key.Length != 0)
            {
                return key;
            }
        }

        throw new LgException("No registration confirmation after submitting the PIN") { PairPrompted = true };
    }
}
