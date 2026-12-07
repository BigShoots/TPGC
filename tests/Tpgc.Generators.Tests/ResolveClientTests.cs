using System.Net;
using System.Net.Sockets;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.Generators.Resolve;
using Xunit;

namespace Tpgc.Generators.Tests;

public class ResolveClientTests
{
    [Fact]
    public void The_output_follows_the_bit_depth_the_software_states()
    {
        static ResolvePattern Pattern(int bits) => new(512, 512, 512, 0, 0, 0, bits, 0.45, 0.45, 0.1, 0.1);
        var rgb8 = new PGeneratorConfig { BitDepth = 8, ColorFormat = PGeneratorColorFormat.Rgb, Signal = SignalMode.Sdr };
        Assert.Equal(10, ResolveProtocol.OutputBitDepth(Pattern(10), rgb8));
        Assert.Null(ResolveProtocol.OutputBitDepth(Pattern(8), rgb8));
        Assert.Null(ResolveProtocol.OutputBitDepth(Pattern(16), rgb8));
        Assert.Null(ResolveProtocol.OutputBitDepth(Pattern(10), null));
        Assert.Null(ResolveProtocol.OutputBitDepth(Pattern(8), rgb8 with { BitDepth = 10, ColorFormat = PGeneratorColorFormat.YCbCr422 }));
        Assert.Null(ResolveProtocol.OutputBitDepth(Pattern(10), rgb8 with { Signal = SignalMode.DolbyVision }));
    }

    [Fact]
    public void Patches_use_the_pgenerator_output_mode_and_never_ask_for_another()
    {
        var hlg = new PGeneratorConfig { BitDepth = 10, Signal = SignalMode.Hlg };
        Assert.Equal(SignalMode.Hlg, ResolveProtocol.PatchSignal(hlg, hdrRequested: false));
        Assert.Equal(SignalMode.Sdr, ResolveProtocol.PatchSignal(hlg with { Signal = SignalMode.Sdr }, hdrRequested: true));
        Assert.Equal(SignalMode.DolbyVision, ResolveProtocol.PatchSignal(hlg with { Signal = SignalMode.DolbyVision }, hdrRequested: false));
        // Other generators follow the HDR check box.
        Assert.Equal(SignalMode.Hdr10, ResolveProtocol.PatchSignal(null, hdrRequested: true));
        Assert.Equal(SignalMode.Sdr, ResolveProtocol.PatchSignal(null, hdrRequested: false));
    }

    [Fact]
    public void Parses_the_standard_message()
    {
        var p = ResolveProtocol.Parse(ResolveProtocol.Message(512, 256, 1023, 10, 0.25, 0.25, 0.5, 0.5, 64, 64, 64))!;
        Assert.Equal((512, 256, 1023, 10), (p.Red, p.Green, p.Blue, p.Bits));
        Assert.Equal((64, 64, 64), (p.BackgroundRed, p.BackgroundGreen, p.BackgroundBlue));
        Assert.Equal(1023, p.InputMax);
        Assert.Equal(25, p.AreaPercent);
        Assert.False(p.IsFullField);
    }

    [Fact]
    public void Parses_comma_decimals_missing_geometry_and_the_shapes_form()
    {
        var p = ResolveProtocol.Parse("<calibration><color red=\"235\" green=\"235\" blue=\"235\"/><geometry x=\"0,4\" y=\"0,4\" cx=\"0,2\" cy=\"0,2\"/></calibration>")!;
        Assert.Equal(8, p.Bits);
        Assert.Equal(0.4, p.X, 6);
        Assert.Equal(4, p.AreaPercent);
        var full = ResolveProtocol.Parse("<calibration><color red=\"1\" green=\"2\" blue=\"3\"/></calibration>")!;
        Assert.True(full.IsFullField);
        var shapes = ResolveProtocol.Parse(
            "<calibration><shapes><rectangle><color red=\"16\" green=\"16\" blue=\"16\" bits=\"8\"/><geometry x=\"0\" y=\"0\" cx=\"1\" cy=\"1\"/></rectangle>" +
            "<rectangle><colex red=\"200\" green=\"100\" blue=\"50\" bits=\"8\"/><geometry x=\"0.45\" y=\"0.45\" cx=\"0.1\" cy=\"0.1\"/></rectangle></shapes></calibration>")!;
        Assert.Equal((200, 100, 50), (shapes.Red, shapes.Green, shapes.Blue));
        Assert.Equal((16, 16, 16), (shapes.BackgroundRed, shapes.BackgroundGreen, shapes.BackgroundBlue));
        Assert.Equal(1, shapes.AreaPercent);
        Assert.Null(ResolveProtocol.Parse("<calibration/>"));
        Assert.Null(ResolveProtocol.Parse("not xml"));
    }

    [Fact]
    public void Patch_follows_the_software_unless_a_size_is_forced()
    {
        var p = ResolveProtocol.Parse(ResolveProtocol.Message(940, 940, 940, 10, 0.4, 0.4, 0.3, 0.3))!;
        var patch = ResolveProtocol.ToPatch(p, null, SignalMode.Hdr10);
        Assert.Equal((940.0, 1023, 9, SignalMode.Hdr10, SignalRange.Full), (patch.R, patch.InputMax, patch.WindowPercent, patch.Signal, patch.Range));
        Assert.Equal(18, ResolveProtocol.ToPatch(p, 18).WindowPercent);
        Assert.Equal(100, ResolveProtocol.ToPatch(ResolveProtocol.Parse(ResolveProtocol.Message(1, 1, 1))!, null).WindowPercent);
        // Codes outside the stated depth are clamped.
        Assert.Equal(255, ResolveProtocol.ToPatch(ResolveProtocol.Parse(ResolveProtocol.Message(300, 0, 0))!, null).R);
    }

    [Fact]
    public void The_sent_background_reaches_the_patch_and_an_all_zero_one_is_black()
    {
        var p = ResolveProtocol.Parse(ResolveProtocol.Message(940, 940, 940, 10, 0.35, 0.35, 0.3162, 0.3162, 64, 128, 2000))!;
        var patch = ResolveProtocol.ToPatch(p, null);
        // Same code scale as the patch; codes outside the stated depth are clamped.
        Assert.Equal(new PatchColor(64, 128, 1023), patch.Background);
        Assert.Equal(10, patch.WindowPercent);
        // A size override changes the window only.
        var forced = ResolveProtocol.ToPatch(p, 50);
        Assert.Equal((50, patch.Background), (forced.WindowPercent, forced.Background));
        Assert.Null(ResolveProtocol.ToPatch(ResolveProtocol.Parse(ResolveProtocol.Message(1, 1, 1, 8, 0.4, 0.4, 0.3, 0.3))!, null).Background);
        // The shapes form: the first rectangle is the background.
        var shapes = ResolveProtocol.Parse(
            "<calibration><shapes><rectangle><color red=\"16\" green=\"16\" blue=\"16\" bits=\"8\"/><geometry x=\"0\" y=\"0\" cx=\"1\" cy=\"1\"/></rectangle>" +
            "<rectangle><colex red=\"200\" green=\"100\" blue=\"50\" bits=\"8\"/><geometry x=\"0.45\" y=\"0.45\" cx=\"0.1\" cy=\"0.1\"/></rectangle></shapes></calibration>")!;
        Assert.Equal(new PatchColor(16, 16, 16), ResolveProtocol.ToPatch(shapes, null).Background);
    }

    [Fact]
    public async Task Receives_patches_skips_repeats_and_notices_the_software_closing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var client = new ResolveClient();
        var received = new List<ResolvePattern>();
        var two = new TaskCompletionSource();
        client.PatternReceived += (p, _) =>
        {
            lock (received) { received.Add(p); if (received.Count == 2) two.TrySetResult(); }
            return Task.CompletedTask;
        };
        var states = new List<ResolveState>();
        var closed = new TaskCompletionSource();
        client.StateChanged += s => { lock (states) states.Add(s); if (s == ResolveState.Disconnected) closed.TrySetResult(); };

        var accept = listener.AcceptTcpClientAsync();
        await client.ConnectAsync("127.0.0.1", port);
        Assert.Equal(ResolveState.Connected, client.State);
        using (var software = await accept)
        {
            var stream = software.GetStream();
            await stream.WriteAsync(ResolveProtocol.Frame(ResolveProtocol.Message(255, 0, 0)));
            await stream.WriteAsync(ResolveProtocol.Frame(ResolveProtocol.Message(255, 0, 0)));
            // A message split across writes still arrives whole.
            var frame = ResolveProtocol.Frame(ResolveProtocol.Message(0, 0, 255, 8, 0.45, 0.45, 0.1, 0.1));
            await stream.WriteAsync(frame.AsMemory(0, 3));
            await Task.Delay(50);
            await stream.WriteAsync(frame.AsMemory(3));
            await two.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, received.Count);
        Assert.Equal(255, received[1].Blue);
        Assert.Equal(2, client.PatternsReceived);
        Assert.Equal([ResolveState.Connecting, ResolveState.Connected, ResolveState.Disconnected], states);
        Assert.Contains("closed the connection", client.LastError);
    }

    [Fact]
    public async Task Disconnect_ends_the_session_and_resets_the_socket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using var client = new ResolveClient();
        var accept = listener.AcceptTcpClientAsync();
        await client.ConnectAsync("127.0.0.1", port);
        using var software = await accept;
        await client.DisconnectAsync();
        Assert.Equal(ResolveState.Disconnected, client.State);
        // The software side sees the connection end.
        var buffer = new byte[1];
        var stream = software.GetStream();
        int read;
        try { read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (IOException) { read = 0; }
        Assert.Equal(0, read);
    }

    [Fact]
    public async Task An_unreachable_port_fails_and_a_bad_length_closes()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int dead = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await using var client = new ResolveClient { ConnectTimeout = TimeSpan.FromSeconds(3) };
        await Assert.ThrowsAsync<IOException>(() => client.ConnectAsync("127.0.0.1", dead));
        Assert.Equal(ResolveState.Disconnected, client.State);
        Assert.NotEmpty(client.LastError);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var closed = new TaskCompletionSource();
        client.StateChanged += s => { if (s == ResolveState.Disconnected) closed.TrySetResult(); };
        var accept = listener.AcceptTcpClientAsync();
        await client.ConnectAsync("127.0.0.1", port);
        using var software = await accept;
        await software.GetStream().WriteAsync(new byte[] { 0x7F, 0, 0, 0 });
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("bytes", client.LastError);
    }
}
