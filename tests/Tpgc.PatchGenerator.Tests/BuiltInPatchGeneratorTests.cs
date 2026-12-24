using System.Text;
using System.Text.Json;
using Tpgc.Core.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.PatchGenerator.Tests;

/// <summary>
/// Stands in for the packaged patch generator program: polls the way it does and
/// confirms (or refuses) each patch it is given.
/// </summary>
internal sealed class FakePatchProgram : IAsyncDisposable
{
    private readonly HttpClient _http = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _base;
    private readonly string _token;
    private Task? _loop;

    public List<JsonElement> Received { get; } = new();
    public List<JsonElement> Polls { get; } = new();
    public string? RefuseWith { get; set; }
    public bool Confirm { get; set; } = true;

    /// <summary>Install jobs seen: (file name, downloaded profile).</summary>
    public List<(string File, byte[] Profile)> Installs { get; } = new();

    /// <summary>What the polls report about the display's active profile and transform.</summary>
    public string ActiveProfile { get; set; } = "";
    public bool TransformReady { get; set; }
    public string Presentation { get; set; } = "";
    public int Escapes { get; set; }

    /// <summary>Null reports success; otherwise the loader's failure message.</summary>
    public string? InstallFailure { get; set; }

    public FakePatchProgram(int port, string token)
    {
        _base = $"http://127.0.0.1:{port}";
        _token = token;
    }

    public void Start() => _loop = Task.Run(RunAsync);

    public async Task<string> PollOnceAsync(string? token = null) =>
        await _http.GetStringAsync($"{_base}/api/icc/companion/poll?token={token ?? _token}&client=test&version=9.9.9&platform=windows&renderer=direct3d11&hdr=1&display_hex={Convert.ToHexString(Encoding.UTF8.GetBytes("Test Display"))}&output_max=812.500&output_bits=10"
            + $"&profile_hex={Convert.ToHexString(Encoding.UTF8.GetBytes(ActiveProfile))}&transform_ready={(TransformReady ? 1 : 0)}&presentation={Presentation}&escapes={Escapes}");

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var reply = JsonDocument.Parse(await PollOnceAsync()).RootElement.Clone();
                lock (Polls) Polls.Add(reply);
                var status = reply.GetProperty("status").GetString();
                if (status == "install")
                {
                    var job = reply.GetProperty("install_job").GetString()!;
                    var file = reply.GetProperty("file").GetString()!;
                    var data = await _http.GetByteArrayAsync($"{_base}/api/icc/companion/profile-install-data?token={_token}&job={job}");
                    lock (Installs) Installs.Add((file, data));
                    var ok = InstallFailure is null ? 1 : 0;
                    var hex = Convert.ToHexString(Encoding.UTF8.GetBytes(InstallFailure ?? "Applied to Test Display"));
                    await _http.PostAsync($"{_base}/api/icc/companion/profile-install-result?token={_token}&job={job}&ok={ok}&message_hex={hex}", new StringContent("x"));
                    continue;
                }
                if (status is "patch" or "align")
                {
                    lock (Received) Received.Add(reply);
                    if (!Confirm) continue;
                    var sequence = reply.GetProperty("sequence").GetInt64();
                    var body = RefuseWith is null
                        ? $"{{\"token\":\"{_token}\",\"client\":\"test\",\"sequence\":{sequence},\"status\":\"ok\",\"renderer\":\"direct3d11\",\"hdr_active\":true,\"version\":\"9.9.9\",\"message\":\"\"}}"
                        : $"{{\"token\":\"{_token}\",\"client\":\"test\",\"sequence\":{sequence},\"status\":\"error\",\"renderer\":\"direct3d11\",\"hdr_active\":false,\"version\":\"9.9.9\",\"message\":\"{RefuseWith}\"}}";
                    await _http.PostAsync($"{_base}/api/icc/companion/ack", new StringContent(body, Encoding.UTF8, "application/json"));
                }
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                await Task.Delay(20);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop is not null) await _loop;
        _http.Dispose();
    }
}

public class BuiltInPatchGeneratorTests
{
    private static BuiltInPatchGenerator NewGenerator(TimeSpan? patchTimeout = null, bool fullscreen = true) =>
        new(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = "",
            Fullscreen = fullscreen,
            StartTimeout = TimeSpan.FromSeconds(5),
            PatchTimeout = patchTimeout ?? TimeSpan.FromSeconds(5),
        });

    private static async Task<(BuiltInPatchGenerator, FakePatchProgram)> ConnectedAsync(TimeSpan? patchTimeout = null, bool fullscreen = true)
    {
        var generator = NewGenerator(patchTimeout, fullscreen);
        var connect = generator.ConnectAsync();
        // The port exists as soon as ConnectAsync has started the server.
        while (generator.Port == 0) await Task.Delay(5);
        var program = new FakePatchProgram(generator.Port, generator.Token);
        program.Start();
        await connect;
        return (generator, program);
    }

    [Fact]
    public async Task Connect_completes_on_the_first_poll_and_records_the_report()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        Assert.True(generator.IsConnected);
        Assert.Equal("9.9.9", generator.Status.Version);
        Assert.Equal("Test Display", generator.Status.Display);
        Assert.True(generator.Status.HdrActive);
        Assert.Equal(812.5, generator.Status.OutputMaxLuminance);
        Assert.Equal(10, generator.Status.OutputBitsPerColor);
    }

    [Fact]
    public async Task Diagnostics_distinguish_a_stalled_poll_from_a_missing_ack_without_secrets()
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = "", Diagnostic = lines.Enqueue, PatchTimeout = TimeSpan.FromMilliseconds(350),
        });
        var connect = generator.ConnectAsync();
        await using var program = new FakePatchProgram(generator.Port, generator.Token) { Confirm = false };
        await program.PollOnceAsync();
        await connect;
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowAlignmentAsync());
        program.Start();
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowAlignmentAsync());
        Assert.Contains(lines, s => s.Contains("responsePrepared=False"));
        Assert.Contains(lines, s => s.Contains("responsePrepared=True"));
        Assert.Single(lines, s => s.Contains("Poll #"));
        Assert.DoesNotContain(lines, s => s.Contains(generator.Token) || s.Contains("Test Display"));
    }

    [Fact]
    public async Task Connect_fails_when_nothing_polls()
    {
        var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions { ExecutablePath = "", StartTimeout = TimeSpan.FromMilliseconds(200) });
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ConnectAsync());
        Assert.Contains("did not start", error.Message);
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task A_window_patch_is_sent_with_its_codes_and_confirmed()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowPatchAsync(new PatchRequest { R = 128, G = 64.5, B = 255, WindowPercent = 10 });
        var sent = Assert.Single(program.Received);
        Assert.Equal("patch", sent.GetProperty("status").GetString());
        Assert.Equal(128, sent.GetProperty("r").GetDouble());
        Assert.Equal(64.5, sent.GetProperty("g").GetDouble());
        Assert.Equal(255, sent.GetProperty("b").GetDouble());
        Assert.Equal(10, sent.GetProperty("size").GetInt32());
        Assert.Equal(255, sent.GetProperty("input_max").GetInt32());
        Assert.Equal(0, sent.GetProperty("code_min").GetDouble());
        Assert.Equal(255, sent.GetProperty("code_max").GetDouble());
        Assert.Equal("sdr", sent.GetProperty("signal_mode").GetString());
        Assert.Equal("fullscreen", sent.GetProperty("window_mode").GetString());
        Assert.Equal("system", sent.GetProperty("correction_mode").GetString());
    }

    [Fact]
    public async Task Hdr_limited_range_and_constant_apl_are_mapped()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowPatchAsync(new PatchRequest
        {
            R = 520, G = 520, B = 520, InputMax = 1023, AplPercent = 25, Signal = SignalMode.Hdr10,
            Range = SignalRange.Limited, MaxLuminance = 4000, MinLuminance = 0.0005, MaxCll = 4000, MaxFall = 1000,
        });
        var sent = Assert.Single(program.Received);
        Assert.Equal(125, sent.GetProperty("size").GetInt32());
        // Limited codes are expanded to full range: the companion divides by input_max only.
        Assert.Equal(0, sent.GetProperty("code_min").GetDouble());
        Assert.Equal(1023, sent.GetProperty("code_max").GetDouble());
        Assert.Equal((520 - 64.0) / (940 - 64.0) * 1023, sent.GetProperty("r").GetDouble(), 6);
        Assert.Equal("hdr10", sent.GetProperty("signal_mode").GetString());
        Assert.Equal(4000, sent.GetProperty("max_luma").GetDouble());
        Assert.Equal(0.0005, sent.GetProperty("min_luma").GetDouble());
        Assert.Equal(4000, sent.GetProperty("max_cll").GetInt32());
        Assert.Equal(1000, sent.GetProperty("max_fall").GetInt32());
    }

    [Fact]
    public async Task A_background_on_a_ten_percent_window_is_sent_as_its_constant_apl_grey()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowPatchAsync(new PatchRequest
        {
            R = 940, G = 940, B = 940, InputMax = 1023, Range = SignalRange.Limited, WindowPercent = 10,
            Background = new PatchColor(502, 502, 502),
        });
        await generator.ClearAsync();
        var sent = program.Received;
        // 10% of the white patch plus 90% of the half-level background, both in full range.
        Assert.Equal(155, sent[0].GetProperty("size").GetInt32());
        Assert.Equal(1023, sent[0].GetProperty("r").GetDouble(), 6);
        // Clearing draws full-field black, not the last background.
        Assert.Equal(100, sent[1].GetProperty("size").GetInt32());
        Assert.Equal(0, sent[1].GetProperty("r").GetDouble());
    }

    [Theory]
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 10, null, 128)]
    [InlineData(255, SignalRange.Full, 0, 255, 0, 0, 10, null, 119)]
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 25, 40, 128)]
    [InlineData(255, SignalRange.Full, 255, 255, 255, 255, 10, null, 198)]
    [InlineData(255, SignalRange.Limited, 235, 16, 16, 16, 10, null, 10)]
    [InlineData(255, SignalRange.Full, 255, 0, 0, 0, 25, 40, 140)]
    [InlineData(255, SignalRange.Full, 255, 51, 51, 51, 25, null, 25)]
    public void Background_size_codes(int inputMax, SignalRange range, double code, double bgR, double bgG, double bgB, int window, int? apl, int expected)
    {
        var patch = new PatchRequest
        {
            R = code, G = code, B = code, InputMax = inputMax, Range = range, WindowPercent = window, AplPercent = apl,
            Background = new PatchColor(bgR, bgG, bgB),
        };
        Assert.Equal(expected, BuiltInPatchGenerator.PatchSize(patch));
    }

    [Fact]
    public void Size_codes_without_a_background_are_unchanged()
    {
        Assert.Equal(25, BuiltInPatchGenerator.PatchSize(new PatchRequest { R = 1, G = 1, B = 1, WindowPercent = 25 }));
        Assert.Equal(125, BuiltInPatchGenerator.PatchSize(new PatchRequest { R = 1, G = 1, B = 1, AplPercent = 25 }));
        Assert.Equal(198, BuiltInPatchGenerator.PatchSize(new PatchRequest { R = 1, G = 1, B = 1, AplPercent = 100 }));
        Assert.Equal(10, BuiltInPatchGenerator.PatchSize(new PatchRequest { R = 1, G = 1, B = 1, AplPercent = 0 }));
    }

    [Fact]
    public async Task Hdr_insertion_and_its_black_preserve_the_fullscreen_presentation()
    {
        var (generator, program) = await ConnectedAsync();
        await using var ownedGenerator = generator;
        await using var __ = program;
        var measurement = new PatchRequest { R = 512, G = 512, B = 512, InputMax = 1023, Signal = SignalMode.Hdr10, WindowPercent = 10 };
        var insertion = measurement with { R = 256, G = 256, B = 256, WindowPercent = 100, PreserveHdrCalibration = true };
        await generator.ShowPatchAsync(measurement);
        await generator.ShowPatchAsync(insertion);
        await generator.ShowPatchAsync(insertion with { R = 0, G = 0, B = 0 });
        await generator.ShowPatchAsync(measurement);

        Assert.Equal(new[] { 10, 100, 100, 10 }, program.Received.Select(p => p.GetProperty("size").GetInt32()));
        Assert.All(program.Received, p =>
        {
            Assert.Equal("fullscreen", p.GetProperty("window_mode").GetString());
            Assert.Equal("hdr10", p.GetProperty("signal_mode").GetString());
            Assert.Equal(program.Received[0].GetProperty("settings_revision").GetInt64(), p.GetProperty("settings_revision").GetInt64());
        });
        Assert.False(program.Received[0].TryGetProperty("preserve_hdr_calibration", out _));
        Assert.Equal(1, program.Received[1].GetProperty("preserve_hdr_calibration").GetInt32());
        Assert.Equal(1, program.Received[2].GetProperty("preserve_hdr_calibration").GetInt32());
        Assert.False(program.Received[3].TryGetProperty("preserve_hdr_calibration", out _));
    }

    [Fact]
    public async Task A_zero_apl_patch_is_a_10_percent_window_on_black()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowPatchAsync(new PatchRequest { R = 128, G = 128, B = 128, AplPercent = 0 });
        Assert.Equal(10, Assert.Single(program.Received).GetProperty("size").GetInt32());
    }

    [Fact]
    public async Task Clearing_keeps_the_hdr_signal_of_the_last_patch()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowPatchAsync(new PatchRequest
        {
            R = 600, G = 600, B = 600, InputMax = 1023, WindowPercent = 10, Signal = SignalMode.Hdr10,
            Range = SignalRange.Limited, MaxLuminance = 1000, MaxCll = 1000, MaxFall = 400,
        });
        await generator.ClearAsync();
        var black = program.Received[^1];
        Assert.Equal("hdr10", black.GetProperty("signal_mode").GetString());
        Assert.Equal(0, black.GetProperty("r").GetDouble());
        Assert.Equal(100, black.GetProperty("size").GetInt32());
        Assert.Equal(1000, black.GetProperty("max_luma").GetDouble());
    }

    [Fact]
    public async Task Each_patch_gets_a_new_sequence_and_is_delivered_once()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        for (var level = 0; level < 5; level++)
            await generator.ShowPatchAsync(new PatchRequest { R = level, G = level, B = level });
        await generator.ClearAsync();
        Assert.Equal(new long[] { 1, 2, 3, 4, 5, 6 }, program.Received.Select(p => p.GetProperty("sequence").GetInt64()));
        Assert.Equal(100, program.Received[^1].GetProperty("size").GetInt32());
    }

    [Fact]
    public async Task A_refused_patch_reports_the_generators_reason()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        program.RefuseWith = "Windows HDR is not enabled on the selected display";
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.ShowPatchAsync(new PatchRequest { R = 500, G = 500, B = 500, InputMax = 1023, Signal = SignalMode.Hdr10 }));
        Assert.Equal("Windows HDR is not enabled on the selected display", error.Message);
    }

    [Fact]
    public async Task A_patch_that_is_never_confirmed_times_out()
    {
        var (generator, program) = await ConnectedAsync(TimeSpan.FromMilliseconds(300));
        await using var _ = generator;
        await using var __ = program;
        program.Confirm = false;
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 }));
        Assert.Contains("did not confirm", error.Message);
    }

    [Fact]
    public async Task A_wrong_token_is_turned_away()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        var reply = await program.PollOnceAsync(new string('0', 64));
        Assert.Equal("{\"status\":\"unauthorized\"}", reply);
    }

    [Fact]
    public async Task Window_mode_and_alignment_are_passed_on()
    {
        var (generator, program) = await ConnectedAsync(fullscreen: false);
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowAlignmentAsync();
        var sent = Assert.Single(program.Received);
        Assert.Equal("align", sent.GetProperty("status").GetString());
        Assert.Equal("window", sent.GetProperty("window_mode").GetString());
        var before = sent.GetProperty("settings_revision").GetInt64();
        generator.SetFullscreen(true);
        await generator.ClearAsync();
        Assert.Equal("fullscreen", program.Received[^1].GetProperty("window_mode").GetString());
        Assert.True(program.Received[^1].GetProperty("settings_revision").GetInt64() > before);
    }

    [Fact]
    public async Task The_correction_mode_can_be_switched_off_while_running()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowAlignmentAsync();
        Assert.Equal("system", program.Received[^1].GetProperty("correction_mode").GetString());
        var before = program.Received[^1].GetProperty("settings_revision").GetInt64();
        generator.SetCorrection(ProfileCorrection.None);
        Assert.Equal(ProfileCorrection.None, generator.Correction);
        await generator.ClearAsync();
        Assert.Equal("none", program.Received[^1].GetProperty("correction_mode").GetString());
        Assert.True(program.Received[^1].GetProperty("settings_revision").GetInt64() > before);
        // The profile's own cLUT or matrix is applied by the patch window in the signal of the patch.
        generator.SetCorrection(ProfileCorrection.Clut);
        await generator.ShowPatchAsync(new PatchRequest { R = 512, G = 512, B = 512, InputMax = 1023, Signal = SignalMode.Hdr10, WindowPercent = 10 });
        Assert.Equal("clut", program.Received[^1].GetProperty("correction_mode").GetString());
        Assert.Equal("hdr10", program.Received[^1].GetProperty("correction_signal_mode").GetString());
        generator.SetCorrection(ProfileCorrection.Matrix);
        await generator.ShowPatchAsync(new PatchRequest { R = 128, G = 128, B = 128, InputMax = 255, WindowPercent = 10 });
        Assert.Equal("matrix", program.Received[^1].GetProperty("correction_mode").GetString());
        Assert.Equal("sdr", program.Received[^1].GetProperty("correction_signal_mode").GetString());
    }

    [Fact]
    public void A_correction_that_is_not_ready_names_the_likely_cause()
    {
        const string refused = "The selected ICC correction is not ready";
        Assert.Contains("B2A cLUT", BuiltInPatchGenerator.CorrectionHint(refused, ProfileCorrection.Clut));
        Assert.Contains("matrix", BuiltInPatchGenerator.CorrectionHint(refused, ProfileCorrection.Matrix));
        Assert.Equal("", BuiltInPatchGenerator.CorrectionHint(refused, ProfileCorrection.System));
        Assert.Equal("", BuiltInPatchGenerator.CorrectionHint("Invalid patch range", ProfileCorrection.Clut));
        Assert.Equal("matrix", BuiltInPatchGenerator.WireName(ProfileCorrection.Matrix));
    }

    [Fact]
    public async Task A_change_of_patch_signal_is_a_new_settings_revision()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        generator.SetCorrection(ProfileCorrection.Clut);
        await generator.ShowPatchAsync(new PatchRequest { R = 128, G = 128, B = 128, InputMax = 255, WindowPercent = 10 });
        var sdr = program.Received[^1].GetProperty("settings_revision").GetInt64();
        await generator.ShowPatchAsync(new PatchRequest { R = 100, G = 100, B = 100, InputMax = 255, WindowPercent = 10 });
        Assert.Equal(sdr, program.Received[^1].GetProperty("settings_revision").GetInt64());
        await generator.ShowPatchAsync(new PatchRequest { R = 512, G = 512, B = 512, InputMax = 1023, Signal = SignalMode.Hdr10, WindowPercent = 10 });
        Assert.True(program.Received[^1].GetProperty("settings_revision").GetInt64() > sdr);
        Assert.Equal("hdr10", program.Received[^1].GetProperty("correction_signal_mode").GetString());
    }

    private static byte[] FakeProfile()
    {
        var data = new byte[512];
        "acsp"u8.CopyTo(data.AsSpan(36));
        data[200] = 42;
        return data;
    }

    [Fact]
    public async Task A_profile_is_handed_to_the_generator_for_installation()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        var profile = FakeProfile();
        var message = await generator.InstallProfileAsync("Living Room 2026-12-05 SDR.icc", profile);
        Assert.Equal("Applied to Test Display", message);
        var (file, data) = Assert.Single(program.Installs);
        Assert.Equal("Living_Room_2026-12-05_SDR.icc", file);
        Assert.Equal(profile, data);
    }

    [Fact]
    public async Task A_failed_installation_reports_the_loader_message()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        program.InstallFailure = "Profile Loader could not verify the profile on the selected display";
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.InstallProfileAsync("a.icc", FakeProfile()));
        Assert.Equal(program.InstallFailure, error.Message);
    }

    [Fact]
    public async Task Only_icc_profiles_are_installed()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.InstallProfileAsync("a.icc", new byte[512]));
        Assert.Empty(program.Installs);
    }

    [Fact]
    public async Task The_applied_transform_is_confirmed_by_a_later_report()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        var wait = generator.WaitForAppliedTransformAsync("Panel ClosedLoop.icc", TimeSpan.FromSeconds(10));
        await Task.Delay(300);
        Assert.False(wait.IsCompleted);
        program.ActiveProfile = "Panel_ClosedLoop.icc";
        program.TransformReady = true;
        program.Presentation = "hardware-overlay";
        await wait;
        Assert.Equal("Panel_ClosedLoop.icc", generator.Status.ActiveProfile);
        Assert.True(generator.Status.TransformReady);
    }

    [Fact]
    public async Task A_composed_window_never_counts_as_applied()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        program.ActiveProfile = "Panel.icc";
        program.TransformReady = true;
        program.Presentation = "composed";
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.WaitForAppliedTransformAsync("Panel.icc", TimeSpan.FromMilliseconds(600)));
        Assert.Contains("hardware overlay", error.Message);
    }

    [Fact]
    public void A_report_from_before_the_install_is_not_proof()
    {
        var since = DateTimeOffset.UtcNow;
        var status = new PatchGeneratorStatus { ActiveProfile = "Panel.icc", TransformReady = true, Presentation = "hardware-overlay", LastSeen = since.AddSeconds(-1) };
        Assert.False(BuiltInPatchGenerator.IsAppliedTransform(status, "Panel.icc", since));
        Assert.True(BuiltInPatchGenerator.IsAppliedTransform(status with { LastSeen = since.AddSeconds(1) }, "panel.ICC", since));
        Assert.False(BuiltInPatchGenerator.IsAppliedTransform(status with { LastSeen = since.AddSeconds(1), TransformReady = false }, "Panel.icc", since));
    }

    [Theory]
    [InlineData("My Display.icc", "My_Display.icc")]
    [InlineData("../evil..name.icm", "evil.name.icc")]
    [InlineData("", "profile.icc")]
    public void Profile_names_are_made_safe(string name, string expected) =>
        Assert.Equal(expected, BuiltInPatchGenerator.SafeProfileName(name));

    [Fact]
    public async Task Dolby_vision_patches_are_refused_up_front()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        await Assert.ThrowsAsync<PatternGeneratorException>(() =>
            generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1, Signal = SignalMode.DolbyVision }));
        Assert.Empty(program.Received);
    }

    [Fact]
    public async Task A_window_can_stay_above_others_and_give_way_to_fullscreen()
    {
        var (generator, program) = await ConnectedAsync(fullscreen: false);
        await using var _ = generator;
        await using var __ = program;
        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 0, B = 0 });
        Assert.Equal(0, program.Received[^1].GetProperty("window_on_top").GetInt32());
        generator.SetWindow(false, true);
        await generator.ReshowAsync();
        Assert.Equal("window", program.Received[^1].GetProperty("window_mode").GetString());
        Assert.Equal(1, program.Received[^1].GetProperty("window_on_top").GetInt32());
        Assert.Equal(255, program.Received[^1].GetProperty("r").GetDouble());
        var revision = program.Received[^1].GetProperty("settings_revision").GetInt64();
        generator.SetWindow(false, true);
        await generator.ReshowAsync();
        Assert.Equal(revision, program.Received[^1].GetProperty("settings_revision").GetInt64());
        generator.SetWindow(true, true);
        await generator.ReshowAsync();
        Assert.Equal("fullscreen", program.Received[^1].GetProperty("window_mode").GetString());
    }

    [Fact]
    public async Task Esc_leaves_fullscreen_is_reported_once_and_keeps_the_generator_running()
    {
        var (generator, program) = await ConnectedAsync();
        await using var _ = generator;
        await using var __ = program;
        var pressed = 0;
        generator.EscapePressed += () => Interlocked.Increment(ref pressed);
        program.Escapes = 1;
        for (var i = 0; i < 100 && Volatile.Read(ref pressed) == 0; i++) await Task.Delay(20);
        await generator.ShowPatchAsync(new PatchRequest { R = 1, G = 1, B = 1 });
        await generator.ShowPatchAsync(new PatchRequest { R = 2, G = 2, B = 2 });
        Assert.Equal(1, pressed);
        Assert.False(generator.IsFullscreen);
        Assert.True(generator.IsConnected);
        Assert.Equal("window", program.Received[^1].GetProperty("window_mode").GetString());
    }

    [Theory]
    [InlineData(true, false, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, true)]
    public void An_idle_window_never_covers_the_display_tpgc_is_on(bool wanted, bool shared, bool fullscreen, bool onTop) =>
        Assert.Equal((fullscreen, onTop), new PatchWindowCover(() => shared, (_, _) => { }) { Wanted = wanted }.Current());

    [Fact]
    public void A_shared_display_is_covered_only_while_a_measurement_runs()
    {
        var applied = new List<(bool, bool)>();
        var cover = new PatchWindowCover(() => true, (f, t) => applied.Add((f, t)));
        var outer = cover.Begin(PatchCoverage.Cover, () => { });
        var inner = cover.Begin(PatchCoverage.Shared, () => { });
        using (cover.Uncover()) Assert.False(cover.Current().Fullscreen);
        Assert.True(cover.Current().Fullscreen);
        inner.Dispose();
        Assert.True(cover.Current().Fullscreen);
        outer.Dispose();
        outer.Dispose();
        Assert.False(cover.IsMeasuring);
        Assert.Equal((false, true), applied[^1]);
        // Continuous reads leave TPGC in reach; the user's choice of a window is kept unless MHC2 needs fullscreen.
        using (cover.Begin(PatchCoverage.Shared, () => { })) Assert.False(cover.Current().Fullscreen);
        cover.Wanted = false;
        using (cover.Begin(PatchCoverage.Cover, () => { })) Assert.False(cover.Current().Fullscreen);
        using (cover.Begin(PatchCoverage.Require, () => { })) Assert.True(cover.Current().Fullscreen);
    }

    [Fact]
    public void Another_display_stays_covered_during_questions_and_until_esc()
    {
        var stopped = 0;
        var cover = new PatchWindowCover(() => false, (_, _) => { });
        using (cover.Uncover()) Assert.True(cover.Current().Fullscreen);
        var run = cover.Begin(PatchCoverage.Cover, () => stopped++);
        Assert.True(cover.Escape());
        Assert.Equal(1, stopped);
        run.Dispose();
        Assert.False(cover.Current().Fullscreen);
        Assert.False(cover.Escape());
        using (cover.Begin(PatchCoverage.Cover, () => { })) Assert.True(cover.Current().Fullscreen);
    }
}
