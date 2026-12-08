using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Series;

/// <summary>
/// The custom series store, kept in the PGenerator+ format (pgenerator-custom-series-v1): an object
/// with <c>format</c>, <c>next_id</c> and a <c>series</c> array. Each series has <c>id</c> (1001 up),
/// <c>name</c>, <c>category</c> (greyscale or color), <c>mode</c> (sdr, hdr or dv), <c>range</c>
/// (limited, full or empty), <c>kind</c> ("manual") and <c>patches</c> with <c>name</c>,
/// 8-, 10- and optional native 12-bit RGB codes, <c>target_nits</c>,
/// <c>target_x</c> and <c>target_y</c>. Lattice series of that format live on the 3D LUT page and
/// are not read here.
/// </summary>
public sealed class CustomSeriesLibrary
{
    public const string Format = "pgenerator-custom-series-v1";

    /// <summary>Most patches a series keeps; longer lists are cut.</summary>
    public const int MaxPatches = 3000;

    /// <summary>Lowest id of a custom series.</summary>
    public const int FirstId = 1001;

    private readonly List<CustomPatchSeries> _series = [];

    public IReadOnlyList<CustomPatchSeries> Series => _series;

    /// <summary>The id the next new series gets.</summary>
    public int NextId { get; private set; } = FirstId;

    /// <summary>Reads stored series, starting empty when there are none or they cannot be read.</summary>
    public static CustomSeriesLibrary Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new CustomSeriesLibrary();
        try
        {
            return Parse(json);
        }
        catch (FormatException)
        {
            return new CustomSeriesLibrary();
        }
    }

    /// <summary>Reads a store. Throws <see cref="FormatException"/> when the text is not one.</summary>
    public static CustomSeriesLibrary Parse(string json)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException error)
        {
            throw new FormatException("The custom series are not valid JSON.", error);
        }
        if (node is not JsonObject root) throw new FormatException("The text is not a custom series store.");
        var library = new CustomSeriesLibrary();
        var raw = new List<(int? Id, CustomPatchSeries Series)>();
        if (root["series"] is JsonArray list)
        {
            var index = 0;
            foreach (var item in list)
            {
                if (item is not JsonObject s) continue;
                index++;
                if (string.Equals(Text(s["kind"]), "lattice", StringComparison.OrdinalIgnoreCase)) continue;
                var patches = new List<CustomSeriesPatch>();
                if (s["patches"] is JsonArray ps)
                {
                    var pi = 0;
                    foreach (var p in ps)
                    {
                        if (patches.Count >= MaxPatches) break;
                        var po = p as JsonObject;
                        patches.Add(CustomSeriesPatch.Sanitize(Text(po?["name"]), pi,
                            [Number(po?["r8"]), Number(po?["g8"]), Number(po?["b8"])],
                            [Number(po?["r10"]), Number(po?["g10"]), Number(po?["b10"])],
                            Number(po?["target_nits"]), Number(po?["target_x"]), Number(po?["target_y"]),
                            [Number(po?["r12"]), Number(po?["g12"]), Number(po?["b12"])]));
                        pi++;
                    }
                }
                double? id = Number(s["id"]);
                raw.Add((id is { } d ? (int)CustomSeriesCodes.RoundHalfUp(d) : null, new CustomPatchSeries
                {
                    Name = CleanSeriesName(Text(s["name"]), "Custom " + index.ToString(CultureInfo.InvariantCulture)),
                    Category = string.Equals(Text(s["category"]), "color", StringComparison.Ordinal) ? CustomSeriesCategory.Color : CustomSeriesCategory.Greyscale,
                    Mode = CustomSeriesKeys.Mode(Text(s["mode"])),
                    Range = CustomSeriesKeys.Range(Text(s["range"])),
                    Patches = patches,
                }));
            }
        }
        var next = Number(root["next_id"]);
        library.Normalize(raw, next is { } n ? (int)CustomSeriesCodes.RoundHalfUp(n) : 0);
        return library;
    }

    // Ids: a valid unseen id (1001 up) is kept; the others get new ones after the highest. Patch
    // names are made unique within a series.
    private void Normalize(List<(int? Id, CustomPatchSeries Series)> raw, int storedNext)
    {
        var seen = new HashSet<int>();
        var maxId = FirstId - 1;
        var ids = new int[raw.Count];
        for (var i = 0; i < raw.Count; i++)
        {
            if (raw[i].Id is { } id && id >= FirstId && seen.Add(id))
            {
                ids[i] = id;
                maxId = Math.Max(maxId, id);
            }
        }
        _series.Clear();
        for (var i = 0; i < raw.Count; i++)
        {
            if (ids[i] == 0) ids[i] = ++maxId;
            _series.Add(raw[i].Series with { Id = ids[i], Patches = UniqueNames(raw[i].Series.Patches) });
        }
        NextId = Math.Max(Math.Max(maxId + 1, storedNext), FirstId);
    }

    private static IReadOnlyList<CustomSeriesPatch> UniqueNames(IReadOnlyList<CustomSeriesPatch> patches)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CustomSeriesPatch>(patches.Count);
        for (var i = 0; i < patches.Count; i++)
        {
            var p = patches[i];
            if (used.Contains(p.Name)) p = p with { Name = p.Name + " #" + (i + 1).ToString(CultureInfo.InvariantCulture) };
            used.Add(p.Name);
            result.Add(p);
        }
        return result;
    }

    /// <summary>A series name without brackets, braces, quotes or backslashes, at most 96 characters.</summary>
    public static string CleanSeriesName(string? name, string fallback = "")
    {
        var clean = Regex.Replace(name ?? "", "[\\[\\]{}\"\\\\]", "");
        if (clean.Length > 96) clean = clean[..96];
        clean = clean.Trim();
        return clean.Length > 0 ? clean : fallback;
    }

    public CustomPatchSeries? ById(int id) => _series.FirstOrDefault(s => s.Id == id);

    /// <summary>The series of a category that match a signal mode and output range.</summary>
    public IReadOnlyList<CustomPatchSeries> ForMode(CustomSeriesCategory category, string modeKey, string rangeKey) =>
        _series.Where(s => s.Category == category && s.Matches(modeKey, rangeKey)).ToList();

    /// <summary>
    /// Adds a series under a new id and returns it as stored. Patches beyond <see cref="MaxPatches"/>
    /// are dropped; a blank name becomes "Imported id".
    /// </summary>
    public CustomPatchSeries Add(CustomPatchSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var id = NextId;
        NextId++;
        var stored = Clean(series with { Id = id }, "Imported " + id.ToString(CultureInfo.InvariantCulture));
        _series.Add(stored);
        return stored;
    }

    /// <summary>Replaces the series with the same id. False when there is none.</summary>
    public bool Update(CustomPatchSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var index = _series.FindIndex(s => s.Id == series.Id);
        if (index < 0) return false;
        _series[index] = Clean(series, _series[index].Name);
        return true;
    }

    public bool Remove(int id) => _series.RemoveAll(s => s.Id == id) > 0;

    private static CustomPatchSeries Clean(CustomPatchSeries series, string fallbackName) => series with
    {
        Name = CleanSeriesName(series.Name, fallbackName),
        Mode = CustomSeriesKeys.Mode(series.Mode),
        Range = CustomSeriesKeys.Range(series.Range),
        Patches = UniqueNames(series.Patches.Take(MaxPatches).Select((p, i) => p.Sanitized(i)).ToList()),
    };

    public string ToJson()
    {
        var list = new JsonArray();
        foreach (var s in _series)
        {
            var patches = new JsonArray();
            foreach (var p in s.Patches)
            {
                patches.Add(new JsonObject
                {
                    ["name"] = p.Name,
                    ["r8"] = p.R8,
                    ["g8"] = p.G8,
                    ["b8"] = p.B8,
                    ["r10"] = p.R10,
                    ["g10"] = p.G10,
                    ["b10"] = p.B10,
                    ["r12"] = p.R12,
                    ["g12"] = p.G12,
                    ["b12"] = p.B12,
                    ["target_nits"] = p.TargetNits,
                    ["target_x"] = p.TargetX,
                    ["target_y"] = p.TargetY,
                });
            }
            list.Add(new JsonObject
            {
                ["id"] = s.Id,
                ["name"] = s.Name,
                ["category"] = s.Category == CustomSeriesCategory.Color ? "color" : "greyscale",
                ["mode"] = s.Mode,
                ["range"] = s.Range,
                ["kind"] = "manual",
                ["patches"] = patches,
            });
        }
        var root = new JsonObject
        {
            ["format"] = Format,
            ["next_id"] = NextId,
            ["series"] = list,
        };
        return root.ToJsonString();
    }

    private static string? Text(JsonNode? node) => node is JsonValue v
        ? v.TryGetValue<string>(out var s) ? s : v.ToJsonString().Trim('"')
        : null;

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return double.IsFinite(d) ? d : null;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            return double.IsFinite(d) ? d : null;
        return null;
    }
}
