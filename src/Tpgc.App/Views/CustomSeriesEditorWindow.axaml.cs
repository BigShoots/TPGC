using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class CustomSeriesEditorWindow : Window
{
    private CustomPatchRow? _dragging;
    private bool _closeConfirmed;

    public CustomSeriesEditorWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        // Moving a row recreates its container, so the drag is followed at window level rather
        // than through pointer capture on the handle.
        AddHandler(PointerMovedEvent, OnDragMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => _dragging = null, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not CustomSeriesEditorViewModel model) return;
        // Wide enough for every column of the series without a scroll bar.
        Width = model.IsColor ? (model.IsHdr ? 1010 : 900) : 760;
        model.PickSaveFile = (name, extension) => DialogFiles.SaveAsync(this, name, extension);
        model.CloseRequested += result =>
        {
            _closeConfirmed = true;
            Close(result);
        };
    }

    // Closing with the title bar asks first when there are unsaved changes, like Cancel does.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closeConfirmed && DataContext is CustomSeriesEditorViewModel { IsDirty: true } model)
        {
            e.Cancel = true;
            model.CancelCommand.Execute(null);
        }
        base.OnClosing(e);
    }

    private void OnHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: CustomPatchRow row } handle) return;
        if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        _dragging = row;
        e.Handled = true;
    }

    // While dragging, the row moves to the position of the row under the pointer.
    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragging is null || DataContext is not CustomSeriesEditorViewModel model) return;
        var list = this.FindControl<ItemsControl>("PatchList")!;
        var y = e.GetPosition(list).Y;
        var from = model.Rows.IndexOf(_dragging);
        for (var i = 0; i < model.Rows.Count; i++)
        {
            if (list.ContainerFromIndex(i) is not Control container) continue;
            var top = container.TranslatePoint(new Point(0, 0), list)?.Y ?? 0;
            if (y >= top && y < top + container.Bounds.Height)
            {
                if (i != from) model.Move(from, i);
                break;
            }
        }
        ScrollNearEdge(e);
    }

    private void ScrollNearEdge(PointerEventArgs e)
    {
        var scroll = this.FindControl<ScrollViewer>("PatchScroll")!;
        var y = e.GetPosition(scroll).Y;
        if (y < 24) scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y - 18));
        else if (y > scroll.Bounds.Height - 24) scroll.Offset = scroll.Offset.WithY(scroll.Offset.Y + 18);
    }
}
