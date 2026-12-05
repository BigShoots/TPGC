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
            model.RenderReportCharts = RenderReportCharts;
            model.PropertyChanged -= OnModelPropertyChanged;
            model.PropertyChanged += OnModelPropertyChanged;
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

    // Dense greyscale ladders widen the four charts; scrolling one scrolls the others to the same
    // horizontal offset, so a step stays lined up across luminance, balance, gamma and error.
    private bool _syncingGreyScroll;

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not CalibrationPageViewModel model) return;
        if (e.PropertyName == nameof(CalibrationPageViewModel.LiveStimulus) && model.LiveStimulus is { } live) ScrollGreyChartsTo(live);
        else if (e.PropertyName == nameof(CalibrationPageViewModel.FocusStimulus) && model.FocusStimulus is { } focus) ScrollGreyChartsTo(focus);
    }

    /// <summary>When dense charts are scrolled, brings a stimulus level back into view.</summary>
    private void ScrollGreyChartsTo(double stimulus)
    {
        var viewer = this.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(v => v.Classes.Contains("greysync") && v.IsEffectivelyVisible);
        if (viewer is null || viewer.Extent.Width <= viewer.Viewport.Width + 1) return;
        // The charts keep about 55 px of value axis on the left and 15 px on the right.
        var x = 55 + Math.Clamp(stimulus / 100, 0, 1) * (viewer.Extent.Width - 70);
        var left = viewer.Offset.X;
        if (x >= left + 70 && x <= left + viewer.Viewport.Width - 30) return;
        var max = viewer.Extent.Width - viewer.Viewport.Width;
        viewer.Offset = new Vector(Math.Clamp(x - viewer.Viewport.Width / 2, 0, max), viewer.Offset.Y);
    }

    private void OnGreySyncScroll(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingGreyScroll || sender is not ScrollViewer source || e.OffsetDelta.X == 0) return;
        _syncingGreyScroll = true;
        try
        {
            foreach (var viewer in this.GetVisualDescendants().OfType<ScrollViewer>())
            {
                if (viewer == source || !viewer.Classes.Contains("greysync")) continue;
                var max = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
                viewer.Offset = new Vector(Math.Clamp(source.Offset.X, 0, max), viewer.Offset.Y);
            }
        }
        finally
        {
            _syncingGreyScroll = false;
        }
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

    /// <summary>The report pictures of a series, drawn by the same chart controls as the page.</summary>
    private static IReadOnlyList<ReportImage> RenderReportCharts(ReportSnapshot s)
    {
        var images = new List<ReportImage>();
        void Line(string title, ChartData? data)
        {
            if (data is not null) images.Add(new ReportImage(title, ChartImage.Render(new LineChart { Data = data }, 640, 340)));
        }
        void Bars(string title, BarChartData? data, bool wide = false)
        {
            if (data is not null) images.Add(new ReportImage(title, ChartImage.Render(new BarChart { Data = data }, wide ? 1300 : 640, 340), wide));
        }
        if (!s.IsColor)
        {
            Line("Luminance", s.Luminance);
            Line("RGB balance (%)", s.Balance);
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
        await new CustomSeriesManagerWindow { DataContext = manager }.ShowDialog(owner);
    }

    private async Task<bool> ShowGreyEditorAsync(GreyProfileEditorViewModel editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var window = new GreyProfileEditorWindow { DataContext = editor };
        return await window.ShowDialog<bool>(owner);
    }
}
