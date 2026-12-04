using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using Tpgc.Lg;
using Tpgc.Lg.Discovery;
using Tpgc.Lg.Pairing;
using Tpgc.Lg.Protocol;

namespace Tpgc.App.Services;

/// <summary>What the TV says about itself and what it is showing.</summary>
public sealed record LgTvStatus(string Model, string Name, string Software, string PictureMode, string Signal, string Input);

/// <summary>
/// Owns the connection to the LG TV. The LG Display page, Auto Cal and the TV's
/// internal pattern generator all use this one connection.
/// </summary>
public sealed class LgService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LgKeyStore _keys;

    public LgService(string dataDirectory)
    {
        var folder = Path.Combine(dataDirectory, "lg");
        Directory.CreateDirectory(folder);
        _keys = new LgKeyStore(Path.Combine(folder, "clients.json"));
    }

    public LgSession? Session { get; private set; }

    public LgTvClient? Client { get; private set; }

    public string Address { get; private set; } = "";

    public bool IsConnected => Session is not null;

    /// <summary>Raised after the connection is opened or closed.</summary>
    public event Action? Changed;

    /// <summary>
    /// Address of the TV this computer last connected to, from the pairing keys; empty when
    /// no TV has been paired yet.
    /// </summary>
    public async Task<string> RememberedAddressAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var clients = await _keys.LoadAsync(cancellationToken);
            var last = LgJson.TextIfSet(clients, "ip");
            if (last.Length > 0) return last;
            return (await _keys.ListAsync(cancellationToken)).Select(e => e.LastIp).FirstOrDefault(ip => ip.Length > 0) ?? "";
        }
        catch (IOException)
        {
            return "";
        }
    }

    /// <summary>Looks for LG TVs on the local network.</summary>
    public Task<IReadOnlyList<LgDiscoveredDevice>> DiscoverAsync(CancellationToken cancellationToken = default) =>
        LgDiscovery.DiscoverAsync(cancellationToken: cancellationToken);

    /// <summary>
    /// Connects to the TV at the given address. A TV that has not been paired with this
    /// computer shows a prompt on its screen; <paramref name="promptShown"/> is called
    /// when it does, and the call returns once the user has accepted on the TV.
    /// </summary>
    public async Task ConnectAsync(string address, Action? promptShown = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await CloseCoreAsync();
            var key = await _keys.FindClientKeyForAddressAsync(address, cancellationToken);
            var session = await LgSession.OpenAsync(address, key.Length > 0 ? key : null, new LgSessionOptions
            {
                AllowPairing = true,
                PairingPromptShown = promptShown,
            }, cancellationToken);
            try
            {
                await _keys.RecordConnectionAsync(session.ToConnectResult(), cancellationToken);
            }
            catch (IOException)
            {
                // The TV is connected; a key that could not be saved only means another prompt next time.
            }
            Session = session;
            Client = new LgTvClient(session);
            Address = address;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await CloseCoreAsync();
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task CloseCoreAsync()
    {
        if (Session is null) return;
        var old = Session;
        Session = null;
        Client = null;
        Address = "";
        await old.DisposeAsync();
    }

    /// <summary>Reads the picture mode, signal and input the TV is on now.</summary>
    public async Task<LgTvStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var session = Session ?? throw new LgException("The TV is not connected.");
        var client = Client!;
        var mode = await client.GetCurrentPictureModeAsync(cancellationToken);
        var signal = LgPictureModes.SignalFor(mode);
        var input = await client.GetCurrentInputAsync(cancellationToken);
        var inputName = input.Label.Length > 0 ? input.Label : input.Input.Length > 0 ? input.Input : input.InputId;
        return new LgTvStatus(session.ModelName, session.Name, session.SoftwareVersion, mode, signal, inputName);
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();
}
