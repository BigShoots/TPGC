using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;

namespace Tpgc.Generators.Tests;

public sealed class PGeneratorRemoteGeneratorTests
{
    private static PGeneratorRemoteGenerator Create(FakePGenerator fake, Func<PGeneratorRemoteOptions, PGeneratorRemoteOptions>? adjust = null)
    {
        var options = new PGeneratorRemoteOptions
        {
            Host = "127.0.0.1",
            Port = fake.Port,
            RequestTimeout = TimeSpan.FromSeconds(5),
            RendererRestartTimeout = TimeSpan.FromSeconds(5),
            RestartPollInterval = TimeSpan.FromMilliseconds(10),
        };
        return new PGeneratorRemoteGenerator(adjust?.Invoke(options) ?? options);
    }

    private static async Task<PGeneratorRemoteGenerator> ConnectAsync(FakePGenerator fake, Func<PGeneratorRemoteOptions, PGeneratorRemoteOptions>? adjust = null)
    {
        var generator = Create(fake, adjust);
        await generator.ConnectAsync();
        return generator;
    }

    [Theory]
    [InlineData("connected")]
    [InlineData("unplugged")]
    [InlineData("absent")]
    public async Task Refresh_keeps_multiple_addresses_and_replaces_stale_interfaces(string ethernet)
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);
        var config = generator.CurrentConfig;
        var response = JsonSerializer.Serialize(new
        {
            ethernet,
            interfaces = new { wlan0 = "192.0.2.11, 192.0.2.12", ap0 = "192.0.2.1", usb0 = "192.0.2.13", lo = "127.0.0.1" }
        });
        fake.Override = request => Task.FromResult<FakeResponse?>(request.Path == "/api/info" ? new(200, response) : null);
        await generator.RefreshDeviceAsync();
        var info = generator.Device!;
        Assert.Equal(ethernet, info.Ethernet);
        Assert.Equal("192.0.2.11, 192.0.2.12", info.Interfaces["wlan0"]);
        Assert.Equal("192.0.2.1", info.Interfaces["ap0"]);
        Assert.Equal("192.0.2.13", info.Interfaces["usb0"]);
        Assert.Equal(3, info.Interfaces.Count);
        Assert.Equal("3f9c1e7a", info.UiBuild);
        Assert.Same(config, generator.CurrentConfig);
        Assert.Equal(["/api/ping", "/api/info", "/api/config", "/api/info"], fake.Requests.Select(r => r.Path));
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
    public async Task Connect_reads_identity_and_settings()
    {
        await using var fake = new FakePGenerator();
        await using var generator = Create(fake);
        Assert.False(generator.IsConnected);

        await generator.ConnectAsync();

        Assert.True(generator.IsConnected);
        var info = Assert.IsType<PGeneratorDeviceInfo>(generator.Device);
        Assert.Equal(("PGenerator-Plus", "2.16.1", "pi5", "3840x2160@60Hz", "3f9c1e7a"),
            (info.Hostname, info.Version, info.Model, info.Resolution, info.UiBuild));
        Assert.Equal("192.0.2.10", info.Interfaces["eth0"]);
        Assert.Empty(info.Ethernet);
        Assert.Equal(SignalMode.Sdr, generator.CurrentConfig!.Signal);
        Assert.Contains("PGenerator-Plus", generator.Info.DisplayName);
        Assert.Equal(["/api/ping", "/api/info", "/api/config"], fake.Requests.Select(r => r.Path));
        Assert.All(fake.Requests, r => Assert.False(r.Headers.ContainsKey("Origin")));
    }

    [Fact]
    public async Task Ping_reports_whether_the_device_answers()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);
        Assert.True(await generator.PingAsync(TimeSpan.FromSeconds(2)));
        fake.Override = r => Task.FromResult<FakeResponse?>(r.Path == "/api/ping" ? new FakeResponse(503, "{\"ok\":0}") : null);
        Assert.False(await generator.PingAsync(TimeSpan.FromSeconds(2)));
        fake.Override = async r => { await Task.Delay(3000); return null; };
        Assert.False(await generator.PingAsync(TimeSpan.FromMilliseconds(200)));

        var gone = Create(fake, o => o with { Port = FreePort() });
        await using (gone) Assert.False(await gone.PingAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Update_check_reads_the_device_answer_and_tolerates_failures()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);
        fake.Override = r => Task.FromResult<FakeResponse?>(r.Path == "/api/update/check"
            ? new FakeResponse(200, "{\"status\":\"ok\",\"current\":\"2.16.1\",\"latest\":\"2.17.0\",\"update_available\":true,\"published\":\"2026-11-30T10:00:00Z\",\"changelog\":\"\"}")
            : null);
        Assert.Equal(new PGeneratorUpdateInfo("2.16.1", "2.17.0", true, "2026-11-30"), await generator.CheckUpdateAsync());
        fake.Override = r => Task.FromResult<FakeResponse?>(r.Path == "/api/update/check"
            ? new FakeResponse(200, "{\"status\":\"error\",\"message\":\"no internet\"}") : null);
        Assert.Null(await generator.CheckUpdateAsync());
        fake.Override = r => Task.FromResult<FakeResponse?>(r.Path == "/api/update/check" ? new FakeResponse(404, "nope") : null);
        Assert.Null(await generator.CheckUpdateAsync());
    }

    [Fact]
    public async Task Capabilities_describe_a_full_hardware_generator()
    {
        await using var fake = new FakePGenerator();
        await using var generator = Create(fake);
        var caps = generator.Info.Capabilities;
        foreach (var flag in new[]
                 {
                     GeneratorCapabilities.WindowSize, GeneratorCapabilities.ConstantApl, GeneratorCapabilities.Hdr10,
                     GeneratorCapabilities.Hlg, GeneratorCapabilities.DolbyVision, GeneratorCapabilities.SignalSwitching,
                     GeneratorCapabilities.TenBit, GeneratorCapabilities.TwelveBit, GeneratorCapabilities.HdrMetadata,
                     GeneratorCapabilities.OutputFormat,
                 })
        {
            Assert.True(caps.HasFlag(flag), flag.ToString());
        }
    }

    [Fact]
    public async Task Connect_to_something_else_is_reported()
    {
        await using var fake = new FakePGenerator
        {
            Override = _ => Task.FromResult<FakeResponse?>(new FakeResponse(200, "<html>router</html>")),
        };
        await using var generator = Create(fake);
        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());
        Assert.Contains("cannot read", ex.Message);
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task Connect_to_a_closed_port_is_reported_with_the_address()
    {
        var port = FreePort();
        await using var generator = new PGeneratorRemoteGenerator(new PGeneratorRemoteOptions { Host = "127.0.0.1", Port = port, RequestTimeout = TimeSpan.FromSeconds(5) });
        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());
        Assert.Contains($"127.0.0.1:{port}", ex.Message);
        Assert.Contains("switched on", ex.Message);
    }

    [Fact]
    public async Task ShowPatch_before_connecting_is_refused()
    {
        await using var fake = new FakePGenerator();
        await using var generator = Create(fake);
        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 2, B = 3 }));
        Assert.Contains("Connect", ex.Message);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task ShowPatch_sends_the_documented_fields()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 128, B = 0, InputMax = 255, WindowPercent = 10 });

        var request = Assert.Single(fake.RequestsTo("POST", "/api/pattern"));
        Assert.True(request.Headers.ContainsKey("X-PGenerator-Write"));
        Assert.False(request.Headers.ContainsKey("Origin"));
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);
        var json = request.Json;
        Assert.Equal("patch", json.GetProperty("name").GetString());
        Assert.Equal(255, json.GetProperty("r").GetInt32());
        Assert.Equal(128, json.GetProperty("g").GetInt32());
        Assert.Equal(0, json.GetProperty("b").GetInt32());
        Assert.Equal(10, json.GetProperty("size").GetInt32());
        Assert.Equal(255, json.GetProperty("input_max").GetInt32());
        Assert.Equal("sdr", json.GetProperty("signal_mode").GetString());
        Assert.Equal("2", json.GetProperty("signal_range").GetString());
        Assert.Equal("2", json.GetProperty("transport_signal_range").GetString());
        Assert.True(json.GetProperty("allow_after_stop").GetBoolean());
        Assert.False(json.TryGetProperty("max_luma", out _));
        // The device reads the code values with a whole-number pattern.
        Assert.Contains("\"r\":255,\"g\":128,\"b\":0", request.Body);
    }

    [Theory]
    [InlineData(1, null, 1)]
    [InlineData(10, null, 10)]
    [InlineData(100, null, 100)]
    [InlineData(0, null, 1)]
    [InlineData(250, null, 100)]
    [InlineData(10, 50, 150)]
    [InlineData(10, 1, 101)]
    [InlineData(10, 100, 200)]
    [InlineData(25, 18, 118)]
    [InlineData(10, 0, 10)]
    public async Task ShowPatch_maps_window_and_constant_apl_to_size(int window, int? apl, int expectedSize)
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 200, G = 200, B = 200, WindowPercent = window, AplPercent = apl });

        Assert.Equal(expectedSize, fake.RequestsTo("POST", "/api/pattern").Single().Json.GetProperty("size").GetInt32());
    }

    [Theory]
    [InlineData(SignalMode.Sdr, "sdr", false)]
    [InlineData(SignalMode.Hdr10, "hdr10", true)]
    [InlineData(SignalMode.Hlg, "hlg", true)]
    [InlineData(SignalMode.DolbyVision, "dv", true)]
    public async Task ShowPatch_names_each_signal_mode(SignalMode mode, string token, bool hasMaxLuma)
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 520, G = 520, B = 520, InputMax = 1023, Signal = mode, MaxLuminance = 4000 });

        var json = fake.RequestsTo("POST", "/api/pattern").Single().Json;
        Assert.Equal(token, json.GetProperty("signal_mode").GetString());
        Assert.Equal(1023, json.GetProperty("input_max").GetInt32());
        Assert.Equal(hasMaxLuma, json.TryGetProperty("max_luma", out var maxLuma));
        if (hasMaxLuma) Assert.Equal(4000, maxLuma.GetDouble());
    }

    [Fact]
    public async Task ShowPatch_keeps_the_device_output_range_for_a_limited_range_patch()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowPatchAsync(new PatchRequest { R = 235, G = 235, B = 235, Range = SignalRange.Limited });

        var json = fake.RequestsTo("POST", "/api/pattern").Single().Json;
        Assert.Equal("1", json.GetProperty("signal_range").GetString());
        Assert.Equal("2", json.GetProperty("transport_signal_range").GetString());
    }

    [Fact]
    public async Task ShowPatch_uses_the_requested_output_range_when_one_is_set()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake, o => o with { TransportRange = SignalRange.Limited });

        await generator.ShowPatchAsync(new PatchRequest { R = 10, G = 10, B = 10 });

        var json = fake.RequestsTo("POST", "/api/pattern").Single().Json;
        Assert.Equal("2", json.GetProperty("signal_range").GetString());
        Assert.Equal("1", json.GetProperty("transport_signal_range").GetString());
    }

    [Fact]
    public void Patch_code_values_are_rounded_and_kept_in_range()
    {
        var body = PGeneratorRemoteGenerator.BuildPatchBody(
            new PatchRequest { R = 512.5, G = -4, B = 2000, InputMax = 1023, WindowPercent = 100 }, SignalRange.Full);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal(513, json.GetProperty("r").GetInt32());
        Assert.Equal(0, json.GetProperty("g").GetInt32());
        Assert.Equal(1023, json.GetProperty("b").GetInt32());
        Assert.Equal(100, json.GetProperty("size").GetInt32());
    }

    [Theory]
    // A 10% window: the background's grey is carried as the APL code (10% patch + 90% background).
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 10, null, 128)]
    [InlineData(1023, SignalRange.Limited, 940, 502, 502, 502, 10, null, 155)]
    // A colour becomes its luma-weighted grey: pure red is 21.26%.
    [InlineData(255, SignalRange.Full, 0, 255, 0, 0, 10, null, 119)]
    // The background wins over the APL a constant-APL patch asked for.
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 25, 40, 128)]
    // Black (or too dark to reach 1% APL) is a 10% window on black.
    [InlineData(255, SignalRange.Full, 0, 1, 1, 1, 10, null, 10)]
    [InlineData(255, SignalRange.Limited, 235, 16, 16, 16, 10, null, 10)]
    [InlineData(255, SignalRange.Full, 255, 0, 0, 0, 25, 40, 140)]
    // The API carries no background on other window sizes: the window sits on black.
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 25, null, 25)]
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 100, null, 100)]
    public void A_background_is_sent_as_the_closest_size_code(int inputMax, SignalRange range, double code, double bgR, double bgG, double bgB, int window, int? apl, int expected)
    {
        var patch = new PatchRequest
        {
            R = code, G = code, B = code, InputMax = inputMax, Range = range, WindowPercent = window, AplPercent = apl,
            Background = new PatchColor(bgR, bgG, bgB),
        };
        Assert.Equal(expected, PGeneratorRemoteGenerator.PatchSize(patch));
        Assert.Equal(expected, JsonDocument.Parse(PGeneratorRemoteGenerator.BuildPatchBody(patch, range)).RootElement.GetProperty("size").GetInt32());
    }

    [Fact]
    public void A_patch_without_a_background_keeps_its_size_code()
    {
        Assert.Equal(10, PGeneratorRemoteGenerator.PatchSize(new PatchRequest { R = 9, G = 9, B = 9, WindowPercent = 10 }));
        Assert.Equal(140, PGeneratorRemoteGenerator.PatchSize(new PatchRequest { R = 9, G = 9, B = 9, AplPercent = 40 }));
        Assert.Equal(10, PGeneratorRemoteGenerator.PatchSize(new PatchRequest { R = 9, G = 9, B = 9, AplPercent = 0 }));
    }

    [Fact]
    public async Task ShowPatch_reports_the_reason_the_device_gives()
    {
        await using var fake = new FakePGenerator();
        fake.Override = r => Task.FromResult(r.Path == "/api/pattern"
            ? new FakeResponse(200, "{\"status\":\"error\",\"error_code\":\"pattern-owned\",\"retryable\":false,\"message\":\"The display is controlled by meter reading. Use Stop to end the operation before changing its pattern.\"}")
            : null);
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Contains("controlled by meter reading", ex.Message);
    }

    [Fact]
    public async Task ShowPatch_fails_when_the_device_shows_its_idle_pattern_instead()
    {
        await using var fake = new FakePGenerator();
        fake.Override = r => Task.FromResult(r.Path == "/api/pattern" ? new FakeResponse(200, "{\"status\":\"ok\",\"pattern\":\"stop\"}") : null);
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Contains("idle pattern", ex.Message);
    }

    [Fact]
    public async Task Http_errors_carry_the_device_message()
    {
        await using var fake = new FakePGenerator();
        fake.Override = r => Task.FromResult(r.Path == "/api/pattern"
            ? new FakeResponse(403, "{\"status\":\"error\",\"message\":\"Cross-site request refused\"}")
            : null);
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ClearAsync());
        Assert.Contains("403", ex.Message);
        Assert.Contains("Cross-site request refused", ex.Message);
    }

    [Fact]
    public async Task Clear_sends_the_stop_pattern()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        await generator.ClearAsync();

        var request = Assert.Single(fake.RequestsTo("POST", "/api/pattern"));
        Assert.Equal("{\"name\":\"stop\"}", request.Body);
    }

    [Fact]
    public async Task ShowNamedPattern_sends_the_name_and_mode()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        await generator.ShowNamedPatternAsync("white_clipping", SignalMode.Hdr10);
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowNamedPatternAsync("bad\"name"));

        var request = Assert.Single(fake.RequestsTo("POST", "/api/pattern"));
        Assert.Equal("{\"name\":\"white_clipping\",\"signal_mode\":\"hdr10\"}", request.Body);
    }

    [Fact]
    public async Task GetConfig_gives_typed_settings()
    {
        await using var fake = new FakePGenerator();
        lock (fake.Config)
        {
            fake.Config["is_hdr"] = "1";
            fake.Config["dv_status"] = "1";
            fake.Config["max_bpc"] = "12";
            fake.Config["color_format"] = "2";
            fake.Config["rgb_quant_range"] = "1";
            fake.Config["colorimetry"] = "9";
            fake.Config["max_luma"] = "4000";
            fake.Config["mode_idx"] = "5";
            fake.Config["dv_transport"] = "lldv";
        }
        await using var generator = Create(fake);

        var config = await generator.GetConfigAsync();

        Assert.Equal(SignalMode.DolbyVision, config.Signal);
        Assert.Equal(12, config.BitDepth);
        Assert.Equal(PGeneratorColorFormat.YCbCr422, config.ColorFormat);
        Assert.Equal(SignalRange.Limited, config.Range);
        Assert.Equal(9, config.Colorimetry);
        Assert.Equal(4000, config.MaxLuminance);
        Assert.Equal(0.005, config.MinLuminance, 6);
        Assert.Equal(1000, config.MaxCll);
        Assert.Equal(400, config.MaxFall);
        Assert.Equal("lldv", config.DolbyVisionTransport);
        Assert.Equal(5, config.ModeIndex);
        Assert.Equal("50", config.Raw["min_luma"]);
    }

    [Theory]
    [InlineData("0", "0", SignalMode.Sdr)]
    [InlineData("1", "2", SignalMode.Hdr10)]
    [InlineData("1", "3", SignalMode.Hlg)]
    public void Config_signal_mode_follows_the_device_flags(string isHdr, string eotf, SignalMode expected)
    {
        var config = PGeneratorConfig.FromRaw(new Dictionary<string, string> { ["is_hdr"] = isHdr, ["eotf"] = eotf });
        Assert.Equal(expected, config.Signal);
        Assert.Null(config.Range);
        Assert.Null(config.ModeIndex);
    }

    [Fact]
    public async Task Ensuring_the_signal_mode_switches_only_when_the_output_differs()
    {
        await using var fake = new FakePGenerator { RestartStates = ["ready"] };
        await using var generator = await ConnectAsync(fake);

        Assert.False(await generator.EnsureSignalModeAsync(SignalMode.Sdr));
        Assert.Empty(fake.RequestsTo("POST", "/api/config"));
        Assert.True(await generator.EnsureSignalModeAsync(SignalMode.Hdr10));
        Assert.Equal(SignalMode.Hdr10, generator.CurrentConfig!.Signal);
        Assert.False(await generator.EnsureSignalModeAsync(SignalMode.Hdr10));
        Assert.Single(fake.RequestsTo("POST", "/api/config"));
    }

    [Fact]
    public async Task Switching_signal_mode_waits_for_the_renderer_to_restart()
    {
        await using var fake = new FakePGenerator { RestartStates = ["pending", "starting", "starting", "ready"] };
        await using var generator = await ConnectAsync(fake);

        var config = await generator.SetSignalModeAsync(SignalMode.Hdr10);

        Assert.Equal(SignalMode.Hdr10, config.Signal);
        Assert.Equal(SignalMode.Hdr10, generator.CurrentConfig!.Signal);
        var post = Assert.Single(fake.RequestsTo("POST", "/api/config"));
        Assert.Equal("{\"signal_mode\":\"hdr10\"}", post.Body);
        var polls = fake.RequestsTo("GET", "/api/restart/status");
        Assert.Equal(4, polls.Count);
        Assert.All(polls, p => Assert.Equal("id=" + fake.RestartId, p.Query));
        // The settings are read again only after the renderer is back.
        var paths = fake.Requests.Select(r => r.Path).ToList();
        Assert.True(paths.LastIndexOf("/api/config") > paths.LastIndexOf("/api/restart/status"));
    }

    [Theory]
    [InlineData(SignalMode.Sdr, "sdr")]
    [InlineData(SignalMode.Hlg, "hlg")]
    [InlineData(SignalMode.DolbyVision, "dv")]
    public async Task Each_signal_mode_is_sent_by_its_device_name(SignalMode mode, string token)
    {
        await using var fake = new FakePGenerator { RestartStates = ["ready"] };
        await using var generator = await ConnectAsync(fake);

        var config = await generator.SetSignalModeAsync(mode);

        Assert.Equal(mode, config.Signal);
        Assert.Equal($"{{\"signal_mode\":\"{token}\"}}", fake.RequestsTo("POST", "/api/config").Single().Body);
    }

    [Fact]
    public async Task Restart_wait_survives_a_moment_without_an_answer()
    {
        await using var fake = new FakePGenerator { RestartStates = ["ready"] };
        var failures = 0;
        fake.Override = r => Task.FromResult(r.Path == "/api/restart/status" && Interlocked.Increment(ref failures) <= 2
            ? new FakeResponse(503, "busy")
            : null);
        await using var generator = await ConnectAsync(fake);

        var config = await generator.SetSignalModeAsync(SignalMode.Hlg);

        Assert.Equal(SignalMode.Hlg, config.Signal);
        Assert.Equal(3, fake.RequestsTo("GET", "/api/restart/status").Count);
    }

    [Fact]
    public async Task Restart_failure_is_reported_with_the_device_message()
    {
        await using var fake = new FakePGenerator
        {
            RestartStates = ["starting", "error"],
            RestartMessage = "The renderer did not become ready after restarting.",
        };
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.SetSignalModeAsync(SignalMode.DolbyVision));
        Assert.Contains("The renderer did not become ready after restarting.", ex.Message);
        Assert.Equal(2, fake.RequestsTo("GET", "/api/restart/status").Count);
    }

    [Fact]
    public async Task Restart_that_never_finishes_times_out()
    {
        await using var fake = new FakePGenerator { RestartStates = ["starting"] };
        await using var generator = await ConnectAsync(fake, o => o with { RendererRestartTimeout = TimeSpan.FromMilliseconds(200) });

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.SetSignalModeAsync(SignalMode.Hdr10));
        Assert.Contains("did not finish restarting", ex.Message);
        Assert.Contains("starting", ex.Message);
    }

    [Fact]
    public async Task Restarting_the_renderer_posts_restart_and_waits_for_the_device()
    {
        await using var fake = new FakePGenerator();
        fake.Override = r => Task.FromResult(r is { Method: "POST", Path: "/api/restart" }
            ? new FakeResponse(200, "{\"status\":\"ok\",\"message\":\"Pattern generator restarted\"}")
            : null);
        await using var generator = await ConnectAsync(fake);
        var pingsBefore = fake.RequestsTo("GET", "/api/ping").Count;

        await generator.RestartRendererAsync();

        Assert.Single(fake.RequestsTo("POST", "/api/restart"));
        Assert.True(fake.RequestsTo("GET", "/api/ping").Count > pingsBefore);
    }

    [Fact]
    public async Task Restart_without_an_identifier_waits_for_the_liveness_probe()
    {
        await using var fake = new FakePGenerator();
        fake.Override = r => Task.FromResult(r is { Method: "POST", Path: "/api/config" }
            ? new FakeResponse(200, "{\"status\":\"ok\",\"restart\":true}")
            : null);
        await using var generator = await ConnectAsync(fake);
        var pingsBefore = fake.RequestsTo("GET", "/api/ping").Count;

        await generator.SetConfigAsync(new PGeneratorConfigChange { BitDepth = 10 });

        Assert.True(fake.RequestsTo("GET", "/api/ping").Count > pingsBefore);
        Assert.Empty(fake.RequestsTo("GET", "/api/restart/status"));
    }

    [Fact]
    public async Task SetConfig_sends_only_what_changed_and_skips_the_wait_without_a_restart()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        // Same values as the device already has: no restart is announced.
        var config = await generator.SetConfigAsync(new PGeneratorConfigChange { BitDepth = 8, Range = SignalRange.Full });

        Assert.Equal(8, config.BitDepth);
        Assert.Equal("{\"max_bpc\":\"8\",\"rgb_quant_range\":\"2\"}", fake.RequestsTo("POST", "/api/config").Single().Body);
        Assert.Empty(fake.RequestsTo("GET", "/api/restart/status"));
    }

    [Fact]
    public void Config_change_uses_the_device_keys_and_units()
    {
        var values = new PGeneratorConfigChange
        {
            Signal = SignalMode.Hdr10,
            BitDepth = 10,
            ColorFormat = PGeneratorColorFormat.YCbCr444,
            Range = SignalRange.Limited,
            Colorimetry = 9,
            MaxLuminance = 1000,
            MinLuminance = 0.005,
            MaxCll = 1000,
            MaxFall = 400,
            DolbyVisionTransport = "lldv",
            ModeIndex = 3,
            Extra = new Dictionary<string, string> { ["primaries"] = "2" },
        }.ToWireValues();

        Assert.Equal(
            [
                "signal_mode=hdr10", "max_bpc=10", "color_format=1", "rgb_quant_range=1", "colorimetry=9", "max_luma=1000",
                "min_luma=50", "max_cll=1000", "max_fall=400", "dv_transport=lldv", "mode_idx=3", "primaries=2",
            ],
            values.Select(p => $"{p.Key}={p.Value}"));
        Assert.Throws<PatternGeneratorException>(() => new PGeneratorConfigChange { BitDepth = 9 }.ToWireValues());
        Assert.Throws<PatternGeneratorException>(() =>
            new PGeneratorConfigChange { Extra = new Dictionary<string, string> { ["x"] = "a\"b" } }.ToWireValues());
    }

    [Fact]
    public async Task SetConfig_reports_a_refusal()
    {
        await using var fake = new FakePGenerator();
        fake.Override = r => Task.FromResult(r is { Method: "POST", Path: "/api/config" }
            ? new FakeResponse(200, "{\"status\":\"error\",\"message\":\"YCbCr 4:2:0 is not supported by the current HDMI driver. Use RGB, YCbCr 4:4:4, or YCbCr 4:2:2.\"}")
            : null);
        await using var generator = await ConnectAsync(fake);

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.SetConfigAsync(new PGeneratorConfigChange { Extra = new Dictionary<string, string> { ["color_format"] = "3" } }));
        Assert.Contains("4:2:0 is not supported", ex.Message);
    }

    [Fact]
    public async Task GetModes_lists_the_display_modes()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);

        var modes = await generator.GetModesAsync();

        Assert.Equal(2, modes.Count);
        Assert.Equal(new PGeneratorDisplayMode(5, "1920x1080", 23.98, 74176, "phsync, pvsync"), modes[1]);
    }

    [Fact]
    public async Task The_active_refresh_comes_from_the_mode_in_use()
    {
        await using var fake = new FakePGenerator();
        fake.Config["mode_idx"] = "5";
        await using var generator = await ConnectAsync(fake);

        Assert.Equal(23.98, await generator.GetActiveRefreshAsync());
        Assert.Null(PGeneratorRemoteGenerator.ActiveMode(await generator.GetModesAsync(), null));
        Assert.Null(PGeneratorRemoteGenerator.ActiveMode(await generator.GetModesAsync(), 9));
    }

    [Fact]
    public async Task Diagnostics_have_a_separate_timeout_and_offer_stop()
    {
        var options = new PGeneratorRemoteOptions { Host = "localhost" };
        Assert.Equal(TimeSpan.FromSeconds(30), options.DiagnosticTimeout);
        Assert.Equal(TimeSpan.FromSeconds(10), options.RequestTimeout);
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake, o => o with { DiagnosticTimeout = TimeSpan.FromMilliseconds(150) });
        fake.Override = async _ => { await Task.Delay(Timeout.Infinite, fake.Stopping); return null; };
        var e = await Assert.ThrowsAsync<DiagnosticTimeoutException>(() => generator.ShowNamedPatternAsync("gray_ramp"));
        Assert.Contains("Stop", e.Message);
    }

    [Fact]
    public async Task A_silent_device_gives_a_timeout_the_user_can_act_on()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake, o => o with { RequestTimeout = TimeSpan.FromMilliseconds(200), PatchRetryTime = TimeSpan.Zero });
        fake.Override = async _ =>
        {
            await Task.Delay(Timeout.Infinite, fake.Stopping);
            return null;
        };

        var ex = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Contains("did not answer", ex.Message);
        Assert.Contains("same network", ex.Message);
    }

    [Fact]
    public async Task Cancellation_stops_a_request_in_progress()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake);
        fake.Override = async _ =>
        {
            await Task.Delay(Timeout.Infinite, fake.Stopping);
            return null;
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }, cts.Token));
    }

    [Fact]
    public async Task Cancellation_stops_the_restart_wait()
    {
        await using var fake = new FakePGenerator { RestartStates = ["starting"] };
        await using var generator = await ConnectAsync(fake, o => o with { RendererRestartTimeout = TimeSpan.FromSeconds(30) });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.SetSignalModeAsync(SignalMode.Hdr10, cts.Token));
    }

    [Fact]
    public async Task Discovery_finds_a_device_that_answers()
    {
        using var device = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)device.Client.LocalEndPoint!).Port;
        var responder = Task.Run(async () =>
        {
            var question = await device.ReceiveAsync();
            Assert.Equal(PGeneratorDiscovery.Question, Encoding.ASCII.GetString(question.Buffer));
            await device.SendAsync(Encoding.ASCII.GetBytes("unrelated datagram"), question.RemoteEndPoint);
            await device.SendAsync(Encoding.ASCII.GetBytes("I am a PGenerator Living Room"), question.RemoteEndPoint);
            await device.SendAsync(Encoding.ASCII.GetBytes("I am a PGenerator Living Room"), question.RemoteEndPoint);
        });

        var found = await PGeneratorDiscovery.DiscoverAsync([new IPEndPoint(IPAddress.Loopback, port)], TimeSpan.FromMilliseconds(500));
        await responder;

        var one = Assert.Single(found);
        Assert.Equal("Living Room", one.Name);
        Assert.Equal(IPAddress.Loopback, one.Address);
    }

    [Fact]
    public async Task Discovery_returns_nothing_when_no_device_answers()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;

        var found = await PGeneratorDiscovery.DiscoverAsync([new IPEndPoint(IPAddress.Loopback, port)], TimeSpan.FromMilliseconds(200));

        Assert.Empty(found);
    }

    [Fact]
    public async Task Discovery_can_be_cancelled()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PGeneratorDiscovery.DiscoverAsync([new IPEndPoint(IPAddress.Loopback, port)], TimeSpan.FromSeconds(30), cts.Token));
    }

    [Fact]
    public void Discovery_answer_parsing()
    {
        Assert.Equal(1977, PGeneratorDiscovery.Port);
        Assert.Equal("PGenerator+ 2.16.1", PGeneratorDiscovery.ParseAnswer(Encoding.ASCII.GetBytes("I am a PGenerator PGenerator+ 2.16.1")));
        Assert.Equal("", PGeneratorDiscovery.ParseAnswer(Encoding.ASCII.GetBytes("I am a PGenerator")));
        Assert.Null(PGeneratorDiscovery.ParseAnswer(Encoding.ASCII.GetBytes("Who is a PGenerator")));
        Assert.Contains(PGeneratorDiscovery.BroadcastTargets(), t => t.Address.Equals(IPAddress.Broadcast) && t.Port == 1977);
    }

    [Fact]
    public async Task A_patch_is_sent_again_when_the_connection_drops()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake, o => o);
        int dropped = 0;
        // An exception closes the connection without an answer, as a network drop does.
        fake.Override = r => r.Path == "/api/pattern" && dropped++ < 2 ? throw new IOException("dropped") : Task.FromResult<FakeResponse?>(null);
        await generator.ShowPatchAsync(new PatchRequest { R = 128, G = 128, B = 128 });
        Assert.Equal(3, dropped);
    }

    [Fact]
    public async Task A_patch_gives_up_when_the_device_stays_away()
    {
        await using var fake = new FakePGenerator();
        await using var generator = await ConnectAsync(fake, o => o with { PatchRetryTime = TimeSpan.FromSeconds(1) });
        fake.Override = r => r.Path == "/api/pattern" ? throw new IOException("dropped") : Task.FromResult<FakeResponse?>(null);
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
    }
}
