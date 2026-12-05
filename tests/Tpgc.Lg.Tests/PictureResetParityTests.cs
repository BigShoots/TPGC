using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

/// <summary>Reset Picture Mode as the reference does it: key selection, the separate passes, the SDR menu values and the fallbacks.</summary>
public class PictureResetParityTests
{
    private static readonly LgPictureScope Hdr = new() { TvInput = "hdmi1", PictureMode = "hdrFilmMaker", SignalMode = "hdr10" };
    private static readonly LgPictureScope Sdr = new() { TvInput = "hdmi1", PictureMode = "expert1", SignalMode = "sdr" };

    /// <summary>A C2 on a firmware the database has a full settings inventory for.</summary>
    private static async Task<(FakeTv Tv, LgSession Session, LgTvClient Client)> OpenAsync(string pictureMode = "hdrFilmMaker", Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.SoftwareInfo["major_ver"] = "33";
        tv.SoftwareInfo["minor_ver"] = "31.20";
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = pictureMode, ["brightness"] = 60, ["contrast"] = 95 };
        configure?.Invoke(tv);
        var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        return (tv, session, new LgTvClient(session));
    }

    private static List<string> Keys(JsonObject message) => (message["payload"]!["keys"] as JsonArray ?? new JsonArray()).Select(LgJson.Text).ToList();

    private static IEnumerable<JsonObject> Resets(FakeTv tv) => tv.RequestsFor("ssap://settings/resetSystemSettings");

    private static int UInt16Value(JsonObject calibrationWrite) => BitConverter.ToUInt16(Convert.FromBase64String(LgJson.Text(calibrationWrite["data"])), 0);

    [Fact]
    public async Task A_tv_without_the_one_d_lut_contract_is_not_reset()
    {
        var (tv, session, client) = await OpenAsync(configure: t =>
        {
            t.SystemInfo = new JsonObject { ["returnValue"] = true, ["modelName"] = "MYSTERY-TV" };
            t.SoftwareInfo = new JsonObject { ["returnValue"] = true };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr);
        Assert.False(result.Ok);
        Assert.Equal("calibration-capability-unavailable", result.ErrorCode);
        Assert.Contains("'one_d_lut'", result.Message);
        Assert.Empty(Resets(tv));
    }

    [Fact]
    public async Task Only_settings_the_database_lists_or_the_tv_reports_are_reset()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr);
        Assert.True(result.Ok, result.Message);
        var main = Keys(Resets(tv).First());
        Assert.Contains("brightness", main);
        Assert.DoesNotContain("deBlur", main);
        Assert.DoesNotContain("gamma", main);
        Assert.Contains("deBlur", result.KeysSkipped);
        Assert.Contains("gamma", result.KeysSkipped);

        // A setting the TV itself reports is reset even when the database does not list it.
        var (tv2, session2, client2) = await OpenAsync(configure: t => t.Handlers["ssap://settings/getSystemSettings"] = m =>
            m["payload"]!["keys"] is null
                ? FakeTv.Ok(new JsonObject { ["settings"] = new JsonObject { ["deBlur"] = 3, ["brightness"] = 60, ["pictureMode"] = "hdrFilmMaker" } })
                : FakeTv.Ok(new JsonObject { ["settings"] = new JsonObject { ["pictureMode"] = "hdrFilmMaker" } }));
        await using var ___ = tv2;
        await using var ____ = session2;
        var reported = await client2.ResetPictureSettingsAsync(Hdr);
        Assert.Contains("deBlur", Keys(Resets(tv2).First()));
        Assert.Contains("deBlur", reported.KeysReset);
    }

    [Fact]
    public async Task White_balance_and_luminance_adjustment_are_reset_in_a_pass_of_their_own()
    {
        var (tv, session, client) = await OpenAsync(configure: t =>
        {
            t.Handlers["ssap://settings/resetSystemSettings"] = m =>
                Keys(m).Count > 1 && Keys(m).Contains("whiteBalanceLuminance")
                    ? FakeTv.Error("500 Application error: invalid key whiteBalanceLuminance")
                    : Keys(m).SequenceEqual(["whiteBalanceLuminance"]) ? FakeTv.Error("500 Application error: invalid key") : FakeTv.Ok();
            t.Handlers["ssap://system.notifications/createAlert"] = _ => FakeTv.Error("500 Application error");
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr);
        Assert.True(result.Ok, result.Message);
        var resets = Resets(tv).ToList();
        Assert.DoesNotContain(Keys(resets[0]), k => k.StartsWith("whiteBalance", StringComparison.Ordinal) || k.StartsWith("adjustingLuminance", StringComparison.Ordinal));
        var whiteBalance = resets.Select(Keys).First(k => k.Contains("whiteBalanceRed"));
        Assert.Contains("adjustingLuminance", whiteBalance);
        Assert.Contains("whiteBalanceMethod", whiteBalance);
        Assert.DoesNotContain("whiteBalanceColorTemperature", whiteBalance);
        Assert.Contains("whiteBalanceRed", result.WhiteBalanceKeysReset);
        Assert.Contains("adjustingLuminance10pt", result.WhiteBalanceKeysReset);
        Assert.DoesNotContain("whiteBalanceLuminance", result.WhiteBalanceKeysReset);
        Assert.Contains("whiteBalanceLuminance", result.WhiteBalanceKeysRefused.Keys);
    }

    [Fact]
    public async Task Panel_light_is_reset_in_every_scope()
    {
        var (tv, session, client) = await OpenAsync(configure: t => t.Handlers["ssap://settings/resetSystemSettings"] = _ => FakeTv.Ok());
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr);
        Assert.True(result.PanelLightReset);
        var panel = Resets(tv).Where(m => Keys(m).SequenceEqual(["backlight"])).ToList();
        Assert.Equal(3 + LgTvClient.ScopedCategories("hdmi1", "hdrFilmMaker", "hdr10").Count, panel.Count);
        Assert.Contains(panel, m => m["payload"]!["dimension"] is null && LgJson.Text(m["payload"]!["category"]) == "picture");
    }

    [Fact]
    public async Task An_sdr_reset_writes_the_recipe_brightness_and_contrast_inside_its_own_calibration_session()
    {
        var (tv, session, client) = await OpenAsync("expert1");
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Sdr);
        Assert.True(result.Ok, result.Message);
        var writes = tv.CalibrationWrites.ToList();
        Assert.Equal(
            [LgCalibrationCommands.Start, LgCalibrationCommands.BrightnessUi, LgCalibrationCommands.ContrastUi, LgCalibrationCommands.End],
            writes.Select(w => LgJson.Text(w["command"])));
        Assert.All(writes, w => Assert.Equal("expert1", LgJson.Text(w["picMode"])));
        Assert.Equal(50, UInt16Value(writes[1]));
        Assert.Equal(85, UInt16Value(writes[2]));
        Assert.Equal(["brightness", "contrast"], result.MenuValuesWritten);
        Assert.False(result.CalibrationExitUnconfirmed);
    }

    [Fact]
    public async Task An_hdr_reset_opens_no_calibration_session()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.True((await client.ResetPictureSettingsAsync(Hdr)).Ok);
        Assert.Empty(tv.CalibrationWrites);
    }

    [Fact]
    public async Task An_unconfirmed_exit_from_the_menu_value_session_is_reported()
    {
        var (tv, session, client) = await OpenAsync("expert1", t =>
            t.CalibrationScript[LgCalibrationCommands.End] = new ConcurrentQueue<JsonObject?>([FakeTv.Rejected(20, "Driver error while executing the command")]));
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Sdr);
        Assert.True(result.CalibrationExitUnconfirmed);
        Assert.Contains("turn calibration mode off", result.Message);
    }

    [Fact]
    public async Task When_the_reset_is_refused_the_tvs_factory_defaults_are_written()
    {
        var (tv, session, client) = await OpenAsync(configure: t =>
        {
            t.Handlers["ssap://settings/resetSystemSettings"] = _ => FakeTv.Error("404 no such service or method");
            t.Handlers["ssap://system.notifications/createAlert"] = _ => FakeTv.Error("500 Application error");
            t.Handlers["ssap://settings/getSystemSettingFactoryValue"] = m =>
            {
                var key = LgJson.Text(m["payload"]!["key"]);
                return key is "brightness" or "contrast"
                    ? FakeTv.Ok(new JsonObject { ["settings"] = new JsonObject { [key] = key == "brightness" ? 50 : 80 } })
                    : FakeTv.Error("500 Application error: no result");
            };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr);
        Assert.True(result.Ok, result.Message);
        Assert.Empty(result.KeysReset);
        Assert.Equal(["brightness", "contrast"], result.FactoryDefaultsApplied.Order());
        Assert.StartsWith("LG picture mode factory defaults applied.", result.Message);
        Assert.Equal(80, (int)tv.Settings["picture"]["contrast"]!);
        Assert.NotEmpty(tv.RequestsFor("ssap://settings/deleteSystemSettings"));
        Assert.Empty(result.RecipeLevelsApplied);
    }

    [Fact]
    public async Task Without_factory_defaults_the_recipe_levels_are_written()
    {
        var (tv, session, client) = await OpenAsync(configure: t =>
        {
            t.Handlers["ssap://settings/resetSystemSettings"] = _ => FakeTv.Error("404 no such service or method");
            t.Handlers["ssap://system.notifications/createAlert"] = _ => FakeTv.Error("500 Application error");
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(["brightness", "contrast"], result.RecipeLevelsApplied.Order());
        Assert.StartsWith("LG picture mode core defaults applied.", result.Message);
        Assert.Equal(50, (int)tv.Settings["picture"]["brightness"]!);
        Assert.Equal(100, (int)tv.Settings["picture"]["contrast"]!); // the HDR10 recipe's contrast
    }

    [Fact]
    public async Task A_refused_reset_is_an_error_unless_webos_forbids_it_on_a_set_reset_another_way()
    {
        var (tv, session, client) = await OpenAsync(configure: t =>
        {
            t.Handlers["ssap://settings/resetSystemSettings"] = _ => FakeTv.Error("500 Application error");
            t.Handlers["ssap://system.notifications/createAlert"] = _ => FakeTv.Error("500 Application error");
            t.SettingsWriteDenied = true;
        });
        await using var _ = tv;
        await using var __ = session;
        var refused = await client.ResetPictureSettingsAsync(Hdr);
        Assert.False(refused.Ok);
        Assert.Equal("picture-reset-rejected", refused.ErrorCode);

        var (tv2, session2, client2) = await OpenAsync(configure: t =>
        {
            t.Handlers["ssap://settings/resetSystemSettings"] = _ => FakeTv.Error("401 Not allowed to call method");
            t.Handlers["ssap://system.notifications/createAlert"] = _ => FakeTv.Error("401 Not allowed to call method");
            t.SettingsWriteDenied = true;
        });
        await using var ___ = tv2;
        await using var ____ = session2;
        var forbidden = await client2.ResetPictureSettingsAsync(Hdr);
        Assert.False(forbidden.Ok);
        Assert.Equal("picture-reset-partial", forbidden.ErrorCode);
        Assert.Contains("partially complete", forbidden.Message);
    }

    [Fact]
    public async Task Without_a_mode_the_tv_is_asked_and_a_set_that_cannot_report_it_falls_back_to_the_signal_default()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(Hdr with { PictureMode = "" });
        Assert.True(result.Ok, result.Message);
        Assert.Equal("hdrFilmMaker", result.PictureMode);
        Assert.Equal("hdrFilmMaker", LgJson.Text(Resets(tv).First()["payload"]!["dimension"]!["pictureMode"]));

        var (tv2, session2, client2) = await OpenAsync("expert1", t =>
        {
            t.SystemInfo = new JsonObject { ["returnValue"] = true, ["modelName"] = "OLED65C1PUB" };
            t.SoftwareInfo = new JsonObject { ["returnValue"] = true, ["product_name"] = "webOSTV 6.0", ["model_name"] = "HE_DTV_W21O_AFABATAA", ["major_ver"] = "03", ["minor_ver"] = "21.30" };
            t.Hello["deviceOSReleaseVersion"] = "6.0.0";
        });
        await using var ___ = tv2;
        await using var ____ = session2;
        // As the reference: a set that cannot report its mode, with no mode switched to or
        // calibrated on this connection, resets the signal's default mode.
        var unknown = await client2.ResetPictureSettingsAsync(Sdr with { PictureMode = "" });
        Assert.Equal("cinema", unknown.PictureMode);
        Assert.Equal("signal-default", unknown.PictureModeSource);
        Assert.NotEqual("picture-mode-required", unknown.ErrorCode);
    }
}
