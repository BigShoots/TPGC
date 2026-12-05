using System.Diagnostics;
using System.Text;

namespace Tpgc.Calibration.Profiling;

/// <summary>What an ArgyllCMS tool printed and how it ended.</summary>
public sealed record ToolResult(int ExitCode, string Output, bool TimedOut = false)
{
    /// <summary>The last non-empty output line, shortened, for an error message.</summary>
    public string LastLine
    {
        get
        {
            var line = Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
            return line.Length > 240 ? line[..240] : line;
        }
    }
}

/// <summary>Runs the ArgyllCMS command-line tools. Tests replace it with a fake.</summary>
public interface IArgyllRunner
{
    /// <summary>True when the named tool (targen, colprof, profcheck, applycal) is installed.</summary>
    bool HasTool(string tool);

    /// <summary>Runs a tool in a working folder and returns its combined output.</summary>
    Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>Runs ArgyllCMS tools from a folder as child processes.</summary>
public sealed class ProcessArgyllRunner : IArgyllRunner
{
    /// <summary>Uses the tools in <paramref name="toolsDirectory"/>.</summary>
    public ProcessArgyllRunner(string toolsDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(toolsDirectory);
        ToolsDirectory = toolsDirectory;
    }

    /// <summary>The folder the tools run from.</summary>
    public string ToolsDirectory { get; }

    private string PathOf(string tool)
    {
        if (tool.IndexOfAny(['/', '\\', ':']) >= 0) throw new ArgumentException("A tool name must not contain path characters.", nameof(tool));
        return Path.Combine(ToolsDirectory, OperatingSystem.IsWindows() ? tool + ".exe" : tool);
    }

    public bool HasTool(string tool) => File.Exists(PathOf(tool));

    public async Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var path = PathOf(tool);
        if (!File.Exists(path)) throw new IccProfileException($"The ArgyllCMS tool '{tool}' was not found in '{ToolsDirectory}'.");
        var start = new ProcessStartInfo
        {
            FileName = path,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Numbers in tool output must use a decimal point whatever the user's locale.
        start.Environment["LC_ALL"] = "C";

        using var process = new Process { StartInfo = start };
        var output = new StringBuilder();
        var gate = new object();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (gate) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (gate) output.AppendLine(e.Data); };
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It ended by itself in the meantime.
            }
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate) return new ToolResult(-1, output.ToString(), TimedOut: true);
        }
        process.WaitForExit();
        lock (gate) return new ToolResult(process.ExitCode, output.ToString());
    }
}

/// <summary>A profile build problem to show the user.</summary>
public sealed class IccProfileException(string message) : Exception(message);
