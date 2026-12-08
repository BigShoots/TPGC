using System.Text;
using System.Text.Json;
using Tpgc.Core.Patterns;

namespace Tpgc.PatchGenerator.Tests;

/// <summary>A Patch Companion on another computer: pairing, remembered tokens and tokens from elsewhere.</summary>
public class RemoteCompanionTests
{
    private static readonly HttpClient Http = new();

    private static BuiltInPatchGenerator NewRemote(params string[] paired) => new(new BuiltInPatchGeneratorOptions
    {
        ExecutablePath = "",
        RemotePort = 0,
        RemoteListenAddress = System.Net.IPAddress.Loopback,
        PairedTokens = paired,
        PatchTimeout = TimeSpan.FromSeconds(5),
    });

    private static async Task<Task> StartAsync(BuiltInPatchGenerator generator, CancellationToken cancellationToken = default)
    {
        var connect = generator.ConnectAsync(cancellationToken);
        while (generator.Port == 0 && !connect.IsCompleted) await Task.Delay(5);
        return connect;
    }

    /// <summary>The companion's pairing request, as it sends it.</summary>
    private static async Task<(int Status, JsonElement Reply)> PairRequestAsync(int port)
    {
        using var response = await Http.PostAsync($"http://127.0.0.1:{port}/api/icc/companion/pair-request",
            new StringContent("{\"client\":\"LIVINGROOM-PC\",\"platform\":\"windows\",\"version\":\"1.4.29\"}", Encoding.UTF8, "application/json"));
        return ((int)response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    private static async Task<JsonElement> PairStatusAsync(int port, string request) =>
        JsonDocument.Parse(await Http.GetStringAsync($"http://127.0.0.1:{port}/api/icc/companion/pair-status?request={request}")).RootElement.Clone();

    [Fact]
    public async Task A_new_companion_pairs_with_the_code_it_shows_and_then_connects()
    {
        await using var generator = NewRemote();
        Assert.True(generator.IsRemote);
        Assert.Equal("companion", generator.Info.Id);
        var paired = new List<PairedCompanion>();
        generator.Paired += paired.Add;
        var connect = await StartAsync(generator);

        var (status, reply) = await PairRequestAsync(generator.Port);
        Assert.Equal(200, status);
        var request = reply.GetProperty("request").GetString()!;
        var code = reply.GetProperty("code").GetString()!;
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Equal(180, reply.GetProperty("expires_in").GetInt32());
        Assert.Equal("pending", (await PairStatusAsync(generator.Port, request)).GetProperty("status").GetString());

        var waiting = Assert.Single(generator.PendingApprovals);
        Assert.Equal(CompanionApprovalKind.Pairing, waiting.Kind);
        Assert.Equal(code, waiting.Code);
        Assert.Equal("LIVINGROOM-PC", waiting.Computer);
        Assert.Equal("127.0.0.1", waiting.Address);
        Assert.False(connect.IsCompleted);

        Assert.True(generator.Approve(waiting.Id));
        var approved = await PairStatusAsync(generator.Port, request);
        Assert.Equal("approved", approved.GetProperty("status").GetString());
        var token = approved.GetProperty("token").GetString()!;
        Assert.Matches("^[0-9a-f]{64}$", token);
        Assert.Equal(token, Assert.Single(paired).Token);
        Assert.Equal("LIVINGROOM-PC", paired[0].Computer);
        // The answer is given once, as on PGenerator.
        Assert.Equal("expired", (await PairStatusAsync(generator.Port, request)).GetProperty("status").GetString());
        Assert.Empty(generator.PendingApprovals);

        await using var program = new FakePatchProgram(generator.Port, token);
        program.Start();
        await connect.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(generator.IsConnected);
        Assert.Equal("127.0.0.1", generator.RemoteAddress);
        await generator.ShowPatchAsync(new PatchRequest { R = 255, G = 0, B = 0 });
        Assert.Single(program.Received);
    }

    [Fact]
    public async Task A_denied_pairing_is_reported_to_the_companion()
    {
        await using var generator = NewRemote();
        using var stop = new CancellationTokenSource();
        var connect = await StartAsync(generator, stop.Token);
        var (_, reply) = await PairRequestAsync(generator.Port);
        var request = reply.GetProperty("request").GetString()!;
        Assert.True(generator.Deny(Assert.Single(generator.PendingApprovals).Id));
        Assert.Equal("denied", (await PairStatusAsync(generator.Port, request)).GetProperty("status").GetString());
        Assert.Empty(generator.PendingApprovals);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect);
        Assert.False(generator.IsConnected);
    }

    [Fact]
    public async Task A_remembered_token_connects_without_pairing_and_others_are_refused()
    {
        var token = new string('a', 64);
        await using var generator = NewRemote(token);
        var connect = await StartAsync(generator);
        await using var program = new FakePatchProgram(generator.Port, token);
        Assert.Contains("unauthorized", await program.PollOnceAsync(new string('b', 64)));
        program.Start();
        await connect.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(generator.IsConnected);
    }

    [Fact]
    public async Task A_token_from_elsewhere_waits_for_approval_and_is_accepted_once_approved()
    {
        var foreign = new string('c', 64);
        await using var generator = NewRemote();
        var paired = new List<PairedCompanion>();
        generator.Paired += paired.Add;
        var connect = await StartAsync(generator);
        await using var program = new FakePatchProgram(generator.Port, foreign);
        Assert.Contains("unauthorized", await program.PollOnceAsync());
        Assert.Contains("unauthorized", await program.PollOnceAsync());
        var waiting = Assert.Single(generator.PendingApprovals);
        Assert.Equal(CompanionApprovalKind.UnknownToken, waiting.Kind);
        Assert.Equal("test", waiting.Computer);
        Assert.Equal("", waiting.Code);

        Assert.True(generator.Approve(waiting.Id));
        Assert.Equal(foreign, Assert.Single(paired).Token);
        program.Start();
        await connect.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(generator.IsConnected);
    }

    [Fact]
    public async Task A_refused_token_is_not_offered_again()
    {
        await using var generator = NewRemote();
        using var stop = new CancellationTokenSource();
        var connect = await StartAsync(generator, stop.Token);
        await using var program = new FakePatchProgram(generator.Port, new string('d', 64));
        await program.PollOnceAsync();
        Assert.True(generator.Deny(Assert.Single(generator.PendingApprovals).Id));
        await program.PollOnceAsync();
        Assert.Empty(generator.PendingApprovals);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect);
    }

    [Fact]
    public async Task Waiting_requests_are_limited()
    {
        await using var generator = NewRemote();
        using var stop = new CancellationTokenSource();
        var connect = await StartAsync(generator, stop.Token);
        for (var i = 0; i < 4; i++) Assert.Equal(200, (await PairRequestAsync(generator.Port)).Status);
        var (status, reply) = await PairRequestAsync(generator.Port);
        Assert.Equal(429, status);
        Assert.Contains("Too many", reply.GetProperty("message").GetString());
        Assert.Equal(4, generator.PendingApprovals.Count);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect);
    }

    [Fact]
    public async Task The_generator_on_this_computer_does_not_pair()
    {
        await using var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions { ExecutablePath = "", StartTimeout = TimeSpan.FromSeconds(5) });
        Assert.False(generator.IsRemote);
        Assert.Equal("builtin", generator.Info.Id);
        var connect = generator.ConnectAsync();
        while (generator.Port == 0) await Task.Delay(5);
        var (status, _) = await PairRequestAsync(generator.Port);
        Assert.Equal(404, status);
        await using var program = new FakePatchProgram(generator.Port, generator.Token);
        program.Start();
        await connect;
    }

    [Fact]
    public async Task A_port_in_use_gives_a_clear_error()
    {
        await using var first = NewRemote();
        using var stop = new CancellationTokenSource();
        var connect = await StartAsync(first, stop.Token);
        await using var second = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions { ExecutablePath = "", RemotePort = first.Port, RemoteListenAddress = System.Net.IPAddress.Loopback });
        var error = await Assert.ThrowsAsync<PatternGeneratorException>(() => second.ConnectAsync());
        Assert.Contains("already in use", error.Message);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connect);
    }

    [Fact]
    public void Local_network_addresses_are_plain_ipv4()
    {
        foreach (var address in BuiltInPatchGenerator.LocalNetworkAddresses())
        {
            Assert.True(System.Net.IPAddress.TryParse(address, out var parsed));
            Assert.Equal(System.Net.Sockets.AddressFamily.InterNetwork, parsed!.AddressFamily);
            Assert.False(System.Net.IPAddress.IsLoopback(parsed));
        }
    }
}
