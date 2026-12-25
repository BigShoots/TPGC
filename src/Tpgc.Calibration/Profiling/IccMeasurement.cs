using System.Globalization;
using System.Text;
using System.Text.Json;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Profiling;

/// <summary>The setup a reading depends on. Readings taken with the same setup can be reused.</summary>
public sealed record ReuseContext
{
    public string ProfileType { get; init; } = "";
    public string SignalMode { get; init; } = "";
    public string MeterName { get; init; } = "";
    public string DisplayType { get; init; } = "";
    public string Correction { get; init; } = "";
    public string PatternProvider { get; init; } = "";
    public string PatchSize { get; init; } = "";
    public int SettleMilliseconds { get; init; }
    public int PatternDelayMilliseconds { get; init; }

    /// <summary>The insertion settings the run uses ("" when off).</summary>
    public string Insertion { get; init; } = "";

    /// <summary>The low-light integration and trigger ("" when off).</summary>
    public string LowLight { get; init; } = "";

    public string Observer { get; init; } = "";
    public string RefreshRate { get; init; } = "";

    /// <summary>The instrument (USB id and port) the readings came from.</summary>
    public string MeterDevice { get; init; } = "";

    /// <summary>The generator's output encoding (colour format, colorimetry, bit depth), when it reports one.</summary>
    public string Output { get; init; } = "";

    public double MaxLuminance { get; init; }
    public double MinLuminance { get; init; }
    public int MaxCll { get; init; }
    public int MaxFall { get; init; }

    /// <summary>
    /// 16 hex digits from two 32-bit FNV-style hashes of the context, so equal setups give the
    /// same signature on every run.
    /// </summary>
    public string Signature()
    {
        var text = JsonSerializer.Serialize(this);
        uint first = 0x811c9dc5, second = 0x9e3779b9;
        for (int i = 0; i < text.Length; i++)
        {
            uint code = text[i];
            first = unchecked((first ^ code) * 0x01000193);
            second = unchecked((second ^ (code + (uint)i)) * 0x85ebca6b);
        }
        return first.ToString("x8", CultureInfo.InvariantCulture) + second.ToString("x8", CultureInfo.InvariantCulture);
    }
}

/// <summary>Turns profiling charts into measurement series and readings back into profile readings.</summary>
public static class IccMeasurement
{
    /// <summary>Name of the extra full-white patch that gives a Windows HDR profile its metadata white.</summary>
    public const string MetadataWhiteName = "ICC HDR Metadata White";

    /// <summary>
    /// Builds the series a chart is measured with. Codes are full-range values of the category's depth
    /// (0-255 for SDR, 0-1023 for HDR). <paramref name="patchSize"/> is a window percentage ("10") or a
    /// constant-APL choice ("apl_18").
    /// </summary>
    public static MeasurementSeries ToSeries(IReadOnlyList<ProfilePatch> patches, IccCategory category, string patchSize, double maxLuminance, string title)
    {
        int inputMax = category.InputMax;
        int window = 10;
        int? apl = null;
        if (patchSize.StartsWith("apl_", StringComparison.Ordinal) && int.TryParse(patchSize[4..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)) apl = Math.Clamp(a, 1, 100);
        else if (int.TryParse(patchSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w)) window = Math.Clamp(w, 1, 100);
        var signal = category.Hdr ? SignalMode.Hdr10 : SignalMode.Sdr;
        double peak = maxLuminance > 0 ? Math.Min(maxLuminance, 10000) : 1000;
        bool seenWhite = false, seenBlack = false;
        var steps = new List<SeriesStep>(patches.Count);
        foreach (var p in patches)
        {
            var (r, g, b) = p.Codes(inputMax);
            bool white = r == inputMax && g == inputMax && b == inputMax, black = r == 0 && g == 0 && b == 0;
            steps.Add(new SeriesStep
            {
                Name = p.Name,
                Kind = SeriesStepKind.Custom,
                Patch = new PatchRequest
                {
                    R = r, G = g, B = b, InputMax = inputMax, WindowPercent = window, AplPercent = apl,
                    Signal = signal, Range = SignalRange.Full, MaxLuminance = peak, MaxCll = (int)Math.Round(peak), Name = p.Name,
                },
                IsWhiteReference = white && !seenWhite,
                IsBlackReference = black && !seenBlack,
            });
            seenWhite |= white;
            seenBlack |= black;
        }
        return new MeasurementSeries { Type = "icc", Title = title, Signal = signal, Steps = steps };
    }

    /// <summary>The profile reading of a measured step.</summary>
    public static ProfileReading ToReading(SeriesStep step, double x, double y, double z) => new()
    {
        Name = step.Name,
        RCode = (int)Math.Round(step.Patch.R),
        GCode = (int)Math.Round(step.Patch.G),
        BCode = (int)Math.Round(step.Patch.B),
        InputMax = step.Patch.InputMax,
        X = x,
        Y = y,
        Z = z,
    };

    /// <summary>
    /// Splits a chart into patches already measured (each saved reading used once, renamed to the
    /// chart patch) and patches still to measure.
    /// </summary>
    public static (List<ProfileReading> Reused, List<ProfilePatch> Pending) Match(IReadOnlyList<ProfilePatch> chart, IEnumerable<ProfileReading> saved, int inputMax)
    {
        var buckets = new Dictionary<string, Queue<ProfileReading>>(StringComparer.Ordinal);
        foreach (var reading in saved)
        {
            if (!buckets.TryGetValue(reading.PatchKey, out var queue)) buckets[reading.PatchKey] = queue = new Queue<ProfileReading>();
            queue.Enqueue(reading);
        }
        var reused = new List<ProfileReading>();
        var pending = new List<ProfilePatch>();
        foreach (var patch in chart)
        {
            if (buckets.TryGetValue(ProfileReading.KeyOf(patch, inputMax), out var queue) && queue.Count > 0)
            {
                reused.Add(queue.Dequeue() with { Name = patch.Name });
            }
            else pending.Add(patch);
        }
        return (reused, pending);
    }

    /// <summary>
    /// Symmetric +/-12-code probes around HDR greys (5 to 70 %), one channel at a time: the local response
    /// the HDR calibration uses to decide which channel to trim at each grey level. Only HDR cLUT charts get them.
    /// </summary>
    public static List<ProfilePatch> HdrNeutralProbes(string profileType, string profileModel)
    {
        var probes = new List<ProfilePatch>();
        if (profileType is not ("kde-hdr" or "windows-hdr") || !IccCatalog.Models.Any(m => m.Key == profileModel && m.IsClut)) return probes;
        const int delta = 12;
        foreach (var percent in new[] { 5, 10, 15, 20, 25, 30, 35, 40, 50, 60, 70 })
        {
            var center = (int)Math.Round(percent * 1023.0 / 100.0, MidpointRounding.ToEven);
            for (var channel = 0; channel < 3; channel++)
            {
                foreach (var (direction, suffix) in new[] { (-1, "-"), (1, "+") })
                {
                    var codes = new[] { center, center, center };
                    codes[channel] = Math.Clamp(center + direction * delta, 0, 1023);
                    probes.Add(new ProfilePatch(codes[0] / 1023.0, codes[1] / 1023.0, codes[2] / 1023.0,
                        string.Create(CultureInfo.InvariantCulture, $"ICC Neutral Jacobian {center:0000} {"RGB"[channel]}{suffix}")));
                }
            }
        }
        return probes;
    }

    /// <summary>
    /// Replaces the last optimized rows of an HDR cLUT chart with the neutral probes, in whole six-probe
    /// groups and never adding rows, so the patch count the user asked for is kept.
    /// </summary>
    public static List<ProfilePatch> WithHdrNeutralProbes(IReadOnlyList<ProfilePatch> patches, string profileType, string profileModel, int total)
    {
        ArgumentNullException.ThrowIfNull(patches);
        var requested = HdrNeutralProbes(profileType, profileModel);
        if (requested.Count == 0) return [.. patches];
        static (int, int, int) Key(ProfilePatch p) =>
            (Q(p.R), Q(p.G), Q(p.B));
        static int Q(double v) => (int)Math.Round(Math.Clamp(double.IsFinite(v) ? v : 0, 0, 1) * 1023.0, MidpointRounding.ToEven);
        var existing = patches.Select(Key).ToHashSet();
        var additions = requested.Where(p => existing.Add(Key(p))).ToList();
        // The single-channel ramps stay: the low-light calibration needs them.
        var optimized = patches.Select((p, i) => (p, i)).Where(x => x.p.Name.StartsWith("ICC Optimized ", StringComparison.Ordinal)
            && (x.p.R > 1e-9 ? 1 : 0) + (x.p.G > 1e-9 ? 1 : 0) + (x.p.B > 1e-9 ? 1 : 0) > 1).Select(x => x.i).ToList();
        var replace = Math.Min(additions.Count, optimized.Count);
        replace -= replace % 6;
        if (replace == 0) return [.. patches];
        var remove = optimized.Skip(optimized.Count - replace).ToHashSet();
        var result = patches.Where((_, i) => !remove.Contains(i)).ToList();
        result.AddRange(additions.Take(replace));
        return total > 0 && result.Count > total ? result.Take(total).ToList() : result;
    }

    /// <summary>Appends the Windows HDR metadata white patch.</summary>
    public static List<ProfilePatch> WithMetadataWhite(IReadOnlyList<ProfilePatch> patches, IccCategory category)
    {
        var list = patches.ToList();
        if (category.Key == "windows-hdr") list.Add(new ProfilePatch(1, 1, 1, MetadataWhiteName));
        return list;
    }

    /// <summary>"m:ss" or "h:mm:ss".</summary>
    public static string FormatDuration(double seconds)
    {
        var s = (long)Math.Max(0, Math.Round(seconds));
        long h = s / 3600, m = s % 3600 / 60, r = s % 60;
        return h > 0 ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:00}:{r:00}") : string.Create(CultureInfo.InvariantCulture, $"{m}:{r:00}");
    }
}

/// <summary>Build time estimates for the progress text, learned from earlier builds.</summary>
public static class BuildTimeEstimate
{
    /// <summary>A build's measured duration.</summary>
    public sealed record Sample(int Patches, double Seconds);

    private static double WorkScale(string family, int patches)
    {
        double count = Math.Max(16, patches);
        return family == "matrix" ? 0.82 + 0.18 * Math.Sqrt(count / 175) : 0.68 + 0.32 * Math.Sqrt(count / 175);
    }

    /// <summary>
    /// Expected seconds with a low and high bound. Without history a base time per family and table
    /// resolution is scaled by the patch count; with history the median of earlier builds, scaled.
    /// </summary>
    public static (double Expected, double Low, double High) Estimate(IccModel model, string tableResolution, int patches, IReadOnlyList<Sample> history)
    {
        double scale = WorkScale(model.Family, patches);
        var learned = history.Where(s => s.Seconds >= 5 && s.Patches > 0).Select(s => s.Seconds * scale / WorkScale(model.Family, s.Patches)).OrderBy(v => v).ToList();
        double baseSeconds = model.IsClut
            ? tableResolution switch { "low" => 260, "high" => 780, "ultra" => 1650, _ => 480 }
            : tableResolution switch { "low" => 14, "high" => 48, "ultra" => 90, _ => 26 };
        double expected = learned.Count == 0 ? baseSeconds * scale
            : learned.Count % 2 == 1 ? learned[learned.Count / 2] : (learned[learned.Count / 2 - 1] + learned[learned.Count / 2]) / 2;
        double spread = learned.Count >= 3 ? 0.22 : learned.Count > 0 ? 0.32 : 0.38;
        return (Math.Max(10, Math.Round(expected)), Math.Max(5, Math.Round(expected * (1 - spread))), Math.Max(20, Math.Round(expected * (1 + spread))));
    }

    /// <summary>"Elapsed 1:02. Estimated 3:10 to 5:40 remaining."</summary>
    public static string Describe(double elapsed, (double Expected, double Low, double High) estimate)
    {
        double lowTotal = Math.Max(elapsed, estimate.Low), highTotal = Math.Max(elapsed + 60, estimate.High);
        double lowLeft = Math.Max(0, lowTotal - elapsed), highLeft = Math.Max(60, highTotal - elapsed);
        var remaining = lowLeft < 30
            ? "up to " + IccMeasurement.FormatDuration(highLeft) + " remaining"
            : IccMeasurement.FormatDuration(lowLeft) + " to " + IccMeasurement.FormatDuration(highLeft) + " remaining";
        return new StringBuilder("Elapsed ").Append(IccMeasurement.FormatDuration(elapsed)).Append(". Estimated ").Append(remaining).Append('.').ToString();
    }
}
