using System.Net;
using Tpgc.Core.Patterns;

namespace Tpgc.PatchGenerator.Tests;

/// <summary>
/// The TPGC Companion on another computer: TPGC connects to the address the user typed, pairs with
/// the code the companion shows, and drives the patch window there through the companion.
/// </summary>
public class RemoteCompanionTests
{
    /// <summary>A companion on loopback whose "patch window" is a <see cref="FakePatchProgram"/>.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public CompanionHost Host { get; }
        public List<FakePatchProgram> Windows { get; } = [];
        public List<bool> Fullscreen { get; } = [];
        public List<CompanionHostPairing> Paired { get; } = [];

        public Rig(params CompanionHostPairing[] paired) : this(false, paired) { }

        /// <summary>A companion; <paramref name="trustThisComputer"/> off makes loopback pair like another computer.</summary>
        public Rig(bool trustThisComputer, params CompanionHostPairing[] paired)
        {
            Host = new CompanionHost(new CompanionHostOptions
            {
                Port = 0,
                ListenAddress = IPAddress.Loopback,
                ComputerName = "LIVINGROOM-PC",
                Version = "9.9.9",
                Paired = paired,
                TrustThisComputer = trustThisComputer,
                Launch = (port, token, fullscreen) =>
                {
                    var window = new FakePatchProgram(port, token);
                    window.Start();
                    lock (Windows)
                    {
                        Windows.Add(window);
                        Fullscreen.Add(fullscreen);
                    }
                    return window;
                },
            });
            Host.Paired += Paired.Add;
            Host.Start();
        }

        public string Address => $"127.0.0.1:{Host.Port}";

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            foreach (var window in Windows) await window.DisposeAsync();
        }
    }

    private static BuiltInPatchGenerator NewTpgc(string address, string? token = null, Func<string, CancellationToken, Task<string?>>? ask = null, bool fullscreen = true) =>
        new(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = "",
            CompanionAddress = address,
            CompanionToken = token,
            ClientName = "STUDY-PC",
            AskPairingCode = ask,
            Fullscreen = fullscreen,
            StartTimeout = TimeSpan.FromSeconds(5),
            PatchTimeout = TimeSpan.FromSeconds(5),
        });

    [Fact]
    public async Task A_new_tpgc_pairs_with_the_code_the_companion_shows_and_then_shows_patches()
    {
        await using var rig = new Rig();
        var prompts = new List<string>();
        var tpgcPaired = new List<PairedCompanion>();
        await using var tpgc = NewTpgc(rig.Address, ask: (prompt, _) =>
        {
            prompts.Add(prompt);
            Assert.Equal(CompanionHostState.Pairing, rig.Host.State);
            Assert.Equal("STUDY-PC", rig.Host.PeerComputer);
            return Task.FromResult<string?>(rig.Host.PairingCode);
        });
        tpgc.Paired += tpgcPaired.Add;
        Assert.True(tpgc.IsRemote);
        Assert.Equal("companion", tpgc.Info.Id);

        await tpgc.ConnectAsync();

        Assert.True(tpgc.IsConnected);
        Assert.Contains("LIVINGROOM-PC", Assert.Single(prompts));
        var paired = Assert.Single(tpgcPaired);
        Assert.Matches("^[0-9a-f]{64}$", paired.Token);
        Assert.Equal("LIVINGROOM-PC", paired.Computer);
        Assert.Equal(rig.Address, paired.Address);
        Assert.Equal(paired.Token, Assert.Single(rig.Paired).Token);
        Assert.Equal("STUDY-PC", rig.Paired[0].Computer);
        Assert.Equal("LIVINGROOM-PC", tpgc.RemoteComputer);
        Assert.Equal(CompanionHostState.Connected, rig.Host.State);
        Assert.Equal("", rig.Host.PairingCode);

        await tpgc.ShowPatchAsync(new PatchRequest { R = 255, G = 0, B = 0, WindowPercent = 10 });
        var window = Assert.Single(rig.Windows);
        Assert.Single(window.Received);
        Assert.True(Assert.Single(rig.Fullscreen));
    }

    [Fact]
    public async Task A_remembered_pairing_connects_without_a_code()
    {
        var token = new string('a', 64);
        await using var rig = new Rig(new CompanionHostPairing(token, "STUDY-PC"));
        await using var tpgc = NewTpgc(rig.Address, token, (_, _) => throw new InvalidOperationException("No code should be asked for."), fullscreen: false);
        await tpgc.ConnectAsync();
        Assert.True(tpgc.IsConnected);
        Assert.Empty(rig.Paired);
        Assert.False(Assert.Single(rig.Fullscreen));
    }

    [Fact]
    public async Task Tpgc_on_the_same_computer_connects_without_a_code()
    {
        await using var rig = new Rig(trustThisComputer: true);
        await using var tpgc = NewTpgc($"localhost:{rig.Host.Port}", ask: (_, _) => throw new InvalidOperationException("No code should be asked for."));
        await tpgc.ConnectAsync();
        Assert.True(tpgc.IsConnected);
        Assert.Empty(rig.Paired);
        await tpgc.ShowPatchAsync(new PatchRequest { R = 0, G = 255, B = 0 });
        Assert.Single(Assert.Single(rig.Windows).Received);
    }

    [Fact]
    public async Task A_forgotten_token_pairs_again()
    {
        await using var rig = new Rig();
        var asked = 0;
        await using var tpgc = NewTpgc(rig.Address, new string('b', 64), (_, _) => { asked++; return Task.FromResult<string?>(rig.Host.PairingCode); });
        await tpgc.ConnectAsync();
        Assert.Equal(1, asked);
        Assert.Single(rig.Paired);
    }

    [Fact]
    public async Task A_wrong_code_is_asked_again_and_three_wrong_codes_fail()
    {
        await using var rig = new Rig();
        var prompts = new List<string>();
        await using var tpgc = NewTpgc(rig.Address, ask: (prompt, _) =>
        {
            prompts.Add(prompt);
            return Task.FromResult<string?>(rig.Host.PairingCode == "000000" ? "111111" : "000000");
        });
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => tpgc.ConnectAsync());
        Assert.Contains("too many", error.Message);
        Assert.Equal(3, prompts.Count);
        Assert.Contains("not the one", prompts[1]);
        Assert.False(tpgc.IsConnected);
        Assert.Empty(rig.Paired);
        await WaitForAsync(() => rig.Host.State == CompanionHostState.Listening);
    }

    [Fact]
    public async Task Declining_to_type_the_code_cancels()
    {
        await using var rig = new Rig();
        await using var tpgc = NewTpgc(rig.Address, ask: (_, _) => Task.FromResult<string?>(null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tpgc.ConnectAsync());
        await WaitForAsync(() => rig.Host.State == CompanionHostState.Listening);
    }

    [Fact]
    public async Task A_second_tpgc_is_refused_while_one_is_connected()
    {
        var token = new string('c', 64);
        await using var rig = new Rig(new CompanionHostPairing(token, "STUDY-PC"));
        await using var first = NewTpgc(rig.Address, token);
        await first.ConnectAsync();
        await using var second = NewTpgc(rig.Address, token);
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => second.ConnectAsync());
        Assert.Contains("in use by STUDY-PC", error.Message);
        Assert.True(first.IsConnected);
    }

    [Fact]
    public async Task Disconnecting_closes_the_patch_window_and_the_companion_listens_again()
    {
        var token = new string('d', 64);
        await using var rig = new Rig(new CompanionHostPairing(token, "STUDY-PC"));
        await using var tpgc = NewTpgc(rig.Address, token);
        await tpgc.ConnectAsync();
        await tpgc.DisconnectAsync();
        Assert.False(tpgc.IsConnected);
        await WaitForAsync(() => rig.Host.State == CompanionHostState.Listening);

        // And it can be connected again.
        await tpgc.ConnectAsync();
        Assert.True(tpgc.IsConnected);
        Assert.Equal(2, rig.Windows.Count);
    }

    [Fact]
    public async Task A_closed_companion_is_reported_as_a_lost_connection()
    {
        var token = new string('e', 64);
        var rig = new Rig(new CompanionHostPairing(token, "STUDY-PC"));
        await using var tpgc = NewTpgc(rig.Address, token);
        var lost = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        tpgc.ConnectionLost += message => lost.TrySetResult(message);
        await tpgc.ConnectAsync();
        await rig.DisposeAsync();
        Assert.Contains("LIVINGROOM-PC", await lost.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(tpgc.IsConnected);
    }

    [Fact]
    public async Task A_profile_is_installed_through_the_companion()
    {
        var token = new string('f', 64);
        await using var rig = new Rig(new CompanionHostPairing(token, "STUDY-PC"));
        await using var tpgc = NewTpgc(rig.Address, token);
        await tpgc.ConnectAsync();
        // Large enough to need several reads, with the ICC signature where an ICC profile has it.
        var profile = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
        "acsp"u8.CopyTo(profile.AsSpan(36));
        await tpgc.InstallProfileAsync("Living room.icc", profile);
        var (file, data) = Assert.Single(Assert.Single(rig.Windows).Installs);
        Assert.EndsWith(".icc", file);
        Assert.Equal(profile, data);
    }

    [Fact]
    public async Task An_address_nothing_answers_at_gives_a_clear_error()
    {
        var unused = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        var port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();
        await using var tpgc = NewTpgc($"127.0.0.1:{port}");
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => tpgc.ConnectAsync());
        Assert.Contains("could not reach the TPGC Companion", error.Message);
    }

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20", 8090)]
    [InlineData(" 192.168.1.20:9000 ", "192.168.1.20", 9000)]
    [InlineData("http://studio-pc:8091/", "studio-pc", 8091)]
    [InlineData("[fe80::1]:8092", "fe80::1", 8092)]
    [InlineData("fe80::1", "fe80::1", 8090)]
    public void Addresses_are_read_with_the_companion_port_as_default(string typed, string host, int port) =>
        Assert.Equal((host, port), BuiltInPatchGenerator.ParseCompanionAddress(typed));

    [Theory]
    [InlineData("")]
    [InlineData("192.168.1.20:0")]
    [InlineData("192.168.1.20:70000")]
    [InlineData("192.168.1.20:abc")]
    [InlineData("my pc")]
    public void Bad_addresses_are_refused(string typed) =>
        Assert.Throws<PatternGeneratorException>(() => BuiltInPatchGenerator.ParseCompanionAddress(typed));

    [Fact]
    public async Task A_port_in_use_gives_a_clear_error()
    {
        await using var first = new Rig();
        await using var second = new CompanionHost(new CompanionHostOptions { Port = first.Host.Port, ListenAddress = IPAddress.Loopback });
        var error = Assert.Throws<PatternGeneratorException>(second.Start);
        Assert.Contains("already in use", error.Message);
    }

    [Fact]
    public async Task The_generator_on_this_computer_has_no_pairing_routes()
    {
        await using var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions { ExecutablePath = "", StartTimeout = TimeSpan.FromSeconds(5) });
        Assert.False(generator.IsRemote);
        Assert.Equal("builtin", generator.Info.Id);
        var connect = generator.ConnectAsync();
        while (generator.Port == 0) await Task.Delay(5);
        using var http = new HttpClient();
        using var response = await http.PostAsync($"http://127.0.0.1:{generator.Port}/api/icc/companion/pair-request", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var program = new FakePatchProgram(generator.Port, generator.Token);
        program.Start();
        await connect;
    }

    [Fact]
    public void Local_network_addresses_are_plain_ipv4()
    {
        foreach (var address in BuiltInPatchGenerator.LocalNetworkAddresses())
        {
            Assert.True(IPAddress.TryParse(address, out var parsed));
            Assert.Equal(System.Net.Sockets.AddressFamily.InterNetwork, parsed!.AddressFamily);
            Assert.False(IPAddress.IsLoopback(parsed));
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }
}
