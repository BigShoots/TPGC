using System.Threading.Channels;

namespace Tpgc.Meters.Tests;

/// <summary>Pieces of spotread output used by the replayed transcripts.</summary>
internal static class Transcript
{
    public const string Banner = "Connecting to the instrument ..\nInit instrument success !\n";

    public const string Prompt =
        "\nPlace instrument on spot to be measured,\n" +
        "and hit [A-Z] to read white and setup FWA compensation (keyed to letter)\n" +
        "[a-z] to read and make FWA compensated reading from keyed reference\n" +
        "'r' to set reference, 's' to save spectrum,\n" +
        "'f' to report cal. refresh rate, 'F' to measure refresh rate\n" +
        "'h' to toggle high res., 'k' to do a calibration\n" +
        "Hit ESC or Q to exit, any other key to take a reading: ";

    public const string White = "\n Result is XYZ: 95.047000 100.000000 108.883000, Yxy: 100.000000 0.312727 0.329023\n";

    public const string Red = "\n Result is XYZ: 41.240000 21.260000 1.930000, Yxy: 21.260000 0.640074 0.329971\n";

    public const string Zero = "\n Result is XYZ: 0.000000 0.000000 0.000000, Yxy: 0.000000 0.333333 0.333333\n";

    public const string Misread = "\nSpot read failed due to misread\n";

    public const string CommunicationProblem =
        "\nSpot read failed due to communication problem.\nHit Esc or Q to give up, any other key to retry:";

    public const string DarkCalibration =
        "\nSpot read needs a calibration before continuing\n" +
        "Place cap on the instrument, or place on a dark surface,\n" +
        "or place on the calibration reference,\n" +
        "and then hit any key to continue,\n" +
        "or hit Esc or Q to abort:";

    public const string WhiteTile =
        "\nSpot read needs a calibration before continuing\n" +
        "Place the instrument on its reflective white reference S/N 1003892,\n" +
        "and then hit any key to continue,\n" +
        "or hit Esc or Q to abort:";

    public const string RefreshCalibration =
        "\nPlease read an 80% white patch first to calibrate refresh frequency\n" +
        "Place the instrument on a 80% white test patch,\n" +
        "and hit [Return] to start calibration:";

    public const string CalibrationComplete = "\nCalibration complete\n";
}

/// <summary>A process host that hands out scripted fake processes.</summary>
internal sealed class FakeProcessHost : IProcessHost
{
    private readonly Action<FakeProcess> _onStart;
    private readonly Action<FakeProcess, char>? _onKey;

    /// <param name="onStart">Called when a process is started; emits its opening output.</param>
    /// <param name="onKey">Called for each key the driver sends.</param>
    public FakeProcessHost(Action<FakeProcess> onStart, Action<FakeProcess, char>? onKey = null)
    {
        _onStart = onStart;
        _onKey = onKey;
    }

    public List<ProcessStartRequest> Requests { get; } = [];

    public List<FakeProcess> Processes { get; } = [];

    public FakeProcess Last => Processes[^1];

    /// <summary>A host whose process prints the banner and prompt, then answers every reading key from a queue.</summary>
    public static FakeProcessHost Replaying(params string[] answers)
    {
        var queue = new Queue<string>(answers);
        return new FakeProcessHost(
            p => p.Emit(Transcript.Banner + Transcript.Prompt),
            (p, key) =>
            {
                if (key is 'Q' or 'q')
                {
                    p.Exit(0);
                    return;
                }

                if (queue.Count > 0)
                {
                    p.Emit(queue.Dequeue());
                }
            });
    }

    public IHostedProcess Start(ProcessStartRequest request)
    {
        Requests.Add(request);
        var process = new FakeProcess(_onKey);
        Processes.Add(process);
        _onStart(process);
        return process;
    }
}

internal sealed class FakeProcess : IHostedProcess
{
    private readonly Channel<string> _output = Channel.CreateUnbounded<string>();
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action<FakeProcess, char>? _onKey;
    private readonly object _gate = new();
    private readonly List<string> _writes = [];

    public FakeProcess(Action<FakeProcess, char>? onKey)
    {
        _onKey = onKey;
    }

    public ChannelReader<string> Output => _output.Reader;

    public bool HasExited => _exited.Task.IsCompleted;

    public int? ExitCode { get; private set; }

    public bool Killed { get; private set; }

    public bool InputClosed { get; private set; }

    public bool Disposed { get; private set; }

    /// <summary>Every write the driver made, exactly as written.</summary>
    public IReadOnlyList<string> Writes
    {
        get
        {
            lock (_gate)
            {
                return _writes.ToArray();
            }
        }
    }

    /// <summary>The keys the driver sent, one character per write.</summary>
    public string Keys => string.Concat(Writes.Select(w => w[..1]));

    public void Emit(string text) => _output.Writer.TryWrite(text);

    /// <summary>Emits text in pieces of the given size, to exercise incremental parsing.</summary>
    public void EmitInPieces(string text, int size)
    {
        for (int i = 0; i < text.Length; i += size)
        {
            Emit(text.Substring(i, Math.Min(size, text.Length - i)));
        }
    }

    public void Exit(int code)
    {
        if (_exited.Task.IsCompleted)
        {
            return;
        }

        ExitCode = code;
        _output.Writer.TryComplete();
        _exited.TrySetResult();
    }

    public ValueTask WriteInputAsync(string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (HasExited || InputClosed)
        {
            throw new IOException("The pipe has been ended.");
        }

        lock (_gate)
        {
            _writes.Add(text);
        }

        _onKey?.Invoke(this, text[0]);
        return ValueTask.CompletedTask;
    }

    public void CloseInput() => InputClosed = true;

    public Task WaitForExitAsync(CancellationToken cancellationToken = default) => _exited.Task.WaitAsync(cancellationToken);

    public void Kill()
    {
        if (!HasExited)
        {
            Killed = true;
            Exit(-1);
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        Exit(ExitCode ?? -1);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Records the prompts a meter raised and answers them at once.</summary>
internal sealed class RecordingPromptHandler : IMeterPromptHandler
{
    public List<MeterPromptKind> Kinds { get; } = [];

    public Task HandleAsync(MeterPrompt prompt, CancellationToken cancellationToken)
    {
        lock (Kinds)
        {
            Kinds.Add(prompt.Kind);
        }

        Assert.False(string.IsNullOrWhiteSpace(prompt.Message));
        return Task.CompletedTask;
    }
}
