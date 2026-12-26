using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Calibration;

/// <summary>The command names the TV's calibration channel accepts.</summary>
public static class LgCalibrationCommands
{
    /// <summary>Enters calibration mode for a picture mode.</summary>
    public const string Start = "CAL_START";

    /// <summary>Leaves calibration mode and commits what was written.</summary>
    public const string End = "CAL_END";

    /// <summary>Enables (1) or disables (0) the 2.2 de-gamma stage.</summary>
    public const string DeGammaEnable = "1D_2_2_EN";

    /// <summary>Enables (1) or disables (0) the 0.45 re-gamma stage.</summary>
    public const string ReGammaEnable = "1D_0_45_EN";

    /// <summary>Writes the 1D LUT: three channels of 1024 unsigned 16-bit values.</summary>
    public const string Lut1d = "1D_DPG_DATA";

    /// <summary>Reads the 1D LUT back.</summary>
    public const string GetLut1d = "GET_1D_DPG_DATA";

    /// <summary>Writes the 3x3 matrix used with the BT.709 3D LUT: nine 32-bit floats.</summary>
    public const string Bt709Matrix = "BT709_3BY3_GAMUT_DATA";

    /// <summary>Writes the 3x3 matrix used with the BT.2020 3D LUT: nine 32-bit floats.</summary>
    public const string Bt2020Matrix = "BT2020_3BY3_GAMUT_DATA";

    /// <summary>Writes the BT.709 3D LUT.</summary>
    public const string Bt709Lut3d = "BT709_3D_LUT_DATA";

    /// <summary>Writes the BT.2020 3D LUT.</summary>
    public const string Bt2020Lut3d = "BT2020_3D_LUT_DATA";

    /// <summary>Reads a 3D LUT back.</summary>
    public const string GetLut3d = "GET_3D_LUT_DATA";

    /// <summary>Writes the HDR10 tone-map parameters: seven unsigned 16-bit values.</summary>
    public const string ToneMap = "1D_TONEMAP_PARAM";

    /// <summary>Writes the Dolby Vision display configuration text.</summary>
    public const string DolbyVisionConfig = "DOLBY_CFG_DATA";

    /// <summary>Sets the Brightness menu value while in calibration mode.</summary>
    public const string BrightnessUi = "BRIGHTNESS_UI_DATA";

    /// <summary>Sets the Contrast menu value while in calibration mode.</summary>
    public const string ContrastUi = "CONTRAST_UI_DATA";

    /// <summary>Sets the OLED light or backlight menu value while in calibration mode.</summary>
    public const string BacklightUi = "BACKLIGHT_UI_DATA";

    /// <summary>Sets the Colour menu value while in calibration mode.</summary>
    public const string ColorUi = "COLOR_UI_DATA";
}

/// <summary>A pair of commands that write and read back one 3D LUT slot.</summary>
/// <param name="Upload">The write command.</param>
/// <param name="Get">The read command.</param>
/// <param name="CallerSelected">True when the caller chose this pair rather than the built-in list.</param>
public sealed record LgLut3dCommandPair(string Upload, string Get, bool CallerSelected = false);

/// <summary>
/// The data block of a calibration command. The TV accepts three encodings:
/// little-endian unsigned 16-bit integers, little-endian 32-bit floats, and
/// plain text. All are sent base64-encoded in one message; the channel has
/// no chunking.
/// </summary>
public sealed class LgCalibrationData
{
    private LgCalibrationData(byte[] bytes, int count, string dataType, int? dataOpt)
    {
        Bytes = bytes;
        Count = count;
        DataType = dataType;
        DataOpt = dataOpt;
    }

    /// <summary>The encoded bytes, before base64.</summary>
    public byte[] Bytes { get; }

    /// <summary>The number of values (or characters, for text).</summary>
    public int Count { get; }

    /// <summary>The type name sent to the TV: "unsigned integer16", "float" or "unsigned char".</summary>
    public string DataType { get; }

    /// <summary>The option value sent with the data, or null to use the command's default.</summary>
    public int? DataOpt { get; }

    /// <summary>
    /// Encodes values as little-endian unsigned 16-bit integers. Fractions
    /// are truncated toward zero and values outside 0 to 65535 wrap, so
    /// clamp beforehand when that is not wanted.
    /// </summary>
    public static LgCalibrationData UInt16(IEnumerable<double> values, int? dataOpt = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = values as IReadOnlyCollection<double> ?? values.ToArray();
        var bytes = new byte[list.Count * 2];
        var offset = 0;
        foreach (var value in list)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), WrapUInt16(value));
            offset += 2;
        }

        return new LgCalibrationData(bytes, list.Count, "unsigned integer16", dataOpt);
    }

    /// <summary>Encodes values as little-endian unsigned 16-bit integers.</summary>
    public static LgCalibrationData UInt16(ReadOnlySpan<ushort> values, int? dataOpt = null)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        }

        return new LgCalibrationData(bytes, values.Length, "unsigned integer16", dataOpt);
    }

    /// <summary>Encodes values as little-endian IEEE 754 32-bit floats.</summary>
    public static LgCalibrationData Float(IEnumerable<double> values, int? dataOpt = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = values as IReadOnlyCollection<double> ?? values.ToArray();
        var bytes = new byte[list.Count * 4];
        var offset = 0;
        foreach (var value in list)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), (float)value);
            offset += 4;
        }

        return new LgCalibrationData(bytes, list.Count, "float", dataOpt);
    }

    /// <summary>Encodes text. The count sent to the TV is the number of bytes.</summary>
    public static LgCalibrationData Text(string text, int? dataOpt = null, string dataType = "unsigned char")
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        return new LgCalibrationData(bytes, bytes.Length, dataType, dataOpt);
    }

    /// <summary>The identity 3x3 matrix, as nine floats.</summary>
    public static LgCalibrationData IdentityMatrix(int? dataOpt = null) => Float([1, 0, 0, 0, 1, 0, 0, 0, 1], dataOpt);

    /// <summary>The nine-float block sent with CAL_START and CAL_END for HDR10 picture modes.</summary>
    public static LgCalibrationData HdrSessionBlock() => Float([0, 0, 0, 0, 0, 0, 0.0044, -0.0453, 1.0410]);

    /// <summary>The nine-zero-float block sent with CAL_START and CAL_END for SDR and Dolby Vision picture modes.</summary>
    public static LgCalibrationData ZeroSessionBlock() => Float([0, 0, 0, 0, 0, 0, 0, 0, 0]);

    internal static ushort WrapUInt16(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0;
        }

        var truncated = Math.Truncate(value);
        var wrapped = truncated % 65536.0;
        if (wrapped < 0)
        {
            wrapped += 65536.0;
        }

        return (ushort)wrapped;
    }
}

/// <summary>Builds the request payloads of the calibration channel.</summary>
public static class LgCalibrationPayloads
{
    /// <summary>The write endpoint, without its scheme.</summary>
    public const string WriteUri = "externalpq/setExternalPqData";

    /// <summary>The read endpoint, without its scheme.</summary>
    public const string ReadUri = "externalpq/getExternalPqData";

    /// <summary>
    /// Builds the payload of a write command. Every command carries the
    /// profile number, the program id and, when known, the picture mode.
    /// </summary>
    /// <param name="command">The command name.</param>
    /// <param name="data">The data block, or null for a command without data.</param>
    /// <param name="dataOpt">The option value used when the data block does not carry its own; defaults to 1.</param>
    /// <param name="calibrationMode">The internal picture-mode name, or empty to omit the picture mode.</param>
    public static JsonObject Write(string command, LgCalibrationData? data = null, int? dataOpt = null, string? calibrationMode = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        var payload = new JsonObject
        {
            ["command"] = command,
            ["profileNo"] = 0,
            ["programID"] = 1,
        };
        if (!string.IsNullOrEmpty(calibrationMode))
        {
            payload["picMode"] = LgCalibrationModeNames.WirePictureMode(calibrationMode);
        }

        if (data is not null)
        {
            payload["data"] = Convert.ToBase64String(data.Bytes);
            payload["dataCount"] = data.Count;
            payload["dataType"] = data.DataType;
            payload["dataOpt"] = data.DataOpt ?? dataOpt ?? 1;
        }

        return payload;
    }

    /// <summary>Builds the payload of a read command.</summary>
    public static JsonObject Read(string command)
    {
        ArgumentException.ThrowIfNullOrEmpty(command);
        return new JsonObject { ["command"] = command };
    }
}

/// <summary>Builders, decoders and comparisons for the TV's 1D and 3D LUTs.</summary>
public static partial class LgLuts
{
    /// <summary>The number of values in a 1D LUT: three channels of 1024 points.</summary>
    public const int Lut1dValueCount = 3072;

    [GeneratedRegex(@"no\s+file\s+path\s+from\s+tvservice", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoFilePath();

    /// <summary>
    /// The identity 1D LUT: for each of three channels, 1024 values rising
    /// in steps of 32 (0, 32, ... 32736).
    /// </summary>
    public static ushort[] Unity1d()
    {
        var lut = new ushort[Lut1dValueCount];
        for (var channel = 0; channel < 3; channel++)
        {
            for (var i = 0; i < 1024; i++)
            {
                lut[channel * 1024 + i] = (ushort)(i * 32);
            }
        }

        return lut;
    }

    /// <summary>Clamps 1D LUT values to 0..65535 after truncating fractions.</summary>
    public static ushort[] Clamp1d(IEnumerable<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.Select(v =>
        {
            var truncated = double.IsNaN(v) ? 0 : Math.Truncate(v);
            return (ushort)Math.Clamp(truncated, 0, 65535);
        }).ToArray();
    }

    /// <summary>The number of values in a 3D LUT of the given grid size: three per node.</summary>
    public static int Lut3dValueCount(int size) => (size <= 0 ? 33 : size) * (size <= 0 ? 33 : size) * (size <= 0 ? 33 : size) * 3;

    /// <summary>Returns 33 or 17 when the count is exactly a full cube of that size, otherwise 0.</summary>
    public static int Lut3dSizeFromCount(long count) => count == Lut3dValueCount(33) ? 33 : count == Lut3dValueCount(17) ? 17 : 0;

    /// <summary>
    /// The identity 3D LUT. Nodes are ordered with blue outermost, then
    /// green, then red innermost; each node holds red, green and blue as
    /// 12-bit values.
    /// </summary>
    public static ushort[] Unity3d(int size = 33)
    {
        if (size <= 0)
        {
            size = 33;
        }

        var axis = new ushort[size];
        for (var i = 0; i < size; i++)
        {
            var value = (int)((i * 4096.0 / (size - 1)) + 0.5);
            axis[i] = (ushort)Math.Min(value, 4095);
        }

        var lut = new ushort[size * size * size * 3];
        var offset = 0;
        for (var b = 0; b < size; b++)
        {
            for (var g = 0; g < size; g++)
            {
                for (var r = 0; r < size; r++)
                {
                    lut[offset++] = axis[r];
                    lut[offset++] = axis[g];
                    lut[offset++] = axis[b];
                }
            }
        }

        return lut;
    }

    /// <summary>True when the values form a complete 17- or 33-point cube of 12-bit values.</summary>
    public static bool IsValidLut3d(ReadOnlySpan<ushort> lut)
    {
        if (Lut3dSizeFromCount(lut.Length) == 0)
        {
            return false;
        }

        foreach (var value in lut)
        {
            if (value > 4095)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Decodes a 1D LUT from a read reply's payload, or returns null when it is absent or too short.</summary>
    public static ushort[]? Decode1d(JsonObject? payload)
    {
        var raw = DecodeData(payload);
        if (raw is null || raw.Length < Lut1dValueCount * 2)
        {
            return null;
        }

        return ToUInt16(raw.AsSpan(0, Lut1dValueCount * 2));
    }

    /// <summary>How many values a read reply says it holds, or how many its data holds when it does not say; 0 for neither.</summary>
    public static long DeclaredValueCount(JsonObject? payload)
    {
        if (payload is null)
        {
            return 0;
        }

        return LgJson.TryNumber(payload["dataCount"], out var count) && count > 0 ? (long)count : (DecodeData(payload)?.Length ?? 0) / 2;
    }

    /// <summary>
    /// Decodes a 3D LUT from a read reply's payload. The grid size is taken
    /// from the reply's value count, or from the data length when the count
    /// is missing. Returns null when the payload is not a full cube.
    /// </summary>
    public static ushort[]? Decode3d(JsonObject? payload, out int size)
    {
        size = 0;
        var raw = DecodeData(payload);
        if (raw is null)
        {
            return null;
        }

        var declared = LgJson.TryNumber(payload!["dataCount"], out var count) ? Lut3dSizeFromCount((long)Math.Truncate(count)) : 0;
        if (declared == 0 && raw.Length % 2 == 0)
        {
            declared = Lut3dSizeFromCount(raw.Length / 2);
        }

        if (declared == 0)
        {
            return null;
        }

        var bytes = Lut3dValueCount(declared) * 2;
        if (raw.Length < bytes)
        {
            return null;
        }

        size = declared;
        return ToUInt16(raw.AsSpan(0, bytes));
    }

    /// <summary>True when two LUTs have the same length and values.</summary>
    public static bool Matches(ReadOnlySpan<ushort> actual, ReadOnlySpan<ushort> expected) => actual.SequenceEqual(expected);

    /// <summary>
    /// Compares a 1D LUT read from the TV with the one that was written.
    /// Some TVs return each channel rescaled so that its last point is
    /// slightly lower than written (by at most 128); such a channel matches
    /// when every point is within one count of the rescaled value.
    /// </summary>
    public static bool Matches1dReadback(ReadOnlySpan<ushort> actual, ReadOnlySpan<ushort> expected)
    {
        if (actual.Length != Lut1dValueCount || expected.Length != Lut1dValueCount)
        {
            return false;
        }

        for (var channel = 0; channel < 3; channel++)
        {
            var a = actual.Slice(channel * 1024, 1024);
            var e = expected.Slice(channel * 1024, 1024);
            if (!a.SequenceEqual(e) && !ChannelMatchesScaled(a, e))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Explains why a 1D LUT read produced no LUT: "no-file-path-from-tvservice",
    /// "failed-getter", "empty-lut-readback" or "unreadable-lut-payload".
    /// Empty when there is no reply at all.
    /// </summary>
    public static string ReadbackUnavailableReason(LgMessage? response)
    {
        if (response is null)
        {
            return string.Empty;
        }

        var failure = LgResponses.Failure(response);
        var payload = response.Payload;
        if (failure.Failed)
        {
            var detail = string.Join(" ", new[] { failure.Message, response.Error, LgJson.TextIfSet(payload, "errorMessage"), LgJson.TextIfSet(payload, "errorText") }.Where(s => s.Length != 0));
            return NoFilePath().IsMatch(detail) ? "no-file-path-from-tvservice" : "failed-getter";
        }

        return LgJson.TextIfSet(payload, "data").Length == 0 ? "empty-lut-readback" : "unreadable-lut-payload";
    }

    /// <summary>
    /// Lists the 3D LUT command pairs to try, in order. A pair chosen by the
    /// caller goes first; when the caller chose the BT.2020 slot, only that
    /// pair is tried so an HDR LUT can never land in an SDR slot.
    /// </summary>
    public static IReadOnlyList<LgLut3dCommandPair> OrderedLut3dCommands(string? uploadCommand = null, string? getCommand = null)
    {
        var candidates = new List<LgLut3dCommandPair>
        {
            new("BT709_3D_LUT_DATA", "GET_3D_LUT_DATA"),
            new("3D_LUT_DATA", "GET_3D_LUT_DATA"),
            new("3D_DPG_DATA", "GET_3D_DPG_DATA"),
            new("BT2020_3D_LUT_DATA", "GET_3D_LUT_DATA"),
            new("3D_LUT_BT709_DATA", "GET_3D_LUT_BT709_DATA"),
        };
        if (!string.IsNullOrEmpty(uploadCommand) && !string.IsNullOrEmpty(getCommand))
        {
            var selected = new LgLut3dCommandPair(uploadCommand, getCommand, true);
            if (uploadCommand == LgCalibrationCommands.Bt2020Lut3d)
            {
                return [selected];
            }

            candidates.Insert(0, selected);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return candidates.Where(c => seen.Add(c.Upload + "|" + c.Get)).ToArray();
    }

    private static bool ChannelMatchesScaled(ReadOnlySpan<ushort> actual, ReadOnlySpan<ushort> expected)
    {
        if (actual[0] != 0 || expected[0] != 0)
        {
            return false;
        }

        int actualMax = actual[1023], expectedMax = expected[1023];
        if (actualMax <= 0 || expectedMax <= 0)
        {
            return false;
        }

        var compression = expectedMax - actualMax;
        if (compression is < 0 or > 128)
        {
            return false;
        }

        for (var i = 0; i < 1024; i++)
        {
            var scaled = (double)expected[i] * actualMax / expectedMax;
            var floor = (int)scaled;
            var round = (int)(scaled + 0.5);
            if (Math.Abs(actual[i] - floor) > 1 && Math.Abs(actual[i] - round) > 1)
            {
                return false;
            }
        }

        return true;
    }

    private static byte[]? DecodeData(JsonObject? payload)
    {
        var encoded = LgJson.TextIfSet(payload, "data");
        if (encoded.Length == 0)
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static ushort[] ToUInt16(ReadOnlySpan<byte> bytes)
    {
        var values = new ushort[bytes.Length / 2];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(i * 2, 2));
        }

        return values;
    }
}
