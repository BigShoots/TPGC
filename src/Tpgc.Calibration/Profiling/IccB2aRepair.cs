using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Tpgc.Calibration.Profiling;

/// <summary>
/// Repairs the top of an HDR display profile's BToA tables from its own characterization: from the
/// rolloff knee up, the one-cell neutral corridor follows the measured neutral wire-code curve (or
/// the supplied calibration curves), so highlight requests never leave the measured range. The
/// profile bytes are edited in place, as the PGenerator+ corridor repair tool does.
/// </summary>
public static class IccB2aRepair
{
    private const double Enc = 32768.0 / 65535.0;
    private const double Knee = 0.70;
    private static readonly double[] D50 = [0.9642, 1.0, 0.8249];

    /// <summary>The data format fields and rows of a CGATS text (the line after BEGIN_DATA_FORMAT is the format).</summary>
    public static (string[] Format, List<string[]> Rows) ParseTi3(string text)
    {
        string[]? format = null;
        var rows = new List<string[]>();
        bool inData = false, takeFormat = false;
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("BEGIN_DATA_FORMAT", StringComparison.Ordinal)) { takeFormat = true; continue; }
            if (takeFormat) { format = Split(line); takeFormat = false; continue; }
            if (line.Trim() == "BEGIN_DATA") { inData = true; continue; }
            if (line.Trim() == "END_DATA") { inData = false; continue; }
            if (inData && Split(line).Length > 0) rows.Add(Split(line));
        }
        return (format ?? [], rows);

        static string[] Split(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The measured neutral curve (percent code, Y), its peak, the plateau code in percent and the primary luma weights (null without full-drive primaries).</summary>
    public static (List<(double P, double Y)> Curve, double YMax, double PlateauPct, double[]? LumaWeights) Analyse(string[] format, List<string[]> rows)
    {
        int Index(string field)
        {
            int i = Array.IndexOf(format, field);
            if (i < 0) throw new IccProfileException($"BToA corridor repair failed: {field} is not in the characterization");
            return i;
        }
        int ri = Index("RGB_R"), gi = Index("RGB_G"), bi = Index("RGB_B"), xi = Index("XYZ_X"), yi = Index("XYZ_Y"), zi = Index("XYZ_Z");
        static double F(string[] r, int i) => double.Parse(r[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        var neutral = rows.Where(r => Math.Abs(F(r, ri) - F(r, gi)) < 0.01 && Math.Abs(F(r, gi) - F(r, bi)) < 0.01)
            .Select(r => (P: F(r, ri), Y: F(r, yi))).OrderBy(p => p.P).ThenBy(p => p.Y).ToList();
        var curve = new List<(double P, double Y)>();
        foreach (var (p, y) in neutral)
        {
            if (curve.Count > 0 && Math.Abs(p - curve[^1].P) < 1e-6) { curve[^1] = (p, Math.Max(curve[^1].Y, y)); continue; }
            curve.Add((p, y));
        }
        if (curve.Count == 0) throw new IccProfileException("BToA corridor repair failed: the characterization has no neutral rows");
        for (int i = 1; i < curve.Count; i++) curve[i] = (curve[i].P, Math.Max(curve[i].Y, curve[i - 1].Y));
        double ymax = curve.Max(c => c.Y);
        double plateau = curve.First(c => c.Y >= 0.995 * ymax).P;

        var primaries = new double[3][];
        var channels = new[] { (ri, new[] { gi, bi }), (gi, new[] { ri, bi }), (bi, new[] { ri, gi }) };
        for (int c = 0; c < 3; c++)
        {
            var (idx, others) = channels[c];
            var pure = rows.Where(r => F(r, idx) > 0.5 && others.All(o => F(r, o) < 0.01)).OrderBy(r => F(r, idx)).ToList();
            if (pure.Count == 0) return (curve, ymax, plateau, null);
            primaries[c] = [F(pure[^1], xi), F(pure[^1], yi), F(pure[^1], zi)];
        }
        double[][] m = [[primaries[0][0], primaries[1][0], primaries[2][0]], [primaries[0][1], primaries[1][1], primaries[2][1]], [primaries[0][2], primaries[1][2], primaries[2][2]]];
        double determinant = m[0][0] * (m[1][1] * m[2][2] - m[1][2] * m[2][1]) - m[0][1] * (m[1][0] * m[2][2] - m[1][2] * m[2][0]) + m[0][2] * (m[1][0] * m[2][1] - m[1][1] * m[2][0]);
        if (determinant == 0) throw new IccProfileException("BToA corridor repair failed: the measured primaries are singular");
        double sum = m[1][0] + m[1][1] + m[1][2];
        return (curve, ymax, plateau, [m[1][0] / sum, m[1][1] / sum, m[1][2] / sum]);
    }

    private static double SampleCurve(IReadOnlyList<double> table, double position)
    {
        double spot = Math.Max(0.0, Math.Min(1.0, position)) * (table.Count - 1);
        int low = Math.Min(table.Count - 2, (int)spot);
        double fraction = spot - low;
        return table[low] * (1.0 - fraction) + table[low + 1] * fraction;
    }

    /// <summary>"luma" when the panel plateaus far below where its calibration still climbs, otherwise "simple".</summary>
    public static string ChooseAnchorMode(double[][]? calibration, double plateauPct)
    {
        if (calibration is null) return "simple";
        double top = calibration.Max(c => c[^1]);
        double atPlateau = calibration.Max(c => SampleCurve(c, plateauPct / 100.0));
        return top - atPlateau > 0.10 ? "luma" : "simple";
    }

    /// <summary>
    /// Repairs a profile. <paramref name="ti3Text"/> is the raw characterization, or null for the
    /// profile's embedded targ tag; <paramref name="calibration"/> are the composed curves, or null.
    /// </summary>
    /// <exception cref="IccProfileException">The characterization cannot be read or has no measured white.</exception>
    public static byte[] Repair(byte[] profile, string? ti3Text = null, double[][]? calibration = null)
    {
        var d = profile.ToArray();
        int count = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(128));
        var tags = new Dictionary<string, (int Offset, int Size)>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string signature = Encoding.Latin1.GetString(d, 132 + i * 12, 4);
            tags[signature] = ((int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(136 + i * 12)), (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(140 + i * 12)));
        }
        if (ti3Text is null)
        {
            if (!tags.TryGetValue("targ", out var targ)) throw new IccProfileException("BToA corridor repair failed: the profile has no embedded characterization");
            ti3Text = Encoding.Latin1.GetString(d, targ.Offset + 8, targ.Size - 8);
        }
        var (format, rows) = ParseTi3(ti3Text);
        var (curve, ymax, plateauPct, lumaWeights) = Analyse(format, rows);
        int ri = Array.IndexOf(format, "RGB_R"), gi = Array.IndexOf(format, "RGB_G"), bi = Array.IndexOf(format, "RGB_B");
        bool hasWhite = rows.Any(r => double.Parse(r[ri], CultureInfo.InvariantCulture) == 100 && double.Parse(r[gi], CultureInfo.InvariantCulture) == 100 && double.Parse(r[bi], CultureInfo.InvariantCulture) == 100);
        if (!hasWhite) throw new IccProfileException("BToA corridor repair failed: the characterization has no full white row");
        if (calibration is not null && !(calibration.Length == 3 && calibration.All(c => c.Length >= 2))) calibration = null;
        RepairTables(d, tags, curve, ymax, plateauPct, calibration, lumaWeights);
        return d;
    }

    private static void RepairTables(byte[] d, Dictionary<string, (int Offset, int Size)> tags, List<(double P, double Y)> curve, double ymax, double plateauPct,
        double[][]? cal, double[]? lumaWeights)
    {
        string anchorMode = ChooseAnchorMode(cal, plateauPct);
        double? shoulderAnchor = null;
        if (tags.TryGetValue("MHC2", out var mhc2) && mhc2.Size >= 36)
        {
            long entries = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(mhc2.Offset + 8));
            if (entries >= 2)
            {
                long endpointStart = Math.Max(1, Math.Min(entries - 1, 253 * (entries - 1) / 255));
                shoulderAnchor = (endpointStart - 1) / (double)(entries - 1);
            }
        }
        var luma = lumaWeights ?? [0.2627, 0.6780, 0.0593];

        double MeasuredLum(double codePct)
        {
            if (codePct <= curve[0].P) return curve[0].Y;
            for (int i = 1; i < curve.Count; i++)
            {
                if (curve[i].P >= codePct)
                {
                    var (p0, y0) = curve[i - 1];
                    var (p1, y1) = curve[i];
                    double t = p1 == p0 ? 0.0 : (codePct - p0) / (p1 - p0);
                    return y0 + t * (y1 - y0);
                }
            }
            return curve[^1].Y;
        }
        int Be16(int p) => (d[p] << 8) | d[p + 1];
        void WriteBe16(int p, double v)
        {
            int value = (int)Math.Max(0, Math.Min(65535, Math.Round(v, MidpointRounding.ToEven)));
            d[p] = (byte)(value >> 8);
            d[p + 1] = (byte)(value & 0xFF);
        }
        double TInvert(int @base, int entries, double target)
        {
            int lo = 0, hi = entries - 1;
            double loV = Be16(@base) / 65535.0, hiV = Be16(@base + (entries - 1) * 2) / 65535.0;
            if (target <= loV) return 0.0;
            if (target >= hiV) return 1.0;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                double mv = Be16(@base + mid * 2) / 65535.0;
                if (mv <= target) { lo = mid; loV = mv; }
                else { hi = mid; hiV = mv; }
            }
            double fr = hiV == loV ? 0.0 : (target - loV) / (hiV - loV);
            return (lo + fr) / (entries - 1);
        }
        double CodeForY(double yRel)
        {
            double target = Math.Min(yRel, 1.0) * ymax;
            if (target >= 0.995 * ymax) return plateauPct / 100.0;
            for (int i = 1; i < curve.Count; i++)
            {
                if (curve[i].Y >= target)
                {
                    var (p0, y0) = curve[i - 1];
                    var (p1, y1) = curve[i];
                    double fr = y1 == y0 ? 0.0 : (target - y0) / (y1 - y0);
                    return (p0 + fr * (p1 - p0)) / 100.0;
                }
            }
            return plateauPct / 100.0;
        }

        foreach (var tag in new[] { "B2A0", "B2A1" })
        {
            if (!tags.TryGetValue(tag, out var location)) continue;
            int o = location.Offset;
            int grid = d[o + 10];
            int ine = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(o + 48)), oute = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(o + 50));
            int inoff = o + 52, clutoff = inoff + 3 * ine * 2, outoff = clutoff + grid * grid * grid * 3 * 2;
            double plateauDev = plateauPct / 100.0;
            double AxisNode(int ch, double rel)
            {
                double enc = Math.Min(1.0, Math.Max(0.0, rel * Enc));
                double v = enc * (ine - 1);
                int lo = Math.Min((int)v, ine - 2);
                double fr = v - lo;
                int @base = inoff + ch * ine * 2;
                double t = (Be16(@base + lo * 2) * (1 - fr) + Be16(@base + (lo + 1) * 2) * fr) / 65535.0;
                return t * (grid - 1);
            }
            for (int j = 0; j < grid; j++)
            {
                double yRel = TInvert(inoff + 1 * ine * 2, ine, j / (double)(grid - 1)) / Enc;
                if (yRel < Knee) continue;
                double? vCal = null;
                if (cal is not null && anchorMode == "simple")
                {
                    if (yRel < 0.995) vCal = CodeForY(Math.Min(yRel, 1.0));
                    else if (shoulderAnchor is not null) vCal = shoulderAnchor;
                    else vCal = 1.0;
                }
                else if (cal is not null)
                {
                    double targetY = Math.Min(Math.Min(yRel, 1.0) * ymax, 0.995 * ymax);
                    double lo = 0.0, hi = 1.0;
                    for (int iteration = 0; iteration < 28; iteration++)
                    {
                        double mid = 0.5 * (lo + hi);
                        double lum = 0.0;
                        for (int ch = 0; ch < 3; ch++) lum += luma[ch] * MeasuredLum(SampleCurve(cal[ch], mid) * 100.0);
                        if (lum < targetY) lo = mid; else hi = mid;
                    }
                    vCal = 0.5 * (lo + hi);
                }
                double CorridorCode(int ch)
                {
                    double @base = yRel < 1.0 ? CodeForY(Math.Min(yRel, 1.0)) : plateauDev;
                    return cal is not null ? SampleCurve(cal[ch], vCal!.Value) : @base;
                }
                var wnode = Enumerable.Range(0, 3).Select(ch => TInvert(outoff + ch * oute * 2, oute, CorridorCode(ch))).ToArray();
                double fx = AxisNode(0, D50[0] * Math.Min(yRel, 1.9));
                double fz = AxisNode(2, D50[2] * Math.Min(yRel, 1.9));
                const int span = 2;
                for (int i = Math.Max(0, (int)fx - span); i < Math.Min(grid, (int)fx + span + 2); i++)
                {
                    for (int k = Math.Max(0, (int)fz - span); k < Math.Min(grid, (int)fz + span + 2); k++)
                    {
                        int nodeBase = clutoff + ((i * grid + j) * grid + k) * 3 * 2;
                        for (int ch = 0; ch < 3; ch++) WriteBe16(nodeBase + ch * 2, wnode[ch] * 65535.0);
                    }
                }
            }
        }
    }
}
