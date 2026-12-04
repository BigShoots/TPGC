using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Tpgc.Generators.Tests;

internal sealed record ReceivedCommand(uint ProcessId, int CommandNo, string Component, byte[] Instance, string Command, byte[] Params)
{
    public string Text => Encoding.Latin1.GetString(Params);
}

/// <summary>
/// An in-process stand-in for madTPG. It checks the framing and checksum of everything it
/// receives with its own implementation, answers the greeting and replies to commands.
/// </summary>
internal sealed class FakeMadTpg : IAsyncDisposable
{
    public static readonly byte[] InstanceId = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<ReceivedCommand> _received = [];
    private readonly List<string> _framingErrors = [];
    private readonly Task _loop;
    private TcpClient? _current;

    public FakeMadTpg()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    /// <summary>
    /// Process id announced in the greeting. On one host the end with the larger process
    /// id confirms the session, so 1 makes the client confirm and a huge value makes this
    /// fake confirm.
    /// </summary>
    public uint ProcessId { get; set; } = 1;

    /// <summary>When false the fake never sends its greeting.</summary>
    public bool AnswerHello { get; set; } = true;

    /// <summary>When true the greeting is sent with a wrong checksum.</summary>
    public bool CorruptHello { get; set; }

    public bool HdrButtonPressed { get; set; }

    /// <summary>Answers a command: reply bytes, or null to stay silent. Unset means the standard answers.</summary>
    public Func<ReceivedCommand, byte[]?>? Responder { get; set; }

    public int Connections { get; private set; }

    public IReadOnlyList<ReceivedCommand> Received
    {
        get { lock (_received) return _received.ToArray(); }
    }

    public IReadOnlyList<string> FramingErrors
    {
        get { lock (_framingErrors) return _framingErrors.ToArray(); }
    }

    /// <summary>The commands received, as "Name" or "Name params", without the greeting.</summary>
    public IReadOnlyList<string> CommandLog(int skip = 0) =>
        Received.Where(c => c.Component == "madTPG").Skip(skip)
            .Select(c => c.Params.Length == 0 ? c.Command : $"{c.Command} {c.Text}").ToArray();

    public void ClearLog()
    {
        lock (_received) _received.Clear();
    }

    /// <summary>Closes the current connection, as if madTPG had been closed.</summary>
    public void DropConnection() => _current?.Close();

    public async Task SendByeAsync()
    {
        if (_current is { } client)
            await client.GetStream().WriteAsync(Frame(ProcessId, 99, "madTPG", "bye", []));
    }

    public async Task WaitForAsync(Func<FakeMadTpg, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition(this))
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The fake madTPG did not see what the test expected.");
            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        _current?.Close();
        try { await _loop; } catch { }
        _stop.Dispose();
    }

    /// <summary>A bitwise CRC-32, written separately from the code under test.</summary>
    public static uint Checksum(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    public static byte[] Frame(uint processId, int commandNo, string component, string command, byte[] parameters, bool corrupt = false)
    {
        using var data = new MemoryStream();
        using (var w = new BinaryWriter(data, Encoding.Latin1, leaveOpen: true))
        {
            w.Write(processId);
            w.Write(new byte[] { 0x4D, 0x54, 0x50, 0x47, 0, 0, 0, 0 });
            w.Write(commandNo);
            w.Write(component.Length);
            w.Write(Encoding.Latin1.GetBytes(component));
            w.Write(InstanceId);
            w.Write(command.Length);
            w.Write(Encoding.Latin1.GetBytes(command));
            w.Write(parameters.Length);
            w.Write(parameters);
        }
        var body = data.ToArray();
        var packet = new byte[12 + body.Length];
        "mad."u8.CopyTo(packet);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), body.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), Checksum(packet.AsSpan(0, 8)) ^ (corrupt ? 1u : 0u));
        body.CopyTo(packet, 12);
        return packet;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            Connections++;
            _current = client;
            try { await ServeAsync(client); }
            catch { }
            finally { client.Close(); }
        }
    }

    private void FramingError(string message)
    {
        lock (_framingErrors) _framingErrors.Add(message);
    }

    private async Task<byte[]?> ReadExactAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        var got = 0;
        while (got < count)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(got), _stop.Token);
            if (n == 0) return null;
            got += n;
        }
        return buffer;
    }

    private async Task ServeAsync(TcpClient client)
    {
        var stream = client.GetStream();
        while (true)
        {
            var header = await ReadExactAsync(stream, 12);
            if (header is null) return;
            if (!header.AsSpan(0, 4).SequenceEqual("mad."u8))
            {
                FramingError("missing mad. marker");
                return;
            }
            if (Checksum(header.AsSpan(0, 8)) != BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)))
            {
                FramingError("wrong checksum");
                return;
            }
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            var data = await ReadExactAsync(stream, length);
            if (data is null) return;

            ReceivedCommand command;
            try
            {
                var o = 0;
                var pid = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o)); o += 4;
                o += 8;
                var number = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o)); o += 4;
                var n = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o)); o += 4;
                var component = Encoding.Latin1.GetString(data, o, n); o += n;
                var instance = data.AsSpan(o, 8).ToArray(); o += 8;
                n = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o)); o += 4;
                var name = Encoding.Latin1.GetString(data, o, n); o += n;
                n = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o)); o += 4;
                var parameters = data.AsSpan(o, n).ToArray(); o += n;
                if (o != data.Length) FramingError($"{name}: {data.Length - o} stray bytes after the parameters");
                command = new ReceivedCommand(pid, number, component, instance, name, parameters);
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
            {
                FramingError("fields run past the declared length");
                return;
            }
            lock (_received) _received.Add(command);

            switch (command.Command)
            {
                case "hello":
                    if (command.Component != "") FramingError("hello must have an empty component");
                    if (!AnswerHello) break;
                    var hello = Encoding.Unicode.GetBytes("computerName=HTPC\tuserName=video\tos=Windows\texeFile=madTPG.exe\tmvrVersion=0.92.17.0\t");
                    await stream.WriteAsync(Frame(ProcessId, 1, "madTPG", "hello", hello, CorruptHello), _stop.Token);
                    if (ProcessId > command.ProcessId)
                        await stream.WriteAsync(Frame(ProcessId, 2, "", "confirm", []), _stop.Token);
                    break;
                case "confirm":
                    break;
                case "bye":
                    return;
                default:
                    if (command.Component != "madTPG") FramingError($"{command.Command}: component is not madTPG");
                    if (!command.Instance.AsSpan().SequenceEqual(InstanceId)) FramingError($"{command.Command}: instance was not echoed");
                    var reply = Responder is not null ? Responder(command) : Standard(command);
                    if (reply is not null)
                        await stream.WriteAsync(Frame(ProcessId, command.CommandNo, "madTPG", "reply", reply), _stop.Token);
                    break;
            }
        }
    }

    public byte[] Standard(ReceivedCommand command)
    {
        switch (command.Command)
        {
            case "GetBlackWhiteLevel":
                var levels = new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(levels, 16);
                BinaryPrimitives.WriteInt32LittleEndian(levels.AsSpan(4), 235);
                return levels;
            case "IsHdrButtonPressed":
                return HdrButtonPressed ? "+"u8.ToArray() : "-"u8.ToArray();
            default:
                return "+"u8.ToArray();
        }
    }
}
