using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tpgc.App.ViewModels;
using Tpgc.Calibration.Automation;

namespace Tpgc.App.Views;

public partial class AutomationPageView : UserControl
{
    private AutomationPageViewModel? _model;

    public AutomationPageView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Watch(DataContext as AutomationPageViewModel);
    }

    // The view is rebuilt each time its tab opens, so the old one lets go of the model.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(DataContext as AutomationPageViewModel);
    }

    private void Watch(AutomationPageViewModel? model)
    {
        if (_model == model) return;
        if (_model is { } old)
        {
            old.Log.CollectionChanged -= OnLogChanged;
            old.PropertyChanged -= OnModelChanged;
        }
        _model = model;
        if (model is null) return;
        model.ShowJobEditor = ShowJobEditorAsync;
        model.Confirm = ConfirmAsync;
        model.Log.CollectionChanged += OnLogChanged;
        model.PropertyChanged += OnModelChanged;
        ShowLatest();
    }

    private async Task<AutomationJob?> ShowJobEditorAsync(AutomationJobEditorViewModel editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        var window = new AutomationJobWindow { DataContext = editor };
        window.FitTo(owner);
        return await window.ShowDialog<AutomationJob?>(owner);
    }

    private async Task<bool> ConfirmAsync(string title, string message, string ok) =>
        TopLevel.GetTopLevel(this) is Window owner && await MessageWindow.ConfirmAsync(owner, title, message, ok);

    // ---- Live charts ----

    // The charts grow taller with the width of the panel, the CIE diagram close to square. The
    // activity log below them always keeps some room.
    private void OnSideSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        const double logRoom = 150, headers = 130, usualWidth = 440;
        double width = e.NewSize.Width, room = e.NewSize.Height - logRoom - headers;
        double scale = Math.Max(1, Math.Min(width / usualWidth, room / (170 + 140)));
        SideBalance.Height = Math.Round(170 * scale);
        SideGreyError.Height = Math.Round(140 * scale);
        // The diagram takes the height first; the error bars get what it leaves.
        double cie = Math.Max(240, Math.Min(0.85 * width, room - 140));
        SideCie.Height = SideCube.Height = Math.Round(cie);
        SideColorError.Height = Math.Round(Math.Clamp(room - cie, 140, 220));
    }

    // ---- Activity log ----

    private bool _scrolling;

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e) => ShowLatest();

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AutomationPageViewModel.FollowLog)) ShowLatest();
    }

    private void ShowLatest()
    {
        if (_model?.FollowLog != true || _scrolling) return;
        _scrolling = true;
        Dispatcher.UIThread.Post(() =>
        {
            LogScroll.ScrollToEnd();
            _scrolling = false;
        }, DispatcherPriority.Background);
    }

    // Scrolling up holds the log where it is; returning to its end follows again.
    private void OnLogScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (_model is null || _scrolling || e.OffsetDelta.Y == 0) return;
        _model.FollowLog = LogScroll.Offset.Y + LogScroll.Viewport.Height >= LogScroll.Extent.Height - 4;
    }

    // ---- Dragging a job to another place ----

    private AutomationJobRow? _dragged;
    private int _dropAt = -1;

    private void OnDragStart(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: AutomationJobRow { Locked: false } row } handle || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        (_dragged, _dropAt) = (row, row.Number - 1);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (_dragged is null) return;
        double y = e.GetPosition(JobList).Y;
        _dropAt = -1;
        foreach (var (container, index) in JobList.GetRealizedContainers().Select(c => (c, JobList.IndexFromContainer(c))))
        {
            bool over = y >= container.Bounds.Top && y < container.Bounds.Bottom;
            if (over) _dropAt = index;
            if (container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("row")) is { } card) card.Classes.Set("drop", over && index != _dragged.Number - 1);
        }
    }

    private void OnDragEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is { } row && _dropAt >= 0) _model?.MoveJob(row.Number - 1, _dropAt);
        _dragged = null;
        e.Pointer.Capture(null);
    }

    private void OnDragLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _dragged = null;
        foreach (var card in JobList.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("drop")).ToList()) card.Classes.Remove("drop");
    }
}
