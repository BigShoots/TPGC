using System.Text.Json.Nodes;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Patterns;

namespace Tpgc.Lg.Tests;

public class PatternGeneratorTests
{
    private const string Route = "ssap://externalpq/setExternalPqData";

    private static async Task<(FakeTv Tv, LgSession Session, LgTvPatternGenerator Generator)> OpenAsync(Action<FakeTv>? configure = null)
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        configure?.Invoke(tv);
        var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var generator = new LgTvPatternGenerator(session);
        await generator.ConnectAsync();
        return (tv, session, generator);
    }

    private static List<JsonObject> Pattern(FakeTv tv) => tv.RequestsFor(Route)
        .Select(m => (JsonObject)m["payload"]!)
        .Where(p => ((string?)p["command"] ?? "").StartsWith("PTN_"))
        .ToList();

    [Theory]
    [InlineData(100, 3840, 2160, 0, 0, 3840, 2160)]
    [InlineData(25, 3840, 2160, 960, 540, 1920, 1080)]
    [InlineData(10, 3840, 2160, 1313, 739, 1214, 682)]
    [InlineData(1, 3840, 2160, 1728, 972, 384, 216)]
    [InlineData(0.01, 3840, 2160, 1870, 1052, 100, 56)]
    public void A_window_is_centred_and_keeps_the_panel_shape(double percent, int w, int h, int x, int y, int width, int height)
    {
        Assert.Equal(new LgPatternBox(x, y, width, height), LgPatternCommands.CenteredBox(percent, w, h));
    }

    [Theory]
    [InlineData(520, 1023, SignalRange.Full, 520)]
    [InlineData(940, 1023, SignalRange.Limited, 1023)]
    [InlineData(64, 1023, SignalRange.Limited, 0)]
    [InlineData(502, 1023, SignalRange.Limited, 512)]
    [InlineData(4, 1023, SignalRange.Limited, 0)]
    [InlineData(255, 255, SignalRange.Full, 1023)]
    [InlineData(128, 255, SignalRange.Full, 514)]
    [InlineData(235, 255, SignalRange.Limited, 1023)]
    [InlineData(16, 255, SignalRange.Limited, 0)]
    [InlineData(4095, 4095, SignalRange.Full, 1023)]
    [InlineData(2000, 1023, SignalRange.Full, 1023)]
    public void Codes_become_ten_bit(double code, int inputMax, SignalRange range, int expected)
    {
        Assert.Equal(expected, LgPatternCommands.ToTenBit(code, inputMax, range));
    }

    // A 2022 C2 in SDR: codes 64, 256, 512, 940 and 1023 read 0, 4.20, 31.5, 157.4 and 195.6 cd/m2, a 2.4 curve of video levels.
    [Theory]
    [InlineData(0, 255, SignalRange.Full, SignalMode.Sdr, 64)]
    [InlineData(255, 255, SignalRange.Full, SignalMode.Sdr, 940)]
    [InlineData(1023, 1023, SignalRange.Full, SignalMode.Sdr, 940)]
    [InlineData(16, 255, SignalRange.Limited, SignalMode.Sdr, 64)]
    [InlineData(235, 255, SignalRange.Limited, SignalMode.Sdr, 940)]
    [InlineData(84, 1023, SignalRange.Limited, SignalMode.Sdr, 84)]
    [InlineData(1023, 1023, SignalRange.Limited, SignalMode.Sdr, 1023)]
    [InlineData(520, 1023, SignalRange.Full, SignalMode.Hdr10, 520)]
    [InlineData(940, 1023, SignalRange.Limited, SignalMode.Hdr10, 1023)]
    [InlineData(256, 4095, SignalRange.Full, SignalMode.DolbyVision, 64)]
    public void The_tv_takes_video_levels_in_sdr_and_full_range_in_hdr(double code, int inputMax, SignalRange range, SignalMode signal, int expected)
    {
        Assert.Equal(expected, LgPatternCommands.ToTvCode(code, inputMax, range, signal));
    }

    [Fact]
    public async Task A_patch_goes_out_again_when_the_connection_to_the_tv_drops()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;
        int restored = 0;
        session.Restored += attempts => restored++;
        await generator.ShowPatchAsync(new PatchRequest { R = 100, G = 100, B = 100, InputMax = 1023, WindowPercent = 10 });
        var before = Pattern(tv).Count;

        tv.CloseAllConnections();
        await generator.ShowPatchAsync(new PatchRequest { R = 200, G = 200, B = 200, InputMax = 1023, WindowPercent = 10 });

        Assert.Equal(1, restored);
        Assert.Equal(before + 3, Pattern(tv).Count);
        Assert.True(session.Connection.IsOpen);
    }

    [Fact]
    public async Task A_closed_session_is_not_opened_again()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var __ = tv;
        await session.DisposeAsync();
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1, InputMax = 1023 }));
        Assert.False(session.Connection.IsOpen);
    }

    [Fact]
    public async Task A_window_patch_sends_background_patch_and_switch()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest { R = 1023, G = 512, B = 0, InputMax = 1023, WindowPercent = 25, Signal = SignalMode.Hdr10 });

        var sent = Pattern(tv);
        Assert.Equal(["PTN_SINGLE_WINBOX_ATTR", "PTN_SINGLE_WINBOX_ATTR", "PTN_CTRL"], sent.Select(p => (string)p["command"]!));
        Assert.Equal(0, (int)sent[0]["winId"]!);
        Assert.Equal(0, (int)sent[0]["fillR"]!);
        Assert.Equal(3840, (int)sent[0]["width"]!);
        Assert.Equal(1, (int)sent[1]["winId"]!);
        Assert.Equal(1023, (int)sent[1]["fillR"]!);
        Assert.Equal(512, (int)sent[1]["fillG"]!);
        Assert.Equal(0, (int)sent[1]["fillB"]!);
        Assert.Equal(1920, (int)sent[1]["width"]!);
        Assert.Equal(1080, (int)sent[1]["height"]!);
        Assert.Equal(960, (int)sent[1]["startX"]!);
        Assert.Equal(540, (int)sent[1]["startY"]!);
        Assert.Equal(1, (int)sent[1]["programID"]!);
        Assert.Equal("true", (string)sent[2]["enable"]!);
        Assert.Equal(2, (int)sent[2]["numOfBox"]!);
        Assert.Equal(0, (int)sent[2]["ptnType"]!);
    }

    [Fact]
    public async Task The_switch_is_sent_after_every_patch_because_the_tv_applies_colours_only_then()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest { R = 100, G = 100, B = 100, InputMax = 1023, WindowPercent = 10 });
        await generator.ShowPatchAsync(new PatchRequest { R = 200, G = 200, B = 200, InputMax = 1023, WindowPercent = 10 });
        Assert.Equal(2, Pattern(tv).Count(p => (string)p["command"]! == "PTN_CTRL"));

        await generator.ShowPatchAsync(new PatchRequest { R = 200, G = 200, B = 200, InputMax = 1023, WindowPercent = 100 });
        var switches = Pattern(tv).Where(p => (string)p["command"]! == "PTN_CTRL").ToList();
        Assert.Equal(3, switches.Count);
        Assert.Equal(1, (int)switches[2]["numOfBox"]!);
    }

    [Fact]
    public async Task Limited_range_sdr_patches_keep_their_video_levels_on_a_black_background()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest { R = 235, G = 235, B = 235, InputMax = 255, Range = SignalRange.Limited, WindowPercent = 10 });

        var sent = Pattern(tv);
        Assert.Equal(0, (int)sent[0]["fillR"]!);
        Assert.Equal(940, (int)sent[1]["fillR"]!);
    }

    [Fact]
    public async Task A_background_colours_the_full_panel_box_in_ten_bit_video_levels()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest
        {
            R = 235, G = 235, B = 235, InputMax = 255, Range = SignalRange.Limited, WindowPercent = 25,
            Background = new PatchColor(126, 16, 235),
        });

        var sent = Pattern(tv);
        Assert.Equal(0, (int)sent[0]["winId"]!);
        Assert.Equal(3840, (int)sent[0]["width"]!);
        Assert.Equal(504, (int)sent[0]["fillR"]!);
        Assert.Equal(64, (int)sent[0]["fillG"]!);
        Assert.Equal(940, (int)sent[0]["fillB"]!);
        Assert.Equal(1920, (int)sent[1]["width"]!);
        Assert.Equal(940, (int)sent[1]["fillR"]!);
    }

    [Fact]
    public async Task A_constant_picture_level_patch_with_a_background_is_a_ten_percent_window_on_it()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest
        {
            R = 255, G = 255, B = 255, AplPercent = 20, WindowPercent = 50, Background = new PatchColor(51, 51, 51),
        });

        var sent = Pattern(tv);
        Assert.Equal(LgPatternCommands.ToTvCode(51, 255, SignalRange.Full, SignalMode.Sdr), (int)sent[0]["fillR"]!);
        Assert.Equal(LgPatternCommands.CenteredBox(10, 3840, 2160).Width, (int)sent[1]["width"]!);
    }

    [Fact]
    public async Task A_black_background_draws_like_no_background_and_full_field_has_no_background_box()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest { R = 100, G = 100, B = 100, WindowPercent = 10, Background = new PatchColor(0, 0, 0) });
        await generator.ShowPatchAsync(new PatchRequest { R = 100, G = 100, B = 100, WindowPercent = 100, Background = new PatchColor(50, 50, 50) });

        var sent = Pattern(tv);
        Assert.Equal(0, (int)sent[0]["fillR"]!);
        Assert.Equal(0, (int)sent[0]["fillG"]!);
        Assert.Equal(0, (int)sent[0]["fillB"]!);
        Assert.Equal(["PTN_SINGLE_WINBOX_ATTR", "PTN_SINGLE_WINBOX_ATTR", "PTN_CTRL", "PTN_SINGLE_WINBOX_ATTR", "PTN_CTRL"],
            sent.Select(p => (string)p["command"]!));
        Assert.Equal(408, (int)sent[3]["fillR"]!);
    }

    [Fact]
    public async Task Clearing_switches_the_pattern_off_once()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await generator.ClearAsync();
        Assert.Empty(Pattern(tv));

        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1, WindowPercent = 100 });
        await generator.ClearAsync();
        await generator.ClearAsync();

        var switches = Pattern(tv).Where(p => (string)p["command"]! == "PTN_CTRL").ToList();
        Assert.Equal(2, switches.Count);
        Assert.Equal("false", (string)switches[1]["enable"]!);
        Assert.Equal(0, (int)switches[1]["numOfBox"]!);
    }

    [Fact]
    public async Task Older_firmware_that_refuses_the_text_switch_gets_a_boolean()
    {
        var (tv, session, generator) = await OpenAsync(t => t.Handlers[Route] = message =>
        {
            var payload = message["payload"] as JsonObject;
            var refuse = (string?)payload?["command"] == "PTN_CTRL" && payload!["enable"]!.GetValueKind() == System.Text.Json.JsonValueKind.String;
            return refuse ? FakeTv.Rejected(-1, "invalid parameter") : FakeTv.Ok();
        });
        await using var _ = session;
        await using var __ = tv;

        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 255, B = 255, WindowPercent = 100 });
        await generator.ClearAsync();

        var switches = tv.RequestsFor(Route).Select(m => (JsonObject)m["payload"]!).Where(p => (string?)p["command"] == "PTN_CTRL").ToList();
        // Text refused, boolean accepted, then the boolean form is used straight away.
        Assert.Equal(3, switches.Count);
        Assert.Equal(System.Text.Json.JsonValueKind.String, switches[0]["enable"]!.GetValueKind());
        Assert.True((bool)switches[1]["enable"]!);
        Assert.False((bool)switches[2]["enable"]!);
    }

    [Fact]
    public async Task A_switch_failure_after_text_was_accepted_preserves_the_original_error()
    {
        int textSwitches = 0;
        var (tv, session, generator) = await OpenAsync(t => t.Handlers[Route] = message =>
        {
            var payload = (JsonObject)message["payload"]!;
            if ((string?)payload["command"] != "PTN_CTRL") return FakeTv.Ok();
            if (payload["enable"]!.GetValueKind() != System.Text.Json.JsonValueKind.String)
                return FakeTv.Error("500 Application error: not a string");
            return ++textSwitches == 1 ? FakeTv.Ok() : FakeTv.Error("500 Application error: invalid parameter");
        });
        await using var _ = session;
        await using var __ = tv;

        var white = new PatchRequest { R = 940, G = 940, B = 940, InputMax = 1023, Range = SignalRange.Limited, Signal = SignalMode.Hdr10 };
        await generator.ShowPatchAsync(white);
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.ShowPatchAsync(white with { R = 64, G = 64, B = 64 }));

        Assert.Contains("500 Application error: invalid parameter", error.Message);
        var switches = Pattern(tv).Where(p => (string?)p["command"] == "PTN_CTRL").ToList();
        Assert.Equal(2, switches.Count);
        Assert.All(switches, command => Assert.Equal("true", (string?)command["enable"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_driver_error_while_a_pattern_is_active_gets_one_restart(bool recovers)
    {
        int enables = 0;
        var (tv, session, generator) = await OpenAsync(t => t.Handlers[Route] = message =>
        {
            var payload = (JsonObject)message["payload"]!;
            if ((string?)payload["command"] != "PTN_CTRL" || (string?)payload["enable"] != "true")
                return FakeTv.Ok();
            return ++enables == 2 || (enables == 3 && !recovers)
                ? FakeTv.Error("500 Application error: Driver error while executing the command")
                : FakeTv.Ok();
        });
        await using var _ = session;
        await using var __ = tv;

        var black = new PatchRequest { R = 64, G = 64, B = 64, Range = SignalRange.Limited, InputMax = 1023, Signal = SignalMode.Hdr10 };
        var white = black with { R = 940, G = 940, B = 940 };
        await generator.ShowPatchAsync(black);
        if (recovers)
        {
            await generator.ShowPatchAsync(white);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(white));
            Assert.Contains("Driver error while executing the command", failure.Message);
            Assert.Contains("Pattern restart failed", failure.Message);
        }

        var requests = Pattern(tv);
        Assert.Equal(["true", "true", "false", "true"],
            requests.Where(p => (string?)p["command"] == "PTN_CTRL").Select(p => (string?)p["enable"]));
        Assert.Equal([0, 1023, 1023],
            requests.Where(p => (string?)p["command"] == "PTN_SINGLE_WINBOX_ATTR" && (int?)p["winId"] == 1)
                .Select(p => (int)p["fillR"]!));

        await generator.ClearAsync();
        Assert.Equal("false", (string?)Pattern(tv)[^1]["enable"]);
    }

    [Fact]
    public async Task A_tv_that_refuses_the_pattern_gives_a_clear_error()
    {
        var (tv, session, generator) = await OpenAsync(t => t.Handlers[Route] = _ => FakeTv.Rejected(-1000, "unknown command"));
        await using var _ = session;
        await using var __ = tv;

        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.ShowPatchAsync(new PatchRequest { R = 255, G = 255, B = 255, WindowPercent = 100 }));
        Assert.Contains("refused", error.Message);
        Assert.Contains("unknown command", error.Message);
    }

    [Fact]
    public async Task Constant_picture_level_is_refused_and_a_disconnected_generator_shows_nothing()
    {
        var (tv, session, generator) = await OpenAsync();
        await using var _ = session;
        await using var __ = tv;

        await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1, AplPercent = 20 }));
        await generator.DisconnectAsync();
        Assert.False(generator.IsConnected);
        await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Empty(Pattern(tv));
    }
}

public class PatternBoxTests
{
    private const string Route = "ssap://externalpq/setExternalPqData";

    [Fact]
    public async Task Boxes_are_sent_in_order_in_panel_pixels_then_switched_on()
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        await using var __ = tv;
        await using var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var generator = new LgTvPatternGenerator(session);
        await generator.ConnectAsync();

        var boxes = DiagnosticPatterns.Boxes(DiagnosticPattern.ColorBars)!;
        await generator.ShowBoxesAsync(boxes, SignalMode.Sdr);

        var sent = tv.RequestsFor(Route).Select(m => (JsonObject)m["payload"]!).ToList();
        Assert.Equal(boxes.Count + 1, sent.Count);
        Assert.Equal("PTN_CTRL", (string)sent[^1]["command"]!);
        Assert.Equal(boxes.Count, (int)sent[^1]["numOfBox"]!);
        Assert.Equal(3840, (int)sent[0]["width"]!);
        // The first bar is 75% white: 191 of 255, so 720 between 64 and 940.
        Assert.Equal(1, (int)sent[1]["winId"]!);
        Assert.Equal(720, (int)sent[1]["fillR"]!);
        Assert.All(sent.Take(boxes.Count), p =>
        {
            Assert.True((int)p["width"]! >= LgPatternCommands.MinWidth);
            Assert.True((int)p["height"]! >= LgPatternCommands.MinHeight);
            Assert.True((int)p["startX"]! + (int)p["width"]! <= 3840);
        });
    }

    [Fact]
    public async Task More_than_ten_boxes_are_refused()
    {
        var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        await using var __ = tv;
        await using var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        var generator = new LgTvPatternGenerator(session);
        await generator.ConnectAsync();
        var many = Enumerable.Range(0, 11).Select(i => new PatternBox(0, 0, 0.1, 0.1, i, i, i)).ToList();
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowBoxesAsync(many, SignalMode.Sdr));
    }
}
