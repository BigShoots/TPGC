using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tpgc.App.Services;

/// <summary>Keep this launch and the previous one in the diagnostic bundle.</summary>
internal static class StartupLog
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object Gate = new();
    private static string? _path;

    public static void Start()
    {
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "logs"));
            var path = Path.Combine(directory.FullName, "startup.log");
            if (File.Exists(path)) File.Move(path, Path.Combine(directory.FullName, "startup.previous.log"), true);
            _path = path;
            Write($"Starting TPGC {typeof(StartupLog).Assembly.GetName().Version} on {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}), pid {Environment.ProcessId}");
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception error) Failure("Unhandled exception", error);
            };
        }
        catch (Exception error)
        {
            // Logging must never prevent the window from opening.
            Debug.WriteLine(error);
        }
    }

    // Omit exception messages and command arguments, which can contain user data.
    public static void Failure(string stage, Exception error) =>
        Write($"{stage}: {error.GetType().Name} (0x{error.HResult:X8}) at {error.TargetSite}");

    public static void Write(string message)
    {
        if (_path is null) return;
        lock (Gate)
        {
            try
            {
                File.AppendAllText(_path, $"{DateTime.UtcNow:O} +{Clock.ElapsedMilliseconds} ms {message}{Environment.NewLine}");
            }
            catch (Exception error)
            {
                Debug.WriteLine(error);
            }
        }
    }
}
