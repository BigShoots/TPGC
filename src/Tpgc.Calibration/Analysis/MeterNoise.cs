using System.Globalization;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>Where the meter-noise band of the RGB balance comes from.</summary>
public enum MeterNoiseSource
{
    /// <summary>The repeatability model of the connected meter (the default).</summary>
    Auto,

    /// <summary>The spread of repeat reads of a step where there are enough, otherwise the model.</summary>
    Measured,

    /// <summary>No band.</summary>
    Off,
}

/// <summary>
/// Typical repeatability of one reading of a settled patch: σY = A + B·Y in cd/m², with A the
/// dark/offset noise and B the relative noise.
/// </summary>
public sealed record MeterNoiseModel(string Key, string Label, string Short, double A, double B);

/// <summary>A step's noise half-width per channel, in the plotted units of the RGB balance.</summary>
/// <param name="Reads">Physical reads averaged into one reading (low-light averaging).</param>
/// <param name="Count">Measured only: the repeat reads the spread came from.</param>
/// <param name="AtModel">Measured only: every channel's spread was at or below the model.</param>
public sealed record MeterNoiseBand(double R, double G, double B, bool Measured, MeterNoiseModel Model, int Reads, int Count, bool AtModel)
{
    public double Max => Math.Max(R, Math.Max(G, B));

    /// <summary>Where the band came from, for tooltips.</summary>
    public string Note => Measured
        ? $"measured n={Count}{(AtModel ? $", not below the {Model.Short} model" : "")}, k={MeterNoise.K}"
        : $"model: {Model.Label}{(Reads > 1 ? $", {Reads} reads averaged" : "")}, k={MeterNoise.K}";

    /// <summary>Which of R, G and B sit inside their half-width of 100.</summary>
    public (bool R, bool G, bool B) Within(double? r, double? g, double? b) =>
        (MeterNoise.WithinNoise(r, R), MeterNoise.WithinNoise(g, G), MeterNoise.WithinNoise(b, B));
}

/// <summary>One whisker to draw: 'N' for one neutral bar, otherwise a channel offset sideways.</summary>
public readonly record struct MeterNoiseWhisker(char Channel, double Half, double Dx);

/// <summary>
/// Meter noise in the units the RGB balance chart plots. Noise is roughly constant in cd/m² near
/// black and proportional to Y higher up, so its size in L* (and with the perceptual shadow gain)
/// changes by orders of magnitude along the greyscale; the band is figured per step.
/// The models are typical estimates for one default reading, not per-unit calibrations; the
/// Measured source refines them from repeat reads and is never shown below them.
/// </summary>
public static class MeterNoise
{
    /// <summary>Coverage factor: ±2σ holds about 95 % of repeat reads.</summary>
    public const int K = 2;

    public static readonly IReadOnlyDictionary<string, MeterNoiseModel> Models = new Dictionary<string, MeterNoiseModel>
    {
        ["i1d3"] = new("i1d3", "i1Display Pro family", "i1D3", 0.002, 0.0025),
        ["klein"] = new("klein", "Klein K-10", "K-10", 0.0005, 0.001),
        ["spyder"] = new("spyder", "Spyder", "Spyder", 0.005, 0.004),
        ["i1pro"] = new("i1pro", "i1Pro family", "i1Pro", 0.03, 0.004),
        ["colormunki"] = new("colormunki", "ColorMunki spectro", "ColorMunki", 0.05, 0.005),
        ["refspectro"] = new("refspectro", "reference spectroradiometer", "ref. spectro", 0.01, 0.002),
        ["colorimeter"] = new("colorimeter", "colorimeter", "colorimeter", 0.003, 0.003),
        ["spectro"] = new("spectro", "spectrophotometer", "spectro", 0.03, 0.005),
        ["simulated"] = new("simulated", "Simulated Meter", "simulated", 0.0015, 0.006),
        ["generic"] = new("generic", "unidentified meter", "generic", 0.005, 0.004),
    };

    /// <summary>The model family of a meter from its name, USB id and type.</summary>
    public static string ModelKey(string? name, string? usbId = null, string? meterType = null, bool simulated = false)
    {
        if (simulated) return "simulated";
        var n = (name ?? "").ToLowerInvariant();
        var usb = (usbId ?? "").ToLowerInvariant();
        if (n.Length == 0 && usb.Length == 0 && string.IsNullOrWhiteSpace(meterType)) return "generic";
        if (n.Contains("simulat")) return "simulated";
        if (usb.StartsWith("085c:", StringComparison.Ordinal) || n.Contains("spyder")) return "spyder";
        if (usb == "0765:5020" || System.Text.RegularExpressions.Regex.IsMatch(n,
                @"i1\s*display|i1display|display\s*pro|display\s*plus|colormunki\s*display|colorchecker\s*display|calibrite|i1d3|(?:^|[^a-z0-9])c6(?:[^a-z0-9]|$)"))
            return "i1d3";
        if (n.Contains("klein")) return "klein";
        if (usb == "0971:2000" || System.Text.RegularExpressions.Regex.IsMatch(n, @"i1\s*pro|i1pro")) return "i1pro";
        if (usb == "0971:2007" || n.Contains("colormunki")) return "colormunki";
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"jeti|specbos|spectroradi|konica|minolta|(?:^|[^a-z0-9])(?:cs|cr)-?\d{3,4}(?:[^a-z0-9]|$)"))
            return "refspectro";
        var kind = (meterType ?? "").Trim().ToLowerInvariant();
        return kind is "colorimeter" or "spectro" ? kind : "generic";
    }

    public static MeterNoiseModel Model(string? name, string? usbId = null, string? meterType = null, bool simulated = false) =>
        Models[ModelKey(name, usbId, meterType, simulated)];

    /// <summary>Reads averaged into one reading: the low-light count when the patch is below the trigger.</summary>
    public static int AveragedReads(double y, int lowLightSamples, double lowLightTrigger) =>
        lowLightSamples > 1 && double.IsFinite(lowLightTrigger) && y < lowLightTrigger ? lowLightSamples : 1;

    /// <summary>One reading's luminance σ in cd/m² at luminance <paramref name="y"/>.</summary>
    public static double SigmaY(double y, MeterNoiseModel model, int reads = 1)
    {
        ArgumentNullException.ThrowIfNull(model);
        return (model.A + model.B * Math.Max(0, double.IsFinite(y) ? y : 0)) / Math.Sqrt(Math.Max(1, reads));
    }

    /// <summary>dL*/dYn: the slope of L* against relative luminance (linear below the CIE knee).</summary>
    public static double LstarSlope(double yn)
    {
        var a = Math.Abs(double.IsFinite(yn) ? yn : 0);
        return a <= 0.008856451679 ? 903.2963 : 116.0 / 3 * Math.Pow(a, -2.0 / 3);
    }

    /// <summary>
    /// k·σ of the model in plotted units per channel. L* views: k · dL*/dYn(channel) · σY / whiteY
    /// times the shadow gain the plotted value got. Chromaticity view: k · σY / Y · 100 on every channel.
    /// </summary>
    public static (double R, double G, double B)? ModelBand(BalanceNoiseBasis basis, MeterNoiseModel model, int reads = 1)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(model);
        if (!(basis.Y > 0)) return null;
        var sigma = SigmaY(basis.Y, model, reads);
        if (basis.Percent)
        {
            var pct = K * sigma / basis.Y * 100;
            return (pct, pct, pct);
        }
        if (!(basis.WhiteY > 0)) return null;
        var gain = double.IsFinite(basis.Gain) && basis.Gain > 0 ? basis.Gain : 1;
        double Ch(double lin) => K * LstarSlope(lin) * (sigma / basis.WhiteY) * gain;
        return (Ch(basis.LinR), Ch(basis.LinG), Ch(basis.LinB));
    }

    /// <summary>
    /// The band one step shows: the model, or with a measured spread k·σ of it per channel, never
    /// below the model. Null when the source is Off or the point has no balance.
    /// </summary>
    public static MeterNoiseBand? Band(MeterNoiseSource source, BalanceNoiseBasis? basis, MeterNoiseModel model, int reads = 1,
        (double R, double G, double B, int Count)? measuredSigma = null)
    {
        if (source == MeterNoiseSource.Off || basis is null) return null;
        if (ModelBand(basis, model, reads) is not { } m) return null;
        if (!(m.R > 0 && m.G > 0 && m.B > 0) || !double.IsFinite(m.R + m.G + m.B)) return null;
        if (source == MeterNoiseSource.Measured && measuredSigma is { } s)
        {
            double kr = K * s.R, kg = K * s.G, kb = K * s.B;
            return new MeterNoiseBand(Math.Max(m.R, kr), Math.Max(m.G, kg), Math.Max(m.B, kb), true, model, reads, s.Count,
                kr <= m.R && kg <= m.G && kb <= m.B);
        }
        return new MeterNoiseBand(m.R, m.G, m.B, false, model, reads, 0, false);
    }

    /// <summary>True when a plotted channel sits within its half-width of 100.</summary>
    public static bool WithinNoise(double? value, double half) =>
        half > 0 && value is { } v && double.IsFinite(v) && Math.Abs(v - 100) <= half;

    /// <summary>
    /// The whiskers for one point: one neutral bar when the three half-widths land within a pixel of
    /// each other, otherwise one per channel offset sideways.
    /// </summary>
    public static IReadOnlyList<MeterNoiseWhisker> Whiskers(MeterNoiseBand? band, double pixelsPerUnit)
    {
        if (band is null || !(band.R > 0 && band.G > 0 && band.B > 0)) return [];
        var scale = pixelsPerUnit > 0 ? pixelsPerUnit : 1;
        var min = Math.Min(band.R, Math.Min(band.G, band.B));
        if ((band.Max - min) * scale < 1) return [new MeterNoiseWhisker('N', band.Max, 0)];
        return [new MeterNoiseWhisker('R', band.R, -3), new MeterNoiseWhisker('G', band.G, 0), new MeterNoiseWhisker('B', band.B, 3)];
    }

    /// <summary>Two decimals above 0.1, two significant figures below.</summary>
    public static string Format(double value)
    {
        if (!double.IsFinite(value) || value <= 0) return "0";
        if (value >= 10) return value.ToString("0.0", CultureInfo.InvariantCulture);
        if (value >= 0.1) return value.ToString("0.00", CultureInfo.InvariantCulture);
        return double.Parse(value.ToString("G2", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture).ToString("0.#########", CultureInfo.InvariantCulture);
    }

    /// <summary>1.4826 × the median absolute deviation (σ for Gaussian noise; one wild read barely moves it).</summary>
    public static double? RobustSigma(IEnumerable<double> values)
    {
        var v = values.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        static double Median(List<double> a) => a.Count % 2 == 1 ? a[a.Count / 2] : (a[a.Count / 2 - 1] + a[a.Count / 2]) / 2;
        var center = Median(v);
        return 1.4826 * Median(v.Select(x => Math.Abs(x - center)).OrderBy(x => x).ToList());
    }
}

/// <summary>
/// Repeat-read bursts per step for the Measured noise source. Only consecutive reads of one step
/// with no other step read in between and no long pause count; the first read of a burst is the
/// settle read and is left out. Raw readings are kept, so each is judged against the current
/// reference when the spread is taken.
/// </summary>
public sealed class MeterNoiseHistory
{
    public const int MaxSamples = 16;
    public const int MinBurst = 4;
    public static readonly TimeSpan BurstGap = TimeSpan.FromMinutes(2);

    private sealed class Burst
    {
        public List<CieXyz> Samples { get; } = [];
        public int Dropped { get; set; }
        public DateTime LastAt { get; set; }
    }

    private readonly Dictionary<string, Burst> _bursts = new(StringComparer.Ordinal);
    private string _lastKey = "";
    private string? _context;

    /// <summary>Clears every burst when the analysis context (view, target, meter, correction) changes.</summary>
    public void SyncContext(string context)
    {
        if (_context == context) return;
        var had = _context is not null;
        _context = context;
        if (had) Clear();
    }

    public void Clear()
    {
        _bursts.Clear();
        _lastKey = "";
    }

    public void Remove(string key) => _bursts.Remove(key);

    /// <summary>Records one reading of a step.</summary>
    public void Record(string key, CieXyz reading, DateTime now)
    {
        if (string.IsNullOrEmpty(key) || !(reading.Y > 0) || !double.IsFinite(reading.X + reading.Y + reading.Z)) return;
        if (!_bursts.TryGetValue(key, out var burst))
        {
            burst = new Burst();
            _bursts[key] = burst;
        }
        if (_lastKey != key || now - burst.LastAt > BurstGap)
        {
            burst.Samples.Clear();
            burst.Dropped = 0;
        }
        burst.Samples.Add(reading);
        burst.LastAt = now;
        _lastKey = key;
        if (burst.Samples.Count > MaxSamples)
        {
            burst.Samples.RemoveAt(0);
            burst.Dropped++;
        }
    }

    /// <summary>Samples held for a step (for tests and status).</summary>
    public int Count(string key) => _bursts.TryGetValue(key, out var b) ? b.Samples.Count : 0;

    public IEnumerable<string> Keys => _bursts.Keys;

    /// <summary>
    /// Per-channel σ in plotted units of a step's burst, or null until it holds enough reads.
    /// <paramref name="deviation"/> turns one raw sample into its plotted R, G and B.
    /// </summary>
    public (double R, double G, double B, int Count)? Sigma(string key, Func<CieXyz, (double R, double G, double B)?> deviation)
    {
        ArgumentNullException.ThrowIfNull(deviation);
        if (!_bursts.TryGetValue(key, out var burst)) return null;
        if (burst.Samples.Count + burst.Dropped < MinBurst) return null;
        var used = burst.Dropped > 0 ? burst.Samples : burst.Samples.Skip(1);
        var devs = used.Select(deviation).Where(d => d is not null).Select(d => d!.Value).ToList();
        if (devs.Count < MinBurst - 1) return null;
        var r = MeterNoise.RobustSigma(devs.Select(d => d.R));
        var g = MeterNoise.RobustSigma(devs.Select(d => d.G));
        var b = MeterNoise.RobustSigma(devs.Select(d => d.B));
        if (r is not { } sr || g is not { } sg || b is not { } sb) return null;
        return (sr, sg, sb, devs.Count);
    }
}
