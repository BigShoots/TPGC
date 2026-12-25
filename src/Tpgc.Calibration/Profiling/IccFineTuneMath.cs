using System.Buffers.Binary;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Profiling;

/// <summary>
/// Numeric helpers of the ICC fine-tune engine: table sampling and inversion, isotonic fitting and
/// the boundary behaviour of PQ the fine-tune tables are built with.
/// </summary>
public static class IccFineTuneMath
{
    /// <summary>D65 chromaticity x.</summary>
    public const double D65X = 0.3127;

    /// <summary>D65 chromaticity y.</summary>
    public const double D65Y = 0.3290;

    /// <summary>
    /// PQ EOTF to cd/m2 without clipping the signal; a signal past the curve's pole gives 10000.
    /// Unlike <see cref="TransferFunctions.PqDecode"/> it does not cap at the 10000 cd/m2 peak.
    /// </summary>
    public static double PqToNits(double signal)
    {
        signal = Math.Max(0.0, signal);
        double power = Math.Pow(signal, 1.0 / TransferFunctions.PqM2);
        double denominator = TransferFunctions.PqC2 - TransferFunctions.PqC3 * power;
        if (denominator <= 0.0) return 10000.0;
        denominator = Math.Max(denominator, 1e-12);
        double ratio = Math.Max(power - TransferFunctions.PqC1, 0.0) / denominator;
        return TransferFunctions.PqPeakNits * Math.Pow(ratio, 1.0 / TransferFunctions.PqM1);
    }

    /// <summary>
    /// PQ inverse EOTF of cd/m2 capped at 10000. Zero gives the curve's true value (about 7.3e-7),
    /// not exactly 0 as <see cref="TransferFunctions.PqEncode"/> does; the 16-bit tables of a
    /// fine-tuned profile are built with this value.
    /// </summary>
    public static double NitsToPq(double nits)
    {
        nits = Math.Min(TransferFunctions.PqPeakNits, Math.Max(0.0, nits));
        double powered = Math.Pow(nits / TransferFunctions.PqPeakNits, TransferFunctions.PqM1);
        return Math.Pow((TransferFunctions.PqC1 + TransferFunctions.PqC2 * powered) / (1.0 + TransferFunctions.PqC3 * powered), TransferFunctions.PqM2);
    }

    /// <summary>Hermite smoothstep of a value limited to 0..1.</summary>
    public static double Smoothstep(double value)
    {
        value = Math.Max(0.0, Math.Min(1.0, value));
        return value * value * (3.0 - 2.0 * value);
    }

    /// <summary>Linearly samples a table whose entries span 0..1 at a position limited to 0..1.</summary>
    public static double SampleUniform(IReadOnlyList<double> table, double position)
    {
        double spot = Math.Max(0.0, Math.Min(1.0, position)) * (table.Count - 1);
        int low = Math.Min(table.Count - 2, (int)spot);
        double fraction = spot - low;
        return table[low] * (1.0 - fraction) + table[low + 1] * fraction;
    }

    /// <summary>The median; the mean of the two middle values for an even count.</summary>
    /// <exception cref="ArgumentException">The sequence is empty.</exception>
    public static double Median(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(v => v).ToList();
        if (ordered.Count == 0) throw new ArgumentException("Cannot take the median of an empty sequence", nameof(values));
        int middle = ordered.Count / 2;
        return ordered.Count % 2 == 1 ? ordered[middle] : 0.5 * (ordered[middle - 1] + ordered[middle]);
    }

    /// <summary>
    /// Pools adjacent violators into a non-decreasing sequence limited to 0..1. A local reversal is
    /// spread over its neighbourhood instead of being carried to every later entry.
    /// </summary>
    public static double[] IsotonicValues(IReadOnlyList<double> values, double ceiling = 1.0)
    {
        var blocks = new List<(int Start, int End, double Total, double Weight)>();
        for (int index = 0; index < values.Count; index++)
        {
            blocks.Add((index, index, values[index], 1.0));
            while (blocks.Count >= 2 && blocks[^2].Total / blocks[^2].Weight > blocks[^1].Total / blocks[^1].Weight)
            {
                var right = blocks[^1];
                var left = blocks[^2];
                blocks.RemoveRange(blocks.Count - 2, 2);
                blocks.Add((left.Start, right.End, left.Total + right.Total, left.Weight + right.Weight));
            }
        }
        var fitted = new double[values.Count];
        foreach (var (start, end, total, weight) in blocks)
        {
            double value = Math.Max(0.0, Math.Min(ceiling, total / weight));
            for (int index = start; index <= end; index++) fitted[index] = value;
        }
        return fitted;
    }

    /// <summary>
    /// A normalised channel response from raw (code, response) samples: repeats collapse to their
    /// median, the result is made monotonic and divided by its last value. Null with fewer than five
    /// distinct codes or no positive peak.
    /// </summary>
    public static List<(double Code, double Response)>? IsotonicChannelSamples(IEnumerable<(double Code, double Response)> samples)
    {
        var grouped = new List<(double Code, List<double> Responses)>();
        foreach (var (code, response) in samples.OrderBy(s => s.Code).ThenBy(s => s.Response))
        {
            if (grouped.Count > 0 && Math.Abs(code - grouped[^1].Code) < 1e-7) grouped[^1].Responses.Add(response);
            else grouped.Add((code, [response]));
        }
        var collapsed = grouped.Select(g => (g.Code, Value: Median(g.Responses))).ToList();
        if (collapsed.Count < 5) return null;
        // Where white is brighter than red, green and blue together the responses run above 1.
        var fitted = IsotonicValues(collapsed.Select(c => c.Value).ToList(), double.PositiveInfinity);
        double peak = fitted[^1];
        if (peak <= 1e-9) return null;
        return collapsed.Select((c, index) => (c.Code, fitted[index] / peak)).ToList();
    }

    /// <summary>Linear interpolation in sorted (x, y) pairs, held at the ends.</summary>
    public static double SamplePairs(IReadOnlyList<(double X, double Y)> samples, double position)
    {
        if (position <= samples[0].X) return samples[0].Y;
        for (int index = 1; index < samples.Count; index++)
        {
            if (samples[index].X >= position)
            {
                var (x0, y0) = samples[index - 1];
                var (x1, y1) = samples[index];
                double fraction = x1 <= x0 ? 0.0 : (position - x0) / (x1 - x0);
                return y0 + fraction * (y1 - y0);
            }
        }
        return samples[^1].Y;
    }

    /// <summary>Inverse of <see cref="SamplePairs"/> for non-decreasing y; a plateau gives its start.</summary>
    public static double InvertPairs(IReadOnlyList<(double X, double Y)> samples, double target)
    {
        target = Math.Max(samples[0].Y, Math.Min(samples[^1].Y, target));
        if (target <= samples[0].Y) return samples[0].X;
        for (int index = 1; index < samples.Count; index++)
        {
            var (x0, y0) = samples[index - 1];
            var (x1, y1) = samples[index];
            if (target <= y1 + 1e-12)
            {
                if (y1 <= y0 + 1e-12) return x0;
                return x0 + (target - y0) / (y1 - y0) * (x1 - x0);
            }
        }
        return samples[^1].X;
    }

    /// <summary>Inverts a normalised monotonic table to a position 0..1, choosing the start of plateaus.</summary>
    public static double InvertValues(IReadOnlyList<double> values, double target)
    {
        target = Math.Max(values[0], Math.Min(values[^1], target));
        if (target <= values[0]) return 0.0;
        int low = 0, high = values.Count - 1;
        while (high - low > 1)
        {
            int middle = (low + high) / 2;
            if (values[middle] < target) low = middle;
            else high = middle;
        }
        double before = values[low], after = values[high];
        double fraction = after <= before ? 0.0 : (target - before) / (after - before);
        return (low + fraction) / (values.Count - 1);
    }

    /// <summary>
    /// The start of a held plateau at the end of a table (four or more entries within
    /// <paramref name="tolerance"/> of the last), or the table length when there is none.
    /// </summary>
    public static int StableTailStart(IReadOnlyList<double> values, double tolerance = 4.0 / 65536.0)
    {
        if (values.Count < 4) return values.Count;
        double endpoint = values[^1];
        int index = values.Count - 1;
        while (index > 0 && Math.Abs(values[index - 1] - endpoint) <= tolerance) index--;
        return values.Count - index >= 4 ? index : values.Count;
    }

    /// <summary>The first MHC2 table entry used for exact maximum-code HDR white: entry 253 of 256, scaled.</summary>
    public static int Mhc2EndpointStart(int entries) =>
        Math.Max(1, Math.Min(entries - 1, (int)Math.Floor(253.0 * (entries - 1) / 255.0)));

    /// <summary>XYZ of D65 at a luminance.</summary>
    public static double[] D65Xyz(double nits) => [nits * D65X / D65Y, nits, nits * (1.0 - D65X - D65Y) / D65Y];

    /// <summary>A matrix applied to a column vector.</summary>
    public static double[] Apply(Matrix3 matrix, IReadOnlyList<double> vector)
    {
        var (a, b, c) = matrix.Transform(vector[0], vector[1], vector[2]);
        return [a, b, c];
    }

    /// <summary>
    /// Inverse by adjugate with each cofactor divided by the determinant, or null when the
    /// determinant magnitude is below 1e-12.
    /// </summary>
    public static Matrix3? Inverse(Matrix3 matrix) => matrix.Inverse(1e-12, directDivision: true);

    // ---- Big-endian table access ----

    internal static int Be16(byte[] data, int position) => (data[position] << 8) | data[position + 1];

    internal static uint Be32(byte[] data, int position) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));

    internal static double S15(byte[] data, int position) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(position)) / 65536.0;

    internal static void PutS15(byte[] data, int position, double value)
    {
        if (!double.IsFinite(value)) throw new IccProfileException("A fine-tune correction is not a finite number");
        double raw = Math.Round(value * 65536.0, MidpointRounding.ToEven);
        raw = Math.Max(int.MinValue, Math.Min(int.MaxValue, raw));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(position), (int)raw);
    }

    internal static void Put16(byte[] data, int position, int value)
    {
        data[position] = (byte)(value >> 8);
        data[position + 1] = (byte)(value & 0xFF);
    }

    /// <summary>A 0..1 value as a 16-bit code, rounded half to even and limited to 0..65535.</summary>
    internal static int Code16(double value)
    {
        if (!double.IsFinite(value)) throw new IccProfileException("A fine-tune correction is not a finite number");
        return (int)Math.Max(0, Math.Min(65535, Math.Round(value * 65535.0, MidpointRounding.ToEven)));
    }

    /// <summary>Linearly samples a 16-bit table at a position limited to 0..1.</summary>
    internal static double TableSample(byte[] data, int @base, int count, double value)
    {
        value = Math.Max(0.0, Math.Min(1.0, value)) * (count - 1);
        int low = Math.Min((int)value, count - 2);
        double fraction = value - low;
        return (Be16(data, @base + low * 2) * (1.0 - fraction) + Be16(data, @base + (low + 1) * 2) * fraction) / 65535.0;
    }

    /// <summary>Inverts a monotonic 16-bit table to a position 0..1.</summary>
    internal static double TableInvert(byte[] data, int @base, int count, double target)
    {
        int lowI = 0, highI = count - 1;
        double lowV = Be16(data, @base) / 65535.0;
        double highV = Be16(data, @base + (count - 1) * 2) / 65535.0;
        if (target <= lowV) return 0.0;
        if (target >= highV) return 1.0;
        while (highI - lowI > 1)
        {
            int mid = (lowI + highI) / 2;
            double midV = Be16(data, @base + mid * 2) / 65535.0;
            if (midV <= target)
            {
                lowI = mid;
                lowV = midV;
            }
            else
            {
                highI = mid;
                highV = midV;
            }
        }
        double step = highV - lowV;
        double fraction = step <= 0 ? 0.0 : (target - lowV) / step;
        return (lowI + fraction) / (count - 1.0);
    }
}
