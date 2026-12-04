using System.Buffers.Binary;
using System.Text;

namespace Tpgc.Generators.MadTpg;

/// <summary>One message of the madTPG network protocol.</summary>
/// <param name="ProcessId">Process id of the sender.</param>
/// <param name="Module">Eight bytes identifying the sending module.</param>
/// <param name="CommandNo">Number of the command; a reply repeats the number it answers.</param>
/// <param name="Component">Component the message is for: "madTPG", or empty during the greeting.</param>
/// <param name="Instance">Eight bytes identifying the madTPG instance.</param>
/// <param name="Command">Command name, for example "ShowRGB" or "reply".</param>
/// <param name="Params">Parameters: text for most commands, binary for a few.</param>
public sealed record MadTpgPacket(uint ProcessId, byte[] Module, int CommandNo, string Component, byte[] Instance, string Command, byte[] Params)
{
    /// <summary>The parameters read as plain text.</summary>
    public string ParamsText => Encoding.Latin1.GetString(Params);
}

/// <summary>
/// Framing of the madTPG network protocol. All integers are little-endian.
/// <code>
/// packet = "mad." int32 length, uint32 crc32 of the first 8 bytes, data[length]
/// data   = int32 processId, 8-byte module, int32 commandNo,
///          int32 n, component[n], 8-byte instance,
///          int32 n, command[n], int32 n, params[n]
/// </code>
/// </summary>
public static class MadTpgProtocol
{
    /// <summary>The ports madTPG may listen on, in the order they are tried.</summary>
    public static IReadOnlyList<int> DefaultPorts { get; } = [60562, 51130, 54184, 41916, 19902];

    /// <summary>Largest message accepted, to keep a corrupt length from exhausting memory.</summary>
    public const int MaxPacketLength = 512 * 1024 * 1024;

    private const int HeaderLength = 12;
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>The standard CRC-32 (polynomial 0xEDB88320) of <paramref name="data"/>.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>Text encoded the way the greeting carries it: UTF-16, low byte first.</summary>
    public static byte[] Utf16(string text) => Encoding.Unicode.GetBytes(text);

    /// <summary>Builds the bytes of one message, header included.</summary>
    public static byte[] Encode(MadTpgPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Module.Length != 8 || packet.Instance.Length != 8)
            throw new ArgumentException("Module and instance must be eight bytes each.", nameof(packet));
        var component = Encoding.Latin1.GetBytes(packet.Component);
        var command = Encoding.Latin1.GetBytes(packet.Command);
        var dataLength = 4 + 8 + 4 + 4 + component.Length + 8 + 4 + command.Length + 4 + packet.Params.Length;
        var bytes = new byte[HeaderLength + dataLength];
        var span = bytes.AsSpan();
        "mad."u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], dataLength);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], Crc32(span[..8]));
        var o = HeaderLength;
        BinaryPrimitives.WriteUInt32LittleEndian(span[o..], packet.ProcessId); o += 4;
        packet.Module.CopyTo(span[o..]); o += 8;
        BinaryPrimitives.WriteInt32LittleEndian(span[o..], packet.CommandNo); o += 4;
        BinaryPrimitives.WriteInt32LittleEndian(span[o..], component.Length); o += 4;
        component.CopyTo(span[o..]); o += component.Length;
        packet.Instance.CopyTo(span[o..]); o += 8;
        BinaryPrimitives.WriteInt32LittleEndian(span[o..], command.Length); o += 4;
        command.CopyTo(span[o..]); o += command.Length;
        BinaryPrimitives.WriteInt32LittleEndian(span[o..], packet.Params.Length); o += 4;
        packet.Params.CopyTo(span[o..]);
        return bytes;
    }

    /// <summary>
    /// Reads one message from the start of <paramref name="buffer"/>. Returns false when
    /// the buffer does not hold a whole message yet.
    /// </summary>
    /// <param name="buffer">Bytes received so far.</param>
    /// <param name="packet">The message, when one was read.</param>
    /// <param name="consumed">How many bytes the message used.</param>
    /// <exception cref="InvalidDataException">The bytes are not a valid madTPG message.</exception>
    public static bool TryDecode(ReadOnlySpan<byte> buffer, out MadTpgPacket? packet, out int consumed)
    {
        packet = null;
        consumed = 0;
        if (buffer.Length < HeaderLength) return false;
        if (!buffer[..4].SequenceEqual("mad."u8) || Crc32(buffer[..8]) != BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..]))
            throw new InvalidDataException("Invalid packet from madTPG");
        var length = BinaryPrimitives.ReadInt32LittleEndian(buffer[4..]);
        if (length < 0 || length > MaxPacketLength) throw new InvalidDataException("Invalid packet from madTPG");
        if (buffer.Length < HeaderLength + length) return false;

        var data = buffer.Slice(HeaderLength, length);
        try
        {
            var o = 0;
            var processId = BinaryPrimitives.ReadUInt32LittleEndian(data[o..]); o += 4;
            var module = data.Slice(o, 8).ToArray(); o += 8;
            var commandNo = BinaryPrimitives.ReadInt32LittleEndian(data[o..]); o += 4;
            var n = BinaryPrimitives.ReadInt32LittleEndian(data[o..]); o += 4;
            var component = Encoding.Latin1.GetString(data.Slice(o, n)); o += n;
            var instance = data.Slice(o, 8).ToArray(); o += 8;
            n = BinaryPrimitives.ReadInt32LittleEndian(data[o..]); o += 4;
            var command = Encoding.Latin1.GetString(data.Slice(o, n)); o += n;
            n = BinaryPrimitives.ReadInt32LittleEndian(data[o..]); o += 4;
            var parameters = data.Slice(o, n).ToArray();
            packet = new MadTpgPacket(processId, module, commandNo, component, instance, command, parameters);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new InvalidDataException("Invalid packet from madTPG");
        }
        consumed = HeaderLength + length;
        return true;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
