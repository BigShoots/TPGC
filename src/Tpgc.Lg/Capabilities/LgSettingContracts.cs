using System.Text.Json.Nodes;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Capabilities;

/// <summary>
/// What the capability database says about one picture setting in one TV
/// context (signal and picture mode): whether it applies, whether the TV
/// offers it, how its value is shaped, and whether it may be read or written.
/// </summary>
public sealed record LgSettingContract
{
    /// <summary>The key that was asked about.</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>The name the TV's settings service uses for it.</summary>
    public string WireKey { get; init; } = string.Empty;

    /// <summary>True when the database declares the control; false for a generic stand-in contract.</summary>
    public bool Declared { get; init; }

    /// <summary>"available", "unverified", "read_only", "hidden_in_mode", "not_applicable" or "unsupported".</summary>
    public string Availability { get; init; } = "unverified";

    /// <summary>True when the control should not be offered at all in this context.</summary>
    public bool Hidden { get; init; }

    /// <summary>True when the control applies to the context's signal.</summary>
    public bool AppliesToSignal { get; init; } = true;

    /// <summary>The route state for reads, for example "inventory", "unknown" or "unsupported".</summary>
    public string ReadState { get; init; } = "unknown";

    /// <summary>The route state for writes.</summary>
    public string WriteState { get; init; } = "unknown";

    /// <summary>"allowed", "probe_required", "blocked" or "not_applicable".</summary>
    public string ReadDecision { get; init; } = "probe_required";

    /// <summary>"allowed", "verified_readback_required", "preflight_and_verified_readback_required", "blocked" or "not_applicable".</summary>
    public string WriteDecision { get; init; } = "preflight_and_verified_readback_required";

    /// <summary>True when a write only counts once the TV reads the new value back.</summary>
    public bool RequireReadback { get; init; } = true;

    /// <summary>The control entry in the shape <see cref="LgSettingValues"/> expects (value_schema, verify, read, write).</summary>
    public JsonObject Control { get; init; } = new();

    /// <summary>The control's value schema.</summary>
    public JsonObject ValueSchema => Control["value_schema"] as JsonObject ?? new JsonObject { ["type"] = "unknown" };

    /// <summary>The schema type, for example "integer", "enum" or "unknown".</summary>
    public string SchemaType => LgJson.TextIfSet(ValueSchema, "type") is { Length: > 0 } type ? type : "unknown";

    /// <summary>True when the database or the context forbids writing the control.</summary>
    public bool WriteBlocked => WriteDecision is "blocked" or "not_applicable";
}

/// <summary>
/// Builds the setting contracts for a TV context from its capability profile.
/// </summary>
public static class LgSettingContracts
{
    /// <summary>
    /// Returns a contract for each key, in the context of a signal and
    /// picture mode. Keys the database does not declare get a generic
    /// contract that still requires a verified readback.
    /// </summary>
    /// <param name="profile">The TV's resolved capability profile.</param>
    /// <param name="keys">The setting keys to describe.</param>
    /// <param name="signalMode">"sdr", "hdr10", "hlg" or "dv", or empty when unknown.</param>
    /// <param name="pictureMode">The active picture mode, or empty.</param>
    public static IReadOnlyDictionary<string, LgSettingContract> For(LgCapabilityProfile profile, IEnumerable<string> keys, string? signalMode, string? pictureMode)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var signal = LgSignal.Normalize(signalMode);
        var mode = pictureMode ?? string.Empty;
        var settings = profile.Data["settings"] as JsonObject ?? new JsonObject();
        var controls = settings["controls"] as JsonObject ?? new JsonObject();
        var routes = settings["public_routes"] as JsonObject ?? new JsonObject();
        var (verifiedMode, hiddenInMode) = ModeAvailability(profile, settings, signal, mode);
        var oneDState = LgJson.TextIfSet((profile.Data["calibration"] as JsonObject)?["one_d_lut"] as JsonObject, "support_state") is { Length: > 0 } s ? s : "unknown";

        var result = new Dictionary<string, LgSettingContract>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (string.IsNullOrEmpty(key) || result.ContainsKey(key))
            {
                continue;
            }

            var declared = ControlFor(controls, key);
            var control = declared ?? new JsonObject
            {
                ["wire_key"] = key,
                ["category"] = "picture",
                ["value_schema"] = new JsonObject { ["type"] = "unknown" },
                ["read"] = new JsonObject { ["route"] = "ssap.settings" },
                ["write"] = new JsonObject { ["route"] = "ssap.settings", ["require_readback"] = true },
                ["verify"] = new JsonObject { ["comparator"] = "scalar" },
            };
            var wireKey = LgJson.TextIfSet(control, "wire_key") is { Length: > 0 } wk ? wk : key;
            var applies = true;
            if (signal.Length != 0 && control["signals"] is JsonArray signals && signals.Count != 0)
            {
                applies = signals.Any(n => string.Equals(LgJson.Text(n), signal, StringComparison.OrdinalIgnoreCase));
            }

            var readState = RouteState(routes["read"] as JsonObject, wireKey);
            var writeState = RouteState(routes["write"] as JsonObject, wireKey);
            var readRoute = LgJson.TextIfSet(control["read"] as JsonObject, "route") is { Length: > 0 } rr ? rr : "ssap.settings";
            var writeRoute = LgJson.TextIfSet(control["write"] as JsonObject, "route") is { Length: > 0 } wr ? wr : "ssap.settings";
            if (readRoute == "ddc_state" || writeRoute is "ddc_1d" or "transport_metadata")
            {
                readState = writeState = oneDState;
            }

            string readDecision = "probe_required", writeDecision = "preflight_and_verified_readback_required";
            if (!applies)
            {
                readDecision = writeDecision = "not_applicable";
            }
            else
            {
                if (readState == "unsupported")
                {
                    readDecision = "blocked";
                }

                if (writeState == "unsupported")
                {
                    writeDecision = "blocked";
                }
                else if (writeState == "inventory" || writeRoute is "ddc_1d" or "transport_metadata")
                {
                    writeDecision = "verified_readback_required";
                }
            }

            if (LgJson.TextIfSet(control["read"] as JsonObject, "support_state") == "unsupported")
            {
                readDecision = "blocked";
            }

            if (LgJson.TextIfSet(control["write"] as JsonObject, "support_state") == "unsupported" || !profile.LibraryValid)
            {
                writeDecision = "blocked";
            }

            var requireReadback = true;
            if (control["write"] is JsonObject write && write.ContainsKey("require_readback"))
            {
                requireReadback = LgJson.IsTruthy(write["require_readback"]);
            }

            string availability;
            if (readDecision == "blocked" && writeDecision == "blocked")
            {
                availability = "unsupported";
            }
            else if (!applies)
            {
                availability = "not_applicable";
            }
            else if (hiddenInMode.Contains(wireKey))
            {
                availability = "hidden_in_mode";
            }
            else if (writeDecision == "blocked")
            {
                availability = "read_only";
            }
            else
            {
                availability = verifiedMode ? "available" : "unverified";
            }

            if (availability == "hidden_in_mode")
            {
                writeDecision = "blocked";
            }

            result[key] = new LgSettingContract
            {
                Key = key,
                WireKey = wireKey,
                Declared = declared is not null,
                Availability = availability,
                Hidden = availability is "unsupported" or "hidden_in_mode" or "not_applicable",
                AppliesToSignal = applies,
                ReadState = readState,
                WriteState = writeState,
                ReadDecision = readDecision,
                WriteDecision = writeDecision,
                RequireReadback = requireReadback,
                Control = control,
            };
        }

        return result;
    }

    private static (bool VerifiedMode, HashSet<string> Hidden) ModeAvailability(LgCapabilityProfile profile, JsonObject settings, string signal, string mode)
    {
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (settings["mode_availability"] is not JsonObject table)
        {
            return (false, hidden);
        }

        var record = mode.Length != 0 ? profile.PictureModeRecord(mode, signal) : null;
        var token = record is null ? mode : LgJson.TextIfSet(record, "settings_value") is { Length: > 0 } sv ? sv : LgJson.Text(record, "value");
        var entry = (table["signals"] as JsonObject)?[signal] as JsonObject ?? new JsonObject();
        var verified = token.Length != 0 && (entry["modes"] as JsonArray ?? new JsonArray()).Any(n => string.Equals(LgJson.Text(n), token, StringComparison.OrdinalIgnoreCase));
        if ((entry["hidden"] as JsonObject)?[token] is JsonArray keys)
        {
            foreach (var key in keys)
            {
                hidden.Add(LgJson.Text(key));
            }
        }

        return (verified, hidden);
    }

    private static string RouteState(JsonObject? route, string wireKey)
    {
        if (route is null)
        {
            return "unknown";
        }

        var state = LgJson.TextIfSet(route, "support_state") is { Length: > 0 } s ? s : "unknown";
        if (state == "unsupported")
        {
            return state;
        }

        var listed = (route["picture_keys"] as JsonArray ?? new JsonArray()).Any(n => string.Equals(LgJson.Text(n), wireKey, StringComparison.OrdinalIgnoreCase));
        if (state == "firmware_inventory")
        {
            return listed ? "inventory" : "not_listed_in_firmware_inventory";
        }

        return listed ? (state == "unknown" ? "inventory" : state) : state;
    }

    private static JsonObject? ControlFor(JsonObject controls, string key)
    {
        if (controls[key] is JsonObject direct)
        {
            return (JsonObject)direct.DeepClone();
        }

        foreach (var pair in controls.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (pair.Value is not JsonObject control)
            {
                continue;
            }

            if (string.Equals(LgJson.Text(control, "wire_key"), key, StringComparison.OrdinalIgnoreCase)
                || (control["aliases"] as JsonArray ?? new JsonArray()).Any(a => string.Equals(LgJson.Text(a), key, StringComparison.OrdinalIgnoreCase)))
            {
                return (JsonObject)control.DeepClone();
            }
        }

        return null;
    }
}
