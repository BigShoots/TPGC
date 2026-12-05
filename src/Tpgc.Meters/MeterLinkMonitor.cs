namespace Tpgc.Meters;

/// <summary>
/// Counts dropped meter links (the measurement tool exiting, the instrument not answering or not found
/// mid-session). One drop can be a glitch; repeated drops within <see cref="Window"/> usually mean a
/// loose cable, a weak USB port or an unpowered hub, which the interface shows as a warning.
/// </summary>
public sealed class MeterLinkMonitor
{
    private readonly object _gate = new();
    private readonly List<(DateTimeOffset At, string Reason)> _drops = [];

    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Drops within the window that make the link unstable.</summary>
    public int Threshold { get; init; } = 2;

    public event Action? Changed;

    /// <summary>True for errors that mean the link to the instrument was lost, not a failed reading.</summary>
    public static bool IsLinkFailure(Exception error) =>
        error is MeterProcessExitedException or MeterCommunicationException or MeterTimeoutException or MeterNotFoundException;

    public void Record(string reason, DateTimeOffset at)
    {
        lock (_gate)
        {
            _drops.Add((at, reason));
            Prune(at);
        }
        Changed?.Invoke();
    }

    public void Reset()
    {
        lock (_gate) _drops.Clear();
        Changed?.Invoke();
    }

    public int RecentDrops(DateTimeOffset now)
    {
        lock (_gate)
        {
            Prune(now);
            return _drops.Count;
        }
    }

    public bool IsUnstable(DateTimeOffset now) => RecentDrops(now) >= Threshold;

    /// <summary>A short explanation for the warning badge's tooltip.</summary>
    public string Describe(DateTimeOffset now)
    {
        lock (_gate)
        {
            Prune(now);
            if (_drops.Count == 0) return "";
            var last = _drops[^1];
            return $"The meter link dropped {_drops.Count} time{(_drops.Count == 1 ? "" : "s")} in the last {Window.TotalMinutes:0} minutes "
                + $"(last: {last.Reason}). Check the USB cable, use a port on the computer rather than a hub, or a powered hub.";
        }
    }

    private void Prune(DateTimeOffset now) => _drops.RemoveAll(d => now - d.At > Window);
}
