using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;

namespace Tpgc.App.ViewModels;

// The Full Auto Cal result charts beside the Auto Cal card: once a run has its Post-Cal measurements,
// four ΔE charts (greyscale and colour, before and after), coloured by severity like the series charts.
// Before and after of a kind share one value axis so their bars compare directly. Include and Separate
// luminance error rescore what is shown; nothing is measured again. They stay until the next Full Auto
// Cal or session.
public partial class CalibrationPageViewModel
{
    private IReadOnlyList<ReportSnapshot> _resultsPre = [];
    private IReadOnlyList<ReportSnapshot> _resultsPost = [];

    [ObservableProperty]
    public partial BarChartData? FullGreyBefore { get; set; }

    [ObservableProperty]
    public partial BarChartData? FullGreyAfter { get; set; }

    [ObservableProperty]
    public partial BarChartData? FullColorBefore { get; set; }

    [ObservableProperty]
    public partial BarChartData? FullColorAfter { get; set; }

    /// <summary>The measured and target luminance of the before and after greyscale, on one shared axis.</summary>
    [ObservableProperty]
    public partial ChartData? FullLuminanceBefore { get; set; }

    [ObservableProperty]
    public partial ChartData? FullLuminanceAfter { get; set; }

    [ObservableProperty]
    public partial string FullGreyBeforeTitle { get; set; } = "";

    [ObservableProperty]
    public partial string FullGreyAfterTitle { get; set; } = "";

    [ObservableProperty]
    public partial string FullColorBeforeTitle { get; set; } = "";

    [ObservableProperty]
    public partial string FullColorAfterTitle { get; set; } = "";

    /// <summary>True once a run has results to chart.</summary>
    [ObservableProperty]
    public partial bool HasFullComparison { get; set; }

    /// <summary>A note above the charts, for example that no Pre-Cal was measured.</summary>
    [ObservableProperty]
    public partial string FullComparisonNote { get; set; } = "";

    /// <summary>Score the result charts with each patch's luminance error included.</summary>
    [ObservableProperty]
    public partial bool ResultsIncludeLuminance { get; set; } = true;

    /// <summary>Split each bar into its colour part and its luminance part (with Include luminance only).</summary>
    [ObservableProperty]
    public partial bool ResultsSeparateLuminance { get; set; }

    partial void OnResultsIncludeLuminanceChanged(bool value) => RenderFullComparison();

    partial void OnResultsSeparateLuminanceChanged(bool value) => RenderFullComparison();

    private void ClearFullComparison()
    {
        _resultsPre = [];
        _resultsPost = [];
        FullGreyBefore = FullGreyAfter = FullColorBefore = FullColorAfter = null;
        FullLuminanceBefore = FullLuminanceAfter = null;
        FullComparisonNote = "";
        HasFullComparison = false;
    }

    /// <summary>Builds the result charts from the Pre-Cal and Post-Cal snapshots of this run.</summary>
    private void BuildFullComparison() =>
        ShowFullComparison(_fullPreSnapshots, _fullPostSnapshots, _fullPreRestoredFrom is { } restored
            ? "Before: the Pre-Cal saved " + restored.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ", restored after a restart."
            : null);

    private void ShowFullComparison(IReadOnlyList<ReportSnapshot> pre, IReadOnlyList<ReportSnapshot> post, string? preNote)
    {
        _resultsPre = pre.ToList();
        _resultsPost = post.ToList();
        FullComparisonNote = pre.Count > 0 ? preNote ?? "" : "No Pre-Cal was measured for this run, so only the after ΔE is shown.";
        RenderFullComparison();
    }

    private void RenderFullComparison()
    {
        var include = ResultsIncludeLuminance;
        var separate = include && ResultsSeparateLuminance;
        var scoring = !include ? "colour only" : separate ? "luminance separated" : "with luminance";

        var greyBefore = _resultsPre.FirstOrDefault(s => !s.IsColor && s.GreyParts.Count > 0);
        var greyAfter = _resultsPost.FirstOrDefault(s => !s.IsColor && s.GreyParts.Count > 0);
        var greyTop = SharedTop(Values(greyBefore?.GreyParts, include).Concat(Values(greyAfter?.GreyParts, include)));
        FullGreyBefore = greyBefore is null ? null : Chart(greyBefore.GreyParts, include, separate, greyTop, [], "%", "excl. 0%");
        FullGreyAfter = greyAfter is null ? null : Chart(greyAfter.GreyParts, include, separate, greyTop, [], "%", "excl. 0%");
        var lumTop = new[] { greyBefore?.Luminance, greyAfter?.Luminance }.OfType<ChartData>().Select(c => c.YMax).DefaultIfEmpty(0).Max();
        FullLuminanceBefore = SharedLuminance(greyBefore?.Luminance, lumTop);
        FullLuminanceAfter = SharedLuminance(greyAfter?.Luminance, lumTop);
        FullGreyBeforeTitle = greyBefore is null ? "" : $"Before · Greyscale {greyBefore.GreyDeltaEName} ({scoring})";
        FullGreyAfterTitle = greyAfter is null ? "" : $"After · Greyscale {greyAfter.GreyDeltaEName} ({scoring})";

        var colorBefore = _resultsPre.Where(s => s.IsColor && s.ColorParts.Count > 0).ToList();
        var colorAfter = _resultsPost.Where(s => s.IsColor && s.ColorParts.Count > 0).ToList();
        var colorTop = SharedTop(colorBefore.Concat(colorAfter).SelectMany(s => Values(s.ColorParts, include)));
        FullColorBefore = ColorChart(colorBefore, include, separate, colorTop);
        FullColorAfter = ColorChart(colorAfter, include, separate, colorTop);
        FullColorBeforeTitle = colorBefore.Count == 0 ? "" : ColorTitle("Before", colorBefore, scoring);
        FullColorAfterTitle = colorAfter.Count == 0 ? "" : ColorTitle("After", colorAfter, scoring);

        HasFullComparison = FullGreyAfter is not null || FullColorAfter is not null;
    }

    /// <summary>A snapshot's luminance chart on the shared axis top, so before and after read at the same scale.</summary>
    private static ChartData? SharedLuminance(ChartData? chart, double top) =>
        chart is null ? null : chart with
        {
            YMax = top > 0 ? top : chart.YMax,
            YStep = (top > 0 ? top : chart.YMax) / 5,
            // The narrow chart labels every 20 %, not every step.
            XTicks = [0, 20, 40, 60, 80, 100],
        };

    private static string ColorTitle(string when, IReadOnlyList<ReportSnapshot> series, string scoring) =>
        $"{when} · Colour {series[0].ColorDeltaEName} · {string.Join(" + ", series.Select(SeriesName))} ({scoring})";

    private static BarChartData? ColorChart(IReadOnlyList<ReportSnapshot> series, bool include, bool separate, double top)
    {
        if (series.Count == 0) return null;
        // A boundary and name where each series starts, so ColorChecker and the sweep read apart.
        var breaks = new List<(int, string)>();
        var parts = new List<ErrorPart>();
        foreach (var s in series)
        {
            breaks.Add((parts.Count, SeriesName(s)));
            parts.AddRange(s.ColorParts);
        }
        return Chart(parts, include, separate, top, series.Count > 1 ? breaks : [], "", "");
    }

    private static IEnumerable<double> Values(IEnumerable<ErrorPart>? parts, bool include) =>
        parts?.Select(p => include ? p.WithLuminance : p.ColourOnly).OfType<double>() ?? [];

    /// <summary>One value-axis top for before and after, so equal errors draw at equal heights.</summary>
    private static double SharedTop(IEnumerable<double> values)
    {
        var max = values.DefaultIfEmpty(0).Max();
        return Math.Max(2, Math.Ceiling(max * 1.2 * 2) / 2);
    }

    private static BarChartData Chart(IReadOnlyList<ErrorPart> parts, bool include, bool separate, double top,
        IReadOnlyList<(int, string)> breaks, string labelSuffix, string summaryNote)
    {
        var bars = parts.Select(p =>
        {
            var value = include ? p.WithLuminance : p.ColourOnly;
            return new ChartBar(p.Label + labelSuffix, value, value is { } e ? ChartTheme.ErrorColor(e) : ChartTheme.Axis,
                Base: separate ? p.ColourOnly : null,
                BaseColor: separate && p.ColourOnly is { } c ? ChartTheme.ErrorColor(c) : null,
                // A split bar's hover already lists both parts.
                Detail: separate ? null : Detail(p));
        }).ToList();
        var scored = parts.Where(p => p.InSummary).Select(p => include ? p.WithLuminance : p.ColourOnly).OfType<double>().ToList();
        return new BarChartData
        {
            Bars = bars,
            Guides = BarChartData.ErrorGuides,
            MinimumTop = top,
            Breaks = breaks,
            RightAnnotation = scored.Count == 0 ? ""
                : (FormattableString.Invariant($"Avg {scored.Average():0.00}  Max {scored.Max():0.00}") + (summaryNote.Length > 0 ? "  " + summaryNote : "")),
        };
    }

    private static string Detail(ErrorPart p) =>
        string.Join("\n", new[]
        {
            p.WithLuminance is { } w ? "With luminance " + w.ToString("0.00", CultureInfo.InvariantCulture) : null,
            p.ColourOnly is { } c ? "Colour only " + c.ToString("0.00", CultureInfo.InvariantCulture) : null,
        }.Where(t => t is not null));

    /// <summary>"Pre-Cal ColorChecker" and "Post-Cal ColorChecker" are both "ColorChecker".</summary>
    private static string SeriesName(ReportSnapshot s)
    {
        var label = s.Label;
        foreach (var prefix in new[] { "Pre-Cal ", "Post-Cal " })
            if (label.StartsWith(prefix, StringComparison.Ordinal)) return label[prefix.Length..];
        return label;
    }
}
