using System.Text.Json.Nodes;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Display;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

public class DisplayControlGridTests
{
    private static LgCapabilityProfile C2Profile() => LgCapabilityLibrary.Embedded.Resolve(LgGeneration.FromInfo(
        new JsonObject { ["modelName"] = "OLED65C2PUA" },
        new JsonObject { ["product_name"] = "webOSTV 7.0", ["model_name"] = "HE_DTV_W22O_AFABATAA" },
        new JsonObject()));

    private static JsonObject C2HdrValues() => new()
    {
        ["pictureMode"] = "hdrFilmMaker",
        ["brightness"] = 50,
        ["contrast"] = 100,
        ["blackLevel"] = new JsonObject { ["unknown"] = "auto", ["ntsc"] = "auto" },
        ["backlight"] = 100,
        ["peakBrightness"] = "high",
        ["color"] = 50,
        ["tint"] = "0",
        ["sharpness"] = "10",
        ["gamma"] = "medium",
        ["colorTemperature"] = -50,
        ["colorGamut"] = "wide",
        ["hdrDynamicToneMapping"] = "on",
    };

    [Fact]
    public void The_grid_starts_from_32_controls()
    {
        Assert.Equal(32, LgDisplayControls.Items.Count);
        Assert.Equal(32, LgDisplayControls.Keys.Distinct().Count());
    }

    [Fact]
    public void Controls_that_do_not_apply_to_the_signal_are_hidden()
    {
        var contracts = LgSettingContracts.For(C2Profile(), LgDisplayControls.Keys, "hdr10", "hdrFilmMaker");
        Assert.True(contracts["gamma"].Hidden);
        Assert.Equal("not_applicable", contracts["gamma"].Availability);
        Assert.False(contracts["brightness"].Hidden);

        var cells = LgDisplayControls.Build(C2HdrValues(), contracts, null);
        Assert.DoesNotContain(cells, c => c.Key == "gamma");
        Assert.Contains(cells, c => c.Key == "brightness");

        var sdr = LgSettingContracts.For(C2Profile(), LgDisplayControls.Keys, "sdr", "expert1");
        Assert.False(sdr["gamma"].Hidden);
    }

    [Fact]
    public void Panel_light_settings_merge_into_one_cell_on_the_reporting_key()
    {
        var values = C2HdrValues();
        var contracts = LgSettingContracts.For(C2Profile(), LgDisplayControls.Keys, "hdr10", "hdrFilmMaker");
        var binding = LgDisplayControls.PanelLight("OLED65C2PUA", "lg2022plus_oled", values, contracts);
        Assert.Equal("backlight", binding.WireKey);
        Assert.Equal("OLED Pixel Brightness", binding.Label);
        Assert.True(binding.Writable);

        var cells = LgDisplayControls.Build(values, contracts, binding);
        Assert.Single(cells, c => c.IsPanelLight);
        Assert.DoesNotContain(cells, c => c.Key is "oledLight" or "oledPixelBrightness");
        var panel = cells.Single(c => c.IsPanelLight);
        Assert.Equal("backlight", panel.Key);
        Assert.Equal("OLED Pixel Brightness", panel.Label);
        Assert.Equal(100, panel.NumberValue);
        Assert.Contains("TV API: backlight", panel.Reason);

        var lcd = LgDisplayControls.PanelLight("43UQ7500", "lg_unknown", new JsonObject { ["oledLight"] = 40 }, contracts);
        Assert.Equal("oledLight", lcd.WireKey);
        Assert.Equal("Panel brightness", lcd.Label);
    }

    [Fact]
    public void Integer_schemas_become_sliders_with_the_schema_range()
    {
        var contracts = LgSettingContracts.For(C2Profile(), LgDisplayControls.Keys, "hdr10", "hdrFilmMaker");
        var cells = LgDisplayControls.Build(C2HdrValues(), contracts, null);
        var tint = cells.Single(c => c.Key == "tint");
        Assert.Equal(LgDisplayControlKind.Number, tint.Kind);
        Assert.Equal(-50, tint.Minimum);
        Assert.Equal(50, tint.Maximum);
        Assert.Equal(0, tint.NumberValue);

        // A number on an integer-or-enum control is shown as a slider.
        var temperature = cells.Single(c => c.Key == "colorTemperature");
        Assert.Equal(LgDisplayControlKind.Number, temperature.Kind);
        Assert.Equal(-50, temperature.NumberValue);
    }

    [Fact]
    public void Enum_schemas_use_known_values_and_prepend_an_unknown_current_value()
    {
        var contracts = LgSettingContracts.For(C2Profile(), LgDisplayControls.Keys, "sdr", "expert1");
        var values = new JsonObject { ["gamma"] = "high1", ["blackLevel"] = new JsonObject { ["unknown"] = "auto" }, ["colorGamut"] = "ultraWide" };
        var cells = LgDisplayControls.Build(values, contracts, null);
        var gamma = cells.Single(c => c.Key == "gamma");
        Assert.Equal(LgDisplayControlKind.Select, gamma.Kind);
        Assert.Equal(["low", "medium", "high1", "high2"], gamma.Options);

        var blackLevel = cells.Single(c => c.Key == "blackLevel");
        Assert.Equal("auto", blackLevel.DisplayValue);

        var gamut = cells.Single(c => c.Key == "colorGamut");
        Assert.Equal("ultraWide", gamut.Options[0]);
    }

    [Fact]
    public void A_control_without_a_value_is_disabled_with_a_reason()
    {
        var contracts = LgSettingContracts.For(C2Profile(), LgDisplayControls.Keys, "hdr10", "hdrFilmMaker");
        var unsupported = new Dictionary<string, string> { ["oledLight"] = "Some keys are not allowed", ["deBlur"] = "Some keys are not allowed" };
        var cells = LgDisplayControls.Build(C2HdrValues(), contracts, null, unsupported);
        var oled = cells.Single(c => c.Key == "oledLight");
        Assert.False(oled.Supported);
        Assert.Equal("--", oled.DisplayValue);
        Assert.Equal("This TV did not report a value for this control. Panel brightness is available as Backlight.", oled.Reason);
        var deBlur = cells.Single(c => c.Key == "deBlur");
        Assert.Equal("This TV did not report a value for this control.", deBlur.Reason);

        var before = LgDisplayControls.Build(new JsonObject(), contracts, null, loaded: false);
        Assert.All(before, c => Assert.Equal(string.Empty, c.Reason));
    }

    [Fact]
    public void Hidden_and_blocked_contracts_are_dropped_or_disabled()
    {
        var contracts = new Dictionary<string, LgSettingContract>
        {
            ["deBlur"] = new() { Key = "deBlur", Hidden = true, Availability = "hidden_in_mode", WriteDecision = "blocked" },
            ["deJudder"] = new() { Key = "deJudder", WriteDecision = "blocked", Availability = "read_only" },
        };
        var cells = LgDisplayControls.Build(new JsonObject { ["deJudder"] = 3 }, contracts, null);
        Assert.DoesNotContain(cells, c => c.Key == "deBlur");
        var deJudder = cells.Single(c => c.Key == "deJudder");
        Assert.False(deJudder.Supported);
        Assert.Contains("read-only", deJudder.Reason);
        Assert.Equal(31, cells.Count);
    }

    [Fact]
    public void Values_to_send_are_clamped_integers()
    {
        var cell = new LgDisplayControlCell { Key = "tint", Kind = LgDisplayControlKind.Number, Minimum = -50, Maximum = 50 };
        Assert.Equal(50, (long)LgDisplayControls.ValueToSend(cell, "72.4"));
        Assert.Equal(-3, (long)LgDisplayControls.ValueToSend(cell, "-3"));
        var select = new LgDisplayControlCell { Key = "gamma", Kind = LgDisplayControlKind.Select };
        Assert.Equal("high1", (string)LgDisplayControls.ValueToSend(select, "high1")!);
    }
}

public class PictureModeMenuTests
{
    private static LgCapabilityProfile Profile(string model, string platform) => LgCapabilityLibrary.Embedded.Resolve(LgGeneration.FromInfo(
        new JsonObject { ["modelName"] = model },
        new JsonObject { ["model_name"] = platform },
        new JsonObject()));

    [Fact]
    public void Current_generation_follows_the_catalogue_offered_rows()
    {
        var profile = Profile("OLED65C2PUA", "HE_DTV_W22O_AFABATAA");
        var hdr = LgPictureModeMenu.Options("OLED65C2PUA", profile, "hdr10", "hdrFilmMaker");
        Assert.Contains(hdr, o => o.Value == "hdrFilmMaker" && o.Label == "HDR Filmmaker");
        Assert.Contains(hdr, o => o.Value == "hdrPersonalized" && o.Label == "HDR Personalised Picture");
        Assert.DoesNotContain(hdr, o => o.Value == "hdrTechnicolor");

        var dv = LgPictureModeMenu.Options("OLED65C2PUA", profile, "dv", "dolbyHdrCinema");
        Assert.Equal("dolbyVisionFilmMaker", LgPictureModeMenu.Canonical("dolbyHdrCinema", "dv", profile));
        Assert.DoesNotContain(dv, o => o.Value == "dolbyHdrCinema");
        Assert.Equal("DV Filmmaker", LgPictureModeMenu.Label("dolbyHdrCinema", "dv", profile));

        var hlg = LgPictureModeMenu.Options("OLED65C2PUA", profile, "hlg");
        Assert.All(hlg, o => Assert.StartsWith("HLG ", o.Label));
    }

    [Fact]
    public void Legacy_generations_use_their_own_menus()
    {
        var c9 = LgPictureModeMenu.Options("OLED65C9PUA", null, "sdr");
        Assert.Contains(c9, o => o.Value == "technicolor" && o.Label == "SDR Technicolor Expert");
        Assert.DoesNotContain(c9, o => o.Value == "filmMaker");

        var c1 = LgPictureModeMenu.Options("OLED65C1PUB", null, "dv");
        Assert.Equal("DV Cinema", c1.Single(o => o.Value == "dolbyVisionFilmMaker").Label);
        Assert.DoesNotContain(LgPictureModeMenu.Options("OLED65C1PUB", null, "hdr10"), o => o.Value == "hdrEco");

        var fallback = LgPictureModeMenu.Options("", null, "sdr");
        Assert.Equal(10, fallback.Count);
    }

    [Fact]
    public void A_current_mode_missing_from_the_list_is_added_first()
    {
        var options = LgPictureModeMenu.Options("OLED65C9PUA", null, "sdr", "filmMaker");
        Assert.Equal("filmMaker", options[0].Value);
        Assert.Equal("SDR Filmmaker", options[0].Label);

        // A mode from another signal is not added.
        options = LgPictureModeMenu.Options("OLED65C9PUA", null, "sdr", "hdrCinema");
        Assert.DoesNotContain(options, o => o.Value == "hdrCinema");
    }
}

public class PictureActionTests
{
    private static async Task<(FakeTv Tv, LgSession Session, LgTvClient Client)> OpenAsync(Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = "hdrFilmMaker", ["contrast"] = 85, ["brightness"] = 50, ["backlight"] = 80, ["tint"] = "0" };
        configure?.Invoke(tv);
        var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var client = new LgTvClient(session)
        {
            PictureModePollInterval = TimeSpan.FromMilliseconds(10),
            PictureModePolls = 3,
            ApplyAllInputsPollInterval = TimeSpan.FromMilliseconds(10),
        };
        return (tv, session, client);
    }

    private static readonly LgPictureScope HdrScope = new() { TvInput = "hdmi1", PictureMode = "hdrFilmMaker", SignalMode = "hdr10" };

    [Fact]
    public async Task A_setting_write_is_verified_by_readback()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var contracts = LgSettingContracts.For(session.Capabilities, ["contrast", "tint"], "hdr10", "hdrFilmMaker");
        var result = await client.WriteSettingVerifiedAsync("contrast", JsonValue.Create(90), contracts["contrast"], HdrScope);
        Assert.True(result.Verified);
        Assert.Equal("90", LgJson.Text(result.Readback));

        // The TV reports tint as text; a numeric write still verifies.
        result = await client.WriteSettingVerifiedAsync("tint", JsonValue.Create(-2), contracts["tint"], HdrScope);
        Assert.True(result.Verified, result.Message);
    }

    [Fact]
    public async Task A_setting_the_tv_holds_as_text_is_written_as_a_number()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var contracts = LgSettingContracts.For(session.Capabilities, ["tint"], "hdr10", "hdrFilmMaker");
        var result = await client.WriteSettingVerifiedAsync("tint", JsonValue.Create(3), contracts["tint"], HdrScope, JsonValue.Create("0"));
        Assert.True(result.Verified, result.Message);
        var sent = tv.RequestsFor("ssap://settings/setSystemSettings").Last()["payload"]!["settings"]!["tint"]!;
        Assert.Equal(System.Text.Json.JsonValueKind.Number, sent.GetValueKind());
        Assert.Equal(3, sent.GetValue<int>());
    }

    [Fact]
    public async Task A_setting_write_the_tv_does_not_keep_is_not_verified()
    {
        var (tv, session, client) = await OpenAsync(t => t.Handlers["ssap://settings/setSystemSettings"] = _ => FakeTv.Ok());
        await using var _ = tv;
        await using var __ = session;
        var contracts = LgSettingContracts.For(session.Capabilities, ["contrast"], "hdr10", "hdrFilmMaker");
        var result = await client.WriteSettingVerifiedAsync("contrast", JsonValue.Create(90), contracts["contrast"], HdrScope);
        Assert.True(result.Accepted);
        Assert.False(result.Verified);
        Assert.Contains("reads back 85", result.Message);
    }

    [Fact]
    public async Task A_setting_that_does_not_apply_is_not_sent()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var contracts = LgSettingContracts.For(session.Capabilities, ["gamma"], "hdr10", "hdrFilmMaker");
        var result = await client.WriteSettingVerifiedAsync("gamma", JsonValue.Create("high1"), contracts["gamma"], HdrScope);
        Assert.False(result.Accepted);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
    }

    [Fact]
    public async Task Reset_sends_white_balance_in_its_own_pass_and_falls_back_per_key()
    {
        var resets = new List<JsonObject>();
        var (tv, session, client) = await OpenAsync(t =>
        {
            // A firmware the database has a settings inventory for, so the reset knows which keys exist.
            t.SoftwareInfo["major_ver"] = "33";
            t.SoftwareInfo["minor_ver"] = "31.20";
            t.Handlers["ssap://settings/resetSystemSettings"] = m =>
            {
                var payload = (JsonObject)m["payload"]!;
                resets.Add((JsonObject)payload.DeepClone());
                var keys = (payload["keys"] as JsonArray)!.Select(LgJson.Text).ToList();
                return keys.Contains("tint") ? FakeTv.Error("500 Application error: Some keys are not allowed for the request. ( tint )") : FakeTv.Ok();
            };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ResetPictureSettingsAsync(HdrScope);
        Assert.True(result.Ok, result.Message);
        Assert.Contains("brightness", result.KeysReset);
        Assert.Contains("tint", result.KeysRefused.Keys);
        Assert.Contains("gamma", result.KeysSkipped);
        Assert.All(resets, r => Assert.DoesNotContain(r["keys"]!.AsArray(), k => LgJson.Text(k) == "pictureMode"));
        Assert.DoesNotContain(resets[0]["keys"]!.AsArray(), k => LgJson.Text(k).StartsWith("whiteBalance", StringComparison.Ordinal));
        Assert.Contains("whiteBalanceRed", result.WhiteBalanceKeysReset);
        var first = resets[0];
        Assert.Equal("hdmi1", LgJson.Text(first["dimension"]!["input"]));
        Assert.Equal("hdrFilmMaker", LgJson.Text(first["dimension"]!["pictureMode"]));
        Assert.Contains("refused 1", result.Message);
    }

    [Fact]
    public async Task Apply_to_all_inputs_is_confirmed_by_a_picture_to_done_transition()
    {
        var reads = 0;
        var (tv, session, client) = await OpenAsync(t => t.Handlers["ssap://settings/getSystemSettings"] = m =>
        {
            var keys = (m["payload"]!["keys"] as JsonArray)!.Select(LgJson.Text).ToList();
            if (keys.Contains("applyToAllInput"))
            {
                return FakeTv.Ok(new JsonObject { ["settings"] = new JsonObject { ["applyToAllInput"] = ++reads < 2 ? "picture" : "done" } });
            }

            return FakeTv.Ok(new JsonObject { ["settings"] = new JsonObject { ["pictureMode"] = "hdrFilmMaker" } });
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ApplyToAllInputsAsync();
        Assert.True(result.Ok);
        Assert.True(result.Confirmed, result.Message);
        Assert.Equal("ssap", result.Route);
        var write = tv.RequestsFor("ssap://settings/setSystemSettings").Single();
        Assert.Equal("picture", LgJson.Text(write["payload"]!["settings"]!["applyToAllInput"]));
    }

    [Fact]
    public async Task Apply_to_all_inputs_reports_when_confirmation_is_unavailable()
    {
        var (tv, session, client) = await OpenAsync(t => t.Handlers["ssap://settings/getSystemSettings"] = m =>
        {
            var keys = (m["payload"]!["keys"] as JsonArray)!.Select(LgJson.Text).ToList();
            return keys.Contains("applyToAllInput")
                ? FakeTv.Error("500 Application error: Some keys are not allowed for the request. ( applyToAllInput )")
                : FakeTv.Ok(new JsonObject { ["settings"] = new JsonObject { ["pictureMode"] = "hdrFilmMaker" } });
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ApplyToAllInputsAsync();
        Assert.True(result.Ok);
        Assert.False(result.Confirmed);
        Assert.True(result.ConfirmationUnavailable);
        Assert.Contains("confirmation is unavailable", result.Message);
    }

    [Fact]
    public async Task Apply_to_all_inputs_is_refused_on_a_2020_set()
    {
        var (tv, session, client) = await OpenAsync(t =>
        {
            t.SystemInfo = new JsonObject { ["returnValue"] = true, ["modelName"] = "OLED65CXPUA" };
            t.SoftwareInfo = new JsonObject { ["returnValue"] = true, ["product_name"] = "webOSTV 5.0", ["model_name"] = "HE_DTV_W20H_AFADATAA" };
        });
        await using var _ = tv;
        await using var __ = session;
        var result = await client.ApplyToAllInputsAsync();
        Assert.False(result.Ok);
        Assert.Equal("apply-all-inputs-unsupported", result.ErrorCode);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
    }

    [Fact]
    public void Apply_to_all_inputs_outcome_wording()
    {
        Assert.True(LgTvClient.ApplyAllInputsOutcome("hdrCinema", "ssap", "done", "", true).Confirmed);
        Assert.False(LgTvClient.ApplyAllInputsOutcome("hdrCinema", "ssap", "done", "", false).Confirmed);
        Assert.Contains("alert bridge", LgTvClient.ApplyAllInputsOutcome("", "luna", "", "", false).Message);
    }
}
