using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Tpgc.Generators.PGenerator;

/// <summary>
/// Finds PGenerator devices on the local network. A device listens on UDP port 1977 and
/// answers the text "Who is a PGenerator" with "I am a PGenerator" followed by its name.
/// Devices also answer to the name <c>pgenerator.local</c>, which can be used as a host
/// name directly without discovery.
/// </summary>
public static class PGeneratorDiscovery
{
    /// <summary>UDP port the devices listen on.</summary>
    public const int Port = 1977;

    /// <summary>The question sent to the network.</summary>
    public const string Question = "Who is a PGenerator";

    /// <summary>The start of a device's answer; the device name follows it.</summary>
    public const string AnswerPrefix = "I am a PGenerator";

    /// <summary>The name devices answer to through multicast DNS.</summary>
    public const string MdnsHostName = "pgenerator.local";

    /// <summary>
    /// Broadcasts the question on every active network interface and collects the answers
    /// that arrive within <paramref name="timeout"/> (two seconds when not given).
    /// </summary>
    public static Task<IReadOnlyList<PGeneratorDevice>> DiscoverAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        DiscoverAsync(BroadcastTargets(), timeout ?? TimeSpan.FromSeconds(2), cancellationToken);

    /// <summary>
    /// Sends the question to the given addresses and collects the answers that arrive
    /// within <paramref name="timeout"/>. Each device is returned once.
    /// </summary>
    public static async Task<IReadOnlyList<PGeneratorDevice>> DiscoverAsync(
        IEnumerable<IPEndPoint> targets, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        cancellationToken.ThrowIfCancellationRequested();
        var found = new List<PGeneratorDevice>();
        using var socket = new UdpClient(AddressFamily.InterNetwork);
        socket.EnableBroadcast = true;
        socket.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        var question = Encoding.ASCII.GetBytes(Question);
        var sent = 0;
        foreach (var target in targets)
        {
            try
            {
                await socket.SendAsync(question, target, cancellationToken).ConfigureAwait(false);
                sent++;
            }
            catch (SocketException)
            {
                // An interface that cannot broadcast does not stop the others.
            }
        }
        if (sent == 0) return found;

        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(timeout);
        while (true)
        {
            UdpReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(window.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException)
            {
                // A target that is not listening can surface here as a reset; ignore it.
                if (window.IsCancellationRequested) break;
                continue;
            }

            var name = ParseAnswer(result.Buffer);
            if (name is null) continue;
            var address = result.RemoteEndPoint.Address;
            if (found.All(d => !d.Address.Equals(address)))
                found.Add(new PGeneratorDevice(name.Length > 0 ? name : "PGenerator", address));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return found;
    }

    /// <summary>
    /// Reads the device name out of a discovery answer. Returns null when the datagram is
    /// not an answer from a PGenerator.
    /// </summary>
    public static string? ParseAnswer(ReadOnlySpan<byte> datagram)
    {
        var text = Encoding.ASCII.GetString(datagram).TrimEnd('\0', '\r', '\n', ' ');
        if (!text.StartsWith(AnswerPrefix, StringComparison.Ordinal)) return null;
        return text[AnswerPrefix.Length..].Trim();
    }

    /// <summary>The broadcast addresses the question is sent to by default.</summary>
    public static IReadOnlyList<IPEndPoint> BroadcastTargets()
    {
        var targets = new List<IPEndPoint> { new(IPAddress.Broadcast, Port) };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var address = unicast.Address.GetAddressBytes();
                    var mask = unicast.IPv4Mask?.GetAddressBytes();
                    if (mask is null || mask.Length != 4 || mask.All(b => b == 0)) continue;
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++) broadcast[i] = (byte)(address[i] | ~mask[i]);
                    var endpoint = new IPEndPoint(new IPAddress(broadcast), Port);
                    if (!targets.Contains(endpoint)) targets.Add(endpoint);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // The general broadcast address is still tried.
        }
        return targets;
    }
}
