using System.Net.Sockets;
using System.Text.Json.Nodes;
using Tpgc.Core.Patterns;

namespace Tpgc.PatchGenerator;

/// <summary>A TPGC Companion TPGC has paired with: the token it gave, and what it calls itself.</summary>
public sealed record PairedCompanion(string Token, string Computer, string Platform, string Address);

/// <summary>
/// The TPGC Companion on another computer: TPGC connects to the address the user typed, pairs with
/// the code the companion shows (once), asks it to start the patch window on its display, and then
/// answers the window's requests that the companion passes back over the same connection, exactly
/// as it answers the window on this computer.
/// </summary>
public sealed partial class BuiltInPatchGenerator
{
    private CompanionWire? _link;
    private Task? _linkLoop;
    private string _remoteComputer = "";
    private string _remotePlatform = "";

    /// <summary>Raised when the companion pairs with TPGC: save the token to connect without a code next time.</summary>
    public event Action<PairedCompanion>? Paired;

    /// <summary>Raised when a connected companion's connection drops.</summary>
    public event Action<string>? ConnectionLost;

    /// <summary>The companion's address as typed (empty for the generator on this computer).</summary>
    public string RemoteAddress => _options.CompanionAddress ?? "";

    /// <summary>The name of the computer the companion runs on.</summary>
    public string RemoteComputer { get { lock (_gate) return _remoteComputer; } }

    /// <summary>The companion computer's platform: windows, macos or linux.</summary>
    public string RemotePlatform { get { lock (_gate) return _remotePlatform; } }

    private bool Authorized(string token) => FixedEquals(token, _token);

    /// <summary>Splits "host" or "host:port" (and "[v6]:port"); the port defaults to the companion's.</summary>
    public static (string Host, int Port) ParseCompanionAddress(string address)
    {
        var text = address.Trim();
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) text = text[7..];
        text = text.TrimEnd('/');
        if (text.Length == 0) throw new PatternGeneratorException("Enter the address the TPGC Companion shows, for example 192.168.1.20.");
        string host = text;
        var port = CompanionHost.DefaultPort;
        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close < 0) throw new PatternGeneratorException($"\"{address}\" is not a valid address.");
            host = text[1..close];
            if (close + 1 < text.Length && (text[close + 1] != ':' || !TryPort(text[(close + 2)..], out port)))
                throw new PatternGeneratorException($"\"{address}\" does not end with a valid port.");
        }
        else if (text.Count(c => c == ':') == 1)
        {
            var colon = text.IndexOf(':');
            host = text[..colon];
            if (!TryPort(text[(colon + 1)..], out port)) throw new PatternGeneratorException($"\"{address}\" does not end with a valid port.");
        }
        if (host.Length == 0 || host.Any(char.IsWhiteSpace)) throw new PatternGeneratorException($"\"{address}\" is not a valid address.");
        return (host, port);

        static bool TryPort(string value, out int port) =>
            int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
    }

    /// <summary>Connects to the companion, pairs if needed and has it start the patch window.</summary>
    private async Task ConnectCompanionAsync(CancellationToken cancellationToken)
    {
        var address = _options.CompanionAddress!;
        var (host, port) = ParseCompanionAddress(address);
        var client = new TcpClient();
        try
        {
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(host, port, connectTimeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SocketException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            client.Dispose();
            throw new PatternGeneratorException(
                $"TPGC could not reach the TPGC Companion at {host}:{port}. Check that TPGC Companion is open on that computer, " +
                "that the address and port match what it shows, and that its firewall lets TPGC in.", error);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        var wire = new CompanionWire(client);
        try
        {
            var hello = CompanionWire.Message("hello");
            hello["protocol"] = CompanionWire.Protocol;
            hello["client"] = _options.ClientName;
            hello["token"] = _options.CompanionToken ?? "";
            await wire.SendAsync(hello, cancellationToken).ConfigureAwait(false);

            var welcome = await ReceiveAsync(wire, cancellationToken).ConfigureAwait(false);
            if (CompanionWire.Type(welcome) == "pair")
            {
                var computer = CompanionWire.Text(welcome, "computer");
                var prompt = $"Type the six-digit code that TPGC Companion on {(computer.Length > 0 ? computer : host)} shows.";
                var token = "";
                while (token.Length == 0)
                {
                    var code = _options.AskPairingCode is { } ask ? await ask(prompt, cancellationToken).ConfigureAwait(false) : null;
                    if (code is null) throw new OperationCanceledException(cancellationToken);
                    var answer = CompanionWire.Message("pair-code");
                    answer["code"] = code.Trim();
                    await wire.SendAsync(answer, cancellationToken).ConfigureAwait(false);
                    var result = await ReceiveAsync(wire, cancellationToken).ConfigureAwait(false);
                    switch (CompanionWire.Type(result))
                    {
                        case "paired":
                            token = CompanionWire.Text(result, "token");
                            break;
                        case "pair-retry":
                            prompt = CompanionWire.Text(result, "message");
                            break;
                        default:
                            throw new PatternGeneratorException(CompanionWire.Text(result, "message") is { Length: > 0 } why ? why : "The TPGC Companion did not pair.");
                    }
                }
                welcome = await ReceiveAsync(wire, cancellationToken).ConfigureAwait(false);
                if (CompanionWire.Type(welcome) != "welcome") throw Unexpected(welcome);
                Paired?.Invoke(new PairedCompanion(token, CompanionWire.Text(welcome, "computer"), CompanionWire.Text(welcome, "platform"), address));
            }
            else if (CompanionWire.Type(welcome) != "welcome")
            {
                throw Unexpected(welcome);
            }
            lock (_gate)
            {
                _remoteComputer = CompanionWire.Text(welcome, "computer");
                _remotePlatform = CompanionWire.Text(welcome, "platform");
            }

            var start = CompanionWire.Message("start");
            start["token"] = _token;
            start["fullscreen"] = IsFullscreen;
            await wire.SendAsync(start, cancellationToken).ConfigureAwait(false);
            var started = await ReceiveAsync(wire, cancellationToken).ConfigureAwait(false);
            if (CompanionWire.Type(started) != "started") throw Unexpected(started);
        }
        catch
        {
            await wire.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _link = wire;
        _linkLoop = Task.Run(() => ServeLinkAsync(wire));
    }

    private static async Task<JsonObject> ReceiveAsync(CompanionWire wire, CancellationToken cancellationToken) =>
        await wire.ReceiveAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new PatternGeneratorException("The TPGC Companion closed the connection.");

    private static PatternGeneratorException Unexpected(JsonObject message) =>
        new(CompanionWire.Type(message) == "error" && CompanionWire.Text(message, "message") is { Length: > 0 } why
            ? why
            : "The TPGC Companion answered in a way this TPGC does not understand. Update both to the same version.");

    /// <summary>Answers the patch window's requests that the companion passes on, until the connection ends.</summary>
    private async Task ServeLinkAsync(CompanionWire wire)
    {
        try
        {
            while (await wire.ReceiveAsync().ConfigureAwait(false) is { } message)
            {
                if (CompanionWire.Type(message) != "request") continue;
                _ = Task.Run(async () =>
                {
                    var request = new LoopbackRequest(
                        CompanionWire.Text(message, "method"), CompanionWire.Text(message, "path"),
                        CompanionWire.Text(message, "query"), CompanionWire.Text(message, "body"), RemoteAddress);
                    LoopbackReply answer;
                    try
                    {
                        answer = await HandleAsync(request, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        answer = (500, "{\"status\":\"error\"}");
                    }
                    var reply = CompanionWire.Message("reply");
                    reply["id"] = message["id"]?.DeepClone();
                    reply["status"] = answer.Status;
                    reply["content_type"] = answer.ContentType;
                    reply["body"] = Convert.ToBase64String(answer.Body);
                    try { await wire.SendAsync(reply).ConfigureAwait(false); } catch (Exception) { }
                });
            }
        }
        catch (Exception) { }
        if (ReferenceEquals(_link, wire) && IsConnected)
        {
            var computer = RemoteComputer;
            _linkLoop = null; // this loop; closing must not wait for itself
            await DisconnectAsync().ConfigureAwait(false);
            ConnectionLost?.Invoke($"The connection to TPGC Companion on {(computer.Length > 0 ? computer : RemoteAddress)} was lost.");
        }
    }

    private async Task CloseCompanionAsync()
    {
        var wire = _link;
        _link = null;
        if (wire is null) return;
        try { await wire.SendAsync(CompanionWire.Message("stop")).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { }
        await wire.DisposeAsync().ConfigureAwait(false);
        var loop = _linkLoop;
        _linkLoop = null;
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception) { }
        }
    }

    /// <summary>This computer's network addresses another computer can reach.</summary>
    public static IReadOnlyList<string> LocalNetworkAddresses() => CompanionWire.LocalNetworkAddresses();
}
