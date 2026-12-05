using System.Globalization;

namespace Tpgc.Calibration.Runner;

/// <summary>Time left in a measurement run, from the average time per patch so far.</summary>
public static class RunEta
{
    /// <summary>Seconds left, or null until two patches are done (the first one includes settling).</summary>
    public static double? SecondsLeft(int done, int count, double elapsedSeconds)
    {
        if (done < 2 || count <= done || elapsedSeconds <= 0) return done >= count && count > 0 ? 0 : null;
        return elapsedSeconds / done * (count - done);
    }

    /// <summary>"n / N", followed by "· about 3 min left" once an estimate exists.</summary>
    public static string Describe(int done, int count, double elapsedSeconds)
    {
        var text = $"{done.ToString(CultureInfo.InvariantCulture)} / {count.ToString(CultureInfo.InvariantCulture)}";
        if (SecondsLeft(done, count, elapsedSeconds) is not { } left || done >= count) return text;
        return text + " · about " + Duration(left) + " left";
    }

    /// <summary>A rounded duration: "40 s", "3 min", "1 h 05 min".</summary>
    public static string Duration(double seconds)
    {
        if (seconds < 55) return $"{Math.Max(5, Math.Round(seconds / 5) * 5).ToString(CultureInfo.InvariantCulture)} s";
        var minutes = (int)Math.Round(seconds / 60);
        if (minutes < 60) return $"{minutes.ToString(CultureInfo.InvariantCulture)} min";
        return $"{(minutes / 60).ToString(CultureInfo.InvariantCulture)} h {(minutes % 60).ToString("00", CultureInfo.InvariantCulture)} min";
    }
}
