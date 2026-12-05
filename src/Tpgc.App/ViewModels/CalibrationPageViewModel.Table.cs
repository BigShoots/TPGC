using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;

namespace Tpgc.App.ViewModels;

// Which table sits under the charts: the analysed results of the series on screen (greyscale or
// colour) or the plain log of every reading.
public partial class CalibrationPageViewModel
{
    /// <summary>0 shows the results, 1 the readings log.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGreyTable), nameof(ShowColorTable), nameof(ShowReadingsTable), nameof(ShowAveragesTable))]
    public partial int TableTab { get; set; }

    public bool ShowGreyTable => TableTab == 0 && IsGreyscaleTab;

    public bool ShowColorTable => TableTab == 0 && IsColorTab;

    public bool ShowReadingsTable => TableTab == 1;

    /// <summary>Series averages of the colour series: per colour for saturation sweeps, then overall.</summary>
    public bool ShowAveragesTable => TableTab == 2 && IsColorTab;

    public ObservableCollection<ColorAverageDisplay> ColorAverageRows { get; } = [];

    private static IBrush ErrorBrush(double? deltaE) =>
        deltaE is { } e ? new SolidColorBrush(ChartTheme.ErrorColor(e)) : ChartTheme.LabelBrush;
}

/// <summary>One row of the series averages table as shown.</summary>
public sealed record ColorAverageDisplay(string Group, string Count, string AverageDx, string AverageDy, string AverageLuminance,
    string AverageDeltaE, IBrush AverageBrush, string MaxDeltaE, IBrush MaxBrush, IBrush Swatch, FontWeight Weight);
