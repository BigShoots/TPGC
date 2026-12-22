using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Profiling;

/// <summary>An ICC lut16 (mft2) RGB to RGB or XYZ table: matrix, input tables, cLUT and output tables.</summary>
public sealed class Mft2Table
{
    private Mft2Table(byte[] data, int grid, int inputEntries, int outputEntries)
    {
        Data = data;
        Grid = grid;
        InputEntries = inputEntries;
        OutputEntries = outputEntries;
        ClutStart = 52 + 3 * inputEntries * 2;
        ClutValues = grid * grid * grid * 3;
        OutputStart = ClutStart + ClutValues * 2;
        Matrix = new double[9];
        for (int i = 0; i < 9; i++) Matrix[i] = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(12 + i * 4)) / 65536.0;
        Input = new double[3][];
        Output = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            Input[c] = ReadTable(52 + c * inputEntries * 2, inputEntries);
            Output[c] = ReadTable(OutputStart + c * outputEntries * 2, outputEntries);
        }
    }

    public byte[] Data { get; }
    public int Grid { get; }
    public int InputEntries { get; }
    public int OutputEntries { get; }
    public int ClutStart { get; }
    public int ClutValues { get; }
    public int OutputStart { get; }
    public double[] Matrix { get; }
    public double[][] Input { get; }
    public double[][] Output { get; }

    private double[]? _clut;

    /// <summary>The cLUT values as fractions, red slowest and blue fastest.</summary>
    public double[] Clut => _clut ??= ReadTable(ClutStart, ClutValues);

    private double[] ReadTable(int offset, int count)
    {
        var values = new double[count];
        for (int i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(offset + i * 2)) / 65535.0;
        return values;
    }

    /// <summary>The cLUT value at an index, read from the original bytes.</summary>
    public double ClutAt(int index) => BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(ClutStart + index * 2)) / 65535.0;

    /// <summary>Parses a three-in, three-out mft2 tag. Null when it is not one; <paramref name="truncated"/> is set when only the size is wrong.</summary>
    public static Mft2Table? TryParse(byte[]? data, out bool truncated)
    {
        truncated = false;
        if (data is null || data.Length < 52 || data[0] != 'm' || data[1] != 'f' || data[2] != 't' || data[3] != '2') return null;
        int inputChannels = data[8], outputChannels = data[9], grid = data[10];
        int inputEntries = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(48));
        int outputEntries = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(50));
        if (inputChannels != 3 || outputChannels != 3 || grid < 2) return null;
        int clutStart = 52 + 3 * inputEntries * 2;
        int outputStart = clutStart + grid * grid * grid * 3 * 2;
        if (outputStart + 3 * outputEntries * 2 > data.Length)
        {
            truncated = true;
            return null;
        }
        return new Mft2Table(data, grid, inputEntries, outputEntries);
    }

    /// <summary>Writes a fraction as a rounded, clamped big-endian u16.</summary>
    public static void WriteU16(byte[] target, int offset, double value)
    {
        if (double.IsNaN(value)) throw new IccProfileException("non-finite value reached u16 quantisation");
        double rounded = Math.Round(value * 65535.0, MidpointRounding.ToEven);
        BinaryPrimitives.WriteUInt16BigEndian(target.AsSpan(offset), (ushort)Math.Max(0, Math.Min(65535, rounded)));
    }

    /// <summary>Trilinear cLUT sample.</summary>
    public static double[] SampleTrilinear(double[] table, int grid, IReadOnlyList<double> coordinates)
    {
        var positions = new double[3];
        var lows = new int[3];
        var fractions = new double[3];
        for (int c = 0; c < 3; c++)
        {
            positions[c] = Math.Max(0.0, Math.Min(1.0, coordinates[c])) * (grid - 1);
            lows[c] = Math.Min(grid - 2, (int)positions[c]);
            fractions[c] = positions[c] - lows[c];
        }
        var result = new double[3];
        for (int red = 0; red < 2; red++)
        {
            double rw = red == 1 ? fractions[0] : 1.0 - fractions[0];
            for (int green = 0; green < 2; green++)
            {
                double gw = green == 1 ? fractions[1] : 1.0 - fractions[1];
                for (int blue = 0; blue < 2; blue++)
                {
                    double bw = blue == 1 ? fractions[2] : 1.0 - fractions[2];
                    double weight = rw * gw * bw;
                    int node = ((lows[0] + red) * grid * grid + (lows[1] + green) * grid + lows[2] + blue) * 3;
                    for (int c = 0; c < 3; c++) result[c] += table[node + c] * weight;
                }
            }
        }
        return result;
    }

    /// <summary>Tetrahedral cLUT sample, as ArgyllCMS interpolates.</summary>
    public static double[] SampleTetrahedral(double[] table, int grid, IReadOnlyList<double> coordinates)
    {
        var lows = new int[3];
        var f = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double position = Math.Max(0.0, Math.Min(1.0, coordinates[c])) * (grid - 1);
            lows[c] = Math.Min(grid - 2, (int)position);
            f[c] = position - lows[c];
        }
        int Node(int r, int g, int b) => ((lows[0] + r) * grid * grid + (lows[1] + g) * grid + lows[2] + b) * 3;
        double red = f[0], green = f[1], blue = f[2];
        int first = Node(0, 0, 0), last = Node(1, 1, 1);
        int m0, m1;
        double w0, w1, w2;
        if (red >= green)
        {
            if (green >= blue) { m0 = Node(1, 0, 0); m1 = Node(1, 1, 0); w0 = red; w1 = green; w2 = blue; }
            else if (red >= blue) { m0 = Node(1, 0, 0); m1 = Node(1, 0, 1); w0 = red; w1 = blue; w2 = green; }
            else { m0 = Node(0, 0, 1); m1 = Node(1, 0, 1); w0 = blue; w1 = red; w2 = green; }
        }
        else
        {
            if (red >= blue) { m0 = Node(0, 1, 0); m1 = Node(1, 1, 0); w0 = green; w1 = red; w2 = blue; }
            else if (green >= blue) { m0 = Node(0, 1, 0); m1 = Node(0, 1, 1); w0 = green; w1 = blue; w2 = red; }
            else { m0 = Node(0, 0, 1); m1 = Node(0, 1, 1); w0 = blue; w1 = green; w2 = red; }
        }
        var result = new double[3];
        for (int c = 0; c < 3; c++)
        {
            result[c] = table[first + c] + w0 * (table[m0 + c] - table[first + c]) + w1 * (table[m1 + c] - table[m0 + c]) + w2 * (table[last + c] - table[m1 + c]);
        }
        return result;
    }
}

/// <summary>The B2A and MHC2 tag work of the Windows HDR calibration.</summary>
public static partial class WindowsHdrMhc2
{
    /// <summary>The lut16 XYZ encoding scale.</summary>
    internal const double XyzToMft = 65536.0 / (2.0 * 65535.0);

    internal static readonly double[] IccD50 = [0.9642, 1.0, 0.8249];
    internal static readonly double[] D65White = [0.9504559, 1.0, 1.0890578];

    private static readonly double[][] Bradford = [[0.8951, 0.2664, -0.1614], [-0.7502, 1.7135, 0.0367], [0.0389, -0.0685, 1.0296]];
    private static readonly double[][] BradfordInverse =
    [
        [0.9869929054667123, -0.14705425642099013, 0.15996265166373122],
        [0.43230526972339456, 0.5183602715367776, 0.0492912282128556],
        [-0.008528664575177328, 0.04004282165408487, 0.9684866957875501],
    ];

    private static readonly double[][] Bt2020Xyz = [[0.6369580, 0.1446169, 0.1688810], [0.2627002, 0.6779981, 0.0593017], [0.0, 0.0280727, 1.0609851]];

    /// <summary>The Bradford XYZ adaptation matrix between two whites.</summary>
    /// <exception cref="IccProfileException">The source white is degenerate.</exception>
    public static double[][] BradfordAdaptation(IReadOnlyList<double> source, IReadOnlyList<double> destination)
    {
        var sourceCone = MatVec(Bradford, source);
        var destinationCone = MatVec(Bradford, destination);
        if (sourceCone.Min(Math.Abs) <= 1e-12) throw new IccProfileException("Measured profile white cannot be chromatically adapted");
        var scale = new double[3][];
        for (int r = 0; r < 3; r++)
        {
            scale[r] = new double[3];
            scale[r][r] = destinationCone[r] / sourceCone[r];
        }
        return MatMul(BradfordInverse, MatMul(scale, Bradford));
    }

    /// <summary>Inverts a normalized monotonic table with linear interpolation (input limited to 0..1).</summary>
    public static double InvertTable(IReadOnlyList<double> table, double value)
    {
        value = Clamp01(value);
        if (value <= table[0]) return 0.0;
        if (value >= table[^1]) return 1.0;
        int low = 0, high = table.Count - 1;
        while (low < high - 1)
        {
            int middle = (low + high) / 2;
            if (table[middle] <= value) low = middle; else high = middle;
        }
        double step = table[high] - table[low];
        double fraction = step <= 0 ? 0.0 : (value - table[low]) / step;
        return (low + fraction) / (table.Count - 1.0);
    }

    private static double? LumiNits(byte[] profile)
    {
        var lumi = IccFile.TagMap(profile).GetValueOrDefault("lumi");
        if (lumi is null || lumi.Length < 20 || lumi[0] != 'X' || lumi[1] != 'Y' || lumi[2] != 'Z' || lumi[3] != ' ') return null;
        return BinaryPrimitives.ReadInt32BigEndian(lumi.AsSpan(12)) / 65536.0;
    }

    /// <summary>Raw device RGB to relative PCS XYZ through A2B0 (tetrahedral, as ArgyllCMS).</summary>
    public static Func<double[], double[]> A2bEvaluator(byte[] profile)
    {
        var table = Mft2Table.TryParse(IccFile.TagMap(profile).GetValueOrDefault("A2B0"), out bool truncated);
        if (truncated) throw new IccProfileException("ICC A2B0 table is truncated");
        if (table is null) throw new IccProfileException("Measured HDR calibration requires an mft2 A2B0 transform");
        var clut = table.Clut;
        var m = table.Matrix;
        return rgb =>
        {
            var shaped = new double[3];
            for (int c = 0; c < 3; c++) shaped[c] = Sample(table.Input[c], rgb[c]);
            double[] transformed =
            [
                m[0] * shaped[0] + m[1] * shaped[1] + m[2] * shaped[2],
                m[3] * shaped[0] + m[4] * shaped[1] + m[5] * shaped[2],
                m[6] * shaped[0] + m[7] * shaped[1] + m[8] * shaped[2],
            ];
            var encoded = Mft2Table.SampleTetrahedral(clut, table.Grid, transformed);
            return [Sample(table.Output[0], encoded[0]) / XyzToMft, Sample(table.Output[1], encoded[1]) / XyzToMft, Sample(table.Output[2], encoded[2]) / XyzToMft];
        };
    }

    /// <summary>Relative PCS XYZ to device RGB through B2A0 (matrix, input tables, trilinear cLUT, output tables).</summary>
    public static Func<double[], double[]> B2aEvaluator(byte[] profile)
    {
        var table = Mft2Table.TryParse(IccFile.TagMap(profile).GetValueOrDefault("B2A0"), out bool truncated);
        if (truncated) throw new IccProfileException("ICC B2A0 table is truncated");
        if (table is null) throw new IccProfileException("Windows HDR cLUT matching requires an mft2 B2A0 transform");
        var clut = table.Clut;
        var m = table.Matrix;
        return xyz =>
        {
            double[] mapped =
            [
                m[0] * xyz[0] + m[1] * xyz[1] + m[2] * xyz[2],
                m[3] * xyz[0] + m[4] * xyz[1] + m[5] * xyz[2],
                m[6] * xyz[0] + m[7] * xyz[1] + m[8] * xyz[2],
            ];
            var shaped = new double[3];
            for (int c = 0; c < 3; c++) shaped[c] = Sample(table.Input[c], mapped[c] * XyzToMft);
            var encoded = Mft2Table.SampleTrilinear(clut, table.Grid, shaped);
            return [Sample(table.Output[0], encoded[0]), Sample(table.Output[1], encoded[1]), Sample(table.Output[2], encoded[2])];
        };
    }

    /// <summary>HDR source RGB (PQ codes) through the profile's B2A relative to its lumi white.</summary>
    public static Func<double[], double[]> B2aSourceEvaluator(byte[] profile)
    {
        double? white = LumiNits(profile);
        if (white is null) throw new IccProfileException("Windows HDR cLUT matching requires profile luminance metadata");
        if (white <= 0.0) throw new IccProfileException("Windows HDR cLUT matching requires positive profile luminance");
        double whiteNits = white.Value;
        var b2a = B2aEvaluator(profile);
        var adaptation = BradfordAdaptation(D65White, IccD50);
        return codes =>
        {
            var linear = codes.Select(c => PqToNits(Clamp01(c)) / whiteNits).ToArray();
            return b2a(MatVec(adaptation, MatVec(Bt2020Xyz, linear)));
        };
    }

    private static readonly Regex NeutralJacobian = new(@"^ICC Neutral Jacobian ([0-9]{4}) ([RGB])([+-])$", RegexOptions.CultureInvariant);

    /// <summary>The measured best neutral peak drive: the peak candidate or refine reading nearest D65.</summary>
    public static (double Error, double[] Drive)? MeasuredPeakDrive(IReadOnlyList<Mhc2Row> rows)
    {
        (double, double[])? best = null;
        foreach (var row in rows)
        {
            if (!(PeakCandidate.IsMatch(row.Name) || PeakRefine.IsMatch(row.Name))) continue;
            if (row.Xyz is not { Length: > 0 } || row.Rgb is not { Length: 3 }) continue;
            double total = row.Xyz.Sum();
            if (total <= 1e-9) continue;
            double error = Hypot(row.Xyz[0] / total - ProfileWhite.XY.X, row.Xyz[1] / total - ProfileWhite.XY.Y);
            if (best is null || error < best.Value.Item1) best = (error, row.Rgb.Select(Clamp01).ToArray());
        }
        return best;
    }

    /// <summary>The "ICC MHC2 Active Grey" ladder as (code fraction, nits), non-decreasing, or null below nine codes.</summary>
    public static List<(double Code, double Y)>? GreyLadder(IReadOnlyList<Mhc2Row> rows)
    {
        var grouped = new SortedDictionary<int, List<double>>();
        foreach (var row in rows)
        {
            var match = ActiveGrey.Match(row.Name);
            if (!match.Success || row.Xyz is not { Length: > 0 }) continue;
            int code = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!grouped.TryGetValue(code, out var list)) grouped[code] = list = [];
            list.Add(row.Xyz[1]);
        }
        var ladder = new List<(double, double)>();
        double previous = 0.0;
        foreach (var (code, values) in grouped)
        {
            previous = Math.Max(previous, Median(values));
            ladder.Add((code / 1023.0, previous));
        }
        return ladder.Count >= 9 ? ladder : null;
    }

    /// <summary>
    /// The common-mode shift (source code, output shift) from the profile's own one-sided probe
    /// response, or null. Without a label the cLUT feedback rows are preferred over the MHC2 ones.
    /// </summary>
    public static List<(double Code, double Shift)>? ProbeLuminanceShifts(IReadOnlyList<Mhc2Row> rows, string? label = null, IReadOnlyList<int>? codes = null)
    {
        var byName = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Xyz is not { Length: > 0 }) continue;
            double measured = row.Xyz[1];
            if (!double.IsFinite(measured) || measured <= 0.0) continue;
            if (!byName.TryGetValue(row.Name, out var list)) byName[row.Name] = list = [];
            list.Add(measured);
        }
        const double probeCodes = CurveFeedbackDelta * 1023.0;

        List<(double, double)> Collect(string collectLabel, IReadOnlyList<int> collectCodes)
        {
            var points = new List<(double, double)>();
            foreach (var code in collectCodes)
            {
                if (byName.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"{collectLabel} Base {code}")) is not { Count: > 0 } baseValues) continue;
                double baseY = Median(baseValues);
                double plus = 0.0, minus = 0.0, symmetric = 0.0;
                bool complete = true;
                foreach (var channel in "RGB")
                {
                    var plusValues = byName.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"{collectLabel} {channel}+ {code}"));
                    var minusValues = byName.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"{collectLabel} {channel}- {code}"));
                    if (plusValues is not { Count: > 0 } || minusValues is not { Count: > 0 }) { complete = false; break; }
                    double plusY = Median(plusValues), minusY = Median(minusValues);
                    plus += plusY - baseY;
                    minus += baseY - minusY;
                    symmetric += 0.5 * Math.Abs(plusY - minusY);
                }
                if (!complete || baseY <= 1e-12) continue;
                double targetY = PqToNits(code / 1023.0);
                if (targetY <= 1e-12) continue;
                double errorFraction = (baseY - targetY) / targetY;
                if (!double.IsFinite(errorFraction) || errorFraction == 0.0) continue;
                double side = errorFraction < 0.0 ? plus : minus;
                double slope = side / probeCodes / baseY;
                double symmetricSlope = symmetric / probeCodes / baseY;
                if (!double.IsFinite(slope) || slope <= 0.0 || slope < 0.25 * Math.Abs(symmetricSlope)) continue;
                double shift = -errorFraction / slope;
                if (!double.IsFinite(shift)) continue;
                shift = Math.Max(-5.0, Math.Min(5.0, shift));
                points.Add((code / 1023.0, shift / 1023.0));
            }
            return points;
        }

        var wanted = codes ?? ClutFeedbackCodes;
        if (label is not null)
        {
            var labelled = Collect(label, wanted);
            return labelled.Count > 0 ? labelled : null;
        }
        var points = Collect("ICC cLUT Curve Feedback", wanted);
        if (points.Count == 0) points = Collect("ICC MHC2 Curve Feedback", wanted);
        return points.Count > 0 ? points : null;
    }

    private static double ProbeShift(List<(double Code, double Shift)> shifts, double source)
    {
        if (source <= shifts[0].Code) return shifts[0].Shift;
        for (int index = 1; index < shifts.Count; index++)
        {
            var (code0, shift0) = shifts[index - 1];
            var (code1, shift1) = shifts[index];
            if (source <= code1)
            {
                if (code1 <= code0 + 1e-12) return shift0;
                return shift0 + (source - code0) * (shift1 - shift0) / (code1 - code0);
            }
        }
        return shifts[^1].Shift;
    }

    /// <summary>The source code of a neutral-corridor node: the median of its three channel estimates.</summary>
    private static double CorridorSourceCode(Mft2Table table, int red, int green, int blue, double whiteNits)
    {
        double denominator = table.Grid - 1;
        var estimates = new double[3];
        int[] nodes = [red, green, blue];
        for (int c = 0; c < 3; c++)
        {
            double encoded = InvertTable(table.Input[c], nodes[c] / denominator);
            double pcs = encoded / XyzToMft;
            double relative = Math.Max(0.0, pcs / IccD50[c]);
            estimates[c] = NitsToPq(relative * whiteNits);
        }
        Array.Sort(estimates);
        return estimates[1];
    }

    /// <summary>Visits the one-cell neutral corridor nodes of a grid in the reference order.</summary>
    private static IEnumerable<(int Red, int Green, int Blue)> Corridor(int grid)
    {
        for (int red = 0; red < grid; red++)
        {
            for (int green = Math.Max(0, red - 1); green < Math.Min(grid, red + 2); green++)
            {
                for (int blue = Math.Max(0, red - 1); blue < Math.Min(grid, red + 2); blue++)
                {
                    if (Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue)) > 1) continue;
                    yield return (red, green, blue);
                }
            }
        }
    }

    /// <summary>The mft2 B2A0 and B2A1 tags of a profile, first of each signature.</summary>
    private static IEnumerable<(string Signature, Mft2Table? Table, bool Truncated)> B2aTables(byte[] profile)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in IccFile.ReadTags(profile))
        {
            if (tag.Signature is not ("B2A0" or "B2A1") || !seen.Add(tag.Signature)) continue;
            var table = Mft2Table.TryParse(tag.Data, out bool truncated);
            yield return (tag.Signature, table, truncated);
        }
    }

    /// <summary>
    /// Pulls the neutral corridor onto the PQ target, common mode: from the profile's own probe
    /// shifts at the corridor nodes, or without them from the grey ladder in the output curves.
    /// </summary>
    public static byte[] B2aWithLadderTrim(byte[] profile, IReadOnlyList<Mhc2Row> rows, double? sourceStart = null, double sourceLimit = 0.77, double? maxShift = null)
    {
        var probeShifts = ProbeLuminanceShifts(rows);
        var ladder = probeShifts is not null ? null : GreyLadder(rows);
        if (probeShifts is null && ladder is null) return profile;
        double start = sourceStart ?? 0.09;
        double bound = maxShift ?? (probeShifts is not null ? 5.0 / 1023.0 : 0.008);

        double LadderDrive(double target)
        {
            if (target <= ladder![0].Y) return ladder[0].Code;
            for (int index = 1; index < ladder.Count; index++)
            {
                var (code0, y0) = ladder[index - 1];
                var (code1, y1) = ladder[index];
                if (target <= y1)
                {
                    double p0 = NitsToPq(y0), p1 = NitsToPq(y1), pt = NitsToPq(target);
                    if (p1 <= p0 + 1e-12) return code0;
                    return code0 + (pt - p0) * (code1 - code0) / (p1 - p0);
                }
            }
            return ladder[^1].Code;
        }

        double? white = LumiNits(profile);
        if (white is null || white <= 0.0) return profile;
        double whiteNits = white.Value;
        var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var (signature, table, _) in B2aTables(profile))
        {
            if (table is null) continue;
            var updated = table.Data.ToArray();
            if (ladder is not null)
            {
                var m = table.Matrix;
                var clut = table.Clut;
                var adaptation = BradfordAdaptation(D65White, IccD50);
                var anchors = new List<(double X, double Shift)>[] { [], [], [] };
                foreach (var (sourceCode, _) in ladder)
                {
                    if (sourceCode < start || sourceCode >= sourceLimit) continue;
                    double sourceNits = PqToNits(sourceCode);
                    double linear = sourceNits / whiteNits;
                    var pcs = MatVec(adaptation, MatVec(Bt2020Xyz, [linear, linear, linear]));
                    double[] mapped =
                    [
                        m[0] * pcs[0] + m[1] * pcs[1] + m[2] * pcs[2],
                        m[3] * pcs[0] + m[4] * pcs[1] + m[5] * pcs[2],
                        m[6] * pcs[0] + m[7] * pcs[1] + m[8] * pcs[2],
                    ];
                    var shaped = Enumerable.Range(0, 3).Select(c => Sample(table.Input[c], mapped[c] * XyzToMft)).ToArray();
                    var encoded = Mft2Table.SampleTrilinear(clut, table.Grid, shaped);
                    var current = Enumerable.Range(0, 3).Select(c => Sample(table.Output[c], encoded[c])).ToArray();
                    double shift = LadderDrive(sourceNits) - (current[0] + current[1] + current[2]) / 3.0;
                    shift = Math.Max(-bound, Math.Min(bound, shift));
                    for (int c = 0; c < 3; c++) anchors[c].Add((encoded[c], shift));
                }
                int touched = 0;
                for (int c = 0; c < 3; c++)
                {
                    var points = anchors[c].OrderBy(p => p.X).ThenBy(p => p.Shift).ToList();
                    if (points.Count < 2) continue;
                    double OutputShift(double position)
                    {
                        if (position < points[0].X || position > points[^1].X) return 0.0;
                        for (int i = 1; i < points.Count; i++)
                        {
                            var (x0, s0) = points[i - 1];
                            var (x1, s1) = points[i];
                            if (position <= x1)
                            {
                                double fraction = x1 <= x0 ? 0.0 : (position - x0) / (x1 - x0);
                                return s0 + fraction * (s1 - s0);
                            }
                        }
                        return 0.0;
                    }
                    var output = table.Output[c];
                    var curve = IsotonicCurve(output.Select((v, i) => Clamp01(v + OutputShift(i / (double)(table.OutputEntries - 1)))).ToArray());
                    for (int i = 0; i < curve.Length; i++) Mft2Table.WriteU16(updated, table.OutputStart + c * table.OutputEntries * 2 + i * 2, curve[i]);
                    touched++;
                }
                if (touched > 0) replacements[signature] = updated;
                continue;
            }

            int nodes = 0;
            foreach (var (red, green, blue) in Corridor(table.Grid))
            {
                double sourceCode = CorridorSourceCode(table, red, green, blue, whiteNits);
                if (sourceCode < start || sourceCode >= sourceLimit) continue;
                double targetY = PqToNits(sourceCode);
                if (targetY <= 0.0) continue;
                int nodeOffset = ((red * table.Grid + green) * table.Grid + blue) * 3;
                var current = Enumerable.Range(0, 3).Select(c => Sample(table.Output[c], table.ClutAt(nodeOffset + c))).ToArray();
                double shift = ProbeShift(probeShifts!, sourceCode);
                if (!double.IsFinite(shift) || Math.Abs(shift) < 1e-6) continue;
                shift = Math.Max(-bound, Math.Min(bound, shift));
                for (int c = 0; c < 3; c++)
                {
                    double desired = Clamp01(current[c] + shift);
                    Mft2Table.WriteU16(updated, table.ClutStart + (nodeOffset + c) * 2, InvertTable(table.Output[c], desired));
                }
                nodes++;
            }
            if (nodes > 0) replacements[signature] = updated;
        }
        return replacements.Count > 0 ? IccFile.Rebuild(profile, replacements) : profile;
    }

    /// <summary>Pulls the MHC2 curves onto the PQ target, common mode, from the MHC2 mid-band probes.</summary>
    public static bool ApplyProbeLuminanceTrim(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains, double sourceStart = 0.09, double sourceLimit = 0.65, double? maxShift = null)
    {
        if (!UsableCurves(luts, neutralGains)) return false;
        double bound = maxShift ?? 5.0 / 1023.0;
        var shifts = ProbeLuminanceShifts(rows, "ICC MHC2 Curve Feedback", MidbandFeedbackCodes);
        if (shifts is null) return false;
        int entries = luts[0].Length;
        bool touched = false;
        for (int channel = 0; channel < 3; channel++)
        {
            double gain = neutralGains[channel];
            var updated = new double[entries];
            for (int index = 0; index < entries; index++)
            {
                double old = luts[channel][index];
                double source = NitsToPq(PqToNits(index / (double)(entries - 1)) / gain);
                if (source < sourceStart || source >= sourceLimit) { updated[index] = old; continue; }
                double shift = ProbeShift(shifts, source);
                if (!double.IsFinite(shift) || Math.Abs(shift) < 1e-6) { updated[index] = old; continue; }
                shift = Math.Max(-bound, Math.Min(bound, shift));
                updated[index] = Clamp01(old + shift);
                touched = true;
            }
            updated = IsotonicCurve(updated);
            updated[0] = 0.0;
            luts[channel] = updated;
        }
        return touched;
    }

    private static Dictionary<int, Dictionary<string, Mhc2Row>> NeutralJacobianGroups(IReadOnlyList<Mhc2Row> rows)
    {
        var groups = new Dictionary<int, Dictionary<string, Mhc2Row>>();
        foreach (var row in rows)
        {
            var match = NeutralJacobian.Match(row.Name);
            if (!match.Success) continue;
            int code = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!groups.TryGetValue(code, out var group)) groups[code] = group = [];
            group[match.Groups[2].Value + match.Groups[3].Value] = row;
        }
        return groups;
    }

    private static double[] UpperTarget(ShadowJacobian built, double sourceCode)
    {
        double targetY = PqToNits(sourceCode);
        var delta = MatVec(MatInv(built.Jacobian), [targetY * TargetUnit[0] - built.CenterXyz[0], targetY * TargetUnit[1] - built.CenterXyz[1], targetY * TargetUnit[2] - built.CenterXyz[2]]);
        return Enumerable.Range(0, 3).Select(c => Math.Max(built.CenterCode[c] - 0.03, Math.Min(built.CenterCode[c] + 0.03, built.CenterCode[c] + delta[c]))).ToArray();
    }

    /// <summary>Keeps reachable upper greys (below the plateau) on their measured "ICC Neutral Jacobian" solves.</summary>
    public static bool ApplyUpperNeutralJacobians(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains, double plateauStart = 0.77)
    {
        var anchors = new List<(double Source, double[] Delta)>();
        foreach (var (code, probes) in NeutralJacobianGroups(rows).OrderBy(p => p.Key))
        {
            double source = code / 1023.0;
            if (!(plateauStart - 0.08 <= source && source < plateauStart)) continue;
            var built = ShadowProbeJacobian(probes);
            if (built is null) continue;
            var target = UpperTarget(built, source);
            double sourceNits = PqToNits(source);
            var current = Enumerable.Range(0, 3).Select(c => Sample(luts[c], NitsToPq(sourceNits * neutralGains[c]))).ToArray();
            anchors.Add((source, Enumerable.Range(0, 3).Select(c => target[c] - current[c]).ToArray()));
        }
        if (anchors.Count == 0) return false;
        return ApplyInterpolatedLutAnchors(luts, anchors, neutralGains, Math.Max(0.0, anchors[0].Source - 0.04), plateauStart);
    }

    /// <summary>Drives the B2A plateau with the directly measured best peak triplet.</summary>
    public static byte[] B2aWithPeakDrive(byte[] profile, IReadOnlyList<Mhc2Row> rows, double plateauStart = 0.77)
    {
        var best = MeasuredPeakDrive(rows);
        if (best is null) return profile;
        var drive = best.Value.Drive;
        var upperTargets = new List<(double Code, double[] Target)>();
        foreach (var (code, probes) in NeutralJacobianGroups(rows).OrderBy(p => p.Key))
        {
            if (code / 1023.0 < plateauStart - 0.08) continue;
            var built = ShadowProbeJacobian(probes);
            if (built is null) continue;
            upperTargets.Add((code / 1023.0, UpperTarget(built, code / 1023.0)));
        }

        double[]? UpperTargetAt(double source)
        {
            if (upperTargets.Count == 0) return null;
            if (source <= upperTargets[0].Code) return upperTargets[0].Target;
            for (int index = 1; index < upperTargets.Count; index++)
            {
                var (code0, t0) = upperTargets[index - 1];
                var (code1, t1) = upperTargets[index];
                if (source <= code1)
                {
                    double fraction = (source - code0) / Math.Max(code1 - code0, 1e-12);
                    return Enumerable.Range(0, 3).Select(c => t0[c] * (1.0 - fraction) + t1[c] * fraction).ToArray();
                }
            }
            return upperTargets[^1].Target;
        }

        double? white = LumiNits(profile);
        if (white is null || white <= 0.0) return profile;
        double whiteNits = white.Value;
        var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var (signature, table, _) in B2aTables(profile))
        {
            if (table is null) continue;
            var updated = table.Data.ToArray();
            var outputs = new double[3][];
            for (int c = 0; c < 3; c++)
            {
                var source = table.Output[c];
                double ceiling = source.Max();
                double knee = ceiling * PeakTableKnee;
                double target = drive[c];
                var remapped = source.Select(v => v <= knee ? v : knee + (v - knee) / Math.Max(ceiling - knee, 1e-12) * (target - knee)).ToArray();
                for (int i = 1; i < remapped.Length; i++) if (remapped[i] < remapped[i - 1]) remapped[i] = remapped[i - 1];
                for (int i = 0; i < remapped.Length; i++) Mft2Table.WriteU16(updated, table.OutputStart + c * table.OutputEntries * 2 + i * 2, remapped[i]);
                outputs[c] = remapped;
            }
            int touched = 0;
            foreach (var (red, green, blue) in Corridor(table.Grid))
            {
                double sourceCode = CorridorSourceCode(table, red, green, blue, whiteNits);
                int nodeOffset = ((red * table.Grid + green) * table.Grid + blue) * 3;
                double[]? desired;
                if (sourceCode < plateauStart)
                {
                    if (sourceCode < plateauStart - 0.08) continue;
                    desired = UpperTargetAt(sourceCode);
                    if (desired is null) continue;
                }
                else desired = drive;
                for (int c = 0; c < 3; c++) Mft2Table.WriteU16(updated, table.ClutStart + (nodeOffset + c) * 2, InvertTable(outputs[c], desired[c]));
                touched++;
            }
            if (touched > 0) replacements[signature] = updated;
        }
        return replacements.Count > 0 ? IccFile.Rebuild(profile, replacements) : profile;
    }

    /// <summary>Puts the difference of two MHC2-domain curve sets into the B2A neutral corridor below a source limit.</summary>
    public static byte[] B2aWithShadowLuts(byte[] profile, double[][] referenceLuts, double[][] correctedLuts, double[] neutralGains, double sourceLimit = 0.35)
    {
        if (referenceLuts.Length != 3 || correctedLuts.Length != 3 || Enumerable.Range(0, 3).Any(c => referenceLuts[c].Length != correctedLuts[c].Length)
            || neutralGains.Length != 3 || neutralGains.Min() <= 1e-6)
        {
            throw new IccProfileException("Windows HDR shadow matching received invalid correction curves");
        }
        double? white = LumiNits(profile);
        if (white is null) throw new IccProfileException("Windows HDR shadow matching requires profile luminance metadata");
        if (white <= 0.0) throw new IccProfileException("Windows HDR shadow matching requires positive profile luminance");
        double whiteNits = white.Value;
        var replacements = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var (signature, table, truncated) in B2aTables(profile))
        {
            if (truncated) throw new IccProfileException("Windows HDR shadow matching found a truncated B2A table");
            if (table is null) continue;
            var updated = table.Data.ToArray();
            foreach (var (red, green, blue) in Corridor(table.Grid))
            {
                double sourceCode = CorridorSourceCode(table, red, green, blue, whiteNits);
                if (sourceCode > sourceLimit) continue;
                int nodeOffset = ((red * table.Grid + green) * table.Grid + blue) * 3;
                for (int c = 0; c < 3; c++)
                {
                    double curveInput = NitsToPq(PqToNits(sourceCode) * neutralGains[c]);
                    double correction = Sample(correctedLuts[c], curveInput) - Sample(referenceLuts[c], curveInput);
                    if (Math.Abs(correction) < 1e-9) continue;
                    double oldOutput = Sample(table.Output[c], table.ClutAt(nodeOffset + c));
                    double desired = Clamp01(oldOutput + correction);
                    Mft2Table.WriteU16(updated, table.ClutStart + (nodeOffset + c) * 2, InvertTable(table.Output[c], desired));
                }
            }
            replacements[signature] = updated;
        }
        return replacements.Count > 0 ? IccFile.Rebuild(profile, replacements) : profile;
    }

    /// <summary>The finished explicit-cLUT neutral path expressed as MHC2 curves after the tag's matrix.</summary>
    public static double[][] Mhc2LutsFromFinalB2a(byte[] profile, byte[] mhc2)
    {
        if (mhc2.Length < 84 || mhc2[0] != 'M' || mhc2[1] != 'H' || mhc2[2] != 'C' || mhc2[3] != '2') throw new IccProfileException("Windows HDR cLUT matching requires an MHC2 profile");
        long entries = BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(8));
        long matrixOffset = BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(20));
        if (entries < 2 || entries > 4096 || matrixOffset + 48 > mhc2.Length) throw new IccProfileException("Windows HDR cLUT matching found an invalid MHC2 tag");
        var gains = NeutralGains(Mhc2Matrix(mhc2), WireMatrix(hdr: true));
        if (gains.Min() <= 1e-6) throw new IccProfileException("Windows HDR cLUT matching found an invalid MHC2 neutral response");
        var evaluate = B2aSourceEvaluator(profile);
        var luts = new double[3][];
        for (int channel = 0; channel < 3; channel++)
        {
            var values = new double[entries];
            for (int index = 0; index < entries; index++)
            {
                double source = NitsToPq(PqToNits(index / (double)(entries - 1)) / gains[channel]);
                values[index] = Clamp01(evaluate([source, source, source])[channel]);
            }
            values = IsotonicCurve(values);
            values[0] = 0.0;
            luts[channel] = values;
        }
        return luts;
    }

    private static uint[] Mhc2LutOffsets(byte[] tag) =>
        [BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(24)), BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(28)), BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(32))];

    private static bool IsSf32(byte[] data, long offset) => data[offset] == 's' && data[offset + 1] == 'f' && data[offset + 2] == '3' && data[offset + 3] == '2';

    /// <summary>Replaces only the three curves of a serialized MHC2 tag (values limited to 0..1).</summary>
    public static byte[] Mhc2WithAdjustmentLuts(byte[] tag, double[][] luts)
    {
        if (tag.Length < 36 || tag[0] != 'M' || tag[1] != 'H' || tag[2] != 'C' || tag[3] != '2') throw new IccProfileException("MHC2 payload is invalid");
        long entries = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(8));
        if (entries < 2 || luts.Length != 3 || luts.Any(c => c.Length != entries)) throw new IccProfileException("MHC2 replacement curves have an invalid size");
        var result = tag.ToArray();
        var offsets = Mhc2LutOffsets(tag);
        for (int channel = 0; channel < 3; channel++)
        {
            long offset = offsets[channel];
            if (offset <= 0 || offset + 8 + entries * 4 > result.Length || !IsSf32(result, offset)) throw new IccProfileException("MHC2 replacement curve offset is invalid");
            for (int index = 0; index < entries; index++)
            {
                double value = Clamp01(luts[channel][index]);
                BinaryPrimitives.WriteInt32BigEndian(result.AsSpan((int)(offset + 8 + index * 4)), (int)Math.Round(value * 65536.0, MidpointRounding.ToEven));
            }
        }
        return result;
    }

    /// <summary>The three adjustment curves of a serialized MHC2 tag.</summary>
    public static double[][] Mhc2AdjustmentLuts(byte[] tag)
    {
        if (tag.Length < 36 || tag[0] != 'M' || tag[1] != 'H' || tag[2] != 'C' || tag[3] != '2') throw new IccProfileException("MHC2 payload is invalid");
        long entries = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(8));
        var curves = new double[3][];
        var offsets = Mhc2LutOffsets(tag);
        for (int channel = 0; channel < 3; channel++)
        {
            long offset = offsets[channel];
            if (entries < 2 || offset <= 0 || offset + 8 + entries * 4 > tag.Length || !IsSf32(tag, offset)) throw new IccProfileException("MHC2 adjustment curve offset is invalid");
            curves[channel] = new double[entries];
            for (int index = 0; index < entries; index++) curves[channel][index] = S15(tag, (int)(offset + 8 + index * 4));
        }
        return curves;
    }

    /// <summary>The PQ curve-probe envelope (10 to 35 percent by default).</summary>
    public static double ShadowProbeWeight(double sourceCode, double fadeStart = 0.38, double fadeSpan = 0.07) =>
        Smoothstep((sourceCode - 0.07) / 0.03) * (1.0 - Smoothstep((sourceCode - fadeStart) / fadeSpan));

    public const double ClutProbeFadeStart = 0.72;
    public const double ClutProbeFadeSpan = 0.07;
    public const double MidbandProbeFadeStart = 0.58;
    public const double MidbandProbeFadeSpan = 0.07;

    /// <summary>The profile with one MHC2 curve moved in the mid band and highlight shoulder.</summary>
    public static byte[] Mhc2ProfileWithCurveProbe(byte[] profile, int channel, double peakDelta = PeakFeedbackDelta, double shadowDelta = CurveFeedbackDelta)
    {
        if (channel is < 0 or > 2 || !double.IsFinite(peakDelta) || peakDelta < 0.0 || !double.IsFinite(shadowDelta) || Math.Abs(shadowDelta) <= 1e-9)
        {
            throw new IccProfileException("MHC2 final feedback probe is invalid");
        }
        var tag = IccFile.TagMap(profile).GetValueOrDefault("MHC2");
        if (tag is null || tag.Length < 84 || tag[0] != 'M' || tag[1] != 'H' || tag[2] != 'C' || tag[3] != '2') throw new IccProfileException("MHC2 final feedback probe requires an MHC2 profile");
        long entries = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(8));
        var offsets = Mhc2LutOffsets(tag);
        var curves = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            long offset = offsets[c];
            if (entries < 2 || offset < 36 || offset + 8 + entries * 4 > tag.Length || !IsSf32(tag, offset)) throw new IccProfileException("MHC2 final feedback probe curve is invalid");
            curves[c] = new double[entries];
            for (int index = 0; index < entries; index++) curves[c][index] = S15(tag, (int)(offset + 8 + index * 4));
        }
        double gain = NeutralGains(Mhc2Matrix(tag), WireMatrix(hdr: true))[channel];
        if (gain <= 1e-6) throw new IccProfileException("MHC2 final feedback probe has an invalid neutral response");
        var curve = curves[channel];
        for (int index = 0; index < entries; index++)
        {
            double source = NitsToPq(PqToNits(index / (double)(entries - 1)) / gain);
            double shadowWeight = ShadowProbeWeight(source, MidbandProbeFadeStart, MidbandProbeFadeSpan);
            double peakWeight = Smoothstep((source - 0.70) / 0.05);
            curve[index] = Clamp01(curve[index] + shadowDelta * shadowWeight + peakDelta * peakWeight);
        }
        curves[channel] = IsotonicCurve(curve);
        curves[channel][0] = 0.0;
        return IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["MHC2"] = Mhc2WithAdjustmentLuts(tag, curves) });
    }

    /// <summary>The profile with one cLUT neutral-corridor output moved, for response probing.</summary>
    public static byte[] B2aProfileWithCurveProbe(byte[] profile, byte[] mhc2, int channel, double delta = CurveFeedbackDelta)
    {
        if (channel is < 0 or > 2 || !double.IsFinite(delta) || Math.Abs(delta) <= 1e-9) throw new IccProfileException("cLUT final feedback probe is invalid");
        var gains = NeutralGains(Mhc2Matrix(mhc2), WireMatrix(hdr: true));
        var reference = Mhc2LutsFromFinalB2a(profile, mhc2);
        var corrected = Copy(reference);
        int entries = corrected[channel].Length;
        double gain = gains[channel];
        if (gain <= 1e-6) throw new IccProfileException("cLUT final feedback probe has an invalid neutral response");
        for (int index = 0; index < entries; index++)
        {
            double source = NitsToPq(PqToNits(index / (double)(entries - 1)) / gain);
            corrected[channel][index] = Clamp01(corrected[channel][index] + delta * ShadowProbeWeight(source, ClutProbeFadeStart, ClutProbeFadeSpan));
        }
        corrected[channel] = IsotonicCurve(corrected[channel]);
        corrected[channel][0] = 0.0;
        return B2aWithShadowLuts(profile, reference, corrected, gains, sourceLimit: 1.0);
    }

    /// <summary>The profile with a chad tag of the measured white (Bradford to D50) when it has none.</summary>
    public static byte[] ProfileWithMeasuredChad(byte[] profile, Mhc2Row black, Mhc2Row white)
    {
        if (IccFile.TagMap(profile).ContainsKey("chad")) return profile;
        double span = Math.Max(white.Xyz[1] - black.Xyz[1], 1e-9);
        var source = Enumerable.Range(0, 3).Select(a => (white.Xyz[a] - black.Xyz[a]) / span).ToArray();
        var adaptation = BradfordAdaptation(source, IccD50);
        return IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["chad"] = Sf32Tag(adaptation) });
    }

    /// <summary>An s15Fixed16ArrayType tag of a 3x3 matrix.</summary>
    internal static byte[] Sf32Tag(double[][] matrix)
    {
        var data = new byte[8 + 36];
        "sf32"u8.CopyTo(data);
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                double v = matrix[r][c];
                if (!(v > -32768 && v < 32768)) throw new IccProfileException("MHC2 matrix value is outside the supported range");
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8 + (r * 3 + c) * 4), (int)Math.Round(v * 65536.0, MidpointRounding.ToEven));
            }
        }
        return data;
    }

    /// <summary>A chad tag's matrix, or null.</summary>
    internal static double[][]? ReadChad(byte[]? tag)
    {
        if (tag is null || tag.Length < 44 || !IsSf32(tag, 0)) return null;
        var values = Enumerable.Range(0, 9).Select(i => S15(tag, 8 + i * 4)).ToArray();
        return [values[0..3], values[3..6], values[6..9]];
    }
}
