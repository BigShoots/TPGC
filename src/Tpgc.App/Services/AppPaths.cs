using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Tpgc.App.Services;

/// <summary>Where the packaged tools and the user's data live.</summary>
public static class AppPaths
{
    public static string DisplayVersion => typeof(AppPaths).Assembly.GetName().Version is { } v
        ? v.ToString(v.Revision > 0 ? 4 : 3) : "";

    /// <summary>Folder that holds the application's own files.</summary>
    public static string InstallDirectory => OperatingSystem.IsMacOS() &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Info.plist"))
        ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources"))
        : AppContext.BaseDirectory;

    /// <summary>
    /// Per-user folder for settings, sessions and history. The TPGC_DATA_DIR variable
    /// points a development or test run at another folder.
    /// </summary>
    public static string DataDirectory
    {
        get
        {
            var chosen = Environment.GetEnvironmentVariable("TPGC_DATA_DIR");
            if (!string.IsNullOrEmpty(chosen))
            {
                Directory.CreateDirectory(chosen);
                return chosen;
            }
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var path = Path.Combine(root, "TPGC");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    /// <summary>
    /// Folder that holds the packaged ArgyllCMS tools, or null when it is not present.
    /// A development build can point elsewhere with the TPGC_ARGYLL_DIR variable.
    /// </summary>
    public static string? ArgyllDirectory
    {
        get
        {
            var name = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "spotread.exe" : "spotread";
            var folders = new[]
            {
                Environment.GetEnvironmentVariable("TPGC_ARGYLL_DIR"),
                Path.Combine(InstallDirectory, "argyll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC-dev", "argyll"),
            };
            foreach (var folder in folders)
            {
                if (string.IsNullOrEmpty(folder)) continue;
                if (File.Exists(Path.Combine(folder, name))) return folder;
                if (File.Exists(Path.Combine(folder, "bin", name))) return Path.Combine(folder, "bin");
            }
            return null;
        }
    }

    /// <summary>
    /// Full path of the packaged patch generator, or null when it is not present.
    /// A development build can point elsewhere with the TPGC_PATCHGEN_DIR variable.
    /// </summary>
    public static string? PatchGeneratorExecutable => FindNativeTool(
        OperatingSystem.IsWindows() ? "PGeneratorPlusPatchCompanion.exe" : "PGeneratorPlusPatchCompanion");

    /// <summary>Full path to the Windows ICC Profile Loader, when available.</summary>
    public static string? WindowsProfileLoaderExecutable =>
        OperatingSystem.IsWindows() ? FindNativeTool("PGenProfileLoader.exe") : null;

    private static string? FindNativeTool(string name)
    {
        var folders = new[]
        {
            Environment.GetEnvironmentVariable("TPGC_PATCHGEN_DIR"),
            Path.Combine(InstallDirectory, "patchgen"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC-dev", "patchgen"),
        };
        foreach (var folder in folders)
        {
            if (string.IsNullOrEmpty(folder)) continue;
            var candidate = Path.Combine(folder, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Folder of the bundled AVS HD 709 frame sequences, one subfolder per video.</summary>
    public static string AvsDirectory => Path.Combine(InstallDirectory, "Patterns", "avs");

    /// <summary>ffmpeg for turning videos into frame sequences: a packaged copy first, then an installed one.</summary>
    public static string? Ffmpeg => Tpgc.Core.Patterns.DiagnosticAssets.FindFfmpeg([Path.Combine(InstallDirectory, "ffmpeg")]);
}
