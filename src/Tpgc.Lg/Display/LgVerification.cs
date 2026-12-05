using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Display;

/// <summary>One setting of a Verify this TV scan.</summary>
/// <param name="Key">The API key.</param>
/// <param name="Readable">True when the TV returned a value.</param>
/// <param name="Evidence">What the scan and this session's writes show about the setting in this context.</param>
public sealed record LgVerificationRow(string Key, bool Readable, string Evidence);

/// <summary>
/// The read-only Verify this TV scan: which settings to ask for and how to describe what is known
/// about each in the current input and picture mode. Nothing here writes to the TV.
/// </summary>
public static partial class LgVerification
{
    /// <summary>At most this many keys are scanned beyond the display-control grid.</summary>
    public const int MaxScanKeys = 128;

    /// <summary>Keys asked for per read.</summary>
    public const int BatchSize = 10;

    private static readonly string[] PanelKeys = ["backlight", "oledLight", "oledPixelBrightness"];

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,80}$")]
    private static partial Regex KeyPattern();

    /// <summary>The grid keys, the profile's public read keys and every declared control's wire key.</summary>
    public static IReadOnlyList<string> ScanKeys(LgCapabilityProfile profile) =>
        ScanKeys(profile.Data["settings"] as JsonObject);

    /// <summary>The scan keys from the settings block of a capability profile.</summary>
    public static IReadOnlyList<string> ScanKeys(JsonObject? settings)
    {
        var keys = new List<string>(LgDisplayControls.Keys);
        if (((settings?["public_routes"] as JsonObject)?["read"] as JsonObject)?["picture_keys"] is JsonArray readKeys)
            keys.AddRange(readKeys.Select(k => LgJson.Text(k)));
        if (settings?["controls"] is JsonObject controls)
            foreach (var pair in controls)
                keys.Add(LgJson.TextIfSet(pair.Value as JsonObject, "wire_key") is { Length: > 0 } wire ? wire : pair.Key);
        return keys.Where(k => KeyPattern().IsMatch(k)).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The evidence line for a key, in the order the PGenerator+ report decides it.</summary>
    /// <param name="key">The API key.</param>
    /// <param name="values">The values the TV returned.</param>
    /// <param name="contracts">The contracts for the current signal and picture mode.</param>
    /// <param name="panelLight">The panel-light binding, when the TV has one.</param>
    /// <param name="verifiedWrites">Keys this session changed and confirmed by readback.</param>
    /// <param name="restored">Keys this session changed, confirmed and restored (the panel-light test).</param>
    /// <param name="restoreFailed">Keys whose restoration could not be confirmed.</param>
    public static string Evidence(string key, JsonObject values, IReadOnlyDictionary<string, LgSettingContract> contracts, LgPanelLightBinding? panelLight,
        IReadOnlySet<string>? verifiedWrites = null, IReadOnlySet<string>? restored = null, IReadOnlySet<string>? restoreFailed = null)
    {
        contracts.TryGetValue(key, out var c);
        var present = values[key] is not null;
        if (panelLight is { WireKey.Length: > 0 } binding && PanelKeys.Contains(key) && key != binding.WireKey && !present)
            return "Alternate API name; uses " + binding.WireKey;
        if (c?.WriteDecision == "not_applicable" || c?.ReadDecision == "not_applicable") return "Not applicable to this signal";
        if (c?.Availability == "unsupported") return "Not offered by this TV";
        if (c?.Availability == "hidden_in_mode") return "Refused by this TV in this picture mode";
        if (c?.Availability == "read_only" && present) return "Readable; this TV refuses changes";
        if (restoreFailed?.Contains(key) == true) return "Restoration needs attention";
        if (!present) return "No value returned; write unverified";
        if (c?.WriteDecision == "blocked") return "Readable; write blocked by profile";
        if (restored?.Contains(key) == true) return "Write + restoration verified";
        if (verifiedWrites?.Contains(key) == true) return "Write verified by readback";
        if (c?.Availability == "available") return "Readable; writes proved on this TV model in this mode";
        return "Readable; write unverified";
    }

    /// <summary>"N readable · N write-verified · N API keys checked."</summary>
    public static string Summary(IReadOnlyCollection<LgVerificationRow> rows) =>
        $"{rows.Count(r => r.Readable)} readable · {rows.Count(r => r.Evidence.StartsWith("Write", StringComparison.Ordinal))} write-verified · {rows.Count} API keys checked. Read success alone does not prove write support.";
}
