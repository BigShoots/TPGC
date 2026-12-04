using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

public sealed partial class LgSession
{
    /// <summary>
    /// Connects and exchanges hello and system information without
    /// registering. Pairing flows register afterwards with their own
    /// pairing style.
    /// </summary>
    internal static async Task<LgSession> OpenUnregisteredAsync(string host, string? clientKey, LgSessionOptions options, CancellationToken cancellationToken)
    {
        var connection = await LgConnection.TryConnectAsync(host, options.Connection, options.ConnectTimeout, cancellationToken).ConfigureAwait(false)
            ?? throw new LgException($"Unable to connect to LG WebOS TV at {host} on ws://3000 or wss://3001") { DeliveryState = "not-sent" };
        var session = new LgSession(connection, options) { ClientKey = clientKey ?? string.Empty };
        try
        {
            session.HelloInfo = await HelloAsync(connection, options.Plus(2), cancellationToken).ConfigureAwait(false);
            session.SystemInfo = await session.ReadInfoAsync("get_sys_info", "system/getSystemInfo", session.SystemInfo, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
