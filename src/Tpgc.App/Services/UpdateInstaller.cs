using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Tpgc.Core.Updates;

namespace Tpgc.App.Services;

/// <summary>
/// Hands a verified update package to a small helper script that waits for TPGC to exit,
/// installs the package and starts the new TPGC. TPGC must exit right after <see cref="Start"/>.
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Where TPGC keeps downloaded updates; emptied before each download.</summary>
    public static string DownloadFolder => Path.Combine(Path.GetTempPath(), "TPGC-update");

    /// <summary>Where the Windows installer puts TPGC (its .onInit always uses this folder).</summary>
    public static string WindowsInstalledApp =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TPGC", "app", "Tpgc.App.exe");

    /// <summary>Where installer/linux/install.sh puts TPGC.</summary>
    public static string LinuxInstalledApp =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "opt", "TPGC", "Tpgc.App");

    /// <summary>Empties the download folder from an earlier update.</summary>
    public static void ClearDownloads()
    {
        try
        {
            if (Directory.Exists(DownloadFolder)) Directory.Delete(DownloadFolder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Starts the helper for <paramref name="package"/>. Throws <see cref="UpdateException"/> when it can't.</summary>
    public static void Start(string package)
    {
        var pid = Environment.ProcessId;
        try
        {
            if (OperatingSystem.IsWindows()) StartWindows(package, pid);
            else if (OperatingSystem.IsLinux()) StartLinux(package, pid);
            else throw new UpdateException("TPGC can't install updates on this system by itself. Download the new version from the releases page.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new UpdateException($"The installer could not be started: {error.Message}", error);
        }
    }

    /// <summary>The Windows helper: waits for this TPGC, runs the setup silently (settings are kept), starts the installed TPGC.</summary>
    public static string WindowsScript(string installer, int pid, string app) => string.Join("\r\n",
        "@echo off",
        ":wait",
        $"tasklist /FI \"PID eq {pid}\" /FO CSV /NH 2>nul | find \"\"\"{pid}\"\"\" >nul",
        "if not errorlevel 1 (",
        "  timeout /t 1 /nobreak >nul",
        "  goto wait",
        ")",
        $"\"{installer}\" /S",
        $"start \"\" \"{app}\"",
        "");

    /// <summary>The Linux helper: waits for this TPGC, unpacks the archive, runs its install.sh, starts the installed TPGC.</summary>
    public static string LinuxScript(string archive, int pid, string folder, string app, string log) => string.Join("\n",
        "#!/bin/sh",
        $"while kill -0 {pid} 2>/dev/null; do sleep 1; done",
        $"cd {Quote(folder)} || exit 1",
        $"rm -rf unpacked && mkdir unpacked && tar -xzf {Quote(archive)} -C unpacked > {Quote(log)} 2>&1 || exit 1",
        "script=$(find unpacked -maxdepth 3 -name install.sh | head -n 1)",
        $"[ -n \"$script\" ] || {{ echo 'install.sh not found in the archive' >> {Quote(log)}; exit 1; }}",
        $"sh \"$script\" </dev/null >> {Quote(log)} 2>&1",
        $"nohup {Quote(app)} >/dev/null 2>&1 &",
        "");

    private static void StartWindows(string installer, int pid)
    {
        var script = Path.Combine(Path.GetDirectoryName(installer)!, "install-update.cmd");
        File.WriteAllText(script, WindowsScript(installer, pid, WindowsInstalledApp), Encoding.ASCII);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{script}\"\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(installer)!,
        });
    }

    private static void StartLinux(string archive, int pid)
    {
        var folder = Path.GetDirectoryName(archive)!;
        var script = Path.Combine(folder, "install-update.sh");
        File.WriteAllText(script, LinuxScript(archive, pid, folder, LinuxInstalledApp, Path.Combine(folder, "install.log")));
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = folder };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add($"nohup sh {Quote(script)} >/dev/null 2>&1 &");
        Process.Start(start);
    }

    private static string Quote(string path) => "'" + path.Replace("'", "'\\''") + "'";
}
