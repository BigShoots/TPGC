using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tpgc.Lg.Protocol;

/// <summary>
/// Small helpers for reading loosely typed webOS JSON. A webOS TV is not
/// consistent about types (a flag may arrive as a boolean, a number or a
/// string), so every read goes through these helpers rather than a strict
/// typed model.
/// </summary>
public static class LgJson
{
    /// <summary>Serializer options used for everything sent to the TV: compact, no escaping of non-ASCII text.</summary>
    public static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>Returns the node as an object, or null when it is missing or another kind of value.</summary>
    public static JsonObject? AsObjectOrNull(JsonNode? node) => node as JsonObject;

    /// <summary>Returns the node as an array, or null when it is missing or another kind of value.</summary>
    public static JsonArray? AsArrayOrNull(JsonNode? node) => node as JsonArray;

    /// <summary>
    /// Returns the text of a scalar value. Objects, arrays, null and missing
    /// values give an empty string; booleans give "true"/"false"; numbers give
    /// their JSON text.
    /// </summary>
    public static string Text(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return string.Empty;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                return value.GetValue<string>();
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.Number:
                return value.ToJsonString();
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Returns the text of a scalar value only when the value counts as "set":
    /// an empty string, the string "0", the number zero, false, null and
    /// missing values all give an empty string. Used where the TV may omit a
    /// field or send a placeholder.
    /// </summary>
    public static string TextIfSet(JsonNode? node) => IsTruthy(node) ? Text(node) : string.Empty;

    /// <summary>Reads a property of an object as text, or an empty string when the object or property is missing.</summary>
    public static string Text(JsonObject? obj, string property) => obj is null ? string.Empty : Text(obj[property]);

    /// <summary>Reads a property of an object using <see cref="TextIfSet(JsonNode?)"/>.</summary>
    public static string TextIfSet(JsonObject? obj, string property) => obj is null ? string.Empty : TextIfSet(obj[property]);

    /// <summary>
    /// Decides whether a loosely typed value means "yes". False, null, zero,
    /// an empty string and the string "0" mean no; everything else, including
    /// any object or array, means yes.
    /// </summary>
    public static bool IsTruthy(JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }

        if (node is not JsonValue value)
        {
            return true;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return false;
            case JsonValueKind.String:
                var text = value.GetValue<string>();
                return text.Length != 0 && text != "0";
            case JsonValueKind.Number:
                return TryNumber(value, out var number) && number != 0;
            default:
                return true;
        }
    }

    /// <summary>Reads a number from a JSON number or from a string that holds a plain decimal number.</summary>
    public static bool TryNumber(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value)
        {
            return false;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.Number:
                return double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            case JsonValueKind.String:
                return double.TryParse(value.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            default:
                return false;
        }
    }

    /// <summary>Reads an integer, returning the fallback when the value is missing or not numeric.</summary>
    public static int Int(JsonNode? node, int fallback = 0)
        => TryNumber(node, out var number) && !double.IsNaN(number) && !double.IsInfinity(number) ? (int)number : fallback;

    /// <summary>Makes an independent copy of a JSON node so it can be attached to another document.</summary>
    public static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

    /// <summary>Makes an independent copy of a JSON object, or a new empty object when the source is null.</summary>
    public static JsonObject CloneObject(JsonObject? obj) => obj is null ? new JsonObject() : (JsonObject)obj.DeepClone();

    /// <summary>Parses text as a JSON object. Returns null when the text is not valid JSON or is not an object.</summary>
    public static JsonObject? ParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a node as JSON with object keys in ordinal order, so two
    /// documents with the same content always produce the same text.
    /// </summary>
    public static string Canonical(JsonNode? node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            WriteCanonical(writer, node);
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(pair.Key);
                    WriteCanonical(writer, pair.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array)
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }

    /// <summary>
    /// Compares two JSON documents by content: object key order is ignored and
    /// numbers are compared by value (so 1 equals 1.0).
    /// </summary>
    public static bool ContentEquals(JsonNode? left, JsonNode? right)
    {
        if (left is null || right is null)
        {
            return IsNull(left) && IsNull(right);
        }

        if (left is JsonObject leftObject)
        {
            if (right is not JsonObject rightObject || leftObject.Count != rightObject.Count)
            {
                return false;
            }

            foreach (var pair in leftObject)
            {
                if (!rightObject.TryGetPropertyValue(pair.Key, out var other) || !ContentEquals(pair.Value, other))
                {
                    return false;
                }
            }

            return true;
        }

        if (left is JsonArray leftArray)
        {
            if (right is not JsonArray rightArray || leftArray.Count != rightArray.Count)
            {
                return false;
            }

            for (var i = 0; i < leftArray.Count; i++)
            {
                if (!ContentEquals(leftArray[i], rightArray[i]))
                {
                    return false;
                }
            }

            return true;
        }

        if (right is not JsonValue rightValue || left is not JsonValue leftValue)
        {
            return false;
        }

        var leftKind = leftValue.GetValueKind();
        var rightKind = rightValue.GetValueKind();
        if (leftKind != rightKind)
        {
            return false;
        }

        if (leftKind == JsonValueKind.Number)
        {
            return TryNumber(leftValue, out var a) && TryNumber(rightValue, out var b) && a.Equals(b);
        }

        return leftKind != JsonValueKind.String || leftValue.GetValue<string>() == rightValue.GetValue<string>();
    }

    private static bool IsNull(JsonNode? node)
        => node is null || (node is JsonValue value && value.GetValueKind() == JsonValueKind.Null);
}
