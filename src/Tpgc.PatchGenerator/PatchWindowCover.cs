namespace Tpgc.PatchGenerator;

/// <summary>What a measurement needs from the patch window.</summary>
public enum PatchCoverage
{
    /// <summary>The user works in TPGC during the run, so a display they share stays uncovered.</summary>
    Shared,
    /// <summary>Cover the display when the user chose that, also when TPGC is on it.</summary>
    Cover,
    /// <summary>Cover the display whatever the user chose (Windows applies MHC2 to a fullscreen HDR window).</summary>
    Require,
}

/// <summary>
/// Decides when the patch window covers its display. On a display TPGC is not on, it covers it
/// whenever the user chose that. On the display TPGC is on, it covers it only while a measurement
/// runs, and gives it back while the user is asked something; otherwise TPGC could not be reached.
/// </summary>
/// <param name="isShared">Whether TPGC is on the patch window's display now.</param>
/// <param name="apply">Takes (cover the display, keep the window above other windows).</param>
public sealed class PatchWindowCover(Func<bool> isShared, Action<bool, bool> apply)
{
    private readonly object _gate = new();
    private readonly List<Run> _runs = [];
    private int _uncovered;
    private bool _escaped;

    /// <summary>The user's choice to cover the whole display.</summary>
    public bool Wanted { get; set; } = true;

    /// <summary>True while a measurement is registered.</summary>
    public bool IsMeasuring
    {
        get { lock (_gate) return _runs.Count > 0; }
    }

    /// <summary>The window state for now: (cover the display, keep the window above other windows).</summary>
    public (bool Fullscreen, bool OnTop) Current()
    {
        var shared = isShared();
        lock (_gate)
        {
            var needed = _runs.Count == 0 ? PatchCoverage.Shared : _runs.Max(r => r.Coverage);
            var fullscreen = needed == PatchCoverage.Require || (Wanted && (!shared || needed == PatchCoverage.Cover));
            return (fullscreen && !_escaped && !(shared && _uncovered > 0), shared);
        }
    }

    /// <summary>Applies the window state for now.</summary>
    public void Refresh()
    {
        var (fullscreen, onTop) = Current();
        apply(fullscreen, onTop);
    }

    /// <summary>Registers a measurement until the returned handle is disposed. <paramref name="stop"/> is what Esc does.</summary>
    public IDisposable Begin(PatchCoverage coverage, Action stop)
    {
        var run = new Run(coverage, stop);
        lock (_gate)
        {
            if (_runs.Count == 0) _escaped = false;
            _runs.Add(run);
        }
        Refresh();
        return new Handle(() =>
        {
            lock (_gate) _runs.Remove(run);
            Refresh();
        });
    }

    /// <summary>Uncovers a display TPGC is on until the returned handle is disposed, so the user can answer a question.</summary>
    public IDisposable Uncover()
    {
        lock (_gate) _uncovered++;
        Refresh();
        return new Handle(() =>
        {
            lock (_gate) _uncovered--;
            Refresh();
        });
    }

    /// <summary>
    /// The user pressed Esc in the patch window: every registered measurement stops, and the
    /// display stays uncovered until the next one. Returns false when nothing was running.
    /// </summary>
    public bool Escape()
    {
        Run[] runs;
        lock (_gate)
        {
            _escaped = true;
            runs = [.. _runs];
        }
        Refresh();
        foreach (var run in runs) run.Stop();
        return runs.Length > 0;
    }

    private sealed record Run(PatchCoverage Coverage, Action Stop);

    private sealed class Handle(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
