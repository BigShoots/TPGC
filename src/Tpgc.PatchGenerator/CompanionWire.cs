using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Tpgc.PatchGenerator;

/// <summary>
/// One connection between TPGC and a TPGC Companion: messages are a 4-byte big-endian length
/// followed by that many bytes of UTF-8 JSON, each with a "type". TPGC opens the connection to the
/// address the user typed; the companion pairs it with a code it shows, starts the patch window
/// on its own display and passes the window's requests to TPGC, which answers them as it answers
/// the patch window on this computer.
/// </summary>
internal sealed class CompanionWire : IAsyncDisposable
{
    /// <summary>The protocol name both ends send in their first message.</summary>
    public const string Protocol = "tpgc-companion-1";

    /// <summary>The largest message accepted (a profile download is sent as base64).</summary>
    public const int MaxMessage = 16 * 1024 * 1024;

    private readonly TcpClient _client;
    private readonly Stream _stream;
    private readonly SemaphoreSlim _sending = new(1, 1);

    public CompanionWire(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
    }

    /// <summary>The address of the other end, as text.</summary>
    public string RemoteAddress => _client.Client.RemoteEndPoint is IPEndPoint remote
        ? (remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address).ToString()
        : "";

    public async Task SendAsync(JsonObject message, CancellationToken cancellationToken = default)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var head = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(head, body.Length);
        await _sending.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>The next message, or null when the other end closed the connection.</summary>
    public async Task<JsonObject?> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        var head = new byte[4];
        try
        {
            await _stream.ReadExactlyAsync(head, cancellationToken).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32BigEndian(head);
            if (length <= 0 || length > MaxMessage) throw new InvalidDataException("The companion connection sent a message of an impossible size.");
            var body = new byte[length];
            await _stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
            return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("The companion connection sent a message that is not a JSON object.");
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        catch (IOException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public static JsonObject Message(string type) => new() { ["type"] = type };

    public static string Type(JsonObject message) => (string?)message["type"] ?? "";

    public static string Text(JsonObject message, string key) =>
        message[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    public ValueTask DisposeAsync()
    {
        try { _client.Close(); } catch (Exception) { }
        _client.Dispose();
        _sending.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// This computer's IPv4 addresses that another computer on the network can reach, adapters
    /// with a gateway first. Loopback, link-local and virtual adapters are left out.
    /// </summary>
    public static IReadOnlyList<string> LocalNetworkAddresses()
    {
        var found = new List<(bool Gateway, string Address)>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up
                    || adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var name = (adapter.Name + " " + adapter.Description).ToLowerInvariant();
                if (name.Contains("virtual") || name.Contains("vethernet") || name.Contains("hyper-v")
                    || name.Contains("vmware") || name.Contains("virtualbox") || name.Contains("wsl")) continue;
                var properties = adapter.GetIPProperties();
                var gateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                foreach (var unicast in properties.UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                    var bytes = address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254) continue;
                    found.Add((gateway, address.ToString()));
                }
            }
        }
        catch (NetworkInformationException) { }
        return found.OrderByDescending(f => f.Gateway).Select(f => f.Address).Distinct().ToList();
    }
}
