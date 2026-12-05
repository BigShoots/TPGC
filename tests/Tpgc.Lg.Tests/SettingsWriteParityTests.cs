using System.Text.Json.Nodes;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

/// <summary>Picture-settings writes shaped as the reference shapes them: white balance, current_app and panel light.</summary>
public class SettingsWriteParityTests
{
    private static readonly LgPictureScope CinemaScope = new() { TvInput = "hdmi2", PictureMode = "cinema", SignalMode = "sdr" };

    private static async Task<(FakeTv Tv, LgSession Session, LgTvClient Client)> OpenAsync(Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = "cinema", ["contrast"] = 85, ["backlight"] = 80, ["oledLight"] = 80 };
        configure?.Invoke(tv);
        var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var client = new LgTvClient(session) { PanelLightPollInterval = TimeSpan.FromMilliseconds(1) };
        return (tv, session, client);
    }

    /// <summary>A 2021 OLED: white balance only through the calibration 1D LUT.</summary>
    private static void AsC1(FakeTv tv)
    {
        tv.SystemInfo = new JsonObject { ["returnValue"] = true, ["modelName"] = "OLED65C1PUB" };
        tv.SoftwareInfo = new JsonObject { ["returnValue"] = true, ["product_name"] = "webOSTV 6.0", ["model_name"] = "HE_DTV_W21O_AFABATAA", ["major_ver"] = "03", ["minor_ver"] = "21.30" };
        tv.Hello["deviceOSReleaseVersion"] = "6.0.0";
    }

    private static JsonObject WhiteBalance(int red)
    {
        JsonArray Table(int first) => new(Enumerable.Range(0, 22).Select(i => (JsonNode?)JsonValue.Create(i == 0 ? first : 0)).ToArray());
        return new JsonObject
        {
            ["whiteBalanceMethod"] = "22",
            ["whiteBalanceIre"] = "2.5",
            ["whiteBalanceRed"] = Table(red),
            ["whiteBalanceGreen"] = Table(0),
            ["whiteBalanceBlue"] = Table(0),
        };
    }

    private static JsonObject LastWrite(FakeTv tv) => (JsonObject)tv.RequestsFor("ssap://settings/setSystemSettings").Last()["payload"]!;

    [Fact]
    public async Task A_white_balance_write_carries_the_active_picture_mode_inside_its_settings()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(WhiteBalance(3), CinemaScope);
        Assert.True(result.Accepted, result.Message);
        var payload = LastWrite(tv);
        Assert.Equal("cinema", LgJson.Text(payload["settings"]!["pictureMode"]));
        Assert.Equal("cinema", LgJson.Text(payload["dimension"]!["pictureMode"]));
        Assert.Equal("hdmi2", LgJson.Text(payload["dimension"]!["input"]));
    }

    [Fact]
    public async Task Other_writes_do_not_carry_the_picture_mode_in_their_settings()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.True((await client.SetPictureSettingsAsync(new JsonObject { ["contrast"] = 90 }, CinemaScope)).Accepted);
        Assert.False(((JsonObject)LastWrite(tv)["settings"]!).ContainsKey("pictureMode"));
    }

    [Fact]
    public async Task A_white_balance_write_outside_the_writable_modes_is_refused_without_sending()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(WhiteBalance(3), CinemaScope with { PictureMode = "vivid" });
        Assert.False(result.Accepted);
        Assert.Equal("non-writable-picture-mode", result.ErrorCode);
        Assert.Contains("Expert/ISF/Filmmaker/Cinema", result.Message);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
    }

    [Theory]
    [InlineData("expert1", "sdr", true)]
    [InlineData("filmMaker", "sdr", true)]
    [InlineData("hdrFilmMaker", "hdr10", true)]
    [InlineData("dolbyHdrCinema", "dv", true)]
    [InlineData("vivid", "sdr", false)]
    [InlineData("hdrVivid", "hdr10", false)]
    public void Writable_white_balance_modes_follow_the_reference_list(string mode, string signal, bool writable)
        => Assert.Equal(writable, LgTvClient.WhiteBalanceWritableMode(mode, null, signal));

    [Fact]
    public async Task A_partial_white_balance_write_on_a_1d_only_set_is_refused_without_sending()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        Assert.True(session.Generation.DdcOnlyWhiteBalance);
        // A full 22-point write becomes a 1D LUT upload (see DdcWhiteBalanceTests); one table alone cannot.
        var partial = WhiteBalance(3);
        partial.Remove("whiteBalanceMethod");
        var result = await client.SetPictureSettingsAsync(partial, CinemaScope);
        Assert.False(result.Accepted);
        Assert.Equal("ddc-only-white-balance", result.ErrorCode);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
        Assert.Empty(tv.RequestsFor("ssap://system.notifications/createAlert"));
    }

    [Fact]
    public async Task A_1d_only_set_is_not_asked_for_white_balance_colour_temperature_or_picture_mode()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        var errors = new Dictionary<string, string>();
        var values = await client.GetPictureSettingsAsync(["contrast", "pictureMode", "colorTemperature", "whiteBalanceRed", "adjustingLuminance"], CinemaScope, null, errors);
        Assert.Equal(85, (int)values["contrast"]!);
        var asked = tv.RequestsFor("ssap://settings/getSystemSettings").SelectMany(m => m["payload"]!["keys"]!.AsArray()).Select(LgJson.Text).Distinct().ToArray();
        Assert.Equal(["contrast"], asked);
        Assert.Contains("whiteBalanceRed", errors.Keys);
    }

    [Fact]
    public async Task A_key_whose_contract_asks_for_it_is_written_with_current_app()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var contracts = LgSettingContracts.For(session.Capabilities, ["truMotionMode", "contrast"], "sdr", "cinema");
        Assert.True(LgJson.IsTruthy((contracts["truMotionMode"].Control["write"] as JsonObject)?["current_app"]));
        Assert.True((await client.SetPictureSettingsAsync(new JsonObject { ["truMotionMode"] = "off" }, CinemaScope)).Accepted);
        Assert.True(LgJson.IsTruthy(LastWrite(tv)["current_app"]));

        Assert.True((await client.SetPictureSettingsAsync(new JsonObject { ["contrast"] = 90 }, CinemaScope)).Accepted);
        Assert.False(LastWrite(tv).ContainsKey("current_app"));
    }

    [Fact]
    public async Task A_panel_light_write_goes_first_without_a_dimension()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["oledLight"] = 60 }, CinemaScope, ["oledLight"]);
        Assert.True(result.Accepted);
        Assert.Equal(60, (int)result.Readback["oledLight"]!);
        var payload = LastWrite(tv);
        Assert.Equal("picture", LgJson.Text(payload["category"]));
        Assert.False(payload.ContainsKey("dimension"));
    }

    [Fact]
    public async Task A_refused_panel_light_write_takes_the_bridge_with_the_full_dimension_and_remembers_it()
    {
        var (tv, session, client) = await OpenAsync(t => t.SettingsWriteDenied = true);
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["oledLight"] = 55 }, CinemaScope, ["oledLight"]);
        Assert.True(result.Accepted, result.Message);
        Assert.Equal("luna.settings", result.Route);
        Assert.Equal(55, (int)result.Readback["oledLight"]!);
        Assert.Equal("luna-dimension", session.PanelLightRoute);
        var parameters = (JsonObject)tv.RequestsFor("ssap://system.notifications/createAlert").Single()["payload"]!["onclose"]!["params"]!;
        Assert.True(LgJson.ContentEquals(
            JsonNode.Parse("{\"category\":\"picture\",\"dimension\":{\"input\":\"hdmi2\",\"pictureMode\":\"cinema\",\"_3dStatus\":\"2d\"},\"settings\":{\"oledLight\":55}}"),
            parameters));
    }

    [Fact]
    public async Task A_panel_light_route_that_changes_nothing_is_passed_over_and_the_working_one_goes_first_next_time()
    {
        // The bridge acknowledges every write but only one without a dimension changes the panel light.
        var (tv, session, client) = await OpenAsync(t =>
        {
            t.SettingsWriteDenied = true;
            t.Handlers["ssap://system.notifications/closeAlert"] = _ =>
            {
                var create = t.Received.Last(m => LgJson.Text(m, "uri") == "ssap://system.notifications/createAlert");
                var parameters = (JsonObject)create["payload"]!["onclose"]!["params"]!;
                if (LgJson.Text(parameters, "category") == "picture" && !parameters.ContainsKey("dimension"))
                {
                    foreach (var pair in (JsonObject)parameters["settings"]!)
                    {
                        t.Settings["picture"][pair.Key] = pair.Value?.DeepClone();
                    }
                }

                return FakeTv.Ok();
            };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["oledLight"] = 40 }, CinemaScope, ["oledLight"]);
        Assert.True(result.Accepted, result.Message);
        Assert.Equal("luna-picture", session.PanelLightRoute);
        Assert.Equal(3, tv.RequestsFor("ssap://system.notifications/createAlert").Count());
        var polls = tv.Received.Count(m => LgJson.Text(m, "id").Contains("get_panel_light_after_fallback_", StringComparison.Ordinal));
        Assert.Equal(2 * client.PanelLightRoutePolls + 1, polls);

        var again = await client.SetPictureSettingsAsync(new JsonObject { ["oledLight"] = 45 }, CinemaScope, ["oledLight"]);
        Assert.True(again.Accepted, again.Message);
        Assert.Equal(4, tv.RequestsFor("ssap://system.notifications/createAlert").Count());
    }

    [Fact]
    public async Task A_panel_light_write_no_route_applies_is_refused()
    {
        var (tv, session, client) = await OpenAsync(t =>
        {
            t.SettingsWriteDenied = true;
            t.Handlers["ssap://system.notifications/closeAlert"] = _ => FakeTv.Ok();
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["oledLight"] = 40 }, CinemaScope, ["oledLight"]);
        Assert.False(result.Accepted);
        Assert.Equal("panel-light-rejected", result.ErrorCode);
        Assert.Contains("stayed at oledLight=80", result.Message);
        Assert.Equal(string.Empty, session.PanelLightRoute);
    }

    [Fact]
    public async Task A_panel_light_readback_also_reads_the_plain_active_scope()
    {
        // A read in the write's dimension keeps the old value; the plain active read shows the new one.
        var (tv, session, client) = await OpenAsync(t =>
        {
            t.SettingsWriteDenied = true;
            t.Handlers["ssap://settings/getSystemSettings"] = m =>
            {
                var payload = (JsonObject)m["payload"]!;
                var settings = new JsonObject();
                foreach (var key in payload["keys"]!.AsArray().Select(LgJson.Text))
                {
                    if (t.Settings["picture"][key] is { } value)
                    {
                        settings[key] = payload.ContainsKey("dimension") && key == "oledLight" ? JsonValue.Create(80) : value.DeepClone();
                    }
                }

                return FakeTv.Ok(new JsonObject { ["settings"] = settings });
            };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["oledLight"] = 52 }, CinemaScope, ["oledLight"]);
        Assert.True(result.Accepted, result.Message);
        Assert.Equal(52, (int)result.Readback["oledLight"]!);
        var reads = tv.RequestsFor("ssap://settings/getSystemSettings").Where(m => LgJson.Text(m, "id").Contains("get_picture_panel_light_after_", StringComparison.Ordinal)).ToArray();
        Assert.Contains(reads, m => ((JsonObject)m["payload"]!).ContainsKey("dimension"));
        Assert.Contains(reads, m => !((JsonObject)m["payload"]!).ContainsKey("dimension"));
    }
}
