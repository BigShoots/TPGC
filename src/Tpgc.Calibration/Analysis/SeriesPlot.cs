using Tpgc.Calibration.Series;

namespace Tpgc.Calibration.Analysis;

/// <summary>Combine chart points for a manual re-read without modifying either run.</summary>
public static class SeriesPlot
{
    public static bool Matches(IReadOnlyList<SeriesStep> steps, IReadOnlyList<ColorInput> previous)
    {
        if (previous.Count == 0) return false;
        // Record equality includes patch codes, range and authored targets, even for renamed series.
        var expected = steps.ToHashSet();
        return previous.All(r => expected.Contains(r.Step));
    }

    public static IReadOnlyList<GreyscalePoint> Greys(IReadOnlyList<GreyscalePoint> previous, IReadOnlyList<GreyscalePoint> current)
    {
        var measured = current.Select(p => p.StimulusPercent).ToHashSet();
        return previous.Where(p => !measured.Contains(p.StimulusPercent))
            .Concat(current).OrderBy(p => p.StimulusPercent).ToArray();
    }

    public static IReadOnlyList<ColorInput> Colours(IReadOnlyList<ColorInput> previous, IReadOnlyList<ColorInput> current)
    {
        var points = previous.ToDictionary(r => r.Step.Name);
        foreach (var reading in current) points[reading.Step.Name] = reading;
        return points.Values.ToArray();
    }
}
