using System.Diagnostics;
using System.Text;
using System.Threading.Channels;

namespace Tpgc.Meters;

/// <summary>What to run: a program, its arguments and extra environment variables.</summary>
public sealed record ProcessStartRequest(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Variables to add to (or replace in) the child's environment.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Working folder of the child, or null for the parent's.</summary>
    public string? WorkingDirectory { get; init; }
}

/// <summary>Starts child processes. Tests replace this with a fake.</summary>
public interface IProcessHost
{
    /// <summary>Starts a process with its input, output and error streams redirected.</summary>
    IHostedProcess Start(ProcessStartRequest request);
}

/// <summary>A running child process with redirected streams.</summary>
public interface IHostedProcess : IAsyncDisposable
{
    /// <summary>
    /// Everything the process writes to standard output and standard error, in the order
    /// it arrives and in pieces of any size. The reader completes when the process has
    /// closed both streams.
    /// </summary>
    ChannelReader<string> Output { get; }

    /// <summary>True once the process has ended.</summary>
    bool HasExited { get; }

    /// <summary>The exit code, or null while the process is running.</summary>
    int? ExitCode { get; }

    /// <summary>Writes text to the standard input of the process and flushes it.</summary>
    ValueTask WriteInputAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Closes the standard input of the process.</summary>
    void CloseInput();

    /// <summary>Completes when the process has ended.</summary>
    Task WaitForExitAsync(CancellationToken cancellationToken = default);

    /// <summary>Ends the process and its children without asking.</summary>
    void Kill();
}

/// <summary>Runs real operating-system processes.</summary>
public sealed class SystemProcessHost : IProcessHost
{
    /// <inheritdoc />
    public IHostedProcess Start(ProcessStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var info = new ProcessStartInfo
        {
            FileName = request.FileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (request.WorkingDirectory is not null)
        {
            info.WorkingDirectory = request.WorkingDirectory;
        }

        foreach (string argument in request.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (KeyValuePair<string, string> variable in request.Environment)
        {
            info.Environment[variable.Key] = variable.Value;
        }

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Start();
        return new SystemProcess(process);
    }

    private sealed class SystemProcess : IHostedProcess
    {
        private readonly Process _process;
        private readonly Channel<string> _output = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true });
        private readonly Task _pumps;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private int _inputClosed;

        public SystemProcess(Process process)
        {
            _process = process;
            Task stdout = PumpAsync(_process.StandardOutput);
            Task stderr = PumpAsync(_process.StandardError);
            _pumps = Task.WhenAll(stdout, stderr).ContinueWith(
                _ => _output.Writer.TryComplete(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        public ChannelReader<string> Output => _output.Reader;

        public bool HasExited
        {
            get
            {
                try
                {
                    return _process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }
        }

        public int? ExitCode
        {
            get
            {
                try
                {
                    return _process.HasExited ? _process.ExitCode : null;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        public async ValueTask WriteInputAsync(string text, CancellationToken cancellationToken = default)
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _inputClosed) != 0)
                {
                    throw new IOException("The input of the process is closed.");
                }

                await _process.StandardInput.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public void CloseInput()
        {
            if (Interlocked.Exchange(ref _inputClosed, 1) != 0)
            {
                return;
            }

            try
            {
                _process.StandardInput.Close();
            }
            catch (IOException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
            _process.WaitForExitAsync(cancellationToken);

        public void Kill()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            Kill();
            CloseInput();
            try
            {
                await _pumps.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            _output.Writer.TryComplete();
            _process.Dispose();
        }

        private async Task PumpAsync(StreamReader reader)
        {
            char[] buffer = new char[1024];
            try
            {
                while (true)
                {
                    int count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
                    if (count <= 0)
                    {
                        break;
                    }

                    _output.Writer.TryWrite(new string(buffer, 0, count));
                }
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
