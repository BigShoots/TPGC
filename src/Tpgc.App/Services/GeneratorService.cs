using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Tpgc.Calibration.Lut;
using Tpgc.Core.Patterns;
using Tpgc.Generators.MadTpg;
using Tpgc.Generators.PGenerator;
using Tpgc.PatchGenerator;

namespace Tpgc.App.Services;

/// <summary>
/// Owns the pattern generator the user selected. Everything in the application
/// that needs a patch on screen asks this service.
/// </summary>
public sealed class GeneratorService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _display;

    public GeneratorService() => Cover = new PatchWindowCover(IsDisplayShared, (fullscreen, onTop) =>
        (Current as BuiltInPatchGenerator)?.SetWindow(fullscreen, onTop));

    /// <summary>
    /// When the TPGC patch window covers its display. Measurements register here, so a display TPGC
    /// is on is covered only while they run, and Esc in the patch window stops them. Use it on the UI thread.
    /// </summary>
    public PatchWindowCover Cover { get; }

    private bool IsDisplayShared() => Current is BuiltInPatchGenerator { IsRemote: false } && DisplayCatalog.SharesApp(_display);

    /// <summary>
    /// Asks the user something while TPGC can be reached: a patch window that covers TPGC gives the
    /// display back for the question, then covers it and shows its patch again, settled for the meter.
    /// </summary>
    public async Task AskUncoveredAsync(Func<Task> ask, TimeSpan settle, CancellationToken cancellationToken)
    {
        var before = (Current as BuiltInPatchGenerator)?.IsFullscreen == true;
        bool uncovered;
        using (Cover.Uncover())
        {
            uncovered = before && Current is BuiltInPatchGenerator { IsFullscreen: false };
            await ask();
        }
        if (!uncovered || Current is not BuiltInPatchGenerator { IsFullscreen: true } window) return;
        await window.ReshowAsync(cancellationToken);
        await Task.Delay(settle, cancellationToken);
    }

    public IPatternGenerator? Current { get; private set; }

    /// <summary>The patch now on screen, or null when none is shown.</summary>
    public PatchRequest? LastPatch { get; private set; }

    /// <summary>
    /// Switches a PGenerator to the other class of resolution, 1080p from 4K and 4K from anything lower, and
    /// returns what switches it back. Null when another generator is in use or the display has no such mode.
    /// </summary>
    public async Task<Func<Task>?> VisitOtherResolutionAsync(CancellationToken cancellationToken)
    {
        if (Current is not PGeneratorRemoteGenerator device) return null;
        var config = await device.GetConfigAsync(cancellationToken);
        var modes = await device.GetModesAsync(cancellationToken);
        // The device keeps the chosen timing by name: a TV can offer another list after it wakes, and then a
        // number means another mode. So both are looked up again before each switch.
        if ((PGeneratorDisplayMode.Named(modes, config.Raw.GetValueOrDefault("mode_res")) ?? modes.FirstOrDefault(m => m.Index == config.ModeIndex)) is not { } home
            || PGeneratorDisplayMode.OtherResolution(modes, home.Index) is not { } other || modes.First(m => m.Index == other) is not { } away) return null;

        // The TV needs a moment with a new signal before it takes settings for it.
        async Task GoAsync(PGeneratorDisplayMode mode, CancellationToken token)
        {
            var now = PGeneratorDisplayMode.Named(await device.GetModesAsync(token), mode.Name)
                ?? throw new InvalidOperationException($"The display no longer offers {mode.Resolution} at {mode.RefreshHz:0.##} Hz.");
            await device.SetConfigAsync(new PGeneratorConfigChange { ModeIndex = now.Index }, token);
            await Task.Delay(TimeSpan.FromSeconds(5), token);
        }

        Task BackAsync() => GoAsync(home, CancellationToken.None);
        try
        {
            await GoAsync(away, cancellationToken);
        }
        catch
        {
            await BackAsync();
            throw;
        }

        return BackAsync;
    }

    /// <summary>When the picture last changed (a patch shown or the screen cleared), in UTC; null before the first.</summary>
    public DateTime? ScreenChangedAt { get; private set; }

    public event Action? Changed;

    /// <summary>Raised after a measurement patch is shown, so a diagnostic pattern left up gives way to it.</summary>
    public event Action? PatchShown;

    /// <summary>The Correction LUT every patch goes through, or null (the Calibration card's Correction LUT).</summary>
    public CubeLut? CorrectionLut { get; private set; }

    /// <summary>The library name of the Correction LUT, or empty.</summary>
    public string CorrectionLutName { get; private set; } = "";

    /// <summary>Sets or clears (null) the Correction LUT.</summary>
    public void SetCorrectionLut(string name, CubeLut? cube)
    {
        CorrectionLut = cube;
        CorrectionLutName = cube is null ? "" : name;
        ApplyProfileHandling();
    }

    private int _suspended;

    /// <summary>
    /// How the TPGC Pattern Generator and Companion treat the display's colour profile for
    /// measurements (the Calibration card's Profile handling). Other generators ignore it.
    /// </summary>
    public ProfileCorrection ProfileHandling { get; private set; } = ProfileCorrection.System;

    /// <summary>The handling a TPGC generator uses now: the Correction LUT replaces a profile transform, as on PGenerator+.</summary>
    public ProfileCorrection EffectiveProfileHandling => CorrectionLut is not null ? ProfileCorrection.System : ProfileHandling;

    /// <summary>Sets the profile handling; it reaches the generator from the next patch.</summary>
    public void SetProfileHandling(ProfileCorrection handling)
    {
        ProfileHandling = handling;
        ApplyProfileHandling();
    }

    private void ApplyProfileHandling()
    {
        if (Volatile.Read(ref _suspended) == 0 && Current is BuiltInPatchGenerator builtIn)
            builtIn.SetCorrection(EffectiveProfileHandling);
    }

    /// <summary>
    /// Measures the uncorrected display path until the returned handle is disposed: the Correction
    /// LUT is set aside and the built-in generator stops applying the display's colour profile.
    /// Both come back afterwards. Profile builds use this, as the profile describes the bare display.
    /// </summary>
    public IDisposable SuspendCorrections()
    {
        var lut = CorrectionLut;
        var lutName = CorrectionLutName;
        Interlocked.Increment(ref _suspended);
        CorrectionLut = null;
        CorrectionLutName = "";
        (Current as BuiltInPatchGenerator)?.SetCorrection(ProfileCorrection.None);
        return new Restore(() =>
        {
            Interlocked.Decrement(ref _suspended);
            // A LUT chosen during the run wins over the one set aside.
            if (CorrectionLut is null) SetCorrectionLut(lutName, lut);
            else ApplyProfileHandling();
        });
    }

    private sealed class Restore(Action action) : IDisposable
    {
        private Action? _action = action;

        public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
    }

    /// <summary>Starts the packaged patch generator on a display of this computer. On the display TPGC is on,
    /// the window covers it only while a measurement runs (see <see cref="Cover"/>).</summary>
    public Task StartBuiltInAsync(string? display, bool fullscreen, CancellationToken cancellationToken = default)
    {
        var exe = AppPaths.PatchGeneratorExecutable
            ?? throw new PatternGeneratorException("The patch generator is missing from this installation.");
        StartupLog.Write(DisplayCatalog.Describe(display));
        var shared = DisplayCatalog.SharesApp(display);
        _display = display;
        return StartAsync(new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
        {
            ExecutablePath = exe,
            Diagnostic = StartupLog.Write,
            Display = display,
            Fullscreen = fullscreen && !shared,
            OnTop = shared,
        }), cancellationToken);
    }

    /// <summary>Connects to a PGenerator on the network.</summary>
    public Task StartPGeneratorAsync(string host, CancellationToken cancellationToken = default) =>
        StartAsync(new PGeneratorRemoteGenerator(new PGeneratorRemoteOptions { Host = host }), cancellationToken);

    /// <summary>Connects to madTPG on the named computer.</summary>
    public Task StartMadTpgAsync(string host, CancellationToken cancellationToken = default) =>
        StartAsync(new MadTpgGenerator(new MadTpgOptions { Host = host }), cancellationToken);

    /// <summary>Replaces the current generator with the given one once it has connected.</summary>
    public async Task StartAsync(IPatternGenerator generator, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await StopCoreAsync();
            try
            {
                await generator.ConnectAsync(cancellationToken);
            }
            catch
            {
                await generator.DisposeAsync();
                throw;
            }
            Current = generator;
            if (generator is BuiltInPatchGenerator window)
            {
                window.EscapePressed += () => Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(Current, window)) Cover.Escape();
                });
                // A closed patch window stops the measurement as Esc does, and no generator runs any more.
                window.WindowClosed += () => Dispatcher.UIThread.Post(async () =>
                {
                    if (!ReferenceEquals(Current, window)) return;
                    Cover.Escape();
                    await StopAsync();
                });
            }
            if (generator is BuiltInPatchGenerator builtIn)
                builtIn.SetCorrection(Volatile.Read(ref _suspended) == 0 ? EffectiveProfileHandling : ProfileCorrection.None);
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    private async Task StopCoreAsync()
    {
        if (Current is null) return;
        var old = Current;
        LastPatch = null;
        Current = null;
        try
        {
            await old.DisconnectAsync();
        }
        catch (Exception)
        {
            // The generator is going away; a failed goodbye changes nothing.
        }
        await old.DisposeAsync();
    }

    public async Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        var generator = Current ?? throw new PatternGeneratorException("No pattern generator is running.");
        var shown = CorrectionLut is { } cube ? PatchCorrection.Apply(patch, cube) : patch;
        // A PGenerator shows a patch in the mode its output is in, so a run in another signal mode
        // switches the output first (the renderer restarts, as when the mode is changed by hand).
        if (generator is PGeneratorRemoteGenerator device) await device.EnsureSignalModeAsync(patch.Signal, cancellationToken);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await generator.ShowPatchAsync(shown, cancellationToken);
        if (generator is Tpgc.Lg.Patterns.LgTvPatternGenerator)
            StartupLog.Write(FormattableString.Invariant($"TV took patch {shown.Name} [{shown.R:0.##} {shown.G:0.##} {shown.B:0.##}/{shown.InputMax} {shown.Signal}] in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"));
        LastPatch = patch;
        ScreenChangedAt = DateTime.UtcNow;
        PatchShown?.Invoke();
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        if (Current is { } generator) await generator.ClearAsync(cancellationToken);
        LastPatch = null;
        ScreenChangedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// The selected generator as one object that stays valid when the user changes
    /// generators, for code that runs a whole series.
    /// </summary>
    public IPatternGenerator Selected => new SelectedGenerator(this);

    public async ValueTask DisposeAsync() => await StopAsync();

    private sealed class SelectedGenerator(GeneratorService service) : IPatternGenerator
    {
        public GeneratorInfo Info => service.Current?.Info ?? new GeneratorInfo("none", "No generator", GeneratorCapabilities.None);
        public bool IsConnected => service.Current?.IsConnected ?? false;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default) => service.ShowPatchAsync(patch, cancellationToken);
        public Task ClearAsync(CancellationToken cancellationToken = default) => service.ClearAsync(cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
