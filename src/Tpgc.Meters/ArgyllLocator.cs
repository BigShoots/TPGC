using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>
/// Finds the ArgyllCMS command-line tools (spotread, ccxxmake, oeminst, ...) that ship
/// with the application.
/// </summary>
/// <remarks>
/// The folder is taken, in order, from the path given to the constructor, the
/// <c>TPGC_ARGYLL_DIR</c> environment variable, and a folder named <c>argyll</c> next to
/// the application. If the chosen folder has a <c>bin</c> sub-folder that holds the tools,
/// that sub-folder is used.
/// </remarks>
public sealed class ArgyllLocator
{
    /// <summary>Name of the default tools folder next to the application.</summary>
    public const string DefaultFolderName = "argyll";

    /// <summary>Environment variable that overrides the default tools folder.</summary>
    public const string EnvironmentVariable = "TPGC_ARGYLL_DIR";

    /// <summary>Creates a locator.</summary>
    /// <param name="toolsDirectory">Folder that holds the tools, or null for the default.</param>
    /// <param name="applicationDirectory">Folder of the application, or null to use the running one.</param>
    public ArgyllLocator(string? toolsDirectory = null, string? applicationDirectory = null)
    {
        string? chosen = string.IsNullOrWhiteSpace(toolsDirectory) ? null : toolsDirectory;
        chosen ??= NullIfBlank(Environment.GetEnvironmentVariable(EnvironmentVariable));
        chosen ??= Path.Combine(applicationDirectory ?? AppContext.BaseDirectory, DefaultFolderName);
        chosen = Path.GetFullPath(chosen);

        string bin = Path.Combine(chosen, "bin");
        string probe = "spotread" + ExecutableSuffix;
        if (!File.Exists(Path.Combine(chosen, probe)) && File.Exists(Path.Combine(bin, probe)))
        {
            chosen = bin;
        }

        ToolsDirectory = chosen;
    }

    /// <summary>The folder the tools are loaded from.</summary>
    public string ToolsDirectory { get; }

    /// <summary>File name suffix of executables on this operating system.</summary>
    public static string ExecutableSuffix => OperatingSystem.IsWindows() ? ".exe" : string.Empty;

    /// <summary>Full path of spotread.</summary>
    public string Spotread => GetToolPath("spotread");

    /// <summary>Returns the full path a tool would have. The file may not exist.</summary>
    /// <param name="tool">Tool name without a suffix, for example "spotread".</param>
    public string GetToolPath(string tool)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        if (tool.Contains('/') || tool.Contains('\\') || tool.Contains(':'))
        {
            throw new ArgumentException("A tool name must not contain path characters.", nameof(tool));
        }

        string suffix = ExecutableSuffix;
        string name = suffix.Length > 0 && tool.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? tool : tool + suffix;
        return Path.Combine(ToolsDirectory, name);
    }

    /// <summary>Looks for a tool and reports whether it exists.</summary>
    public bool TryFindTool(string tool, out string path)
    {
        path = GetToolPath(tool);
        return File.Exists(path);
    }

    /// <summary>Returns the full path of a tool, or throws if it is missing.</summary>
    /// <exception cref="MeterException">The tool is not in the tools folder.</exception>
    public string RequireTool(string tool)
    {
        if (!TryFindTool(tool, out string path))
        {
            throw new MeterException($"The measurement tool '{tool}' was not found in '{ToolsDirectory}'.");
        }

        return path;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
