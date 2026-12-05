using System.Text.Json.Nodes;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

/// <summary>Picture-mode selection as the reference does it: label checks and the 2021-or-older bridge ladder.</summary>
public class PictureModeParityTests
{
    private static async Task<(FakeTv Tv, LgSession Session, LgTvClient Client)> OpenAsync(Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = "cinema" };
        configure?.Invoke(tv);
        var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var client = new LgTvClient(session) { PictureModePollInterval = TimeSpan.FromMilliseconds(10), PictureModePolls = 3, BridgeSwitchSettle = TimeSpan.FromMilliseconds(1) };
        return (tv, session, client);
    }

    private static void AsC1(FakeTv tv)
    {
        tv.SystemInfo = new JsonObject { ["returnValue"] = true, ["modelName"] = "OLED65C1PUB" };
        tv.SoftwareInfo = new JsonObject { ["returnValue"] = true, ["product_name"] = "webOSTV 6.0", ["model_name"] = "HE_DTV_W21O_AFABATAA", ["major_ver"] = "03", ["minor_ver"] = "21.30" };
        tv.Hello["deviceOSReleaseVersion"] = "6.0.0";
    }

    private static string[] AlertTargets(FakeTv tv) => tv.RequestsFor("ssap://system.notifications/createAlert")
        .Select(m => LgJson.Text(m["payload"]!["onclose"]!["uri"]) + (((JsonObject)m["payload"]!["onclose"]!["params"]!).ContainsKey("dimension") ? " scoped" : string.Empty))
        .ToArray();

    [Fact]
    public async Task An_unknown_picture_mode_label_is_refused_and_nothing_is_sent()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var writes = tv.Received.Count;
        var result = await client.SelectPictureModeByLabelAsync("isf dark room", "hdmi2", "hdr10");
        Assert.False(result.Verified);
        Assert.Equal("unknown-picture-mode-label", result.ErrorCode);
        Assert.Contains("(hdr10)", result.Message);
        Assert.Contains("hdrCinema", result.Message);
        Assert.Equal(writes, tv.Received.Count);

        var nonsense = await client.SelectPictureModeByLabelAsync("not a mode", "hdmi2", "");
        Assert.Equal("unknown-picture-mode-label", nonsense.ErrorCode);
        Assert.Equal(writes, tv.Received.Count);
    }

    [Fact]
    public async Task A_known_label_is_resolved_to_the_settings_value_before_it_is_sent()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SelectPictureModeByLabelAsync("Filmmaker Mode", "hdmi2", "sdr");
        Assert.True(result.Verified, result.Message);
        Assert.Equal("filmMaker", LgJson.Text(tv.RequestsFor("ssap://settings/setSystemSettings").Single()["payload"]!["settings"]!["pictureMode"]));
    }

    [Fact]
    public async Task A_2021_set_switches_through_the_palm_bridge_and_verifies_when_it_can()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SelectPictureModeAsync("expert1", "hdmi2", "sdr");
        Assert.True(result.Verified, result.Message);
        Assert.True(result.Switched);
        Assert.Equal("palm-bridge", result.Route);
        Assert.Equal(["palm://com.webos.settingsservice/setSystemSettings"], AlertTargets(tv));
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
    }

    [Fact]
    public async Task A_2021_set_that_cannot_report_its_mode_counts_an_accepted_switch_as_unverified_not_failed()
    {
        var (tv, session, client) = await OpenAsync(t =>
        {
            AsC1(t);
            t.PictureModeReadable = false;
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SelectPictureModeAsync("expert1", "hdmi2", "sdr");
        Assert.False(result.Verified);
        Assert.True(result.Switched);
        Assert.True(result.ManualConfirmationRequired);
        Assert.Equal(string.Empty, result.ErrorCode);
        Assert.Contains("Confirm the mode on the TV", result.Message);
        Assert.Single(AlertTargets(tv));
    }

    [Fact]
    public async Task A_2021_set_tries_palm_then_luna_then_the_input_scoped_forms()
    {
        var (tv, session, client) = await OpenAsync(t =>
        {
            AsC1(t);
            t.Handlers["ssap://system.notifications/createAlert"] = m =>
            {
                var scoped = ((JsonObject)m["payload"]!["onclose"]!["params"]!).ContainsKey("dimension");
                var luna = LgJson.Text(m["payload"]!["onclose"]!["uri"]).StartsWith("luna://", StringComparison.Ordinal);
                return scoped && luna ? FakeTv.Ok(new JsonObject { ["alertId"] = "com.webos.service.apiadapter-77-1" }) : FakeTv.Error("500 Application error");
            };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SelectPictureModeAsync("expert1", "hdmi2", "sdr");
        Assert.True(result.Switched, result.Message);
        Assert.Equal("luna-bridge-scoped", result.Route);
        Assert.Equal(["palm-bridge", "luna-bridge", "palm-bridge-scoped", "luna-bridge-scoped"], result.Attempts.Select(a => a.Route));
        Assert.Equal(
            [
                "palm://com.webos.settingsservice/setSystemSettings",
                "luna://com.webos.settingsservice/setSystemSettings",
                "palm://com.webos.settingsservice/setSystemSettings scoped",
                "luna://com.webos.settingsservice/setSystemSettings scoped",
            ],
            AlertTargets(tv));
        var scopedParams = (JsonObject)tv.RequestsFor("ssap://system.notifications/createAlert").Last()["payload"]!["onclose"]!["params"]!;
        Assert.True(LgJson.ContentEquals(
            JsonNode.Parse("{\"category\":\"picture\",\"settings\":{\"pictureMode\":\"expert1\"},\"current_app\":true,\"dimension\":{\"input\":\"hdmi2\",\"_3dStatus\":\"2d\"}}"),
            scopedParams));
    }

    [Fact]
    public async Task A_2021_set_that_refuses_every_bridge_route_reports_it()
    {
        var (tv, session, client) = await OpenAsync(t =>
        {
            AsC1(t);
            t.Handlers["ssap://system.notifications/createAlert"] = _ => FakeTv.Error("500 Application error");
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SelectPictureModeAsync("expert1", "", "sdr");
        Assert.False(result.Switched);
        Assert.False(result.Verified);
        Assert.Equal("picture-mode-not-applied", result.ErrorCode);
        Assert.Equal(["palm-bridge", "luna-bridge"], result.Attempts.Select(a => a.Route));
    }
}
