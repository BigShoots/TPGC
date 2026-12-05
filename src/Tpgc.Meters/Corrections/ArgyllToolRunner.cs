using System.Diagnostics;
using System.Text;

namespace Tpgc.Meters.Corrections;

/// <summary>What an ArgyllCMS command-line tool printed and how it ended.</summary>
/// <param name="ExitCode">Process exit code.</param>
/// <param name="Output">Standard output and standard error together.</param>
public sealed record ToolResult(int ExitCode, string Output)
{
    /// <summary>The output on one line, for a message.</summary>
    public string OneLine => string.Join(' ', Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>Runs ArgyllCMS command-line tools to completion.</summary>
public interface IArgyllToolRunner
{
    /// <summary>True when the tool is installed.</summary>
    bool HasTool(string tool);

    /// <summary>Runs a tool with its standard input closed.</summary>
    /// <param name="tool">Tool name without suffix, for example "ccxxmake".</param>
    /// <param name="arguments">Arguments, each passed as one argument.</param>
    /// <param name="workingDirectory">Folder to run in.</param>
    /// <param name="cancellationToken">Stops the tool.</param>
    Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken = default);
}

/// <summary>Runs the packaged ArgyllCMS tools as child processes.</summary>
public sealed class ArgyllToolRunner : IArgyllToolRunner
{
    private readonly ArgyllLocator _locator;

    public ArgyllToolRunner(ArgyllLocator locator)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
    }

    /// <summary>Longest a tool may run.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    public bool HasTool(string tool) => _locator.TryFindTool(tool, out _);

    public async Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken = default)
    {
        string path = _locator.RequireTool(tool);
        var start = new ProcessStartInfo(path)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        var output = new StringBuilder();
        var gate = new object();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (gate) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (gate) output.AppendLine(e.Data); };
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException($"{tool} did not finish in {Timeout.TotalSeconds:0} seconds.");
        }

        // Let the asynchronous readers drain.
        process.WaitForExit();
        lock (gate)
        {
            return new ToolResult(process.ExitCode, output.ToString());
        }
    }
}
