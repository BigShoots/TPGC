using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Tpgc.Lg.Pairing;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

/// <summary>How the fake TV treats a registration that carries no valid key.</summary>
internal enum FakePairing
{
    /// <summary>Show a prompt and accept it after a short delay.</summary>
    PromptAccept,

    /// <summary>Show a prompt and decline it.</summary>
    PromptDecline,

    /// <summary>Show a prompt and never answer.</summary>
    PromptIgnore,
}

/// <summary>
/// An in-process stand-in for a webOS TV that listens on loopback only. It
/// speaks enough of the protocol for the tests: hello, registration with
/// prompt and PIN pairing, key reuse, settings, the notification bridge and
/// the calibration channel, and it records everything it receives.
/// </summary>
internal sealed class FakeTv : IAsyncDisposable
{
    private readonly TcpListener _plain;
    private readonly TcpListener? _secure;
    private readonly X509Certificate2? _certificate;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _tasks = new();
    private readonly ConcurrentBag<WebSocket> _sockets = new();
    private int _alertCounter;
    private int _keyCounter;

    public FakeTv(bool withTls = false)
    {
        _plain = new TcpListener(IPAddress.Loopback, 0);
        _plain.Start();
        _tasks.Add(AcceptLoopAsync(_plain, false));
        if (withTls)
        {
            _certificate = CreateCertificate();
            _secure = new TcpListener(IPAddress.Loopback, 0);
            _secure.Start();
            _tasks.Add(AcceptLoopAsync(_secure, true));
        }
    }

    public int Port => ((IPEndPoint)_plain.LocalEndpoint).Port;

    public int SecurePort => _secure is null ? 0 : ((IPEndPoint)_secure.LocalEndpoint).Port;

    public JsonObject Hello { get; set; } = new()
    {
        ["protocolVersion"] = 1,
        ["deviceType"] = "tv",
        ["deviceOS"] = "webOS",
        ["deviceOSVersion"] = "7.3.0",
        ["deviceOSReleaseVersion"] = "7.3.0",
        ["deviceUUID"] = "11111111-2222-3333-4444-555555555555",
        ["pairingTypes"] = new JsonArray("PROMPT"),
    };

    public JsonObject SystemInfo { get; set; } = new() { ["returnValue"] = true, ["modelName"] = "OLED65C2PUA", ["receiverType"] = "atsc" };

    public JsonObject SoftwareInfo { get; set; } = new()
    {
        ["returnValue"] = true,
        ["product_name"] = "webOSTV 7.0",
        ["model_name"] = "HE_DTV_W22O_AFABATAA",
        ["major_ver"] = "03",
        ["minor_ver"] = "33.85",
        ["device_id"] = "AA:BB:CC:DD:EE:FF",
    };

    public HashSet<string> ValidKeys { get; } = new(StringComparer.Ordinal);

    public FakePairing Pairing { get; set; } = FakePairing.PromptAccept;

    public TimeSpan PromptDelay { get; set; } = TimeSpan.FromMilliseconds(80);

    public string ExpectedPin { get; set; } = "12345678";

    /// <summary>Registration identities the TV rejects outright with an error.</summary>
    public HashSet<LgManifestStyle> RejectedManifests { get; } = new();

    /// <summary>Registration identities whose keys register but are refused every command.</summary>
    public HashSet<LgManifestStyle> ZeroPermissionManifests { get; } = new();

    /// <summary>When true, requests sent before registration are refused; otherwise they are answered.</summary>
    public bool RefuseBeforeRegistration { get; set; } = true;

    public string ForegroundApp { get; set; } = "com.webos.app.hdmi2";

    public JsonArray ExternalInputs { get; set; } = new(
        new JsonObject { ["id"] = "HDMI_1", ["label"] = "HDMI 1", ["appId"] = "com.webos.app.hdmi1", ["connected"] = false },
        new JsonObject { ["id"] = "HDMI_2", ["label"] = "Player", ["appId"] = "com.webos.app.hdmi2", ["connected"] = true });

    /// <summary>Settings by category. Dimensions are ignored, as on a real TV's active read.</summary>
    public ConcurrentDictionary<string, JsonObject> Settings { get; } = new(StringComparer.Ordinal);

    /// <summary>Picture modes the settings route accepts; null accepts any.</summary>
    public HashSet<string>? SelectablePictureModes { get; set; }

    /// <summary>When true the public settings route refuses writes for lack of permission.</summary>
    public bool SettingsWriteDenied { get; set; }

    /// <summary>When false the TV does not report its picture mode.</summary>
    public bool PictureModeReadable { get; set; } = true;

    /// <summary>Every message received after the websocket handshake, in order.</summary>
    public ConcurrentQueue<JsonObject> Received { get; } = new();

    /// <summary>Every registration request received.</summary>
    public ConcurrentQueue<JsonObject> Registrations { get; } = new();

    /// <summary>Payloads of every calibration write, in order.</summary>
    public ConcurrentQueue<JsonObject> CalibrationWrites { get; } = new();

    /// <summary>Scripted replies for calibration writes, by command; each reply is used once.</summary>
    public ConcurrentDictionary<string, ConcurrentQueue<JsonObject?>> CalibrationScript { get; } = new(StringComparer.Ordinal);

    /// <summary>When false, calibration reads fail the way they do on TVs without readback.</summary>
    public bool CalibrationReadback { get; set; } = true;

    /// <summary>Bytes stored per read command.</summary>
    public ConcurrentDictionary<string, JsonObject> CalibrationStore { get; } = new(StringComparer.Ordinal);

    /// <summary>Overrides for specific request URIs. Return the reply envelope without its id, or null to stay silent.</summary>
    public ConcurrentDictionary<string, Func<JsonObject, JsonObject?>> Handlers { get; } = new(StringComparer.Ordinal);

    public int ConnectionCount;

    public LgConnectionOptions ConnectionOptions(bool secureFirst = false, int? deadPort = null) => new()
    {
        EndpointFactory = _ =>
        {
            var list = new List<Uri>();
            if (deadPort is not null)
            {
                list.Add(new Uri($"wss://127.0.0.1:{deadPort}/"));
            }

            if (secureFirst && _secure is not null)
            {
                list.Add(new Uri($"wss://127.0.0.1:{SecurePort}/"));
            }

            list.Add(new Uri($"ws://127.0.0.1:{Port}/"));
            return list;
        },
    };

    public LgSessionOptions SessionOptions(bool allowPairing = false) => new()
    {
        Connection = ConnectionOptions(),
        ConnectTimeout = TimeSpan.FromMilliseconds(700),
        PairTimeout = TimeSpan.FromSeconds(3),
        AllowPairing = allowPairing,
        ManifestMemo = new LgManifestMemo(),
        ReconnectDelay = TimeSpan.FromMilliseconds(20),
    };

    public IEnumerable<JsonObject> RequestsFor(string uri) => Received.Where(m => LgJson.Text(m, "uri") == uri);

    public void CloseAllConnections()
    {
        foreach (var socket in _sockets)
        {
            socket.Abort();
        }
    }

    public static JsonObject Ok(JsonObject? payload = null)
    {
        payload ??= new JsonObject();
        payload["returnValue"] = true;
        return new JsonObject { ["type"] = "response", ["payload"] = payload };
    }

    public static JsonObject Error(string error, JsonObject? payload = null)
        => new() { ["type"] = "error", ["error"] = error, ["payload"] = payload ?? new JsonObject() };

    public static JsonObject Rejected(int errorCode, string errorText)
        => new() { ["type"] = "response", ["payload"] = new JsonObject { ["returnValue"] = false, ["errorCode"] = errorCode, ["errorText"] = errorText } };

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _plain.Stop();
        _secure?.Stop();
        CloseAllConnections();
        try
        {
            await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Connections are torn down abruptly on purpose.
        }

        _certificate?.Dispose();
        _stop.Dispose();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=fake-webos-tv", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }

    private async Task AcceptLoopAsync(TcpListener listener, bool tls)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch
            {
                return;
            }

            lock (_tasks)
            {
                _tasks.Add(Task.Run(() => ServeAsync(client, tls)));
            }
        }
    }

    private async Task ServeAsync(TcpClient client, bool tls)
    {
        using var owned = client;
        try
        {
            Stream stream = client.GetStream();
            if (tls)
            {
                var ssl = new SslStream(stream, false);
                await ssl.AuthenticateAsServerAsync(_certificate!);
                stream = ssl;
            }

            var key = await ReadUpgradeKeyAsync(stream);
            if (key is null)
            {
                return;
            }

            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            var reply = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply));
            using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
            _sockets.Add(socket);
            Interlocked.Increment(ref ConnectionCount);
            await new Peer(this, socket).RunAsync(_stop.Token);
        }
        catch
        {
            // A dropped connection ends this peer.
        }
    }

    private static async Task<string?> ReadUpgradeKeyAsync(Stream stream)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        while (buffer.Count < 8192)
        {
            if (await stream.ReadAsync(one) == 0)
            {
                return null;
            }

            buffer.Add(one[0]);
            var n = buffer.Count;
            if (n >= 4 && buffer[n - 4] == '\r' && buffer[n - 3] == '\n' && buffer[n - 2] == '\r' && buffer[n - 1] == '\n')
            {
                break;
            }
        }

        foreach (var line in Encoding.ASCII.GetString(buffer.ToArray()).Split("\r\n"))
        {
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
            {
                return line["Sec-WebSocket-Key:".Length..].Trim();
            }
        }

        return null;
    }

    private sealed class Peer(FakeTv tv, WebSocket socket)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private bool _registered;
        private bool _zeroPermission;
        private bool _awaitingPin;
        private string _registerId = "register_0";

        public async Task RunAsync(CancellationToken stop)
        {
            var buffer = new byte[64 * 1024];
            using var assembled = new MemoryStream();
            while (socket.State == WebSocketState.Open)
            {
                assembled.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, stop);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                        return;
                    }

                    assembled.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                var message = LgJson.ParseObject(Encoding.UTF8.GetString(assembled.GetBuffer(), 0, (int)assembled.Length));
                if (message is null)
                {
                    continue;
                }

                tv.Received.Enqueue(message);
                await HandleAsync(message, stop);
            }
        }

        private async Task SendAsync(JsonObject envelope, string? id)
        {
            if (id is not null)
            {
                envelope["id"] = id;
            }

            await _sendLock.WaitAsync();
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(envelope.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private async Task HandleAsync(JsonObject message, CancellationToken stop)
        {
            var type = LgJson.Text(message, "type");
            var id = message["id"] is null ? null : LgJson.Text(message["id"]);
            var payload = message["payload"] as JsonObject ?? new JsonObject();
            if (type == "hello")
            {
                await SendAsync(new JsonObject { ["type"] = "hello", ["payload"] = tv.Hello.DeepClone() }, id);
                return;
            }

            if (type == "register")
            {
                await RegisterAsync(id, payload, stop);
                return;
            }

            if (type != "request")
            {
                return;
            }

            var uri = LgJson.Text(message, "uri");
            if (uri == "ssap://pairing/setPin")
            {
                if (!_awaitingPin)
                {
                    await SendAsync(Error("403 not pairing"), id);
                }
                else if (LgJson.Text(payload, "pin") != tv.ExpectedPin)
                {
                    await SendAsync(Error("403 wrong PIN"), id);
                }
                else
                {
                    _awaitingPin = false;
                    await SendAsync(Ok(), id);
                    await GrantAsync(_registerId);
                }

                return;
            }

            if (tv.Handlers.TryGetValue(uri, out var handler))
            {
                var custom = handler(message);
                if (custom is not null)
                {
                    await SendAsync(custom, id);
                }

                return;
            }

            if ((!_registered && tv.RefuseBeforeRegistration) || _zeroPermission)
            {
                await SendAsync(Error("401 insufficient permissions"), id);
                return;
            }

            var reply = Dispatch(uri, payload);
            if (reply is not null)
            {
                await SendAsync(reply, id);
            }
        }

        private async Task RegisterAsync(string? id, JsonObject payload, CancellationToken stop)
        {
            tv.Registrations.Enqueue((JsonObject)payload.DeepClone());
            _registerId = id ?? "register_0";
            var manifest = payload["manifest"] as JsonObject;
            LgManifestStyle? style = null;
            foreach (var candidate in Enum.GetValues<LgManifestStyle>())
            {
                if (LgJson.ContentEquals(manifest, LgRegistrationManifest.Build(candidate)))
                {
                    style = candidate;
                    break;
                }
            }

            if (style is not null && tv.RejectedManifests.Contains(style.Value))
            {
                await SendAsync(Error("401 invalid application signature"), id);
                return;
            }

            _zeroPermission = style is not null && tv.ZeroPermissionManifests.Contains(style.Value);
            var key = LgJson.Text(payload, "client-key");
            if (key.Length != 0 && tv.ValidKeys.Contains(key))
            {
                _registered = true;
                await SendAsync(new JsonObject { ["type"] = "registered", ["payload"] = new JsonObject { ["client-key"] = key } }, id);
                return;
            }

            var pairingType = LgJson.Text(payload, "pairingType");
            if (pairingType is "PIN" or "COMBINED" or "LGSWITCH-PIN")
            {
                _awaitingPin = true;
                await SendAsync(new JsonObject { ["type"] = "response", ["payload"] = new JsonObject { ["pairingType"] = pairingType, ["returnValue"] = true } }, id);
                return;
            }

            await SendAsync(new JsonObject { ["type"] = "response", ["payload"] = new JsonObject { ["pairingType"] = "PROMPT", ["returnValue"] = true } }, id);
            if (tv.Pairing == FakePairing.PromptIgnore)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(tv.PromptDelay, stop);
                    if (tv.Pairing == FakePairing.PromptDecline)
                    {
                        await SendAsync(Error("403 User denied access"), id);
                    }
                    else
                    {
                        await GrantAsync(id);
                    }
                }
                catch
                {
                    // The connection went away while the prompt was showing.
                }
            }, CancellationToken.None);
        }

        private async Task GrantAsync(string? id)
        {
            var key = "fake-key-" + Interlocked.Increment(ref tv._keyCounter);
            tv.ValidKeys.Add(key);
            _registered = true;
            await SendAsync(new JsonObject { ["type"] = "registered", ["payload"] = new JsonObject { ["client-key"] = key } }, id);
        }

        private JsonObject? Dispatch(string uri, JsonObject payload)
        {
            switch (uri)
            {
                case "ssap://system/getSystemInfo":
                    return new JsonObject { ["type"] = "response", ["payload"] = tv.SystemInfo.DeepClone() };
                case "ssap://com.webos.service.update/getCurrentSWInformation":
                    return new JsonObject { ["type"] = "response", ["payload"] = tv.SoftwareInfo.DeepClone() };
                case "ssap://audio/getVolume":
                    return Ok(new JsonObject { ["volume"] = 10, ["muted"] = false });
                case "ssap://audio/getStatus":
                    return Ok(new JsonObject { ["mute"] = false, ["volume"] = 10 });
                case "ssap://audio/setMute":
                case "ssap://audio/volumeUp":
                case "ssap://audio/volumeDown":
                    return Ok();
                case "ssap://com.webos.applicationManager/getForegroundAppInfo":
                    return Ok(new JsonObject { ["appId"] = tv.ForegroundApp });
                case "ssap://tv/getExternalInputList":
                    return Ok(new JsonObject { ["devices"] = tv.ExternalInputs.DeepClone() });
                case "ssap://tv/switchInput":
                    tv.ForegroundApp = "com.webos.app." + LgJson.Text(payload, "inputId").ToLowerInvariant().Replace("_", string.Empty, StringComparison.Ordinal);
                    return Ok();
                case "ssap://settings/getSystemSettings":
                    return GetSettings(payload);
                case "ssap://settings/setSystemSettings":
                    return tv.SettingsWriteDenied ? Error("401 insufficient permissions") : SetSettings(payload);
                case "ssap://system.notifications/createAlert":
                    return Ok(new JsonObject { ["alertId"] = "com.webos.service.apiadapter.pub-77-" + Interlocked.Increment(ref tv._alertCounter) });
                case "ssap://system.notifications/closeAlert":
                    return CloseAlert(payload);
                case "ssap://externalpq/setExternalPqData":
                    return CalibrationWrite(payload);
                case "ssap://externalpq/getExternalPqData":
                    return CalibrationRead(payload);
                default:
                    return Error("404 no such service or method");
            }
        }

        private JsonObject GetSettings(JsonObject payload)
        {
            var category = LgJson.Text(payload, "category");
            var store = tv.Settings.GetOrAdd(category.StartsWith("picture", StringComparison.Ordinal) ? "picture" : category, _ => new JsonObject());
            var settings = new JsonObject();
            lock (store)
            {
                foreach (var key in payload["keys"] as JsonArray ?? new JsonArray())
                {
                    var name = LgJson.Text(key);
                    if (name == "pictureMode" && !tv.PictureModeReadable)
                    {
                        continue;
                    }

                    if (store.TryGetPropertyValue(name, out var value))
                    {
                        settings[name] = value?.DeepClone();
                    }
                }
            }

            return Ok(new JsonObject { ["category"] = category, ["settings"] = settings });
        }

        private JsonObject SetSettings(JsonObject payload)
        {
            var category = LgJson.Text(payload, "category");
            var incoming = payload["settings"] as JsonObject ?? new JsonObject();
            if (incoming["pictureMode"] is { } mode && tv.SelectablePictureModes is not null && !tv.SelectablePictureModes.Contains(LgJson.Text(mode)))
            {
                return Error("500 Application error", new JsonObject { ["returnValue"] = false, ["errorText"] = "There is No matched extended item: pictureMode" });
            }

            var store = tv.Settings.GetOrAdd(category.StartsWith("picture", StringComparison.Ordinal) ? "picture" : category, _ => new JsonObject());
            lock (store)
            {
                foreach (var pair in incoming)
                {
                    store[pair.Key] = pair.Value?.DeepClone();
                }
            }

            return Ok();
        }

        private JsonObject CloseAlert(JsonObject payload)
        {
            var alertId = LgJson.Text(payload, "alertId");
            if (alertId.Contains(".pub-", StringComparison.Ordinal))
            {
                return Error("404 unknown alert");
            }

            // Closing the alert runs the service call attached to it.
            var create = tv.Received.LastOrDefault(m => LgJson.Text(m, "uri") == "ssap://system.notifications/createAlert");
            if (create?["payload"]?["onclose"] is JsonObject onClose
                && LgJson.Text(onClose, "uri").EndsWith("com.webos.settingsservice/setSystemSettings", StringComparison.Ordinal)
                && onClose["params"] is JsonObject parameters)
            {
                SetSettings(parameters);
            }

            return Ok();
        }

        private JsonObject? CalibrationWrite(JsonObject payload)
        {
            tv.CalibrationWrites.Enqueue((JsonObject)payload.DeepClone());
            var command = LgJson.Text(payload, "command");
            if (tv.CalibrationScript.TryGetValue(command, out var script) && script.TryDequeue(out var scripted))
            {
                return scripted;
            }

            var readCommand = command switch
            {
                "1D_DPG_DATA" => "GET_1D_DPG_DATA",
                "3D_DPG_DATA" => "GET_3D_DPG_DATA",
                "3D_LUT_BT709_DATA" => "GET_3D_LUT_BT709_DATA",
                "BT709_3D_LUT_DATA" or "BT2020_3D_LUT_DATA" or "3D_LUT_DATA" => "GET_3D_LUT_DATA",
                _ => null,
            };
            if (readCommand is not null)
            {
                tv.CalibrationStore[readCommand] = new JsonObject { ["data"] = payload["data"]?.DeepClone(), ["dataCount"] = payload["dataCount"]?.DeepClone() };
            }

            return Ok();
        }

        private JsonObject CalibrationRead(JsonObject payload)
        {
            var command = LgJson.Text(payload, "command");
            if (!tv.CalibrationReadback)
            {
                return Rejected(-1, "No file path from tvservice");
            }

            return tv.CalibrationStore.TryGetValue(command, out var stored) ? Ok((JsonObject)stored.DeepClone()) : Ok(new JsonObject { ["data"] = string.Empty });
        }
    }
}
