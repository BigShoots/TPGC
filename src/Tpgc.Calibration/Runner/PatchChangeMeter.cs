using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Runner;

/// <summary>What <see cref="PatchChangeMeter"/> needs from the generator that draws the patches.</summary>
public interface IPatchScreen
{
    /// <summary>The patch that should be on screen, or null.</summary>
    PatchRequest? Shown { get; }

    /// <summary>True when this generator can accept a patch and still leave the one before on screen.</summary>
    bool CanMissPatches { get; }

    /// <summary>Shows the patch again and waits for it to settle; <paramref name="restart"/> switches the pattern off first.</summary>
    Task ShowAgainAsync(PatchRequest patch, bool restart, CancellationToken cancellationToken);
}

/// <summary>
/// A meter that notices when the screen did not change. The pattern generator inside some LG TVs
/// accepts a new patch and now and then keeps the old one on screen, so the old patch is measured
/// under the name of the new one. One such reading in a 3D LUT profile gives a LUT that shows a
/// wrong colour everywhere. A reading that repeats the one before although the patch is clearly
/// different is therefore taken again with the patch sent once more, and then with the pattern
/// switched off and on.
/// </summary>
public sealed class PatchChangeMeter(IMeter inner, IPatchScreen screen, Action<string>? log = null) : ISeriesMeter
{
    /// <summary>How often a repeated reading is taken again.</summary>
    public const int Retries = 3;

    private (PatchRequest Patch, Measurement Reading)? _last;
    private (double Level, Measurement Reading)? _limit;
    private Measurement? _black;

    /// <summary>The meter itself.</summary>
    public IMeter Inner => inner;

    public MeterInfo? Info => inner.Info;
    public bool IsOpen => inner.IsOpen;
    public MeterSettings? Settings => (inner as ISeriesMeter)?.Settings;
    public bool CanRestartUnattended => inner is ISeriesMeter { CanRestartUnattended: true };

    public Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default) => inner.OpenAsync(settings, cancellationToken);
    public Task CloseAsync(CancellationToken cancellationToken = default) => inner.CloseAsync(cancellationToken);
    public ValueTask DisposeAsync() => inner.DisposeAsync();

    public Task<Measurement> ReadAsync(CancellationToken cancellationToken = default) =>
        ReadCheckedAsync(inner.ReadAsync, cancellationToken);

    public Task<Measurement> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
        ReadCheckedAsync(token => inner is ISeriesMeter control ? control.ReadAsync(timeout, token) : inner.ReadAsync(token), cancellationToken);

    private async Task<Measurement> ReadCheckedAsync(Func<CancellationToken, Task<Measurement>> read, CancellationToken cancellationToken)
    {
        var patch = screen.Shown;
        var reading = await read(cancellationToken).ConfigureAwait(false);
        Log(patch, reading, "");
        if (patch is null) return reading;
        if (screen.CanMissPatches)
        {
            var retry = 0;
            var first = reading;
            var missed = Missed(patch, reading);
            // A panel that shows the right patch warms up a little from try to try, so a try counts as a new
            // picture only when it is clearly different from the first reading.
            while (missed && retry < Retries)
            {
                retry++;
                await screen.ShowAgainAsync(patch, restart: retry > 1, cancellationToken).ConfigureAwait(false);
                // Something else was put on screen in the meantime: the reading belongs to the caller as it is.
                if (screen.Shown != patch) return reading;
                reading = await read(cancellationToken).ConfigureAwait(false);
                Log(patch, reading, $" (patch sent again, try {retry})");
                missed = Same(first, reading, Warming);
            }
            if (retry > 0)
            {
                log?.Invoke(missed ? $"Patch check: {patch.Name} still reads like the patch before after {Retries} tries, reading kept"
                    : $"Patch check: the screen had not changed to {patch.Name}, right after try {retry}");
                // Above the brightest white the display can show, different greys do read the same.
                if (missed && IsGrey(patch)) _limit = (Level(patch.R, patch), reading);
            }
        }
        _last = (patch, reading);
        if (Brightest(patch) < 0.005) _black = reading;
        return reading;
    }

    private void Log(PatchRequest? patch, Measurement m, string note)
    {
        if (log is null) return;
        var sent = patch is null ? "no patch"
            : FormattableString.Invariant($"{patch.Name} [{patch.R:0.##} {patch.G:0.##} {patch.B:0.##}/{patch.InputMax} {patch.Signal}]");
        log(FormattableString.Invariant($"Read {sent} X {m.X:0.####} Y {m.Y:0.####} Z {m.Z:0.####}{note}"));
    }

    /// <summary>True when the reading does not fit a screen that changed to the patch.</summary>
    private bool Missed(PatchRequest patch, Measurement reading)
    {
        // A lit patch that reads as black: the black shown before it (after a pattern insertion) is still there.
        if (Brightest(patch) > 0.15 && reading.Y < 0.003) return true;
        if (_last is not { } last || last.Patch.Signal != patch.Signal || !Different(last.Patch, patch)) return false;
        if (last.Reading.Y < 0.02 && reading.Y < 0.02) return false;
        // A projector or an LCD has a black of its own, and dark patches below it all read the same.
        if (_black is { } black && Brightest(patch) < 0.12 && Brightest(last.Patch) < 0.12 && reading.Y <= 1.1 * black.Y + 0.002) return false;
        if (_limit is { } limit && IsGrey(patch) && Level(patch.R, patch) >= limit.Level - 0.02 && Same(limit.Reading, reading, Warming)) return false;
        return Same(last.Reading, reading, 0.01);
    }

    // Two neighbouring steps of a greyscale are at least this far apart in signal; closer ones can read the same.
    private static bool Different(PatchRequest a, PatchRequest b) =>
        Math.Max(Math.Abs(Level(a.R, a) - Level(b.R, b)), Math.Max(Math.Abs(Level(a.G, a) - Level(b.G, b)), Math.Abs(Level(a.B, a) - Level(b.B, b)))) > 0.012;

    // How much the same patch can change over a few readings in a row while the panel warms up.
    private const double Warming = 0.03;

    // Two readings of the same patch agree within the tolerance, plus what the meter adds near black.
    private static bool Same(Measurement a, Measurement b, double tolerance)
    {
        double largest = Math.Max(a.X, Math.Max(a.Y, a.Z)), slack = tolerance * largest + 0.002;
        return Math.Abs(a.X - b.X) <= slack && Math.Abs(a.Y - b.Y) <= Math.Min(slack, tolerance * a.Y + 0.002) && Math.Abs(a.Z - b.Z) <= slack;
    }

    private static bool IsGrey(PatchRequest patch) => patch.R == patch.G && patch.G == patch.B;
    private static double Brightest(PatchRequest patch) => Level(Math.Max(patch.R, Math.Max(patch.G, patch.B)), patch);

    // The signal level of a code, 0 at black and 1 at the top of its range.
    private static double Level(double code, PatchRequest patch)
    {
        if (patch.InputMax <= 0) return 0;
        if (patch.Range != SignalRange.Limited) return code / patch.InputMax;
        double scale = (patch.InputMax + 1) / 256.0;
        return (code - 16 * scale) / (219 * scale);
    }
}
