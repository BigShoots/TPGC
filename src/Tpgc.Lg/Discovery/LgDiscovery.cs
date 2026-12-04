using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Discovery;

/// <summary>A TV found on the network.</summary>
/// <param name="Address">The IPv4 address.</param>
/// <param name="Source">How it was found: "ssdp" or "mdns".</param>
/// <param name="Name">A display name.</param>
public sealed record LgDiscoveredDevice(string Address, string Source, string Name);

/// <summary>What a direct probe of an address found.</summary>
public sealed record LgProbeResult
{
    /// <summary>The address that was probed.</summary>
    public string Host { get; init; } = string.Empty;

    /// <summary>True when a websocket answered and the device looks like an LG webOS TV.</summary>
    public bool IsLgTv { get; init; }

    /// <summary>The friendly name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The retail model name.</summary>
    public string ModelName { get; init; } = string.Empty;

    /// <summary>The firmware version.</summary>
    public string SoftwareVersion { get; init; } = string.Empty;

    /// <summary>"wss" or "ws".</summary>
    public string Transport { get; init; } = string.Empty;

    /// <summary>The port that answered.</summary>
    public int Port { get; init; }

    /// <summary>The TV's hello payload.</summary>
    public JsonObject HelloInfo { get; init; } = new();

    /// <summary>The TV's system information (often empty before pairing).</summary>
    public JsonObject SystemInfo { get; init; } = new();

    /// <summary>The TV's software information (often empty before pairing).</summary>
    public JsonObject SoftwareInfo { get; init; } = new();

    /// <summary>The TV's generation.</summary>
    public LgGeneration Generation { get; init; } = new();

    /// <summary>Why the probe failed, or empty.</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>Settings for network discovery. The defaults are the standard multicast groups.</summary>
public sealed class LgDiscoveryOptions
{
    /// <summary>Where SSDP searches are sent.</summary>
    public IPEndPoint SsdpEndpoint { get; set; } = new(IPAddress.Parse("239.255.255.250"), 1900);

    /// <summary>How long to listen for SSDP replies.</summary>
    public TimeSpan SsdpListenTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Where multicast DNS queries are sent.</summary>
    public IPEndPoint MdnsEndpoint { get; set; } = new(IPAddress.Parse("224.0.0.251"), 5353);

    /// <summary>How long to wait for a multicast DNS answer.</summary>
    public TimeSpan MdnsTimeout { get; set; } = TimeSpan.FromSeconds(1.2);

    /// <summary>The local address to send from, or null to let the system choose.</summary>
    public IPAddress? LocalAddress { get; set; }
}

/// <summary>
/// Finds LG webOS TVs: an SSDP search, a multicast DNS lookup of the names
/// the TVs announce, and a direct probe of a known address.
/// </summary>
public static partial class LgDiscovery
{
    /// <summary>The SSDP search targets, in the order they are sent.</summary>
    public static IReadOnlyList<string> SsdpSearchTargets { get; } =
    [
        "urn:lge-com:service:webos-second-screen:1",
        "urn:lge-com:device:webos:1",
        "ssdp:all",
    ];

    /// <summary>The multicast DNS host names the TVs announce.</summary>
    public static IReadOnlyList<string> MdnsHostNames { get; } = ["lgwebostv.local", "LGwebOSTV.local"];

    [GeneratedRegex(@"(lge|webos|lg electronics|second-screen)")]
    private static partial Regex LgMarker();

    [GeneratedRegex(@"^LOCATION:\s*https?://(\d+\.\d+\.\d+\.\d+)(?::\d+)?/", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Location();

    [GeneratedRegex(@"(?:oled|lg|dtv|webos)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LgModel();

    /// <summary>Builds the SSDP search message for one search target.</summary>
    public static string SsdpSearchMessage(string searchTarget)
        => $"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {searchTarget}\r\n\r\n";

    /// <summary>
    /// Reads one SSDP reply. Returns the device when the reply comes from an
    /// LG webOS TV, taking the address from its LOCATION header or, failing
    /// that, from the sender. Returns null for anything else.
    /// </summary>
    public static LgDiscoveredDevice? ParseSsdpResponse(string response, IPAddress? sender)
    {
        if (string.IsNullOrEmpty(response) || !LgMarker().IsMatch(response.ToLowerInvariant()))
        {
            return null;
        }

        var match = Location().Match(response);
        var address = match.Success ? match.Groups[1].Value : sender is { AddressFamily: AddressFamily.InterNetwork } ? sender.ToString() : string.Empty;
        return IsValidIpv4(address) ? new LgDiscoveredDevice(address, "ssdp", "LG WebOS TV") : null;
    }

    /// <summary>
    /// Sends an SSDP search for each search target and collects the LG TVs
    /// that answer within the listening time. Each address is reported once.
    /// </summary>
    public static async Task<IReadOnlyList<LgDiscoveredDevice>> SearchSsdpAsync(LgDiscoveryOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new LgDiscoveryOptions();
        var devices = new List<LgDiscoveredDevice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var socket = new UdpClient(new IPEndPoint(options.LocalAddress ?? IPAddress.Any, 0));
        try
        {
            foreach (var target in SsdpSearchTargets)
            {
                var bytes = Encoding.ASCII.GetBytes(SsdpSearchMessage(target));
                await socket.SendAsync(bytes, options.SsdpEndpoint, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SocketException)
        {
            return devices;
        }

        using var listen = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        listen.CancelAfter(options.SsdpListenTime);
        while (true)
        {
            UdpReceiveResult received;
            try
            {
                received = await socket.ReceiveAsync(listen.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                break;
            }
            catch (SocketException)
            {
                continue;
            }

            var device = ParseSsdpResponse(Encoding.UTF8.GetString(received.Buffer), received.RemoteEndPoint.Address);
            if (device is not null && seen.Add(device.Address))
            {
                devices.Add(device);
            }
        }

        return devices;
    }

    /// <summary>
    /// Encodes a host name as DNS labels. Returns an empty array when the
    /// name is empty or a label is empty or longer than 63 bytes.
    /// </summary>
    public static byte[] EncodeMdnsName(string? name)
    {
        var lower = (name ?? string.Empty).ToLowerInvariant();
        if (lower.Length == 0)
        {
            return [];
        }

        using var buffer = new MemoryStream();
        foreach (var label in lower.Split('.'))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                return [];
            }

            buffer.WriteByte((byte)bytes.Length);
            buffer.Write(bytes);
        }

        buffer.WriteByte(0);
        return buffer.ToArray();
    }

    /// <summary>Builds the multicast DNS query for a host's IPv4 address, asking for a unicast reply.</summary>
    public static byte[] BuildMdnsQuery(string host)
    {
        var name = EncodeMdnsName(host);
        if (name.Length == 0)
        {
            return [];
        }

        var packet = new byte[12 + name.Length + 4];
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(4), 1);
        name.CopyTo(packet, 12);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(12 + name.Length), 1);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(14 + name.Length), 0x8001);
        return packet;
    }

    /// <summary>
    /// Finds the IPv4 address for a host name in a multicast DNS response.
    /// Returns an empty string when the packet is not a response or holds no
    /// matching address record.
    /// </summary>
    public static string ParseMdnsIpv4(ReadOnlySpan<byte> packet, string? wantedName)
    {
        if (packet.Length < 12 || string.IsNullOrEmpty(wantedName))
        {
            return string.Empty;
        }

        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if ((flags & 0x8000) == 0)
        {
            return string.Empty;
        }

        int questions = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
        var records = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) + BinaryPrimitives.ReadUInt16BigEndian(packet[8..]) + BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
        var offset = 12;
        for (var i = 0; i < questions; i++)
        {
            var (_, next) = ReadMdnsName(packet, offset, 0);
            if (next <= offset || next + 4 > packet.Length)
            {
                return string.Empty;
            }

            offset = next + 4;
        }

        for (var i = 0; i < records; i++)
        {
            var (name, next) = ReadMdnsName(packet, offset, 0);
            if (next <= offset || next + 10 > packet.Length)
            {
                return string.Empty;
            }

            offset = next;
            var type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            var recordClass = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 8)..]);
            offset += 10;
            if (offset + length > packet.Length)
            {
                return string.Empty;
            }

            if (string.Equals(name, wantedName.ToLowerInvariant(), StringComparison.Ordinal) && type == 1 && (recordClass & 0x7FFF) == 1 && length == 4)
            {
                return $"{packet[offset]}.{packet[offset + 1]}.{packet[offset + 2]}.{packet[offset + 3]}";
            }

            offset += length;
        }

        return string.Empty;
    }

    /// <summary>Asks the local network for a host's IPv4 address by multicast DNS. Returns an empty string when nothing answers.</summary>
    public static async Task<string> LookupMdnsHostAsync(string host, LgDiscoveryOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new LgDiscoveryOptions();
        var query = BuildMdnsQuery(host);
        if (query.Length == 0)
        {
            return string.Empty;
        }

        using var socket = new UdpClient(new IPEndPoint(options.LocalAddress ?? IPAddress.Any, 0));
        try
        {
            await socket.SendAsync(query, options.MdnsEndpoint, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return string.Empty;
        }

        using var listen = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        listen.CancelAfter(options.MdnsTimeout);
        while (true)
        {
            try
            {
                var received = await socket.ReceiveAsync(listen.Token).ConfigureAwait(false);
                var address = ParseMdnsIpv4(received.Buffer, host);
                if (IsValidIpv4(address))
                {
                    return address;
                }
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return string.Empty;
            }
            catch (SocketException)
            {
                // A rejected datagram is not an answer; keep listening.
            }
        }
    }

    /// <summary>
    /// Runs the SSDP search and the multicast DNS lookups together and
    /// returns every distinct TV address found.
    /// </summary>
    public static async Task<IReadOnlyList<LgDiscoveredDevice>> DiscoverAsync(LgDiscoveryOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new LgDiscoveryOptions();
        var ssdp = SearchSsdpAsync(options, cancellationToken);
        var mdns = MdnsHostNames.Select(h => LookupMdnsHostAsync(h, options, cancellationToken)).ToArray();
        var devices = new List<LgDiscoveredDevice>(await ssdp.ConfigureAwait(false));
        foreach (var address in await Task.WhenAll(mdns).ConfigureAwait(false))
        {
            if (address.Length != 0 && devices.All(d => d.Address != address))
            {
                devices.Add(new LgDiscoveredDevice(address, "mdns", "LG WebOS TV"));
            }
        }

        return devices;
    }

    /// <summary>
    /// Connects to an address without pairing and asks what it is. A webOS
    /// TV answers the hello even to an unpaired client; system and software
    /// information are included when the TV gives them.
    /// </summary>
    /// <param name="host">Host name or address to probe.</param>
    /// <param name="connection">Websocket settings, or null for the defaults.</param>
    /// <param name="connectTimeout">The base timeout; five seconds when null.</param>
    /// <param name="cancellationToken">Cancels the probe.</param>
    public static async Task<LgProbeResult> ProbeAsync(string host, LgConnectionOptions? connection = null, TimeSpan? connectTimeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        var timeout = connectTimeout ?? TimeSpan.FromSeconds(5);
        var wait = timeout + TimeSpan.FromSeconds(1);
        await using var socket = await LgConnection.TryConnectAsync(host, connection, timeout, cancellationToken).ConfigureAwait(false);
        if (socket is null)
        {
            return new LgProbeResult { Host = host, Message = $"No LG WebOS socket answered at {host}" };
        }

        JsonObject hello;
        try
        {
            hello = await LgSession.HelloAsync(socket, wait, cancellationToken).ConfigureAwait(false);
        }
        catch (LgException ex)
        {
            return new LgProbeResult { Host = host, Message = ex.Message.Replace("hello response from TV", "WebOS hello response", StringComparison.Ordinal) };
        }

        var system = await InfoAsync(socket, "probe_sys_info", "ssap://system/getSystemInfo", wait, cancellationToken).ConfigureAwait(false);
        var software = await InfoAsync(socket, "probe_sw_info", "ssap://com.webos.service.update/getCurrentSWInformation", wait, cancellationToken).ConfigureAwait(false);
        var model = LgIdentity.ModelName(system, software, hello);
        var deviceType = LgJson.TextIfSet(hello, "deviceType").ToLowerInvariant();
        var deviceOs = LgJson.TextIfSet(hello, "deviceOS").ToLowerInvariant();
        var isTv = (deviceType == "tv" || LgModel().IsMatch(model))
            && (deviceOs.Contains("webos", StringComparison.Ordinal) || LgJson.TextIfSet(software, "product_name").Contains("webos", StringComparison.OrdinalIgnoreCase));
        return new LgProbeResult
        {
            Host = host,
            IsLgTv = isTv,
            Name = LgIdentity.Name(system, software, hello),
            ModelName = model,
            SoftwareVersion = LgIdentity.SoftwareVersion(software),
            Transport = socket.Scheme,
            Port = socket.Port,
            HelloInfo = hello,
            SystemInfo = system,
            SoftwareInfo = software,
            Generation = LgGeneration.FromInfo(system, software, hello),
        };
    }

    /// <summary>True when the text is a dotted IPv4 address with each part between 0 and 255.</summary>
    public static bool IsValidIpv4(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return false;
        }

        var parts = address.Split('.');
        return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p, System.Globalization.CultureInfo.InvariantCulture) <= 255);
    }

    private static async Task<JsonObject> InfoAsync(LgConnection socket, string id, string uri, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var response = await socket.RequestAsync(id, uri, null, timeout, cancellationToken).ConfigureAwait(false);
        return response is not null && response.Payload is not null && response.Type != "error" && !response.IsClose ? LgJson.CloneObject(response.Payload) : new JsonObject();
    }

    private static (string Name, int Next) ReadMdnsName(ReadOnlySpan<byte> packet, int offset, int depth)
    {
        if (offset < 0 || offset >= packet.Length || depth > 10)
        {
            return (string.Empty, offset);
        }

        var name = new StringBuilder();
        var position = offset;
        var next = offset;
        while (position < packet.Length)
        {
            int length = packet[position++];
            if (length == 0)
            {
                next = position;
                break;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (position >= packet.Length)
                {
                    return (string.Empty, offset);
                }

                var pointer = ((length & 0x3F) << 8) | packet[position++];
                var (suffix, _) = ReadMdnsName(packet, pointer, depth + 1);
                if (name.Length != 0 && suffix.Length != 0)
                {
                    name.Append('.');
                }

                name.Append(suffix);
                next = position;
                break;
            }

            if (position + length > packet.Length)
            {
                return (string.Empty, offset);
            }

            if (name.Length != 0)
            {
                name.Append('.');
            }

            name.Append(Encoding.UTF8.GetString(packet.Slice(position, length)));
            position += length;
            next = position;
        }

        return (name.ToString().ToLowerInvariant(), next);
    }
}
