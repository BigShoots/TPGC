using System.Text.Json;
using System.Text.Json.Serialization;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Lut;

/// <summary>A lattice series the user made (Generate Lattice Series).</summary>
public sealed record CustomLatticeSeries
{
    /// <summary>Identifier, 1001 and up (built-in cubes use 903 to 917).</summary>
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public int Size { get; init; } = 9;
    public int GreyPoints { get; init; }
    public double SkipBelowPercent { get; init; }
    public LatticeOrder Order { get; init; } = LatticeOrder.Spread;
    public bool Reverse { get; init; }
    public bool LightSpacing { get; init; }

    /// <summary>The signal mode it was made for ("sdr", "hdr10", ...).</summary>
    public string SignalMode { get; init; } = "sdr";

    /// <summary>Lattice settings for a signal; light spacing follows PQ to <paramref name="peakNits"/> in PQ modes.</summary>
    public LatticeOptions ToOptions(bool pq, double peakNits) => new()
    {
        Size = Size,
        GreyPoints = GreyPoints,
        ThresholdPercent = SkipBelowPercent,
        Order = Order,
        Reverse = Reverse,
        LightSpacing = LightSpacing,
        Pq = pq,
        PeakNits = peakNits,
    };
}

/// <summary>A profiling series the 3D LUT workspace can measure.</summary>
/// <param name="Key">"matrix", "skeleton", "hybrid3", "hybrid5", "hybrid9", "cube3" ... or "custom:&lt;id&gt;".</param>
/// <param name="Name">Display name.</param>
/// <param name="Method">Solver method: matrix, skeleton, hybrid or lattice.</param>
/// <param name="LatticeSize">Cube size for hybrid and lattice series, else 0.</param>
/// <param name="Custom">The custom series, when it is one.</param>
public sealed record ProfilingSeries(string Key, string Name, string Method, int LatticeSize, CustomLatticeSeries? Custom = null)
{
    /// <summary>Default WRGB levels of the skeleton, in percent.</summary>
    public static IReadOnlyList<int> SkeletonLevels { get; } = [0, 5, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100];

    public static ProfilingSeries Matrix { get; } = new("matrix", "Matrix (5-point)", "matrix", 0);
    public static ProfilingSeries Skeleton { get; } = new("skeleton", "Skeleton WRGB", "skeleton", 0);
    public static ProfilingSeries Hybrid3 { get; } = new("hybrid3", "Hybrid 3³", "hybrid", 3);
    public static ProfilingSeries Hybrid5 { get; } = new("hybrid5", "Hybrid 5³", "hybrid", 5);
    public static ProfilingSeries Hybrid9 { get; } = new("hybrid9", "Hybrid 9³", "hybrid", 9);

    /// <summary>The built-in cube series.</summary>
    public static IReadOnlyList<ProfilingSeries> BuiltInCubes { get; } =
    [
        new("cube3", "Cube 3³", "lattice", 3),
        new("cube5", "Cube 5³", "lattice", 5),
        new("cube9", "Cube 9³", "lattice", 9),
        new("cube17", "Cube 17³", "lattice", 17),
    ];

    /// <summary>A series for a custom lattice.</summary>
    public static ProfilingSeries FromCustom(CustomLatticeSeries custom) =>
        new("custom:" + custom.Id, custom.Name, "lattice", custom.Size, custom);

    /// <summary>The fractions of the skeleton: black, then white, red, green and blue at each level.</summary>
    public static List<(double R, double G, double B)> SkeletonPoints()
    {
        var points = new List<(double, double, double)> { (0, 0, 0) };
        foreach (var level in SkeletonLevels)
        {
            if (level <= 0) continue;
            double f = level / 100.0;
            points.Add((f, f, f));
            points.Add((f, 0, 0));
            points.Add((0, f, 0));
            points.Add((0, 0, f));
        }
        return points;
    }

    private static readonly (double, double, double)[] MatrixPoints = [(1, 1, 1), (1, 0, 0), (0, 1, 0), (0, 0, 1), (0, 0, 0)];

    /// <summary>
    /// Builds the measurement series in the signal settings of <paramref name="signal"/>. Hybrid
    /// series are the skeleton followed by the cube nodes not already in it.
    /// </summary>
    public MeasurementSeries Build(SeriesOptions signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        bool pq = signal.Signal is SignalMode.Hdr10;
        switch (Method)
        {
            case "matrix":
                return SeriesBuilder.BuildPoints(signal, MatrixPoints, Name);
            case "skeleton":
                return SeriesBuilder.BuildPoints(signal, SkeletonPoints(), Name);
            case "hybrid":
            {
                var skeleton = SeriesBuilder.BuildPoints(signal, SkeletonPoints(), Name);
                var cube = SeriesBuilder.Build(signal with { Type = SeriesType.Lattice, Lattice = new LatticeOptions { Size = LatticeSize } });
                var names = new HashSet<string>(skeleton.Steps.Select(s => s.Name));
                var steps = skeleton.Steps.Concat(cube.Steps.Where(s => names.Add(s.Name)))
                    .Select((s, i) => i < skeleton.Steps.Count ? s : s with { IsWhiteReference = false, IsBlackReference = false }).ToList();
                return skeleton with { Steps = steps };
            }
            default:
            {
                // The solve reads only the R/G/B nodes, so a custom lattice's grey ramp is not measured (as the reference).
                var options = (Custom?.ToOptions(pq, signal.MaxLuminance) ?? new LatticeOptions { Size = LatticeSize }) with { GreyPoints = 0 };
                var series = SeriesBuilder.Build(signal with { Type = SeriesType.Lattice, Lattice = options });
                return series with { Title = Name };
            }
        }
    }

    /// <summary>Number of patches the series measures.</summary>
    public int PatchCount => Method switch
    {
        "matrix" => 5,
        "skeleton" => 1 + 4 * (SkeletonLevels.Count - 1),
        "hybrid" => 45 + LatticeSize * LatticeSize * LatticeSize - HybridOverlap(LatticeSize),
        _ => Custom is { } c ? LatticeCount(c with { GreyPoints = 0 }) : LatticeSize * LatticeSize * LatticeSize,
    };

    private static int HybridOverlap(int size)
    {
        var axis = Enumerable.Range(0, size).Select(i => Math.Round(1000.0 * i / (size - 1)) / 10).ToHashSet();
        return SkeletonPoints().Count(p => axis.Contains(Math.Round(p.R * 1000) / 10) && axis.Contains(Math.Round(p.G * 1000) / 10) && axis.Contains(Math.Round(p.B * 1000) / 10));
    }

    /// <summary>Patch count of a custom lattice (nodes kept by the luminance threshold plus its grey ramp).</summary>
    public static int LatticeCount(CustomLatticeSeries c)
    {
        int size = Math.Clamp(c.Size, 3, 50);
        int grey = c.GreyPoints < 2 ? 0 : Math.Min(101, c.GreyPoints);
        int nodes;
        if (c.SkipBelowPercent > 0)
        {
            var axis = Enumerable.Range(0, size).Select(i => c.LightSpacing && i > 0 && i < size - 1 ? Math.Pow((double)i / (size - 1), 1 / 2.4) : (double)i / (size - 1)).ToArray();
            nodes = 0;
            foreach (var r in axis) foreach (var g in axis) foreach (var b in axis)
                if ((0.2126 * r + 0.7152 * g + 0.0722 * b) * 100 >= c.SkipBelowPercent) nodes++;
        }
        else nodes = size * size * size;
        return nodes + (grey >= 2 ? grey : 0);
    }

    /// <summary>What the method measures and how it is solved, as the WebUI explains it.</summary>
    public string Explanation => Key switch
    {
        "matrix" => "Matrix (5-point): white, red, green, blue and black.\n\nSolves a white-preserving 3×3 gamut matrix from the corners and synthesises the full cube from it. Fastest. Good quick primary and gamut correction after greyscale. It does not measure mid-level primaries or interior mixes.",
        "skeleton" => "Skeleton (multi-level WRGB): exactly 45 profile patches.\n\nBlack once, then white, red, green and blue at each of 11 levels (5, 10, 20, 30, 40, 50, 60, 70, 80, 90 and 100%): 1 + 11×4 = 45. No cube interiors.\n\nTracks how the primaries change with level without a dense cube. The measured response is inverted for every LUT node. Mid-saturation interiors (for example 50/50/0 yellow mixes) are not measured unless they fall on a pure axis.",
        "hybrid3" => "Hybrid 3³ (recommended): exactly 63 profile patches.\n\nSkeleton WRGB (45) plus a 3×3×3 volume cube (27 nodes on axes 0, 50 and 100%). Nine nodes appear in both sets and are measured once, so 45 + 27 − 9 = 63.\n\nThe edges give multi-level primaries; the volume adds real interior mixes. Best default balance of time against interior colour sampling.",
        "hybrid5" => "Hybrid 5³: exactly 161 profile patches.\n\nSkeleton WRGB (45) plus a 5×5×5 volume cube (125 nodes). After removing the nodes the skeleton already has: 45 + 125 − 9 = 161.\n\nMore interior samples than Hybrid 3³ (axes at 0, 25, 50, 75 and 100%). Longer run; use it when 3³ still leaves mid-saturation error.",
        "hybrid9" => "Hybrid 9³: exactly 765 profile patches.\n\nSkeleton WRGB (45) plus a 9×9×9 volume cube (729 nodes). After removing duplicates: 45 + 729 − 9 = 765.\n\nDense volume sampling. Slow (about a full 9³ lattice plus the skeleton). Use it when measured interior detail matters more than time.",
        _ => "Lattice series (full volume only)\n\nMeasures an N×N×N RGB cube only, with no multi-level WRGB skeleton. Built-in sizes: 3³ = 27, 5³ = 125, 9³ = 729 and 17³ = 4,913 patches, plus any custom lattice you created.\n\nA pure volume profile: the matrix model is corrected with per-node residuals measured at the cube nodes.",
    };
}

/// <summary>Keeps the custom lattice series in a JSON file.</summary>
public sealed class CustomSeriesStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Uses the file at <paramref name="path"/>.</summary>
    public CustomSeriesStore(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        Path = path;
    }

    /// <summary>The JSON file.</summary>
    public string Path { get; }

    /// <summary>Reads the series; a missing or damaged file gives none.</summary>
    public List<CustomLatticeSeries> Load()
    {
        try
        {
            if (!File.Exists(Path)) return [];
            return JsonSerializer.Deserialize<List<CustomLatticeSeries>>(File.ReadAllText(Path), Json) ?? [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Writes the series.</summary>
    public void Save(IEnumerable<CustomLatticeSeries> series)
    {
        var folder = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(series.ToList(), Json));
        File.Move(temp, Path, true);
    }

    /// <summary>Format tag written into exported series files.</summary>
    public const string FileFormat = "tpgc-lattice-series";

    /// <summary>A series file: the format tag and the series, without its local identifier.</summary>
    public static string Export(IEnumerable<CustomLatticeSeries> series)
    {
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["format"] = FileFormat,
            ["version"] = 1,
            ["series"] = new System.Text.Json.Nodes.JsonArray(series.Select(c => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = c.Name,
                ["size"] = c.Size,
                ["greyPoints"] = c.GreyPoints,
                ["skipBelowPercent"] = c.SkipBelowPercent,
                ["order"] = c.Order == LatticeOrder.Grid ? "grid" : "spread",
                ["reverse"] = c.Reverse,
                ["lightSpacing"] = c.LightSpacing,
                ["signalMode"] = c.SignalMode,
            }).ToArray()),
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Reads a series file: a tagged file from <see cref="Export"/>, a bare array of series or a
    /// single series object. Values are clamped to what the generator allows (size 3 to 50, grey
    /// ramp 0 or 2 to 101, threshold 0 to 100 %). Identifiers are assigned by the caller.
    /// </summary>
    /// <exception cref="InvalidDataException">The text is not a series file or holds no series.</exception>
    public static List<CustomLatticeSeries> Import(string text)
    {
        System.Text.Json.Nodes.JsonNode? root;
        try
        {
            root = System.Text.Json.Nodes.JsonNode.Parse(text);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The file is not JSON: " + error.Message, error);
        }
        var items = root switch
        {
            System.Text.Json.Nodes.JsonObject o when o["series"] is System.Text.Json.Nodes.JsonArray a => a,
            System.Text.Json.Nodes.JsonArray a => a,
            System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonArray(o.DeepClone()),
            _ => null,
        };
        if (items is null) throw new InvalidDataException("The file holds no lattice series.");
        var result = new List<CustomLatticeSeries>();
        foreach (var item in items.OfType<System.Text.Json.Nodes.JsonObject>())
        {
            static System.Text.Json.Nodes.JsonNode? Field(System.Text.Json.Nodes.JsonObject o, params string[] names) =>
                names.Select(n => o.FirstOrDefault(p => string.Equals(p.Key, n, StringComparison.OrdinalIgnoreCase)).Value).FirstOrDefault(v => v is not null);
            static double? Number(System.Text.Json.Nodes.JsonNode? node) =>
                node is System.Text.Json.Nodes.JsonValue v && (v.TryGetValue<double>(out var d) || double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) && double.IsFinite(d) ? d : null;
            static bool Flag(System.Text.Json.Nodes.JsonNode? node) =>
                node is System.Text.Json.Nodes.JsonValue v && (v.TryGetValue<bool>(out var b) ? b : v.ToString() is "1" or "true");
            if (Number(Field(item, "size", "latticeSize")) is not { } rawSize) continue;
            var size = Math.Clamp((int)Math.Round(rawSize), 3, 50);
            var grey = (int)Math.Round(Number(Field(item, "greyPoints", "grey")) ?? 0);
            grey = grey < 2 ? 0 : Math.Min(101, grey);
            var order = Field(item, "order")?.ToString();
            var mode = Field(item, "signalMode", "mode")?.ToString()?.ToLowerInvariant();
            result.Add(new CustomLatticeSeries
            {
                Name = CleanName(Field(item, "name")?.ToString(), size),
                Size = size,
                GreyPoints = grey,
                SkipBelowPercent = Math.Clamp(Number(Field(item, "skipBelowPercent", "threshold")) ?? 0, 0, 100),
                Order = string.Equals(order, "grid", StringComparison.OrdinalIgnoreCase) ? LatticeOrder.Grid : LatticeOrder.Spread,
                Reverse = Flag(Field(item, "reverse")),
                LightSpacing = Flag(Field(item, "lightSpacing")),
                SignalMode = mode is "sdr" or "hdr10" or "hlg" or "dv" ? mode : "sdr",
            });
        }
        if (result.Count == 0) throw new InvalidDataException("The file holds no lattice series.");
        return result;
    }

    /// <summary>Cleans a series name as the WebUI does: at most 48 characters, no brackets, quotes or backslashes.</summary>
    public static string CleanName(string? name, int size)
    {
        var clean = new string((name ?? "").Where(c => c is not ('[' or ']' or '{' or '}' or '"' or '\\')).ToArray()).Trim();
        if (clean.Length > 48) clean = clean[..48];
        return clean.Length == 0 ? $"Lattice {size}³" : clean;
    }
}
