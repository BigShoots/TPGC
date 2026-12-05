using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// A parsed .cube 3D LUT with the checks the LUT Tools preview shows. Values are in standard
/// .cube order: red fastest, blue slowest.
/// </summary>
public sealed class CubeLut
{
    public bool Ok { get; internal set; }
    public string Title { get; internal set; } = "";
    public int Size { get; internal set; }
    public int Nodes { get; internal set; }
    public double[] DomainMin { get; internal set; } = [0, 0, 0];
    public double[] DomainMax { get; internal set; } = [1, 1, 1];
    public double? ValueMin { get; internal set; }
    public double? ValueMax { get; internal set; }

    /// <summary>The grey-axis nodes from black to white.</summary>
    public IReadOnlyList<double[]> Neutral { get; internal set; } = [];

    /// <summary>True when every channel of the grey axis rises (within 0.0005).</summary>
    public bool Monotonic { get; internal set; } = true;
    public List<string> Errors { get; } = [];

    /// <summary>The node values, three per node; empty unless <see cref="Ok"/>.</summary>
    public double[][] Values { get; internal set; } = [];

    /// <summary>madVR only: true for a PQ (HDR) LUT, false for SDR; null for a .cube, which does not say.</summary>
    public bool? Pq { get; internal set; }

    /// <summary>
    /// madVR only: the non-identity cal1 calibration ramps (256 entries per channel, red first, 0..65535)
    /// applied to every full-range output value; null when the file has none.
    /// </summary>
    public ushort[]? Calibration { get; internal set; }

    /// <summary>The output of node (r, g, b).</summary>
    public double[] At(int r, int g, int b) => Values[r + g * Size + b * Size * Size];
}

/// <summary>Reading, writing and converting 3D LUT files.</summary>
public static class CubeFile
{
    private static readonly Regex Triplet = new(@"^([-+0-9.eE]+)\s+([-+0-9.eE]+)\s+([-+0-9.eE]+)$", RegexOptions.Compiled);

    /// <summary>
    /// The .cube text of a solved cube whose values are 12-bit and red SLOWEST (as the solver
    /// fills them). The file is written red fastest, as the format requires.
    /// </summary>
    public static string ToCubeText(ushort[] values, int size, string title)
    {
        ArgumentNullException.ThrowIfNull(values);
        var text = new StringBuilder(size * size * size * 36 + 128);
        text.Append("TITLE \"").Append(title).Append("\"\n");
        text.Append("LUT_3D_SIZE ").Append(size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("DOMAIN_MIN 0.0 0.0 0.0\nDOMAIN_MAX 1.0 1.0 1.0\n");
        for (int b = 0; b < size; b++)
        for (int g = 0; g < size; g++)
        for (int r = 0; r < size; r++)
        {
            int i = ((r * size + g) * size + b) * 3;
            text.Append((values[i] / 4095.0).ToString("F9", CultureInfo.InvariantCulture)).Append(' ')
                .Append((values[i + 1] / 4095.0).ToString("F9", CultureInfo.InvariantCulture)).Append(' ')
                .Append((values[i + 2] / 4095.0).ToString("F9", CultureInfo.InvariantCulture)).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Parses .cube text for preview and validation. Never throws; problems land in <see cref="CubeLut.Errors"/>.</summary>
    public static CubeLut Parse(string text)
    {
        var output = new CubeLut();
        var values = new List<double[]>();
        var lines = (text ?? "").Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
        for (int li = 0; li < lines.Length; li++)
        {
            var line = lines[li].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var m = Triplet.Match(line);
            if (m.Success && TryNum(m.Groups[1].Value, out var r) && TryNum(m.Groups[2].Value, out var g) && TryNum(m.Groups[3].Value, out var b))
            {
                values.Add([r, g, b]);
                continue;
            }
            var kw = Regex.Match(line, @"^([A-Z_0-9]+)\s*(.*)$");
            if (!kw.Success)
            {
                output.Errors.Add("Unrecognised line " + (li + 1));
                continue;
            }
            var key = kw.Groups[1].Value;
            var rest = kw.Groups[2].Value.Trim();
            switch (key)
            {
                case "TITLE":
                    output.Title = rest.Trim('"');
                    break;
                case "LUT_3D_SIZE":
                    var digits = Regex.Match(rest, @"^[+-]?\d+").Value;
                    output.Size = int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0;
                    break;
                case "LUT_1D_SIZE":
                    output.Errors.Add("1D LUTs are not supported");
                    break;
                case "DOMAIN_MIN":
                case "DOMAIN_MAX":
                    var parts = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var nums = parts.Select(p => TryNum(p, out var v) ? v : double.NaN).ToArray();
                    if (nums.Length == 3 && nums.All(double.IsFinite))
                    {
                        if (key == "DOMAIN_MIN") output.DomainMin = nums;
                        else output.DomainMax = nums;
                    }
                    else output.Errors.Add(key + " malformed");
                    break;
            }
        }
        if (output.Size < 2) output.Errors.Add("Missing or invalid LUT_3D_SIZE");
        output.Nodes = values.Count;
        if (output.Size >= 2 && values.Count != output.Size * output.Size * output.Size)
            output.Errors.Add($"Node count {values.Count} != {output.Size}^3 ({output.Size * output.Size * output.Size})");
        if (values.Count > 0)
        {
            double vmin = values[0][0], vmax = values[0][0];
            foreach (var v in values)
                for (int c = 0; c < 3; c++) { if (v[c] < vmin) vmin = v[c]; if (v[c] > vmax) vmax = v[c]; }
            output.ValueMin = vmin;
            output.ValueMax = vmax;
            double dmin = output.DomainMin.Min(), dmax = output.DomainMax.Max();
            if (vmin < dmin - 0.001 || vmax > dmax + 0.001)
                output.Errors.Add(string.Create(CultureInfo.InvariantCulture, $"Values outside DOMAIN range ({vmin:F4} .. {vmax:F4})"));
        }
        if (output.Errors.Count == 0)
        {
            int step = output.Size * output.Size + output.Size + 1;
            var neutral = new List<double[]>();
            for (int i = 0; i < output.Size; i++) neutral.Add(values[i * step]);
            for (int i = 1; i < neutral.Count; i++)
                for (int c = 0; c < 3; c++)
                    if (neutral[i][c] < neutral[i - 1][c] - 0.0005) output.Monotonic = false;
            output.Neutral = neutral;
            output.Values = values.ToArray();
            output.Ok = true;
        }
        return output;
    }

    private static bool TryNum(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    /// <summary>
    /// Autodesk/Kodak .3dl text: a shaper line of input codes on the 0 to 1023 scale, then 12-bit
    /// outputs with blue fastest and red slowest.
    /// </summary>
    public static string To3dl(CubeLut cube)
    {
        ArgumentNullException.ThrowIfNull(cube);
        if (!cube.Ok) throw new ArgumentException("The .cube did not parse.", nameof(cube));
        int n = cube.Size;
        var lines = new List<string>(n * n * n + 1)
        {
            string.Join(' ', Enumerable.Range(0, n).Select(i => (i == 0 ? 0 : (int)Math.Floor(i * 1023.0 / (n - 1))).ToString(CultureInfo.InvariantCulture))),
        };
        static int To12(double v) => (int)Math.Round(Math.Max(0, Math.Min(1, double.IsNaN(v) ? 0 : v)) * 4095, MidpointRounding.AwayFromZero);
        for (int r = 0; r < n; r++)
        for (int g = 0; g < n; g++)
        for (int b = 0; b < n; b++)
        {
            var node = cube.Values[(b * n + g) * n + r];
            lines.Add(To12(node[0]) + " " + To12(node[1]) + " " + To12(node[2]));
        }
        return string.Join('\n', lines) + "\n";
    }

    /// <summary>The madVR header gamuts that a .3dlut may declare.</summary>
    public static IReadOnlyList<string> MadVrGamuts { get; } = ["bt709", "p3d65", "p3dci", "bt2020"];

    /// <summary>
    /// Converts a .cube to a madVR .3dlut: a 3DLT v1 file holding a 256-point lattice of video
    /// range 16-bit BGR nodes, with the declared input primaries and a linear "cal1" trailer.
    /// </summary>
    /// <param name="cube">A parsed cube.</param>
    /// <param name="gamut">"bt709", "p3d65", "p3dci" or "bt2020".</param>
    /// <param name="hdr">Mark the input and output as PQ.</param>
    /// <param name="resolution">Lattice points per axis; madVR accepts only 256 (smaller values are for tests).</param>
    public static byte[] ToMadVr3dlut(CubeLut cube, string gamut = "bt709", bool hdr = false, int resolution = 256, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cube);
        if (!cube.Ok) throw new ArgumentException("The .cube did not parse.", nameof(cube));
        double[] rgb = gamut switch
        {
            "bt709" => [0.64, 0.33, 0.30, 0.60, 0.15, 0.06],
            "p3d65" or "p3dci" => [0.68, 0.32, 0.265, 0.69, 0.15, 0.06],
            "bt2020" => [0.708, 0.292, 0.17, 0.797, 0.131, 0.046],
            _ => throw new ArgumentException("Unknown madVR gamut.", nameof(gamut)),
        };
        double[] primaries = [.. rgb, 0.31273, 0.32902];
        var plines = new List<string>();
        if (hdr)
        {
            plines.Add("Input_Transfer_Function PQ");
            plines.Add("Output_Transfer_Function PQ");
        }
        plines.Add("Input_Primaries " + string.Join(' ', primaries.Select(v => v.ToString("F5", CultureInfo.InvariantCulture))));
        plines.Add("Input_Range 16 235");
        plines.Add("Output_Range 16 235");
        var paramBytes = Encoding.Latin1.GetBytes(string.Join("\r\n", plines) + "\0");
        const int paramOffset = 512, lutOffset = 16384, cal1Size = 1552;
        int res = resolution;
        int lutBytes = res * res * res * 6;
        var buf = new byte[lutOffset + lutBytes + cal1Size];
        var span = buf.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, 0x544C4433);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 1);
        Encoding.ASCII.GetBytes("PGenerator").CopyTo(span[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[48..], 8);
        BinaryPrimitives.WriteInt32LittleEndian(span[52..], 8);
        BinaryPrimitives.WriteInt32LittleEndian(span[56..], 8);
        BinaryPrimitives.WriteInt32LittleEndian(span[64..], 16);
        BinaryPrimitives.WriteInt32LittleEndian(span[72..], paramOffset);
        BinaryPrimitives.WriteInt32LittleEndian(span[76..], paramBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[80..], lutOffset);
        BinaryPrimitives.WriteInt32LittleEndian(span[84..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(span[88..], lutBytes);
        BinaryPrimitives.WriteInt32LittleEndian(span[92..], lutBytes);
        paramBytes.CopyTo(span[paramOffset..]);

        int s = cube.Size;
        var vals = cube.Values;
        double Pos(int axis, int code)
        {
            double lo = cube.DomainMin[axis], hi = cube.DomainMax[axis];
            double spanD = hi - lo;
            if (spanD == 0) spanD = 1;
            double v = (code - 16) / 219.0;
            return Math.Min(Math.Max((v - lo) / spanD, 0), 1) * (s - 1);
        }
        var posB = Enumerable.Range(0, res).Select(i => Pos(2, i)).ToArray();
        int planes = 0;
        Parallel.For(0, res, new ParallelOptions { CancellationToken = cancellationToken }, r =>
        {
            double xr = Pos(0, r);
            var outv = new int[3];
            for (int g = 0; g < res; g++)
            {
                double xg = Pos(1, g);
                int u = lutOffset + ((r * res + g) * res) * 6;
                for (int b = 0; b < res; b++)
                {
                    Trilinear(vals, s, xr, xg, posB[b], outv);
                    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(u), (ushort)outv[2]);
                    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(u + 2), (ushort)outv[1]);
                    BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(u + 4), (ushort)outv[0]);
                    u += 6;
                }
            }
            progress?.Report((double)Interlocked.Increment(ref planes) / res);
        });
        int c1 = lutOffset + lutBytes;
        buf[c1] = 0x63; buf[c1 + 1] = 0x61; buf[c1 + 2] = 0x6c; buf[c1 + 3] = 0x31;
        BinaryPrimitives.WriteInt32LittleEndian(span[(c1 + 4)..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[(c1 + 8)..], 256);
        BinaryPrimitives.WriteInt32LittleEndian(span[(c1 + 12)..], 2);
        for (int ch = 0; ch < 3; ch++)
            for (int j = 0; j < 256; j++)
                BinaryPrimitives.WriteUInt16LittleEndian(span[(c1 + 16 + (ch * 256 + j) * 2)..], (ushort)(j * 257));
        return buf;
    }

    private static void Trilinear(double[][] vals, int s, double xr, double xg, double xb, int[] output)
    {
        int r0 = Math.Min((int)Math.Floor(xr), s - 1), g0 = Math.Min((int)Math.Floor(xg), s - 1), b0 = Math.Min((int)Math.Floor(xb), s - 1);
        int r1 = Math.Min(r0 + 1, s - 1), g1 = Math.Min(g0 + 1, s - 1), b1 = Math.Min(b0 + 1, s - 1);
        double fr = xr - r0, fg = xg - g0, fb = xb - b0;
        for (int c = 0; c < 3; c++)
        {
            double c000 = vals[(b0 * s + g0) * s + r0][c], c100 = vals[(b0 * s + g0) * s + r1][c];
            double c010 = vals[(b0 * s + g1) * s + r0][c], c110 = vals[(b0 * s + g1) * s + r1][c];
            double c001 = vals[(b1 * s + g0) * s + r0][c], c101 = vals[(b1 * s + g0) * s + r1][c];
            double c011 = vals[(b1 * s + g1) * s + r0][c], c111 = vals[(b1 * s + g1) * s + r1][c];
            double a00 = c000 + (c100 - c000) * fr, a10 = c010 + (c110 - c010) * fr;
            double a01 = c001 + (c101 - c001) * fr, a11 = c011 + (c111 - c011) * fr;
            double a0 = a00 + (a10 - a00) * fg, a1 = a01 + (a11 - a01) * fg;
            double v = a0 + (a1 - a0) * fb;
            output[c] = (int)Math.Round((16 + 219 * Math.Max(0, Math.Min(1, v))) * 256, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>Trilinear sample of a cube at signal fractions (clamped to 0..1), as the AutoCal import does.</summary>
    public static double[] Sample(CubeLut cube, double fr, double fg, double fb)
    {
        ArgumentNullException.ThrowIfNull(cube);
        int n = cube.Size;
        (int, double) Axis(double f)
        {
            double x = Math.Clamp(double.IsNaN(f) ? 0 : f, 0, 1) * (n - 1);
            int i0 = (int)x;
            if (i0 >= n - 1) i0 = n - 2;
            return (i0, x - i0);
        }
        var (r0, tr) = Axis(fr);
        var (g0, tg) = Axis(fg);
        var (b0, tb) = Axis(fb);
        var output = new double[3];
        for (int db = 0; db <= 1; db++)
        for (int dg = 0; dg <= 1; dg++)
        for (int dr = 0; dr <= 1; dr++)
        {
            double w = (dr == 1 ? tr : 1 - tr) * (dg == 1 ? tg : 1 - tg) * (db == 1 ? tb : 1 - tb);
            if (w <= 0) continue;
            var v = cube.Values[r0 + dr + (g0 + dg) * n + (b0 + db) * n * n];
            for (int c = 0; c < 3; c++) output[c] += w * v[c];
        }
        return output;
    }

    /// <summary>
    /// Resamples a cube to an LG TV payload: 12-bit values, red fastest, blue slowest, for a 17
    /// or 33 point grid.
    /// </summary>
    public static ushort[] ToLgPayload(CubeLut cube, int size)
    {
        ArgumentNullException.ThrowIfNull(cube);
        if (!cube.Ok) throw new ArgumentException("The .cube did not parse.", nameof(cube));
        if (size is not (17 or 33)) throw new ArgumentOutOfRangeException(nameof(size), "LG 3D LUT grids are 17 or 33 points.");
        var payload = new ushort[size * size * size * 3];
        int i = 0;
        for (int b = 0; b < size; b++)
        for (int g = 0; g < size; g++)
        for (int r = 0; r < size; r++)
        {
            var v = Sample(cube, (double)r / (size - 1), (double)g / (size - 1), (double)b / (size - 1));
            foreach (var c in v) payload[i++] = (ushort)(int)(Math.Clamp(c, 0, 1) * 4095 + 0.5);
        }
        return payload;
    }

    /// <summary>
    /// Resamples a madVR .3dlut (RGB, 16-bit, uncompressed) to a cube of <paramref name="size"/> points
    /// on signal black..white, so it can be used like a .cube. The Input_Range and Output_Range
    /// parameters (default 16-235) map signal to the lattice and back, a full-range output is read
    /// as raw·255/65535, and the cal1 ramps and PQ flag are kept on the cube. Throws
    /// <see cref="InvalidDataException"/> with the reason when the file cannot be used.
    /// </summary>
    public static CubeLut From3dlut(ReadOnlySpan<byte> file, int size = 65)
    {
        if (Validate3dlut(file) is { } reason) throw new InvalidDataException(reason);
        if (size < 2) throw new ArgumentOutOfRangeException(nameof(size));
        int bits = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[48..]);
        int paramOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[72..]);
        int paramSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[76..]);
        int lutOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(file[80..]);
        int res = 1 << bits;
        int lutBytes = res * res * res * 6;
        var lut = file.Slice(lutOffset, lutBytes).ToArray();

        string parameters = "";
        if (paramSize > 0 && paramOffset >= 96 && paramOffset < file.Length)
        {
            parameters = Encoding.ASCII.GetString(file.Slice(paramOffset, Math.Min(Math.Min(paramSize, 2048), file.Length - paramOffset)));
            int nul = parameters.IndexOf('\0', StringComparison.Ordinal);
            if (nul >= 0) parameters = parameters[..nul];
        }
        var (inLo, inHi) = MadvrRange(parameters, "Input_Range");
        var (outLo, outHi) = MadvrRange(parameters, "Output_Range");
        if (!(inHi > inLo) || !(outHi > outLo)) throw new InvalidDataException("The madVR .3dlut has an invalid Input_Range or Output_Range");
        bool outTv = !(outLo == 0 && outHi == 255);
        bool pq = MadvrParameter(parameters, "Input_Transfer_Function") is { } transfer && transfer.StartsWith("PQ", StringComparison.Ordinal);

        ushort[]? calibration = null;
        int calOffset = lutOffset + lutBytes;
        if (file.Length - calOffset >= 16 + 1536 && Encoding.ASCII.GetString(file.Slice(calOffset, 4)) == "cal1"
            && BinaryPrimitives.ReadUInt32LittleEndian(file[(calOffset + 8)..]) == 256 && BinaryPrimitives.ReadUInt32LittleEndian(file[(calOffset + 12)..]) == 2)
        {
            var ramp = new ushort[768];
            bool identity = true;
            for (int i = 0; i < 768; i++)
            {
                ramp[i] = BinaryPrimitives.ReadUInt16LittleEndian(file[(calOffset + 16 + i * 2)..]);
                if (Math.Abs(ramp[i] - i % 256 * 257) > 1) identity = false;
            }
            if (!identity) calibration = ramp;
        }

        // Lattice index of a signal fraction (index = 8-bit code scaled to res).
        double Index(double f) => Math.Clamp(inLo + f * (inHi - inLo), 0, 255) * (res - 1) / 255.0;
        double Channel(int r, int g, int b, int c)
        {
            int u = ((r * res + g) * res + b) * 6 + (2 - c) * 2;
            int raw = BinaryPrimitives.ReadUInt16LittleEndian(lut.AsSpan(u));
            return outTv ? raw / 256.0 : raw * 255.0 / 65535.0;
        }
        var values = new double[size * size * size][];
        var pos = Enumerable.Range(0, size).Select(i => Index(i / (double)(size - 1))).ToArray();
        for (int b = 0; b < size; b++)
        for (int g = 0; g < size; g++)
        for (int r = 0; r < size; r++)
        {
            double xr = pos[r], xg = pos[g], xb = pos[b];
            int r0 = Math.Min((int)xr, res - 2), g0 = Math.Min((int)xg, res - 2), b0 = Math.Min((int)xb, res - 2);
            double tr = xr - r0, tg = xg - g0, tb = xb - b0;
            var o = new double[3];
            for (int c = 0; c < 3; c++)
            {
                double acc = 0;
                for (int db = 0; db <= 1; db++)
                for (int dg = 0; dg <= 1; dg++)
                for (int dr = 0; dr <= 1; dr++)
                {
                    double w = (dr == 1 ? tr : 1 - tr) * (dg == 1 ? tg : 1 - tg) * (db == 1 ? tb : 1 - tb);
                    if (w > 0) acc += w * Channel(r0 + dr, g0 + dg, b0 + db, c);
                }
                o[c] = (acc - outLo) / (outHi - outLo);
            }
            values[r + g * size + b * size * size] = o;
        }
        var cube = new CubeLut { Ok = true, Title = "madVR 3DLUT", Size = size, Nodes = values.Length, Values = values, Pq = pq, Calibration = calibration };
        cube.Neutral = Enumerable.Range(0, size).Select(i => cube.At(i, i, i)).ToArray();
        return cube;
    }

    /// <summary>A madVR parameter: the text after "key" at the start of a line, or null.</summary>
    private static string? MadvrParameter(string parameters, string key)
    {
        var match = Regex.Match(parameters, @"(?:^|[\r\n])" + Regex.Escape(key) + @"[ \t]+([^\r\n]*)");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>A madVR range parameter ("16 235"), 16-235 when absent.</summary>
    private static (double Lo, double Hi) MadvrRange(string parameters, string key)
    {
        if (MadvrParameter(parameters, key) is { } value)
        {
            var match = Regex.Match(value, @"^\s*([\d.]+)\s+([\d.]+)");
            if (match.Success
                && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)
                && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var hi))
                return (lo, hi);
        }
        return (16, 235);
    }

    /// <summary>Reads the header of a madVR .3dlut and returns why it cannot be used, or null when it can.</summary>
    public static string? Validate3dlut(ReadOnlySpan<byte> file)
    {
        if (file.Length < 96) return "Not a madVR .3dlut (3DLT v1) file";
        string magic = Encoding.ASCII.GetString(file[..4]);
        var header = file[..96];
        var u = new uint[24];
        for (int i = 0; i < 24; i++) u[i] = BinaryPrimitives.ReadUInt32LittleEndian(header[(i * 4)..]);
        uint version = u[1], bitsR = u[12], bitsG = u[13], bitsB = u[14], inEnc = u[15], outBits = u[16], outEnc = u[17];
        uint lutOffset = u[20], compression = u[21], compressed = u[22], uncompressed = u[23];
        if (magic != "3DLT" || version != 1) return "Not a madVR .3dlut (3DLT v1) file";
        if (bitsR != bitsG || bitsG != bitsB || bitsR < 1 || bitsR > 8) return "Unsupported madVR .3dlut input bit depth";
        if (inEnc != 0 || outEnc != 0) return "YCbCr madVR .3dlut files are not supported";
        if (outBits != 16) return "Unsupported madVR .3dlut output bit depth";
        if (compression != 0) return "Compressed madVR .3dlut files are not supported";
        long lutBytes = (1L << (int)(3 * bitsR)) * 6;
        if (compressed != lutBytes || uncompressed != lutBytes || lutOffset < 96 || lutOffset + lutBytes > file.Length)
            return "The .3dlut is truncated or has an inconsistent header";
        return null;
    }
}
