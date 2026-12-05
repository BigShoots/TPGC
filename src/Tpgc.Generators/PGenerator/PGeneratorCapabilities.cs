using System.Globalization;
using System.Text.Json;

namespace Tpgc.Generators.PGenerator;

/// <summary>The Dolby Vision block of the display's EDID, as a PGenerator reads it.</summary>
/// <param name="MaxNits">Peak luminance the display declares, in cd/m2.</param>
/// <param name="MinNits">Black level the display declares, in cd/m2.</param>
/// <param name="Interface">The interfaces the display declares, as text.</param>
/// <param name="LowLatency">True when the display declares Low Latency Dolby Vision.</param>
/// <param name="Standard">True when the display declares standard (display-led) Dolby Vision.</param>
public sealed record PGeneratorDvDisplay(double MaxNits, double MinNits, string Interface, bool LowLatency, bool Standard);

/// <summary>
/// What the display connected to a PGenerator accepts, read from its EDID. Used to offer
/// only the bit depths, pixel encodings and signal modes the display and the link can carry.
/// </summary>
public sealed record PGeneratorCapabilities
{
    /// <summary>Capabilities for a display whose EDID could not be read: everything is offered.</summary>
    public static PGeneratorCapabilities Unknown { get; } = new() { Known = false };

    /// <summary>False when the device could not read the EDID; nothing is filtered then.</summary>
    public bool Known { get; init; }

    /// <summary>The display accepts 10-bit deep colour.</summary>
    public bool DeepColor30 { get; init; }

    /// <summary>The display accepts 12-bit deep colour.</summary>
    public bool DeepColor36 { get; init; }

    /// <summary>Deep colour is also accepted in YCbCr 4:4:4.</summary>
    public bool DeepColorYcbcr444 { get; init; }

    /// <summary>Highest TMDS clock of the link, in MHz.</summary>
    public int MaxTmdsMhz { get; init; } = 340;

    /// <summary>The display accepts YCbCr 4:4:4.</summary>
    public bool Ycbcr444 { get; init; }

    /// <summary>The display accepts YCbCr 4:2:2.</summary>
    public bool Ycbcr422 { get; init; }

    /// <summary>The display accepts HDR10 (SMPTE ST 2084).</summary>
    public bool Hdr10 { get; init; }

    /// <summary>The display accepts HLG.</summary>
    public bool Hlg { get; init; }

    /// <summary>The display declares Dolby Vision.</summary>
    public bool DolbyVision { get; init; }

    /// <summary>The device's video driver can send Dolby Vision metadata.</summary>
    public bool DolbyVisionOutput { get; init; } = true;

    /// <summary>The display's Dolby Vision block, when it has one.</summary>
    public PGeneratorDvDisplay? DvDisplay { get; init; }

    /// <summary>Reads the device's capabilities reply.</summary>
    public static PGeneratorCapabilities FromJson(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return Unknown;
        bool Flag(string name) => json.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString() is "1" or "true"));
        bool FlagOr(string name, bool fallback) => json.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

        PGeneratorDvDisplay? dv = null;
        if (json.TryGetProperty("dv_vsvdb", out var block) && block.ValueKind == JsonValueKind.Object && !block.TryGetProperty("error", out _))
        {
            var max = Number(block, "max_nits");
            if (max > 0)
            {
                dv = new PGeneratorDvDisplay(max, Number(block, "min_nits"),
                    block.TryGetProperty("interface", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "",
                    BlockFlag(block, "low_latency"), BlockFlag(block, "standard"));
            }
        }

        var tmds = (int)Number(json, "max_tmds");
        return new PGeneratorCapabilities
        {
            Known = FlagOr("edid_decode_available", true) && FlagOr("edid_parsed", true),
            DeepColor30 = Flag("dc_30bit"),
            DeepColor36 = Flag("dc_36bit"),
            DeepColorYcbcr444 = Flag("dc_y444"),
            MaxTmdsMhz = tmds > 0 ? tmds : 340,
            Ycbcr444 = Flag("has_ycbcr444"),
            Ycbcr422 = Flag("has_ycbcr422"),
            Hdr10 = Flag("has_hdr_st2084"),
            Hlg = Flag("has_hdr_hlg"),
            DolbyVision = Flag("has_dv"),
            DolbyVisionOutput = FlagOr("kms_dovi_output_metadata", true),
            DvDisplay = dv,
        };
    }

    private static bool BlockFlag(JsonElement block, string name) =>
        block.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.GetDouble() != 0) || (v.ValueKind == JsonValueKind.String && v.GetString() is "1" or "true"));

    private static double Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
