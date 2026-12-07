using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Tpgc.Calibration.Reports;

/// <summary>
/// One scored step or patch of a report series, as it was charted.
/// </summary>
/// <param name="Series">The series it belongs to, for example "ColorChecker"; steps pair only within their series.</param>
/// <param name="Label">The step or patch name on the chart, for example "50" or "Dark Skin".</param>
/// <param name="Value">Its ΔE, or null when it was not measured.</param>
/// <param name="InSummary">False for a step the report leaves out of its averages (the 0% step, a black reference).</param>
/// <param name="Swatch">For a colour patch, its target colour as #RRGGBB; null otherwise.</param>
public sealed record ComparisonItem(string Series, string Label, double? Value, bool InSummary = true, string? Swatch = null);

/// <summary>One step or patch with its before (Pre-Cal) and after (Post-Cal) ΔE.</summary>
public sealed record ComparisonPair(string Series, string Label, double? Before, double? After, bool InSummary, string? Swatch);

/// <summary>Average and highest ΔE of each side, over the steps the report counts.</summary>
public sealed record ComparisonSummary(double? AverageBefore, double? MaxBefore, double? AverageAfter, double? MaxAfter)
{
    /// <summary>"Avg 2.41 → 0.62   Max 5.10 → 1.20", or the after side alone when there is no before.</summary>
    public string Text(bool hasBefore)
    {
        static string F(double? v) => v is { } d ? d.ToString("0.00", CultureInfo.InvariantCulture) : "--";
        return hasBefore
            ? $"Avg {F(AverageBefore)} → {F(AverageAfter)}   Max {F(MaxBefore)} → {F(MaxAfter)}"
            : $"Avg {F(AverageAfter)}   Max {F(MaxAfter)}";
    }
}

/// <summary>
/// Pairs the Pre-Cal and Post-Cal ΔE of a Full Auto Cal by series and step or patch name, for the
/// before and after charts, and sums each side up as the report does.
/// </summary>
public static class BeforeAfterComparison
{
    /// <summary>
    /// The pairs in Post-Cal order; a step only the Pre-Cal has follows the last step of its series
    /// (or goes last when the Post-Cal has none of that series). Names compare exactly; when a
    /// series repeats a name, the repeats pair in order.
    /// </summary>
    public static IReadOnlyList<ComparisonPair> Pair(IEnumerable<ComparisonItem>? before, IEnumerable<ComparisonItem> after)
    {
        var pending = new Dictionary<(string, string), Queue<ComparisonItem>>();
        var beforeList = before?.ToList() ?? [];
        foreach (var b in beforeList)
        {
            var key = (b.Series, b.Label);
            if (!pending.TryGetValue(key, out var queue)) pending[key] = queue = new Queue<ComparisonItem>();
            queue.Enqueue(b);
        }

        var pairs = new List<ComparisonPair>();
        foreach (var a in after)
        {
            ComparisonItem? b = pending.TryGetValue((a.Series, a.Label), out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
            pairs.Add(new ComparisonPair(a.Series, a.Label, b?.Value, a.Value, a.InSummary, a.Swatch ?? b?.Swatch));
        }

        // Pre-Cal steps the Post-Cal did not read: kept, with no after value, at the end of their series.
        foreach (var b in beforeList)
        {
            if (!pending.TryGetValue((b.Series, b.Label), out var queue) || queue.Count == 0 || !ReferenceEquals(queue.Peek(), b)) continue;
            queue.Dequeue();
            var pair = new ComparisonPair(b.Series, b.Label, b.Value, null, b.InSummary, b.Swatch);
            var lastOfSeries = pairs.FindLastIndex(p => p.Series == b.Series);
            if (lastOfSeries < 0) pairs.Add(pair);
            else pairs.Insert(lastOfSeries + 1, pair);
        }
        return pairs;
    }

    /// <summary>Average and highest ΔE of each side over the pairs the report counts.</summary>
    public static ComparisonSummary Summarize(IEnumerable<ComparisonPair> pairs)
    {
        var counted = pairs.Where(p => p.InSummary).ToList();
        var before = counted.Where(p => p.Before is not null).Select(p => p.Before!.Value).ToList();
        var after = counted.Where(p => p.After is not null).Select(p => p.After!.Value).ToList();
        return new ComparisonSummary(
            before.Count > 0 ? before.Average() : null, before.Count > 0 ? before.Max() : null,
            after.Count > 0 ? after.Average() : null, after.Count > 0 ? after.Max() : null);
    }

    /// <summary>
    /// True when a greyscale step label names the 0% step, which the report leaves out of its
    /// greyscale average (labels are stimulus percentages such as "0", "2.5" or "100").
    /// </summary>
    public static bool IsBlackStep(string label) =>
        double.TryParse(label.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v <= 0;
}
