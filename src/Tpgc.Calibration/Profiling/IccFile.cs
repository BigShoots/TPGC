using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Profiling;

/// <summary>One tag of an ICC profile: its four-character signature and data.</summary>
public sealed record IccTag(string Signature, byte[] Data)
{
    /// <summary>The type signature at the start of the data ("curv", "mft2", "XYZ " ...).</summary>
    public string Type => Data.Length >= 4 ? Encoding.ASCII.GetString(Data, 0, 4) : "";
}

/// <summary>The header fields the profile report shows.</summary>
public sealed record IccHeaderInfo
{
    public string IccVersion { get; init; } = "";
    public string ProfileClass { get; init; } = "";
    public string ColorSpace { get; init; } = "";
    public string Pcs { get; init; } = "";
    public string RenderingIntent { get; init; } = "";
    public int TagCount { get; init; }
    public long SizeBytes { get; init; }
    public string SizeLabel { get; init; } = "";
}

/// <summary>Reads and rewrites ICC profiles at the tag level.</summary>
public static class IccFile
{
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    private static double S15(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data[offset..]) / 65536.0;

    /// <summary>The tags in table order.</summary>
    /// <exception cref="IccProfileException">The file is not an ICC profile or its tag table is damaged.</exception>
    public static List<IccTag> ReadTags(byte[] profile)
    {
        if (profile.Length < 132 || Encoding.ASCII.GetString(profile, 36, 4) != "acsp") throw new IccProfileException("The file is not a valid ICC profile");
        uint count = U32(profile, 128);
        if (count > 256 || 132 + count * 12 > profile.Length) throw new IccProfileException("ICC tag table is invalid");
        var tags = new List<IccTag>();
        for (int i = 0; i < count; i++)
        {
            int start = 132 + i * 12;
            string signature = Encoding.ASCII.GetString(profile, start, 4);
            uint offset = U32(profile, start + 4), size = U32(profile, start + 8);
            if (offset + (long)size > profile.Length) throw new IccProfileException("ICC tag data is invalid");
            tags.Add(new IccTag(signature, profile.AsSpan((int)offset, (int)size).ToArray()));
        }
        return tags;
    }

    /// <summary>Tags by signature (the first of each).</summary>
    public static Dictionary<string, byte[]> TagMap(byte[] profile)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var tag in ReadTags(profile)) map.TryAdd(tag.Signature, tag.Data);
        return map;
    }

    /// <summary>
    /// Rebuilds a profile with tags replaced, added (new signatures go at the end) or removed (null).
    /// The profile ID is cleared because the content changed.
    /// </summary>
    public static byte[] Rebuild(byte[] profile, IReadOnlyDictionary<string, byte[]?> replacements)
    {
        var original = ReadTags(profile);
        var tags = new List<(string Signature, byte[] Data)>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in original)
        {
            if (replacements.TryGetValue(tag.Signature, out var replacement))
            {
                if (done.Add(tag.Signature) && replacement is not null) tags.Add((tag.Signature, replacement));
            }
            else tags.Add((tag.Signature, tag.Data));
        }
        foreach (var (signature, data) in replacements)
        {
            if (!done.Contains(signature) && data is not null) tags.Add((signature, data));
        }

        using var body = new MemoryStream();
        var header = profile.AsSpan(0, 128).ToArray();
        Array.Clear(header, 84, 16);
        body.Write(header);
        int offset = 128 + 4 + tags.Count * 12;
        var table = new byte[4 + tags.Count * 12];
        BinaryPrimitives.WriteUInt32BigEndian(table, (uint)tags.Count);
        using var blocks = new MemoryStream();
        for (int i = 0; i < tags.Count; i++)
        {
            int padding = (4 - offset % 4) % 4;
            blocks.Write(new byte[padding]);
            offset += padding;
            Encoding.ASCII.GetBytes(tags[i].Signature, 0, 4, table, 4 + i * 12);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8 + i * 12), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(12 + i * 12), (uint)tags[i].Data.Length);
            blocks.Write(tags[i].Data);
            offset += tags[i].Data.Length;
        }
        body.Write(table);
        blocks.Position = 0;
        blocks.CopyTo(body);
        var result = body.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(result, (uint)result.Length);
        return result;
    }

    /// <summary>The header fields: version, class, colour spaces, intent, tag count and size.</summary>
    public static IccHeaderInfo Header(byte[] profile)
    {
        if (profile.Length < 132) return new IccHeaderInfo();
        uint size = U32(profile, 0);
        string Sig(int offset) => Encoding.ASCII.GetString(profile, offset, 4).Trim();
        string cls = Sig(12);
        uint intent = U32(profile, 64);
        return new IccHeaderInfo
        {
            IccVersion = string.Create(CultureInfo.InvariantCulture, $"{profile[8]}.{profile[9] >> 4}.{profile[9] & 0x0F}"),
            ProfileClass = cls switch { "mntr" => "Display device profile", "link" => "Device link profile", _ => cls },
            ColorSpace = Sig(16),
            Pcs = Sig(20),
            RenderingIntent = intent switch
            {
                0 => "Perceptual intent",
                1 => "Relative colorimetric intent",
                2 => "Saturation intent",
                3 => "Absolute colorimetric intent",
                _ => "Intent " + intent.ToString(CultureInfo.InvariantCulture),
            },
            TagCount = (int)U32(profile, 128),
            SizeBytes = size,
            SizeLabel = (size / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KiB",
        };
    }

    // ---- Tag builders ----

    private static byte[] S15Bytes(double value)
    {
        if (!(value > -32768 && value < 32768)) throw new IccProfileException("A profile value is outside the s15Fixed16 range");
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, (int)Math.Round(value * 65536.0, MidpointRounding.ToEven));
        return bytes;
    }

    /// <summary>An XYZType tag.</summary>
    public static byte[] XyzTag(double x, double y, double z) => [.. "XYZ "u8, 0, 0, 0, 0, .. S15Bytes(x), .. S15Bytes(y), .. S15Bytes(z)];

    /// <summary>A textType tag.</summary>
    public static byte[] TextTag(string text) => [.. "text"u8, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(text), 0];

    /// <summary>An ICC v4.4 cicpType tag.</summary>
    public static byte[] CicpTag(Cicp cicp) =>
        [.. "cicp"u8, 0, 0, 0, 0, (byte)cicp.ColourPrimaries, (byte)cicp.TransferCharacteristics, (byte)cicp.MatrixCoefficients, (byte)cicp.FullRange];

    /// <summary>A vcgt table tag: three channels of 16-bit entries.</summary>
    public static byte[] VcgtTag(IReadOnlyList<double[]> curves)
    {
        int entries = curves[0].Length;
        var data = new byte[18 + 3 * entries * 2];
        "vcgt"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 0);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12), 3);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(14), (ushort)entries);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), 2);
        int at = 18;
        foreach (var curve in curves)
        {
            foreach (var v in curve)
            {
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)Math.Clamp((int)Math.Round(v * 65535.0, MidpointRounding.ToEven), 0, 65535));
                at += 2;
            }
        }
        return data;
    }

    /// <summary>
    /// A Microsoft MHC2 tag: minimum and peak luminance, a 3x4 matrix (the last column zero) and
    /// three per-channel adjustment curves of the same length.
    /// </summary>
    public static byte[] Mhc2Tag(double minLuminance, double peakLuminance, double[,] matrix, IReadOnlyList<double[]> curves)
    {
        int entries = curves[0].Length;
        const int header = 36;
        int matrixOffset = header, lut0 = matrixOffset + 48, lutBytes = 8 + entries * 4;
        using var data = new MemoryStream();
        void U(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); data.Write(b); }
        data.Write("MHC2"u8);
        U(0);
        U((uint)entries);
        data.Write(S15Bytes(minLuminance));
        data.Write(S15Bytes(peakLuminance));
        U((uint)matrixOffset);
        U((uint)lut0);
        U((uint)(lut0 + lutBytes));
        U((uint)(lut0 + 2 * lutBytes));
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++) data.Write(S15Bytes(matrix[r, c]));
            data.Write(S15Bytes(0));
        }
        foreach (var curve in curves)
        {
            data.Write("sf32"u8);
            U(0);
            foreach (var v in curve) data.Write(S15Bytes(v));
        }
        return data.ToArray();
    }

    // ---- Tag readers ----

    /// <summary>The curves of a vcgt table tag, or null when there is none or it is a formula.</summary>
    public static double[][]? ReadVcgt(byte[]? tag)
    {
        if (tag is null || tag.Length < 18 || Encoding.ASCII.GetString(tag, 0, 4) != "vcgt" || U32(tag, 8) != 0) return null;
        int channels = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(12));
        int entries = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(14));
        int size = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(16));
        if (channels != 3 || entries < 2 || size is not (1 or 2) || 18 + 3 * entries * size > tag.Length) return null;
        var curves = new double[3][];
        int at = 18;
        for (int c = 0; c < 3; c++)
        {
            curves[c] = new double[entries];
            for (int i = 0; i < entries; i++)
            {
                curves[c][i] = size == 2 ? BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(at)) / 65535.0 : tag[at] / 255.0;
                at += size;
            }
        }
        return curves;
    }

    /// <summary>An MHC2 tag's luminance, matrix and curves, or null.</summary>
    public static (double Min, double Peak, double[,] Matrix, double[][] Curves)? ReadMhc2(byte[]? tag)
    {
        if (tag is null || tag.Length < 36 || Encoding.ASCII.GetString(tag, 0, 4) != "MHC2") return null;
        int entries = (int)U32(tag, 8);
        double min = S15(tag, 12), peak = S15(tag, 16);
        int matrixOffset = (int)U32(tag, 20);
        if (entries < 2 || matrixOffset + 48 > tag.Length) return null;
        var matrix = new double[3, 3];
        for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) matrix[r, c] = S15(tag, matrixOffset + (r * 4 + c) * 4);
        var curves = new double[3][];
        for (int ch = 0; ch < 3; ch++)
        {
            int offset = (int)U32(tag, 24 + ch * 4);
            if (offset + 8 + entries * 4 > tag.Length) return null;
            curves[ch] = new double[entries];
            for (int i = 0; i < entries; i++) curves[ch][i] = S15(tag, offset + 8 + i * 4);
        }
        return (min, peak, matrix, curves);
    }

    /// <summary>The table of a curv tag (a gamma is tabulated with 4096 entries).</summary>
    /// <exception cref="IccProfileException">The tag is not a curv.</exception>
    public static double[] ReadCurve(byte[]? tag)
    {
        if (tag is null || tag.Length < 12 || Encoding.ASCII.GetString(tag, 0, 4) != "curv") throw new IccProfileException("ICC tone curve is unsupported");
        int count = (int)U32(tag, 8);
        if (count == 0) return [0, 1];
        if (count == 1)
        {
            double gamma = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(12)) / 256.0;
            return Enumerable.Range(0, 4096).Select(i => Math.Pow(i / 4095.0, gamma)).ToArray();
        }
        if (12 + count * 2 > tag.Length) throw new IccProfileException("ICC tone curve is truncated");
        var values = new double[count];
        for (int i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(12 + i * 2)) / 65535.0;
        return values;
    }

    /// <summary>The value of an XYZType tag, or null.</summary>
    public static (double X, double Y, double Z)? ReadXyz(byte[]? tag)
    {
        if (tag is null || tag.Length < 20 || Encoding.ASCII.GetString(tag, 0, 4) != "XYZ ") return null;
        return (S15(tag, 8), S15(tag, 12), S15(tag, 16));
    }

    /// <summary>The text of a text, textDescription or multi-localised (first record) tag, or null.</summary>
    public static string? ReadText(byte[]? tag)
    {
        if (tag is null || tag.Length < 9) return null;
        switch (Encoding.ASCII.GetString(tag, 0, 4))
        {
            case "text":
                return Encoding.ASCII.GetString(tag, 8, tag.Length - 8).TrimEnd('\0');
            case "desc":
            {
                if (tag.Length < 12) return null;
                long count = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(8));
                if (count <= 0 || 12 + count > tag.Length) return null;
                return Encoding.ASCII.GetString(tag, 12, (int)count).TrimEnd('\0');
            }
            case "mluc":
            {
                if (tag.Length < 28 || BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(8)) == 0) return null;
                long length = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(20)), offset = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(24));
                if (offset + length > tag.Length) return null;
                return Encoding.BigEndianUnicode.GetString(tag, (int)offset, (int)length).TrimEnd('\0');
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// The absolute luminance of the profile's white: LUMINANCE_XYZ_CDM2 of the characterization
    /// embedded in the targ tag, or the lumi tag.
    /// </summary>
    public static double? WhiteLuminance(IReadOnlyDictionary<string, byte[]> tags)
    {
        foreach (var name in new[] { "targ", "CIED", "DevD" })
        {
            if (ReadText(tags.GetValueOrDefault(name)) is not { } text) continue;
            var m = Regex.Match(text, "LUMINANCE_XYZ_CDM2\\s*\"\\s*[-0-9.eE+]+\\s+([-0-9.eE+]+)");
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && y > 0) return y;
        }
        return ReadXyz(tags.GetValueOrDefault("lumi")) is { } lumi && lumi.Y > 0 ? lumi.Y : null;
    }

    /// <summary>
    /// The signal mode the profile was made for: hdr10 when its CICP tag names PQ or HLG, or its
    /// MHC2 tag has a calibrated peak of 250 cd/m2 or more, otherwise sdr.
    /// </summary>
    public static string SignalMode(IReadOnlyDictionary<string, byte[]> tags)
    {
        if (tags.GetValueOrDefault("cicp") is { Length: >= 12 } cicp) return cicp[9] is 16 or 18 ? "hdr10" : "sdr";
        if (ReadMhc2(tags.GetValueOrDefault("MHC2")) is { } mhc2 && mhc2.Peak >= 250) return "hdr10";
        return "sdr";
    }
}
