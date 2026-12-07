using Tpgc.Core.Meters;

namespace Tpgc.Calibration.Runner;

/// <summary>
/// Keeps the meter on the CIE 1931 2° observer while LG Auto Cal reads, as the reference forces for
/// every Auto Cal read. Holds nest: the first one reopens a meter set to another observer (only a
/// spectrometer can be), later ones only count, and the last release reopens it on its own observer.
/// So a Full Auto Cal run that holds for its whole length switches once, and its stages switch not at all.
/// </summary>
public sealed class StandardObserverHold(Func<IMeter?> currentMeter)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _depth;
    private IMeter? _meter;
    private MeterSettings? _restore;

    /// <summary>How many holds are open.</summary>
    public int Depth => _depth;

    /// <summary>Opens a hold; the first one moves the meter to the 1931 2° observer when it is on another.</summary>
    /// <exception cref="MeterException">The meter could not be reopened; no hold is open then.</exception>
    public async Task AcquireAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_depth == 0)
            {
                var meter = currentMeter();
                _restore = await MeterSessionSwitch.ChangeAsync(meter, MeterSessionSwitch.StandardObserver, unattended: false, cancellationToken).ConfigureAwait(false);
                _meter = _restore is null ? null : meter;
            }
            _depth++;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Closes a hold; the last one puts the meter back on the observer it had, unless it was
    /// replaced or closed meanwhile. Never throws: a failed reopen is left to the next session.
    /// </summary>
    public async Task ReleaseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_depth == 0 || --_depth > 0) return;
            var (meter, restore) = (_meter, _restore);
            (_meter, _restore) = (null, null);
            if (meter is null || restore is null || !ReferenceEquals(currentMeter(), meter) || !meter.IsOpen) return;
            try
            {
                await MeterSessionSwitch.RestoreAsync(meter, restore, CancellationToken.None).ConfigureAwait(false);
            }
            catch (MeterException)
            {
                // The meter is reopened as the next connection needs it.
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
