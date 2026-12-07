using Tpgc.Core.Meters;

namespace Tpgc.Calibration.Runner;

/// <summary>
/// Reopens a meter session with changed settings (low-light integration, observer) for reads that
/// a measurement series does not run, and puts the session back afterwards.
/// </summary>
public static class MeterSessionSwitch
{
    private const int Attempts = 2;

    /// <summary>
    /// The low-light integration for a read whose expected luminance is <paramref name="expected"/>
    /// cd/m²: the Measurement Options mode when it is known and strictly below the trigger,
    /// otherwise normal integration (the rule <see cref="SeriesRunner.LowLightModeFor"/> applies to a series).
    /// </summary>
    public static IntegrationMode LowLightMode(double? expected, SeriesRunOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.LowLightIntegration == IntegrationMode.Off) return IntegrationMode.Off;
        if (!double.IsFinite(options.LowLightTrigger) || options.LowLightTrigger <= 0) return IntegrationMode.Off;
        return expected is { } y && double.IsFinite(y) && y >= 0 && y < options.LowLightTrigger
            ? options.LowLightIntegration
            : IntegrationMode.Off;
    }

    /// <summary>
    /// <paramref name="settings"/> on the CIE 1931 2° observer, the one LG Auto Cal targets and report reads
    /// are scored in; unchanged when they already use it (no observer, or "1931_2").
    /// </summary>
    public static MeterSettings StandardObserver(MeterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Observer is null || string.Equals(settings.Observer, "1931_2", StringComparison.OrdinalIgnoreCase)
            ? settings
            : settings with { Observer = null };
    }

    /// <summary>
    /// Reopens <paramref name="meter"/> with <paramref name="change"/> applied to the settings of its
    /// session when that changes them. With <paramref name="unattended"/> a meter that cannot be
    /// restarted with nobody at it (a spectrometer) keeps its session.
    /// </summary>
    /// <returns>The settings the session had before, or null when it was left as it was.</returns>
    /// <exception cref="MeterException">The session could not be reopened.</exception>
    public static async Task<MeterSettings?> ChangeAsync(IMeter? meter, Func<MeterSettings, MeterSettings> change, bool unattended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (meter is not ISeriesMeter { Settings: { } current } control) return null;
        if (unattended && !control.CanRestartUnattended) return null;
        var wanted = change(current);
        if (wanted == current) return null;
        await ReopenAsync(control, wanted, cancellationToken).ConfigureAwait(false);
        return current;
    }

    /// <summary>Reopens <paramref name="meter"/> with <paramref name="settings"/> unless its session already has them.</summary>
    /// <exception cref="MeterException">The session could not be reopened.</exception>
    public static async Task RestoreAsync(IMeter? meter, MeterSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (meter is not ISeriesMeter { Settings: { } current } control || current == settings) return;
        await ReopenAsync(control, settings, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReopenAsync(ISeriesMeter meter, MeterSettings settings, CancellationToken cancellationToken)
    {
        string? problem = null;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await meter.CloseAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (MeterException)
            {
                // The session is being replaced; a failed goodbye changes nothing.
            }
            try
            {
                await meter.OpenAsync(settings, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (MeterException error)
            {
                problem = error.Message;
            }
        }
        throw new MeterException($"The meter session could not be reopened after {Attempts} attempts. Check the meter's USB connection. ({problem ?? "The meter did not become ready."})");
    }
}
