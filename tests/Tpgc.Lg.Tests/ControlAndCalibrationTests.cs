using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Discovery;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

public class ControlTests
{
    private static async Task<(FakeTv Tv, LgSession Session, LgTvClient Client)> OpenAsync(Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = "cinema", ["contrast"] = 85, ["brightness"] = 50, ["backlight"] = 80 };
        configure?.Invoke(tv);
        var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var client = new LgTvClient(session) { PictureModePollInterval = TimeSpan.FromMilliseconds(10), PictureModePolls = 3 };
        return (tv, session, client);
    }

    [Fact]
    public async Task Request_ids_are_unique_and_use_the_public_scheme()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.Equal("OLED65C2PUA", (string)(await client.GetSystemInfoAsync())!["modelName"]!);
        Assert.Equal("webOSTV 7.0", (string)(await client.GetSoftwareInfoAsync())!["product_name"]!);
        var requests = tv.Received.Where(m => (string?)m["type"] == "request").ToArray();
        Assert.Equal(requests.Length, requests.Select(m => (string)m["id"]!).Distinct().Count());
        Assert.All(requests, m => Assert.StartsWith("ssap://", (string)m["uri"]!));
        Assert.All(requests, m => Assert.IsType<JsonObject>(m["payload"]));
    }

    [Fact]
    public async Task Current_input_is_read_from_the_foreground_app_and_labelled()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var input = await client.GetCurrentInputAsync();
        Assert.True(input.Available);
        Assert.Equal("hdmi2", input.Input);
        Assert.Equal("HDMI_2", input.InputId);
        Assert.Equal("Player", input.Label);
        Assert.Equal("HDMI 2 - Player", input.Display);

        tv.ForegroundApp = "com.webos.app.livetv";
        input = await client.GetCurrentInputAsync();
        Assert.Equal(string.Empty, input.Input);
        Assert.Equal("App - com.webos.app.livetv", input.Display);
    }

    [Fact]
    public async Task Switching_input_resolves_the_id_and_falls_back_to_launching_the_input_app()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.Equal("HDMI_2", await client.ResolveInputIdAsync(null));
        Assert.Equal("HDMI_4", await client.ResolveInputIdAsync("hdmi4"));
        Assert.Equal((true, "HDMI_1"), await client.SwitchInputAsync("hdmi1"));
        Assert.Equal("HDMI_1", (string)tv.RequestsFor("ssap://tv/switchInput").Single()["payload"]!["inputId"]!);
        Assert.Equal("hdmi1", (await client.GetCurrentInputAsync()).Input);

        tv.Handlers["ssap://tv/switchInput"] = _ => FakeTv.Error("500 Application error");
        tv.Handlers["ssap://com.webos.applicationManager/launch"] = _ => FakeTv.Ok();
        Assert.Equal((true, "HDMI_2"), await client.SwitchInputAsync("hdmi2"));
        Assert.Equal("com.webos.app.hdmi2", (string)tv.RequestsFor("ssap://com.webos.applicationManager/launch").Single()["payload"]!["id"]!);
    }

    [Fact]
    public async Task Picture_settings_are_read_with_scoped_candidates()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var scope = new LgPictureScope { TvInput = "hdmi2", PictureMode = "cinema", SignalMode = "sdr" };
        var errors = new Dictionary<string, string>();
        var settings = await client.GetPictureSettingsAsync(["contrast", "brightness", "noSuchKey"], scope, null, errors);
        Assert.Equal(85, (int)settings["contrast"]!);
        Assert.Equal(50, (int)settings["brightness"]!);
        Assert.False(settings.ContainsKey("noSuchKey"));
        Assert.Equal("No value returned by TV", errors["noSuchKey"]);
        var first = tv.RequestsFor("ssap://settings/getSystemSettings").First(m => m["payload"]!["keys"]!.AsArray().Count == 3);
        Assert.Equal("picture$hdmi2.cinema.2d.sdr", (string)first["payload"]!["category"]!);
    }

    [Fact]
    public async Task Picture_settings_write_sends_the_scope_and_reads_back()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var scope = new LgPictureScope { TvInput = "hdmi2", PictureMode = "cinema", SignalMode = "sdr" };
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["contrast"] = 90 }, scope, ["contrast"]);
        Assert.True(result.Accepted);
        Assert.Equal("ssap.settings", result.Route);
        Assert.False(result.Unacknowledged);
        Assert.Equal(90, (int)result.Readback["contrast"]!);
        var write = tv.RequestsFor("ssap://settings/setSystemSettings").Single();
        Assert.True(LgJson.ContentEquals(
            JsonNode.Parse("{\"category\":\"picture\",\"settings\":{\"contrast\":90},\"dimension\":{\"pictureMode\":\"cinema\",\"input\":\"hdmi2\",\"_3dStatus\":\"2d\"}}"),
            write["payload"]));
    }

    [Fact]
    public async Task Permission_refusal_on_the_public_route_falls_back_to_the_bridge()
    {
        // Panel light has its own ladder (see SettingsWriteParityTests); any other key takes this path.
        var (tv, session, client) = await OpenAsync(t => t.SettingsWriteDenied = true);
        await using var _ = tv;
        await using var __ = session;
        var scope = new LgPictureScope { TvInput = "hdmi2", PictureMode = "cinema" };
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["contrast"] = 33 }, scope, ["contrast"]);
        Assert.True(result.Accepted);
        Assert.Equal("luna.settings", result.Route);
        Assert.True(result.Unacknowledged);
        Assert.Equal(33, (int)result.Readback["contrast"]!);

        var create = tv.RequestsFor("ssap://system.notifications/createAlert").Single();
        var alert = (JsonObject)create["payload"]!;
        Assert.Equal(" ", (string)alert["message"]!);
        Assert.Equal("luna://com.webos.settingsservice/setSystemSettings", (string)alert["onclose"]!["uri"]!);
        Assert.Equal("luna://com.webos.settingsservice/setSystemSettings", (string)alert["buttons"]![0]!["onClick"]!);
        Assert.Equal("picture$hdmi2.cinema.2d.x", (string)alert["onclose"]!["params"]!["category"]!);
        Assert.Equal(33, (int)alert["onfail"]!["params"]!["settings"]!["contrast"]!);
        var close = tv.RequestsFor("ssap://system.notifications/closeAlert").Single();
        Assert.DoesNotContain(".pub-", (string)close["payload"]!["alertId"]!);
        Assert.StartsWith("com.webos.service.apiadapter-77-", (string)close["payload"]!["alertId"]!);
    }

    [Fact]
    public async Task Picture_mode_is_selected_and_verified_by_readback()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.Equal("cinema", await client.GetCurrentPictureModeAsync());
        Assert.Equal("sdr", await client.GetCurrentSignalAsync());

        var same = await client.SelectPictureModeAsync("Cinema");
        Assert.True(same.Verified);
        Assert.Equal("already-active", same.Route);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));

        var changed = await client.SelectPictureModeAsync("expert1", "hdmi2", "sdr");
        Assert.True(changed.Verified);
        Assert.Equal("ssap", changed.Route);
        Assert.Equal("cinema", changed.Before);
        Assert.Equal("expert1", changed.After);
        Assert.Equal(1, changed.Polls);
    }

    [Fact]
    public async Task Unknown_picture_mode_is_reported_without_trying_the_bridge()
    {
        var (tv, session, client) = await OpenAsync(t => t.SelectablePictureModes = ["cinema", "expert1"]);
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SelectPictureModeAsync("hdrCinema", "hdmi2", "hdr10");
        Assert.False(result.Verified);
        Assert.Equal("picture-mode-not-applied", result.ErrorCode);
        Assert.Contains("No matched extended item", result.Message);
        Assert.Single(result.Attempts);
        Assert.Empty(tv.RequestsFor("ssap://system.notifications/createAlert"));
    }

    [Fact]
    public async Task Legacy_dolby_vision_modes_use_the_input_scoped_bridge_route()
    {
        var (tv, session, client) = await OpenAsync(t => t.Settings["picture"] = new JsonObject { ["pictureMode"] = "dolbyHdrCinemaBright" });
        await using var _ = tv;
        await using var __ = session;
        var blocked = await client.SelectPictureModeAsync("dolbyHdrCinema", null, "dv");
        Assert.Equal("legacy-dv-input-scope-unavailable", blocked.BlockedReason);
        Assert.Equal("picture-mode-route-unproven", blocked.ErrorCode);
        Assert.Empty(tv.RequestsFor("ssap://system.notifications/createAlert"));

        var result = await client.SelectPictureModeAsync("dolbyHdrCinema", "hdmi2", "dv");
        Assert.True(result.Verified);
        Assert.Equal("luna-scoped", result.Route);
        var parameters = (JsonObject)tv.RequestsFor("ssap://system.notifications/createAlert").Single()["payload"]!["onclose"]!["params"]!;
        Assert.True(LgJson.ContentEquals(
            JsonNode.Parse("{\"category\":\"picture\",\"settings\":{\"pictureMode\":\"dolbyHdrCinema\"},\"current_app\":true,\"dimension\":{\"input\":\"hdmi2\",\"_3dStatus\":\"2d\"}}"),
            parameters));
        Assert.Equal("dv", await client.GetCurrentSignalAsync());
    }

    [Fact]
    public async Task Picture_mode_probe_compares_through_the_label_map()
    {
        var (tv, session, client) = await OpenAsync(t => t.Settings["picture"] = new JsonObject { ["pictureMode"] = "dolbyHdrCinema" });
        await using var _ = tv;
        await using var __ = session;
        var probe = await client.ProbePictureModeAsync("dolbyVisionFilmMaker", "dv", "dolbyHdrGame");
        Assert.True(probe.Readable);
        Assert.Equal("dolbyHdrCinema", probe.TvPictureMode);
        Assert.True(probe.TvMatches);
        Assert.False(probe.LastWrittenMatches);
    }

    [Fact]
    public async Task Panel_protection_goes_through_the_bridge_for_reviewed_platforms()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var results = await client.SetPanelProtectionAsync(false);
        Assert.Equal(["gsr", "tpc"], results.Select(r => r.Name));
        Assert.All(results, r => Assert.True(r.Dispatched));
        var alerts = tv.RequestsFor("ssap://system.notifications/createAlert").ToArray();
        Assert.Equal(2, alerts.Length);
        Assert.Equal("luna://com.webos.service.oledepl/setGlobalStressReduction", (string)alerts[0]["payload"]!["onclose"]!["uri"]!);
        Assert.False((bool)alerts[0]["payload"]!["onclose"]!["params"]!["enable"]!);
    }

    [Fact]
    public async Task Volume_and_mute_are_sent()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.True(await client.VolumeUpAsync());
        Assert.True(await client.VolumeDownAsync());
        Assert.True(await client.ToggleMuteAsync());
        Assert.True((bool)tv.RequestsFor("ssap://audio/setMute").Single()["payload"]!["mute"]!);
    }
}

public class CalibrationSessionTests
{
    private static async Task<(FakeTv Tv, LgSession Session)> OpenAsync(string pictureMode = "cinema", Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = pictureMode };
        configure?.Invoke(tv);
        return (tv, await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions()));
    }

    private static string[] Commands(FakeTv tv) => tv.CalibrationWrites.Select(p => (string)p["command"]!).ToArray();

    [Fact]
    public async Task Calibration_mode_is_resolved_from_the_active_picture_mode()
    {
        var (tv, session) = await OpenAsync("hdrFilmMaker");
        await using var _ = tv;
        await using var __ = session;
        var cal = await LgCalibrationSession.ForPictureModeAsync(session);
        Assert.Equal("hdr_filmMaker", cal.CalibrationMode);
        Assert.Equal("hdr10", cal.SignalMode);
        Assert.Equal("hdrFilmMaker", cal.ActivePictureMode);

        var dv = await LgCalibrationSession.ForPictureModeAsync(session, "dolbyVisionFilmMaker", "dv");
        Assert.Equal("dolby_hdr_cinema_dark", dv.CalibrationMode);
        Assert.Equal("dolby_cinema_dark", dv.WirePictureMode);

        var ex = await Assert.ThrowsAsync<LgException>(() => LgCalibrationSession.ForPictureModeAsync(session, "vivid", "sdr"));
        Assert.Equal("lg-calibration-mode-unmapped", ex.ErrorCode);
    }

    [Fact]
    public async Task Start_and_end_send_the_recorded_payloads()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "dolby_hdr_cinema_dark");
        var start = await cal.StartAsync();
        Assert.True(start.Ok);
        Assert.True(cal.IsActive);
        Assert.Equal(1, start.StartAttempts);
        var end = await cal.EndAsync();
        Assert.True(end.Ok);
        Assert.False(cal.IsActive);

        var writes = tv.CalibrationWrites.ToArray();
        Assert.True(LgJson.ContentEquals(Golden.Calibration("cal_start_plain"), writes[0]));
        Assert.Equal("CAL_END", (string)writes[1]["command"]!);
        Assert.Equal("dolby_cinema_dark", (string)writes[1]["picMode"]!);
        Assert.All(tv.RequestsFor("ssap://externalpq/setExternalPqData"), m => Assert.Equal("request", (string)m["type"]!));
    }

    [Fact]
    public async Task A_dpg_session_opens_with_its_block_and_turns_the_gamma_stages_off()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var cal = await LgCalibrationSession.ForPictureModeAsync(session);
        Assert.Equal("sdr", cal.SignalMode);
        Assert.True((await cal.StartAsync(cal.UploadSessionBlock)).Ok);
        Assert.True(await cal.DisableGammaStagesAsync());

        var writes = tv.CalibrationWrites.ToArray();
        Assert.Equal("CAL_START", (string)writes[0]["command"]!);
        Assert.Equal(Convert.ToBase64String(LgCalibrationData.ZeroSessionBlock().Bytes), (string)writes[0]["data"]!);
        Assert.Equal(["CAL_START", LgCalibrationCommands.DeGammaEnable, LgCalibrationCommands.ReGammaEnable], Commands(tv));
    }

    [Fact]
    public async Task Transient_dolby_vision_driver_rejection_of_start_is_retried()
    {
        var (tv, session) = await OpenAsync("dolbyHdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var script = new System.Collections.Concurrent.ConcurrentQueue<JsonObject?>();
        script.Enqueue(FakeTv.Rejected(20, "Driver error while executing the command"));
        tv.CalibrationScript["CAL_START"] = script;
        var cal = new LgCalibrationSession(session, "dolby_hdr_cinema_dark") { StartRetryDelay = TimeSpan.FromMilliseconds(10) };
        var start = await cal.StartAsync();
        Assert.True(start.Ok);
        Assert.Equal(2, start.StartAttempts);
        Assert.Contains("attempt 2", start.Message);
    }

    [Fact]
    public async Task Rejected_start_is_reported_and_nothing_else_is_sent()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var script = new System.Collections.Concurrent.ConcurrentQueue<JsonObject?>();
        script.Enqueue(FakeTv.Rejected(20, "Driver error while executing the command"));
        tv.CalibrationScript["CAL_START"] = script;
        var cal = new LgCalibrationSession(session, "cinema");
        var start = await cal.StartAsync();
        Assert.False(start.Ok);
        Assert.Equal("lg-calibration-start-rejected", start.ErrorCode);
        Assert.False(cal.IsActive);
        Assert.Equal(["CAL_START"], Commands(tv));
    }

    [Fact]
    public async Task Sdr_1d_lut_upload_runs_the_full_sequence_with_exact_bytes()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "cinema");
        var result = await cal.Upload1dLutAsync(LgLuts.Unity1d().Select(v => (double)v).ToArray());
        Assert.True(result.Ok, result.Message);
        Assert.Contains("3072 values, min=0, max=32736", result.Message);
        Assert.Equal(["CAL_START", "1D_2_2_EN", "1D_0_45_EN", "BT709_3BY3_GAMUT_DATA", "1D_DPG_DATA", "CAL_END"], Commands(tv));
        var writes = tv.CalibrationWrites.ToArray();
        Assert.True(LgJson.ContentEquals(Golden.Calibration("degamma_off"), writes[1]));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("regamma_off"), writes[2]));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("bt709_matrix_opt0"), writes[3]));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("dpg_unity"), writes[4]));
        Assert.Equal((string)writes[0]["data"]!, (string)writes[5]["data"]!);
        Assert.Equal("float", (string)writes[0]["dataType"]!);

        var read = await cal.Read1dLutAsync();
        Assert.True(read.Ok, read.Message);
        Assert.Equal(LgLuts.Unity1d(), read.Lut);
    }

    [Fact]
    public async Task Hdr_1d_lut_upload_inside_a_held_session_sends_only_the_data()
    {
        var (tv, session) = await OpenAsync("hdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "hdr_filmMaker");
        Assert.True((await cal.StartAsync()).Ok);
        var dpg = Enumerable.Range(0, 3072).Select(i => (double)((i * 37 + 11) % 32768)).ToArray();
        var result = await cal.Upload1dLutAsync(dpg, new LgCalibrationStepOptions { KeepCalibrationMode = true });
        Assert.True(result.Ok, result.Message);
        Assert.True(cal.IsActive);
        Assert.Equal(["CAL_START", "1D_DPG_DATA"], Commands(tv));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("dpg"), tv.CalibrationWrites.Last()));
        Assert.True((await cal.EndAsync()).Ok);
    }

    [Fact]
    public async Task Wrong_sized_1d_lut_is_refused_before_anything_is_sent()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await new LgCalibrationSession(session, "cinema").Upload1dLutAsync(new double[100]);
        Assert.False(result.Ok);
        Assert.Empty(tv.CalibrationWrites);
    }

    [Fact]
    public async Task Lut3d_upload_is_sent_in_one_message_and_verified_by_readback()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "cinema") { Lut3dSettleDelay = TimeSpan.FromMilliseconds(5) };
        var result = await cal.Reset3dLutAsync();
        Assert.True(result.Ok, result.Message);
        Assert.True(result.Verified);
        Assert.Equal("exact-readback", result.VerifyContract);
        Assert.Equal("BT709_3D_LUT_DATA", result.Selected!.Upload);
        Assert.Equal(1, result.Passes);
        Assert.Equal(["CAL_START", "1D_2_2_EN", "1D_0_45_EN", "BT709_3D_LUT_DATA", "CAL_END"], Commands(tv));

        var upload = tv.CalibrationWrites.Single(p => (string)p["command"]! == "BT709_3D_LUT_DATA");
        var expected = Golden.Calibration("lut3d_unity_33");
        var data = (string)upload["data"]!;
        Assert.Equal((int)expected["data_length"]!, data.Length);
        Assert.Equal((string)expected["data_sha256"]!, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(data))));
        Assert.Equal(107811, (int)upload["dataCount"]!);
        Assert.Equal("GET_3D_LUT_DATA", (string)tv.RequestsFor("ssap://externalpq/getExternalPqData").Single()["payload"]!["command"]!);
    }

    [Fact]
    public async Task Bt2020_lut3d_upload_brackets_the_lut_with_the_identity_matrix()
    {
        var (tv, session) = await OpenAsync("hdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "hdr_cinema") { Lut3dSettleDelay = TimeSpan.FromMilliseconds(5) };
        var result = await cal.Upload3dLutAsync(LgLuts.Unity3d(33), "BT2020_3D_LUT_DATA", "GET_3D_LUT_DATA");
        Assert.True(result.Ok, result.Message);
        Assert.Equal(["CAL_START", "1D_2_2_EN", "1D_0_45_EN", "BT2020_3BY3_GAMUT_DATA", "BT2020_3D_LUT_DATA", "BT2020_3BY3_GAMUT_DATA", "CAL_END"], Commands(tv));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("bt2020_matrix"), tv.CalibrationWrites.ElementAt(3)));
    }

    [Fact]
    public async Task Lut3d_of_the_wrong_grid_size_is_refused()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await new LgCalibrationSession(session, "cinema").Upload3dLutAsync(LgLuts.Unity3d(17));
        Assert.False(result.Ok);
        Assert.Contains("17-point", result.Message);
        Assert.Empty(tv.CalibrationWrites);
        Assert.Equal(1, result.Passes);
    }

    [Fact]
    public async Task Lut3d_readback_mismatch_tries_the_next_command_and_fails_unverified()
    {
        var (tv, session) = await OpenAsync(configure: t => t.Handlers["ssap://externalpq/getExternalPqData"] = _ => FakeTv.Ok(new JsonObject { ["data"] = Convert.ToBase64String(new byte[107811 * 2]), ["dataCount"] = 107811 }));
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "cinema") { Lut3dSettleDelay = TimeSpan.Zero, Lut3dRetryDelay = TimeSpan.Zero, Lut3dMaximumPasses = 2 };
        var result = await cal.Upload3dLutAsync(LgLuts.Unity3d(33));
        Assert.False(result.Ok);
        Assert.False(result.Verified);
        Assert.Equal(5, result.Attempts.Count);
        Assert.Equal(2, result.Passes);
        Assert.True(result.RetryExhausted);
        Assert.Contains("did not match", result.Message);
    }

    [Fact]
    public async Task Tone_map_upload_sends_the_peak_without_a_picture_mode()
    {
        var (tv, session) = await OpenAsync("hdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "hdr_cinema");
        var result = await cal.UploadToneMapAsync(724.6);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(["CAL_START", "1D_TONEMAP_PARAM", "CAL_END"], Commands(tv));
        var writes = tv.CalibrationWrites.ToArray();
        Assert.True(LgJson.ContentEquals(Golden.Calibration("cal_start_hdr"), writes[0]));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("tonemap"), writes[1]));

        var sdr = await new LgCalibrationSession(session, "cinema").UploadToneMapAsync(700);
        Assert.False(sdr.Ok);
        Assert.Contains("HDR picture mode", sdr.Message);
    }

    [Fact]
    public async Task Dolby_vision_configuration_upload_matches_the_recorded_payload()
    {
        var (tv, session) = await OpenAsync("dolbyHdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var cal = new LgCalibrationSession(session, "dolby_hdr_cinema_dark");
        var result = await cal.UploadDolbyVisionConfigAsync(new LgDolbyVisionMeasurements
        {
            WhiteLuminance = 712.3456,
            BlackLuminance = 0,
            RedX = 0.6781,
            RedY = 0.3204,
            GreenX = 0.2651,
            GreenY = 0.6902,
            BlueX = 0.1502,
            BlueY = 0.0603,
        });
        Assert.True(result.Ok, result.Message);
        Assert.Equal(["CAL_START", "DOLBY_CFG_DATA", "CAL_END"], Commands(tv));
        Assert.True(LgJson.ContentEquals(Golden.Calibration("dolby_cfg"), tv.CalibrationWrites.ElementAt(1)));
        var preflight = tv.RequestsFor("ssap://settings/setSystemSettings").Select(m => m["payload"]!["settings"]!.AsObject().Single().Key).ToArray();
        Assert.Equal(["aiPicture", "energySaving"], preflight);
    }

    [Fact]
    public async Task Unconfirmed_end_after_an_accepted_write_asks_for_recovery()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var script = new System.Collections.Concurrent.ConcurrentQueue<JsonObject?>();
        script.Enqueue(FakeTv.Rejected(20, "Driver error while executing the command"));
        tv.CalibrationScript["CAL_END"] = script;
        var cal = new LgCalibrationSession(session, "cinema");
        var result = await cal.Upload1dLutAsync(new double[3072]);
        Assert.False(result.Ok);
        Assert.True(result.WriteAccepted);
        Assert.True(result.RecoveryRequired);
        Assert.Equal("lg-calibration-end-unconfirmed", result.ErrorCode);
    }

    [Fact]
    public async Task Permission_refusal_on_the_calibration_channel_is_classified()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        tv.Handlers["ssap://externalpq/setExternalPqData"] = _ => FakeTv.Error("401 insufficient permissions");
        var cal = new LgCalibrationSession(session, "cinema");
        var start = await cal.StartAsync();
        Assert.False(start.Ok);
        Assert.Equal("lg-calibration-permission-denied", start.ErrorCode);
        Assert.Equal("zero-permission-key", start.PermissionDenial!.Cause);
        Assert.NotNull(session.CalibrationPermissionDenial);
    }

    [Fact]
    public async Task Unreviewed_tv_is_not_sent_calibration_data()
    {
        var (tv, session) = await OpenAsync(configure: t =>
        {
            t.SystemInfo = new JsonObject { ["returnValue"] = true, ["modelName"] = "MYSTERY-TV" };
            t.SoftwareInfo = new JsonObject { ["returnValue"] = true };
            t.Hello.Remove("deviceOSReleaseVersion");
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await new LgCalibrationSession(session, "cinema").StartAsync();
        Assert.False(result.Ok);
        Assert.Equal("calibration-capability-unavailable", result.ErrorCode);
        Assert.Empty(tv.CalibrationWrites);
    }

    [Fact]
    public void Lut_helpers_decode_and_compare()
    {
        var unity = LgLuts.Unity1d();
        var payload = new JsonObject { ["data"] = Convert.ToBase64String(LgCalibrationData.UInt16(unity).Bytes) };
        Assert.Equal(unity, LgLuts.Decode1d(payload));
        Assert.Null(LgLuts.Decode1d(new JsonObject { ["data"] = "AAAA" }));
        Assert.Null(LgLuts.Decode1d(new JsonObject()));

        var cube = LgLuts.Unity3d(17);
        var decoded = LgLuts.Decode3d(new JsonObject { ["data"] = Convert.ToBase64String(LgCalibrationData.UInt16(cube).Bytes) }, out var size);
        Assert.Equal(17, size);
        Assert.Equal(cube, decoded);
        Assert.Equal(33, LgLuts.Lut3dSizeFromCount(107811));
        Assert.Equal(0, LgLuts.Lut3dSizeFromCount(100));

        // A readback whose channels are slightly compressed still matches.
        var scaled = unity.Select((v, i) => (ushort)(v * 32700.0 / 32736.0)).ToArray();
        Assert.True(LgLuts.Matches1dReadback(scaled, unity));
        var wrong = (ushort[])unity.Clone();
        wrong[500] += 40;
        Assert.False(LgLuts.Matches1dReadback(wrong, unity));

        Assert.Equal("no-file-path-from-tvservice", LgLuts.ReadbackUnavailableReason(new LgMessage(FakeTv.Rejected(-1, "No file path from tvservice"))));
        Assert.Equal("empty-lut-readback", LgLuts.ReadbackUnavailableReason(new LgMessage(FakeTv.Ok())));
        Assert.Equal(["BT2020_3D_LUT_DATA"], LgLuts.OrderedLut3dCommands("BT2020_3D_LUT_DATA", "GET_3D_LUT_DATA").Select(c => c.Upload));
        Assert.Equal(5, LgLuts.OrderedLut3dCommands().Count);
        Assert.Equal("3D_DPG_DATA", LgLuts.OrderedLut3dCommands("3D_DPG_DATA", "GET_3D_DPG_DATA")[0].Upload);
        Assert.Equal(5, LgLuts.OrderedLut3dCommands("3D_DPG_DATA", "GET_3D_DPG_DATA").Count);
    }
}

public class DiscoveryTests
{
    [Fact]
    public void Ssdp_search_message_has_the_expected_form()
    {
        Assert.Equal(
            "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:lge-com:service:webos-second-screen:1\r\n\r\n",
            LgDiscovery.SsdpSearchMessage(LgDiscovery.SsdpSearchTargets[0]));
        Assert.Equal(3, LgDiscovery.SsdpSearchTargets.Count);
    }

    [Fact]
    public void Ssdp_replies_are_filtered_and_parsed()
    {
        const string reply = "HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nlocation: http://192.168.50.20:1754/\r\nSERVER: WebOS/1.5 UPnP/1.0 webOSTV/1.0\r\nST: urn:lge-com:service:webos-second-screen:1\r\n\r\n";
        var device = LgDiscovery.ParseSsdpResponse(reply, IPAddress.Parse("10.0.0.9"));
        Assert.Equal(new LgDiscoveredDevice("192.168.50.20", "ssdp", "LG WebOS TV"), device);

        var noLocation = LgDiscovery.ParseSsdpResponse("HTTP/1.1 200 OK\r\nSERVER: LG Electronics\r\n\r\n", IPAddress.Parse("10.0.0.9"));
        Assert.Equal("10.0.0.9", noLocation!.Address);
        Assert.Null(LgDiscovery.ParseSsdpResponse("HTTP/1.1 200 OK\r\nSERVER: SomeRouter/1.0\r\nLOCATION: http://192.168.50.1:80/\r\n\r\n", IPAddress.Loopback));
        Assert.Null(LgDiscovery.ParseSsdpResponse(string.Empty, null));
    }

    [Fact]
    public async Task Ssdp_search_collects_replies_from_a_loopback_responder()
    {
        using var responder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)responder.Client.LocalEndPoint!).Port;
        var searches = new List<string>();
        var serve = Task.Run(async () =>
        {
            for (var i = 0; i < 3; i++)
            {
                var received = await responder.ReceiveAsync();
                searches.Add(Encoding.ASCII.GetString(received.Buffer));
                var reply = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nLOCATION: http://127.0.0.1:1754/\r\nSERVER: WebOS/4.1 UPnP/1.0\r\n\r\n");
                await responder.SendAsync(reply, received.RemoteEndPoint);
            }
        });
        var options = new LgDiscoveryOptions { SsdpEndpoint = new IPEndPoint(IPAddress.Loopback, port), SsdpListenTime = TimeSpan.FromMilliseconds(500), LocalAddress = IPAddress.Loopback };
        var devices = await LgDiscovery.SearchSsdpAsync(options);
        await serve.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("127.0.0.1", Assert.Single(devices).Address);
        Assert.Equal(LgDiscovery.SsdpSearchTargets, searches.Select(s => s.Split("MX: 1\r\nST: ")[1].Trim()));
    }

    private static byte[] MdnsAnswer(string host, byte[] address)
    {
        var name = LgDiscovery.EncodeMdnsName(host);
        var packet = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0 };
        packet.AddRange(name);
        packet.AddRange([0, 1, 0x80, 1, 0, 0, 0, 120, 0, 4]);
        packet.AddRange(address);
        return packet.ToArray();
    }

    [Fact]
    public void Mdns_names_and_answers_are_encoded_and_parsed()
    {
        Assert.Equal(new byte[] { 9, (byte)'l', (byte)'g', (byte)'w', (byte)'e', (byte)'b', (byte)'o', (byte)'s', (byte)'t', (byte)'v', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0 }, LgDiscovery.EncodeMdnsName("LGwebOSTV.local"));
        Assert.Empty(LgDiscovery.EncodeMdnsName("bad..name"));
        Assert.Empty(LgDiscovery.EncodeMdnsName(new string('a', 64) + ".local"));

        var query = LgDiscovery.BuildMdnsQuery("lgwebostv.local");
        Assert.Equal(12 + 17 + 4, query.Length);
        Assert.Equal(new byte[] { 0, 1, 0x80, 1 }, query[^4..]);
        Assert.Equal(1, query[5]);

        Assert.Equal("192.168.1.77", LgDiscovery.ParseMdnsIpv4(MdnsAnswer("lgwebostv.local", [192, 168, 1, 77]), "LGwebOSTV.local"));
        Assert.Equal(string.Empty, LgDiscovery.ParseMdnsIpv4(MdnsAnswer("other.local", [192, 168, 1, 77]), "lgwebostv.local"));
        Assert.Equal(string.Empty, LgDiscovery.ParseMdnsIpv4(query, "lgwebostv.local"));
        Assert.Equal(string.Empty, LgDiscovery.ParseMdnsIpv4(new byte[5], "lgwebostv.local"));
    }

    [Fact]
    public async Task Mdns_lookup_reads_the_answer_from_a_loopback_responder()
    {
        using var responder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)responder.Client.LocalEndPoint!).Port;
        var serve = Task.Run(async () =>
        {
            var received = await responder.ReceiveAsync();
            await responder.SendAsync(MdnsAnswer("lgwebostv.local", [10, 1, 2, 3]), received.RemoteEndPoint);
            return received.Buffer;
        });
        var options = new LgDiscoveryOptions { MdnsEndpoint = new IPEndPoint(IPAddress.Loopback, port), MdnsTimeout = TimeSpan.FromSeconds(1), LocalAddress = IPAddress.Loopback };
        Assert.Equal("10.1.2.3", await LgDiscovery.LookupMdnsHostAsync("lgwebostv.local", options));
        Assert.Equal(LgDiscovery.BuildMdnsQuery("lgwebostv.local"), await serve.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Probe_identifies_a_tv_without_pairing()
    {
        await using var tv = new FakeTv { RefuseBeforeRegistration = false };
        var probe = await LgDiscovery.ProbeAsync("127.0.0.1", tv.ConnectionOptions(), TimeSpan.FromSeconds(1));
        Assert.True(probe.IsLgTv);
        Assert.Equal("OLED65C2PUA", probe.ModelName);
        Assert.Equal("03.33.85", probe.SoftwareVersion);
        Assert.Equal("ws", probe.Transport);
        Assert.Equal(2022, probe.Generation.PlatformYear);
        Assert.Empty(tv.Registrations);

        await using var locked = new FakeTv();
        var unpaired = await LgDiscovery.ProbeAsync("127.0.0.1", locked.ConnectionOptions(), TimeSpan.FromSeconds(1));
        Assert.True(unpaired.IsLgTv);
        Assert.Equal(string.Empty, unpaired.ModelName);
    }

    [Fact]
    public async Task Probe_reports_when_nothing_answers()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var probe = await LgDiscovery.ProbeAsync("127.0.0.1", new LgConnectionOptions { EndpointFactory = _ => [new Uri($"ws://127.0.0.1:{port}/")] }, TimeSpan.FromSeconds(1));
        Assert.False(probe.IsLgTv);
        Assert.Contains("No LG WebOS socket answered", probe.Message);
    }

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("256.1.1.1", false)]
    [InlineData("1.2.3", false)]
    [InlineData("a.b.c.d", false)]
    [InlineData("", false)]
    public void Ipv4_validation(string text, bool expected) => Assert.Equal(expected, LgDiscovery.IsValidIpv4(text));
}
