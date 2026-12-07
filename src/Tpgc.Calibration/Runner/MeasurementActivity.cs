namespace Tpgc.Calibration.Runner;

/// <summary>
/// Which pages are measuring now, and how to stop them. Each page that reads the meter marks itself busy
/// while it measures; a change that would pull the signal out from under a read (applying new output
/// settings, for one) asks here first and can stop the reads before it goes ahead.
/// </summary>
public sealed class MeasurementActivity
{
    private readonly object _gate = new();
    private readonly List<(string Source, string Name, Action? Stop)> _active = [];

    /// <summary>The one shared by every page of the application.</summary>
    public static MeasurementActivity Shared { get; } = new();

    /// <summary>Raised after a page starts or stops measuring, on the thread that reported it.</summary>
    public event Action? Changed;

    /// <summary>True while any page is measuring.</summary>
    public bool IsMeasuring
    {
        get
        {
            lock (_gate) return _active.Count > 0;
        }
    }

    /// <summary>The names of the pages measuring now, in the order they started.</summary>
    public IReadOnlyList<string> Names
    {
        get
        {
            lock (_gate) return _active.Select(a => a.Name).Distinct().ToList();
        }
    }

    /// <summary>The pages measuring now as one phrase, for example "Calibration" or "Calibration and 3D LUT".</summary>
    public string Describe()
    {
        var names = Names;
        return names.Count switch
        {
            0 => "",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
    }

    /// <summary>
    /// Marks <paramref name="source"/> as measuring or not. <paramref name="stop"/> asks its run to stop; a
    /// run that cannot be stopped passes null and is waited for.
    /// </summary>
    public void Set(string source, bool measuring, string name, Action? stop = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        bool changed;
        lock (_gate)
        {
            var index = _active.FindIndex(a => a.Source == source);
            if (measuring)
            {
                changed = index < 0;
                if (index >= 0) _active[index] = (source, name, stop);
                else _active.Add((source, name, stop));
            }
            else
            {
                changed = index >= 0;
                if (index >= 0) _active.RemoveAt(index);
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Asks every run to stop. Returns how many were asked; a failing stop does not keep the others from theirs.</summary>
    public int StopAll()
    {
        List<Action> stops;
        lock (_gate) stops = _active.Where(a => a.Stop is not null).Select(a => a.Stop!).ToList();
        foreach (var stop in stops)
        {
            try
            {
                stop();
            }
            catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException)
            {
                // The run ended while it was being stopped.
            }
        }
        return stops.Count;
    }

    /// <summary>
    /// Waits until no page is measuring. False when <paramref name="timeout"/> passes first (a meter
    /// finishes the reading it started, which can take a while in the dark).
    /// </summary>
    public async Task<bool> WaitUntilIdleAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var until = DateTime.UtcNow + timeout;
        while (IsMeasuring)
        {
            if (DateTime.UtcNow >= until) return false;
            await Task.Delay(100, cancellationToken).ConfigureAwait(true);
        }
        return true;
    }
}
