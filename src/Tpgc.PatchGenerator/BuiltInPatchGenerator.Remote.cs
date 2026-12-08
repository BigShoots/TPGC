using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tpgc.PatchGenerator;

/// <summary>Why a Patch Companion on another computer is waiting for the operator.</summary>
public enum CompanionApprovalKind
{
    /// <summary>A companion with no token asked to pair and shows <see cref="CompanionApproval.Code"/>.</summary>
    Pairing,

    /// <summary>
    /// A companion presented a token TPGC did not issue, usually one it was given when it was
    /// paired with a PGenerator. Approving it accepts that token.
    /// </summary>
    UnknownToken,
}

/// <summary>A Patch Companion waiting for the operator to let it in.</summary>
public sealed record CompanionApproval(
    string Id, CompanionApprovalKind Kind, string Computer, string Platform, string Version, string Address, string Code);

/// <summary>A Patch Companion the operator let in. Keep the token so it connects without asking next time.</summary>
public sealed record PairedCompanion(string Token, string Computer, string Platform);

public sealed partial class BuiltInPatchGenerator
{
    /// <summary>How long a pairing request stays open (the companion counts the same time down).</summary>
    public static readonly TimeSpan PairingLifetime = TimeSpan.FromSeconds(180);

    /// <summary>At most this many requests wait for the operator at once.</summary>
    private const int MaxWaiting = 4;

    private readonly HashSet<string> _paired = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PairingRequest> _pairings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UnknownToken> _unknownTokens = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refusedTokens = new(StringComparer.Ordinal);

    /// <summary>Raised (on a worker thread) when a companion starts or stops waiting for the operator.</summary>
    public event Action? ApprovalsChanged;

    /// <summary>Raised (on a worker thread) when the operator lets a companion in.</summary>
    public event Action<PairedCompanion>? Paired;

    /// <summary>The address of the companion that polled last, when it is on another computer.</summary>
    public string RemoteAddress
    {
        get { lock (_gate) return _remoteAddress; }
    }

    private string _remoteAddress = "";

    /// <summary>Companions waiting for the operator, oldest first.</summary>
    public IReadOnlyList<CompanionApproval> PendingApprovals
    {
        get
        {
            lock (_gate)
            {
                PruneExpired(DateTimeOffset.UtcNow);
                return _pairings.Values.Where(p => p.State == PairingState.Pending)
                    .Select(p => (p.Created, Approval: new CompanionApproval(p.Id, CompanionApprovalKind.Pairing, p.Computer, p.Platform, p.Version, p.Address, p.Code)))
                    .Concat(_unknownTokens.Values.Select(u => (u.Created, Approval: new CompanionApproval(u.Id, CompanionApprovalKind.UnknownToken, u.Computer, u.Platform, u.Version, u.Address, ""))))
                    .OrderBy(x => x.Created).Select(x => x.Approval).ToList();
            }
        }
    }

    /// <summary>Lets the waiting companion in. Returns false when the request has gone.</summary>
    public bool Approve(string id)
    {
        PairedCompanion? paired = null;
        lock (_gate)
        {
            PruneExpired(DateTimeOffset.UtcNow);
            if (_pairings.TryGetValue(id, out var pairing) && pairing.State == PairingState.Pending)
            {
                pairing.Token = NewToken();
                pairing.State = PairingState.Approved;
                _paired.Add(pairing.Token);
                paired = new PairedCompanion(pairing.Token, pairing.Computer, pairing.Platform);
            }
            else if (_unknownTokens.Values.FirstOrDefault(u => u.Id == id) is { } unknown)
            {
                _unknownTokens.Remove(unknown.Token);
                _paired.Add(unknown.Token);
                paired = new PairedCompanion(unknown.Token, unknown.Computer, unknown.Platform);
            }
        }
        if (paired is null) return false;
        Paired?.Invoke(paired);
        ApprovalsChanged?.Invoke();
        return true;
    }

    /// <summary>Turns the waiting companion away. Returns false when the request has gone.</summary>
    public bool Deny(string id)
    {
        var denied = false;
        lock (_gate)
        {
            if (_pairings.TryGetValue(id, out var pairing) && pairing.State == PairingState.Pending)
            {
                pairing.State = PairingState.Denied;
                denied = true;
            }
            else if (_unknownTokens.Values.FirstOrDefault(u => u.Id == id) is { } unknown)
            {
                _unknownTokens.Remove(unknown.Token);
                _refusedTokens.Add(unknown.Token);
                denied = true;
            }
        }
        if (denied) ApprovalsChanged?.Invoke();
        return denied;
    }

    private bool Authorized(string token)
    {
        if (!IsRemote) return FixedEquals(token, _token);
        if (!IsValidToken(token)) return false;
        lock (_gate) return _paired.Contains(token);
    }

    private static bool IsValidToken(string token) =>
        token.Length == 64 && token.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private void NoteUnknownToken(string token, Dictionary<string, string> values, string address)
    {
        if (!IsValidToken(token)) return;
        var added = false;
        lock (_gate)
        {
            if (_refusedTokens.Contains(token)) return;
            if (_unknownTokens.TryGetValue(token, out var known))
            {
                known.Address = address;
                known.LastPoll = DateTimeOffset.UtcNow;
                return;
            }
            if (WaitingCount() >= MaxWaiting) return;
            _unknownTokens[token] = new UnknownToken
            {
                Id = NewToken()[..32],
                Token = token,
                Computer = Clean(values.GetValueOrDefault("client")),
                Platform = Clean(values.GetValueOrDefault("platform")),
                Version = Clean(values.GetValueOrDefault("version")),
                Address = address,
                Created = DateTimeOffset.UtcNow,
            };
            added = true;
        }
        if (added) ApprovalsChanged?.Invoke();
    }

    private LoopbackReply PairRequest(string body, string address)
    {
        string client = "", platform = "", version = "";
        try
        {
            using var document = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
            var root = document.RootElement;
            string Text(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? "" : "";
            (client, platform, version) = (Text("client"), Text("platform"), Text("version"));
        }
        catch (JsonException)
        {
            return (400, "{\"status\":\"error\",\"message\":\"The pairing request was not readable.\"}");
        }

        PairingRequest pairing;
        lock (_gate)
        {
            PruneExpired(DateTimeOffset.UtcNow);
            if (WaitingCount() >= MaxWaiting)
                return (429, "{\"status\":\"error\",\"message\":\"Too many computers are waiting to pair. Approve or deny them in TPGC first.\"}");
            pairing = new PairingRequest
            {
                Id = NewToken()[..32],
                Code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture),
                Computer = Clean(client),
                Platform = Clean(platform),
                Version = Clean(version),
                Address = address,
                Created = DateTimeOffset.UtcNow,
                Expires = DateTimeOffset.UtcNow + PairingLifetime,
            };
            _pairings[pairing.Id] = pairing;
        }
        ApprovalsChanged?.Invoke();
        return (200, string.Create(CultureInfo.InvariantCulture,
            $"{{\"status\":\"ok\",\"request\":\"{pairing.Id}\",\"code\":\"{pairing.Code}\",\"expires_in\":{(int)PairingLifetime.TotalSeconds}}}"));
    }

    private string PairStatus(string query)
    {
        var id = ParseQuery(query).GetValueOrDefault("request") ?? "";
        string reply;
        var changed = false;
        lock (_gate)
        {
            changed = PruneExpired(DateTimeOffset.UtcNow);
            if (!_pairings.TryGetValue(id, out var pairing)) reply = "{\"status\":\"expired\"}";
            else
            {
                switch (pairing.State)
                {
                    case PairingState.Approved:
                        // One-shot, as on PGenerator: the companion keeps the token from this reply.
                        _pairings.Remove(id);
                        reply = $"{{\"status\":\"approved\",\"token\":\"{pairing.Token}\"}}";
                        break;
                    case PairingState.Denied:
                        _pairings.Remove(id);
                        reply = "{\"status\":\"denied\"}";
                        break;
                    default:
                        reply = "{\"status\":\"pending\"}";
                        break;
                }
            }
        }
        if (changed) ApprovalsChanged?.Invoke();
        return reply;
    }

    private int WaitingCount() => _pairings.Values.Count(p => p.State == PairingState.Pending) + _unknownTokens.Count;

    /// <summary>Drops requests past their time. Call with <see cref="_gate"/> held. True when a waiting one went.</summary>
    private bool PruneExpired(DateTimeOffset now)
    {
        var expired = _pairings.Values.Where(p => p.Expires < now).ToList();
        foreach (var pairing in expired) _pairings.Remove(pairing.Id);
        var gone = _unknownTokens.Values.Where(u => now - u.Created > PairingLifetime && now - u.LastPoll > TimeSpan.FromSeconds(10)).ToList();
        foreach (var unknown in gone) _unknownTokens.Remove(unknown.Token);
        return expired.Any(p => p.State == PairingState.Pending) || gone.Count > 0;
    }

    /// <summary>Names a companion sends, kept short and printable.</summary>
    private static string Clean(string? text)
    {
        var kept = new string((text ?? "").Where(c => !char.IsControl(c)).Take(64).ToArray()).Trim();
        return kept;
    }

    /// <summary>
    /// The IPv4 addresses of this computer that another computer on the local network can use,
    /// adapters with a default gateway first. Virtual adapters (WSL, Hyper-V and the like) are left out.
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
                var name = adapter.Name + " " + adapter.Description;
                if (new[] { "vEthernet", "Hyper-V", "VirtualBox", "VMware", "WSL", "Docker", "Loopback" }
                    .Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase))) continue;
                var properties = adapter.GetIPProperties();
                var gateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
                foreach (var unicast in properties.UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || System.Net.IPAddress.IsLoopback(address)) continue;
                    var bytes = address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254) continue; // link-local: no DHCP answer
                    found.Add((gateway, address.ToString()));
                }
            }
        }
        catch (NetworkInformationException) { }
        return found.OrderByDescending(f => f.Gateway).Select(f => f.Address).Distinct().ToList();
    }

    private enum PairingState { Pending, Approved, Denied }

    private sealed class PairingRequest
    {
        public required string Id { get; init; }
        public required string Code { get; init; }
        public required string Computer { get; init; }
        public required string Platform { get; init; }
        public required string Version { get; init; }
        public required string Address { get; init; }
        public required DateTimeOffset Created { get; init; }
        public required DateTimeOffset Expires { get; init; }
        public PairingState State { get; set; }
        public string Token { get; set; } = "";
    }

    private sealed class UnknownToken
    {
        public required string Id { get; init; }
        public required string Token { get; init; }
        public required string Computer { get; init; }
        public required string Platform { get; init; }
        public required string Version { get; init; }
        public required string Address { get; set; }
        public required DateTimeOffset Created { get; init; }
        public DateTimeOffset LastPoll { get; set; } = DateTimeOffset.UtcNow;
    }
}
