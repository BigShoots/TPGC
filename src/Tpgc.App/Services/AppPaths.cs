using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Tpgc.App.Services;

/// <summary>Where the packaged tools and the user's data live.</summary>
public static class AppPaths
{
    /// <summary>Folder that holds the application's own files.</summary>
    public static string InstallDirectory => AppContext.BaseDirectory;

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
    /// Full path of the packaged patch generator, or null when it is not present.
    /// A development build can point elsewhere with the TPGC_PATCHGEN_DIR variable.
    /// </summary>
    public static string? PatchGeneratorExecutable
    {
        get
        {
            var name = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "PGeneratorPlusPatchCompanion.exe"
                : "PGeneratorPlusPatchCompanion";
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
    }
}
