using System.Globalization;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Profiling;

/// <summary>One step of the measured grey ramp against the target response.</summary>
/// <param name="SignalPercent">Signal of the grey patch, 0-100.</param>
/// <param name="Nits">Measured luminance, averaged over repeated patches.</param>
/// <param name="TargetNits">Luminance the target response asks for at this signal.</param>
public sealed record NeutralPoint(double SignalPercent, double Nits, double TargetNits);

/// <summary>Everything the profile check shows for one stored profile.</summary>
public sealed record ProfileReport
{
    public required IccProfileEntry Entry { get; init; }

    /// <summary>The saved self-check, or null when the profile has none.</summary>
    public IccValidation? Validation { get; init; }

    /// <summary>The readings the profile was built from, or null.</summary>
    public SavedMeasurements? Measurements { get; init; }

    /// <summary>The usable readings as rows (codes as fractions); empty without saved readings.</summary>
    public IReadOnlyList<ProfileRow> Rows { get; init; } = [];

    /// <summary>Measured black, white and primaries, or null when the readings lack them.</summary>
    public MeasurementSummary? Summary { get; init; }

    /// <summary>The VCGT calibration curves stored in the profile, or null.</summary>
    public double[][]? Vcgt { get; init; }

    /// <summary>True for an HDR10 (PQ) profile.</summary>
    public bool Hdr { get; init; }

    /// <summary>The SDR target response key the profile was built for (srgb, gamma22, gamma24, bt1886).</summary>
    public string TargetTransfer { get; init; } = "srgb";

    /// <summary>The measured grey ramp against the target response; empty without readings.</summary>
    public IReadOnlyList<NeutralPoint> Neutral { get; init; } = [];
}

/// <summary>Reads a stored profile's self-check, readings and curves into a report for display.</summary>
public static class IccProfileReport
{
    /// <summary>Loads the report of a stored profile. Missing or damaged side files leave their parts empty.</summary>
    public static ProfileReport Load(IccProfileLibrary library, IccProfileEntry entry)
    {
        var validation = library.ReadValidation(entry.Name);
        var measurements = library.ReadMeasurements(entry.Name);
        bool hdr = entry.SignalMode != "sdr";
        double[][]? vcgt = null;
        if (library.PathOf(entry.Name) is { } path)
        {
            try
            {
                vcgt = IccFile.ReadVcgt(IccFile.TagMap(File.ReadAllBytes(path)).GetValueOrDefault("vcgt"));
            }
            catch (Exception error) when (error is IccProfileException or IOException or UnauthorizedAccessException)
            {
                vcgt = null;
            }
        }
        var transfer = measurements?.BuildConfig?.TargetTransfer ?? validation?.TargetTransfer ?? "srgb";
        IReadOnlyList<ProfileRow> rows = [];
        MeasurementSummary? summary = null;
        if (measurements is not null)
        {
            var category = IccCatalog.Category(measurements.ProfileType.Length > 0 ? measurements.ProfileType : validation?.ProfileType);
            hdr = category.Hdr;
            try
            {
                rows = ProfileData.Normalize(measurements.Readings.Where(r => r.Name != IccMeasurement.MetadataWhiteName), 0, category.InputMax);
                summary = ProfileData.Summarize(rows);
            }
            catch (IccProfileException)
            {
                summary = null;
            }
        }
        return new ProfileReport
        {
            Entry = entry,
            Validation = validation,
            Measurements = measurements,
            Rows = rows,
            Summary = summary,
            Vcgt = vcgt,
            Hdr = hdr,
            TargetTransfer = transfer,
            Neutral = summary is null ? [] : NeutralResponse(rows, summary, hdr, transfer),
        };
    }

    /// <summary>
    /// The share of patches at or below each error, as (ΔE00, percent) steps sorted by error,
    /// starting at (0, share of exact fits).
    /// </summary>
    public static List<(double DeltaE, double Percent)> Cumulative(IEnumerable<double> errors)
    {
        var sorted = errors.Where(double.IsFinite).Select(e => Math.Max(0, e)).OrderBy(e => e).ToList();
        var points = new List<(double, double)>();
        if (sorted.Count == 0) return points;
        points.Add((0, 100.0 * sorted.Count(e => e <= 0) / sorted.Count));
        for (int i = 0; i < sorted.Count; i++)
        {
            // One point per distinct error, at the share of patches up to and including it.
            if (i + 1 < sorted.Count && sorted[i + 1] == sorted[i]) continue;
            points.Add((sorted[i], 100.0 * (i + 1) / sorted.Count));
        }
        return points;
    }

    /// <summary>
    /// The grey ramp (patches with equal R, G and B) with repeated patches averaged, against the
    /// target: the SDR transfer between the measured black and white, or absolute PQ up to the
    /// measured white for HDR.
    /// </summary>
    public static List<NeutralPoint> NeutralResponse(IReadOnlyList<ProfileRow> rows, MeasurementSummary summary, bool hdr, string transfer)
    {
        double white = summary.White.Y, black = Math.Max(0, summary.Black.Y);
        double blackRatio = white > 0 ? black / white : 0;
        return MeasuredNeutral(rows).Select(p =>
        {
            double target = hdr
                ? Math.Min(TransferFunctions.PqDecode(p.Signal), white)
                : black + (white - black) * DisplayCalibration.TargetLinear(p.Signal, transfer, blackRatio);
            return new NeutralPoint(p.Signal * 100, p.Nits, target);
        }).ToList();
    }

    /// <summary>Measured grey response, averaging repeats at each signal fraction.</summary>
    public static IEnumerable<(double Signal, double Nits)> MeasuredNeutral(IEnumerable<ProfileRow> rows) =>
        rows.Where(r => Math.Abs(r.R - r.G) < 1e-6 && Math.Abs(r.G - r.B) < 1e-6)
            .GroupBy(r => Math.Round(r.R, 6))
            .OrderBy(g => g.Key)
            .Select(g => (g.Key, g.Average(r => r.Y)));

    /// <summary>
    /// The mean power-law exponent of the SDR grey ramp between 10 and 90 % signal, with black
    /// subtracted; null when there are no such steps.
    /// </summary>
    public static double? AverageGamma(IReadOnlyList<NeutralPoint> neutral, double blackNits)
    {
        if (neutral.Count == 0) return null;
        double white = neutral[^1].Nits - blackNits;
        if (white <= 0) return null;
        var gammas = neutral
            .Where(p => p.SignalPercent is >= 10 and <= 90)
            .Select(p => (Signal: p.SignalPercent / 100, Relative: (p.Nits - blackNits) / white))
            .Where(p => p.Relative is > 0 and < 1)
            .Select(p => Math.Log(p.Relative) / Math.Log(p.Signal))
            .Where(double.IsFinite)
            .ToList();
        return gammas.Count > 0 ? gammas.Average() : null;
    }

    /// <summary>CIE 1931 xy of a reading, or null when it has no light.</summary>
    public static (double X, double Y)? Chromaticity(ProfileRow row)
    {
        double sum = row.X + row.Y + row.Z;
        return sum > 1e-9 ? (row.X / sum, row.Y / sum) : null;
    }

    /// <summary>Device values in percent as text: "100, 50, 0".</summary>
    public static string RgbLabel(IReadOnlyList<double> rgb) =>
        string.Join(", ", rgb.Select(v => v.ToString("0.#", CultureInfo.InvariantCulture)));

    /// <summary>Samples a curve at evenly spaced inputs (at least two points), for a chart.</summary>
    public static List<(double Input, double Output)> Sample(IReadOnlyList<double> curve, int points = 33)
    {
        var list = new List<(double, double)>();
        if (curve.Count < 2) return list;
        points = Math.Max(2, points);
        for (int i = 0; i < points; i++)
        {
            double input = (double)i / (points - 1);
            double at = input * (curve.Count - 1);
            int low = (int)Math.Floor(at);
            int high = Math.Min(curve.Count - 1, low + 1);
            double value = curve[low] + (curve[high] - curve[low]) * (at - low);
            list.Add((input, value));
        }
        return list;
    }
}
