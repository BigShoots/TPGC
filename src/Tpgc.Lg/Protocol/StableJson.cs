using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tpgc.Lg.Protocol;

/// <summary>
/// Writes JSON in one fixed form (keys sorted, no white space, numbers in
/// their shortest 15-digit form) so that a document always hashes to the
/// same value. The form matches the one the Raspberry Pi product hashes, so a
/// capability profile has the same fingerprint in both applications.
/// </summary>
public static class StableJson
{
    /// <summary>Returns the stable text of a JSON node.</summary>
    public static string Encode(JsonNode? node)
    {
        var builder = new StringBuilder();
        Write(builder, node);
        return builder.ToString();
    }

    /// <summary>
    /// Formats a number the way C's <c>%.15g</c> does: at most fifteen
    /// significant digits, trailing zeros removed, and scientific notation
    /// only when the exponent is below -4 or at least 15.
    /// </summary>
    public static string FormatGeneral15(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "inf" : "-inf";
        }

        if (value == 0)
        {
            return double.IsNegative(value) ? "-0" : "0";
        }

        // "E14" gives exactly fifteen significant digits and the decimal exponent.
        var scientific = value.ToString("E14", CultureInfo.InvariantCulture);
        var exponentIndex = scientific.IndexOf('E');
        var exponent = int.Parse(scientific[(exponentIndex + 1)..], CultureInfo.InvariantCulture);
        var mantissa = scientific[..exponentIndex];
        var negative = mantissa.StartsWith('-');
        var digits = mantissa.Replace("-", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal);

        var builder = new StringBuilder();
        if (negative)
        {
            builder.Append('-');
        }

        if (exponent < -4 || exponent >= 15)
        {
            var trimmed = digits.TrimEnd('0');
            builder.Append(trimmed[0]);
            if (trimmed.Length > 1)
            {
                builder.Append('.').Append(trimmed, 1, trimmed.Length - 1);
            }

            builder.Append('e').Append(exponent < 0 ? '-' : '+');
            builder.Append(Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        if (exponent >= 0)
        {
            var integerDigits = exponent + 1;
            builder.Append(digits, 0, integerDigits);
            var fraction = digits[integerDigits..].TrimEnd('0');
            if (fraction.Length != 0)
            {
                builder.Append('.').Append(fraction);
            }
        }
        else
        {
            builder.Append("0.");
            builder.Append('0', -exponent - 1);
            builder.Append(digits.TrimEnd('0'));
        }

        return builder.ToString();
    }

    private static void Write(StringBuilder builder, JsonNode? node)
    {
        switch (node)
        {
            case null:
                builder.Append("null");
                return;
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var pair in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    WriteString(builder, pair.Key);
                    builder.Append(':');
                    Write(builder, pair.Value);
                }

                builder.Append('}');
                return;
            case JsonArray array:
                builder.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i != 0)
                    {
                        builder.Append(',');
                    }

                    Write(builder, array[i]);
                }

                builder.Append(']');
                return;
        }

        var value = (JsonValue)node;
        switch (value.GetValueKind())
        {
            case JsonValueKind.String:
                WriteString(builder, value.GetValue<string>());
                break;
            case JsonValueKind.True:
                builder.Append("true");
                break;
            case JsonValueKind.False:
                builder.Append("false");
                break;
            case JsonValueKind.Number:
                WriteNumber(builder, value.ToJsonString());
                break;
            default:
                builder.Append("null");
                break;
        }
    }

    private static void WriteNumber(StringBuilder builder, string token)
    {
        var isIntegerSyntax = token.IndexOfAny(new[] { '.', 'e', 'E' }) < 0;
        if (isIntegerSyntax && long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            builder.Append(integer.ToString(CultureInfo.InvariantCulture));
            return;
        }

        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            builder.Append(FormatGeneral15(number));
            return;
        }

        builder.Append(token);
    }

    private static void WriteString(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                default:
                    if (c < 0x20 || c == 0x7f)
                    {
                        builder.Append("\\u00").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}
