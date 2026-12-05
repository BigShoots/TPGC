using CommunityToolkit.Mvvm.ComponentModel;

namespace Tpgc.App.ViewModels;

// Which table sits under the charts: the analysed results of the series on screen (greyscale or
// colour) or the plain log of every reading.
public partial class CalibrationPageViewModel
{
    /// <summary>0 shows the results, 1 the readings log.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGreyTable), nameof(ShowColorTable), nameof(ShowReadingsTable))]
    public partial int TableTab { get; set; }

    public bool ShowGreyTable => TableTab == 0 && IsGreyscaleTab;

    public bool ShowColorTable => TableTab == 0 && IsColorTab;

    public bool ShowReadingsTable => TableTab == 1;
}
