using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Tpgc.Meters.Corrections;

/// <summary>
/// The binary EDR container ("EDR DATA1") used for i1 Display spectral corrections: a 600 byte
/// header, then per set a 128 byte DISPLAY DATA block, a 28 byte SPECTRAL DATA block and the
/// spectral values in watts as little-endian doubles, optionally followed by a CORRECTION DATA
/// curve that every set is multiplied by.
/// </summary>
public static partial class EdrFile
{
    /// <summary>The signature at the start of the file.</summary>
    public const string Signature = "EDR DATA1";

    private const int HeaderSize = 600;
    private const int DisplayBlockSize = 128;
    private const int SpectralBlockSize = 28;

    private static readonly (string Name, int Code)[] TechnologyCodes =
    [
        ("CUSTOM", 1), ("CRT", 2), ("LCD CCFL IPS", 3), ("LCD CCFL VPA", 4), ("LCD CCFL TFT", 5),
        ("LCD CCFL WIDE GAMUT IPS", 6), ("LCD CCFL WIDE GAMUT VPA", 7), ("LCD CCFL WIDE GAMUT TFT", 8),
        ("LCD WHITE LED IPS", 9), ("LCD WHITE LED VPA", 10), ("LCD WHITE LED TFT", 11),
        ("LCD RGB LED IPS", 12), ("LCD RGB LED VPA", 13), ("LCD RGB LED TFT", 14),
        ("LED OLED", 15), ("LED AMOLED", 16), ("PLASMA", 17), ("LCD RG PHOSPHOR", 18),
        ("PROJECTOR RGB FILTER WHEEL", 19), ("PROJECTOR RGBW FILTER WHEEL", 20), ("PROJECTOR RGBCMY FILTER WHEEL", 21),
        ("PROJECTOR", 22), ("LCD PFS PHOSPHOR", 23), ("LED WOLED", 24), ("LCD GB R PHOSPHOR IPS", 64),
    ];

    /// <summary>True when the bytes start with the EDR DATA1 signature and hold a full header.</summary>
    public static bool IsArgyllEdr(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && data[..Signature.Length].SequenceEqual(Encoding.ASCII.GetBytes(Signature));

    /// <summary>Reads the spectral sets of an EDR DATA1 file.</summary>
    /// <param name="data">The file.</param>
    /// <param name="wavelengths">Wavelength of each value.</param>
    /// <param name="sets">Spectral sets in mW, red, green, blue and (when present) white.</param>
    /// <exception cref="FormatException">The file is not a usable EDR.</exception>
    public static void Read(ReadOnlySpan<byte> data, out double[] wavelengths, out List<double[]> sets)
    {
        if (!IsArgyllEdr(data))
        {
            throw new FormatException("Not an EDR DATA1 file");
        }

        int setCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[0x164..]);
        double start = BinaryPrimitives.ReadDoubleLittleEndian(data[0x230..]);
        double end = BinaryPrimitives.ReadDoubleLittleEndian(data[0x238..]);
        double spacing = BinaryPrimitives.ReadDoubleLittleEndian(data[0x240..]);
        if (setCount is < 3 or > 100)
        {
            throw new FormatException($"EDR has an invalid data set count ({setCount})");
        }

        if (!(spacing > 0) || !(end > start))
        {
            throw new FormatException("EDR has an invalid wavelength range");
        }

        int bands = (int)(1.0 + (end - start) / spacing + 0.5);
        if (bands is < 10 or > 2000)
        {
            throw new FormatException($"EDR has an invalid band count ({bands})");
        }

        sets = [];
        int offset = HeaderSize;
        for (int set = 0; set < setCount; set++)
        {
            if (offset + DisplayBlockSize + SpectralBlockSize + 8 * bands > data.Length)
            {
                break;
            }

            if (!StartsWith(data[offset..], "DISPLAY DATA"))
            {
                throw new FormatException($"EDR set {set} is missing its DISPLAY DATA header");
            }

            offset += DisplayBlockSize;
            if (!StartsWith(data[offset..], "SPECTRAL DATA"))
            {
                throw new FormatException($"EDR set {set} is missing its SPECTRAL DATA header");
            }

            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 0x10)..]);
            if (count != bands)
            {
                throw new FormatException($"EDR set {set} has {count} bands, not {bands}");
            }

            offset += SpectralBlockSize;
            var values = new double[bands];
            for (int j = 0; j < bands; j++)
            {
                values[j] = BinaryPrimitives.ReadDoubleLittleEndian(data[(offset + 8 * j)..]) * 1000.0;
            }

            offset += 8 * bands;
            sets.Add(values);
        }

        if (sets.Count < 3)
        {
            throw new FormatException("EDR did not contain enough spectral sets");
        }

        if (sets.Count > 4)
        {
            sets.RemoveRange(4, sets.Count - 4);
        }

        double step = bands > 1 ? (end - start) / (bands - 1) : 1;
        wavelengths = Enumerable.Range(0, bands).Select(j => start + j * step).ToArray();

        // A genuine i1 Display EDR carries a correction curve that every sample is multiplied by.
        if (offset + 92 <= data.Length && StartsWith(data[offset..], "CORRECTION DATA"))
        {
            int correctionCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 0x50)..]);
            if (correctionCount is 351 or 401 && offset + 92 + 8 * correctionCount <= data.Length)
            {
                double correctionStart = 380.0;
                double correctionEnd = correctionCount == 401 ? 780.0 : 730.0;
                int correctionOffset = offset + 92;
                var curve = new double[correctionCount];
                for (int j = 0; j < correctionCount; j++)
                {
                    curve[j] = BinaryPrimitives.ReadDoubleLittleEndian(data[(correctionOffset + 8 * j)..]);
                }

                foreach (double[] values in sets)
                {
                    for (int j = 0; j < bands; j++)
                    {
                        values[j] *= CorrectionAt(curve, correctionStart, correctionEnd, wavelengths[j]);
                    }
                }
            }
        }
    }

    /// <summary>Converts an EDR DATA1 file to CCSS text.</summary>
    /// <exception cref="FormatException">The file is not a usable EDR.</exception>
    public static string ToCcss(ReadOnlySpan<byte> data, string profileName, string? originalFileName, DateTimeOffset created)
    {
        Read(data, out double[] wavelengths, out List<double[]> sets);
        return SpectralCorrection.Build(wavelengths, sets, profileName, originalFileName, "TPGC EDR import", created);
    }

    /// <summary>
    /// Writes a spectral correction as an EDR DATA1 file, each set resampled to 1 nm steps from
    /// 380 to 780 nm.
    /// </summary>
    /// <param name="correction">The correction.</param>
    /// <param name="fallbackName">Name used when the file has no descriptor or display.</param>
    /// <param name="created">Creation time to record.</param>
    public static byte[] Write(SpectralCorrection correction, string fallbackName, DateTimeOffset created)
    {
        ArgumentNullException.ThrowIfNull(correction);
        IReadOnlyList<SpectralSample> samples = correction.Samples;
        string description = correction.Title(fallbackName);
        string display = correction.Display.Length > 0 ? correction.Display : fallbackName;
        string tool = "TPGC CCSS export" + (correction.Originator.Length > 0 ? " - " + correction.Originator : string.Empty);
        int technology = TechnologyCode(correction.Technology, correction.Display, fallbackName);

        const int bands = 401;
        int size = HeaderSize + samples.Count * (DisplayBlockSize + SpectralBlockSize + 8 * bands);
        var data = new byte[size];
        Span<byte> span = data;
        WriteAscii(span, 0, Signature, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(span[24..], (ulong)Math.Max(0, created.ToUnixTimeSeconds()));
        WriteAscii(span, 32, Ascii(tool), 64);
        WriteAscii(span, 96, Ascii(description), 256);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x160..], (uint)technology);
        BinaryPrimitives.WriteUInt32LittleEndian(span[0x164..], (uint)samples.Count);
        WriteAscii(span, 360, Ascii(correction.Manufacturer), 64);
        WriteAscii(span, 424, Ascii(correction.ManufacturerId), 64);
        WriteAscii(span, 488, Ascii(display), 64);
        // 552: reserved word; 556: spectral data flag pair; 560: start, end and spacing in nm.
        BinaryPrimitives.WriteUInt16LittleEndian(span[556..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[558..], 1);
        BinaryPrimitives.WriteDoubleLittleEndian(span[0x230..], 380.0);
        BinaryPrimitives.WriteDoubleLittleEndian(span[0x238..], 780.0);
        BinaryPrimitives.WriteDoubleLittleEndian(span[0x240..], 1.0);

        int offset = HeaderSize;
        foreach (SpectralSample sample in samples)
        {
            WriteAscii(span, offset, "DISPLAY DATA", 12);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(offset + 80)..], 255);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(offset + 82)..], 255);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(offset + 84)..], 255);
            WriteAscii(span, offset + 86, "c", 2);
            offset += DisplayBlockSize;

            WriteAscii(span, offset, "SPECTRAL DATA", 16);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 16)..], bands);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 20)..], 0);
            WriteAscii(span, offset + 24, "0000", 4);
            offset += SpectralBlockSize;

            for (int nm = 380; nm <= 780; nm++)
            {
                double value = SpectralCorrection.Interpolate(correction.Wavelengths, sample.Values, nm);
                if (nm < correction.Wavelengths[0] - 1e-6 || nm > correction.Wavelengths[^1] + 1e-6)
                {
                    value = 0;
                }

                BinaryPrimitives.WriteDoubleLittleEndian(span[offset..], Math.Max(0, value) / 1000.0);
                offset += 8;
            }
        }

        return data;
    }

    /// <summary>The EDR technology code for a correction's technology text.</summary>
    public static int TechnologyCode(string? technology, string? display, string? name)
    {
        string text = string.Join(' ', new[] { technology, display, name }.Where(s => !string.IsNullOrEmpty(s))).ToUpperInvariant();
        text = SeparatorRegex().Replace(Ascii(text), " ");
        text = SpacesRegex().Replace(text, " ").Trim();
        foreach ((string key, int code) in TechnologyCodes)
        {
            if (text == key)
            {
                return code;
            }
        }

        bool ips = IpsRegex().IsMatch(text);
        bool vpa = !ips && VpaRegex().IsMatch(text);
        bool tft = !ips && !vpa && TftRegex().IsMatch(text);
        int Variant(int ipsCode) => ips ? ipsCode : vpa ? ipsCode + 1 : tft ? ipsCode + 2 : ipsCode;

        if (Regex.IsMatch(text, @"PROJECTOR\s+RGBCMY")) return 21;
        if (Regex.IsMatch(text, @"PROJECTOR\s+RGBW")) return 20;
        if (Regex.IsMatch(text, @"PROJECTOR\s+RGB")) return 19;
        if (text.Contains("PROJECTOR", StringComparison.Ordinal)) return 22;
        if (Regex.IsMatch(text, @"GB\s*R\s+PHOSPHOR")) return 64;
        if (Regex.IsMatch(text, @"PFS\s+PHOSPHOR")) return 23;
        if (Regex.IsMatch(text, @"RG\s+PHOSPHOR")) return 18;
        if (Regex.IsMatch(text, @"RGB\s+LED")) return Variant(12);
        if (Regex.IsMatch(text, @"(?:WHITE|W)\s*LED")) return Variant(9);
        if (Regex.IsMatch(text, @"WIDE\s+GAMUT\s+CCFL|WGCCFL|CCFL\s+WIDE\s+GAMUT")) return Variant(6);
        if (text.Contains("CCFL", StringComparison.Ordinal)) return Variant(3);
        if (Regex.IsMatch(text, @"WRGB\s+OLED|WOLED")) return 24;
        if (text.Contains("AMOLED", StringComparison.Ordinal)) return 16;
        if (text.Contains("OLED", StringComparison.Ordinal)) return 15;
        if (text.Contains("PLASMA", StringComparison.Ordinal)) return 17;
        if (text.Contains("CRT", StringComparison.Ordinal)) return 2;
        return 1;
    }

    private static double CorrectionAt(double[] curve, double start, double end, double nm)
    {
        if (nm <= start)
        {
            return curve[0];
        }

        if (nm >= end)
        {
            return curve[^1];
        }

        double t = (nm - start) / (end - start) * (curve.Length - 1);
        int i = Math.Min((int)t, curve.Length - 2);
        double f = t - i;
        return curve[i] + f * (curve[i + 1] - curve[i]);
    }

    private static bool StartsWith(ReadOnlySpan<byte> data, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        return data.Length >= bytes.Length && data[..bytes.Length].SequenceEqual(bytes);
    }

    private static void WriteAscii(Span<byte> span, int offset, string text, int width)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        bytes.AsSpan(0, Math.Min(bytes.Length, width)).CopyTo(span[offset..]);
    }

    private static string Ascii(string? text)
    {
        string single = (text ?? string.Empty).Replace("\r\n", " ").Replace('\n', ' ');
        single = NonPrintableRegex().Replace(single, string.Empty);
        return SpacesRegex().Replace(single, " ").Trim();
    }

    [GeneratedRegex(@"[^\x20-\x7E]", RegexOptions.CultureInvariant)]
    private static partial Regex NonPrintableRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacesRegex();

    [GeneratedRegex(@"[/_\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(@"\bIPS\b", RegexOptions.CultureInvariant)]
    private static partial Regex IpsRegex();

    [GeneratedRegex(@"\bVPA\b", RegexOptions.CultureInvariant)]
    private static partial Regex VpaRegex();

    [GeneratedRegex(@"\bTFT\b", RegexOptions.CultureInvariant)]
    private static partial Regex TftRegex();
}
