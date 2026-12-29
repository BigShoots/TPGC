namespace Tpgc.Meters;

/// <summary>Which meter a list shows as chosen after the computer was searched again.</summary>
public static class MeterSelection
{
    /// <summary>The place of the simulated meter: after the instruments that were found.</summary>
    public const int Simulated = -1;

    /// <summary>
    /// Picks the instrument to select. A real meter replaces the simulated one, which is only the
    /// stand-in for a search that found nothing, unless the simulated meter is in use. A meter that
    /// moved to another port (macOS names it anew when it is plugged in again) stays selected when it
    /// is the only one. Otherwise a missing meter needs a new choice.
    /// </summary>
    /// <param name="found">The instruments found, in list order.</param>
    /// <param name="previous">The instrument selected before, or null for the simulated meter or none.</param>
    /// <param name="connected">True while the selected meter is connected.</param>
    /// <returns>An index in <paramref name="found"/>, <see cref="Simulated"/>, or null when the user has to choose.</returns>
    public static int? After(IReadOnlyList<DetectedInstrument> found, DetectedInstrument? previous, bool connected)
    {
        ArgumentNullException.ThrowIfNull(found);
        if (previous is null) return found.Count > 0 && !connected ? 0 : Simulated;
        for (int i = 0; i < found.Count; i++)
            if (found[i].Model == previous.Model && string.Equals(found[i].DevicePath, previous.DevicePath, StringComparison.OrdinalIgnoreCase))
                return i;
        return found.Count == 1 && !connected ? 0 : null;
    }
}
