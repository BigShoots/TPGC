using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tpgc.App.Services;

/// <summary>Keeps the logs of the last launches for the diagnostic bundle: startup.log is this one, startup.1.log the one before.</summary>
internal static class StartupLog
{
    /// <summary>How many logs are kept, this launch included.</summary>
    public const int Kept = 10;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly object Gate = new();
    private static string? _path;

    public static void Start()
    {
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "logs"));
            var path = Path.Combine(directory.FullName, "startup.log");
            Rotate(directory.FullName);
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

    // A run is lost when its log is replaced before it was sent, and TPGC is often opened again to do that.
    private static void Rotate(string directory)
    {
        string At(int age) => Path.Combine(directory, age == 0 ? "startup.log" : $"startup.{age}.log");
        // The name the log of the previous launch had up to 0.8.3.
        var old = Path.Combine(directory, "startup.previous.log");
        if (File.Exists(old) && !File.Exists(At(1))) File.Move(old, At(1));
        if (!File.Exists(At(0))) return;
        for (int age = Kept - 1; age > 0; age--)
            if (File.Exists(At(age - 1))) File.Move(At(age - 1), At(age), true);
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
