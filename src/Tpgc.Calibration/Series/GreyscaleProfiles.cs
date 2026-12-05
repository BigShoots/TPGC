using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tpgc.Calibration.Series;

/// <summary>The stimulus sent for one labelled greyscale slot, overall and per channel, in percent.</summary>
public readonly record struct GreyscaleEntry(double Slot, double Stimulus, double R, double G, double B)
{
    /// <summary>True when one channel is driven differently from the overall stimulus.</summary>
    public bool HasChannelValues => !Same(R, Stimulus) || !Same(G, Stimulus) || !Same(B, Stimulus);

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;
}

/// <summary>
/// Custom greyscale values: for each signal mode, the stimulus actually sent for each labelled
/// greyscale step. Kept in the PGenerator+ greyscale profile file format
/// (pgenerator-greyscale-profile-v2), so files move freely between the two.
/// </summary>
/// <remarks>
/// The file holds <c>apply_to_all_modes</c> and a <c>profiles</c> object keyed by a mode signature
/// such as <c>sdr|fmt:0|bpc:8|range:2</c>, or <c>__all__</c> for the profile shared by every mode.
/// Each profile has <c>enabled</c> and <c>steps_11</c>, <c>steps_21</c>, <c>steps_30</c> and
/// <c>steps_100</c> objects keyed by slot ("0", "5", ...) holding <c>stimulus</c>, <c>r</c>, <c>g</c>
/// and <c>b</c>.
/// </remarks>
public sealed class GreyscaleProfiles
{
    public const string AllModes = "__all__";
    public const string Format = "pgenerator-greyscale-profile-v2";

    private readonly JsonObject _root;

    private GreyscaleProfiles(JsonObject root)
    {
        _root = root;
        _root["format"] = Format;
        if (_root["profiles"] is not JsonObject) _root["profiles"] = new JsonObject();
    }

    public GreyscaleProfiles() : this(new JsonObject())
    {
    }

    /// <summary>Reads a profile file. Throws <see cref="FormatException"/> when it is not one.</summary>
    public static GreyscaleProfiles Parse(string json)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException error)
        {
            throw new FormatException("The file is not valid JSON.", error);
        }
        if (node is not JsonObject root || (root["profiles"] is not null && root["profiles"] is not JsonObject))
            throw new FormatException("The file is not a greyscale profile.");
        return new GreyscaleProfiles(root);
    }

    /// <summary>Reads stored settings, starting empty when there are none or they cannot be read.</summary>
    public static GreyscaleProfiles Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new GreyscaleProfiles();
        try
        {
            return Parse(json);
        }
        catch (FormatException)
        {
            return new GreyscaleProfiles();
        }
    }

    public string ToJson() => _root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    private JsonObject Profiles => (JsonObject)_root["profiles"]!;

    /// <summary>One profile shared by every signal mode instead of one per mode.</summary>
    public bool ApplyToAllModes
    {
        get => Bool(_root["apply_to_all_modes"]);
        set => _root["apply_to_all_modes"] = value;
    }

    /// <summary>The profile the given mode uses: the shared one when <see cref="ApplyToAllModes"/> is on.</summary>
    public string ActiveKey(string signature) => ApplyToAllModes ? AllModes : signature;

    public bool IsEnabled(string key) => Find(key) is { } profile && Bool(profile["enabled"]);

    public void SetEnabled(string key, bool enabled) => Profile(key)["enabled"] = enabled;

    /// <summary>
    /// The entries for the given slots of a point set (11, 21, 30 or 100 points). A slot with no stored
    /// entry sends its own value. Overall stimulus never goes down from one slot to the next.
    /// </summary>
    public IReadOnlyList<GreyscaleEntry> Entries(string key, int points, IReadOnlyList<double> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var steps = Find(key)?[StepsKey(points)] as JsonObject;
        var result = new List<GreyscaleEntry>(slots.Count);
        double previous = -1;
        foreach (var slot in slots)
        {
            var entry = Entry(slot, steps?[SlotKey(slot)]);
            if (entry.Stimulus < previous)
            {
                entry = entry.HasChannelValues
                    ? entry with { Stimulus = previous }
                    : new GreyscaleEntry(slot, previous, previous, previous, previous);
            }
            previous = entry.Stimulus;
            result.Add(entry);
        }
        return result;
    }

    /// <summary>
    /// Stores the overall stimulus for each slot and turns the profile on. Per-channel values from an
    /// imported file are kept; otherwise the channels follow the stimulus.
    /// </summary>
    public void Save(string key, int points, IReadOnlyList<double> slots, IReadOnlyList<double> stimulus)
    {
        ArgumentNullException.ThrowIfNull(slots);
        ArgumentNullException.ThrowIfNull(stimulus);
        if (slots.Count != stimulus.Count) throw new ArgumentException("One value is needed for each slot.", nameof(stimulus));
        for (var i = 1; i < stimulus.Count; i++)
            if (stimulus[i] < stimulus[i - 1]) throw new ArgumentException("Custom greyscale values must go up from one step to the next.", nameof(stimulus));

        var profile = Profile(key);
        profile["enabled"] = true;
        var stepsKey = StepsKey(points);
        if (profile[stepsKey] is not JsonObject steps)
        {
            steps = new JsonObject();
            profile[stepsKey] = steps;
        }
        for (var i = 0; i < slots.Count; i++)
        {
            var previous = Entry(slots[i], steps[SlotKey(slots[i])]);
            var value = Clamp(stimulus[i], slots[i]);
            var next = previous.HasChannelValues
                ? new GreyscaleEntry(slots[i], value, previous.R, previous.G, previous.B)
                : new GreyscaleEntry(slots[i], value, value, value, value);
            steps[SlotKey(slots[i])] = new JsonObject
            {
                ["slot"] = slots[i],
                ["stimulus"] = next.Stimulus,
                ["r"] = next.R,
                ["g"] = next.G,
                ["b"] = next.B,
            };
        }
    }

    /// <summary>Puts every step of the profile back to its own value and turns it off.</summary>
    public void Reset(string key) => Profiles[key] = new JsonObject { ["enabled"] = false };

    /// <summary>Point-set key in the file: 101-point sets are stored as steps_100.</summary>
    public static string StepsKey(int points) => points >= 100 ? "steps_100" : $"steps_{points}";

    /// <summary>Slot key in the file, written the way JavaScript prints a number.</summary>
    public static string SlotKey(double slot) => slot.ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>
    /// The stored profile for a key. A mode with no profile of its own falls back to one stored for
    /// the same signal mode under a longer PGenerator+ signature, so imported files still apply.
    /// </summary>
    private JsonObject? Find(string key)
    {
        if (Profiles[key] is JsonObject exact) return exact;
        if (key == AllModes) return null;
        var signal = key.Split('|')[0];
        var bpc = key.Split('|').FirstOrDefault(s => s.StartsWith("bpc:", StringComparison.Ordinal));
        var candidates = Profiles.Where(p => p.Key != AllModes && p.Value is JsonObject && p.Key.Split('|')[0] == signal).ToList();
        var match = candidates.FirstOrDefault(p => bpc is not null && p.Key.Split('|').Contains(bpc));
        return (match.Value ?? candidates.FirstOrDefault().Value) as JsonObject;
    }

    private JsonObject Profile(string key)
    {
        if (Profiles[key] is JsonObject exact) return exact;
        // Start from what the mode used so far (an imported profile), so editing keeps its values.
        var start = Find(key)?.DeepClone() as JsonObject ?? new JsonObject { ["enabled"] = false };
        Profiles[key] = start;
        return start;
    }

    private static GreyscaleEntry Entry(double slot, JsonNode? raw)
    {
        if (raw is JsonObject o)
        {
            var stimulus = Clamp(Number(o["stimulus"]) ?? slot, slot);
            return new GreyscaleEntry(slot, stimulus,
                Clamp(Number(o["r"]) ?? stimulus, stimulus),
                Clamp(Number(o["g"]) ?? stimulus, stimulus),
                Clamp(Number(o["b"]) ?? stimulus, stimulus));
        }
        var value = Clamp(Number(raw) ?? slot, slot);
        return new GreyscaleEntry(slot, value, value, value, value);
    }

    private static double Clamp(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 100) : Math.Clamp(fallback, 0, 100);

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    private static bool Bool(JsonNode? node) =>
        node is JsonValue v && ((v.TryGetValue<bool>(out var b) && b) || (v.TryGetValue<double>(out var d) && d != 0));
}
