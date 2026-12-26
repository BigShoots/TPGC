using System.Diagnostics;
using System.Text;
using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>
/// A measuring instrument driven through one long-lived spotread process. Starting
/// spotread costs several seconds of USB set-up, so the process is started once when the
/// meter is opened and every reading after that is a single key press.
/// </summary>
/// <remarks>
/// <para>spotread is started with ARGYLL_NOT_INTERACTIVE=1 so that it takes keys from its
/// standard input, one per line. Each key is written followed by a line end and flushed:
/// a space starts a reading or continues past a prompt, <c>k</c> asks for a calibration and
/// <c>Q</c> quits.</para>
/// <para>When a reading times out, is cancelled, or fails after its retry, the state of
/// the process is unknown and a late result could be mistaken for the next patch. The
/// process is therefore ended and the meter must be opened again.</para>
/// </remarks>
public sealed class SpotreadMeter : ISeriesMeter
{
    private readonly SpotreadOptions _options;
    private readonly IProcessHost _host;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private Session? _session;
    private Task _retirement = Task.CompletedTask;
    private MeterInfo? _info;
    private int _disposed;

    /// <summary>Creates a meter. Nothing is started until <see cref="OpenAsync"/>.</summary>
    /// <param name="options">Instrument and timing options.</param>
    /// <param name="host">Process starter, or null to run real processes.</param>
    public SpotreadMeter(SpotreadOptions options, IProcessHost? host = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _host = host ?? new SystemProcessHost();
    }

    /// <inheritdoc />
    public MeterInfo? Info => _info;

    /// <inheritdoc />
    public bool IsOpen => _session is { Dead: false };

    /// <summary>The settings the current or last session was opened with.</summary>
    public MeterSettings? Settings { get; private set; }

    /// <inheritdoc />
    /// <remarks>A spectrometer asks for its white tile when spotread starts again, so it cannot.</remarks>
    public bool CanRestartUnattended => _options.Kind != MeterKind.Spectrometer;

    /// <summary>The arguments the current or last spotread process was started with.</summary>
    public IReadOnlyList<string> LastArguments { get; private set; } = [];

    /// <summary>Raised with each piece of cleaned spotread output, for logs.</summary>
    public event Action<string>? OutputReceived;

    /// <summary>Raised when a reading fails because the link to the instrument was lost (see <see cref="MeterLinkMonitor.IsLinkFailure"/>).</summary>
    public event Action<Exception>? LinkFailed;

    /// <summary>
    /// Raised when a failed reading ended the session, or a session could not be opened again, with the
    /// reason. The next reading opens a new one.
    /// </summary>
    public event Action<Exception>? SessionLost;

    /// <summary>Raised when the measurement tool did not quit when asked and had to be stopped, for logs.</summary>
    public event Action? QuitForced;

    // A failed reading ended the session; nobody closed the meter.
    private volatile bool _lost;

    /// <inheritdoc />
    public async Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _retirement.ConfigureAwait(false);
            if (IsOpen)
            {
                throw new MeterException("The meter is already open.");
            }

            _session = null;
            _lost = false;
            int port = _options.Port ?? await FindFirstPortAsync(cancellationToken).ConfigureAwait(false);
            string instrumentId = _options.UsbId ?? _options.Model ?? "unknown";
            bool spectrometer = _options.Kind == MeterKind.Spectrometer;
            bool tracksStartup = spectrometer || SpotreadCommandLine.IsSpyderFamily(_options.UsbId);
            bool skipInitialCalibration = tracksStartup && _options.CalibrationRegistry.IsChecked(instrumentId);

            IReadOnlyList<string> arguments = SpotreadCommandLine.BuildArguments(_options, settings, port, skipInitialCalibration);
            var request = new ProcessStartRequest(_options.Locator.Spotread, arguments)
            {
                Environment = SpotreadCommandLine.BuildEnvironment(
                    _options, Environment.GetEnvironmentVariable(SpotreadCommandLine.UnlockVariable)),
                WorkingDirectory = Directory.Exists(_options.Locator.ToolsDirectory) ? _options.Locator.ToolsDirectory : null,
            };
            LastArguments = arguments;

            IHostedProcess process;
            try
            {
                process = _host.Start(request);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new MeterException($"The measurement tool could not be started: {ex.Message}", ex);
            }

            var session = new Session(process, text => OutputReceived?.Invoke(text));
            _session = session;
            try
            {
                await StartUpAsync(session, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Retire(session);
                _lost = Settings is not null;
                if (_lost && !cancellationToken.IsCancellationRequested) SessionLost?.Invoke(ex);
                if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    throw new MeterException("The meter was closed while it was starting.", ex);
                }

                throw;
            }

            if (tracksStartup)
            {
                _options.CalibrationRegistry.MarkChecked(instrumentId);
            }

            Settings = settings;
            _info = new MeterInfo(_options.Model ?? "ArgyllCMS instrument", _options.Kind, _options.Serial);
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        // Stop a reading that is in flight; it gives up the operation lock straight away.
        _session?.Abort();
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session is { } session)
            {
                Retire(session);
            }

            _lost = false;
            await _retirement.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Measurement> ReadAsync(CancellationToken cancellationToken = default)
    {
        SpotreadReading reading = await ReadAsync(new SpotreadReadRequest(), cancellationToken).ConfigureAwait(false);
        return reading.Measurement;
    }

    /// <inheritdoc />
    public async Task<Measurement> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        SpotreadReading reading = await ReadAsync(new SpotreadReadRequest { Timeout = timeout }, cancellationToken).ConfigureAwait(false);
        return reading.Measurement;
    }

    /// <summary>Takes one reading, with what is known about the patch on screen.</summary>
    /// <exception cref="MeterTimeoutException">No result arrived in time.</exception>
    /// <exception cref="MeterReadFailedException">The reading failed and the retry did not produce a result.</exception>
    /// <exception cref="MeterProcessExitedException">spotread ended during the reading.</exception>
    /// <exception cref="MeterCalibrationException">A calibration was needed and could not be done.</exception>
    public async Task<SpotreadReading> ReadAsync(SpotreadReadRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_lost && !IsOpen && CanRestartUnattended && Settings is { } settings)
        {
            await OpenAsync(settings, cancellationToken).ConfigureAwait(false);
        }
        Session session = await EnterAsync(cancellationToken).ConfigureAwait(false);
        Task<SpotreadReading> reading = FinishReadAsync(session, request, cancellationToken);
        // Nobody may be waiting for a reading its caller cancelled.
        _ = reading.ContinueWith(static t => t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await reading.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs one reading to its end. A caller that cancels gets its answer at once, but the instrument
    /// cannot stop halfway: the reading finishes here and the meter stays open, and the next operation
    /// waits for it. Closing the meter still ends it.
    /// </summary>
    private async Task<SpotreadReading> FinishReadAsync(Session session, SpotreadReadRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadCoreAsync(session, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Retire(session);
            var translated = Translate(ex, cancellationToken, "reading");
            _lost = true;
            if (!cancellationToken.IsCancellationRequested) SessionLost?.Invoke(translated);
            if (!cancellationToken.IsCancellationRequested && MeterLinkMonitor.IsLinkFailure(translated))
                LinkFailed?.Invoke(translated);
            throw translated;
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <summary>
    /// Asks the instrument to calibrate itself now. A spectrometer asks for its white tile, a
    /// Spyder asks for its sensor to be covered; an instrument that needs nothing returns at
    /// once.
    /// </summary>
    /// <exception cref="MeterCalibrationException">The calibration failed or nobody handled its prompt.</exception>
    public async Task CalibrateAsync(CancellationToken cancellationToken = default)
    {
        Session session = await EnterAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await CalibrateCoreAsync(session, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Retire(session);
            throw Translate(ex, cancellationToken, "calibrating");
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MeterException or IOException or OperationCanceledException)
        {
        }
    }

    private static Exception Translate(Exception ex, CancellationToken callerToken, string activity)
    {
        if (ex is OperationCanceledException && !callerToken.IsCancellationRequested)
        {
            return new MeterException($"The meter was closed while it was {activity}.", ex);
        }

        if (ex is IOException)
        {
            return new MeterProcessExitedException($"The measurement tool stopped accepting input while {activity}.", null, ex);
        }

        return ex;
    }

    private async Task<Session> EnterAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        Session? session = _session;
        if (session is null || session.Dead)
        {
            _operation.Release();
            throw new MeterException("The meter is not open.");
        }

        return session;
    }

    private async Task<int> FindFirstPortAsync(CancellationToken cancellationToken)
    {
        var detector = new MeterDetector(_options.Locator, _host);
        DetectionResult found = await detector.DetectAsync(cancellationToken).ConfigureAwait(false);
        if (found.Instruments.Count == 0)
        {
            throw new MeterNotFoundException(found.Error ?? "No measuring instrument was found.");
        }

        return found.Instruments[0].Port;
    }

    private void Retire(Session session)
    {
        if (ReferenceEquals(_session, session))
        {
            _session = null;
        }

        if (session.Retiring)
        {
            return;
        }

        session.Retiring = true;
        session.Dead = true;
        Task previous = _retirement;
        _retirement = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            finally
            {
                await ShutDownAsync(session).ConfigureAwait(false);
            }
        });
    }

    private async Task ShutDownAsync(Session session)
    {
        IHostedProcess process = session.Process;
        try
        {
            // A first Q can abort a reading in progress and bring up a second "give up or
            // retry" prompt. Keep the input open until that prompt has been answered too.
            int offset = session.Length;
            bool confirmed = false;
            await TrySendAsync(session, SpotreadPrompts.QuitKey).ConfigureAwait(false);
            Task exited = process.WaitForExitAsync(CancellationToken.None);
            var clock = Stopwatch.StartNew();
            while (!exited.IsCompleted && clock.Elapsed < _options.QuitGrace)
            {
                Snapshot view = session.View(offset);
                if (!confirmed && view.Text.Contains(SpotreadPrompts.RetryOrQuit, StringComparison.Ordinal))
                {
                    await TrySendAsync(session, SpotreadPrompts.QuitKey).ConfigureAwait(false);
                    confirmed = true;
                }

                TimeSpan slice = TimeSpan.FromMilliseconds(100);
                TimeSpan left = _options.QuitGrace - clock.Elapsed;
                await Task.WhenAny(exited, view.Changed, Task.Delay(left < slice ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : slice)).ConfigureAwait(false);
            }

            process.CloseInput();
            if (!exited.IsCompleted)
            {
                process.Kill();
                QuitForced?.Invoke();
                await Task.WhenAny(exited, Task.Delay(_options.KillGrace)).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            process.Kill();
        }
        finally
        {
            session.Abort();
            try
            {
                await process.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }

            try
            {
                await session.PumpCompletion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            session.DisposeToken();
        }

        // Let the operating system release the USB interface before anything opens it again.
        if (_options.PostExitDelay > TimeSpan.Zero)
        {
            await Task.Delay(_options.PostExitDelay).ConfigureAwait(false);
        }
    }

    private static async Task TrySendAsync(Session session, string keys)
    {
        try
        {
            await session.SendAsync(keys, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private async Task StartUpAsync(Session session, CancellationToken callerToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, session.Token);
        CancellationToken token = linked.Token;
        bool spectrometer = _options.Kind == MeterKind.Spectrometer;
        bool spyder = SpotreadCommandLine.IsSpyderFamily(_options.UsbId);
        bool refreshDone = false;
        bool referenceDone = false;
        bool darkDone = false;
        int handled = 0;
        var clock = Stopwatch.StartNew();

        while (true)
        {
            Snapshot all = session.View(0);
            if (all.Text.Contains(SpotreadPrompts.Ready, StringComparison.Ordinal))
            {
                break;
            }

            string fresh = handled >= all.Text.Length ? string.Empty : all.Text[handled..];

            if (!refreshDone && SpotreadPrompts.IsRefreshCalibration(fresh))
            {
                await RefreshCalibrationAsync(session, token).ConfigureAwait(false);
                refreshDone = true;
                handled = session.Length;
                await DelayAsync(_options.RefreshCalibrationSettle, token).ConfigureAwait(false);
                clock.Restart();
                continue;
            }

            if (!spectrometer && SpotreadPrompts.IsDarkCalibration(fresh))
            {
                darkDone = true;
                await PromptAsync(MeterPromptKind.DarkCalibration, required: true, token).ConfigureAwait(false);
                await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                handled = session.Length;
                clock.Restart();
                continue;
            }

            if (spectrometer && SpotreadPrompts.IsCalibrationFailure(fresh))
            {
                referenceDone = true;
                await PromptAsync(MeterPromptKind.CalibrationRetry, required: true, token).ConfigureAwait(false);
                await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                handled = session.Length;
                clock.Restart();
                continue;
            }

            if (spectrometer && !spyder && SpotreadPrompts.IsReferenceCalibration(fresh))
            {
                referenceDone = true;
                await PromptAsync(MeterPromptKind.WhiteTileCalibration, required: true, token).ConfigureAwait(false);
                await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                handled = session.Length;
                clock.Restart();
                continue;
            }

            if (SpotreadPrompts.IsInstrumentFailure(fresh))
            {
                throw ClassifyStartFailure(all.Text, session, referenceDone);
            }

            if (SpotreadPrompts.IsUnsupportedMode(all.Text))
            {
                throw new MeterUnsupportedModeException("The meter does not support the requested mode. " + Excerpt(all.Text));
            }

            if (all.Ended)
            {
                throw ClassifyStartFailure(all.Text, session, referenceDone);
            }

            TimeSpan remaining = _options.StartupTimeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                if (referenceDone)
                {
                    throw new MeterCalibrationException(
                        MeterPromptKind.WhiteTileCalibration,
                        "Meter setup did not complete. Re-seat the spectrometer on its tile, then aim it at the screen and try again.");
                }

                throw new MeterTimeoutException("The meter did not become ready in time. " + Excerpt(all.Text));
            }

            await WaitForOutputAsync(all, remaining, token).ConfigureAwait(false);
        }

        // Some builds show the refresh-rate request together with the ready prompt.
        if (!refreshDone && SpotreadPrompts.IsRefreshCalibration(session.View(0).Text))
        {
            int offset = session.Length;
            await RefreshCalibrationAsync(session, token).ConfigureAwait(false);
            await WaitForReadyAsync(session, offset, _options.RefreshCalibrationTimeout, token).ConfigureAwait(false);
            await DelayAsync(_options.RefreshCalibrationSettle, token).ConfigureAwait(false);
        }

        // The instrument left the screen for its calibration; have it aimed back before reading.
        if ((spectrometer && referenceDone) || darkDone)
        {
            await PromptAsync(MeterPromptKind.PositionOnScreen, required: false, token).ConfigureAwait(false);
        }
    }

    private async Task RefreshCalibrationAsync(Session session, CancellationToken token)
    {
        await PromptAsync(MeterPromptKind.RefreshCalibration, required: false, token).ConfigureAwait(false);
        await DelayAsync(_options.RefreshCalibrationSettle, token).ConfigureAwait(false);
        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
    }

    private MeterException ClassifyStartFailure(string text, Session session, bool afterCalibration)
    {
        string excerpt = Excerpt(text);
        if (SpotreadPrompts.IsUnsupportedMode(text) && !SpotreadPrompts.IsInstrumentFailure(text))
        {
            return new MeterUnsupportedModeException("The meter does not support the requested mode. " + excerpt);
        }

        if (SpotreadPrompts.IsInstrumentBusy(text))
        {
            return new MeterBusyException("The meter is in use by another program. " + excerpt);
        }

        if (SpotreadPrompts.IsInstrumentMissing(text))
        {
            return new MeterNotFoundException("The meter was not found. Check that it is connected. " + excerpt);
        }

        if (SpotreadPrompts.IsInstrumentFailure(text))
        {
            return new MeterCommunicationException("Meter communication failed while starting. " + excerpt);
        }

        if (afterCalibration)
        {
            return new MeterCalibrationException(
                MeterPromptKind.WhiteTileCalibration,
                "Meter setup did not complete. Re-seat the spectrometer on its tile, then aim it at the screen and try again. " + excerpt);
        }

        return new MeterProcessExitedException("The measurement tool ended before the meter was ready. " + excerpt, session.Process.ExitCode);
    }

    private async Task<SpotreadReading> ReadCoreAsync(Session session, SpotreadReadRequest request, CancellationToken callerToken)
    {
        // Only a calibration, which asks the user to do something, stops with the caller.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, session.Token);
        CancellationToken promptToken = linked.Token;
        CancellationToken token = session.Token;
        bool spectrometer = _options.Kind == MeterKind.Spectrometer;
        bool spyder = SpotreadCommandLine.IsSpyderFamily(_options.UsbId);
        TimeSpan timeout = request.Timeout ?? _options.ReadTimeout;
        int nullDiscards = 0;
        int failures = 0;
        bool acknowledged = false;
        ReadPhase phase = ReadPhase.Triggered;

        // Nothing printed before this reading can belong to it.
        session.Clear();
        int offset = 0;
        var total = Stopwatch.StartNew();
        var clock = Stopwatch.StartNew();
        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);

        while (true)
        {
            Snapshot view = session.View(offset);
            string text = view.Text;
            if (text.Length > 0)
            {
                // A result ends the reading. spotread prints its ready prompt again after every
                // result, so the result has to be looked for before any prompt.
                if (SpotreadResultParser.TryParseLastComplete(text, out SpotreadResult? result, out _) && result is not null)
                {
                    bool isNull = request.PatchDrivesLight && SpotreadReadPolicy.IsNullReading(result.Luminance, result.x, result.y);
                    if (isNull && nullDiscards < _options.NullReadRetries && !callerToken.IsCancellationRequested)
                    {
                        // Another key is a new measurement; reading the same output again would not be.
                        nullDiscards++;
                        offset = view.End;
                        phase = ReadPhase.Triggered;
                        clock.Restart();
                        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                        continue;
                    }

                    var measurement = new Measurement(result.X, result.Y, result.Z) { Duration = total.Elapsed };
                    return new SpotreadReading(measurement, result, nullDiscards, isNull, failures);
                }

                int failed = text.IndexOf(SpotreadPrompts.ReadFailed, StringComparison.OrdinalIgnoreCase);
                int failedEnd = failed < 0 ? -1 : text.IndexOf('\n', failed);
                if (failedEnd >= 0)
                {
                    string line = text[failed..failedEnd].Trim();
                    failures++;
                    if (failures > _options.FailedReadRetries)
                    {
                        throw new MeterReadFailedException($"The reading failed again after a retry: {line}");
                    }

                    offset += failedEnd + 1;
                    acknowledged = false;
                    phase = ReadPhase.AwaitingPrompt;
                    timeout += _options.RetryExtension;
                    if (line.Contains(SpotreadPrompts.CommunicationProblem, StringComparison.OrdinalIgnoreCase))
                    {
                        // The first key only answers "give up or retry"; the reading itself is
                        // started again when the ready prompt comes back.
                        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                        acknowledged = true;
                    }

                    continue;
                }

                if (phase == ReadPhase.AwaitingPrompt)
                {
                    if (!acknowledged && text.Contains(SpotreadPrompts.RetryOrQuit, StringComparison.Ordinal))
                    {
                        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                        acknowledged = true;
                        offset = view.End;
                        continue;
                    }

                    if (text.Contains(SpotreadPrompts.Ready, StringComparison.Ordinal))
                    {
                        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                        phase = ReadPhase.Retried;
                        offset = view.End;
                        continue;
                    }
                }
                else if (phase == ReadPhase.Retried && failed < 0 && text.Contains(SpotreadPrompts.Ready, StringComparison.Ordinal)
                    && !text.Contains(SpotreadPrompts.ResultMarker, StringComparison.OrdinalIgnoreCase))
                {
                    // The retry came back to the ready prompt with no result. Waiting longer
                    // cannot produce one.
                    throw new MeterReadFailedException("The retried reading returned no result.");
                }

                if (!spectrometer && SpotreadPrompts.IsDarkCalibration(text))
                {
                    await DarkCalibrationAsync(session, promptToken).ConfigureAwait(false);
                    clock.Restart();
                    timeout += _options.CalibrationExtension;
                    offset = session.Length;
                    phase = ReadPhase.Triggered;
                    await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                    continue;
                }

                if (spectrometer && !spyder && SpotreadPrompts.IsReferenceCalibration(text))
                {
                    await ReferenceCalibrationAsync(session, promptToken).ConfigureAwait(false);
                    clock.Restart();
                    timeout += _options.CalibrationExtension;
                    offset = session.Length;
                    phase = ReadPhase.Triggered;
                    await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                    continue;
                }
            }

            if (view.Ended)
            {
                throw new MeterProcessExitedException(
                    "The measurement tool ended during the reading. " + Excerpt(session.View(0).Text), session.Process.ExitCode);
            }

            TimeSpan remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw new MeterTimeoutException("The meter reading timed out; the meter session was closed so it can be started cleanly.");
            }

            await WaitForOutputAsync(view, remaining, token).ConfigureAwait(false);
        }
    }

    private async Task CalibrateCoreAsync(Session session, CancellationToken callerToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, session.Token);
        CancellationToken token = linked.Token;
        bool spectrometer = _options.Kind == MeterKind.Spectrometer;
        bool spyder = SpotreadCommandLine.IsSpyderFamily(_options.UsbId);
        bool prompted = false;
        session.Clear();
        int offset = 0;
        var clock = Stopwatch.StartNew();
        await session.SendAsync(SpotreadPrompts.CalibrateKey, token).ConfigureAwait(false);

        while (true)
        {
            Snapshot view = session.View(offset);
            string text = view.Text;
            if (!spectrometer && SpotreadPrompts.IsDarkCalibration(text))
            {
                await DarkCalibrationAsync(session, token).ConfigureAwait(false);
                return;
            }

            if (spectrometer && !spyder && SpotreadPrompts.IsReferenceCalibration(text))
            {
                prompted = true;
                await PromptAsync(MeterPromptKind.WhiteTileCalibration, required: true, token).ConfigureAwait(false);
                offset = session.Length;
                await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
                clock.Restart();
                continue;
            }

            if (text.Contains(SpotreadPrompts.Ready, StringComparison.Ordinal))
            {
                if (prompted)
                {
                    await PromptAsync(MeterPromptKind.PositionOnScreen, required: false, token).ConfigureAwait(false);
                }

                return;
            }

            if (SpotreadPrompts.IsInstrumentFailure(text) || SpotreadPrompts.IsCalibrationFailure(text)
                || text.Contains("fatal error", StringComparison.OrdinalIgnoreCase))
            {
                throw new MeterCalibrationException(MeterPromptKind.WhiteTileCalibration, "Meter calibration failed. " + Excerpt(text));
            }

            if (view.Ended)
            {
                throw new MeterProcessExitedException("The measurement tool ended during calibration.", session.Process.ExitCode);
            }

            TimeSpan remaining = _options.ReferenceCalibrationTimeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw new MeterTimeoutException("Meter calibration timed out.");
            }

            await WaitForOutputAsync(view, remaining, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Completes a covered-sensor calibration spotread has just asked for, waits for the ready
    /// prompt, and has the instrument aimed back at the screen. The caller sends the key that
    /// resumes the interrupted reading.
    /// </summary>
    private async Task DarkCalibrationAsync(Session session, CancellationToken token)
    {
        await PromptAsync(MeterPromptKind.DarkCalibration, required: true, token).ConfigureAwait(false);
        int offset = session.Length;
        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
        await WaitForCalibrationAsync(session, offset, _options.DarkCalibrationTimeout, MeterPromptKind.DarkCalibration, tooLowIsFailure: false, token).ConfigureAwait(false);
        await PromptAsync(MeterPromptKind.PositionOnScreen, required: false, token).ConfigureAwait(false);
    }

    private async Task ReferenceCalibrationAsync(Session session, CancellationToken token)
    {
        await PromptAsync(MeterPromptKind.WhiteTileCalibration, required: true, token).ConfigureAwait(false);
        int offset = session.Length;
        await session.SendAsync(SpotreadPrompts.ContinueKey, token).ConfigureAwait(false);
        await WaitForCalibrationAsync(session, offset, _options.ReferenceCalibrationTimeout, MeterPromptKind.WhiteTileCalibration, tooLowIsFailure: true, token).ConfigureAwait(false);
        await PromptAsync(MeterPromptKind.PositionOnScreen, required: false, token).ConfigureAwait(false);
    }

    private async Task WaitForCalibrationAsync(Session session, int offset, TimeSpan limit, MeterPromptKind kind, bool tooLowIsFailure, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            Snapshot view = session.View(offset);
            string text = view.Text;
            if (text.Contains(SpotreadPrompts.Ready, StringComparison.Ordinal))
            {
                return;
            }

            bool failed = SpotreadPrompts.IsInstrumentFailure(text)
                || text.Contains("calibration failed", StringComparison.OrdinalIgnoreCase)
                || (tooLowIsFailure && text.Contains("reading is too low", StringComparison.OrdinalIgnoreCase));
            if (failed)
            {
                throw new MeterCalibrationException(kind, "Meter calibration did not complete. " + Excerpt(text));
            }

            if (view.Ended)
            {
                throw new MeterProcessExitedException("The measurement tool ended during calibration.", session.Process.ExitCode);
            }

            TimeSpan remaining = limit - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                throw new MeterCalibrationException(kind, "Meter calibration did not return to the ready prompt.");
            }

            await WaitForOutputAsync(view, remaining, token).ConfigureAwait(false);
        }
    }

    /// <summary>Waits for a ready prompt printed after the given position. Running out of time is not an error.</summary>
    private static async Task WaitForReadyAsync(Session session, int offset, TimeSpan limit, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            Snapshot view = session.View(offset);
            if (view.Ended || view.Text.Contains(SpotreadPrompts.Ready, StringComparison.Ordinal))
            {
                return;
            }

            TimeSpan remaining = limit - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            await WaitForOutputAsync(view, remaining, token).ConfigureAwait(false);
        }
    }

    private async Task PromptAsync(MeterPromptKind kind, bool required, CancellationToken token)
    {
        IMeterPromptHandler? handler = _options.PromptHandler;
        if (handler is null)
        {
            if (required)
            {
                throw new MeterCalibrationException(kind, "The meter needs a calibration step: " + MessageFor(kind));
            }

            return;
        }

        await handler.HandleAsync(new MeterPrompt(kind, MessageFor(kind)), token).ConfigureAwait(false);
    }

    private static string MessageFor(MeterPromptKind kind) => kind switch
    {
        MeterPromptKind.RefreshCalibration => "Showing a white patch so the meter can measure the display's refresh rate.",
        MeterPromptKind.DarkCalibration => "Cover the meter's sensor (or lay it face-down on a dark surface), then continue.",
        MeterPromptKind.WhiteTileCalibration => "Place the spectrometer flat on its white calibration tile, then continue.",
        MeterPromptKind.CalibrationRetry => "Calibration failed. Re-seat the spectrometer flat on its white tile, then retry.",
        MeterPromptKind.PositionOnScreen => "Calibration complete. Aim the meter at where the test patches appear on the screen, then continue.",
        _ => "Position the meter, then continue.",
    };

    private static async Task WaitForOutputAsync(Snapshot view, TimeSpan limit, CancellationToken token)
    {
        try
        {
            await view.Changed.WaitAsync(limit, token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    private static Task DelayAsync(TimeSpan delay, CancellationToken token) =>
        delay > TimeSpan.Zero ? Task.Delay(delay, token) : Task.CompletedTask;

    private static string Excerpt(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string tail = string.Join(' ', lines.Length > 8 ? lines[^8..] : lines);
        if (tail.Length > 600)
        {
            tail = tail[^600..];
        }

        return tail.Length == 0 ? string.Empty : $"({tail})";
    }

    private enum ReadPhase
    {
        Triggered,
        AwaitingPrompt,
        Retried,
    }

    private readonly record struct Snapshot(string Text, int End, Task Changed, bool Ended);

    /// <summary>One spotread process and everything it has printed.</summary>
    private sealed class Session
    {
        private readonly object _gate = new();
        private readonly StringBuilder _transcript = new();
        private readonly TerminalTextCleaner _cleaner = new();
        private readonly CancellationTokenSource _abort = new();
        private readonly Action<string> _onOutput;
        private TaskCompletionSource _changed = NewSignal();
        private bool _ended;
        private int _tokenDisposed;

        public Session(IHostedProcess process, Action<string> onOutput)
        {
            Process = process;
            _onOutput = onOutput;
            Token = _abort.Token;
            PumpCompletion = Task.Run(PumpAsync);
        }

        public IHostedProcess Process { get; }

        public CancellationToken Token { get; }

        public Task PumpCompletion { get; }

        public volatile bool Dead;

        public volatile bool Retiring;

        public int Length
        {
            get
            {
                lock (_gate)
                {
                    return _transcript.Length;
                }
            }
        }

        public Snapshot View(int offset)
        {
            lock (_gate)
            {
                int length = _transcript.Length;
                int start = Math.Clamp(offset, 0, length);
                return new Snapshot(_transcript.ToString(start, length - start), length, _changed.Task, _ended);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _transcript.Clear();
            }
        }

        /// <summary>Sends one key, followed by the line end that makes spotread act on it.</summary>
        public ValueTask SendAsync(string key, CancellationToken token) =>
            Process.WriteInputAsync(key + SpotreadPrompts.KeyTerminator, token);

        public void Abort()
        {
            if (Volatile.Read(ref _tokenDisposed) != 0)
            {
                return;
            }

            try
            {
                _abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void DisposeToken()
        {
            if (Interlocked.Exchange(ref _tokenDisposed, 1) == 0)
            {
                _abort.Dispose();
            }
        }

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task PumpAsync()
        {
            try
            {
                await foreach (string chunk in Process.Output.ReadAllAsync().ConfigureAwait(false))
                {
                    string clean;
                    TaskCompletionSource signal;
                    lock (_gate)
                    {
                        clean = _cleaner.Clean(chunk);
                        if (clean.Length == 0)
                        {
                            continue;
                        }

                        _transcript.Append(clean);
                        signal = _changed;
                        _changed = NewSignal();
                    }

                    signal.TrySetResult();
                    try
                    {
                        _onOutput(clean);
                    }
                    catch (Exception)
                    {
                        // A log subscriber must not be able to stop the meter.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
            {
            }
            finally
            {
                TaskCompletionSource signal;
                lock (_gate)
                {
                    _ended = true;
                    signal = _changed;
                    _changed = NewSignal();
                }

                signal.TrySetResult();
            }
        }
    }
}
