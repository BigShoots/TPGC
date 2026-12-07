using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Tpgc.Core.Patterns;
using Tpgc.Generators.MadTpg;

namespace Tpgc.Generators.Tests;

public sealed class MadTpgGeneratorTests
{
    private const int HandshakeCommands = 3; // StartTestPattern, GetBlackWhiteLevel, IsHdrButtonPressed

    private static MadTpgGenerator Create(FakeMadTpg fake, Func<MadTpgOptions, MadTpgOptions>? adjust = null, params int[] portsBefore)
    {
        var options = new MadTpgOptions
        {
            Host = "127.0.0.1",
            Ports = [.. portsBefore, fake.Port],
            ConnectTimeout = TimeSpan.FromSeconds(3),
            HandshakeTimeout = TimeSpan.FromSeconds(3),
            CommandTimeout = TimeSpan.FromSeconds(3),
            SettleTimeout = TimeSpan.FromMilliseconds(400),
            SettleRetryDelay = TimeSpan.FromMilliseconds(10),
        };
        return new MadTpgGenerator(adjust?.Invoke(options) ?? options);
    }

    private static async Task<MadTpgGenerator> ConnectAsync(FakeMadTpg fake, Func<MadTpgOptions, MadTpgOptions>? adjust = null)
    {
        var generator = Create(fake, adjust);
        await generator.ConnectAsync();
        return generator;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public void Crc32_matches_the_standard_check_value()
    {
        Assert.Equal(0xCBF43926u, MadTpgProtocol.Crc32("123456789"u8));
        Assert.Equal(FakeMadTpg.Checksum("mad.\x10\0\0\0"u8), MadTpgProtocol.Crc32("mad.\x10\0\0\0"u8));
    }

    [Fact]
    public void Packets_have_the_documented_layout()
    {
        var module = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var instance = new byte[] { 9, 10, 11, 12, 13, 14, 15, 16 };
        var bytes = MadTpgProtocol.Encode(new MadTpgPacket(0x01020304, module, 7, "madTPG", instance, "ShowRGB", "0.5|0.5|0.5"u8.ToArray()));

        Assert.Equal("mad.", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(bytes.Length - 12, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(FakeMadTpg.Checksum(bytes.AsSpan(0, 8)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
        Assert.Equal(0x01020304u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)));
        Assert.Equal(module, bytes[16..24]);
        Assert.Equal(7, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24)));
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(28)));
        Assert.Equal("madTPG", Encoding.ASCII.GetString(bytes, 32, 6));
        Assert.Equal(instance, bytes[38..46]);
        Assert.Equal(7, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(46)));
        Assert.Equal("ShowRGB", Encoding.ASCII.GetString(bytes, 50, 7));
        Assert.Equal(11, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(57)));
        Assert.Equal("0.5|0.5|0.5", Encoding.ASCII.GetString(bytes, 61, 11));
        Assert.Equal(72, bytes.Length);

        Assert.True(MadTpgProtocol.TryDecode(bytes, out var decoded, out var consumed));
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal("ShowRGB", decoded!.Command);
        Assert.Equal("0.5|0.5|0.5", decoded.ParamsText);
        Assert.Equal(7, decoded.CommandNo);
        Assert.Equal(instance, decoded.Instance);

        Assert.False(MadTpgProtocol.TryDecode(bytes.AsSpan(0, bytes.Length - 1), out _, out _));
        Assert.False(MadTpgProtocol.TryDecode(bytes.AsSpan(0, 5), out _, out _));
        bytes[9] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => MadTpgProtocol.TryDecode(bytes, out _, out _));
    }

    [Fact]
    public void Default_ports_are_tried_in_the_documented_order()
    {
        Assert.Equal([60562, 51130, 54184, 41916, 19902], MadTpgProtocol.DefaultPorts);
    }

    [Fact]
    public async Task Connect_greets_confirms_and_starts_pattern_mode()
    {
        await using var fake = new FakeMadTpg { ProcessId = 1 };
        await using var generator = Create(fake);
        Assert.False(generator.IsConnected);

        await generator.ConnectAsync();

        Assert.True(generator.IsConnected);
        Assert.Equal("0.92.17.0", generator.MadVrVersion);
        Assert.Equal("HTPC", generator.PeerComputerName);
        Assert.Equal(fake.Port, generator.Port);
        Assert.Equal(16, generator.BlackLevel);
        Assert.Equal(235, generator.WhiteLevel);

        var received = fake.Received;
        Assert.Equal(["hello", "confirm", "StartTestPattern", "GetBlackWhiteLevel", "IsHdrButtonPressed"], received.Select(c => c.Command));
        var hello = received[0];
        Assert.Equal("", hello.Component);
        Assert.Equal((uint)Environment.ProcessId, hello.ProcessId);
        var pairs = Encoding.Unicode.GetString(hello.Params);
        Assert.EndsWith("\t", pairs);
        Assert.Contains("exeFile=TPGC\t", pairs);
        Assert.Contains("computerName=", pairs);
        Assert.Equal("", received[1].Component);
        // Command numbers count up from one.
        Assert.Equal([1, 2, 3, 4, 5], received.Select(c => c.CommandNo));
        Assert.Empty(fake.FramingErrors);
    }

    [Fact]
    public async Task Connect_waits_for_confirmation_when_the_other_end_leads()
    {
        await using var fake = new FakeMadTpg { ProcessId = uint.MaxValue };
        await using var generator = Create(fake);

        await generator.ConnectAsync();

        Assert.True(generator.IsConnected);
        Assert.DoesNotContain("confirm", fake.Received.Select(c => c.Command));
        Assert.Empty(fake.FramingErrors);
    }

    [Fact]
    public async Task Connect_moves_on_to_the_next_port()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = Create(fake, null, FreePort());

        await generator.ConnectAsync();

        Assert.True(generator.IsConnected);
        Assert.Equal(fake.Port, generator.Port);
    }

    [Fact]
    public async Task Connect_failure_tells_the_user_what_to_do()
    {
        await using var generator = new MadTpgGenerator(new MadTpgOptions { Host = "127.0.0.1", Ports = [FreePort(), FreePort()], ConnectTimeout = TimeSpan.FromSeconds(3) });

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());

        Assert.Contains("Could not connect to madTPG on 127.0.0.1", ex.Message);
        Assert.Contains("enable LAN access in the madVR tray menu", ex.Message);
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task Connect_fails_when_no_greeting_arrives()
    {
        await using var fake = new FakeMadTpg { AnswerHello = false };
        await using var generator = Create(fake, o => o with { HandshakeTimeout = TimeSpan.FromMilliseconds(200) });

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());

        Assert.Contains("no madTPG hello", ex.Message);
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task Connect_rejects_a_packet_with_a_wrong_checksum()
    {
        await using var fake = new FakeMadTpg { CorruptHello = true };
        await using var generator = Create(fake);

        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());

        Assert.Equal("Could not connect", generator.LastError[..17]);
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task Connect_fails_when_pattern_mode_is_refused()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "StartTestPattern" ? "-"u8.ToArray() : fake.Standard(c);
        await using var generator = Create(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());
        Assert.Contains("refused StartTestPattern", ex.Message);
    }

    [Fact]
    public async Task ShowPatch_before_connecting_is_refused()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = Create(fake);
        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Contains("not connected", ex.Message);
    }

    [Fact]
    public async Task ShowPatch_sends_lut_state_window_and_levels_then_only_what_changes()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 128, B = 0, WindowPercent = 10 });
        // madTPG reported its HDR button as off, so HDR is not touched for an SDR patch.
        Assert.Equal(["Disable3dlut", "SetPatternConfig 10|0|0|20", "ShowRGB 1|0.501961|0"], fake.CommandLog(HandshakeCommands));

        fake.ClearLog();
        await generator.ShowPatchAsync(new PatchRequest { R = 0, G = 0, B = 255, WindowPercent = 10 });
        Assert.Equal(["ShowRGB 0|0|1"], fake.CommandLog());

        fake.ClearLog();
        await generator.ShowPatchAsync(new PatchRequest { R = 64, G = 64, B = 64, WindowPercent = 100 });
        Assert.Equal(["SetPatternConfig 100|0|0|20", "ShowRGB 0.25098|0.25098|0.25098"], fake.CommandLog());
        Assert.Empty(fake.FramingErrors);
    }

    [Fact]
    public async Task ShowPatch_does_not_touch_hdr_when_madTPG_is_already_in_the_right_state()
    {
        await using var fake = new FakeMadTpg { HdrButtonPressed = true };
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 512, G = 512, B = 512, InputMax = 1023, Signal = SignalMode.Hdr10, WindowPercent = 10 });

        Assert.DoesNotContain(fake.CommandLog(), c => c.StartsWith("SetHdrButton"));
        Assert.Contains(fake.CommandLog(), c => c.StartsWith("SetHdrMetadata"));
    }

    [Fact]
    public async Task ShowPatch_constant_apl_is_a_ten_percent_window_on_a_grey_background()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 255, B = 255, WindowPercent = 25, AplPercent = 40 });

        Assert.Contains("SetPatternConfig 10|40|0|20", fake.CommandLog());
    }

    [Fact]
    public async Task ShowPatch_background_is_its_luma_weighted_grey_around_the_requested_window()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);

        // Pure red: BT.709 luma 0.2126, so a 21% grey; the 25% window is kept.
        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 255, B = 255, WindowPercent = 25, Background = new PatchColor(255, 0, 0) });

        Assert.Contains("SetPatternConfig 25|21|0|20", fake.CommandLog());
    }

    [Theory]
    [InlineData(1023, SignalRange.Limited, 502, 25, null, 25, 50)]
    [InlineData(255, SignalRange.Full, 51, 10, 40, 10, 20)]
    [InlineData(255, SignalRange.Full, 0, 25, 40, 10, 40)]
    [InlineData(255, SignalRange.Limited, 16, 25, null, 25, 0)]
    public void Pattern_area_maps_the_background(int inputMax, SignalRange range, double grey, int window, int? apl, int area, int background)
    {
        var patch = new PatchRequest
        {
            R = inputMax, G = inputMax, B = inputMax, InputMax = inputMax, Range = range, WindowPercent = window, AplPercent = apl,
            Background = new PatchColor(grey, grey, grey),
        };
        Assert.Equal((area, background), MadTpgGenerator.PatternArea(patch));
    }

    [Fact]
    public void Pattern_area_without_a_background_is_unchanged()
    {
        Assert.Equal((25, 0), MadTpgGenerator.PatternArea(new PatchRequest { R = 1, G = 1, B = 1, WindowPercent = 25 }));
        Assert.Equal((10, 40), MadTpgGenerator.PatternArea(new PatchRequest { R = 1, G = 1, B = 1, WindowPercent = 25, AplPercent = 40 }));
    }

    [Theory]
    [InlineData(255, SignalRange.Full, 255, 128, 0, "1|0.501961|0")]
    [InlineData(1023, SignalRange.Full, 1023, 512, 0, "1|0.500489|0")]
    [InlineData(255, SignalRange.Limited, 235, 16, 126, "1|0|0.502283")]
    [InlineData(1023, SignalRange.Limited, 940, 64, 502, "1|0|0.5")]
    [InlineData(4095, SignalRange.Limited, 3760, 256, 2008, "1|0|0.5")]
    [InlineData(255, SignalRange.Limited, 255, 0, 16, "1.091324|-0.073059|0")]
    [InlineData(100, SignalRange.Full, 50, 25, 100, "0.5|0.25|1")]
    public void Code_values_become_signal_levels(int inputMax, SignalRange range, double r, double g, double b, string expected)
    {
        var levels = MadTpgGenerator.SignalLevels(new PatchRequest { R = r, G = g, B = b, InputMax = inputMax, Range = range });
        Assert.Equal(expected, string.Join("|", levels.Select(MadTpgGenerator.FormatNumber)));
    }

    [Theory]
    [InlineData(0.5, "0.5")]
    [InlineData(1.0, "1")]
    [InlineData(0.0, "0")]
    [InlineData(-0.0000000001, "0")]
    [InlineData(0.3290, "0.329")]
    [InlineData(0.123456789, "0.12345679")]
    [InlineData(1000, "1000")]
    public void Numbers_are_written_without_trailing_zeros(double value, string expected)
    {
        Assert.Equal(expected, MadTpgGenerator.FormatNumber(value));
    }

    [Fact]
    public async Task Hdr10_patch_presses_the_hdr_button_and_sends_metadata_once()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);
        var patch = new PatchRequest
        {
            R = 520, G = 520, B = 520, InputMax = 1023, Signal = SignalMode.Hdr10, WindowPercent = 10,
            MaxLuminance = 1000, MinLuminance = 0.005, MaxCll = 1000, MaxFall = 400,
        };

        await generator.ShowPatchAsync(patch);
        Assert.Equal(
            [
                "Disable3dlut",
                "SetHdrButton +",
                "SetHdrMetadata 0.708|0.292|0.17|0.797|0.131|0.046|0.3127|0.329|0.005|1000|1000|400",
                "SetPatternConfig 10|0|0|20",
                "ShowRGB 0.508309|0.508309|0.508309",
            ],
            fake.CommandLog(HandshakeCommands));

        fake.ClearLog();
        await generator.ShowPatchAsync(patch with { R = 100 });
        Assert.Equal(["ShowRGB 0.097752|0.508309|0.508309"], fake.CommandLog());

        fake.ClearLog();
        await generator.ShowPatchAsync(patch with { MaxLuminance = 4000 });
        Assert.StartsWith("SetHdrMetadata ", fake.CommandLog()[0]);
        Assert.Contains("|0.005|4000|1000|400", fake.CommandLog()[0]);

        fake.ClearLog();
        await generator.ShowPatchAsync(new PatchRequest { R = 10, G = 10, B = 10, WindowPercent = 10 });
        Assert.Equal(["SetHdrButton -", "ShowRGB 0.039216|0.039216|0.039216"], fake.CommandLog());
    }

    [Theory]
    [InlineData(SignalMode.Hlg)]
    [InlineData(SignalMode.DolbyVision)]
    public async Task Hlg_and_dolby_vision_are_refused(SignalMode mode)
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1, Signal = mode }));

        Assert.Contains("SDR and HDR10 patches only", ex.Message);
        Assert.Empty(fake.CommandLog(HandshakeCommands));
    }

    [Fact]
    public async Task Capabilities_leave_out_what_madTPG_cannot_do()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = Create(fake);
        var caps = generator.Info.Capabilities;
        Assert.True(caps.HasFlag(GeneratorCapabilities.Hdr10 | GeneratorCapabilities.WindowSize | GeneratorCapabilities.ConstantApl | GeneratorCapabilities.Lut3D));
        Assert.False(caps.HasFlag(GeneratorCapabilities.Hlg));
        Assert.False(caps.HasFlag(GeneratorCapabilities.DolbyVision));
    }

    [Fact]
    public async Task The_madVR_3d_lut_is_enabled_on_request()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);
        generator.UseMadVr3dLut = true;

        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });
        Assert.Equal("Enable3dlut", fake.CommandLog(HandshakeCommands)[0]);

        fake.ClearLog();
        generator.UseMadVr3dLut = false;
        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });
        Assert.Equal("Disable3dlut", fake.CommandLog()[0]);
    }

    [Fact]
    public async Task A_refused_lut_switch_is_reported()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "Disable3dlut" ? "-"u8.ToArray() : fake.Standard(c);
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Contains("refused to disable the madVR 3D LUT", ex.Message);
    }

    [Fact]
    public async Task A_patch_refused_while_madTPG_settles_is_retried()
    {
        await using var fake = new FakeMadTpg();
        var refusals = 0;
        fake.Responder = c => c.Command == "ShowRGB" && Interlocked.Increment(ref refusals) <= 2 ? "-"u8.ToArray() : fake.Standard(c);
        await using var generator = await ConnectAsync(fake, o => o with { SettleTimeout = TimeSpan.FromSeconds(5) });

        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });

        Assert.Equal(3, fake.CommandLog().Count(c => c.StartsWith("ShowRGB")));
    }

    [Fact]
    public async Task A_patch_that_stays_refused_is_reported()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "ShowRGB" ? "-"u8.ToArray() : fake.Standard(c);
        await using var generator = await ConnectAsync(fake, o => o with { SettleTimeout = TimeSpan.FromMilliseconds(100) });

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));

        Assert.Contains("could not show the patch", ex.Message);
        Assert.True(generator.IsConnected);
    }

    [Fact]
    public async Task A_command_without_an_answer_times_out()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "ShowRGB" ? null : fake.Standard(c);
        await using var generator = await ConnectAsync(fake, o => o with { CommandTimeout = TimeSpan.FromMilliseconds(150), SettleTimeout = TimeSpan.FromMilliseconds(100) });

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));

        Assert.Contains("could not show the patch", ex.Message);
        Assert.Equal("madTPG did not answer ShowRGB", generator.LastError);
    }

    [Fact]
    public async Task Cancellation_stops_a_patch_in_progress()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "ShowRGB" ? null : fake.Standard(c);
        await using var generator = await ConnectAsync(fake, o => o with { CommandTimeout = TimeSpan.FromSeconds(30) });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }, cts.Token));

        // The session survives; the next patch goes out normally.
        fake.Responder = null;
        await generator.ShowPatchAsync(new PatchRequest { R = 2, G = 2, B = 2 });
        Assert.Empty(fake.FramingErrors);
    }

    [Fact]
    public async Task Cancellation_stops_a_connection_attempt()
    {
        await using var fake = new FakeMadTpg { AnswerHello = false };
        await using var generator = Create(fake, o => o with { HandshakeTimeout = TimeSpan.FromSeconds(30) });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.ConnectAsync(cts.Token));
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task Clear_shows_full_field_black()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);
        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 255, B = 255, WindowPercent = 10 });
        fake.ClearLog();

        await generator.ClearAsync();

        Assert.Equal(["SetPatternConfig 100|0|0|20", "ShowRGB 0|0|0"], fake.CommandLog());
    }

    [Fact]
    public async Task Fullscreen_is_entered_and_left()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);

        await generator.SetFullscreenAsync(true);
        await generator.SetFullscreenAsync(false);
        Assert.Equal(["EnterFullscreen", "LeaveFullscreen"], fake.CommandLog(HandshakeCommands));

        fake.Responder = c => "-"u8.ToArray();
        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.SetFullscreenAsync(true));
        Assert.Contains("did not change fullscreen", ex.Message);
    }

    [Fact]
    public async Task A_3d_lut_is_sent_with_its_slot_and_save_flag()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);
        var file = new byte[96 + 24];
        "3DLT"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(80), 96);
        for (var i = 96; i < file.Length; i++) file[i] = (byte)i;
        var block = MadTpgGenerator.ExtractLutBlock(file);
        Assert.Equal(24, block.Length);

        await generator.Load3dLutAsync(block, 3, save: true, hdr: false);
        await generator.Load3dLutAsync(block, 0, save: false, hdr: true);

        var sdr = fake.Received.Single(c => c.Command == "Load3dlut");
        Assert.Equal(8 + 24, sdr.Params.Length);
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(sdr.Params));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(sdr.Params.AsSpan(4)));
        Assert.Equal(block.ToArray(), sdr.Params[8..]);
        var hdr = fake.Received.Single(c => c.Command == "LoadHdr3dlut");
        Assert.Equal(8 + 24 + 4, hdr.Params.Length);
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(hdr.Params));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(hdr.Params.AsSpan(4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(hdr.Params.AsSpan(32)));
        Assert.Empty(fake.FramingErrors);

        // madVR enables the loaded LUT itself, so the next patch states everything again.
        fake.ClearLog();
        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });
        Assert.Equal("Disable3dlut", fake.CommandLog()[0]);

        Assert.Throws<PatternGeneratorException>(() => MadTpgGenerator.ExtractLutBlock(new byte[200]));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => generator.Load3dLutAsync(block, 5, false, false));
    }

    [Fact]
    public async Task A_refused_3d_lut_is_reported()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "Load3dlut" ? "-"u8.ToArray() : fake.Standard(c);
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.Load3dLutAsync(new byte[16], 0, false, false));
        Assert.Contains("did not accept the 3D LUT", ex.Message);
    }

    [Fact]
    public async Task Disconnect_leaves_pattern_mode_and_says_goodbye()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);

        await generator.DisconnectAsync();
        await fake.WaitForAsync(f => f.Received.Any(c => c.Command == "bye"));

        Assert.False(generator.IsConnected);
        var tail = fake.Received.Select(c => c.Command).TakeLast(2);
        Assert.Equal(["StopTestPattern", "bye"], tail);
        Assert.Equal("", fake.Received[^1].Component);
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ClearAsync());
    }

    [Fact]
    public async Task A_lost_session_is_reported_and_then_reopened()
    {
        await using var fake = new FakeMadTpg();
        await using var generator = await ConnectAsync(fake);
        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });
        fake.DropConnection();

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 2, G = 2, B = 2 }));
        Assert.Contains("connect again", ex.Message);
        Assert.False(generator.IsConnected);

        fake.ClearLog();
        await generator.ShowPatchAsync(new PatchRequest { R = 3, G = 3, B = 3 });
        Assert.True(generator.IsConnected);
        Assert.Equal(2, fake.Connections);
        Assert.Contains("StartTestPattern", fake.CommandLog());
    }

    [Fact]
    public async Task A_goodbye_from_madTPG_ends_the_session()
    {
        await using var fake = new FakeMadTpg();
        fake.Responder = c => c.Command == "ShowRGB" ? null : fake.Standard(c);
        await using var generator = await ConnectAsync(fake);
        var show = generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });
        await fake.WaitForAsync(f => f.Received.Any(c => c.Command == "ShowRGB"));

        await fake.SendByeAsync();

        await Assert.ThrowsAsync<PatternGeneratorException>(() => show);
        Assert.False(generator.IsConnected);
        Assert.Equal("madTPG ended the session", generator.LastError);
    }
}
