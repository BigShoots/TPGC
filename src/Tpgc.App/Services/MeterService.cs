using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tpgc.Core.Meters;
using Tpgc.Meters;

namespace Tpgc.App.Services;

/// <summary>A meter the user can pick: an instrument that was found, or the simulated one.</summary>
public sealed record MeterChoice(string Label, DetectedInstrument? Instrument)
{
    public bool IsSimulated => Instrument is null;

    public override string ToString() => Label;
}

/// <summary>
/// Owns the measuring instrument. Everything in the application that needs a
/// reading asks this service.
/// </summary>
public sealed class MeterService : IAsyncDisposable
{
    private readonly GeneratorService _generators;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _scanGate = new();
    private Task<(IReadOnlyList<MeterChoice> Choices, string? Problem)>? _scan;

    public MeterService(GeneratorService generators)
    {
        _generators = generators;
        StandardObserver = new Tpgc.Calibration.Runner.StandardObserverHold(() => Current);
    }

    /// <summary>Keeps the meter on the CIE 1931 2° observer while LG Auto Cal reads; shared by every page that runs a stage.</summary>
    public Tpgc.Calibration.Runner.StandardObserverHold StandardObserver { get; }

    public IMeter? Current { get; private set; }

    public MeterChoice? CurrentChoice { get; private set; }

    // The instrument behind the check that every reading goes through.
    private IMeter? Instrument => Current is Tpgc.Calibration.Runner.PatchChangeMeter check ? check.Inner : Current;

    /// <summary>The settings the meter in use was opened with (display type, correction file, ...), or null.</summary>
    public MeterSettings? CurrentSettings { get; private set; }

    /// <summary>Carries out the steps an instrument asks for (the refresh patch, the tile, a covered sensor).</summary>
    public IMeterPromptHandler? PromptHandler { get; set; }

    /// <summary>True when the meter in use can be asked to calibrate itself (a spectrometer or a Spyder).</summary>
    public bool CanCalibrate => Instrument is SpotreadMeter && CurrentChoice?.Instrument?.NeedsOperatorCalibration == true;

    /// <summary>Asks the meter in use to calibrate itself now; its prompts go to <see cref="PromptHandler"/>.</summary>
    public Task CalibrateAsync(CancellationToken cancellationToken = default) =>
        Instrument is SpotreadMeter spotread
            ? spotread.CalibrateAsync(cancellationToken)
            : throw new MeterException("This meter has no calibration of its own.");

    /// <summary>The Meter delay of the Measurement Options, waited after a patch is sent again.</summary>
    public Func<TimeSpan>? CurrentSettle { get; set; }

    /// <summary>Raised when a meter is opened or closed.</summary>
    public event Action? Changed;

    /// <summary>Dropped links of the open meter; the status bar warns when they repeat.</summary>
    public MeterLinkMonitor Link { get; } = new();

    private string _linkKey = "";

    /// <summary>
    /// Lists the instruments connected to this computer. The simulated meter is always
    /// last, so the application can be tried without hardware. The second value is a
    /// problem to show the user, or null.
    /// </summary>
    public Task<(IReadOnlyList<MeterChoice> Choices, string? Problem)> DetectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Calibration and Meter Profiling can open together. Share the active scan,
        // keeping synchronous file checks and Process.Start off the UI thread.
        lock (_scanGate)
        {
            if (_scan is null || _scan.IsCompleted)
                _scan = Task.Run(ScanAsync);
            return _scan.WaitAsync(cancellationToken);
        }
    }

    private static async Task<(IReadOnlyList<MeterChoice> Choices, string? Problem)> ScanAsync()
    {
        var choices = new List<MeterChoice>();
        string? problem = null;
        StartupLog.Write("Locating meter tools");
        var folder = AppPaths.ArgyllDirectory;
        if (folder is null)
        {
            StartupLog.Write("Meter scan failed: spotread missing");
            problem = "The measurement tools are missing from this installation.";
        }
        else
        {
            var detector = new MeterDetector(new ArgyllLocator(folder));
            var source = folder == Environment.GetEnvironmentVariable("TPGC_ARGYLL_DIR") ? "override"
                : folder == System.IO.Path.Combine(AppPaths.InstallDirectory, "argyll") ? "bundled" : "external";
            StartupLog.Write($"Starting {source} spotread scan, listing timeout {detector.ListTimeout.TotalMilliseconds} ms");
            var result = await detector.DetectAsync();
            problem = result.Error;
            if (!result.SpotreadAvailable)
                StartupLog.Write("Meter scan failed, spotread unavailable");
            else
            {
                var outcome = problem is null ? "complete" : "timed out";
                StartupLog.Write($"Meter scan {outcome}, instruments found: {result.Instruments.Count}");
            }
            var repeatedModels = result.Instruments.GroupBy(instrument => instrument.Model)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet();
            choices.AddRange(result.Instruments.Select(instrument => new MeterChoice(
                repeatedModels.Contains(instrument.Model) ? $"{instrument.Model} (port {instrument.Port})" : instrument.Model,
                instrument)));
        }
        choices.Add(new MeterChoice("Simulated meter (no hardware)", null));
        return (choices, problem);
    }

    /// <summary>Starts a session with the chosen meter, closing the one in use.</summary>
    /// <param name="disableAio">Starts an i1 Display 3 without its AIO mode (I1D3_DISABLE_AIO); other meters ignore it.</param>
    public async Task OpenAsync(MeterChoice choice, MeterSettings settings, CancellationToken cancellationToken = default, bool disableAio = false)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await CloseCoreAsync();
            IMeter meter = choice.Instrument is { } instrument
                ? new SpotreadMeter(new SpotreadOptions
                {
                    Locator = new ArgyllLocator(AppPaths.ArgyllDirectory),
                    Port = instrument.Port,
                    Kind = instrument.Kind ?? MeterKind.Colorimeter,
                    UsbId = instrument.UsbId,
                    Model = instrument.Model,
                    DisableAio = disableAio,
                    PromptHandler = PromptHandler,
                })
                : new SimulatedMeter(() => _generators.LastPatch, options: SimulatedMeterOptions.Realistic with { ReadDelay = TimeSpan.FromMilliseconds(400) });
            try
            {
                await meter.OpenAsync(settings, cancellationToken);
            }
            catch
            {
                await meter.DisposeAsync();
                throw;
            }
            // Reopening the same instrument (the usual answer to a drop) keeps its count; another meter starts afresh.
            var key = choice.Instrument is { } i ? $"{i.UsbId}|{i.Port}" : "simulated";
            if (key != _linkKey) Link.Reset();
            _linkKey = key;
            if (meter is SpotreadMeter spotread)
            {
                spotread.LinkFailed += error => Link.Record(error.Message.TrimEnd('.'), DateTimeOffset.Now);
                spotread.SessionLost += error => StartupLog.Write($"meter session lost: {error.GetType().Name}: {error.Message.ReplaceLineEndings(" ")}");
                spotread.QuitForced += () => StartupLog.Write("meter tool did not quit when asked and was stopped");
            }
            Current = new Tpgc.Calibration.Runner.PatchChangeMeter(meter, new Screen(_generators, () => CurrentSettle?.Invoke() ?? TimeSpan.FromSeconds(1)), StartupLog.Write);
            CurrentChoice = choice;
            CurrentSettings = settings;
            Changed?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CloseAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await CloseCoreAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task CloseCoreAsync()
    {
        if (Current is null) return;
        var old = Current;
        Current = null;
        CurrentChoice = null;
        CurrentSettings = null;
        Changed?.Invoke();
        try
        {
            await old.CloseAsync();
        }
        catch (MeterException)
        {
            // The instrument is being released; a failed goodbye changes nothing.
        }
        await old.DisposeAsync();
    }

    public Task<Measurement> ReadAsync(CancellationToken cancellationToken = default)
    {
        var meter = Current ?? throw new MeterException("No meter is connected.");
        return meter.ReadAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync() => await CloseAsync();

    private sealed class Screen(GeneratorService generators, Func<TimeSpan> settle) : Tpgc.Calibration.Runner.IPatchScreen
    {
        public Tpgc.Core.Patterns.PatchRequest? Shown => generators.LastPatch;

        public bool CanMissPatches => generators.Current is Tpgc.Lg.Patterns.LgTvPatternGenerator;

        public async Task ShowAgainAsync(Tpgc.Core.Patterns.PatchRequest patch, bool restart, CancellationToken cancellationToken)
        {
            // A projector shows a notice over its full-field patches when they start, so there the patch is only sent again.
            if (restart && generators.Current is not Tpgc.Lg.Patterns.LgTvPatternGenerator { IsProjector: true })
            {
                await generators.ClearAsync(cancellationToken);
                await Task.Delay(500, cancellationToken);
            }
            await generators.ShowPatchAsync(patch, cancellationToken);
            var wait = settle();
            await Task.Delay(wait > TimeSpan.FromSeconds(2) ? wait : TimeSpan.FromSeconds(2), cancellationToken);
        }
    }
}
