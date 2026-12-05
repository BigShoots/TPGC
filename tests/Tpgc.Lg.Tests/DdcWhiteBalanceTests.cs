using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Calibration.Greyscale;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

/// <summary>
/// White balance as a 1D LUT upload in calibration mode: the LG ladder slots, the LUT build, the
/// write on 2022-and-later sets and on 2021-and-older sets, and the last requested picture mode.
/// </summary>
public class DdcWhiteBalanceTests
{
    private static readonly LgPictureScope ExpertSdr = new() { TvInput = "hdmi2", PictureMode = "expert1", SignalMode = "sdr" };

    private static async Task<(FakeTv Tv, LgSession Session, LgTvClient Client)> OpenAsync(Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = "expert1", ["contrast"] = 85 };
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

    private static string[] Commands(FakeTv tv) => tv.CalibrationWrites.Select(p => LgJson.Text(p, "command")).ToArray();

    private static ushort[] LastLut(FakeTv tv) => LgLuts.Decode1d(tv.CalibrationWrites.Last(p => LgJson.Text(p, "command") == LgCalibrationCommands.Lut1d))!;

    /// <summary>A write of one channel of one slot through the same builder the RGB controls use.</summary>
    private static JsonObject Edit(JsonObject picture, LgWhiteBalanceTarget target, string channel, int value) =>
        LgWhiteBalancePoints.BuildWrite(picture, target, channel, value)!;

    // ---- slots and targets ----

    [Fact]
    public void Ladder_steps_map_to_their_1d_lut_slot()
    {
        Assert.Equal(26, LgDdcWhiteBalance.Labels(LgDdcLayout.Sdr26).Count);
        Assert.Equal(20, LgDdcWhiteBalance.Labels(LgDdcLayout.Hdr20).Count);
        Assert.Equal(0, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Sdr26, 2.3));
        Assert.Equal(13, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Sdr26, 50));
        Assert.Equal(23, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Sdr26, 99));
        Assert.Equal(23, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Sdr26, 100));
        Assert.Equal(25, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Sdr26, 109));
        Assert.Equal(-1, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Sdr26, 2.5));
        Assert.Equal(0, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Hdr20, 1.4));
        Assert.Equal(19, LgDdcWhiteBalance.SlotFor(LgDdcLayout.Hdr20, 100));
        Assert.Equal(LgDdcLayout.Hdr20, LgDdcWhiteBalance.LayoutFor("dv"));
        Assert.Equal(LgDdcLayout.Hdr20, LgDdcWhiteBalance.LayoutFor("hdr10"));
        Assert.Equal(LgDdcLayout.Sdr26, LgDdcWhiteBalance.LayoutFor("sdr"));
    }

    [Fact]
    public void A_ladder_target_uses_the_slot_index_not_the_22_point_menu()
    {
        // 5 % is menu point 1 of the 22, but slot 3 of the 26.
        Assert.Equal(1, LgWhiteBalancePoints.Target(5).Index);
        var ladder = LgWhiteBalancePoints.Target(5, LgDdcLayout.Sdr26);
        Assert.True(ladder.IsAdjustable);
        Assert.True(ladder.IsDdc);
        Assert.Equal(3, ladder.Index);
        // 2.3 % has no menu point but is the first slot.
        Assert.Equal(LgWhiteBalanceTargetKind.Unsupported, LgWhiteBalancePoints.Target(2.3).Kind);
        Assert.Equal(0, LgWhiteBalancePoints.Target(2.3, LgDdcLayout.Sdr26).Index);
        // HDR ladder: 100 % is the last of the 20 slots.
        Assert.Equal(19, LgWhiteBalancePoints.Target(100, LgDdcLayout.Hdr20).Index);
        Assert.Equal(LgWhiteBalanceTargetKind.ReadOnly, LgWhiteBalancePoints.Target(0, LgDdcLayout.Hdr20).Kind);
        Assert.Equal(LgWhiteBalanceTargetKind.Unsupported, LgWhiteBalancePoints.Target(7.5, LgDdcLayout.Sdr26).Kind);
        Assert.False(LgWhiteBalancePoints.Target(5, null).IsDdc);
    }

    // ---- LUT build ----

    [Fact]
    public void Zero_offsets_upload_the_baseline_unchanged()
    {
        var lut = LgDdcWhiteBalance.BuildLut(LgDdcLayout.Sdr26, null, LgDdcOffsets.Zero(LgDdcLayout.Sdr26));
        Assert.Equal(LgDdcWhiteBalance.Unity(), lut);
    }

    [Fact]
    public void An_rgb_offset_moves_the_tint_around_the_mean_and_brightness_moves_every_channel()
    {
        var offsets = LgDdcOffsets.Zero(LgDdcLayout.Sdr26);
        offsets.Red[13] = 1;
        var lut = LgDdcWhiteBalance.BuildLut(LgDdcLayout.Sdr26, null, offsets);
        // Slot 13 (50 %) sits on sample 469: identity 15008, one unit is round(15008 * 0.018) = 270.
        Assert.Equal(15008 + 180, lut[469]);
        Assert.Equal(15008 - 90, lut[1024 + 469]);
        Assert.Equal(15008 - 90, lut[2048 + 469]);
        Assert.Equal(0, lut[0]);
        Assert.Equal(1023 * 32, lut[2048 + 1023]);

        var brighter = LgDdcOffsets.Zero(LgDdcLayout.Sdr26);
        brighter.Luminance[13] = 1;
        var lum = LgDdcWhiteBalance.BuildLut(LgDdcLayout.Sdr26, null, brighter);
        Assert.Equal(15008 + 270, lum[469]);
        Assert.Equal(15008 + 270, lum[1024 + 469]);
        Assert.Equal(15008 + 270, lum[2048 + 469]);
        // Half way to the next slot (512) the offset is interpolated.
        Assert.InRange(lum[490] - 490 * 32, 1, 269);
    }

    [Fact]
    public void The_sdr_top_guard_keeps_legal_white_close_to_the_99_percent_slot()
    {
        var offsets = LgDdcOffsets.Zero(LgDdcLayout.Sdr26);
        offsets.Red[24] = 50;
        var lut = LgDdcWhiteBalance.BuildLut(LgDdcLayout.Sdr26, null, offsets);
        // Without the guard red would lead green by about 7200 at sample 940; the guard holds it
        // to four units of the step there (4 * 541).
        Assert.InRange(lut[940] - lut[1024 + 940], 2100, 2170);
    }

    [Fact]
    public void The_hdr_bottom_guard_keeps_the_darkest_slots_within_15_percent_of_the_baseline()
    {
        var offsets = LgDdcOffsets.Zero(LgDdcLayout.Hdr20);
        offsets.Luminance[0] = 50;
        var lut = LgDdcWhiteBalance.BuildLut(LgDdcLayout.Hdr20, null, offsets);
        // Slot 0 sits on sample 14: identity 448, at most 448 * 1.15.
        Assert.Equal(515, lut[14]);
        Assert.Equal(515, lut[1024 + 14]);
    }

    // ---- writes ----

    [Fact]
    public async Task A_ladder_edit_is_a_1d_lut_upload_in_calibration_mode_that_stays_on()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var picture = client.GetDdcWhiteBalance("expert1", "sdr");
        Assert.Equal(26, picture["whiteBalanceRed"]!.AsArray().Count);
        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);

        var first = await client.SetDdcWhiteBalanceAsync(Edit(picture, target, "r", 1), ExpertSdr, null, true);
        Assert.True(first.Accepted, first.Message);
        Assert.True(first.CalibrationModeHeld);
        Assert.Equal(LgCalibrationCommands.Start, Commands(tv)[0]);
        Assert.Contains(LgCalibrationCommands.Lut1d, Commands(tv));
        Assert.DoesNotContain(LgCalibrationCommands.End, Commands(tv));
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
        Assert.Equal(15008 + 180, LastLut(tv)[469]);
        Assert.Equal(1, LgWhiteBalancePoints.Read(first.Picture, "whiteBalanceRed", 13));

        // The next edit goes into the held session, built on the same baseline (not stacked).
        var starts = Commands(tv).Count(c => c == LgCalibrationCommands.Start);
        var second = await client.SetDdcWhiteBalanceAsync(Edit(first.Picture, target, "r", 2), ExpertSdr, first.Calibration, true);
        Assert.True(second.Accepted, second.Message);
        Assert.Equal(starts, Commands(tv).Count(c => c == LgCalibrationCommands.Start));
        Assert.Equal(15008 + 360, LastLut(tv)[469]);
        Assert.Equal(2, LgWhiteBalancePoints.Read(client.GetDdcWhiteBalance("expert1", "sdr"), "whiteBalanceRed", 13));
    }

    [Fact]
    public async Task Without_keeping_calibration_mode_the_upload_ends_it()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);
        var result = await client.SetDdcWhiteBalanceAsync(Edit(client.GetDdcWhiteBalance("expert1", "sdr"), target, "b", -3), ExpertSdr, null, false);
        Assert.True(result.Accepted, result.Message);
        Assert.False(result.CalibrationModeHeld);
        Assert.Equal(LgCalibrationCommands.End, Commands(tv).Last());
    }

    [Fact]
    public async Task Another_1d_lut_upload_makes_the_written_tables_stale()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);
        var write = await client.SetDdcWhiteBalanceAsync(Edit(client.GetDdcWhiteBalance("expert1", "sdr"), target, "g", 4), ExpertSdr, null, false);
        Assert.True(write.Accepted, write.Message);
        Assert.Equal(4, LgWhiteBalancePoints.Read(client.GetDdcWhiteBalance("expert1", "sdr"), "whiteBalanceGreen", 13));

        var other = await LgCalibrationSession.ForPictureModeAsync(session, "expert1", "sdr");
        Assert.True((await other.Upload1dLutAsync(LgDdcWhiteBalance.Unity().Select(v => (double)v).ToArray())).Ok);
        Assert.Equal(0, LgWhiteBalancePoints.Read(client.GetDdcWhiteBalance("expert1", "sdr"), "whiteBalanceGreen", 13));
    }

    [Fact]
    public async Task An_unmapped_picture_mode_is_refused_without_sending()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);
        var result = await client.SetDdcWhiteBalanceAsync(Edit(client.GetDdcWhiteBalance("vivid", "sdr"), target, "r", 1), ExpertSdr with { PictureMode = "vivid" }, null, true);
        Assert.False(result.Accepted);
        Assert.Contains("not mapped", result.Message);
        Assert.Empty(tv.CalibrationWrites);
    }

    [Fact]
    public async Task A_held_session_for_another_mode_is_not_written_into()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var held = await LgCalibrationSession.ForPictureModeAsync(session, "cinema", "sdr");
        Assert.True((await held.StartAsync()).Ok);
        var before = tv.CalibrationWrites.Count;
        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);
        var result = await client.SetDdcWhiteBalanceAsync(Edit(client.GetDdcWhiteBalance("expert1", "sdr"), target, "r", 1), ExpertSdr, held, true);
        Assert.False(result.Accepted);
        Assert.Equal("calibration-mode-other-picture-mode", result.ErrorCode);
        Assert.Equal(before, tv.CalibrationWrites.Count);
    }

    [Fact]
    public async Task A_2021_set_takes_a_22_point_white_balance_write_as_a_1d_lut_upload()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        Assert.True(session.Generation.DdcOnlyWhiteBalance);
        var picture = client.GetDdcWhiteBalance("cinema", "sdr");
        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);
        var result = await client.SetPictureSettingsAsync(Edit(picture, target, "r", 1), ExpertSdr with { PictureMode = "cinema" });
        Assert.True(result.Accepted, result.Message);
        Assert.Equal("calibration.1d_lut", result.Route);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
        Assert.Contains(LgCalibrationCommands.Lut1d, Commands(tv));
        Assert.Equal(LgCalibrationCommands.End, Commands(tv).Last());
        Assert.Equal(15008 + 180, LastLut(tv)[469]);
    }

    [Fact]
    public async Task A_2021_set_write_without_the_tables_is_still_refused_without_sending()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        var result = await client.SetPictureSettingsAsync(new JsonObject { ["whiteBalanceRed"] = new JsonArray(1, 0, 0) }, ExpertSdr with { PictureMode = "cinema" });
        Assert.False(result.Accepted);
        Assert.Equal("ddc-only-white-balance", result.ErrorCode);
        Assert.Empty(tv.CalibrationWrites);
        Assert.Empty(tv.RequestsFor("ssap://settings/setSystemSettings"));
    }

    // ---- the last requested picture mode ----

    [Fact]
    public async Task The_last_requested_mode_is_recorded_per_connection_and_used_by_the_probe()
    {
        var (tv, session, client) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.Equal("", client.LastRequestedPictureMode);
        var selection = await client.SelectPictureModeAsync("cinema", "hdmi2", "sdr");
        Assert.True(selection.Verified, selection.Message);
        Assert.Equal("cinema", client.LastRequestedPictureMode);
        var probe = await client.ProbePictureModeAsync("expert1", "sdr");
        Assert.False(probe.LastWrittenMatches);
        Assert.True((await client.ProbePictureModeAsync("cinema", "sdr")).LastWrittenMatches);

        // A refused label records nothing; a new connection starts empty.
        await client.SelectPictureModeByLabelAsync("not a mode", "hdmi2", "sdr");
        Assert.Equal("cinema", client.LastRequestedPictureMode);
        Assert.Equal("", new LgTvClient(session).LastRequestedPictureMode);
    }

    [Fact]
    public async Task A_2021_reset_without_a_mode_uses_the_last_requested_mode()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        var selection = await client.SelectPictureModeAsync("expert2", "hdmi2", "sdr");
        Assert.True(selection.Switched, selection.Message);
        var result = await client.ResetPictureSettingsAsync(ExpertSdr with { PictureMode = "" });
        Assert.Equal("expert2", result.PictureMode);
        Assert.Equal("last-requested", result.PictureModeSource);
        Assert.NotNull(result.Probe);
        Assert.False(result.Probe!.Readable);
    }

    [Fact]
    public async Task A_2021_reset_without_a_mode_falls_back_to_the_last_1d_lut_mode_then_the_signal_default()
    {
        var (tv, session, client) = await OpenAsync(AsC1);
        await using var _ = tv;
        await using var __ = session;
        var fallback = await client.ResetPictureSettingsAsync(ExpertSdr with { PictureMode = "" });
        Assert.Equal("cinema", fallback.PictureMode);
        Assert.Equal("signal-default", fallback.PictureModeSource);
        Assert.Equal("hdrCinema", client.ResolveDdcPictureMode(null, "hdr10"));
        Assert.Equal("dolbyVisionCinema", client.ResolveDdcPictureMode(null, "dv"));

        var target = LgWhiteBalancePoints.Target(50, LgDdcLayout.Sdr26);
        var write = await client.SetDdcWhiteBalanceAsync(Edit(client.GetDdcWhiteBalance("expert1", "sdr"), target, "r", 1), ExpertSdr, null, false);
        Assert.True(write.Accepted, write.Message);
        var saved = await client.ResetPictureSettingsAsync(ExpertSdr with { PictureMode = "" });
        Assert.Equal("expert1", saved.PictureMode);
        Assert.Equal("ddc-calibration", saved.PictureModeSource);
    }
}
