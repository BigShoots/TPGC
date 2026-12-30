using System;
using System.Collections.Generic;
using System.Linq;
using Tpgc.App.Controls;
using Tpgc.Calibration.Reports;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class CalibrationPageView : UserControl
{
    public CalibrationPageView()
    {
        InitializeComponent();
        LayoutGreyPanes(stack: false);
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is CalibrationPageViewModel model)
        {
            model.PickSaveFile = PickSaveFileAsync;
            model.PickOpenFile = PickOpenFileAsync;
            model.ShowGreyEditor = ShowGreyEditorAsync;
            model.ShowCustomSeriesManager = ShowCustomSeriesManagerAsync;
            model.ShowReportDialog = ShowReportDialogAsync;
            model.ShowPastReports = ShowPastReportsAsync;
            model.RenderReportCharts = RenderReportCharts;
            model.PropertyChanged -= OnModelPropertyChanged;
            model.PropertyChanged += OnModelPropertyChanged;
            UpdateWorkspaceLayout();
            SyncPatchViewport();
        }
    }

    private async Task<string?> PickSaveFileAsync(string suggestedName, string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension.TrimStart('.').ToUpperInvariant() + " file") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    private async void OnChartPoint(object? sender, double stimulus)
    {
        if (DataContext is CalibrationPageViewModel model) await model.SelectChartStimulusAsync(stimulus);
    }

    private enum WorkspaceLayout { FullWidth, Greyscale, ColorBeside, ColorStacked, ColorFullWidth }

    private WorkspaceLayout _workspaceLayout;
    private bool _horizontalColorDetails;
    private GridLength _colorReadingHeight = GridLength.Auto;
    private GridLength _greyReadingHeight = GridLength.Auto;

    private void OnMeasurementWorkspaceSizeChanged(object? sender, SizeChangedEventArgs e) =>
        UpdateWorkspaceLayout();

    private void OnResultDetailsSizeChanged(object? sender, SizeChangedEventArgs e) =>
        LimitResultReadingHeight(e.NewSize.Height);

    private void OnResultReadingResizeCompleted(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var height = ResultDetails.RowDefinitions[0].Height;
        if (height.IsAuto) return;
        var resultsHeight = ResultDetails.RowDefinitions[2].Height;
        double ratio = height.IsStar && resultsHeight.IsStar
            ? height.Value / Math.Max(0.001, resultsHeight.Value)
            : height.Value / Math.Max(1, ResultDetails.Bounds.Height - ResultDetails.RowDefinitions[1].Height.Value - height.Value);
        var readingHeight = new GridLength(ratio, GridUnitType.Star);
        if (_workspaceLayout == WorkspaceLayout.Greyscale) _greyReadingHeight = readingHeight;
        else _colorReadingHeight = readingHeight;
        ResultDetails.RowDefinitions[0].Height = readingHeight;
        ResultDetails.RowDefinitions[2].Height = GridLength.Star;
        LimitResultReadingHeight(ResultDetails.Bounds.Height);
    }

    private void LimitResultReadingHeight(double availableHeight)
    {
        // Let the table take the unused height while keeping both panes usable in short windows.
        ResultReading.MaxHeight = Grid.GetColumn(ResultReading) == 0 && ResultDetails.RowDefinitions[0].Height.IsAuto && availableHeight > 0
            ? availableHeight * 0.62 : double.PositiveInfinity;
    }

    private void UpdateWorkspaceLayout()
    {
        if (DataContext is not CalibrationPageViewModel model) return;
        bool wide = MeasurementWorkspace.Bounds.Width >= 760;
        var layout = model.IsGreyscaleTab ? WorkspaceLayout.Greyscale
            : !model.IsColorTab ? WorkspaceLayout.FullWidth
            : !model.ShowDeltaEBars ? WorkspaceLayout.ColorFullWidth
            : wide ? WorkspaceLayout.ColorBeside : WorkspaceLayout.ColorStacked;

        bool grey = layout == WorkspaceLayout.Greyscale;
        bool beside = layout == WorkspaceLayout.ColorBeside;
        bool stacked = layout == WorkspaceLayout.ColorStacked;
        bool horizontalDetails = layout == WorkspaceLayout.ColorFullWidth && wide;
        bool live = model.ShowResultReading;
        ResultDetails.IsVisible = grey || model.IsColorTab;

        Grid.SetColumnSpan(ColorCharts, beside ? 1 : 2);
        ColorCharts.Margin = beside ? new Thickness(0, 0, 3, 0) : default;
        Grid.SetColumnSpan(ColorCieCard, model.ShowCube ? 1 : 2);
        ColorColumnSplitter.IsVisible = beside;
        ColorStackSplitter.IsVisible = stacked;
        ColorCubeSplitter.IsVisible = model.ShowCube && model.ShowCieChart;
        ResultReadingSplitter.IsVisible = live && !horizontalDetails;
        ResultDetailsColumnSplitter.IsVisible = live && horizontalDetails;
        Grid.SetColumn(ResultReading, horizontalDetails ? 1 : 0);
        ResultReading.Margin = horizontalDetails ? new Thickness(6, 0, 0, 0) : default;
        ResultDetails.RowDefinitions[1].Height = new GridLength(live && !horizontalDetails ? 6 : 0);
        if (_workspaceLayout != layout || _horizontalColorDetails != horizontalDetails)
        {
            ResultDetails.ColumnDefinitions[1].Width = horizontalDetails && live ? GridLength.Star : new GridLength(0);
            ResultDetails.RowDefinitions[2].Height = horizontalDetails ? new GridLength(0) : GridLength.Star;
            MeasurementWorkspace.RowDefinitions[3].Height = grey ? new GridLength(0)
                : new GridLength(!beside && live && !horizontalDetails ? 2 : 1, GridUnitType.Star);
            _horizontalColorDetails = horizontalDetails;
        }
        ResultDetails.RowDefinitions[0].Height = horizontalDetails ? GridLength.Star
            : !live ? GridLength.Auto : grey ? _greyReadingHeight : _colorReadingHeight;
        if (horizontalDetails && live && ResultDetails.ColumnDefinitions[1].Width.Value == 0)
            ResultDetails.ColumnDefinitions[1].Width = GridLength.Star;
        else if (horizontalDetails && !live)
            ResultDetails.ColumnDefinitions[1].Width = new GridLength(0);
        LimitResultReadingHeight(ResultDetails.Bounds.Height);

        if (_workspaceLayout != layout)
        {
            _workspaceLayout = layout;
            (ResultDetails.Parent as Panel)?.Children.Remove(ResultDetails);
            if (grey) PlaceGreyResults();
            else
            {
                MeasurementWorkspace.Children.Add(ResultDetails);
                PlaceGreyCard(ResultDetails, beside ? 1 : 3, 1, beside ? 1 : 0, beside ? 1 : 2,
                    beside ? new Thickness(3, 0, 0, 0) : default);
            }
            Grid.SetRow(ColorErrorsCard, stacked ? 4 : 3);
            ColorErrorsCard.Margin = stacked ? new Thickness(0, 6, 0, 0) : default;
            MeasurementWorkspace.RowDefinitions[1].Height = new GridLength(layout == WorkspaceLayout.FullWidth ? 3 : 2, GridUnitType.Star);
            MeasurementWorkspace.RowDefinitions[2].Height = new GridLength(grey ? 0 : 6);
            MeasurementWorkspace.RowDefinitions[4].Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }

        Grid.SetRow(ResultsCard, horizontalDetails ? 0 : 2);
    }

    private bool _stackGreyCharts;

    private void OnGreyChartAreaSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        bool stack = e.NewSize.Width < 550;
        // Give the grid a finite height so its rows divide the viewport even when the table can scroll.
        GreyCharts.Height = Math.Max(e.NewSize.Height, stack ? 964 : 480);
        if (_stackGreyCharts == stack) return;
        _stackGreyCharts = stack;

        LayoutGreyPanes(stack);
    }

    private Grid _greyResultsColumn = null!;

    private void LayoutGreyPanes(bool stack)
    {
        Control[] charts = [GreyLuminanceCard, GreyBalanceCard, GreyErrorCard, GreyGammaCard];
        foreach (var chart in charts) (chart.Parent as Panel)?.Children.Remove(chart);
        if (ResultDetails.Parent == _greyResultsColumn) _greyResultsColumn?.Children.Remove(ResultDetails);
        GreyCharts.Children.Clear();

        _greyResultsColumn = new Grid { RowDefinitions = new RowDefinitions(stack ? "*,6,*,6,*,6,*,6,*" : "*,6,*") };
        GreyCharts.Children.Add(_greyResultsColumn);
        AddGreyPane(_greyResultsColumn, GreyLuminanceCard, 0);
        if (stack)
        {
            Grid.SetColumnSpan(_greyResultsColumn, 3);
            for (int i = 1; i < charts.Length; i++) AddGreyPane(_greyResultsColumn, charts[i], i);
        }
        else
        {
            var adjustments = new Grid { RowDefinitions = new RowDefinitions("*,6,*,6,*") };
            Grid.SetColumn(adjustments, 2);
            GreyCharts.Children.Add(adjustments);
            for (int i = 1; i < charts.Length; i++) AddGreyPane(adjustments, charts[i], i - 1);
            var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
            Avalonia.Automation.AutomationProperties.SetName(splitter, "Resize greyscale chart columns");
            Grid.SetColumn(splitter, 1);
            GreyCharts.Children.Add(splitter);
        }
        if (_workspaceLayout == WorkspaceLayout.Greyscale) PlaceGreyResults();
    }

    private void PlaceGreyResults() =>
        AddGreyPane(_greyResultsColumn, ResultDetails, _stackGreyCharts ? 4 : 1);

    private static void AddGreyPane(Grid column, Control pane, int index)
    {
        PlaceGreyCard(pane, index * 2, 1, 0, 1, default);
        column.Children.Add(pane);
        var precedingRow = index * 2 - 1;
        if (index == 0 || column.Children.OfType<GridSplitter>().Any(s => Grid.GetRow(s) == precedingRow)) return;
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Avalonia.Automation.AutomationProperties.SetName(splitter, "Resize greyscale panes");
        Grid.SetRow(splitter, precedingRow);
        column.Children.Add(splitter);
    }

    private static void PlaceGreyCard(Control card, int row, int rowSpan, int column, int columnSpan, Thickness margin)
    {
        Grid.SetRow(card, row);
        Grid.SetRowSpan(card, rowSpan);
        Grid.SetColumn(card, column);
        Grid.SetColumnSpan(card, columnSpan);
        card.Margin = margin;
    }

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not CalibrationPageViewModel model) return;
        if (e.PropertyName is nameof(CalibrationPageViewModel.LiveStimulus) or nameof(CalibrationPageViewModel.LiveBar))
            RevealLivePatch(model);
        if (e.PropertyName is nameof(CalibrationPageViewModel.IsGreyscaleTab) or nameof(CalibrationPageViewModel.IsColorTab)
            or nameof(CalibrationPageViewModel.ShowDeltaEBars) or nameof(CalibrationPageViewModel.ShowCube)
            or nameof(CalibrationPageViewModel.ShowResultReading)) UpdateWorkspaceLayout();
        if (e.PropertyName is nameof(CalibrationPageViewModel.HasThumbs) or nameof(CalibrationPageViewModel.IsGreyscaleTab)
            or nameof(CalibrationPageViewModel.IsColorTab)) SyncPatchViewport();
        if (e.PropertyName is nameof(CalibrationPageViewModel.LuminanceChart) or nameof(CalibrationPageViewModel.EotfChart)
            or nameof(CalibrationPageViewModel.BalanceChart) or nameof(CalibrationPageViewModel.GammaChart)
            or nameof(CalibrationPageViewModel.ErrorChart) or nameof(CalibrationPageViewModel.CieData)
            or nameof(CalibrationPageViewModel.CubeData) or nameof(CalibrationPageViewModel.DeltaEBars))
            QueuePatchChartRefresh();
    }

    private async void OnChartLabel(object? sender, string label)
    {
        if (DataContext is CalibrationPageViewModel model) await model.SelectChartLabelAsync(label);
    }

    // Thumb strip: a press then release is a click; a press then drag selects the run of
    // patches between the press and the pointer (Ctrl adds to the selection already made).
    private PatchThumb? _dragAnchor;
    private Avalonia.Point _dragStart;
    private bool _dragging;
    private Avalonia.Input.KeyModifiers _dragMods;
    private List<PatchThumb> _dragBase = [];

    private void OnThumbPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: PatchThumb thumb } control || DataContext is not CalibrationPageViewModel) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        _dragAnchor = thumb;
        _dragStart = e.GetPosition(ThumbStrip);
        _dragging = false;
        _dragMods = e.KeyModifiers;
        e.Pointer.Capture(control);
    }

    private void OnThumbMoved(object? sender, Avalonia.Input.PointerEventArgs e)
    {
        if (_dragAnchor is null || DataContext is not CalibrationPageViewModel model) return;
        var at = e.GetPosition(ThumbStrip);
        if (!_dragging)
        {
            if (Math.Abs(at.X - _dragStart.X) < 6 && Math.Abs(at.Y - _dragStart.Y) < 6) return;
            _dragging = true;
            _dragBase = HasToggle(_dragMods) ? model.Thumbs.Where(t => t.IsSelected).ToList() : [];
        }
        // Scroll the strip when the pointer is held past either edge.
        var view = e.GetPosition(ThumbScroll);
        if (view.X < 16) ThumbScroll.Offset = ThumbScroll.Offset.WithX(Math.Max(0, ThumbScroll.Offset.X - 24));
        else if (view.X > ThumbScroll.Bounds.Width - 16) ThumbScroll.Offset = ThumbScroll.Offset.WithX(ThumbScroll.Offset.X + 24);
        if (ThumbAt(e.GetPosition(ThumbStrip).X) is { } current) model.DragSelectThumbs(_dragAnchor, current, _dragBase);
    }

    private async void OnThumbReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        var anchor = _dragAnchor;
        _dragAnchor = null;
        e.Pointer.Capture(null);
        if (anchor is null || DataContext is not CalibrationPageViewModel model) return;
        if (_dragging)
        {
            _dragging = false;
            model.EndThumbDrag();
            return;
        }
        await model.ClickThumbAsync(anchor, HasToggle(_dragMods), _dragMods.HasFlag(Avalonia.Input.KeyModifiers.Shift));
    }

    private static bool HasToggle(Avalonia.Input.KeyModifiers mods) =>
        mods.HasFlag(Avalonia.Input.KeyModifiers.Control) || mods.HasFlag(Avalonia.Input.KeyModifiers.Meta);

    /// <summary>The tile under (or nearest to) a horizontal position on the strip.</summary>
    private PatchThumb? ThumbAt(double x)
    {
        PatchThumb? best = null;
        var bestDistance = double.MaxValue;
        foreach (var container in ThumbStrip.GetRealizedContainers())
        {
            if (container.DataContext is not PatchThumb thumb || container.TranslatePoint(default, ThumbStrip) is not { } origin) continue;
            var left = origin.X;
            var right = left + container.Bounds.Width;
            if (x >= left && x <= right) return thumb;
            var distance = Math.Min(Math.Abs(x - left), Math.Abs(x - right));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = thumb;
            }
        }
        return best;
    }

    private async Task<string?> PickOpenFileAsync(string title, string[] patterns)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns }],
        });
        return files.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null);
    }

    private async Task<bool> ShowReportDialogAsync(ReportDialogViewModel dialog)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        return await new ReportDialogWindow { DataContext = dialog }.ShowDialog<bool>(owner);
    }

    private async Task ShowPastReportsAsync(PastReportsViewModel reports)
    {
        if (TopLevel.GetTopLevel(this) is Window owner) await new PastReportsWindow { DataContext = reports }.ShowDialog(owner);
    }

    /// <summary>The report pictures of a series, drawn by the same chart controls, in the same style, as the page.</summary>
    private static IReadOnlyList<ReportImage> RenderReportCharts(ReportSnapshot s)
    {
        var images = new List<ReportImage>();
        void Line(string title, ChartData? data)
        {
            if (data is not null) images.Add(new ReportImage(title, ChartImage.Render(new LineChart { Data = data, ShowUnselectedMeasurements = false }, 640, 340)));
        }
        void Bars(string title, BarChartData? data, bool wide = false)
        {
            if (data is not null) images.Add(new ReportImage(title, ChartImage.Render(new BarChart { Data = data }, wide ? 1300 : 640, 340), wide));
        }
        if (!s.IsColor)
        {
            Line("Luminance", s.Luminance);
            Line(s.BalanceTitle, s.Balance);
            if (s.TwoPointLow is { } low) images.Add(new ReportImage(s.TwoPointLowTitle, ChartImage.Render(new BalanceBars { Bars = low }, 640, 220)));
            if (s.TwoPointHigh is { } high) images.Add(new ReportImage(s.TwoPointHighTitle, ChartImage.Render(new BalanceBars { Bars = high }, 640, 220)));
            Line(s.GammaTitle, s.Gamma);
            Line("EOTF", s.Eotf);
            Bars(s.GreyErrorTitle, s.GreyError, wide: s.Eotf is null);
        }
        else
        {
            if (s.Cie is not null) images.Add(new ReportImage("Chromaticity (CIE 1931)", ChartImage.Render(new CieChart { Data = s.Cie }, 640, 560)));
            Bars(s.ColorErrorTitle, s.ColorError, wide: s.Readings > 12);
        }
        return images;
    }

    private async Task ShowCustomSeriesManagerAsync(CustomSeriesManagerViewModel manager)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var window = new CustomSeriesManagerWindow { DataContext = manager };
        window.FitTo(owner);
        await window.ShowDialog(owner);
    }

    private async Task<bool> ShowGreyEditorAsync(GreyProfileEditorViewModel editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var window = new GreyProfileEditorWindow { DataContext = editor };
        window.FitTo(owner);
        return await window.ShowDialog<bool>(owner);
    }
}
