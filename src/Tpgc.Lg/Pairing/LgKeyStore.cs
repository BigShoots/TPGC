using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Pairing;

/// <summary>What is remembered about one paired TV.</summary>
public sealed record LgKeyRingEntry
{
    /// <summary>The TV's unique id, lower-cased, or an empty string.</summary>
    public string Uuid { get; init; } = string.Empty;

    /// <summary>The TV's hardware address, lower-cased, or an empty string.</summary>
    public string Mac { get; init; } = string.Empty;

    /// <summary>The pairing key. Never write it to a log.</summary>
    public string ClientKey { get; init; } = string.Empty;

    /// <summary>The TV's friendly name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The TV's model name.</summary>
    public string ModelName { get; init; } = string.Empty;

    /// <summary>The firmware version seen at the last connection.</summary>
    public string SoftwareVersion { get; init; } = string.Empty;

    /// <summary>The address the TV was last reached at.</summary>
    public string LastIp { get; init; } = string.Empty;

    /// <summary>
    /// Hides the pairing key when the record is printed or logged.
    /// </summary>
    public override string ToString()
        => $"LgKeyRingEntry {{ Uuid = {Uuid}, Mac = {Mac}, Name = {Name}, ModelName = {ModelName}, LastIp = {LastIp}, ClientKey = {(ClientKey.Length != 0 ? "(set)" : "(none)")} }}";
}

/// <summary>
/// A JSON file that remembers pairing keys. The file has the same shape as
/// the <c>clients.json</c> file of the Raspberry Pi product: top-level fields
/// describe the TV that was connected last (<c>ip</c>, <c>client_key</c>,
/// <c>name</c>, <c>model_name</c>, ...), and a <c>devices</c> list holds one
/// entry per TV ever paired, filed under the TV's unique id and hardware
/// address so switching TVs never forces a new pairing.
/// </summary>
/// <remarks>
/// Writes go to a temporary file that is then renamed over the store, so a
/// crash cannot leave a half-written file. This class never logs a key.
/// </remarks>
public sealed class LgKeyStore
{
    private static readonly JsonSerializerOptions FileOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>Creates a store backed by the given file. The file need not exist yet.</summary>
    public LgKeyStore(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        FilePath = path;
    }

    /// <summary>The file the store reads and writes.</summary>
    public string FilePath { get; }

    /// <summary>Reads the whole store. A missing or unreadable file gives an empty document.</summary>
    public async Task<JsonObject> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Replaces the whole store with the given document.</summary>
    public async Task SaveAsync(JsonObject clients, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clients);
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SaveCoreAsync(clients, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Returns the stored pairing key for a TV identified by its unique id
    /// (preferred) or hardware address, or an empty string.
    /// </summary>
    public async Task<string> FindClientKeyAsync(string? uuid, string? mac, CancellationToken cancellationToken = default)
    {
        var clients = await LoadAsync(cancellationToken).ConfigureAwait(false);
        return LgJson.TextIfSet(Find(clients, uuid, mac), "client_key");
    }

    /// <summary>
    /// Returns the pairing key of the TV that was connected last, or of the
    /// first stored TV, or an empty string. When <paramref name="ip"/> is
    /// given, an entry last seen at that address is preferred.
    /// </summary>
    public async Task<string> FindClientKeyForAddressAsync(string? ip, CancellationToken cancellationToken = default)
    {
        var clients = await LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(ip))
        {
            if (LgJson.TextIfSet(clients, "ip") == ip && LgJson.TextIfSet(clients, "client_key").Length != 0)
            {
                return LgJson.Text(clients, "client_key");
            }

            foreach (var entry in clients["devices"] as JsonArray ?? new JsonArray())
            {
                if (entry is JsonObject device && LgJson.TextIfSet(device, "last_ip") == ip && LgJson.TextIfSet(device, "client_key").Length != 0)
                {
                    return LgJson.Text(device, "client_key");
                }
            }

            return string.Empty;
        }

        var primary = PrimaryClient(clients);
        var key = LgJson.TextIfSet(primary, "client_key");
        return key.Length != 0 ? key : LgJson.TextIfSet(primary, "client-key");
    }

    /// <summary>Lists every remembered TV.</summary>
    public async Task<IReadOnlyList<LgKeyRingEntry>> ListAsync(CancellationToken cancellationToken = default)
    {
        var clients = await LoadAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<LgKeyRingEntry>();
        foreach (var node in clients["devices"] as JsonArray ?? new JsonArray())
        {
            if (node is JsonObject device)
            {
                entries.Add(new LgKeyRingEntry
                {
                    Uuid = LgJson.TextIfSet(device, "uuid"),
                    Mac = LgJson.TextIfSet(device, "mac"),
                    ClientKey = LgJson.TextIfSet(device, "client_key"),
                    Name = LgJson.TextIfSet(device, "name"),
                    ModelName = LgJson.TextIfSet(device, "model_name"),
                    SoftwareVersion = LgJson.TextIfSet(device, "software_version"),
                    LastIp = LgJson.TextIfSet(device, "last_ip"),
                });
            }
        }

        return entries;
    }

    /// <summary>
    /// Records a successful connection: updates the "last connected TV"
    /// fields and files the key under the TV's own identity.
    /// </summary>
    public async Task RecordConnectionAsync(LgConnectResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var clients = await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
            SetIfPresent(clients, "ip", result.Ip);
            SetIfPresent(clients, "client_key", result.ClientKey);
            SetIfPresent(clients, "name", result.Name);
            SetIfPresent(clients, "model_name", result.ModelName);
            SetIfPresent(clients, "software_version", result.SoftwareVersion);
            SetIfPresent(clients, "transport", result.Transport);
            clients["hello_info"] = result.HelloInfo.DeepClone();
            clients["system_info"] = result.SystemInfo.DeepClone();
            clients["software_info"] = result.SoftwareInfo.DeepClone();
            clients["last_seen"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var (uuid, mac) = LgIdentity.DeviceIdentity(result.HelloInfo, result.SoftwareInfo);
            Upsert(clients, new LgKeyRingEntry
            {
                Uuid = uuid,
                Mac = mac,
                ClientKey = result.ClientKey,
                Name = result.Name,
                ModelName = result.ModelName,
                SoftwareVersion = result.SoftwareVersion,
                LastIp = result.Ip,
            });
            clients.Remove("disconnected");
            clients.Remove("disconnected_at");
            clients.Remove("last_error");
            clients.Remove("connect_failed_at");
            await SaveCoreAsync(clients, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Records that a connection attempt failed, without touching any stored key.</summary>
    public async Task RecordFailureAsync(string message, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var clients = await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
            clients["last_error"] = string.IsNullOrEmpty(message) ? "LG connection failed" : message;
            clients["connect_failed_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            await SaveCoreAsync(clients, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Forgets the pairing with a TV: removes its entry from the list and, if
    /// it is the TV that was connected last, clears those fields too.
    /// </summary>
    public async Task ForgetAsync(string? uuid, string? mac, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var clients = await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
            var entry = Find(clients, uuid, mac);
            if (entry is null)
            {
                return;
            }

            var key = LgJson.TextIfSet(entry, "client_key");
            (clients["devices"] as JsonArray)?.Remove(entry);
            if (key.Length != 0 && LgJson.TextIfSet(clients, "client_key") == key)
            {
                clients.Remove("client_key");
            }

            await SaveCoreAsync(clients, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Finds the entry for a TV in a store document by unique id (preferred)
    /// or hardware address. Returns the live entry, or null.
    /// </summary>
    public static JsonObject? Find(JsonObject? clients, string? uuid, string? mac)
    {
        if (clients?["devices"] is not JsonArray devices)
        {
            return null;
        }

        var wantedUuid = (uuid ?? string.Empty).ToLowerInvariant();
        var wantedMac = (mac ?? string.Empty).ToLowerInvariant();
        if (wantedUuid.Length == 0 && wantedMac.Length == 0)
        {
            return null;
        }

        if (wantedUuid.Length != 0)
        {
            foreach (var node in devices)
            {
                if (node is JsonObject device && LgJson.TextIfSet(device, "uuid").ToLowerInvariant() == wantedUuid)
                {
                    return device;
                }
            }
        }

        if (wantedMac.Length != 0)
        {
            foreach (var node in devices)
            {
                if (node is JsonObject device && LgJson.TextIfSet(device, "mac").ToLowerInvariant() == wantedMac)
                {
                    return device;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Adds or updates an entry in a store document. Nothing is stored
    /// without an identity to file it under and a real key.
    /// </summary>
    public static void Upsert(JsonObject clients, LgKeyRingEntry fields)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(fields);
        var uuid = fields.Uuid.ToLowerInvariant();
        var mac = fields.Mac.ToLowerInvariant();
        if ((uuid.Length == 0 && mac.Length == 0) || fields.ClientKey.Length == 0)
        {
            return;
        }

        if (clients["devices"] is not JsonArray devices)
        {
            devices = new JsonArray();
            clients["devices"] = devices;
        }

        var entry = Find(clients, uuid, mac);
        if (entry is null)
        {
            entry = new JsonObject();
            devices.Add(entry);
        }

        SetIfPresent(entry, "uuid", uuid);
        SetIfPresent(entry, "mac", mac);
        SetIfPresent(entry, "client_key", fields.ClientKey);
        SetIfPresent(entry, "name", fields.Name);
        SetIfPresent(entry, "model_name", fields.ModelName);
        SetIfPresent(entry, "software_version", fields.SoftwareVersion);
        SetIfPresent(entry, "last_ip", fields.LastIp);
        entry["last_seen"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    /// <summary>
    /// Returns the part of a store document that describes the TV to use by
    /// default: the top-level fields when they are filled in, otherwise the
    /// first usable entry of the <c>devices</c> or <c>clients</c> list.
    /// </summary>
    public static JsonObject PrimaryClient(JsonObject? clients)
    {
        clients ??= new JsonObject();
        if (LgJson.TextIfSet(clients, "client_key").Length != 0 || LgJson.TextIfSet(clients, "ip").Length != 0
            || LgJson.TextIfSet(clients, "model_name").Length != 0 || LgJson.TextIfSet(clients, "name").Length != 0)
        {
            return clients;
        }

        foreach (var listName in new[] { "devices", "clients" })
        {
            foreach (var node in clients[listName] as JsonArray ?? new JsonArray())
            {
                if (node is not JsonObject entry)
                {
                    continue;
                }

                var key = LgJson.TextIfSet(entry, "client_key") is { Length: > 0 } modern ? modern : LgJson.TextIfSet(entry, "client-key");
                if (key.Length != 0 || LgJson.TextIfSet(entry, "ip").Length != 0)
                {
                    return entry;
                }
            }
        }

        return new JsonObject();
    }

    private async Task<JsonObject> LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            return new JsonObject();
        }

        try
        {
            var text = await File.ReadAllTextAsync(FilePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            return LgJson.ParseObject(text) ?? new JsonObject();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new JsonObject();
        }
    }

    private async Task SaveCoreAsync(JsonObject clients, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = FilePath + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, clients.ToJsonString(FileOptions), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The original failure is the one worth reporting.
            }

            throw;
        }
    }

    private static void SetIfPresent(JsonObject target, string property, string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            target[property] = value;
        }
    }
}

/// <summary>
/// Remembers, per TV, that the generic identity must be used for
/// registration. A TV that accepts the signed identity but then refuses every
/// command with the resulting key is detected once; the choice is stored so
/// later connections do not repeat the probe.
/// </summary>
public interface ILgManifestMemo
{
    /// <summary>Returns the remembered identity for a TV, or null when none is remembered.</summary>
    LgManifestStyle? Load(string memoKey);

    /// <summary>Remembers an identity for a TV, with the reason it was chosen.</summary>
    void Store(string memoKey, LgManifestStyle style, string reason, bool persist);

    /// <summary>Forgets the remembered identity for a TV.</summary>
    void Clear(string memoKey);
}

/// <summary>
/// The default memo: every successful identity is kept in memory for the life
/// of the process, and choices marked persistent are also written as small
/// JSON files in a directory when one is given.
/// </summary>
public sealed partial class LgManifestMemo : ILgManifestMemo
{
    private readonly Dictionary<string, LgManifestStyle> _memory = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Creates a memo. Without a directory nothing survives a restart.</summary>
    public LgManifestMemo(string? directory = null)
    {
        Directory = directory;
    }

    /// <summary>The directory persistent choices are written to, or null.</summary>
    public string? Directory { get; }

    /// <summary>Builds the memo key for a TV from its address and model name.</summary>
    public static string KeyFor(string ip, string? modelName) => ip + "|" + (modelName ?? string.Empty);

    /// <summary>
    /// Turns any text into a safe file-name token: lower case, runs of other
    /// characters replaced by an underscore, no leading dots.
    /// </summary>
    public static string Token(string? value)
    {
        var token = UnsafeRegex().Replace((value ?? string.Empty).ToLowerInvariant(), "_").TrimStart('.');
        return token.Length == 0 ? "default" : token;
    }

    /// <inheritdoc />
    public LgManifestStyle? Load(string memoKey)
    {
        lock (_gate)
        {
            if (_memory.TryGetValue(memoKey, out var remembered))
            {
                return remembered;
            }
        }

        var path = PathFor(memoKey);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var record = LgJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
            var style = LgRegistrationManifest.ParseStyleName(LgJson.TextIfSet(record, "manifest"));
            return style == LgManifestStyle.LegacySigned ? null : style;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Store(string memoKey, LgManifestStyle style, string reason, bool persist)
    {
        lock (_gate)
        {
            _memory[memoKey] = style;
        }

        var path = PathFor(memoKey);
        if (!persist || path is null)
        {
            return;
        }

        try
        {
            System.IO.Directory.CreateDirectory(Directory!);
            var record = new JsonObject
            {
                ["memo_key"] = memoKey,
                ["manifest"] = LgRegistrationManifest.StyleName(style),
                ["reason"] = reason,
                ["recorded_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            File.WriteAllText(path, record.ToJsonString(), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The in-memory choice still holds for this process.
        }
    }

    /// <inheritdoc />
    public void Clear(string memoKey)
    {
        lock (_gate)
        {
            _memory.Remove(memoKey);
        }

        var path = PathFor(memoKey);
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing else to do: a stale file is re-evaluated on the next failure.
        }
    }

    private string? PathFor(string memoKey)
        => string.IsNullOrEmpty(Directory) ? null : Path.Combine(Directory, Token(memoKey) + ".json");

    [GeneratedRegex(@"[^a-z0-9_.-]+")]
    private static partial Regex UnsafeRegex();
}
