using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Tpgc.Lg.Pairing;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

public class TransportTests
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(2);

    private static int UnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task Connects_over_plain_websocket_and_exchanges_hello()
    {
        await using var tv = new FakeTv();
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        Assert.True(connection.IsOpen);
        Assert.Equal("ws", connection.Scheme);
        Assert.Equal(tv.Port, connection.Port);
        var hello = await LgSession.HelloAsync(connection, Short, CancellationToken.None);
        Assert.Equal("tv", (string)hello["deviceType"]!);
    }

    [Fact]
    public async Task Accepts_the_self_signed_certificate_on_the_secure_endpoint()
    {
        await using var tv = new FakeTv(withTls: true);
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions(secureFirst: true));
        Assert.Equal("wss", connection.Scheme);
        Assert.Equal(tv.SecurePort, connection.Port);
        var hello = await LgSession.HelloAsync(connection, Short, CancellationToken.None);
        Assert.Equal("webOS", (string)hello["deviceOS"]!);
    }

    [Fact]
    public async Task Falls_back_to_the_plain_endpoint_when_the_secure_one_is_closed()
    {
        await using var tv = new FakeTv();
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions(deadPort: UnusedPort()));
        Assert.Equal("ws", connection.Scheme);
    }

    [Fact]
    public async Task Reports_failure_when_nothing_listens()
    {
        var options = new LgConnectionOptions { EndpointFactory = _ => [new Uri($"ws://127.0.0.1:{UnusedPort()}/")], ConnectTimeout = TimeSpan.FromSeconds(1) };
        Assert.Null(await LgConnection.TryConnectAsync("127.0.0.1", options));
        var ex = await Assert.ThrowsAsync<LgException>(() => LgConnection.ConnectAsync("127.0.0.1", options));
        Assert.Equal("not-sent", ex.DeliveryState);
    }

    [Fact]
    public void Default_endpoints_are_secure_3001_then_plain_3000()
    {
        var endpoints = new LgConnectionOptions().EndpointsFor("tv.example");
        Assert.Equal(["wss://tv.example:3001/", "ws://tv.example:3000/"], endpoints.Select(e => e.ToString()));
    }

    [Fact]
    public async Task Replies_are_matched_to_requests_by_id_even_out_of_order()
    {
        await using var tv = new FakeTv { RefuseBeforeRegistration = false };
        var gate = new TaskCompletionSource();
        tv.Handlers["ssap://test/slow"] = _ =>
        {
            gate.Task.Wait(TimeSpan.FromSeconds(2));
            return FakeTv.Ok(new JsonObject { ["which"] = "slow" });
        };
        tv.Handlers["ssap://test/fast"] = _ => FakeTv.Ok(new JsonObject { ["which"] = "fast" });
        await using var a = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        await using var b = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        var slow = a.RequestAsync("one", "ssap://test/slow", null, Short);
        var fast = await b.RequestAsync("two", "ssap://test/fast", null, Short);
        gate.SetResult();
        Assert.Equal("fast", (string)fast!.Payload!["which"]!);
        Assert.Equal("slow", (string)(await slow)!.Payload!["which"]!);
        Assert.Equal("one", (await slow)!.Id);
    }

    [Fact]
    public async Task Concurrent_requests_on_one_connection_each_get_their_own_reply()
    {
        await using var tv = new FakeTv { RefuseBeforeRegistration = false };
        tv.Handlers["ssap://test/echo"] = m => FakeTv.Ok(new JsonObject { ["n"] = m["payload"]!["n"]!.DeepClone() });
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        var tasks = Enumerable.Range(0, 20).Select(i => connection.RequestAsync("r" + i, "ssap://test/echo", new JsonObject { ["n"] = i }, Short)).ToArray();
        var replies = await Task.WhenAll(tasks);
        for (var i = 0; i < replies.Length; i++)
        {
            Assert.Equal(i, (int)replies[i]!.Payload!["n"]!);
        }
    }

    [Fact]
    public async Task Request_returns_null_on_timeout_and_honours_cancellation()
    {
        await using var tv = new FakeTv();
        tv.Handlers["ssap://test/silent"] = _ => null;
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        Assert.Null(await connection.RequestAsync("quiet", "ssap://test/silent", null, TimeSpan.FromMilliseconds(150)));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.RequestAsync("quiet2", "ssap://test/silent", null, TimeSpan.FromSeconds(10), cancel.Token));
    }

    [Fact]
    public async Task A_stream_receives_every_message_with_its_id()
    {
        await using var tv = new FakeTv { Pairing = FakePairing.PromptAccept };
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        using var stream = connection.OpenStream(LgRegistrationManifest.RegisterMessageId);
        Assert.True(await connection.SendAsync(LgRegistrationManifest.RegisterMessage(null, LgPairingType.Prompt, false, LgManifestStyle.LegacySigned)));
        var first = await stream.ReadAsync(Short);
        var second = await stream.ReadAsync(Short);
        Assert.Equal("response", first!.Type);
        Assert.Equal("registered", second!.Type);
    }

    [Fact]
    public async Task Listeners_learn_that_the_tv_closed_the_connection_and_reconnect_works()
    {
        await using var tv = new FakeTv { RefuseBeforeRegistration = false };
        tv.Handlers["ssap://test/silent"] = _ => null;
        await using var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        var pending = connection.RequestAsync("waiting", "ssap://test/silent", null, TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        tv.CloseAllConnections();
        var reply = await pending;
        Assert.True(reply is null || reply.IsClose);
        await Task.Delay(50);
        Assert.False(connection.IsOpen);
        Assert.False(await connection.SendAsync(LgRegistrationManifest.HelloMessage()));

        Assert.True(await connection.ReconnectAsync());
        Assert.True(connection.IsOpen);
        var info = await connection.RequestAsync("again", "ssap://system/getSystemInfo", null, Short);
        Assert.Equal("OLED65C2PUA", (string)info!.Payload!["modelName"]!);
        Assert.Equal(2, tv.ConnectionCount);
    }

    [Fact]
    public async Task Close_is_clean_and_idempotent()
    {
        await using var tv = new FakeTv();
        var connection = await LgConnection.ConnectAsync("127.0.0.1", tv.ConnectionOptions());
        await connection.CloseAsync();
        await connection.CloseAsync();
        Assert.False(connection.IsOpen);
        await connection.DisposeAsync();
        await connection.DisposeAsync();
    }
}

public class PairingTests
{
    [Fact]
    public async Task Stored_key_registers_without_a_prompt()
    {
        await using var tv = new FakeTv();
        tv.ValidKeys.Add("stored-key");
        await using var session = await LgSession.OpenAsync("127.0.0.1", "stored-key", tv.SessionOptions());
        Assert.False(session.PairPrompted);
        Assert.Equal("stored-key", session.ClientKey);
        Assert.Equal(LgManifestStyle.LegacySigned, session.Manifest);
        Assert.Equal("OLED65C2PUA", session.ModelName);
        Assert.Equal("03.33.85", session.SoftwareVersion);
        Assert.Equal(2022, session.Generation.PlatformYear);
        Assert.True(session.Capabilities.PlatformProfileApplied);

        var register = tv.Registrations.Single();
        Assert.Equal("stored-key", (string)register["client-key"]!);
        Assert.Equal("PROMPT", (string)register["pairingType"]!);
        Assert.False((bool)register["forcePairing"]!);
        Assert.True(LgJson.ContentEquals(LgRegistrationManifest.Build(LgManifestStyle.LegacySigned), register["manifest"]));
        Assert.Equal("hello", (string)tv.Received.First()["type"]!);
    }

    [Fact]
    public async Task Unpaired_tv_is_an_error_unless_pairing_is_allowed()
    {
        await using var tv = new FakeTv { Pairing = FakePairing.PromptIgnore };
        var ex = await Assert.ThrowsAsync<LgException>(() => LgSession.OpenAsync("127.0.0.1", null, tv.SessionOptions()));
        Assert.Contains("not paired", ex.Message);
        Assert.False(ex.NeedsPinPairing);
    }

    [Fact]
    public async Task Prompt_pairing_returns_a_key_that_is_then_reused()
    {
        await using var tv = new FakeTv();
        var prompted = false;
        var options = tv.SessionOptions();
        options.PairingPromptShown = () => prompted = true;
        var result = await LgPairing.ConnectAsync("127.0.0.1", null, options);
        Assert.True(prompted);
        Assert.True(result.PairPrompted);
        Assert.StartsWith("fake-key-", result.ClientKey);
        Assert.Equal("ws", result.Transport);
        Assert.Equal("OLED65C2PUA", result.ModelName);
        Assert.DoesNotContain(result.ClientKey, result.ToString());

        var again = await LgPairing.ConnectAsync("127.0.0.1", result.ClientKey, tv.SessionOptions());
        Assert.False(again.PairPrompted);
        Assert.Equal(result.ClientKey, again.ClientKey);
        Assert.Equal(result.ClientKey, (string)tv.Registrations.Last()["client-key"]!);
    }

    [Fact]
    public async Task Declined_prompt_fails_without_a_second_registration()
    {
        await using var tv = new FakeTv { Pairing = FakePairing.PromptDecline };
        var ex = await Assert.ThrowsAsync<LgException>(() => LgPairing.ConnectAsync("127.0.0.1", null, tv.SessionOptions()));
        Assert.True(ex.PairPrompted);
        Assert.Contains("denied", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(tv.Registrations);
    }

    [Fact]
    public async Task Unanswered_prompt_times_out()
    {
        await using var tv = new FakeTv { Pairing = FakePairing.PromptIgnore };
        var options = tv.SessionOptions(allowPairing: true);
        options.PairTimeout = TimeSpan.FromMilliseconds(300);
        var ex = await Assert.ThrowsAsync<LgException>(() => LgSession.OpenAsync("127.0.0.1", null, options));
        Assert.Contains("not accepted in time", ex.Message);
        Assert.True(ex.PairPrompted);
    }

    [Fact]
    public async Task Prompt_pairing_is_refused_when_the_tv_offers_pin_pairing()
    {
        await using var tv = new FakeTv();
        tv.Hello["pairingTypes"] = new JsonArray("PROMPT", "PIN", "COMBINED");
        var ex = await Assert.ThrowsAsync<LgException>(() => LgPairing.ConnectAsync("127.0.0.1", null, tv.SessionOptions()));
        Assert.True(ex.NeedsPinPairing);
        Assert.Contains("PIN pairing", ex.Message);
    }

    [Fact]
    public async Task Pin_pairing_submits_the_pin_and_returns_the_key()
    {
        await using var tv = new FakeTv { ExpectedPin = "24681357" };
        tv.Hello["pairingTypes"] = new JsonArray("PROMPT", "PIN");
        var shown = false;
        var result = await LgPairing.PairWithPinAsync(
            "127.0.0.1",
            null,
            async ct =>
            {
                await Task.Delay(50, ct);
                return " 2468-1357 ";
            },
            tv.SessionOptions(),
            new LgPinPairingOptions { PinShown = () => shown = true });
        Assert.True(shown);
        Assert.True(result.PairPrompted);
        Assert.StartsWith("fake-key-", result.ClientKey);
        Assert.Equal("LG TV PIN pairing completed.", result.Message);

        var register = tv.Registrations.Single();
        Assert.Equal("PIN", (string)register["pairingType"]!);
        Assert.True((bool)register["forcePairing"]!);
        var setPin = tv.RequestsFor("ssap://pairing/setPin").Single();
        Assert.Equal("set_pin", (string)setPin["id"]!);
        Assert.Equal("24681357", (string)setPin["payload"]!["pin"]!);

        await using var session = await LgSession.OpenAsync("127.0.0.1", result.ClientKey, tv.SessionOptions());
        Assert.False(session.PairPrompted);
    }

    [Fact]
    public async Task Wrong_pin_fails()
    {
        await using var tv = new FakeTv { ExpectedPin = "11112222" };
        var ex = await Assert.ThrowsAsync<LgException>(() => LgPairing.PairWithPinAsync("127.0.0.1", null, _ => Task.FromResult<string?>("99998888"), tv.SessionOptions()));
        Assert.Contains("wrong PIN", ex.Message);
    }

    [Fact]
    public async Task Pin_pairing_gives_up_when_no_pin_is_supplied()
    {
        await using var tv = new FakeTv();
        var ex = await Assert.ThrowsAsync<LgException>(() => LgPairing.PairWithPinAsync("127.0.0.1", null, _ => Task.FromResult<string?>(null), tv.SessionOptions()));
        Assert.Contains("timed out", ex.Message);
    }

    [Fact]
    public async Task Rejected_signed_identity_falls_back_to_unsigned_on_a_new_connection()
    {
        await using var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        tv.RejectedManifests.Add(LgManifestStyle.LegacySigned);
        await using var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        Assert.Equal(LgManifestStyle.Unsigned, session.Manifest);
        Assert.True(session.RegistrationFallback);
        Assert.Equal(2, tv.ConnectionCount);
        Assert.Equal(2, tv.Registrations.Count);
        Assert.True(LgJson.ContentEquals(LgRegistrationManifest.Build(LgManifestStyle.Unsigned), tv.Registrations.Last()["manifest"]));
    }

    [Fact]
    public async Task Zero_permission_key_is_replaced_by_the_generic_identity_and_remembered()
    {
        await using var tv = new FakeTv { RefuseBeforeRegistration = false };
        tv.ValidKeys.Add("k");
        tv.ZeroPermissionManifests.Add(LgManifestStyle.LegacySigned);
        var options = tv.SessionOptions();
        await using (var session = await LgSession.OpenAsync("127.0.0.1", "k", options))
        {
            Assert.Equal(LgManifestStyle.Generic, session.Manifest);
            Assert.Equal("zero-permission-legacy-key", session.ManifestReason);
            Assert.False(session.RegistrationFallback);
            Assert.Equal("OLED65C2PUA", session.ModelName);
        }

        Assert.Equal(2, tv.Registrations.Count);
        Assert.Single(tv.RequestsFor("ssap://audio/getVolume"));

        // The choice is remembered: the next connection goes straight to the generic identity.
        await using var second = await LgSession.OpenAsync("127.0.0.1", "k", options);
        Assert.Equal(LgManifestStyle.Generic, second.Manifest);
        Assert.Equal("memo", second.ManifestReason);
        Assert.Equal(3, tv.Registrations.Count);
    }

    [Fact]
    public async Task Newer_firmware_is_offered_the_identity_chosen_from_its_hello()
    {
        await using var tv = new FakeTv();
        tv.Hello["deviceOSReleaseVersion"] = "11.2.0";
        tv.ValidKeys.Add("k");
        await using var session = await LgSession.OpenAsync("127.0.0.1", "k", tv.SessionOptions());
        Assert.Equal(LgManifestStyle.TestRemote, session.Manifest);
        Assert.Equal("hello", session.ManifestReason);
        Assert.Empty(tv.RequestsFor("ssap://audio/getVolume"));
    }

    [Fact]
    public async Task Forced_generic_identity_is_used_when_requested()
    {
        await using var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        var options = tv.SessionOptions();
        options.ForceGenericManifest = true;
        await using var session = await LgSession.OpenAsync("127.0.0.1", "k", options);
        Assert.Equal(LgManifestStyle.Generic, session.Manifest);
        Assert.Equal("forced", session.ManifestReason);
    }

    [Fact]
    public async Task Expected_input_and_profile_are_checked_when_opening()
    {
        await using var tv = new FakeTv();
        tv.ValidKeys.Add("k");
        var options = tv.SessionOptions();
        options.ExpectedTvInput = "hdmi1";
        var ex = await Assert.ThrowsAsync<LgException>(() => LgSession.OpenAsync("127.0.0.1", "k", options));
        Assert.Equal("lg-input-context-changed", ex.ErrorCode);

        options.ExpectedTvInput = "hdmi2";
        string hash;
        await using (var session = await LgSession.OpenAsync("127.0.0.1", "k", options))
        {
            hash = session.Capabilities.ProfileHash;
        }

        options.ExpectedProfileHash = hash;
        await using (await LgSession.OpenAsync("127.0.0.1", "k", options))
        {
        }

        options.ExpectedProfileHash = new string('0', 64);
        ex = await Assert.ThrowsAsync<LgException>(() => LgSession.OpenAsync("127.0.0.1", "k", options));
        Assert.Equal("lg-capability-context-changed", ex.ErrorCode);
    }

    [Fact]
    public async Task Key_store_records_and_finds_keys_by_device_identity()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tpgc-lg-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var tv = new FakeTv();
            var store = new LgKeyStore(Path.Combine(directory, "clients.json"));
            Assert.Equal(string.Empty, await store.FindClientKeyForAddressAsync("127.0.0.1"));
            var result = await LgPairing.ConnectAsync("127.0.0.1", null, tv.SessionOptions());
            await store.RecordConnectionAsync(result);

            Assert.Equal(result.ClientKey, await store.FindClientKeyForAddressAsync("127.0.0.1"));
            Assert.Equal(result.ClientKey, await store.FindClientKeyAsync("11111111-2222-3333-4444-555555555555", null));
            Assert.Equal(result.ClientKey, await store.FindClientKeyAsync(null, "aa:bb:cc:dd:ee:ff"));
            var entry = Assert.Single(await store.ListAsync());
            Assert.Equal("OLED65C2PUA", entry.ModelName);
            Assert.DoesNotContain(result.ClientKey, entry.ToString());

            var saved = LgJson.ParseObject(await File.ReadAllTextAsync(store.FilePath))!;
            Assert.Equal("127.0.0.1", (string)saved["ip"]!);
            Assert.Equal(result.ClientKey, (string)saved["client_key"]!);
            Assert.Equal("OLED65C2PUA", (string)saved["model_name"]!);
            Assert.IsType<JsonArray>(saved["devices"]);

            await store.ForgetAsync("11111111-2222-3333-4444-555555555555", null);
            Assert.Equal(string.Empty, await store.FindClientKeyAsync("11111111-2222-3333-4444-555555555555", null));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
