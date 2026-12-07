using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;

namespace Tpgc.App.ViewModels;

// Results combine scored patches with any reference or standalone reads from the same series.
public partial class CalibrationPageViewModel
{
    /// <summary>0 shows colour results and 1 shows their averages.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowColorTable), nameof(ShowAveragesTable))]
    public partial int TableTab { get; set; }

    public bool ShowGreyTable => IsGreyscaleTab;

    public bool ShowColorTable => TableTab == 0 && IsColorTab;

    /// <summary>Series averages of the colour series: per colour for saturation sweeps, then overall.</summary>
    public bool ShowAveragesTable => TableTab == 1 && IsColorTab;

    private readonly ObservableCollection<ReadingRow> _greyReadingRows = [];
    private readonly ObservableCollection<ReadingRow> _colorReadingRows = [];

    public IReadOnlyList<GreyResultRow> GreyResults
    {
        get
        {
            var scoredSteps = GreyRows.Select(r => r.Step).ToHashSet(StringComparer.Ordinal);
            return _greyReadingRows
                .Where(r => r.SeriesOrder is not { } level || !scoredSteps.Contains(level.ToString("0.#", CultureInfo.InvariantCulture)))
                .Select(r => new GreyResultRow(r.Name, r.Luminance, "", r.X, r.Y, r.Cct, "", "", "", "", "",
                    Brushes.Transparent, r.Xyz))
                .Concat(GreyRows).ToArray();
        }
    }

    public IReadOnlyList<ColorResultRow> ColorResults
    {
        get
        {
            var scoredPatches = ColorRows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            return _colorReadingRows
                .Where(r => r.SeriesOrder is null || !scoredPatches.Contains(r.Name))
                .Select(r => new ColorResultRow(r.Name, Brushes.Transparent, null, r.Luminance, r.X, r.Y,
                    "", "", "", "", "", Brushes.Transparent, Cct: r.Cct, Xyz: r.Xyz))
                .Concat(ColorRows).ToArray();
        }
    }

    public bool NoGreyResults => GreyResults.Count == 0;

    public bool NoColorResults => ColorResults.Count == 0;

    public bool NoColorAverages => ColorAverageRows.Count == 0;

    private bool _resultRefreshQueued;

    private void WatchResultRows()
    {
        _greyReadingRows.CollectionChanged += (_, _) => QueueResultRefresh();
        _colorReadingRows.CollectionChanged += (_, _) => QueueResultRefresh();
        GreyRows.CollectionChanged += (_, _) => QueueResultRefresh();
        ColorRows.CollectionChanged += (_, _) => QueueResultRefresh();
        ColorAverageRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(NoColorAverages));
    }

    private void QueueResultRefresh()
    {
        if (_resultRefreshQueued) return;
        _resultRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _resultRefreshQueued = false;
            OnPropertyChanged(nameof(GreyResults));
            OnPropertyChanged(nameof(ColorResults));
            OnPropertyChanged(nameof(NoGreyResults));
            OnPropertyChanged(nameof(NoColorResults));
        });
    }

    public ObservableCollection<ReadingRow> Readings => ReadingRows(IsColorTab);

    private ObservableCollection<ReadingRow> ReadingRows(bool color) => color ? _colorReadingRows : _greyReadingRows;

    private void ClearReadingRows()
    {
        _greyReadingRows.Clear();
        _colorReadingRows.Clear();
    }

    private static void StoreSeriesReading(ObservableCollection<ReadingRow> rows, ReadingRow row, double key)
    {
        row = row with { SeriesOrder = key };
        // Manual readings have no key and stay at the front of their tab's log.
        for (var index = 0; index < rows.Count; index++)
        {
            if (rows[index].SeriesOrder is not { } order) continue;
            if (Math.Abs(order - key) < 1e-9)
            {
                rows[index] = row;
                return;
            }
            if (order <= key) continue;
            rows.Insert(index, row);
            return;
        }
        rows.Add(row);
    }

    public ObservableCollection<ColorAverageDisplay> ColorAverageRows { get; } = [];

    private static IBrush ErrorBrush(double? deltaE) =>
        deltaE is { } e ? new SolidColorBrush(ChartTheme.ErrorColor(e)) : ChartTheme.LabelBrush;
}

/// <summary>One row of the series averages table as shown.</summary>
public sealed record ColorAverageDisplay(string Group, string Count, string AverageDx, string AverageDy, string AverageLuminance,
    string AverageDeltaE, IBrush AverageBrush, string MaxDeltaE, IBrush MaxBrush, IBrush Swatch, FontWeight Weight);
