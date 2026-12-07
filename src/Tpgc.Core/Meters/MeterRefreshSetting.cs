using System.Globalization;

namespace Tpgc.Core.Meters;

/// <summary>
/// The saved meter refresh rate, stored as the PGenerator web page stores it: empty for Match Display
/// Setting (the default), <c>auto</c> for letting the meter work it out, else a rate in Hz.
/// </summary>
public static class MeterRefreshSetting
{
    /// <summary>Match the refresh rate of the generator's active output mode (the default).</summary>
    public const string MatchDisplay = "";

    /// <summary>No override: the meter detects the refresh rate itself.</summary>
    public const string Auto = "auto";

    /// <summary>
    /// The refresh rate to hand the meter, or null for none. Match Display uses
    /// <paramref name="displayHz"/>, the active output mode's refresh, and falls back to the meter's own
    /// detection when it is not known; Auto is always the meter's own detection.
    /// </summary>
    public static double? Resolve(string? setting, double? displayHz)
    {
        var text = (setting ?? "").Trim();
        if (text.Length == 0) return displayHz is { } hz && double.IsFinite(hz) && hz > 0 ? hz : null;
        if (text.Equals(Auto, StringComparison.OrdinalIgnoreCase)) return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) && double.IsFinite(rate) && rate > 0 ? rate : null;
    }
}
