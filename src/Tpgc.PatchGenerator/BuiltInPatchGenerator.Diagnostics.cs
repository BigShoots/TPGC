using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Tpgc.PatchGenerator;

public sealed partial class BuiltInPatchGenerator
{
    private string _run = "";
    private long _lastPoll, _polls;
    private string _loaderState = "unknown", _lastReport = "";

    private void Log(string message)
    {
        try { _options.Diagnostic?.Invoke($"Generator run={_run} {message}"); }
        catch (Exception) { /* Diagnostics must never interrupt measurements. */ }
    }

    private void BeginDiagnostics()
    {
        _run = Guid.NewGuid().ToString("N")[..8];
        _polls = 0;
        _escapes = 0;
        _lastReport = "";
        _loaderState = "unknown";
        Log($"Starting remote={IsRemote} fullscreen={_fullscreen} onTop={_onTop} correction={_correction} " +
            $"startTimeout={_options.StartTimeout.TotalMilliseconds:F0} ms patchTimeout={_options.PatchTimeout.TotalMilliseconds:F0} ms");
        if (IsRemote || !OperatingSystem.IsWindows() || _options.Diagnostic is null) return;
        try
        {
            var loader = Path.Combine(Path.GetDirectoryName(_options.ExecutablePath) ?? "", "PGenProfileLoader.exe");
            var processes = Process.GetProcessesByName("PGenProfileLoader");
            foreach (var process in processes) process.Dispose();
            Log($"Profile Loader bundled={File.Exists(loader)} runningByName={processes.Length}");
        }
        catch (Exception error) { Log($"Profile Loader inventory unavailable ({error.GetType().Name})"); }
    }

    // The child may also write unrelated text. Only accept the fixed diagnostic protocol.
    [GeneratedRegex(@"^TPGC-LOADER (restore|isolate) (requested|missing-monitor|missing-profile|missing-loader|conversion-failed|missing-directory|launch-failed|launched|child-exited|waiting|timeout|accepted|rejected) ([0-9]{1,10}) ([0-9]{1,20})$")]
    private static partial Regex LoaderEvent();

    private void OnLoaderEvent(object sender, DataReceivedEventArgs args)
    {
        if (args.Data is not { Length: < 160 } line || LoaderEvent().Match(line) is not { Success: true } match) return;
        var state = match.Groups[2].Value;
        var detail = state switch
        {
            "launched" => "pid",
            "child-exited" => "exitCode",
            "waiting" => "resultFileErrno",
            "conversion-failed" or "launch-failed" => "win32Error",
            _ => null,
        };
        lock (_gate)
        {
            _loaderState = state;
            Log($"Profile Loader {match.Groups[1].Value} {state} elapsed={match.Groups[4].Value} ms" +
                (detail is null ? "" : $" {detail}={match.Groups[3].Value}"));
        }
    }

    private void RecordPoll(PatchGeneratorStatus status, string note)
    {
        _lastPoll = Stopwatch.GetTimestamp();
        _polls++;
        if (_options.Diagnostic is null) return;
        // Never include raw queries, file names, display names or arbitrary companion text.
        var reason = note switch
        {
            "" => "none",
            "Could not recover Windows profile handling left by a previous session" => "startup-restore-failed",
            "Could not recover Windows HDR profile handling after startup" => "hdr-restore-failed",
            _ => "other",
        };
        var version = Version.TryParse(status.Version, out var parsed) ? parsed.ToString() : "unknown";
        var report = $"version={version} hdr={status.HdrActive} bits={status.OutputBitsPerColor} " +
            $"profileReported={status.ActiveProfile.Length > 0} transformReady={status.TransformReady} reason={reason}";
        if (report == _lastReport) return;
        _lastReport = report;
        Log($"Poll #{_polls} {report}");
    }
}
