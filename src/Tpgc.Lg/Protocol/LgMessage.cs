using System.Text.Json.Nodes;

namespace Tpgc.Lg.Protocol;

/// <summary>
/// One JSON message received from the TV, or a local marker that the
/// connection closed. The TV wraps every reply in an envelope with a
/// <c>type</c> ("hello", "registered", "response", "error"), usually an
/// <c>id</c> echoing the request, and a <c>payload</c> object.
/// </summary>
public sealed class LgMessage
{
    /// <summary>Creates a message from a parsed JSON envelope.</summary>
    public LgMessage(JsonObject json)
    {
        Json = json ?? throw new ArgumentNullException(nameof(json));
    }

    /// <summary>The whole envelope as received.</summary>
    public JsonObject Json { get; }

    /// <summary>The envelope type, or an empty string when the TV sent none.</summary>
    public string Type => LgJson.TextIfSet(Json, "type");

    /// <summary>The request id the TV echoed, or null when the envelope carries no id.</summary>
    public string? Id => Json["id"] is null ? null : LgJson.Text(Json["id"]);

    /// <summary>The payload object, or null when the payload is missing or not an object.</summary>
    public JsonObject? Payload => Json["payload"] as JsonObject;

    /// <summary>The envelope-level error text, or an empty string.</summary>
    public string Error => LgJson.TextIfSet(Json, "error");

    /// <summary>True when this is the local marker produced when the TV closed the connection.</summary>
    public bool IsClose => Type == "close";

    /// <summary>Creates the marker that stands for "the TV closed the connection".</summary>
    public static LgMessage Closed() => new(new JsonObject { ["type"] = "close", ["error"] = "Connection closed" });

    /// <summary>
    /// Creates a local placeholder for a step that was deliberately not sent,
    /// shaped like a successful reply so result records stay uniform.
    /// </summary>
    public static LgMessage Skipped(string? reason = null)
    {
        var json = new JsonObject { ["type"] = "skipped" };
        if (reason is null)
        {
            json["payload"] = new JsonObject { ["returnValue"] = true };
        }
        else
        {
            json["reason"] = reason;
        }

        return new LgMessage(json);
    }

    /// <summary>True for a placeholder created by <see cref="Skipped"/>.</summary>
    public bool IsSkipped => Type == "skipped";
}
