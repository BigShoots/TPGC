using System;
using System.Collections.Generic;
using System.Linq;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>One row of the series averages table.</summary>
/// <param name="Group">Colour of a saturation sweep, "Overall" after the groups, or "Average" for other series.</param>
/// <param name="Count">Patches with a colour error.</param>
/// <param name="AverageDx">Mean of |Δx| between measured and target chromaticity.</param>
/// <param name="AverageDy">Mean of |Δy|.</param>
/// <param name="AverageLuminance">Mean measured luminance in cd/m2.</param>
/// <param name="Swatch">Target chromaticity of the group's most saturated patch, for its colour chip; null for the total row.</param>
public sealed record ColorAverageRow(string Group, int Count, double? AverageDx, double? AverageDy, double? AverageLuminance,
    double? AverageDeltaE, double? MaxDeltaE, bool IsTotal, Chromaticity? Swatch);

/// <summary>
/// The series averages of a colour report: saturation sweeps are grouped by colour with an overall
/// row after them; other series get a single average row.
/// </summary>
public static class ColorAverages
{
    public static IReadOnlyList<ColorAverageRow> Compute(ColorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var points = report.Points.Where(p => p.Measured.Y > 0).ToList();
        if (points.Count == 0) return [];
        var sweep = points.Any(p => p.Kind == SeriesStepKind.Saturation);
        var rows = new List<ColorAverageRow>();
        if (sweep)
        {
            foreach (var group in points.GroupBy(GroupName))
                rows.Add(Row(group.Key, group.ToList(), false, group.OrderBy(p => p.SaturationPercent ?? 0).Last().Target));
        }
        rows.Add(Row(sweep ? "Overall" : "Average", points, true, null));
        return rows;
    }

    /// <summary>"Red 75%" belongs to "Red"; a name with no trailing level is its own group.</summary>
    internal static string GroupName(ColorPoint point)
    {
        var name = point.Name.Trim();
        var space = name.LastIndexOf(' ');
        return point.Kind == SeriesStepKind.Saturation && space > 0 && name.EndsWith('%') ? name[..space] : name;
    }

    private static ColorAverageRow Row(string name, List<ColorPoint> points, bool total, Chromaticity? swatch)
    {
        var errors = points.Where(p => p.DeltaE is not null).Select(p => p.DeltaE!.Value).ToList();
        var dx = new List<double>();
        var dy = new List<double>();
        foreach (var p in points)
        {
            if (p.MeasuredChromaticity is not { } m) continue;
            dx.Add(Math.Abs(m.X - p.Target.X));
            dy.Add(Math.Abs(m.Y - p.Target.Y));
        }
        return new ColorAverageRow(name, errors.Count,
            dx.Count > 0 ? dx.Average() : null,
            dy.Count > 0 ? dy.Average() : null,
            points.Average(p => p.Measured.Y),
            errors.Count > 0 ? errors.Average() : null,
            errors.Count > 0 ? errors.Max() : null,
            total, swatch);
    }
}
