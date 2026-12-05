using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Profiling;

/// <summary>The .cube a profile was turned into.</summary>
public sealed record IccCubeResult(string FileName, string Path, int Size, string SignalMode, string Method);

/// <summary>
/// Turns a display profile into a correcting 3D LUT: each node is a source colour (BT.709 sRGB in
/// SDR, BT.2020 PQ in HDR10) taken through the profile's PCS-to-device transform, the BToA cLUT
/// when it has one and otherwise the inverted matrix and tone curves.
/// </summary>
public static class IccCubeConverter
{
    private interface ITransform
    {
        (double R, double G, double B) Apply(double x, double y, double z);
    }

    private static double S15(byte[] d, int o) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(o)) / 65536.0;

    private static double Sample(double[] table, double value)
    {
        double position = Math.Clamp(double.IsNaN(value) ? 1 : value, 0, 1) * (table.Length - 1);
        int low = Math.Min(table.Length - 2, (int)position);
        double f = position - low;
        return table[low] * (1 - f) + table[low + 1] * f;
    }

    private sealed class MatrixTransform : ITransform
    {
        private readonly Matrix3 _inverse;
        private readonly double[][] _curves;

        public MatrixTransform(IReadOnlyDictionary<string, byte[]> tags)
        {
            var columns = new[] { "rXYZ", "gXYZ", "bXYZ" }.Select(n => IccFile.ReadXyz(tags.GetValueOrDefault(n)) ?? throw new IccProfileException("The profile has no matrix tags")).ToArray();
            var m = new Matrix3(columns[0].X, columns[1].X, columns[2].X, columns[0].Y, columns[1].Y, columns[2].Y, columns[0].Z, columns[1].Z, columns[2].Z);
            _inverse = m.Inverse(1e-9) ?? throw new IccProfileException("The profile matrix is singular");
            _curves = new[] { "rTRC", "gTRC", "bTRC" }.Select(n => IccFile.ReadCurve(tags.GetValueOrDefault(n))).ToArray();
        }

        public (double R, double G, double B) Apply(double x, double y, double z)
        {
            var l = _inverse.Transform(x, y, z);
            return (InverseCurve(_curves[0], l.A), InverseCurve(_curves[1], l.B), InverseCurve(_curves[2], l.C));
        }

        private static double InverseCurve(double[] table, double value)
        {
            value = double.IsNaN(value) ? 1 : Math.Clamp(value, 0, 1);
            int low = 0, high = table.Length - 1;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                if (table[mid] < value) low = mid; else high = mid;
            }
            double span = table[high] - table[low];
            double f = span > 0 ? Math.Clamp((value - table[low]) / span, 0, 1) : 0;
            return (low + f) / (table.Length - 1);
        }
    }

    private sealed class Lut16Transform : ITransform
    {
        private readonly int _grid;
        private readonly Matrix3 _matrix;
        private readonly double[][] _input = new double[3][];
        private readonly double[][] _output = new double[3][];
        private readonly double[] _clut;

        public Lut16Transform(byte[] tag)
        {
            if (tag.Length < 52 || Encoding.ASCII.GetString(tag, 0, 4) != "mft2") throw new IccProfileException("ICC BToA cLUT is unavailable or unsupported");
            if (tag[8] != 3 || tag[9] != 3 || tag[10] < 2) throw new IccProfileException("ICC BToA cLUT dimensions are unsupported");
            _grid = tag[10];
            _matrix = new Matrix3(S15(tag, 12), S15(tag, 16), S15(tag, 20), S15(tag, 24), S15(tag, 28), S15(tag, 32), S15(tag, 36), S15(tag, 40), S15(tag, 44));
            int inEntries = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(48)), outEntries = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(50));
            if (inEntries < 2 || outEntries < 2) throw new IccProfileException("ICC BToA cLUT tables are invalid");
            int offset = 52;
            double[] Table(int entries)
            {
                if (offset + entries * 2 > tag.Length) throw new IccProfileException("ICC BToA cLUT is truncated");
                var t = new double[entries];
                for (int i = 0; i < entries; i++) t[i] = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(offset + i * 2)) / 65535.0;
                offset += entries * 2;
                return t;
            }
            for (int c = 0; c < 3; c++) _input[c] = Table(inEntries);
            _clut = Table(_grid * _grid * _grid * 3);
            for (int c = 0; c < 3; c++) _output[c] = Table(outEntries);
        }

        public (double R, double G, double B) Apply(double x, double y, double z)
        {
            // ICC v2 lut16 PCS XYZ covers 0 to 1.99997.
            var v = _matrix.Transform(x, y, z);
            const double encode = 65535.0 / 32768.0;
            Span<double> p = [Sample(_input[0], v.A / encode), Sample(_input[1], v.B / encode), Sample(_input[2], v.C / encode)];
            Span<int> base0 = stackalloc int[3];
            Span<double> f = stackalloc double[3];
            for (int a = 0; a < 3; a++)
            {
                double pos = Math.Clamp(p[a], 0, 1) * (_grid - 1);
                base0[a] = Math.Min(_grid - 2, (int)pos);
                f[a] = pos - base0[a];
            }
            double r = 0, g = 0, b = 0;
            for (int corner = 0; corner < 8; corner++)
            {
                double w = 1;
                int i0 = base0[0], i1 = base0[1], i2 = base0[2];
                if ((corner & 1) != 0) { w *= f[0]; i0++; } else w *= 1 - f[0];
                if ((corner & 2) != 0) { w *= f[1]; i1++; } else w *= 1 - f[1];
                if ((corner & 4) != 0) { w *= f[2]; i2++; } else w *= 1 - f[2];
                int at = ((i0 * _grid + i1) * _grid + i2) * 3;
                r += w * _clut[at];
                g += w * _clut[at + 1];
                b += w * _clut[at + 2];
            }
            return (Sample(_output[0], r), Sample(_output[1], g), Sample(_output[2], b));
        }
    }

    /// <summary>Converts a profile file to a .cube string.</summary>
    /// <exception cref="IccProfileException">The profile is not an RGB display profile with an XYZ PCS, or has no usable stage.</exception>
    public static (string Text, string Method, string SignalMode) Convert(byte[] profile, int size, Func<string, string> titleForMode)
    {
        if (size is < 2 or > 129) throw new IccProfileException("Unsupported 3D LUT size");
        if (profile.Length < 132 || Encoding.ASCII.GetString(profile, 12, 4) != "mntr" || Encoding.ASCII.GetString(profile, 16, 4) != "RGB " || Encoding.ASCII.GetString(profile, 20, 4) != "XYZ ")
        {
            throw new IccProfileException("The file is not a supported RGB display profile with XYZ PCS");
        }
        var tags = IccFile.TagMap(profile);
        string method = tags.TryGetValue("B2A0", out var b2a) && b2a.Length > 4 && Encoding.ASCII.GetString(b2a, 0, 4) == "mft2" ? "clut"
            : tags.ContainsKey("rXYZ") && tags.ContainsKey("gXYZ") && tags.ContainsKey("bXYZ") ? "matrix" : "";
        if (method.Length == 0) throw new IccProfileException("The profile has no convertible cLUT or matrix stage");
        ITransform transform = method == "clut" ? new Lut16Transform(b2a!) : new MatrixTransform(tags);
        string mode = IccFile.SignalMode(tags);
        double whiteNits = mode == "hdr10" ? IccFile.WhiteLuminance(tags) ?? throw new IccProfileException("An HDR profile needs its white luminance") : 1;
        var source = mode == "hdr10" ? RgbColorSpace.Bt2020 : RgbColorSpace.Bt709;
        var adapt = ChromaticAdaptation.AdaptationMatrix(Illuminants.D65Xyz, Illuminants.IccD50Xyz) ?? throw new IccProfileException("Chromatic adaptation failed");
        var toPcs = adapt * source.RgbToXyz;

        var text = new StringBuilder();
        text.Append("TITLE \"").Append(titleForMode(mode).Replace('"', '\'')).Append("\"\n");
        text.Append("LUT_3D_SIZE ").Append(size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        text.Append("DOMAIN_MIN 0.0 0.0 0.0\nDOMAIN_MAX 1.0 1.0 1.0\n");
        for (int bi = 0; bi < size; bi++)
        for (int gi = 0; gi < size; gi++)
        for (int ri = 0; ri < size; ri++)
        {
            double Lin(int i)
            {
                double v = i / (size - 1.0);
                return mode == "hdr10" ? Math.Min(1, TransferFunctions.PqDecode(v) / whiteNits) : TransferFunctions.SrgbDecodeBounded(v);
            }
            var xyz = toPcs.Transform(Lin(ri), Lin(gi), Lin(bi));
            var (r, g, b) = transform.Apply(xyz.A, xyz.B, xyz.C);
            text.Append(string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp(r, 0, 1):0.000000000} {Math.Clamp(g, 0, 1):0.000000000} {Math.Clamp(b, 0, 1):0.000000000}\n"));
        }
        return (text.ToString(), method, mode);
    }

    /// <summary>
    /// Converts a stored profile into "icc_&lt;stem&gt;_&lt;mode&gt;_&lt;unix time&gt;.cube" in the LUT folder,
    /// with a .json record of where it came from, so the 3D LUT workspace lists it.
    /// </summary>
    public static IccCubeResult ConvertToLibrary(string profilePath, string lutDirectory, int size = 65, DateTimeOffset? now = null)
    {
        if (size is not (17 or 33 or 65)) throw new IccProfileException("Unsupported 3D LUT size");
        var stem = Regex.Replace(Path.GetFileNameWithoutExtension(profilePath), "[^A-Za-z0-9._-]+", "_").TrimStart('.', '_').TrimEnd('_');
        if (stem.Length == 0) stem = "profile";
        var (text, method, mode) = Convert(File.ReadAllBytes(profilePath), size, m => $"{stem} {m} ICC correction");
        Directory.CreateDirectory(lutDirectory);
        long unix = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var file = $"icc_{stem}_{mode}_{unix.ToString(CultureInfo.InvariantCulture)}.cube";
        var path = Path.Combine(lutDirectory, file);
        File.WriteAllText(path, text);
        var sidecar = new Dictionary<string, object>
        {
            ["status"] = "ok",
            ["method"] = method == "clut" ? "icc_clut" : "icc_matrix",
            ["signal_mode"] = mode,
            ["source_profile"] = Path.GetFileName(profilePath),
            ["lut_size"] = size,
            ["cube_lut_size"] = size,
            ["cube_axis_order"] = "r-fastest",
            ["title"] = "ICC " + stem,
        };
        File.WriteAllText(Path.ChangeExtension(path, ".json"), JsonSerializer.Serialize(sidecar));
        return new IccCubeResult(file, path, size, mode, method);
    }
}
