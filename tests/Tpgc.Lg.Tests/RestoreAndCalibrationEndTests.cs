using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

/// <summary>Ending calibration mode and reuploading a saved calibration, as the reference does.</summary>
public class RestoreAndCalibrationEndTests
{
    private static async Task<(FakeTv Tv, LgSession Session)> OpenAsync(string pictureMode = "cinema")
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.Settings["picture"] = new JsonObject { ["pictureMode"] = pictureMode };
        return (tv, await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions()));
    }

    private static string[] Commands(FakeTv tv) => tv.CalibrationWrites.Select(p => (string)p["command"]!).ToArray();

    private static void Script(FakeTv tv, string command, params JsonObject?[] replies)
    {
        var queue = new ConcurrentQueue<JsonObject?>();
        foreach (var reply in replies)
        {
            queue.Enqueue(reply);
        }

        tv.CalibrationScript[command] = queue;
    }

    private static LgCalibrationRecord SdrRecord() => new() { PictureMode = "cinema", Signal = "sdr", Kind = "greyscale", Dpg = new int[3072] };

    private static LgDolbyVisionMeasurements Dv() => new() { WhiteLuminance = 700, BlackLuminance = 0, RedX = 0.68, RedY = 0.32, GreenX = 0.265, GreenY = 0.69, BlueX = 0.15, BlueY = 0.06 };

    [Fact]
    public async Task Ending_calibration_mode_for_an_unmapped_mode_still_sends_cal_end_without_a_picture_mode()
    {
        var (tv, session) = await OpenAsync("vivid");
        await using var _ = tv;
        await using var __ = session;
        var result = await LgCalibrationSession.EndForPictureModeAsync(session, "vivid", "sdr");
        Assert.True(result.Ok, result.Message);
        var write = Assert.Single(tv.CalibrationWrites);
        Assert.Equal(LgCalibrationCommands.End, (string)write["command"]!);
        Assert.False(write.ContainsKey("picMode"));
    }

    [Fact]
    public async Task Ending_calibration_mode_without_a_mode_does_not_ask_the_tv_and_omits_the_picture_mode()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var reads = tv.RequestsFor("ssap://settings/getSystemSettings").Count();
        var result = await LgCalibrationSession.EndForPictureModeAsync(session, "", null);
        Assert.True(result.Ok, result.Message);
        Assert.Equal(reads, tv.RequestsFor("ssap://settings/getSystemSettings").Count());
        Assert.False(Assert.Single(tv.CalibrationWrites).ContainsKey("picMode"));
    }

    [Fact]
    public async Task Ending_calibration_mode_for_a_mapped_mode_names_it()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Assert.True((await LgCalibrationSession.EndForPictureModeAsync(session, "cinema", "sdr")).Ok);
        Assert.Equal("cinema", (string)Assert.Single(tv.CalibrationWrites)["picMode"]!);
    }

    [Fact]
    public async Task A_record_without_data_is_refused_before_calibration_mode_is_entered()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await LgCalibrationRestore.RestoreAsync(session, new LgCalibrationRecord { PictureMode = "cinema", Signal = "sdr", Kind = "greyscale" }, null);
        Assert.False(result.Ok);
        Assert.Equal("restore-record-empty", result.ErrorCode);
        Assert.Empty(tv.CalibrationWrites);
    }

    [Theory]
    [InlineData("", "sdr")]
    [InlineData("cinema", "")]
    [InlineData("cinema", "hlg")]
    public async Task A_1d_restore_needs_the_saved_mode_and_signal(string mode, string signal)
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await LgCalibrationRestore.RestoreAsync(session, SdrRecord() with { PictureMode = mode, Signal = signal }, null);
        Assert.Equal("restore-context-missing", result.ErrorCode);
        Assert.Empty(tv.CalibrationWrites);
    }

    [Fact]
    public async Task A_1d_restore_needs_the_generator_on_the_saved_signal()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await LgCalibrationRestore.RestoreAsync(session, SdrRecord(), new LgRestoreGeneratorState("hdr10", 2));
        Assert.Equal("generator-signal-mismatch", result.ErrorCode);
        Assert.Contains("Select SDR output on the generator", result.Message);
        Assert.Empty(tv.CalibrationWrites);
        Assert.True((await LgCalibrationRestore.RestoreAsync(session, SdrRecord(), new LgRestoreGeneratorState("sdr", 2))).Ok);
    }

    [Fact]
    public async Task A_dolby_vision_restore_needs_the_relative_map_mode()
    {
        var (tv, session) = await OpenAsync("dolbyHdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var record = new LgCalibrationRecord { PictureMode = "dolbyHdrCinema", Signal = "dv", Kind = "dv_config", DvConfig = Dv() };
        var result = await LgCalibrationRestore.RestoreAsync(session, record, new LgRestoreGeneratorState("dv", 1));
        Assert.Equal("dv-map-mode-not-relative", result.ErrorCode);
        Assert.Contains("Absolute (1)", result.Message);
        Assert.Empty(tv.CalibrationWrites);

        // An unknown map mode (no PGenerator state) is refused too, as the reference does.
        var unknown = await LgCalibrationRestore.RestoreAsync(session, record, null);
        Assert.Equal("dv-map-mode-not-relative", unknown.ErrorCode);
        Assert.Empty(tv.CalibrationWrites);

        var ok = await LgCalibrationRestore.RestoreAsync(session, record, new LgRestoreGeneratorState("dv", 2));
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal([LgCalibrationCommands.Start, LgCalibrationCommands.DolbyVisionConfig, LgCalibrationCommands.End], Commands(tv));
    }

    [Fact]
    public async Task A_1d_restore_enters_uploads_and_leaves_calibration_mode()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var result = await LgCalibrationRestore.RestoreAsync(session, SdrRecord(), new LgRestoreGeneratorState("sdr", null));
        Assert.True(result.Ok, result.Message);
        Assert.False(result.CalibrationModeHeld);
        Assert.Equal([LgCalibrationCommands.Start, LgCalibrationCommands.Bt709Matrix, LgCalibrationCommands.Lut1d, LgCalibrationCommands.End], Commands(tv));
    }

    [Fact]
    public async Task A_failed_upload_still_leaves_calibration_mode()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Script(tv, LgCalibrationCommands.Lut1d, FakeTv.Rejected(20, "Driver error while executing the command"));
        var result = await LgCalibrationRestore.RestoreAsync(session, SdrRecord(), null);
        Assert.False(result.Ok);
        Assert.Equal(LgCalibrationCommands.End, Commands(tv).Last());
        Assert.False(result.CalibrationModeHeld);
    }

    [Fact]
    public async Task A_failed_entry_is_followed_by_cal_end_and_reported()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Script(tv, LgCalibrationCommands.Start, FakeTv.Rejected(20, "Driver error while executing the command"));
        var result = await LgCalibrationRestore.RestoreAsync(session, SdrRecord(), null);
        Assert.False(result.Ok);
        Assert.StartsWith("Archive restore failed", result.Message);
        Assert.Equal([LgCalibrationCommands.Start, LgCalibrationCommands.End], Commands(tv));
    }

    [Fact]
    public async Task An_unconfirmed_exit_after_the_upload_is_reported_as_held()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        Script(tv, LgCalibrationCommands.End, FakeTv.Rejected(20, "Driver error while executing the command"));
        var result = await LgCalibrationRestore.RestoreAsync(session, SdrRecord(), null);
        Assert.False(result.Ok);
        Assert.Equal("calibration-exit-unconfirmed", result.ErrorCode);
        Assert.True(result.CalibrationModeHeld);
        Assert.Contains("calibration exit is unconfirmed", result.Message);
    }

    [Fact]
    public async Task A_3d_restore_without_a_saved_mode_uses_the_active_mode_and_leaves_calibration_mode()
    {
        var (tv, session) = await OpenAsync();
        await using var _ = tv;
        await using var __ = session;
        var record = new LgCalibrationRecord { Signal = "sdr", Kind = "3d_lut", Lut3d = LgLuts.Unity3d(33) };
        var result = await LgCalibrationRestore.RestoreAsync(session, record, new LgRestoreGeneratorState("hdr10", 1));
        Assert.True(result.Ok, result.Message);
        var commands = Commands(tv);
        Assert.Equal(LgCalibrationCommands.Start, commands.First());
        Assert.Equal(LgCalibrationCommands.End, commands.Last());
        Assert.Equal(1, commands.Count(c => c == LgCalibrationCommands.End));
    }

    [Fact]
    public async Task An_hdr10_3d_restore_goes_to_the_bt2020_slot()
    {
        var (tv, session) = await OpenAsync("hdrCinema");
        await using var _ = tv;
        await using var __ = session;
        var record = new LgCalibrationRecord { PictureMode = "hdrCinema", Signal = "hdr10", Kind = "3d_lut", Lut3d = LgLuts.Unity3d(33) };
        var result = await LgCalibrationRestore.RestoreAsync(session, record, new LgRestoreGeneratorState("hdr10", null));
        Assert.True(result.Ok, result.Message);
        var commands = Commands(tv);
        Assert.Contains(LgCalibrationCommands.Bt2020Lut3d, commands);
        Assert.DoesNotContain(LgCalibrationCommands.Bt709Lut3d, commands);
    }
}
