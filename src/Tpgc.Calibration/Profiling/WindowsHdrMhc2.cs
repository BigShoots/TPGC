using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Profiling;

/// <summary>
/// One measured patch as the Windows HDR MHC2 calibration works with it: device values as fractions
/// of the profiling code range, the depth, and absolute XYZ in cd/m2.
/// </summary>
public sealed record Mhc2Row(string Name, double[] Rgb, int InputMax, double[] Xyz)
{
    /// <summary>The row of a normalized profiling reading.</summary>
    public static Mhc2Row From(ProfileRow row) => new(row.Name, [row.R, row.G, row.B], row.InputMax, [row.X, row.Y, row.Z]);

    /// <summary>The same row with other device values.</summary>
    public Mhc2Row WithRgb(double[] rgb) => this with { Rgb = rgb };

    /// <summary>True when the three channels are within 0.002 of each other.</summary>
    public bool IsNeutral => Math.Max(Rgb[0], Math.Max(Rgb[1], Rgb[2])) - Math.Min(Rgb[0], Math.Min(Rgb[1], Rgb[2])) <= 0.002;

    /// <summary>The mean of the three device values.</summary>
    public double Code => (Rgb[0] + Rgb[1] + Rgb[2]) / 3.0;
}

/// <summary>The black, white and primary anchors of a set of <see cref="Mhc2Row"/>s.</summary>
public sealed record Mhc2Summary(Mhc2Row Black, Mhc2Row White, Mhc2Row[] Primaries);

/// <summary>An MHC2 tag with the matrix, curves and calibrated peak it was built from.</summary>
public sealed record Mhc2Payload(byte[] Tag, double[][] Matrix, double[][] Luts, double CalibratedPeak);

/// <summary>
/// The Windows HDR MHC2 calibration of the PGenerator+ ICC profile builder: the measured matrix and
/// post-PQ adjustment curves, the cLUT second pass, the closed-loop active-path refinements and the
/// checks that guard them. Every function mirrors its reference counterpart number for number.
/// </summary>
public static partial class WindowsHdrMhc2
{
    // ---- Constants ----

    /// <summary>Entries of a VCGT curve.</summary>
    public const int VcgtEntries = 1024;

    /// <summary>Entries of HDR MHC2 curves.</summary>
    public const int HdrLutEntries = 4096;

    /// <summary>Entries of SDR MHC2 curves.</summary>
    public const int SdrLutEntries = 256;

    /// <summary>Largest matrix-domain neutral gain an HDR MHC2 keeps before moving its scale into the curves.</summary>
    public const double NeutralHeadroom = 0.95;

    /// <summary>Curve step of a closed-loop feedback probe profile (4 codes of 1023).</summary>
    public const double CurveFeedbackDelta = 4.0 / 1023.0;

    /// <summary>Peak step of an MHC2 feedback probe profile.</summary>
    public const double PeakFeedbackDelta = 0.01;

    /// <summary>Neutral codes measured by the MHC2 curve feedback series.</summary>
    public static IReadOnlyList<int> CurveFeedbackCodes { get; } = [102, 153, 205, 256, 307, 358];

    /// <summary>Neutral codes measured by the cLUT curve feedback series.</summary>
    public static IReadOnlyList<int> ClutFeedbackCodes { get; } = [102, 153, 205, 256, 307, 358, 460, 563, 665, 716];

    /// <summary>Neutral codes the final MHC2 curve feedback uses.</summary>
    public static IReadOnlyList<int> MidbandFeedbackCodes { get; } = [102, 153, 205, 256, 307, 358, 460, 563];

    /// <summary>Provenance contract of the active-path response readings a final build requires.</summary>
    public const string ProfileResponseContract = "signed-independent-v1";

    /// <summary>Shadow chroma closer to D65 than this is treated as neutral.</summary>
    public const double ShadowChromaDeadband = 0.003;

    /// <summary>Lowest luminance of a grey-ladder row used as a borrowed chroma anchor.</summary>
    public const double BorrowedGreyMinNits = 0.08;

    /// <summary>Fraction of an output table's ceiling below which the peak remap leaves it alone.</summary>
    public const double PeakTableKnee = 0.97;

    public const string ActiveSentinelPrefix = "ICC MHC2 Active Sentinel ";
    public const string InstallSentinelPrefix = "ICC MHC2 Install Sentinel ";
    public const string FlushPrefix = "ICC MHC2 Flush ";

    /// <summary>Largest luminance disagreement between a probe block and the grey ladder.</summary>
    public const double ActiveLadderCentroidLimit = 0.15;

    /// <summary>Largest per-channel spread of the pair means inside one probe block.</summary>
    public const double ActiveProbeSpreadLimit = 0.10;

    private static double[] TargetUnit => ProfileWhite.Unit;

    // ---- Scalar maths (the reference's shared colour maths) ----

    /// <summary>ST 2084 decode of a signal limited to 0..1, in cd/m2.</summary>
    public static double PqToNits(double signal)
    {
        signal = Math.Max(0.0, signal);
        signal = Math.Min(1.0, signal);
        double power = Math.Pow(signal, 1.0 / TransferFunctions.PqM2);
        double denominator = TransferFunctions.PqC2 - TransferFunctions.PqC3 * power;
        denominator = Math.Max(denominator, 1e-12);
        double ratio = Math.Max(power - TransferFunctions.PqC1, 0.0) / denominator;
        return TransferFunctions.PqPeakNits * Math.Pow(ratio, 1.0 / TransferFunctions.PqM1);
    }

    /// <summary>ST 2084 encode of cd/m2; zero gives the curve's true value and the peak is not capped.</summary>
    public static double NitsToPq(double nits)
    {
        nits = Math.Max(0.0, nits);
        double powered = Math.Pow(nits / TransferFunctions.PqPeakNits, TransferFunctions.PqM1);
        return Math.Pow((TransferFunctions.PqC1 + TransferFunctions.PqC2 * powered) / (1.0 + TransferFunctions.PqC3 * powered), TransferFunctions.PqM2);
    }

    internal static double Clamp01(double value) => Math.Max(0.0, Math.Min(1.0, value));

    internal static double Smoothstep(double value)
    {
        value = Clamp01(value);
        return value * value * (3.0 - 2.0 * value);
    }

    /// <summary>Linear sample of a table spanning the unit interval.</summary>
    internal static double Sample(IReadOnlyList<double> table, double position)
    {
        double spot = Clamp01(position) * (table.Count - 1);
        int low = Math.Min(table.Count - 2, (int)spot);
        double fraction = spot - low;
        return table[low] * (1.0 - fraction) + table[low + 1] * fraction;
    }

    internal static double Median(IEnumerable<double> values)
    {
        var ordered = values.ToList();
        ordered.Sort();
        int middle = ordered.Count / 2;
        return ordered.Count % 2 == 1 ? ordered[middle] : 0.5 * (ordered[middle - 1] + ordered[middle]);
    }

    internal static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    internal static double[][] Identity3() => [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]];

    internal static double[][] MatMul(double[][] left, double[][] right)
    {
        var result = new double[3][];
        for (int row = 0; row < 3; row++)
        {
            result[row] = new double[3];
            for (int column = 0; column < 3; column++)
            {
                result[row][column] = left[row][0] * right[0][column] + left[row][1] * right[1][column] + left[row][2] * right[2][column];
            }
        }
        return result;
    }

    internal static double[] MatVec(double[][] matrix, IReadOnlyList<double> vector) =>
    [
        matrix[0][0] * vector[0] + matrix[0][1] * vector[1] + matrix[0][2] * vector[2],
        matrix[1][0] * vector[0] + matrix[1][1] * vector[1] + matrix[1][2] * vector[2],
        matrix[2][0] * vector[0] + matrix[2][1] * vector[1] + matrix[2][2] * vector[2],
    ];

    /// <summary>The adjugate inverse, or null when the determinant is below the tolerance.</summary>
    internal static double[][]? TryInverse(double[][] m, double tolerance)
    {
        double a = m[0][0], b = m[0][1], c = m[0][2], d = m[1][0], e = m[1][1], f = m[1][2], g = m[2][0], h = m[2][1], i = m[2][2];
        double determinant = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (Math.Abs(determinant) < tolerance) return null;
        return
        [
            [(e * i - f * h) / determinant, (c * h - b * i) / determinant, (b * f - c * e) / determinant],
            [(f * g - d * i) / determinant, (a * i - c * g) / determinant, (c * d - a * f) / determinant],
            [(d * h - e * g) / determinant, (b * g - a * h) / determinant, (a * e - b * d) / determinant],
        ];
    }

    /// <summary>The inverse with the measured-matrix tolerance.</summary>
    /// <exception cref="IccProfileException">The matrix is singular.</exception>
    internal static double[][] MatInv(double[][] m) => TryInverse(m, 1e-9) ?? throw new IccProfileException("Measured primary matrix is singular");

    internal static double[][] Scale(double[][] m, double scale) => m.Select(row => row.Select(v => v * scale).ToArray()).ToArray();

    internal static double[][] Copy(double[][] curves) => curves.Select(c => c.ToArray()).ToArray();

    private static double ChromaError(IReadOnlyList<double> xyz)
    {
        double total = xyz[0] + xyz[1] + xyz[2];
        if (total <= 1e-9) return double.PositiveInfinity;
        return Hypot(xyz[0] / total - ProfileWhite.XY.X, xyz[1] / total - ProfileWhite.XY.Y);
    }

    // ---- Measurement summary and matrices ----

    private static Mhc2Row Repeated(IReadOnlyList<Mhc2Row> rows, double r, double g, double b)
    {
        double[] target = [r, g, b];
        var exact = rows.Where(row => Math.Max(Math.Abs(row.Rgb[0] - r), Math.Max(Math.Abs(row.Rgb[1] - g), Math.Abs(row.Rgb[2] - b))) < 1e-9).ToList();
        if (exact.Count == 0)
        {
            double Distance(Mhc2Row row) => Math.Abs(row.Rgb[0] - target[0]) + Math.Abs(row.Rgb[1] - target[1]) + Math.Abs(row.Rgb[2] - target[2]);
            var closest = rows.MinBy(Distance)!;
            if (Distance(closest) > 0.02) throw new IccProfileException("Required black, white and primary measurements are missing");
            return closest;
        }
        var xyz = new double[3];
        for (int axis = 0; axis < 3; axis++)
        {
            var values = exact.Select(row => row.Xyz[axis]).ToList();
            values.Sort();
            if (values.Count >= 4) values = values.GetRange(1, values.Count - 2);
            double total = 0;
            foreach (var v in values) total += v;
            xyz[axis] = total / values.Count;
        }
        return exact[0] with { Xyz = xyz };
    }

    /// <summary>Black, white and the three primaries, repeated anchors robustly averaged.</summary>
    public static Mhc2Summary Summarize(IReadOnlyList<Mhc2Row> rows)
    {
        if (rows.Count == 0) throw new IccProfileException("Required black, white and primary measurements are missing");
        var black = Repeated(rows, 0, 0, 0);
        var white = Repeated(rows, 1, 1, 1);
        Mhc2Row[] primaries = [Repeated(rows, 1, 0, 0), Repeated(rows, 0, 1, 0), Repeated(rows, 0, 0, 1)];
        if (white.Xyz[1] <= black.Xyz[1]) throw new IccProfileException("Measured white must be brighter than measured black");
        if (primaries.Any(p => p.Xyz[1] <= black.Xyz[1])) throw new IccProfileException("Measured RGB primaries are invalid");
        return new Mhc2Summary(black, white, primaries);
    }

    /// <summary>RGB to XYZ of a set of primaries and a white chromaticity (white Y = 1).</summary>
    public static double[][] XyMatrix((double X, double Y)[] primaries, (double X, double Y) white)
    {
        var columns = primaries.Select(p => new[] { p.X / p.Y, 1.0, (1.0 - p.X - p.Y) / p.Y }).ToArray();
        var basis = new double[3][];
        for (int r = 0; r < 3; r++) basis[r] = [columns[0][r], columns[1][r], columns[2][r]];
        double[] whiteXyz = [white.X / white.Y, 1.0, (1.0 - white.X - white.Y) / white.Y];
        var inverse = MatInv(basis);
        var scales = new double[3];
        for (int r = 0; r < 3; r++) scales[r] = inverse[r][0] * whiteXyz[0] + inverse[r][1] * whiteXyz[1] + inverse[r][2] * whiteXyz[2];
        var result = new double[3][];
        for (int r = 0; r < 3; r++) result[r] = [basis[r][0] * scales[0], basis[r][1] * scales[1], basis[r][2] * scales[2]];
        return result;
    }

    /// <summary>The signal's RGB to XYZ: BT.2020 for Windows HDR, BT.709 for SDR.</summary>
    public static double[][] WireMatrix(bool hdr) => hdr
        ? XyMatrix([(0.708, 0.292), (0.170, 0.797), (0.131, 0.046)], (0.3127, 0.3290))
        : XyMatrix([(0.640, 0.330), (0.300, 0.600), (0.150, 0.060)], (0.3127, 0.3290));

    /// <summary>The display's black-subtracted primary matrix, columns scaled to the measured white.</summary>
    public static double[][] MeasuredPrimaryMatrix(Mhc2Summary s)
    {
        var black = s.Black.Xyz;
        double whiteY = s.White.Xyz[1] - black[1];
        var columns = s.Primaries.Select(p => Enumerable.Range(0, 3).Select(axis => p.Xyz[axis] - black[axis]).ToArray()).ToArray();
        var matrix = new double[3][];
        for (int r = 0; r < 3; r++) matrix[r] = [columns[0][r] / whiteY, columns[1][r] / whiteY, columns[2][r] / whiteY];
        var measuredWhite = Enumerable.Range(0, 3).Select(axis => (s.White.Xyz[axis] - black[axis]) / whiteY).ToArray();
        var inverse = MatInv(matrix);
        var scales = new double[3];
        for (int r = 0; r < 3; r++) scales[r] = inverse[r][0] * measuredWhite[0] + inverse[r][1] * measuredWhite[1] + inverse[r][2] * measuredWhite[2];
        var result = new double[3][];
        for (int r = 0; r < 3; r++) result[r] = [matrix[r][0] * scales[0], matrix[r][1] * scales[1], matrix[r][2] * scales[2]];
        return result;
    }

    /// <summary>The neutral-axis RGB gains of an XYZ adjustment matrix.</summary>
    public static double[] NeutralGains(double[][] adjustment, double[][] wire) =>
        MatVec(MatMul(MatInv(wire), MatMul(adjustment, wire)), [1.0, 1.0, 1.0]);

    /// <summary>First MHC2 entry used by Windows' exact maximum-code HDR path.</summary>
    public static int ExactWhiteStart(int entries) => Math.Max(1, Math.Min(entries - 1, (int)Math.Floor(253.0 * (entries - 1) / 255.0)));

    // ---- Calibration curves ----

    /// <summary>MHC2's neutral-axis behaviour as per-channel curves (VCGT form), non-decreasing.</summary>
    public static double[][] VcgtFromMhc2(double[][] matrix, double[][]? adjustmentLuts, double[][] wire, int entries = VcgtEntries, bool hdr = true)
    {
        var inverseWire = MatInv(wire);
        var curves = new double[3][];
        for (int c = 0; c < 3; c++) curves[c] = new double[entries];
        for (int index = 0; index < entries; index++)
        {
            double position = index / (double)(entries - 1);
            double linear = hdr ? PqToNits(position) / 10000.0 : Tpgc.Core.Color.TransferFunctions.SrgbDecodeBounded(position);
            var target = MatVec(inverseWire, MatVec(matrix, MatVec(wire, [linear, linear, linear])));
            for (int channel = 0; channel < 3; channel++)
            {
                double encoded = hdr ? NitsToPq(Math.Max(0.0, target[channel]) * 10000.0)
                    : Tpgc.Core.Color.TransferFunctions.SrgbEncodeBounded(target[channel]);
                if (adjustmentLuts is { Length: > 0 })
                {
                    var table = adjustmentLuts[channel];
                    double spot = Clamp01(encoded) * (table.Length - 1);
                    int low = Math.Min(table.Length - 2, (int)spot);
                    double fraction = spot - low;
                    encoded = table[low] * (1.0 - fraction) + table[low + 1] * fraction;
                }
                curves[channel][index] = Clamp01(encoded);
            }
        }
        for (int channel = 0; channel < 3; channel++)
        {
            double previous = 0.0;
            for (int index = 0; index < entries; index++)
            {
                previous = Math.Max(previous, curves[channel][index]);
                curves[channel][index] = previous;
            }
        }
        return curves;
    }

    /// <summary>Inverts one calibration curve: panel device value to profile value.</summary>
    public static double CalibrationToProfileValue(IReadOnlyList<double> curve, double device)
    {
        int entries = curve.Count;
        if (device <= curve[0]) return 0.0;
        if (device >= curve[entries - 1]) return 1.0;
        int low = 0, high = entries - 1;
        while (low < high - 1)
        {
            int middle = (low + high) / 2;
            if (curve[middle] <= device) low = middle; else high = middle;
        }
        double step = curve[high] - curve[low];
        double fraction = step <= 0 ? 0.0 : (device - curve[low]) / step;
        return (low + fraction) / (entries - 1.0);
    }

    /// <summary>Re-expresses rows in the calibrated domain (each device value through the inverse curve).</summary>
    public static List<Mhc2Row> ApplyCalibrationToRows(IReadOnlyList<Mhc2Row> rows, double[][] curves) =>
        rows.Select(row => row.WithRgb([
            CalibrationToProfileValue(curves[0], row.Rgb[0]),
            CalibrationToProfileValue(curves[1], row.Rgb[1]),
            CalibrationToProfileValue(curves[2], row.Rgb[2])])).ToList();

    /// <summary>The trim guard: the largest deviation from identity at 15, 30, 45 and 55 percent.</summary>
    public static double TrimDeviation(double[][] curves)
    {
        double deviation = 0;
        foreach (var curve in curves)
        {
            int entries = curve.Length;
            foreach (var x in new[] { 0.15, 0.30, 0.45, 0.55 }) deviation = Math.Max(deviation, Math.Abs(curve[(int)(x * (entries - 1))] - x));
        }
        return deviation;
    }

    internal static double[][] IdentityCurves(int entries) =>
        Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, entries).Select(i => i / (double)(entries - 1)).ToArray()).ToArray();

    // ---- Channel responses ----

    /// <summary>Pool-adjacent-violators fit of (code, response) samples, normalized to the peak.</summary>
    public static List<(double Code, double Response)> IsotonicChannelSamples(IReadOnlyList<(double Code, double Response)> samples)
    {
        var blocks = new List<(int Start, int End, double Total, double Weight)>();
        for (int index = 0; index < samples.Count; index++)
        {
            blocks.Add((index, index, samples[index].Response, 1.0));
            while (blocks.Count >= 2 && blocks[^2].Total / blocks[^2].Weight > blocks[^1].Total / blocks[^1].Weight)
            {
                var right = blocks[^1];
                var left = blocks[^2];
                blocks.RemoveRange(blocks.Count - 2, 2);
                blocks.Add((left.Start, right.End, left.Total + right.Total, left.Weight + right.Weight));
            }
        }
        var fitted = new double[samples.Count];
        foreach (var (start, end, total, weight) in blocks)
        {
            // Not capped at 1: where white is brighter than red, green and blue together the neutral
            // responses run above it, and the division by the peak below brings the top to 1.
            double value = Math.Max(0.0, total / weight);
            for (int index = start; index <= end; index++) fitted[index] = value;
        }
        double peak = fitted[^1];
        if (peak <= 1e-6) throw new IccProfileException("Measured channel response has no usable range");
        return samples.Select((s, i) => (s.Code, fitted[i] / peak)).ToList();
    }

    /// <summary>One channel's ramp (other channels at most 0.002) projected on its primary axis.</summary>
    public static List<(double Code, double Response)> MonotonicChannelSamples(IReadOnlyList<Mhc2Row> rows, Mhc2Row black, Mhc2Row primary, int channel)
    {
        var axis = Enumerable.Range(0, 3).Select(i => primary.Xyz[i] - black.Xyz[i]).ToArray();
        double denominator = axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2];
        if (denominator <= 1e-12) throw new IccProfileException("Measured channel response is invalid");
        var samples = new List<(double Code, double Response)>();
        foreach (var row in rows)
        {
            bool other = false;
            for (int i = 0; i < 3; i++) if (i != channel && row.Rgb[i] > 0.002) other = true;
            if (other) continue;
            var vector = Enumerable.Range(0, 3).Select(i => row.Xyz[i] - black.Xyz[i]).ToArray();
            double response = (vector[0] * axis[0] + vector[1] * axis[1] + vector[2] * axis[2]) / denominator;
            samples.Add((row.Rgb[channel], Clamp01(response)));
        }
        samples = samples.OrderBy(s => s.Code).ToList();
        var merged = new List<(double Code, double Response)>();
        foreach (var (code, response) in samples)
        {
            if (merged.Count > 0 && Math.Abs(code - merged[^1].Code) < 1e-7) merged[^1] = (code, (merged[^1].Response + response) * 0.5);
            else merged.Add((code, response));
        }
        if (merged.Count < 5 || merged[0].Code > 0.002 || merged[^1].Code < 0.998) throw new IccProfileException("SDR MHC2 calibration requires black-to-primary channel ramps");
        return IsotonicChannelSamples(merged);
    }

    /// <summary>Each channel's simultaneous response on the neutral axis, solved against the measured primaries.</summary>
    public static List<(double Code, double Response)>[] NeutralChannelSamples(IReadOnlyList<Mhc2Row> rows, Mhc2Row black, Mhc2Row[] primaries)
    {
        var blackXyz = black.Xyz;
        var axes = new double[3][];
        for (int r = 0; r < 3; r++) axes[r] = [primaries[0].Xyz[r] - blackXyz[r], primaries[1].Xyz[r] - blackXyz[r], primaries[2].Xyz[r] - blackXyz[r]];
        var inverse = MatInv(axes);
        var samples = new List<(double Code, double Response)>[] { [], [], [] };
        foreach (var row in rows)
        {
            var rgb = row.Rgb;
            if (Math.Max(rgb[0], Math.Max(rgb[1], rgb[2])) - Math.Min(rgb[0], Math.Min(rgb[1], rgb[2])) > 0.002) continue;
            var responses = MatVec(inverse, [row.Xyz[0] - blackXyz[0], row.Xyz[1] - blackXyz[1], row.Xyz[2] - blackXyz[2]]);
            double code = (rgb[0] + rgb[1] + rgb[2]) / 3.0;
            for (int channel = 0; channel < 3; channel++) samples[channel].Add((code, Math.Max(0.0, responses[channel])));
        }
        var result = new List<(double Code, double Response)>[3];
        for (int channel = 0; channel < 3; channel++)
        {
            // Stable sort by code, as the reference's list sort.
            var sorted = samples[channel].OrderBy(s => s.Code).ToList();
            if (sorted.Count < 5 || sorted[0].Code > 0.002 || sorted[^1].Code < 0.998) throw new IccProfileException("SDR MHC2 calibration requires black-to-white neutral ramps");
            result[channel] = IsotonicChannelSamples(sorted);
        }
        return result;
    }

    /// <summary>The code giving a response on a fitted curve, clamped to the fitted range first.</summary>
    public static double InvertChannelResponse(IReadOnlyList<(double Code, double Response)> samples, double target)
    {
        target = Math.Min(target, samples[^1].Response);
        if (target <= samples[0].Response) return samples[0].Code;
        for (int index = 1; index < samples.Count; index++)
        {
            var (x0, y0) = samples[index - 1];
            var (x1, y1) = samples[index];
            if (target <= y1 + 1e-12)
            {
                if (y1 <= y0 + 1e-12) return x0;
                double fraction = (target - y0) / (y1 - y0);
                return x0 + fraction * (x1 - x0);
            }
        }
        return samples[^1].Code;
    }

    /// <summary>Samples a normalized channel-response fit at a code.</summary>
    public static double SampleChannelResponse(IReadOnlyList<(double Code, double Response)> samples, double position)
    {
        position = Clamp01(position);
        if (position <= samples[0].Code) return samples[0].Response;
        for (int index = 1; index < samples.Count; index++)
        {
            var (x0, y0) = samples[index - 1];
            var (x1, y1) = samples[index];
            if (position <= x1)
            {
                double fraction = x1 <= x0 ? 0.0 : (position - x0) / (x1 - x0);
                return y0 + fraction * (y1 - y0);
            }
        }
        return samples[^1].Response;
    }

    /// <summary>Pools adjacent curve reversals, values limited to 0..1.</summary>
    public static double[] IsotonicCurve(IReadOnlyList<double> values)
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
            double value = Clamp01(total / weight);
            for (int index = start; index <= end; index++) fitted[index] = value;
        }
        return fitted;
    }

    /// <summary>The drive above which the measured neutral ramp gains no light (1 when it keeps rising).</summary>
    public static double NeutralPlateauCode(IReadOnlyList<Mhc2Row> rows)
    {
        var samples = rows.Where(r => r.IsNeutral).Select(r => (Code: r.Code, Y: r.Xyz[1])).ToList();
        double peak = samples.Count == 0 ? 0.0 : samples.Max(s => s.Y);
        if (peak <= 0.0) return 1.0;
        return samples.Where(s => s.Y >= peak * 0.998).Min(s => s.Code);
    }

    // ---- Validation of the readings ----

    /// <summary>Rejects a characterization whose neutral ramp crossed HDR presentation states.</summary>
    /// <exception cref="IccProfileException">The ramp has a single large local jump.</exception>
    public static void ValidateHdrNeutralResponseContinuity(IReadOnlyList<Mhc2Row> rows)
    {
        var grouped = new Dictionary<double, List<double>>();
        var order = new List<double>();
        foreach (var row in rows)
        {
            if (!row.IsNeutral) continue;
            double code = row.Code;
            if (code < 0.03 || code > 0.76) continue;
            double key = Math.Round(code, 6, MidpointRounding.ToEven);
            if (!grouped.TryGetValue(key, out var list)) { grouped[key] = list = []; order.Add(key); }
            list.Add(row.Xyz[1]);
        }
        var samples = order.Select(code => (Code: code, Y: Median(grouped[code]))).OrderBy(s => s.Code).ThenBy(s => s.Y).ToList();
        if (samples.Count < 16) return;
        double peak = rows.Max(r => r.Xyz[1]);
        var intervals = new List<(double Code0, double Code1, double Y0, double Y1, double Rise, double Gain)>();
        for (int index = 1; index < samples.Count; index++)
        {
            var (code0, y0) = samples[index - 1];
            var (code1, y1) = samples[index];
            if (code1 - code0 <= 1e-6 || code1 > 0.75) continue;
            double expected = PqToNits(code1) - PqToNits(code0);
            double rise = Math.Max(0.0, y1 - y0);
            if (expected <= 1e-9) continue;
            intervals.Add((code0, code1, y0, y1, rise, rise / expected));
        }
        for (int index = 0; index < intervals.Count; index++)
        {
            var neighbours = new List<double>();
            for (int other = Math.Max(0, index - 2); other < Math.Min(intervals.Count, index + 3); other++)
            {
                if (other != index && intervals[other].Gain > 1e-6) neighbours.Add(intervals[other].Gain);
            }
            if (neighbours.Count < 2) continue;
            neighbours.Sort();
            double local = neighbours[neighbours.Count / 2];
            double material = Math.Max(0.05, peak * 0.002);
            var interval = intervals[index];
            if (interval.Rise >= material && interval.Gain > 5.0 * local)
            {
                throw new IccProfileException(string.Create(CultureInfo.InvariantCulture,
                    $"HDR characterization changed presentation response near {interval.Code1 * 100.0:0.0}% input ({interval.Y0:0.000} to {interval.Y1:0.000} cd/m2). Keep Patch Companion on the target display in composed fullscreen mode and repeat the measurements."));
            }
        }
    }

    /// <summary>Requires at least four neutral active-path anchors below 5% drive.</summary>
    public static void ValidateActiveShadowCoverage(IReadOnlyList<Mhc2Row> rows)
    {
        var codes = rows.Where(r => r.IsNeutral && r.Code > 0.0 && r.Code <= 0.05)
            .Select(r => Math.Round(r.Code, 6, MidpointRounding.ToEven)).Distinct().Count();
        if (codes < 4)
        {
            throw new IccProfileException("Separate Windows MHC2 measurements need at least four neutral anchors below 5% device drive so shadow luminance is measured instead of extrapolated");
        }
    }

    /// <summary>True for a measurement-protocol row (active or install sentinel, or flush) that no fit may use.</summary>
    public static bool IsSentinelName(string? name)
    {
        name ??= "";
        return name.StartsWith(ActiveSentinelPrefix, StringComparison.Ordinal)
            || name.StartsWith(InstallSentinelPrefix, StringComparison.Ordinal)
            || name.StartsWith(FlushPrefix, StringComparison.Ordinal);
    }

    /// <summary>The four readings of the final MHC2 feedback profile variants.</summary>
    public static IReadOnlySet<string> FinalFeedbackNames { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "ICC MHC2 Final Feedback Base", "ICC MHC2 Final Feedback R+", "ICC MHC2 Final Feedback G+", "ICC MHC2 Final Feedback B+",
    };

    /// <summary>True for a reading of a temporary finished-profile variant (final feedback, MHC2 or cLUT curve feedback).</summary>
    public static bool IsProfileResponseFeedbackName(string? name)
    {
        name ??= "";
        return FinalFeedbackNames.Contains(name)
            || name.StartsWith("ICC MHC2 Curve Feedback ", StringComparison.Ordinal)
            || name.StartsWith("ICC cLUT Curve Feedback ", StringComparison.Ordinal);
    }

    private static readonly Regex ShadowProbe = new(@"^ICC MHC2 Shadow Jacobian (\d+) ([RGB])([+-])$", RegexOptions.CultureInvariant);

    /// <summary>Checks that the active-path probe pairs and neutral ramp have consistent luminance.</summary>
    public static void ValidateActiveResponseCoherence(IReadOnlyList<Mhc2Row> rows)
    {
        var groups = ShadowProbeGroups(rows);
        foreach (var code in groups.Keys.OrderBy(k => k))
        {
            var probes = groups[code];
            if (!CompleteShadowProbes(probes)) continue;
            var pairMeans = "RGB".Select(ch => 0.5 * (probes[ch + "-"].Xyz[1] + probes[ch + "+"].Xyz[1])).ToArray();
            double centroid = (pairMeans[0] + pairMeans[1] + pairMeans[2]) / 3.0;
            if (centroid <= 0) throw new IccProfileException(string.Create(CultureInfo.InvariantCulture, $"Active Windows path shadow probes at neutral code {code} returned no light; remeasure the active path"));
            double spread = (pairMeans.Max() - pairMeans.Min()) / centroid;
            if (spread > ActiveProbeSpreadLimit)
            {
                throw new IccProfileException(string.Create(CultureInfo.InvariantCulture,
                    $"Windows HDR shadow readings at neutral code {code} had a {spread * 100:0.0}% spread (limit {ActiveProbeSpreadLimit * 100:0}%). The red, green and blue probe pairs averaged {pairMeans[0]:0.0000}, {pairMeans[1]:0.0000} and {pairMeans[2]:0.0000} cd/m². The build stopped before saving a profile. Repeat the Windows HDR measurements."));
            }
            double normalized = code / (double)probes["R+"].InputMax;
            var ladder = rows.Where(r => r.IsNeutral && Math.Abs(r.Code - normalized) <= 0.0005 && !ShadowProbe.IsMatch(r.Name)).Select(r => r.Xyz[1]).ToList();
            if (ladder.Count == 0) continue;
            double ladderY = Median(ladder);
            if (ladderY <= 0) throw new IccProfileException(string.Create(CultureInfo.InvariantCulture, $"Active Windows path neutral code {code} measured no light in the grey ladder; remeasure the active path"));
            double ratio = centroid / ladderY;
            double difference = Math.Max(ratio, 1.0 / ratio) - 1.0;
            if (difference > ActiveLadderCentroidLimit)
            {
                throw new IccProfileException(string.Create(CultureInfo.InvariantCulture,
                    $"Windows HDR readings at neutral code {code} differed by {difference * 100:0.0}% (limit {ActiveLadderCentroidLimit * 100:0}%). The grey ramp measured {ladderY:0.0000} cd/m² and the shadow probes averaged {centroid:0.0000} cd/m². The build stopped before saving a profile. Repeat the Windows HDR measurements."));
            }
        }
    }

    // ---- The first-pass HDR MHC2 ----

    /// <summary>Inverts the measured neutral response in the post-PQ MHC2 stage.</summary>
    public static double[][] HdrAdjustmentLuts(IReadOnlyList<Mhc2Row> rows, Mhc2Summary s, int entries, double[][] wire, double[][] adjustment, bool holdPlateau = true)
    {
        var channelSamples = NeutralChannelSamples(rows, s.Black, s.Primaries);
        double blackNits = Math.Max(0.0, s.Black.Xyz[1]);
        double peakNits = Math.Max(s.White.Xyz[1], blackNits + 0.0001);
        double span = peakNits - blackNits;
        var gains = NeutralGains(adjustment, wire);
        double maximumGain = gains.Max();
        if (gains.Min() <= 1e-6 || maximumGain <= 1e-6) throw new IccProfileException("HDR MHC2 calibration matrix has an invalid neutral response");
        double ceiling = holdPlateau ? NeutralPlateauCode(rows) : 1.0;
        var limits = gains.Select(g => g / maximumGain).ToArray();
        var luts = new double[3][];
        for (int c = 0; c < 3; c++) luts[c] = new double[entries];
        var held = new double[3];
        bool clamped = false;
        for (int index = 0; index < entries; index++)
        {
            double encoded = index / (double)(entries - 1);
            double neutral = Clamp01((PqToNits(encoded) - blackNits) / span);
            if (!clamped)
            {
                var values = new double[3];
                for (int channel = 0; channel < 3; channel++) values[channel] = InvertChannelResponse(channelSamples[channel], Math.Min(neutral, limits[channel]));
                if (values.Max() > ceiling) clamped = true;
                else for (int channel = 0; channel < 3; channel++) held[channel] = Math.Max(held[channel], Clamp01(values[channel]));
            }
            for (int channel = 0; channel < 3; channel++) luts[channel][index] = held[channel];
        }
        foreach (var values in luts) values[0] = 0.0;
        return luts;
    }

    /// <summary>Moves a uniform HDR matrix scale into its curves without changing the represented correction.</summary>
    public static (double[][] Adjustment, double[][] Luts, double Scale) WithNeutralHeadroom(double[][] adjustment, double[][] luts, double[][] wire, double headroom = NeutralHeadroom)
    {
        var gains = NeutralGains(adjustment, wire);
        double maximumGain = gains.Max();
        if (gains.Min() <= 1e-6 || maximumGain <= 1e-6) throw new IccProfileException("HDR MHC2 calibration matrix has an invalid neutral response");
        if (maximumGain <= headroom) return (adjustment, luts, 1.0);
        double scale = headroom / maximumGain;
        var scaled = Scale(adjustment, scale);
        var remapped = new double[3][];
        for (int c = 0; c < luts.Length; c++)
        {
            var curve = luts[c];
            var values = new double[curve.Length];
            double previous = 0.0;
            for (int index = 0; index < curve.Length; index++)
            {
                double position = index / (double)(curve.Length - 1);
                double source = NitsToPq(Math.Min(10000.0, PqToNits(position) / scale));
                double value = Math.Max(previous, Clamp01(Sample(curve, source)));
                values[index] = value;
                previous = value;
            }
            values[0] = curve[0];
            remapped[c] = values;
        }
        return (scaled, remapped, scale);
    }

    /// <summary>
    /// The Windows HDR MHC2 payload: the measured white-point matrix (identity without calibration),
    /// the adjustment curves (measured, overridden or identity) and the calibrated peak.
    /// </summary>
    public static Mhc2Payload Payload(Mhc2Summary s, IReadOnlyList<Mhc2Row> rows, bool applyCalibration = true,
        double[][]? lutsOverride = null, bool hdrNeutralHeadroom = false, double? calibratedPeakOverride = null)
    {
        var black = s.Black.Xyz;
        var white = s.White.Xyz;
        var wire = WireMatrix(hdr: true);
        var adjustment = applyCalibration ? MatMul(wire, MatInv(MeasuredPrimaryMatrix(s))) : Identity3();
        if (applyCalibration && ProfileWhite.XY != Tpgc.Core.Color.Illuminants.D65)
            adjustment = MatMul(adjustment, ProfileWhite.Rows(true));
        double calibratedPeak = Math.Max(white[1], black[1] + 0.0001);
        var gains = NeutralGains(adjustment, wire);
        if (applyCalibration)
        {
            double maximumGain = gains.Max();
            if (gains.Min() <= 1e-6 || maximumGain <= 1e-6) throw new IccProfileException("HDR MHC2 calibration matrix has an invalid neutral response");
            calibratedPeak = black[1] + (white[1] - black[1]) / maximumGain;
        }
        if (calibratedPeakOverride is { } over)
        {
            if (!double.IsFinite(over)) throw new IccProfileException("calibrated peak override is not finite");
            calibratedPeak = Math.Min(calibratedPeak, Math.Max(black[1] + 0.0001, over));
        }
        const int entries = HdrLutEntries;
        double[][] luts;
        if (lutsOverride is not null)
        {
            if (lutsOverride.Length != 3 || lutsOverride.Any(c => c.Length != entries)) throw new IccProfileException("MHC2 adjustment curve override has an invalid size");
            luts = lutsOverride;
        }
        else if (!applyCalibration) luts = IdentityCurves(entries);
        else luts = HdrAdjustmentLuts(rows, s, entries, wire, adjustment);
        if (applyCalibration && hdrNeutralHeadroom) (adjustment, luts, _) = WithNeutralHeadroom(adjustment, luts, wire);
        double minLuminance = Math.Max(0.0, black[1]);
        double peakLuminance = Math.Max(calibratedPeak, minLuminance + 0.0001);
        return new Mhc2Payload(BuildTag(minLuminance, peakLuminance, adjustment, luts), adjustment, luts, calibratedPeak);
    }

    /// <summary>The MHC2 tag bytes.</summary>
    /// <exception cref="IccProfileException">A value is outside the s15Fixed16 range.</exception>
    public static byte[] BuildTag(double minLuminance, double peakLuminance, double[][] matrix, double[][] luts)
    {
        foreach (var v in luts.SelectMany(c => c).Concat(matrix.SelectMany(r => r)).Append(minLuminance).Append(peakLuminance))
        {
            if (!(v > -32768 && v < 32768)) throw new IccProfileException("MHC2 matrix value is outside the supported range");
        }
        var m = new double[3, 3];
        for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) m[r, c] = matrix[r][c];
        return IccFile.Mhc2Tag(minLuminance, peakLuminance, m, luts);
    }

    /// <summary>The private association tag (pGAs) naming the Windows display association, or null.</summary>
    public static byte[]? AssociationTag(string profileType) => profileType is "windows-sdr" or "windows-hdr"
        ? [.. "text"u8, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(profileType), 0]
        : null;

    /// <summary>The private calibration-contract tag (pGCm) telling fine-tune where the calibration lives.</summary>
    public static byte[] CalibrationContractTag(string profileType, string calibrationMode, IccModel model, bool independentMhc2 = false)
    {
        string contract = profileType == "windows-hdr" && calibrationMode == "profile" && model.IsClut
            ? independentMhc2 ? "mhc2-common-tone+b2a-shapers" : "mhc2+b2a-shapers"
            : calibrationMode;
        return [.. "text"u8, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(contract), 0];
    }

    // ---- MHC2 tag access ----

    private static double S15(byte[] data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset)) / 65536.0;

    /// <summary>The 3x3 matrix of an MHC2 tag.</summary>
    public static double[][] Mhc2Matrix(byte[] tag)
    {
        int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(20));
        var matrix = new double[3][];
        for (int r = 0; r < 3; r++) matrix[r] = [S15(tag, offset + r * 16), S15(tag, offset + r * 16 + 4), S15(tag, offset + r * 16 + 8)];
        return matrix;
    }
}
