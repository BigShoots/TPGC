using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Capabilities;

/// <summary>The outcome of checking a setting value against its declared schema.</summary>
/// <param name="IsValid">True when the value fits the schema.</param>
/// <param name="Value">The value in its canonical form (for example an enum alias replaced by its real name).</param>
/// <param name="Error">Why the value was refused, or null.</param>
public readonly record struct LgNormalizedValue(bool IsValid, JsonNode? Value, string? Error);

/// <summary>
/// Validates and compares picture-setting values using the value schema and
/// the comparison rule a control declares in the capability database.
/// </summary>
public static partial class LgSettingValues
{
    /// <summary>
    /// Checks a value against a control's <c>value_schema</c> and returns it
    /// in canonical form.
    /// </summary>
    /// <param name="contract">The control entry from the capability data.</param>
    /// <param name="value">The value to check.</param>
    /// <param name="observed">For legacy map-valued settings, the map last read from the TV, so its other entries are kept.</param>
    public static LgNormalizedValue Normalize(JsonObject? contract, JsonNode? value, JsonNode? observed = null)
    {
        if (contract is null)
        {
            return new LgNormalizedValue(false, null, "setting contract is missing");
        }

        var schema = contract["value_schema"] as JsonObject ?? new JsonObject();
        var type = LgJson.TextIfSet(schema, "type") is { Length: > 0 } declared ? declared : "unknown";
        switch (type)
        {
            case "unknown":
                return new LgNormalizedValue(true, value?.DeepClone(), null);

            case "string":
                if (!IsScalar(value))
                {
                    return new LgNormalizedValue(false, null, "value must be a string");
                }

                var text = LgJson.Text(value);
                return text.Length < LgJson.Int(schema["minimum_length"])
                    ? new LgNormalizedValue(false, null, "value is too short")
                    : new LgNormalizedValue(true, text, null);

            case "integer":
            case "integer_or_string_integer":
            case "number":
            {
                var number = Number(value);
                if (number is null || (type != "number" && Math.Truncate(number.Value) != number.Value))
                {
                    return new LgNormalizedValue(false, null, "value must be numeric and match the declared type");
                }

                var range = RangeError(schema, number.Value, "value");
                if (range is not null)
                {
                    return new LgNormalizedValue(false, null, range);
                }

                return new LgNormalizedValue(true, type == "number" ? JsonValue.Create(number.Value) : JsonValue.Create((long)number.Value), null);
            }

            case "enum":
            {
                var canonical = CanonicalEnum(schema, value);
                return canonical is null
                    ? new LgNormalizedValue(false, null, "value is not in the supported enum")
                    : new LgNormalizedValue(true, canonical, null);
            }

            case "integer_or_enum":
            {
                var number = Number(value);
                if (number is not null && Math.Truncate(number.Value) == number.Value)
                {
                    var range = RangeError(schema, number.Value, "value");
                    return range is not null
                        ? new LgNormalizedValue(false, null, range)
                        : new LgNormalizedValue(true, (long)number.Value, null);
                }

                var canonical = CanonicalEnum(schema, value);
                return canonical is null
                    ? new LgNormalizedValue(false, null, "value is neither a valid integer nor enum value")
                    : new LgNormalizedValue(true, canonical, null);
            }

            case "integer_or_array" when value is not JsonArray:
                return Normalize(WithSchemaType(contract, schema, "integer"), value);

            case "integer_array":
            case "numeric_array":
            case "integer_or_array":
            {
                if (value is not JsonArray array)
                {
                    return new LgNormalizedValue(false, null, "value must be an array");
                }

                if (LgJson.TryNumber(schema["minimum_items"], out var minimumItems) && array.Count < minimumItems)
                {
                    return new LgNormalizedValue(false, null, "array has too few items");
                }

                if (LgJson.TryNumber(schema["maximum_items"], out var maximumItems) && array.Count > maximumItems)
                {
                    return new LgNormalizedValue(false, null, "array has too many items");
                }

                var normalized = new JsonArray();
                foreach (var item in array)
                {
                    var number = Number(item);
                    if (number is null || (type != "numeric_array" && Math.Truncate(number.Value) != number.Value))
                    {
                        return new LgNormalizedValue(false, null, "array item does not match the declared numeric type");
                    }

                    var range = RangeError(schema, number.Value, "array item");
                    if (range is not null)
                    {
                        return new LgNormalizedValue(false, null, range);
                    }

                    normalized.Add(type == "numeric_array" ? JsonValue.Create(number.Value) : JsonValue.Create((long)number.Value));
                }

                return new LgNormalizedValue(true, normalized, null);
            }

            case "enum_or_legacy_map":
                return NormalizeLegacyMap(schema, value, observed);

            default:
                return new LgNormalizedValue(false, null, $"unsupported value schema type {type}");
        }
    }

    /// <summary>
    /// Decides whether the value read back from the TV matches the value that
    /// was written, using the control's <c>verify.comparator</c> rule
    /// (scalar, numeric with tolerance, enum, numeric array, picture-mode
    /// names that mean the same mode, and so on).
    /// </summary>
    public static bool Agree(JsonObject? contract, JsonNode? expected, JsonNode? observed)
    {
        if (contract is null || observed is null)
        {
            return false;
        }

        var verify = contract["verify"] as JsonObject;
        var comparator = LgJson.TextIfSet(verify, "comparator") is { Length: > 0 } declared ? declared : "scalar";
        if (comparator == "enum_or_active_legacy_map")
        {
            expected = ActiveLegacyValue(expected);
            observed = ActiveLegacyValue(observed);
        }

        var tolerance = LgJson.TryNumber(verify?["tolerance"], out var declaredTolerance) ? declaredTolerance : 0;
        if (comparator == "numeric_or_array" && expected is not JsonArray)
        {
            comparator = "numeric";
        }

        switch (comparator)
        {
            case "numeric":
            {
                var left = Number(expected);
                var right = Number(observed);
                return left is not null && right is not null && Math.Abs(left.Value - right.Value) <= tolerance;
            }

            case "numeric_array":
            case "numeric_or_array":
            {
                if (expected is not JsonArray expectedArray || observed is not JsonArray observedArray || expectedArray.Count != observedArray.Count)
                {
                    return false;
                }

                for (var i = 0; i < expectedArray.Count; i++)
                {
                    var left = Number(expectedArray[i]);
                    var right = Number(observedArray[i]);
                    if (left is null || right is null || Math.Abs(left.Value - right.Value) > tolerance)
                    {
                        return false;
                    }
                }

                return true;
            }

            case "enum":
            case "enum_or_active_legacy_map":
            {
                var schema = contract["value_schema"] as JsonObject ?? new JsonObject();
                var left = CanonicalEnum(schema, expected);
                var right = CanonicalEnum(schema, observed);
                return left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
            }

            case "picture_mode_semantic":
            {
                if (!IsScalar(expected) || !IsScalar(observed))
                {
                    return false;
                }

                var left = SemanticPictureMode(LgJson.TextIfSet(expected));
                var right = SemanticPictureMode(LgJson.TextIfSet(observed));
                return left.Length != 0 && left == right;
            }
        }

        if (expected is JsonObject or JsonArray || observed is JsonObject or JsonArray)
        {
            return StableJson.Encode(expected) == StableJson.Encode(observed);
        }

        return expected is not null && LgJson.Text(expected) == LgJson.Text(observed);
    }

    private static LgNormalizedValue NormalizeLegacyMap(JsonObject schema, JsonNode? value, JsonNode? observed)
    {
        var mapKeys = (schema["map_keys"] as JsonArray ?? new JsonArray()).Select(k => LgJson.Text(k)).ToList();
        if (value is JsonObject map)
        {
            foreach (var key in mapKeys)
            {
                if (!map.ContainsKey(key))
                {
                    return new LgNormalizedValue(false, null, $"legacy map is missing {key}");
                }
            }

            foreach (var pair in map)
            {
                if (!mapKeys.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    return new LgNormalizedValue(false, null, $"legacy map contains unexpected key {pair.Key}");
                }
            }

            var normalized = new JsonObject();
            foreach (var key in mapKeys)
            {
                var entry = CanonicalEnum(schema, map[key]);
                if (entry is null)
                {
                    return new LgNormalizedValue(false, null, $"legacy map value for {key} is invalid");
                }

                normalized[key] = entry;
            }

            return new LgNormalizedValue(true, normalized, null);
        }

        var canonical = CanonicalEnum(schema, value);
        if (canonical is null)
        {
            return new LgNormalizedValue(false, null, "value is not a supported range token");
        }

        if (observed is JsonObject observedMap && schema["map_keys"] is JsonArray)
        {
            var preserved = (JsonObject)observedMap.DeepClone();
            foreach (var key in mapKeys)
            {
                if (!preserved.ContainsKey(key))
                {
                    return new LgNormalizedValue(false, null, $"observed legacy map is missing {key}");
                }
            }

            preserved["unknown"] = canonical;
            return new LgNormalizedValue(true, preserved, null);
        }

        return new LgNormalizedValue(true, canonical, null);
    }

    private static JsonObject WithSchemaType(JsonObject contract, JsonObject schema, string type)
    {
        var copy = (JsonObject)contract.DeepClone();
        var schemaCopy = (JsonObject)schema.DeepClone();
        schemaCopy["type"] = type;
        copy["value_schema"] = schemaCopy;
        return copy;
    }

    private static string? RangeError(JsonObject schema, double number, string subject)
    {
        if (LgJson.TryNumber(schema["minimum"], out var minimum) && number < minimum)
        {
            return $"{subject} is below {LgJson.Text(schema["minimum"])}";
        }

        if (LgJson.TryNumber(schema["maximum"], out var maximum) && number > maximum)
        {
            return $"{subject} is above {LgJson.Text(schema["maximum"])}";
        }

        return null;
    }

    private static string? CanonicalEnum(JsonObject schema, JsonNode? value)
    {
        if (value is not JsonValue scalar || scalar.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number))
        {
            return null;
        }

        var text = LgJson.Text(scalar).Trim();
        if (schema["aliases"] is JsonObject aliases)
        {
            foreach (var alias in aliases)
            {
                if (string.Equals(alias.Key, text, StringComparison.OrdinalIgnoreCase))
                {
                    text = LgJson.Text(alias.Value);
                    break;
                }
            }
        }

        foreach (var known in schema["known_values"] as JsonArray ?? new JsonArray())
        {
            var name = LgJson.Text(known);
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return LgJson.IsTruthy(schema["extensible"]) ? text : null;
    }

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        switch (value.GetValueKind())
        {
            case JsonValueKind.Number:
                return LgJson.TryNumber(value, out var number) && double.IsFinite(number) ? number : null;
            case JsonValueKind.String:
                var text = value.GetValue<string>();
                return PlainNumberRegex().IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            default:
                return null;
        }
    }

    private static bool IsScalar(JsonNode? node)
        => node is JsonValue value && value.GetValueKind() is JsonValueKind.String or JsonValueKind.Number;

    private static JsonNode? ActiveLegacyValue(JsonNode? value)
        => value is JsonObject map && map.ContainsKey("unknown") ? map["unknown"] : value;

    private static string SemanticPictureMode(string name)
    {
        var mode = NonAlphanumericRegex().Replace(name.ToLowerInvariant(), string.Empty);
        mode = mode switch
        {
            "technicolor" or "technicolorexpert" => "expert",
            "filmmakermode" => "filmmaker",
            _ => mode,
        };
        if (mode.StartsWith("dolbyvision", StringComparison.Ordinal))
        {
            mode = "dolbyhdr" + mode["dolbyvision".Length..];
        }

        if (DolbyDarkRegex().IsMatch(mode))
        {
            mode = "dolbyhdrcinema";
        }

        return mode switch
        {
            "dolbyhdrcinemahome" => "dolbyhdrcinemabright",
            "standard" => "normal",
            _ => mode,
        };
    }

    [GeneratedRegex(@"^[-+]?(?:\d+(?:\.\d*)?|\.\d+)$")]
    private static partial Regex PlainNumberRegex();

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NonAlphanumericRegex();

    [GeneratedRegex(@"^dolbyhdr(?:filmmaker(?:mode)?|cinemadark)$")]
    private static partial Regex DolbyDarkRegex();
}
