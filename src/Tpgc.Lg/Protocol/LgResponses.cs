using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tpgc.Lg.Protocol;

/// <summary>The verdict on one reply from the TV: whether it is a failure and, if so, why.</summary>
/// <param name="Failed">True when the reply is a rejection, an error envelope or a closed connection.</param>
/// <param name="Message">A human-readable reason, or an empty string when the reply is not a failure.</param>
public readonly record struct LgFailure(bool Failed, string Message);

/// <summary>
/// Classifies replies from the TV. A missing reply (null) is reported
/// differently by each method on purpose: some callers tolerate silence,
/// others must treat it as "not acknowledged".
/// </summary>
public static partial class LgResponses
{
    /// <summary>
    /// Decides whether a reply is an application-level failure. A missing
    /// reply (null) is NOT reported as a failure here; use
    /// <see cref="FailureOrMissing"/> or <see cref="FailureOrUnacknowledged"/>
    /// where silence must count against the request.
    /// </summary>
    public static LgFailure Failure(LgMessage? response)
    {
        if (response is null)
        {
            return new LgFailure(false, string.Empty);
        }

        var type = response.Type;
        if (type == "close")
        {
            return new LgFailure(true, response.Error.Length != 0 ? response.Error : "Connection closed");
        }

        var payload = response.Payload;
        if (type == "error")
        {
            var message = response.Error.Length != 0 ? response.Error : "LG TV returned an error envelope";
            var detail = FirstSet(payload, "errorMessage", "errorText");
            if (detail.Length != 0 && !message.Contains(detail, StringComparison.Ordinal))
            {
                message += ": " + detail;
            }

            return new LgFailure(true, message);
        }

        if (!ReturnValueIsFalse(payload))
        {
            return new LgFailure(false, string.Empty);
        }

        var rejection = FirstSet(payload, "errorMessage", "errorText");
        if (rejection.Length == 0)
        {
            rejection = response.Error.Length != 0 ? response.Error : "LG TV rejected the request (returnValue=false)";
        }

        var errorCode = payload?["errorCode"];
        if (errorCode is not null && !rejection.Contains("errorCode", StringComparison.OrdinalIgnoreCase))
        {
            rejection += " (errorCode=" + LgJson.Text(errorCode) + ")";
        }

        return new LgFailure(true, rejection);
    }

    /// <summary>
    /// Like <see cref="Failure"/>, but a reply that never arrived also counts
    /// as a failure. It does not additionally require a positive confirmation.
    /// </summary>
    public static LgFailure FailureOrMissing(LgMessage? response)
    {
        var failure = Failure(response);
        if (failure.Failed)
        {
            return failure;
        }

        return response is null
            ? new LgFailure(true, "The LG TV did not acknowledge the command (no response before the timeout)")
            : failure;
    }

    /// <summary>
    /// The strictest check: only a real "response" envelope whose payload has
    /// a true <c>returnValue</c> counts as an acknowledgement.
    /// </summary>
    public static LgFailure FailureOrUnacknowledged(LgMessage? response)
    {
        var failure = Failure(response);
        if (failure.Failed)
        {
            return failure;
        }

        if (response is null)
        {
            return new LgFailure(true, "The LG TV did not acknowledge the command (no response before the timeout)");
        }

        if (response.Type != "response" || !LgJson.IsTruthy(response.Payload?["returnValue"]))
        {
            return new LgFailure(true, "The LG TV did not acknowledge the command (reply was not a confirmation)");
        }

        return failure;
    }

    /// <summary>True when a reply arrived and it is not a failure.</summary>
    public static bool IsOk(LgMessage? response) => response is not null && !Failure(response).Failed;

    /// <summary>
    /// True when the TV refused the request because the client key lacks
    /// permission: error code 401, or wording such as "insufficient
    /// permissions" or "not registered".
    /// </summary>
    public static bool IsPermissionDenial(LgMessage? response)
    {
        if (response is null)
        {
            return false;
        }

        var failure = Failure(response);
        if (!failure.Failed)
        {
            return false;
        }

        var payload = response.Payload;
        var code = payload?["errorCode"];
        if (code is not null && PermissionCodeRegex().IsMatch(LgJson.Text(code)))
        {
            return true;
        }

        var text = string.Join(" ", new[]
        {
            failure.Message,
            LgJson.Text(response.Json["error"]),
            LgJson.Text(payload, "errorText"),
            LgJson.Text(payload, "errorMessage"),
        });
        return PermissionTextRegex().IsMatch(text);
    }

    /// <summary>
    /// True when a settings write was refused because the TV does not expose
    /// one of the keys in the current picture mode or category. Such a refusal
    /// means "nothing to apply", not a broken connection.
    /// </summary>
    public static bool IsUnsupportedKeyMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        return message.Contains("doesn't support the key", StringComparison.Ordinal)
            || message.Contains("not support the key", StringComparison.Ordinal)
            || message.Contains("doesn't support key", StringComparison.Ordinal)
            || message.Contains("not support key", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the reply proves the TV refused to open a calibration
    /// session. After such a refusal the caller must not send an end command,
    /// because any open session belongs to someone else.
    /// </summary>
    public static bool IsCalibrationStartExplicitRejection(LgMessage? response)
    {
        if (response is null)
        {
            return false;
        }

        if (response.Type == "error")
        {
            return true;
        }

        var payload = response.Payload;
        if (payload is null)
        {
            return false;
        }

        if (payload["errorCode"] is not null || payload["errorMessage"] is not null || payload["errorText"] is not null)
        {
            return true;
        }

        return ReturnValueIsFalse(payload);
    }

    /// <summary>True only for a "response" envelope whose payload has a true <c>returnValue</c>.</summary>
    public static bool IsCalibrationStartConfirmed(LgMessage? response)
        => response is not null && response.Type == "response" && LgJson.IsTruthy(response.Payload?["returnValue"]);

    /// <summary>
    /// Decides whether the end of a calibration session is confirmed.
    /// A failed reply counts only when the caller has separately matched it
    /// against the known tolerable Dolby Vision rejection.
    /// </summary>
    public static bool IsCalibrationEndConfirmed(LgMessage? response, bool failed, bool tolerated)
    {
        if (response is null)
        {
            return false;
        }

        if (failed)
        {
            return tolerated;
        }

        return response.Type == "response" && LgJson.IsTruthy(response.Payload?["returnValue"]);
    }

    /// <summary>
    /// True for the exact rejection some Dolby Vision firmware gives to the
    /// session start/end commands (error code 20, "Driver error while
    /// executing the command") while still accepting the data commands.
    /// </summary>
    public static bool IsExpectedDriverRejection(LgMessage? response, string? message)
    {
        if (response is null)
        {
            return false;
        }

        var payload = response.Payload;
        var code = payload?["errorCode"];
        if (code is null || LgJson.Text(code) != "20")
        {
            return false;
        }

        var detail = string.Join(" ", new[]
        {
            message ?? string.Empty,
            LgJson.Text(response.Json["error"]),
            LgJson.Text(payload, "errorMessage"),
            LgJson.Text(payload, "errorText"),
        }).ToLowerInvariant();
        return detail.Contains("driver error while executing the command", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the driver rejection above may be tolerated: only for a
    /// Dolby Vision calibration mode.
    /// </summary>
    public static bool IsTolerableDolbyVisionSessionRejection(LgMessage? response, string? message, string? calibrationMode)
        => calibrationMode is not null
           && calibrationMode.StartsWith("dolby_hdr_", StringComparison.Ordinal)
           && IsExpectedDriverRejection(response, message);

    /// <summary>
    /// Finds the settings object in a reply. The TV normally nests it in the
    /// payload, but some replies carry it at the top level.
    /// </summary>
    public static JsonObject SettingsOf(LgMessage? response)
    {
        if (response is null)
        {
            return new JsonObject();
        }

        if (response.Payload?["settings"] is JsonObject nested)
        {
            return nested;
        }

        return response.Json["settings"] as JsonObject ?? new JsonObject();
    }

    private static bool ReturnValueIsFalse(JsonObject? payload)
    {
        if (payload?["returnValue"] is not JsonValue value)
        {
            return false;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.False:
                return true;
            case JsonValueKind.True:
                return false;
            case JsonValueKind.String:
            case JsonValueKind.Number:
                var text = LgJson.Text(value);
                return text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0";
            default:
                return false;
        }
    }

    private static string FirstSet(JsonObject? obj, params string[] properties)
    {
        foreach (var property in properties)
        {
            var text = LgJson.TextIfSet(obj, property);
            if (text.Length != 0)
            {
                return text;
            }
        }

        return string.Empty;
    }

    [GeneratedRegex(@"^-?401$")]
    private static partial Regex PermissionCodeRegex();

    [GeneratedRegex(@"\b401\b|insufficient permissions|not registered", RegexOptions.IgnoreCase)]
    private static partial Regex PermissionTextRegex();
}
