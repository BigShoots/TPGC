using System;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Tpgc.App.Controls;

/// <summary>
/// Drives the breathing of a chart's live marker: redraws its owner about 30 times a second while
/// a marker is shown and stops when there is none.
/// </summary>
internal sealed class LivePulse
{
    private readonly Control _owner;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DispatcherTimer? _timer;

    public LivePulse(Control owner) => _owner = owner;

    /// <summary>0..1, one full breath every 1.2 seconds.</summary>
    public double Value => 0.5 + 0.5 * Math.Sin(_clock.Elapsed.TotalSeconds * 2 * Math.PI / 1.2);

    public void Set(bool active)
    {
        if (active && _timer is null)
        {
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => _owner.InvalidateVisual());
            _timer.Start();
        }
        else if (!active && _timer is not null)
        {
            _timer.Stop();
            _timer = null;
        }
    }
}
