using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace Tpgc.Lg.Calibration;

/// <summary>
/// The number range a TV takes its calibration LUTs in. Every table in the application uses the
/// range of the 33-point sets: 0 to 32767 for the 1D LUT and 0 to 4095 for the 3D LUT. The
/// 17-point sets take other ranges, so the values are converted on their way to the TV and back,
/// and nowhere else.
/// </summary>
/// <param name="Maximum1d">The largest 1D LUT value the TV takes.</param>
/// <param name="Maximum3d">The largest 3D LUT value the TV takes.</param>
public readonly record struct LgLutRange(int Maximum1d, int Maximum3d)
{
    /// <summary>The range of the 33-point sets, which needs no conversion.</summary>
    public static LgLutRange Standard { get; } = new(32767, 4095);

    private enum Kind { None, One, Three }

    private static Kind KindOf(string command) => command switch
    {
        LgCalibrationCommands.Lut1d or LgCalibrationCommands.GetLut1d => Kind.One,
        _ when command.EndsWith("3D_LUT_DATA", StringComparison.Ordinal) || command.EndsWith("3D_DPG_DATA", StringComparison.Ordinal)
            || command.EndsWith("3D_LUT_BT709_DATA", StringComparison.Ordinal) => Kind.Three,
        _ => Kind.None,
    };

    private bool Converts(Kind kind) => (kind == Kind.One && Maximum1d < 32767) || (kind == Kind.Three && Maximum3d != 4095);

    // 1023 is the 1024 entries 0, 1, 2 where the larger range has 0, 32, 64.
    private int ToTv(Kind kind, int value)
    {
        if (kind == Kind.One) return Math.Min((int)((value * (double)(Maximum1d + 1) / 32768) + 0.5), Maximum1d);
        return value >= 4095 ? Maximum3d : Math.Min((int)((value * (double)(Maximum3d + 1) / 4096) + 0.5), Maximum3d);
    }

    private int FromTv(Kind kind, int value)
    {
        if (kind == Kind.One) return (int)(value * 32768.0 / (Maximum1d + 1));
        return value >= Maximum3d ? 4095 : Math.Min((int)((value * 4096.0 / (Maximum3d + 1)) + 0.5), 4095);
    }

    /// <summary>The data block to send for a command, in the TV's range. Anything but a LUT is returned as it is.</summary>
    public LgCalibrationData? ToTv(string command, LgCalibrationData? data)
    {
        var kind = KindOf(command);
        if (data is null || data.Bytes.Length == 0 || data.DataType != "unsigned integer16" || !Converts(kind)) return data;
        var values = new ushort[data.Bytes.Length / 2];
        for (var i = 0; i < values.Length; i++) values[i] = (ushort)ToTv(kind, BinaryPrimitives.ReadUInt16LittleEndian(data.Bytes.AsSpan(i * 2)));
        return LgCalibrationData.UInt16(values, data.DataOpt);
    }

    /// <summary>Changes the LUT in a read reply back to the application's range.</summary>
    public void FromTv(string command, JsonObject? payload)
    {
        var kind = KindOf(command);
        if (payload is null || !Converts(kind) || payload["data"] is not JsonValue node || !node.TryGetValue(out string? text) || string.IsNullOrEmpty(text)) return;
        var bytes = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, bytes, out var length) || length == 0 || length % 2 != 0) return;
        for (var i = 0; i < length; i += 2)
        {
            var value = FromTv(kind, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i)));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i), (ushort)value);
        }

        payload["data"] = Convert.ToBase64String(bytes, 0, length);
    }

    /// <summary>What a LUT looks like after the TV has stored it, for comparing a readback.</summary>
    public ushort[] AsStored(string command, ReadOnlySpan<ushort> lut)
    {
        var kind = KindOf(command);
        var stored = lut.ToArray();
        if (!Converts(kind)) return stored;
        for (var i = 0; i < stored.Length; i++) stored[i] = (ushort)FromTv(kind, ToTv(kind, stored[i]));
        return stored;
    }
}
