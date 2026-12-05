using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Tpgc.Generators.Tests;

internal sealed record RecordedRequest(string Method, string Path, string Query, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement.Clone();
}

internal sealed record FakeResponse(int Status, string Body);

/// <summary>
/// An in-process stand-in for a PGenerator's web interface. It listens on a loopback
/// port, records every request and answers with the same shapes the device uses.
/// </summary>
internal sealed class FakePGenerator : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<RecordedRequest> _requests = [];
    private readonly Task _loop;
    private int _restartPolls;

    public FakePGenerator()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public CancellationToken Stopping => _stop.Token;

    /// <summary>Settings as the device keeps them: a flat set of strings.</summary>
    public Dictionary<string, string> Config { get; } = new()
    {
        ["is_sdr"] = "1", ["is_hdr"] = "0", ["dv_status"] = "0", ["is_ll_dovi"] = "0", ["is_std_dovi"] = "0",
        ["eotf"] = "0", ["max_bpc"] = "8", ["color_format"] = "0", ["rgb_quant_range"] = "2", ["colorimetry"] = "2",
        ["max_luma"] = "1000", ["min_luma"] = "50", ["max_cll"] = "1000", ["max_fall"] = "400",
        ["dv_transport"] = "standard", ["mode_idx"] = "-1",
    };

    /// <summary>States answered by successive restart status polls; the last one repeats.</summary>
    public List<string> RestartStates { get; set; } = ["pending", "starting", "ready"];

    public string RestartMessage { get; set; } = "The renderer is running and owns DRM master.";

    public string RestartId { get; set; } = "19a3f2c81d4-4d2-3-5f1a2b3c";

    /// <summary>Answers a request itself, or returns null to get the standard answer.</summary>
    public Func<RecordedRequest, Task<FakeResponse?>>? Override { get; set; }

    public IReadOnlyList<RecordedRequest> Requests
    {
        get { lock (_requests) return _requests.ToArray(); }
    }

    public IReadOnlyList<RecordedRequest> RequestsTo(string method, string path) =>
        Requests.Where(r => r.Method == method && r.Path == path).ToArray();

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try { await _loop; } catch { }
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = await ReadRequestAsync(stream);
                if (request is null) return;
                lock (_requests) _requests.Add(request);
                FakeResponse? response = null;
                if (Override is not null) response = await Override(request);
                response ??= Standard(request);
                var body = Encoding.UTF8.GetBytes(response.Body);
                var head = $"HTTP/1.1 {response.Status} {(response.Status == 200 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                await stream.WriteAsync(body, _stop.Token);
                await stream.FlushAsync(_stop.Token);
            }
            catch
            {
                // The client went away, or the server is stopping.
            }
        }
    }

    private async Task<RecordedRequest?> ReadRequestAsync(NetworkStream stream)
    {
        var data = new List<byte>();
        var buffer = new byte[4096];
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var n = await stream.ReadAsync(buffer, _stop.Token);
            if (n == 0) return null;
            data.AddRange(buffer.AsSpan(0, n).ToArray());
            headerEnd = Encoding.Latin1.GetString(data.ToArray()).IndexOf("\r\n\r\n", StringComparison.Ordinal);
        }
        var headText = Encoding.Latin1.GetString(data.ToArray(), 0, headerEnd);
        var lines = headText.Split("\r\n");
        var first = lines[0].Split(' ');
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        var length = headers.TryGetValue("Content-Length", out var text) ? int.Parse(text) : 0;
        var bodyStart = headerEnd + 4;
        while (data.Count < bodyStart + length)
        {
            var n = await stream.ReadAsync(buffer, _stop.Token);
            if (n == 0) break;
            data.AddRange(buffer.AsSpan(0, n).ToArray());
        }
        var body = Encoding.UTF8.GetString(data.ToArray(), bodyStart, Math.Min(length, data.Count - bodyStart));
        var target = first.Length > 1 ? first[1] : "/";
        var question = target.IndexOf('?');
        var path = question < 0 ? target : target[..question];
        var query = question < 0 ? "" : target[(question + 1)..];
        return new RecordedRequest(first[0], path, query, headers, body);
    }

    private FakeResponse Standard(RecordedRequest request)
    {
        switch (request.Method, request.Path)
        {
            case ("GET", "/api/ping"):
                return new FakeResponse(200, "{\"ok\":1,\"ui_build\":\"3f9c1e7a\"}");
            case ("GET", "/api/info"):
                return new FakeResponse(200,
                    "{\"hostname\":\"PGenerator-Plus\",\"version\":\"2.16.1\",\"temperature\":\"48.2\",\"uptime\":\"1234.56\"," +
                    "\"resolution\":\"3840x2160@60Hz\",\"interfaces\":{\"eth0\":\"192.0.2.10\"}," +
                    "\"wifi\":{\"ssid\":\"\",\"freq\":\"\",\"band\":\"\",\"signal\":\"\",\"state\":\"\"}," +
                    "\"calibration\":{\"connected\":false,\"ip\":\"\",\"software\":\"\"},\"total_ram\":\"3792\",\"gpu_mem\":\"CMA 256M\"," +
                    "\"hdmi_port\":{\"preferred\":\"HDMI-A-1\",\"correct\":true,\"wrong_port\":false,\"board\":\"pi5\",\"ports\":{\"HDMI-A-1\":\"connected\",\"HDMI-A-2\":\"disconnected\"}}}");
            case ("GET", "/api/config"):
                lock (Config)
                    return new FakeResponse(200, "{" + string.Join(",", Config.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"\"{p.Key}\":\"{p.Value}\"")) + "}");
            case ("POST", "/api/config"):
                return ApplyConfig(request);
            case ("GET", "/api/restart/status"):
                if (request.Query != "id=" + RestartId)
                    return new FakeResponse(200, "{\"status\":\"error\",\"state\":\"error\",\"message\":\"Invalid restart identifier.\"}");
                var index = Math.Min(Interlocked.Increment(ref _restartPolls) - 1, RestartStates.Count - 1);
                var state = RestartStates[index];
                return new FakeResponse(200, $"{{\"status\":\"ok\",\"state\":\"{state}\",\"message\":\"{RestartMessage}\"}}");
            case ("GET", "/api/modes"):
                return new FakeResponse(200,
                    "[{\"idx\":0,\"resolution\":\"3840x2160\",\"refresh\":\"60.00\",\"clock\":594000,\"flags\":\"phsync, pvsync\"}," +
                    "{\"idx\":5,\"resolution\":\"1920x1080\",\"refresh\":\"23.98\",\"clock\":74176,\"flags\":\"phsync, pvsync\"}]");
            case ("GET", "/api/capabilities"):
                return new FakeResponse(200,
                    "{\"dc_30bit\":true,\"dc_36bit\":true,\"dc_y444\":true,\"max_tmds\":600,\"has_ycbcr444\":true,\"has_ycbcr422\":true," +
                    "\"has_hdr_st2084\":true,\"has_hdr_hlg\":true,\"has_dv\":true,\"kms_dovi_output_metadata\":true," +
                    "\"dv_vsvdb\":{\"low_latency\":1,\"standard\":1,\"max_nits\":813,\"min_nits\":0.000784,\"interface\":\"standard + low latency\"}," +
                    "\"edid_decode_available\":true,\"edid_parsed\":true}");
            case ("POST", "/api/pattern"):
                var name = request.Json.GetProperty("name").GetString();
                return new FakeResponse(200, $"{{\"status\":\"ok\",\"pattern\":\"{name}\"}}");
            default:
                return new FakeResponse(404, "{\"status\":\"error\",\"message\":\"Not found\"}");
        }
    }

    private FakeResponse ApplyConfig(RecordedRequest request)
    {
        var changed = false;
        lock (Config)
        {
            void Set(string key, string value)
            {
                if (Config.GetValueOrDefault(key) != value) changed = true;
                Config[key] = value;
            }
            foreach (var property in request.Json.EnumerateObject())
            {
                var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString()! : property.Value.GetRawText();
                if (property.Name != "signal_mode")
                {
                    Set(property.Name, value);
                    continue;
                }
                var hdr = value != "sdr";
                Set("is_sdr", hdr ? "0" : "1");
                Set("is_hdr", hdr ? "1" : "0");
                Set("dv_status", value == "dv" ? "1" : "0");
                Set("is_std_dovi", value == "dv" ? "1" : "0");
                Set("eotf", value switch { "sdr" => "0", "hlg" => "3", _ => "2" });
                Set("colorimetry", hdr ? "9" : "2");
            }
        }
        return new FakeResponse(200, changed
            ? $"{{\"status\":\"ok\",\"restart\":true,\"restart_id\":\"{RestartId}\"}}"
            : "{\"status\":\"ok\",\"restart\":false}");
    }
}
