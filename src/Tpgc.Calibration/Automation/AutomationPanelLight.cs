namespace Tpgc.Calibration.Automation;

/// <summary>Finds the panel light level (0 to 100) at which 100% white reaches a luminance.</summary>
public static class AutomationPanelLight
{
    /// <summary>Close enough to stop: within 1% of the target.</summary>
    private const double Tolerance = 0.01;

    /// <summary>The next level to measure, or null when the best one has been measured.</summary>
    public static int? Next(IReadOnlyCollection<(int Level, double Y)> reads, double target)
    {
        if (reads.Count == 0 || !(target > 0) || reads.Any(r => Math.Abs(r.Y - target) <= target * Tolerance)) return null;
        var low = reads.Where(r => r.Y < target).OrderByDescending(r => r.Level).Cast<(int Level, double Y)?>().FirstOrDefault();
        var high = reads.Where(r => r.Y >= target).OrderBy(r => r.Level).Cast<(int Level, double Y)?>().FirstOrDefault();
        int next;
        if (low is { } a && high is { } b)
        {
            if (b.Level - a.Level <= 1) return null;
            next = Math.Clamp((int)Math.Round(a.Level + (b.Level - a.Level) * (target - a.Y) / (b.Y - a.Y)), a.Level + 1, b.Level - 1);
        }
        else if (low is { } dark)
        {
            if (dark.Level >= 100) return null;
            next = dark.Y > 0 ? (int)Math.Clamp(Math.Round(dark.Level * target / dark.Y), dark.Level + 1, 100) : 100;
        }
        else
        {
            var bright = high!.Value;
            if (bright.Level <= 0) return null;
            next = (int)Math.Clamp(Math.Round(bright.Level * target / bright.Y), 0, bright.Level - 1);
        }
        return reads.Any(r => r.Level == next) ? null : next;
    }

    /// <summary>The measured level closest to the target.</summary>
    public static (int Level, double Y) Best(IEnumerable<(int Level, double Y)> reads, double target) => reads.MinBy(r => Math.Abs(r.Y - target));
}
