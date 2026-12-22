namespace Tpgc.Lg.Calibration;

/// <summary>Relative-map Dolby Vision uses 12-bit source codes independently of HDMI link depth.</summary>
public static class LgDvPatchRange
{
    public static bool DefaultFull(LgGeneration? tv)
    {
        if (tv is null) return false;
        if (tv.PlatformYear >= 2010) return tv.PlatformYear >= 2026;
        // A 2016 and a 2026 OLED can both have a C6 suffix. An OS update alone
        // cannot identify a model year on an earlier TV.
        return tv.IsWebOs26 && System.Text.RegularExpressions.Regex.IsMatch(
            tv.ModelName, @"^OLED\d{2,3}[A-Z]6", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>True for full, false for legal, null for an inconclusive check.</summary>
    public static bool? Probe(double black, double legalBlack, double white)
    {
        double scale = white - black, delta = legalBlack - black;
        if (!double.IsFinite(scale) || !double.IsFinite(delta) || scale < 5) return null;
        double legalLimit = Math.Max(.02, .0002 * scale);
        if (delta > .05 * scale || delta < -legalLimit) return null;
        if (delta >= Math.Max(.05, .0005 * scale)) return true;
        return delta <= legalLimit ? false : null;
    }
}
