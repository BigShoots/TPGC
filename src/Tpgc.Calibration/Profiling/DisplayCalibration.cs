using System.Globalization;
using System.Text;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Profiling;

/// <summary>Per-channel calibration curves and the MHC2 correction built from profiling readings.</summary>
public sealed record CalibrationCurves
{
    /// <summary>Red, green and blue curves: device value for each profile value, evenly sampled.</summary>
    public required double[][] Curves { get; init; }

    /// <summary>True when the measured response gave unusable curves and identity curves were kept.</summary>
    public bool FellBackToIdentity { get; init; }

    /// <summary>Gain of each channel on the neutral axis that brings white to the target white.</summary>
    public required double[] NeutralGains { get; init; }

    /// <summary>Luminance of the calibrated white in cd/m2.</summary>
    public double CalibratedWhite { get; init; }
}

/// <summary>An MHC2 correction: XYZ matrix, adjustment curves and luminance.</summary>
public sealed record Mhc2Correction(double[,] Matrix, double[][] Curves, double MinLuminance, double PeakLuminance);

/// <summary>
/// Builds the calibration that VCGT, applycal and MHC2 carry: a white-point correction to the target white from the
/// measured primaries, and per-channel curves that give the neutral axis the target response.
/// </summary>
public static class DisplayCalibration
{
    /// <summary>Entries of a VCGT curve.</summary>
    public const int VcgtEntries = 1024;

    /// <summary>Entries of SDR MHC2 curves.</summary>
    public const int Mhc2SdrEntries = 256;

    /// <summary>Entries of HDR MHC2 curves.</summary>
    public const int Mhc2HdrEntries = 4096;

    /// <summary>Linear RGB to XYZ of the signal: BT.709 for SDR, BT.2020 for HDR (white Y = 1).</summary>
    public static Matrix3 WireMatrix(bool hdr) => (hdr ? RgbColorSpace.Bt2020 : RgbColorSpace.Bt709).DerivedRgbToXyz;

    private static Matrix3 Inverse(Matrix3 m) => m.Inverse(1e-9) ?? throw new IccProfileException("Measured primary matrix is singular");

    /// <summary>
    /// The display's own RGB to XYZ matrix from black-subtracted primaries, relative to white
    /// (white Y = 1), with the columns scaled so they add up to the measured white.
    /// </summary>
    public static Matrix3 PhysicalMatrix(MeasurementSummary s)
    {
        double wy = s.White.Y - s.Black.Y;
        double C(ProfileRow p, int axis) => (p.Xyz(axis) - s.Black.Xyz(axis)) / wy;
        var m = new Matrix3(
            C(s.Red, 0), C(s.Green, 0), C(s.Blue, 0),
            C(s.Red, 1), C(s.Green, 1), C(s.Blue, 1),
            C(s.Red, 2), C(s.Green, 2), C(s.Blue, 2));
        var white = Enumerable.Range(0, 3).Select(a => (s.White.Xyz(a) - s.Black.Xyz(a)) / wy).ToArray();
        var scale = Inverse(m).Transform(white[0], white[1], white[2]);
        return new Matrix3(
            m.M00 * scale.A, m.M01 * scale.B, m.M02 * scale.C,
            m.M10 * scale.A, m.M11 * scale.B, m.M12 * scale.C,
            m.M20 * scale.A, m.M21 * scale.B, m.M22 * scale.C);
    }

    /// <summary>
    /// The XYZ correction matrix (signal primaries and D65 white from the display's own) and the
    /// neutral-axis channel gains it implies. For SDR the matrix is scaled so no channel needs more
    /// than full drive for white.
    /// </summary>
    public static (Matrix3 Adjustment, double[] Gains, double CalibratedWhite) WhiteCorrection(MeasurementSummary s, bool hdr)
    {
        var wire = WireMatrix(hdr);
        var physical = PhysicalMatrix(s);
        var adjustment = wire * Inverse(physical) * ProfileWhite.Adaptation(hdr);
        var g = Inverse(wire).Multiply(adjustment).Multiply(wire).Transform(1, 1, 1);
        var gains = new[] { g.A, g.B, g.C };
        double max = gains.Max();
        if (gains.Min() <= 1e-6 || max <= 1e-6) throw new IccProfileException("The calibration matrix has an invalid neutral response");
        double calibratedWhite = Math.Max(s.White.Y, s.Black.Y + 0.0001);
        if (max > 1)
        {
            double scale = 1 / max;
            adjustment = new Matrix3(
                adjustment.M00 * scale, adjustment.M01 * scale, adjustment.M02 * scale,
                adjustment.M10 * scale, adjustment.M11 * scale, adjustment.M12 * scale,
                adjustment.M20 * scale, adjustment.M21 * scale, adjustment.M22 * scale);
            gains = gains.Select(v => v * scale).ToArray();
            calibratedWhite = s.Black.Y + scale * (s.White.Y - s.Black.Y);
        }
        return (adjustment, gains, calibratedWhite);
    }

    /// <summary>
    /// The SDR target response as linear light above black (0 at black, 1 at white) for a signal
    /// value: sRGB, power 2.2 or 2.4, or BT.1886 with the measured black.
    /// </summary>
    public static double TargetLinear(double value, string transfer, double blackRatio = 0)
    {
        value = Math.Clamp(value, 0, 1);
        blackRatio = Math.Clamp(blackRatio, 0, 0.999);
        double absolute = transfer switch
        {
            "gamma22" => Math.Pow(value, 2.2),
            "gamma24" => Math.Pow(value, 2.4),
            "bt1886" => Bt1886(value, blackRatio),
            _ => TransferFunctions.SrgbDecodeBounded(value),
        };
        return Math.Clamp((absolute - blackRatio) / Math.Max(1e-9, 1 - blackRatio), 0, 1);

        static double Bt1886(double v, double black)
        {
            const double gamma = 2.4;
            double root = Math.Pow(black, 1 / gamma);
            double span = Math.Max(1e-9, 1 - root);
            return Math.Pow(span, gamma) * Math.Pow(v + root / span, gamma);
        }
    }

    /// <summary>
    /// Each channel's response along the neutral axis, from the grey readings solved against the
    /// measured primaries: (signal, response) pairs, non-decreasing, response 1 at white.
    /// </summary>
    /// <exception cref="IccProfileException">The readings have no grey ramp from black to white.</exception>
    public static List<(double Signal, double Response)>[] NeutralChannelResponse(IReadOnlyList<ProfileRow> rows, MeasurementSummary s)
    {
        var black = s.Black;
        double A(ProfileRow p, int axis) => p.Xyz(axis) - black.Xyz(axis);
        var axes = new Matrix3(
            A(s.Red, 0), A(s.Green, 0), A(s.Blue, 0),
            A(s.Red, 1), A(s.Green, 1), A(s.Blue, 1),
            A(s.Red, 2), A(s.Green, 2), A(s.Blue, 2));
        var inverse = Inverse(axes);
        var samples = new List<(double, double)>[] { [], [], [] };
        foreach (var row in rows)
        {
            if (Math.Max(row.R, Math.Max(row.G, row.B)) - Math.Min(row.R, Math.Min(row.G, row.B)) > 0.002) continue;
            var r = inverse.Transform(A(row, 0), A(row, 1), A(row, 2));
            double signal = (row.R + row.G + row.B) / 3;
            samples[0].Add((signal, Math.Max(0, r.A)));
            samples[1].Add((signal, Math.Max(0, r.B)));
            samples[2].Add((signal, Math.Max(0, r.C)));
        }
        var result = new List<(double, double)>[3];
        for (int c = 0; c < 3; c++)
        {
            var sorted = samples[c].OrderBy(p => p.Item1).ToList();
            if (sorted.Count < 5 || sorted[0].Item1 > 0.002 || sorted[^1].Item1 < 0.998)
            {
                throw new IccProfileException("Calibration requires a grey ramp from black to white (increase the grey axis steps)");
            }
            result[c] = Isotonic(sorted);
        }
        return result;
    }

    /// <summary>
    /// Fits a non-decreasing response by pooling adjacent violators, so one noisy reading near black
    /// does not become a permanent step, then scales it to 1 at the top.
    /// </summary>
    public static List<(double Signal, double Response)> Isotonic(IReadOnlyList<(double Signal, double Response)> samples)
    {
        var blocks = new List<(int Start, int End, double Sum, double Weight)>();
        for (int i = 0; i < samples.Count; i++)
        {
            blocks.Add((i, i, samples[i].Response, 1));
            while (blocks.Count >= 2 && blocks[^2].Sum / blocks[^2].Weight > blocks[^1].Sum / blocks[^1].Weight)
            {
                var right = blocks[^1];
                var left = blocks[^2];
                blocks.RemoveRange(blocks.Count - 2, 2);
                blocks.Add((left.Start, right.End, left.Sum + right.Sum, left.Weight + right.Weight));
            }
        }
        var fitted = new double[samples.Count];
        foreach (var (start, end, sum, weight) in blocks)
        {
            double value = Math.Clamp(sum / weight, 0, 1e9);
            for (int i = start; i <= end; i++) fitted[i] = value;
        }
        double peak = fitted[^1];
        if (!(peak > 1e-6)) throw new IccProfileException("Measured channel response has no usable range");
        return samples.Select((p, i) => (p.Signal, Math.Min(1, fitted[i] / peak))).ToList();
    }

    /// <summary>The signal that gives a response on a fitted curve, by linear interpolation.</summary>
    public static double Invert(IReadOnlyList<(double Signal, double Response)> samples, double target)
    {
        target = Math.Min(target, samples[^1].Response);
        if (target <= samples[0].Response) return samples[0].Signal;
        for (int i = 1; i < samples.Count; i++)
        {
            var (x0, y0) = samples[i - 1];
            var (x1, y1) = samples[i];
            if (target <= y1 + 1e-12)
            {
                if (y1 <= y0 + 1e-12) return x0;
                return x0 + (target - y0) / (y1 - y0) * (x1 - x0);
            }
        }
        return samples[^1].Signal;
    }

    /// <summary>
    /// SDR calibration curves for VCGT or applycal: on the neutral axis each channel is driven so grey
    /// lands on the target white with the target response. Curves that stray far from identity in the mid tones
    /// (more than 0.08) mean the readings could not be inverted, and identity curves are kept instead.
    /// </summary>
    public static CalibrationCurves SdrCurves(IReadOnlyList<ProfileRow> rows, MeasurementSummary s, string transfer, int entries = VcgtEntries)
    {
        var (_, gains, calibratedWhite) = WhiteCorrection(s, hdr: false);
        var response = NeutralChannelResponse(rows, s);
        double blackRatio = s.Black.Y / Math.Max(s.White.Y, 1e-9);
        var curves = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            curves[c] = new double[entries];
            double previous = 0;
            for (int i = 0; i < entries; i++)
            {
                double v = i / (double)(entries - 1);
                double value = Invert(response[c], gains[c] * TargetLinear(v, transfer, blackRatio));
                previous = Math.Max(previous, Math.Clamp(value, 0, 1));
                curves[c][i] = previous;
            }
        }
        double deviation = curves.Max(curve => new[] { 0.15, 0.30, 0.45, 0.55 }.Max(x => Math.Abs(curve[(int)(x * (entries - 1))] - x)));
        if (deviation > 0.08)
        {
            return new CalibrationCurves { Curves = Identity(entries), FellBackToIdentity = true, NeutralGains = gains, CalibratedWhite = calibratedWhite };
        }
        return new CalibrationCurves { Curves = curves, NeutralGains = gains, CalibratedWhite = calibratedWhite };
    }

    /// <summary>Three identity curves.</summary>
    public static double[][] Identity(int entries) =>
        Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, entries).Select(i => i / (double)(entries - 1)).ToArray()).ToArray();

    /// <summary>The profile value whose calibrated output is <paramref name="device"/>: the inverse of a curve.</summary>
    public static double InverseCurve(double[] curve, double device)
    {
        if (device <= curve[0]) return 0;
        if (device >= curve[^1]) return 1;
        int low = 0, high = curve.Length - 1;
        while (low < high - 1)
        {
            int mid = (low + high) / 2;
            if (curve[mid] <= device) low = mid; else high = mid;
        }
        double step = curve[high] - curve[low];
        double fraction = step <= 0 ? 0 : (device - curve[low]) / step;
        return (low + fraction) / (curve.Length - 1.0);
    }

    /// <summary>
    /// Re-expresses readings for the calibrated device: with the curves loaded a profile value v sends
    /// curve(v) to the panel, so each reading's device value becomes the inverse of the curve.
    /// </summary>
    public static List<ProfileRow> ApplyToRows(IReadOnlyList<ProfileRow> rows, double[][] curves) =>
        rows.Select(r => r with { R = InverseCurve(curves[0], r.R), G = InverseCurve(curves[1], r.G), B = InverseCurve(curves[2], r.B) }).ToList();

    /// <summary>An ArgyllCMS .cal file of the curves, for applycal.</summary>
    public static string CalFile(double[][] curves, DateTime? created = null)
    {
        int entries = curves.Min(c => c.Length);
        var text = new StringBuilder();
        text.Append("CAL\n\nDESCRIPTOR \"Argyll Device Calibration Curves\"\nORIGINATOR \"TPGC\"\n");
        text.Append("CREATED \"").Append((created ?? DateTime.Now).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)).Append("\"\n");
        text.Append("DEVICE_CLASS \"DISPLAY\"\nCOLOR_REP \"RGB\"\n\nNUMBER_OF_FIELDS 4\nBEGIN_DATA_FORMAT\nRGB_I RGB_R RGB_G RGB_B\nEND_DATA_FORMAT\n\n");
        text.Append("NUMBER_OF_SETS ").Append(entries.ToString(CultureInfo.InvariantCulture)).Append("\nBEGIN_DATA\n");
        for (int i = 0; i < entries; i++)
        {
            double p = i / (double)(entries - 1);
            text.Append(string.Create(CultureInfo.InvariantCulture, $"{p:0.0000000000} {curves[0][i]:0.0000000000} {curves[1][i]:0.0000000000} {curves[2][i]:0.0000000000}\n"));
        }
        text.Append("END_DATA\n");
        return text.ToString();
    }

    /// <summary>
    /// The SDR MHC2 correction: the white-point matrix plus per-channel curves (indexed by the
    /// sRGB-encoded matrix output) that give the neutral axis the target response.
    /// </summary>
    public static Mhc2Correction SdrMhc2(IReadOnlyList<ProfileRow> rows, MeasurementSummary s, string transfer)
    {
        var (adjustment, gains, calibratedWhite) = WhiteCorrection(s, hdr: false);
        var response = NeutralChannelResponse(rows, s);
        double blackRatio = s.Black.Y / Math.Max(s.White.Y, 1e-9);
        var curves = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            curves[c] = new double[Mhc2SdrEntries];
            double previous = 0;
            for (int i = 0; i < Mhc2SdrEntries; i++)
            {
                double input = i / (double)(Mhc2SdrEntries - 1);
                double linear = TransferFunctions.SrgbDecodeBounded(input);
                double target = linear <= gains[c]
                    ? gains[c] * TargetLinear(TransferFunctions.SrgbEncodeBounded(linear / gains[c]), transfer, blackRatio)
                    : linear;
                previous = Math.Max(previous, Math.Clamp(Invert(response[c], target), 0, 1));
                curves[c][i] = previous;
            }
            curves[c][0] = 0;
            curves[c][^1] = 1;
        }
        return new Mhc2Correction(ToArray(adjustment), curves, Math.Max(0, s.Black.Y), Math.Max(calibratedWhite, s.Black.Y + 0.0001));
    }

    /// <summary>An identity MHC2 correction that only carries the measured luminance.</summary>
    public static Mhc2Correction IdentityMhc2(MeasurementSummary s, bool hdr, double? peakLuminance = null) =>
        new(ToArray(Matrix3.Identity), Identity(hdr ? Mhc2HdrEntries : Mhc2SdrEntries), Math.Max(0, s.Black.Y),
            Math.Max(peakLuminance ?? s.White.Y, s.Black.Y + 0.0001));

    private static double[,] ToArray(Matrix3 m) => new double[,] { { m.M00, m.M01, m.M02 }, { m.M10, m.M11, m.M12 }, { m.M20, m.M21, m.M22 } };

    /// <summary>
    /// Checks an MHC2 tag as written: matrix and luminance survive the fixed-point encoding, the curves
    /// rise from 0 to 1. Returns the report, or null when the tag does not decode.
    /// </summary>
    public static Mhc2Check? CheckMhc2(byte[] tag, Mhc2Correction expected)
    {
        if (IccFile.ReadMhc2(tag) is not { } read) return null;
        double matrixError = 0;
        for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) matrixError = Math.Max(matrixError, Math.Abs(read.Matrix[r, c] - expected.Matrix[r, c]));
        bool monotonic = read.Curves.All(curve => curve.Zip(curve.Skip(1)).All(p => p.Second >= p.First - 1e-9));
        bool ends = read.Curves.All(curve => Math.Abs(curve[0]) < 1e-4 && Math.Abs(curve[^1] - 1) < 1e-4);
        bool identity = expected.Matrix[0, 0] == 1 && expected.Matrix[1, 1] == 1 && expected.Matrix[2, 2] == 1
            && expected.Matrix[0, 1] == 0 && expected.Matrix[0, 2] == 0 && expected.Matrix[1, 0] == 0 && expected.Matrix[1, 2] == 0 && expected.Matrix[2, 0] == 0 && expected.Matrix[2, 1] == 0;
        bool passed = matrixError < 1e-4 && monotonic && ends && Math.Abs(read.Peak - expected.PeakLuminance) < 0.01;
        return new Mhc2Check
        {
            Status = passed ? "passed" : "failed",
            MatrixRoundTripMaxError = matrixError,
            CurveEntries = read.Curves[0].Length,
            Curves = identity ? "identity" : monotonic ? "monotonic" : "not monotonic",
            MetadataWhiteLuminanceNits = read.Peak,
            PeakLuminanceNits = expected.PeakLuminance,
            MinLuminanceNits = read.Min,
        };
    }
}

/// <summary>The MHC2 self-check shown in the profile report.</summary>
public sealed record Mhc2Check
{
    public string Status { get; init; } = "";
    public double MatrixRoundTripMaxError { get; init; }
    /// <summary>The scalar of the matrix round trip (Windows HDR builds only).</summary>
    public double? MatrixScale { get; init; }
    /// <summary>"measured correction" or "none" (Windows HDR builds only).</summary>
    public string? Calibration { get; init; }
    public int CurveEntries { get; init; }
    public string Curves { get; init; } = "";
    public double MetadataWhiteLuminanceNits { get; init; }
    public double PeakLuminanceNits { get; init; }
    public double MinLuminanceNits { get; init; }
}
