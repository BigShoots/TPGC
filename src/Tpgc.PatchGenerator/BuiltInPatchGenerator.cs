using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tpgc.Core.Patterns;

namespace Tpgc.PatchGenerator;

/// <summary>How the patch window treats the display's colour profile.</summary>
public enum ProfileCorrection
{
    /// <summary>Code values go to the system unchanged; the operating system applies the display's profile as usual.</summary>
    System,
    /// <summary>Code values go to the display with no profile correction.</summary>
    None,
    /// <summary>
    /// Code values are converted through the active profile's B2A cLUT by the patch window itself.
    /// In HDR10 the generator sets the operating system's MHC2 stage aside; in SDR the user must
    /// turn system correction off, or the correction is applied twice.
    /// </summary>
    Clut,
    /// <summary>
    /// As <see cref="Clut"/>, through the active profile's matrix and tone curves instead.
    /// </summary>
    Matrix,
}

/// <summary>Settings for the built-in patch generator.</summary>
public sealed record BuiltInPatchGeneratorOptions
{
    /// <summary>Full path of the packaged patch generator program.</summary>
    public required string ExecutablePath { get; init; }
    public Action<string>? Diagnostic { get; init; }

    /// <summary>Name (or unique part of the name) of the display to use. Null lets the generator ask.</summary>
    public string? Display { get; init; }

    /// <summary>Cover the whole display. When false the patch fills an ordinary window.</summary>
    public bool Fullscreen { get; init; } = true;

    /// <summary>Keep an ordinary window above other windows, so TPGC does not hide the patch.</summary>
    public bool OnTop { get; init; }

    public ProfileCorrection Correction { get; init; } = ProfileCorrection.System;

    /// <summary>How long to wait for the generator's window to come up.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long to wait for the generator to confirm a patch is on screen.</summary>
    public TimeSpan PatchTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The address ("host" or "host:port") of a TPGC Companion on another computer to show the
    /// patches instead of starting the program here. Null keeps the generator on this computer.
    /// </summary>
    public string? CompanionAddress { get; init; }

    /// <summary>The token the companion gave when it paired with this TPGC, if it has.</summary>
    public string? CompanionToken { get; init; }

    /// <summary>The name the companion shows for this computer.</summary>
    public string ClientName { get; init; } = Environment.MachineName;

    /// <summary>
    /// Asks the user for the code the companion shows when it is not paired yet (the text says
    /// what to type). Null answers cancel the connection.
    /// </summary>
    public Func<string, CancellationToken, Task<string?>>? AskPairingCode { get; init; }
}

/// <summary>What the patch generator last reported about itself and the display.</summary>
public sealed record PatchGeneratorStatus
{
    public string Version { get; init; } = "";
    public string Platform { get; init; } = "";
    public string Renderer { get; init; } = "";
    public string Display { get; init; } = "";
    public bool HdrActive { get; init; }
    public string SwapchainColorSpace { get; init; } = "";
    public string Presentation { get; init; } = "";
    public double OutputMaxLuminance { get; init; }
    public int OutputBitsPerColor { get; init; }

    /// <summary>The file name of the profile the display is using, as the generator sees it.</summary>
    public string ActiveProfile { get; init; } = "";

    /// <summary>The generator rebuilt its colour transform for the active profile.</summary>
    public bool TransformReady { get; init; }

    public DateTimeOffset LastSeen { get; init; }
}

/// <summary>
/// The pattern generator packaged with the application. It runs the ICC Tools patch
/// generator as a child process and serves it patches over a loopback connection, in
/// the protocol that program already speaks, so the same binary is used unchanged.
/// </summary>
public sealed partial class BuiltInPatchGenerator : IPatternGenerator
{
    private readonly BuiltInPatchGeneratorOptions _options;
    private readonly object _gate = new();
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    private LoopbackHttpServer? _server;
    private Process? _process;
    private long _sequence;
    private long _settingsRevision = 1;
    private bool _fullscreen;
    private bool _onTop;
    private long _escapes;
    private bool _windowClosed;
    private ProfileCorrection _correction;
    private string _correctionSignal = "sdr";
    private PendingPatch? _pending;
    private InstallJob? _install;
    private PatchRequest? _lastPatch;
    private TaskCompletionSource _firstPoll = NewSignal();
    private TaskCompletionSource _commandArrived = NewSignal();
    private PatchGeneratorStatus _status = new();

    public BuiltInPatchGenerator(BuiltInPatchGeneratorOptions options)
    {
        _options = options;
        _fullscreen = options.Fullscreen;
        _onTop = options.OnTop;
        _correction = options.Correction;
        Info = new GeneratorInfo(
            IsRemote ? "companion" : "builtin",
            IsRemote ? "TPGC Companion" : "TPGC Pattern Generator",
            GeneratorCapabilities.WindowSize | GeneratorCapabilities.ConstantApl | GeneratorCapabilities.Hdr10 |
            GeneratorCapabilities.TenBit | GeneratorCapabilities.HdrMetadata);
    }

    public GeneratorInfo Info { get; }

    /// <summary>True when the patches are shown by a TPGC Companion on another computer.</summary>
    public bool IsRemote => _options.CompanionAddress is not null;

    public bool IsConnected { get; private set; }

    /// <summary>The generator's latest report. Updated several times a second while connected.</summary>
    public PatchGeneratorStatus Status
    {
        get { lock (_gate) return _status; }
    }

    /// <summary>The port the generator is served on. For tests.</summary>
    public int Port => _server?.Port ?? 0;

    /// <summary>The private token the generator must present. For tests.</summary>
    public string Token => _token;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected) return;
        BeginDiagnostics();
        if (IsRemote)
        {
            await ConnectCompanionAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _server = new LoopbackHttpServer(HandleAsync);
            _server.Start();
            if (!string.IsNullOrEmpty(_options.ExecutablePath)) StartProcess();
        }

        try
        {
            await _firstPoll.Task.WaitAsync(_options.StartTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            var exited = _process is { HasExited: true };
            Log($"First poll timed out after {_options.StartTimeout.TotalMilliseconds:F0} ms, exited={exited}");
            await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            throw new PatternGeneratorException(exited
                ? "The patch generator closed before it was ready."
                : IsRemote
                    ? "The patch window on the TPGC Companion's computer did not start in time. Check that computer's screen: the window may be asking which display to use."
                    : "The patch generator did not start in time.");
        }
        catch (OperationCanceledException)
        {
            await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        IsConnected = true;
    }

    private void StartProcess()
    {
        if (!File.Exists(_options.ExecutablePath))
            throw new PatternGeneratorException($"The patch generator program is missing: {_options.ExecutablePath}");
        var start = new ProcessStartInfo(_options.ExecutablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = OperatingSystem.IsWindows() && _options.Diagnostic is not null,
            WorkingDirectory = Path.GetDirectoryName(_options.ExecutablePath)!,
        };
        start.ArgumentList.Add($"--server=http://127.0.0.1:{_server!.Port}");
        start.ArgumentList.Add($"--token={_token}");
        if (!string.IsNullOrWhiteSpace(_options.Display)) start.ArgumentList.Add($"--display={_options.Display}");
        try
        {
            _process = Process.Start(start) ?? throw new InvalidOperationException();
            Log($"Started pid={_process.Id}");
            _process.Exited += OnProcessExited;
            _process.EnableRaisingEvents = true;
            if (start.RedirectStandardOutput)
            {
                _process.OutputDataReceived += OnLoaderEvent;
                _process.BeginOutputReadLine();
            }
        }
        catch (Exception error)
        {
            Log($"Launch failed {error.GetType().Name} HRESULT=0x{error.HResult:X8}");
            throw new PatternGeneratorException($"The patch generator could not be started: {error.Message}", error);
        }
    }

    // The patch program ended without being asked to: its window was closed, or it failed. The
    // patch is off the screen, so nothing measured from here on belongs to it.
    private void OnProcessExited(object? sender, EventArgs e)
    {
        PendingPatch? pending;
        lock (_gate)
        {
            if (!IsConnected || !ReferenceEquals(sender, _process)) return;
            IsConnected = false;
            _windowClosed = true;
            pending = _pending;
            _pending = null;
            Log($"The patch window was closed after sequence={_sequence}");
        }
        pending?.Completion.TrySetException(new PatternGeneratorException(WindowClosedMessage));
        WindowClosed?.Invoke();
    }

    private const string WindowClosedMessage = "The patch generator window was closed.";

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (IsConnected) Log($"Disconnecting after sequence={_sequence}");
        IsConnected = false;
        PendingPatch? abandoned;
        lock (_gate)
        {
            abandoned = _pending;
            _pending = null;
        }
        abandoned?.Completion.TrySetException(new PatternGeneratorException("The patch generator was closed."));
        InstallJob? install;
        lock (_gate)
        {
            install = _install;
            _install = null;
        }
        install?.Completion.TrySetException(new PatternGeneratorException("The patch generator was closed before the profile was installed."));

        if (_process is not null)
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception) { }
            _process.Dispose();
            _process = null;
        }
        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
            _server = null;
        }
        await CloseCompanionAsync().ConfigureAwait(false);
        _firstPoll = NewSignal();
        _windowClosed = false;
    }

    /// <summary>True while the patch window covers its display.</summary>
    public bool IsFullscreen
    {
        get { lock (_gate) return _fullscreen; }
    }

    /// <summary>
    /// Raised when the user presses Esc in the patch window. The window has already stopped
    /// covering the display. Raised on a worker thread.
    /// </summary>
    public event Action? EscapePressed;

    /// <summary>
    /// Raised when the patch program on this computer ends by itself, such as when the user closes its
    /// window. The generator is no longer connected then. Raised on a worker thread.
    /// </summary>
    public event Action? WindowClosed;

    /// <summary>Switches between covering the display and an ordinary window.</summary>
    public void SetFullscreen(bool fullscreen)
    {
        lock (_gate) SetWindowLocked(fullscreen, _onTop);
    }

    /// <summary>Sets whether the window covers the display, and whether an ordinary window stays above others.</summary>
    public void SetWindow(bool fullscreen, bool onTop)
    {
        lock (_gate) SetWindowLocked(fullscreen, onTop);
    }

    private void SetWindowLocked(bool fullscreen, bool onTop)
    {
        if (_fullscreen == fullscreen && _onTop == onTop) return;
        _fullscreen = fullscreen;
        _onTop = onTop;
        _settingsRevision++;
        Log($"Window fullscreen={fullscreen} onTop={onTop}");
    }

    /// <summary>How the patch window treats the display's colour profile now.</summary>
    public ProfileCorrection Correction
    {
        get { lock (_gate) return _correction; }
    }

    /// <summary>Changes how the patch window treats the display's colour profile, from the next patch.</summary>
    public void SetCorrection(ProfileCorrection correction)
    {
        lock (_gate)
        {
            if (_correction == correction) return;
            _correction = correction;
            _settingsRevision++;
        }
    }

    public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        if (patch.Signal is SignalMode.DolbyVision or SignalMode.Hlg)
            throw new PatternGeneratorException("The built-in patch generator shows SDR and HDR10 patches only.");
        var command = BuildPatchCommand(patch);
        lock (_gate)
        {
            _lastPatch = patch;
            // The generator refuses a cLUT or matrix patch in a signal mode other than the
            // correction's, so the correction follows the signal of the patch being shown.
            var signal = patch.Signal == SignalMode.Hdr10 ? "hdr10" : "sdr";
            if (signal != _correctionSignal)
            {
                _correctionSignal = signal;
                _settingsRevision++;
            }
        }
        return SendAsync(command, cancellationToken);
    }

    /// <summary>Shows full-field black in the signal mode and HDR metadata of the last patch, so an HDR session stays in HDR.</summary>
    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        PatchRequest? last;
        lock (_gate) last = _lastPatch;
        var black = (last ?? new PatchRequest { R = 0, G = 0, B = 0 }) with
        {
            R = 0, G = 0, B = 0, Range = SignalRange.Full, WindowPercent = 100, AplPercent = null, Background = null, Name = "black",
        };
        return ShowPatchAsync(black, cancellationToken);
    }

    /// <summary>Shows the last patch again, for example after the window changed size. Nothing when there was none.</summary>
    public Task ReshowAsync(CancellationToken cancellationToken = default)
    {
        PatchRequest? last;
        lock (_gate) last = _lastPatch;
        return last is null ? Task.CompletedTask : ShowPatchAsync(last, cancellationToken);
    }

    /// <summary>Shows the alignment crosshair used to place the meter.</summary>
    public Task ShowAlignmentAsync(CancellationToken cancellationToken = default) =>
        SendAsync(sequence => $"{{\"status\":\"align\",\"sequence\":{sequence}", cancellationToken);

    private static Func<long, string> BuildPatchCommand(PatchRequest patch)
    {
        if (patch.InputMax <= 0) throw new PatternGeneratorException("The patch has no code range.");
        var size = PatchSize(patch);
        // The companion shows each code as code / input_max on a full-range desktop, so codes authored in
        // limited range are expanded to full range here (limited black and white become 0 and input_max).
        double max = patch.InputMax;
        var (r, g, b) = (FullRangeCode(patch, patch.R), FullRangeCode(patch, patch.G), FullRangeCode(patch, patch.B));
        var mode = patch.Signal == SignalMode.Hdr10 ? "hdr10" : "sdr";
        var preserve = patch.Signal == SignalMode.Hdr10 && patch.PreserveHdrCalibration
            ? ",\"preserve_hdr_calibration\":1" : "";
        return sequence => string.Create(CultureInfo.InvariantCulture,
            $"{{\"status\":\"patch\",\"sequence\":{sequence},\"r\":{r:R},\"g\":{g:R},\"b\":{b:R},\"size\":{size},\"input_max\":{patch.InputMax},\"code_min\":0,\"code_max\":{max:R},\"signal_mode\":\"{mode}\",\"max_luma\":{patch.MaxLuminance:R},\"min_luma\":{patch.MinLuminance:R},\"max_cll\":{patch.MaxCll},\"max_fall\":{patch.MaxFall}{preserve}");
    }

    /// <summary>
    /// The size value the patch program takes: 1 to 100 is the window area in percent, and 101 to 198 a 10%
    /// window on a grey background that gives an average picture level of the value minus 100.
    /// </summary>
    /// <remarks>
    /// The patch program draws no background colour, only that constant-APL grey. A
    /// <see cref="PatchRequest.Background"/> on a 10% window (or a constant-APL patch) is sent as the APL that
    /// makes it draw the background's luma-weighted grey, in full range like the patch codes (whole APL
    /// percent, so about 1% of the range, up to 98% APL). Any colour tint is lost, and on other window sizes
    /// the background is not drawn (the window sits on black).
    /// </remarks>
    public static int PatchSize(PatchRequest patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        // An average picture level of zero is a 10% window on black, as on the other generators.
        if (PatchBackground.Visible(patch) is { } background
            && (patch.AplPercent is not null || patch.WindowPercent == PatchBackground.SurroundWindowPercent))
        {
            var surround = (int)Math.Round(PatchBackground.SurroundAplPercent(patch, background), MidpointRounding.AwayFromZero);
            return surround <= 0 ? PatchBackground.SurroundWindowPercent : 100 + Math.Clamp(surround, 1, 98);
        }
        return patch.AplPercent is { } apl
            ? apl <= 0 ? 10 : 100 + Math.Clamp(apl, 1, 98)
            : Math.Clamp(patch.WindowPercent, 1, 100);
    }

    /// <summary>A code of <paramref name="patch"/> in full range of the same bit depth.</summary>
    public static double FullRangeCode(PatchRequest patch, double code)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (patch.Range != SignalRange.Limited) return code;
        double max = patch.InputMax;
        double lo = 16.0 * (max + 1) / 256.0, hi = 235.0 * (max + 1) / 256.0;
        return Math.Clamp((code - lo) / (hi - lo) * max, 0, max);
    }

    private async Task SendAsync(Func<long, string> buildCommand, CancellationToken cancellationToken)
    {
        if (!IsConnected) throw new PatternGeneratorException(_windowClosed ? WindowClosedMessage : "The patch generator is not running.");
        PendingPatch pending;
        PendingPatch? replaced;
        lock (_gate)
        {
            replaced = _pending;
            var sequence = ++_sequence;
            pending = new PendingPatch(sequence, buildCommand(sequence));
            _pending = pending;
            if (sequence == 1) Log($"First command queued sequence={sequence}");
            _commandArrived.TrySetResult();
        }
        replaced?.Completion.TrySetException(new PatternGeneratorException("The patch was replaced before it was shown."));

        try
        {
            await pending.Completion.Task.WaitAsync(_options.PatchTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_gate)
                Log($"Timeout sequence={pending.Sequence} elapsed={pending.ElapsedMs} ms responsePrepared={pending.Delivered} " +
                    $"lastPollAge={Stopwatch.GetElapsedTime(_lastPoll).TotalMilliseconds:F0} ms polls={_polls} " +
                    $"loader={_loaderState} exited={_process?.HasExited}");
            throw new PatternGeneratorException(_process is { HasExited: true }
                ? WindowClosedMessage
                : "The patch generator did not confirm the patch.");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, pending)) _pending = null;
            }
        }
    }

    /// <summary>The oldest generator version that installs profiles (PGenerator+ ICC Tools 1.4.11).</summary>
    public static readonly Version InstallMinimumVersion = new(1, 4, 11);

    /// <summary>How long the generator's profile loader may take to install and apply a profile.</summary>
    public TimeSpan InstallTimeout { get; init; } = TimeSpan.FromSeconds(150);

    /// <summary>
    /// Installs an ICC profile in the operating system's colour management and makes it the
    /// default for the display the patch window is on, through the generator's own profile loader
    /// (Windows: WCS, with MHC2 and advanced-colour association; macOS: ColorSync; Linux: KWin).
    /// The job waits for the patch on screen to be confirmed, so it never lands mid-reading.
    /// Returns the loader's message; throws <see cref="PatternGeneratorException"/> when it fails.
    /// </summary>
    public async Task<string> InstallProfileAsync(string fileName, byte[] profile, CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new PatternGeneratorException("The patch generator is not running.");
        if (profile.Length <= 128 || profile.Length > 64 * 1024 * 1024 || !profile.AsSpan(36, 4).SequenceEqual("acsp"u8))
            throw new PatternGeneratorException("That file is not an ICC profile.");
        if (Version.TryParse(Status.Version, out var version) && version < InstallMinimumVersion)
            throw new PatternGeneratorException($"The patch generator is version {Status.Version}; installing profiles needs {InstallMinimumVersion} or later.");
        var job = new InstallJob($"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Interlocked.Increment(ref _sequence)}", SafeProfileName(fileName), profile);
        lock (_gate)
        {
            if (_install is not null) throw new PatternGeneratorException("A profile is already being installed.");
            _install = job;
            _commandArrived.TrySetResult();
        }
        try
        {
            return await job.Completion.Task.WaitAsync(InstallTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new PatternGeneratorException("The patch generator did not report the profile installation in time.");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_install, job)) _install = null;
            }
        }
    }

    /// <summary>How long <see cref="WaitForAppliedTransformAsync"/> waits by default (PGenerator+: 90 s).</summary>
    public static readonly TimeSpan AppliedTransformTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Waits until a status report sent after this call shows <paramref name="fileName"/> as the
    /// display's active profile, with the transform rebuilt and the patch window on a hardware
    /// overlay. Windows can report a profile as applied minutes before the effective transform
    /// changes, so an install alone is not proof the next reading goes through the new profile.
    /// </summary>
    public async Task WaitForAppliedTransformAsync(string fileName, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var since = DateTimeOffset.UtcNow;
        var expected = SafeProfileName(fileName);
        var deadline = since + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (!IsConnected) throw new PatternGeneratorException("The patch generator is not running.");
            if (IsAppliedTransform(Status, expected, since)) return;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        throw new PatternGeneratorException("The patch generator did not report the installed profile as active with a ready transform on a hardware overlay. Keep the patch window fullscreen on the target display and retry.");
    }

    /// <summary>Whether a status report taken after <paramref name="since"/> shows <paramref name="fileName"/> applied.</summary>
    public static bool IsAppliedTransform(PatchGeneratorStatus status, string fileName, DateTimeOffset since) =>
        status.LastSeen > since
        && string.Equals(status.ActiveProfile, fileName, StringComparison.OrdinalIgnoreCase)
        && status.TransformReady
        && status.Presentation == "hardware-overlay";

    /// <summary>A file name the generator accepts: letters, digits and ._()- only, ending in .icc.</summary>
    public static string SafeProfileName(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(Path.GetFileName(name ?? ""));
        var safe = new string(stem.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '(' or ')' or '-' ? c : '_').ToArray());
        while (safe.Contains("..", StringComparison.Ordinal)) safe = safe.Replace("..", ".", StringComparison.Ordinal);
        safe = safe.Trim('.');
        return (safe.Length == 0 ? "profile" : safe) + ".icc";
    }

    private InstallJob? MatchingInstall(Dictionary<string, string> values)
    {
        if (!values.TryGetValue("token", out var token) || !Authorized(token)) return null;
        lock (_gate)
            return _install is { } job && values.TryGetValue("job", out var id) && id == job.Id ? job : null;
    }

    private LoopbackReply InstallData(string query)
    {
        if (MatchingInstall(ParseQuery(query)) is not { } job)
            return (404, "{\"status\":\"error\",\"message\":\"No matching installation is pending\"}");
        return new LoopbackReply(200, job.Data, "application/vnd.iccprofile");
    }

    private string InstallResult(string query)
    {
        var values = ParseQuery(query);
        if (MatchingInstall(values) is not { } job) return "{\"status\":\"error\",\"message\":\"No matching installation is pending\"}";
        var ok = values.TryGetValue("ok", out var flag) && flag == "1";
        var message = values.TryGetValue("message_hex", out var hex) ? FromHex(hex) : "";
        if (ok) job.Completion.TrySetResult(message.Length > 0 ? message : "Installed and applied to the display.");
        else job.Completion.TrySetException(new PatternGeneratorException(message.Length > 0 ? message : "TPGC ICC Profile Loader could not install and apply the profile."));
        return "{\"status\":\"ok\"}";
    }

    private async Task<LoopbackReply> HandleAsync(LoopbackRequest request, CancellationToken cancellationToken)
    {
        switch (request.Path)
        {
            case "/api/icc/companion/poll" when request.Method == "GET":
                return (200, await PollAsync(request.Query, cancellationToken).ConfigureAwait(false));
            case "/api/icc/companion/ack" when request.Method == "POST":
                return (200, Acknowledge(request.Body));
            case "/api/icc/companion/profile-install-data" when request.Method == "GET":
                return InstallData(request.Query);
            case "/api/icc/companion/profile-install-result" when request.Method == "POST":
                return (200, InstallResult(request.Query));
            default:
                return (404, "{\"status\":\"error\",\"message\":\"Not available\"}");
        }
    }

    private async Task<string> PollAsync(string query, CancellationToken cancellationToken)
    {
        var values = ParseQuery(query);
        if (!values.TryGetValue("token", out var token) || !Authorized(token)) return "{\"status\":\"unauthorized\"}";
        RecordStatus(values);
        _firstPoll.TrySetResult();

        Task waitForCommand;
        lock (_gate)
        {
            if (_pending is { Delivered: false } ready) return Deliver(ready);
            // While a patch is waiting for its confirmation the generator must not be held
            // in a request: it sends the confirmation from the same loop that polls.
            if (_pending is not null) return Idle(25);
            if (_install is { Delivered: false } install) return DeliverInstall(install);
            if (_commandArrived.Task.IsCompleted) _commandArrived = NewSignal();
            waitForCommand = _commandArrived.Task;
        }

        // Nothing to show: hold the request briefly so the next patch leaves at once.
        try
        {
            await waitForCommand.WaitAsync(TimeSpan.FromMilliseconds(400), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Idle(25);
        }
        lock (_gate)
        {
            if (_pending is { Delivered: false } arrived) return Deliver(arrived);
            return _pending is null && _install is { Delivered: false } install ? DeliverInstall(install) : Idle(25);
        }
    }

    private string DeliverInstall(InstallJob job)
    {
        job.Delivered = true;
        return $"{{\"install_job\":\"{job.Id}\",\"file\":\"{job.File}\",\"status\":\"install\",{SettingsFragment()}}}";
    }

    private string Deliver(PendingPatch pending)
    {
        pending.Delivered = true;
        if (pending.Sequence == 1) Log($"First command response prepared sequence={pending.Sequence} after {pending.ElapsedMs} ms");
        return pending.Command + "," + SettingsFragment() + "}";
    }

    private string Idle(int pollMilliseconds) =>
        $"{{\"status\":\"idle\",\"poll_ms\":{pollMilliseconds},{SettingsFragment()}}}";

    private string SettingsFragment()
    {
        var correction = WireName(_correction);
        var signal = _correctionSignal;
        return $"\"window_mode\":\"{(_fullscreen ? "fullscreen" : "window")}\",\"window_on_top\":{(_onTop ? 1 : 0)},\"display_size\":100,\"settings_revision\":{_settingsRevision},\"correction_mode\":\"{correction}\",\"correction_signal_mode\":\"{signal}\",\"correction_lut\":\"\",\"correction_lut_id\":\"\"";
    }

    /// <summary>The generator's name for a correction mode.</summary>
    public static string WireName(ProfileCorrection correction) => correction switch
    {
        ProfileCorrection.None => "none",
        ProfileCorrection.Clut => "clut",
        ProfileCorrection.Matrix => "matrix",
        _ => "system",
    };

    /// <summary>
    /// The likely cause added to the generator's bare "not ready" refusal: the profile active on its
    /// display has no B2A cLUT (a matrix profile) or no matrix, or no profile is assigned at all.
    /// </summary>
    public static string CorrectionHint(string message, ProfileCorrection correction) =>
        !message.Contains("ICC correction is not ready", StringComparison.Ordinal) ? "" : correction switch
        {
            ProfileCorrection.Clut => ". The display's active profile needs a B2A cLUT: make a cLUT profile active, or use Active profile matrix for a matrix profile.",
            ProfileCorrection.Matrix => ". The display's active profile needs a matrix and tone curves: make an ICC profile active on that display.",
            _ => "",
        };

    private string Acknowledge(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (!root.TryGetProperty("token", out var token) || !Authorized(token.GetString() ?? ""))
                return "{\"status\":\"unauthorized\"}";
            var sequence = root.GetProperty("sequence").GetInt64();
            var ok = root.TryGetProperty("status", out var status) && status.GetString() == "ok";
            var message = root.TryGetProperty("message", out var text) ? text.GetString() ?? "" : "";
            PendingPatch? pending;
            lock (_gate)
            {
                pending = _pending is { } current && current.Sequence == sequence ? current : null;
            }
            if (pending is not null)
            {
                if (!ok || sequence == 1)
                    Log($"Acknowledgement sequence={sequence} ok={ok} elapsed={pending.ElapsedMs} ms");
                if (ok) pending.Completion.TrySetResult();
                else pending.Completion.TrySetException(new PatternGeneratorException(
                    message.Length > 0 ? message + CorrectionHint(message, Correction) : "The patch generator could not show the patch."));
            }
            return "{\"status\":\"ok\"}";
        }
        catch (Exception)
        {
            return "{\"status\":\"error\",\"message\":\"Invalid patch sequence\"}";
        }
    }

    private void RecordStatus(Dictionary<string, string> values)
    {
        string Get(string key) => values.TryGetValue(key, out var value) ? value : "";
        double Number(string key) => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
        var status = new PatchGeneratorStatus
        {
            Version = Get("version"),
            Platform = Get("platform"),
            Renderer = Get("renderer"),
            Display = FromHex(Get("display_hex")),
            HdrActive = Get("hdr") == "1",
            SwapchainColorSpace = Get("swapchain_cs"),
            Presentation = Get("presentation"),
            OutputMaxLuminance = Number("output_max"),
            OutputBitsPerColor = (int)Number("output_bits"),
            ActiveProfile = FromHex(Get("profile_hex")),
            TransformReady = Get("transform_ready") == "1",
            LastSeen = DateTimeOffset.UtcNow,
        };
        lock (_gate)
        {
            RecordPoll(status, FromHex(Get("transform_note_hex")));
            _status = status;
        }
        RecordEscapes((long)Number("escapes"));
    }

    // The window counts its Esc presses and repeats the count in every poll, so none is lost.
    private void RecordEscapes(long count)
    {
        lock (_gate)
        {
            if (count <= _escapes) return;
            _escapes = count;
            SetWindowLocked(false, _onTop);
            Log("Esc pressed in the patch window");
        }
        EscapePressed?.Invoke();
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0) continue;
            values[part[..equals]] = Uri.UnescapeDataString(part[(equals + 1)..]);
        }
        return values;
    }

    private static string FromHex(string hex)
    {
        if (hex.Length == 0 || hex.Length % 2 != 0 || !HexPattern().IsMatch(hex)) return "";
        return Encoding.UTF8.GetString(Convert.FromHexString(hex));
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [GeneratedRegex("^[0-9A-Fa-f]+$")]
    private static partial Regex HexPattern();

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);

    private sealed class InstallJob(string id, string file, byte[] data)
    {
        public string Id { get; } = id;
        public string File { get; } = file;
        public byte[] Data { get; } = data;
        public bool Delivered { get; set; }
        public TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PendingPatch(long sequence, string command)
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        public long ElapsedMs => (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
        public long Sequence { get; } = sequence;
        public string Command { get; } = command;
        public bool Delivered { get; set; }
        public TaskCompletionSource Completion { get; } = NewSignal();
    }
}
