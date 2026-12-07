using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;
using Tpgc.Calibration.Reports;

namespace Tpgc.App.ViewModels;

// The before and after ΔE charts beside the Auto Cal card: once a Full Auto Cal has its Post-Cal
// measurements, the greyscale steps and the colour patches the report measures, Pre-Cal against
// Post-Cal, scored as the report scored them. They stay until the next Full Auto Cal or session.
public partial class CalibrationPageViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFullComparison))]
    public partial BarChartData? FullGreyComparison { get; set; }

    [ObservableProperty]
    public partial BarChartData? FullColorComparison { get; set; }

    public bool HasFullComparison => FullGreyComparison is not null || FullColorComparison is not null;

    [ObservableProperty]
    public partial string FullGreyComparisonTitle { get; set; } = "";

    [ObservableProperty]
    public partial string FullColorComparisonTitle { get; set; } = "";

    /// <summary>Average and highest ΔE, before → after.</summary>
    [ObservableProperty]
    public partial string FullGreyComparisonSummary { get; set; } = "";

    [ObservableProperty]
    public partial string FullColorComparisonSummary { get; set; } = "";

    /// <summary>What the charts were scored with (the report's ΔE label), and when they were measured.</summary>
    [ObservableProperty]
    public partial string FullGreyComparisonDetail { get; set; } = "";

    [ObservableProperty]
    public partial string FullColorComparisonDetail { get; set; } = "";

    /// <summary>A note above the charts, for example that no Pre-Cal was measured.</summary>
    [ObservableProperty]
    public partial string FullComparisonNote { get; set; } = "";

    private void ClearFullComparison()
    {
        FullGreyComparison = null;
        FullColorComparison = null;
        FullComparisonNote = "";
    }

    /// <summary>Builds the before and after charts from the Pre-Cal and Post-Cal snapshots of this run.</summary>
    private void BuildFullComparison() =>
        ShowFullComparison(_fullPreSnapshots, _fullPostSnapshots, _fullPreRestoredFrom is { } restored
            ? "Before: the Pre-Cal saved " + restored.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + ", restored after a restart."
            : null);

    private void ShowFullComparison(IReadOnlyList<ReportSnapshot> pre, IReadOnlyList<ReportSnapshot> post, string? preNote)
    {
        var hasBefore = pre.Count > 0;
        FullComparisonNote = hasBefore ? preNote ?? "" : "No Pre-Cal was measured for this run, so only the after ΔE is shown.";

        var greyAfter = post.FirstOrDefault(s => !s.IsColor);
        var greyBefore = pre.FirstOrDefault(s => !s.IsColor);
        if (greyAfter?.GreyError is { } greyBars)
        {
            var pairs = BeforeAfterComparison.Pair(GreyItems(greyBefore), GreyItems(greyAfter)!);
            FullGreyComparison = PairedChart(pairs, hasBefore, []);
            FullGreyComparisonTitle = "Greyscale " + greyAfter.GreyDeltaEName;
            FullGreyComparisonSummary = BeforeAfterComparison.Summarize(pairs).Text(hasBefore) + "   excl. 0%";
            FullGreyComparisonDetail = Scored(greyBefore?.GreyErrorTitle, greyAfter.GreyErrorTitle);
        }
        else
        {
            FullGreyComparison = null;
        }

        var colorAfter = post.Where(s => s.IsColor && s.ColorError is not null).ToList();
        var colorBefore = pre.Where(s => s.IsColor).ToList();
        if (colorAfter.Count > 0)
        {
            var pairs = BeforeAfterComparison.Pair(colorBefore.SelectMany(ColorItems), colorAfter.SelectMany(ColorItems));
            // A boundary and name where each series starts, so ColorChecker and the sweep read apart.
            var breaks = pairs.Select((p, i) => (p, i)).Where(x => x.i == 0 || pairs[x.i - 1].Series != x.p.Series)
                .Select(x => (x.i, x.p.Series)).ToList();
            FullColorComparison = PairedChart(pairs, hasBefore, breaks);
            var name = colorAfter[0].ColorDeltaEName;
            FullColorComparisonTitle = "Colour " + name + " · " + string.Join(" + ", colorAfter.Select(SeriesName));
            var perSeries = colorAfter.Select(SeriesName).Distinct()
                .Select(series => series + ": " + BeforeAfterComparison.Summarize(pairs.Where(p => p.Series == series)).Text(hasBefore));
            FullColorComparisonSummary = BeforeAfterComparison.Summarize(pairs).Text(hasBefore) + "      " + string.Join("      ", perSeries);
            FullColorComparisonDetail = Scored(colorBefore.FirstOrDefault()?.ColorErrorTitle, colorAfter[0].ColorErrorTitle);
        }
        else
        {
            FullColorComparison = null;
        }
        OnPropertyChanged(nameof(HasFullComparison));

        static string Scored(string? before, string after) =>
            before is null || before == after ? after : $"Before: {before}   After: {after}";
    }

    /// <summary>"Pre-Cal ColorChecker" and "Post-Cal ColorChecker" pair as "ColorChecker".</summary>
    private static string SeriesName(ReportSnapshot s)
    {
        var label = s.Label;
        foreach (var prefix in new[] { "Pre-Cal ", "Post-Cal " })
            if (label.StartsWith(prefix, System.StringComparison.Ordinal)) return label[prefix.Length..];
        return label;
    }

    private static IEnumerable<ComparisonItem>? GreyItems(ReportSnapshot? s) =>
        s?.GreyError?.Bars.Select(b => new ComparisonItem("Greyscale", b.Label, b.Value, !BeforeAfterComparison.IsBlackStep(b.Label)));

    /// <summary>The colour bars of a snapshot; black references (bars with no table row) stay out of the summary, as in the report.</summary>
    private static IEnumerable<ComparisonItem> ColorItems(ReportSnapshot s)
    {
        if (s.ColorError is not { } chart) return [];
        var scored = s.ColorRows.Select(r => r.Name).ToHashSet(System.StringComparer.Ordinal);
        var series = SeriesName(s);
        return chart.Bars.Select(b => new ComparisonItem(series, b.Label, b.Value, scored.Contains(b.Label),
            b.Target is { } t ? $"#{t.R:X2}{t.G:X2}{t.B:X2}" : null));
    }

    private static BarChartData PairedChart(IReadOnlyList<ComparisonPair> pairs, bool hasBefore, IReadOnlyList<(int, string)> breaks) => new()
    {
        Paired = true,
        Before = hasBefore ? pairs.Select(p => p.Before).ToList() : null,
        Bars = pairs.Select(p => new ChartBar(p.Label, p.After, ChartTheme.Accent,
            Target: p.Swatch is { } hex && Color.TryParse(hex, out var c) ? c : null)).ToList(),
        Guides = BarChartData.ErrorGuides,
        Breaks = breaks,
        BeforeLabel = "Before",
        AfterLabel = "After",
    };
}
