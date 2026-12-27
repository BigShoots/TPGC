using System.Text.Json;

namespace Tpgc.Lg;

/// <summary>
/// The Colour Gamut each picture mode had before calibration mode was opened. The TV sets it to Wide
/// itself when calibration mode opens and leaves it there, so a finished run needs the old value to put
/// it back. Kept in a file when one is given, so it outlives a dropped connection or a closed app.
/// </summary>
public sealed class LgGamutMemory(string? path = null)
{
    private readonly object _gate = new();
    private Dictionary<string, string>? _values;

    /// <summary>
    /// Notes the value a TV reports before a calibration start. A run opens calibration mode many times,
    /// and may follow a reset that opened it too: a TV already on Wide keeps the value noted before. A TV
    /// that cannot report the value (empty) is noted as Auto, the recommended setting.
    /// </summary>
    public void Note(string host, string pictureMode, string value)
    {
        lock (_gate)
        {
            var values = Load();
            if ((value.Length == 0 || value.Equals("wide", StringComparison.OrdinalIgnoreCase)) && Key(values, host, pictureMode) is not null) return;
            if (value.Length == 0) value = "auto";
            var key = host + "|" + pictureMode.ToLowerInvariant();
            if (values.TryGetValue(key, out var old) && old == value) return;
            values[key] = value;
            Save(values);
        }
    }

    /// <summary>What the picture mode had before the calibration, or empty when nothing changed it since it was last set.</summary>
    public string Before(string host, string pictureMode)
    {
        lock (_gate)
        {
            var values = Load();
            return Key(values, host, pictureMode) is { } key ? values[key] : "";
        }
    }

    /// <summary>The gamut has been set, by a finished run or by the user: the note is used up.</summary>
    public void Clear(string host, string pictureMode)
    {
        lock (_gate)
        {
            var values = Load();
            if (Key(values, host, pictureMode) is not { } key) return;
            values.Remove(key);
            Save(values);
        }
    }

    private static string? Key(Dictionary<string, string> values, string host, string pictureMode)
    {
        var exact = host + "|" + pictureMode.ToLowerInvariant();
        if (values.ContainsKey(exact)) return exact;
        var same = values.Keys.Where(k => k.StartsWith(host + "|", StringComparison.Ordinal)
            && LgPictureModes.TokensAgree(pictureMode, k[(host.Length + 1)..])).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    private Dictionary<string, string> Load()
    {
        if (_values is not null) return _values;
        try
        {
            if (path is not null && File.Exists(path))
                _values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            // An unreadable note only means the gamut is read again at the next start.
        }
        return _values ??= new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private void Save(Dictionary<string, string> values)
    {
        if (path is null) return;
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(values));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Still remembered until the app closes.
        }
    }
}
