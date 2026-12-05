using System.Text.Json.Nodes;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Display;
using Xunit;

namespace Tpgc.Lg.Tests;

public class VerificationTests
{
    [Fact]
    public void Scan_keys_join_the_grid_the_read_keys_and_wire_keys_without_duplicates_or_bad_names()
    {
        var settings = new JsonObject
        {
            ["public_routes"] = new JsonObject { ["read"] = new JsonObject { ["picture_keys"] = new JsonArray("contrast", "peakBrightness", "bad key!") } },
            ["controls"] = new JsonObject
            {
                ["panel_light"] = new JsonObject { ["wire_key"] = "oledLight" },
                ["motionProOled"] = new JsonObject(),
            },
        };
        var keys = LgVerification.ScanKeys(settings);
        Assert.StartsWith(LgDisplayControls.Keys[0], keys[0]);
        Assert.Contains("peakBrightness", keys);
        Assert.Contains("motionProOled", keys);
        Assert.DoesNotContain("bad key!", keys);
        Assert.DoesNotContain("panel_light", keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Single(keys, k => k == "contrast");
    }

    private static IReadOnlyDictionary<string, LgSettingContract> Contracts(params (string Key, string Availability, string Write)[] items) =>
        items.ToDictionary(i => i.Key, i => new LgSettingContract { Key = i.Key, WireKey = i.Key, Availability = i.Availability, WriteDecision = i.Write });

    [Fact]
    public void Evidence_follows_the_report_order()
    {
        var values = new JsonObject { ["contrast"] = 85, ["oledLight"] = 80, ["color"] = 50, ["sharpness"] = 10, ["gamma"] = "2.2", ["brightness"] = 50 };
        var contracts = Contracts(
            ("contrast", "available", "preflight"),
            ("hdrDynamicToneMapping", "not_applicable", "not_applicable"),
            ("motionEyeCare", "unsupported", "blocked"),
            ("truMotionMode", "hidden_in_mode", "preflight"),
            ("color", "read_only", "blocked"),
            ("sharpness", "unverified", "blocked"),
            ("gamma", "unverified", "preflight"),
            ("brightness", "unverified", "preflight"));
        var binding = new LgPanelLightBinding("oledLight", "OLED Pixel Brightness", true, true);
        string E(string key) => LgVerification.Evidence(key, values, contracts, binding,
            verifiedWrites: new HashSet<string> { "gamma" }, restored: new HashSet<string> { "oledLight" });
        Assert.Equal("Alternate API name; uses oledLight", E("backlight"));
        Assert.Equal("Not applicable to this signal", E("hdrDynamicToneMapping"));
        Assert.Equal("Not offered by this TV", E("motionEyeCare"));
        Assert.Equal("Refused by this TV in this picture mode", E("truMotionMode"));
        Assert.Equal("Readable; this TV refuses changes", E("color"));
        Assert.Equal("No value returned; write unverified", E("unknownKey"));
        Assert.Equal("Readable; write blocked by profile", E("sharpness"));
        Assert.Equal("Write + restoration verified", E("oledLight"));
        Assert.Equal("Write verified by readback", E("gamma"));
        Assert.Equal("Readable; writes proved on this TV model in this mode", E("contrast"));
        Assert.Equal("Readable; write unverified", E("brightness"));
    }

    [Fact]
    public void Summary_counts_readable_and_write_verified_rows()
    {
        var rows = new[]
        {
            new LgVerificationRow("a", true, "Write verified by readback"),
            new LgVerificationRow("b", true, "Readable; write unverified"),
            new LgVerificationRow("c", false, "Not offered by this TV"),
        };
        Assert.StartsWith("2 readable · 1 write-verified · 3 API keys checked.", LgVerification.Summary(rows));
    }
}
