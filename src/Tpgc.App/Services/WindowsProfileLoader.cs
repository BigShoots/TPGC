using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Tpgc.Core.Patterns;

namespace Tpgc.App.Services;

public sealed record ProfileDisplay(string DevicePath, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Hands Windows display profiles to the bundled ICC Profile Loader.</summary>
internal static class WindowsProfileLoader
{
    public static IReadOnlyList<ProfileDisplay> Displays()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var displays = new List<ProfileDisplay>();
        for (uint i = 0; TryDisplayDevice(null, i, 0, out var adapter); i++)
        {
            if ((adapter.StateFlags & 1) == 0) continue;
            for (uint j = 0; TryDisplayDevice(adapter.Name, j, 1, out var monitor); j++)
            {
                if ((monitor.StateFlags & 1) == 0 || string.IsNullOrWhiteSpace(monitor.Id) ||
                    displays.Any(display => string.Equals(display.DevicePath, monitor.Id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var name = monitor.Description.StartsWith("Generic", StringComparison.OrdinalIgnoreCase)
                    ? EdidName(monitor.Id) ?? monitor.Description : monitor.Description;
                displays.Add(new ProfileDisplay(monitor.Id, $"{name} ({adapter.Name.Split('\\').Last()})"));
            }
        }
        return displays;
    }

    public static async Task InstallAsync(string loader, string profile, ProfileDisplay display)
    {
        if (!Displays().Any(candidate => candidate.DevicePath == display.DevicePath))
            throw new PatternGeneratorException("The selected display is no longer connected.");

        var folder = Directory.CreateTempSubdirectory("tpgc-icc-");
        var resultPath = Path.Combine(folder.FullName, "result.txt");
        try
        {
            var start = new ProcessStartInfo(loader) { UseShellExecute = false };
            foreach (var argument in new[] { "--apply-from-companion", "--tpgc-direct", "--profile", profile, "--monitor", display.DevicePath, "--result", resultPath })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new PatternGeneratorException("The ICC Profile Loader could not start.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            try
            {
                while (true)
                {
                    if (File.Exists(resultPath))
                    {
                        string reply;
                        try { reply = (await File.ReadAllTextAsync(resultPath, timeout.Token)).Trim(); }
                        catch (IOException) { reply = ""; }
                        if (reply == "ok") return;
                        if (reply == "display-unavailable")
                            throw new PatternGeneratorException("The selected display is no longer connected.");
                        if (reply == "busy")
                            throw new PatternGeneratorException("The ICC Profile Loader is busy. Wait for the current operation to finish.");
                        if (reply == "error")
                            throw new PatternGeneratorException("The ICC Profile Loader could not apply the profile. Open the loader for details.");
                    }
                    await Task.Delay(150, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw new PatternGeneratorException("The ICC Profile Loader did not confirm the profile was applied. Check the loader for its current status.");
            }
        }
        finally
        {
            try
            {
                File.Delete(resultPath);
                folder.Delete();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? EdidName(string path)
    {
        var segments = path.Split('#');
        if (segments.Length < 4) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{segments[1]}\{segments[2]}\Device Parameters");
            if (key?.GetValue("EDID") is not byte[] { Length: >= 128 } edid) return null;
            for (int offset = 54; offset <= 108; offset += 18)
            {
                if (edid[offset] != 0 || edid[offset + 1] != 0 ||
                    edid[offset + 2] != 0 || edid[offset + 3] != 0xfc) continue;
                var name = Encoding.ASCII.GetString(edid, offset + 5, 13).TrimEnd('\0', '\r', '\n', ' ');
                if (name.Length > 0) return name;
            }
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        return null;
    }

    private static bool TryDisplayDevice(string? adapter, uint index, uint flags, out DisplayDevice device)
    {
        device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        return EnumDisplayDevices(adapter, index, ref device, flags);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? adapter, uint index, ref DisplayDevice device, uint flags);
}
