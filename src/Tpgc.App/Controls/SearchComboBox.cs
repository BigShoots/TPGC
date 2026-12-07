using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Tpgc.App.Controls;

/// <summary>
/// A ComboBox for long lists: the drop-down has a filter box (every typed word must appear in the
/// item text, any case), keeps one fixed width while scrolling, and typing on the closed box opens
/// it with the typed text as the filter.
/// </summary>
public class SearchComboBox : ComboBox
{
    /// <summary>The narrowest the drop-down gets, so long names are readable under a narrow box.</summary>
    public static readonly StyledProperty<double> DropDownMinWidthProperty =
        AvaloniaProperty.Register<SearchComboBox, double>(nameof(DropDownMinWidth), 380);

    /// <summary>Hint text of the filter box.</summary>
    public static readonly StyledProperty<string> FilterWatermarkProperty =
        AvaloniaProperty.Register<SearchComboBox, string>(nameof(FilterWatermark), "Type to filter");

    private readonly TextBox _filter;
    private readonly TextBlock _noMatch;
    private Border? _popupBorder;

    public SearchComboBox()
    {
        // Every item gets a container, so the filter can hide any of them and the width never
        // depends on which rows happen to be realized.
        ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel());
        ItemTemplate = new FuncDataTemplate<object?>((item, _) => new TextBlock
        {
            Text = item?.ToString() ?? "",
            TextWrapping = TextWrapping.Wrap,
        });
        SelectionBoxItemTemplate = new FuncDataTemplate<object?>((item, _) => new TextBlock
        {
            Text = item?.ToString() ?? "",
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        _filter = new TextBox { Margin = new Thickness(4, 4, 4, 2) };
        _filter.Bind(TextBox.WatermarkProperty, this.GetObservable(FilterWatermarkProperty));
        _filter.TextChanged += (_, _) => ApplyFilter();
        _filter.AddHandler(KeyDownEvent, FilterKeyDown, RoutingStrategies.Bubble, handledEventsToo: false);
        _noMatch = new TextBlock
        {
            Text = "No matches",
            Margin = new Thickness(12, 6),
            Opacity = 0.7,
            IsVisible = false,
        };
        DropDownOpened += (_, _) => OnOpened();
        DropDownClosed += (_, _) => _filter.Text = "";
    }

    public double DropDownMinWidth
    {
        get => GetValue(DropDownMinWidthProperty);
        set => SetValue(DropDownMinWidthProperty, value);
    }

    public string FilterWatermark
    {
        get => GetValue(FilterWatermarkProperty);
        set => SetValue(FilterWatermarkProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        DetachFilter();
        _popupBorder = null;
        if (e.NameScope.Find<Popup>("PART_Popup") is not { Child: Border border } popup || border.Child is not Control list) return;
        // The drop-down can be wider than the box; keep it under the box rather than centred over the labels.
        popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
        // Put the filter box above the item list inside the theme's own drop-down border.
        border.Child = null;
        var panel = new DockPanel();
        DockPanel.SetDock(_filter, Dock.Top);
        DockPanel.SetDock(_noMatch, Dock.Top);
        panel.Children.Add(_filter);
        panel.Children.Add(_noMatch);
        panel.Children.Add(list);
        if (list is ScrollViewer scroll) scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        border.Child = panel;
        _popupBorder = border;
    }

    private void DetachFilter()
    {
        if (_filter.Parent is Panel old) old.Children.Clear();
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        container.IsVisible = Matches(item, _filter.Text);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        // Typing on the closed box opens it and starts the filter, instead of jumping the selection.
        if (!IsDropDownOpen && IsEnabled && !string.IsNullOrWhiteSpace(e.Text))
        {
            IsDropDownOpen = true;
            _filter.Text = e.Text;
            _filter.CaretIndex = _filter.Text?.Length ?? 0;
            e.Handled = true;
            return;
        }
        base.OnTextInput(e);
    }

    private void OnOpened()
    {
        // One width for the whole list: the box's width, or the minimum when the box is narrow.
        if (_popupBorder is { } border) border.Width = Math.Max(Bounds.Width, DropDownMinWidth);
        ApplyFilter();
        // After the ComboBox has focused the selected row.
        Dispatcher.UIThread.Post(() =>
        {
            _filter.Focus();
            _filter.CaretIndex = _filter.Text?.Length ?? 0;
        }, DispatcherPriority.Input);
    }

    /// <summary>True when every word of the filter appears in the item's text.</summary>
    public static bool Matches(object? item, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        var text = item?.ToString() ?? "";
        return filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyFilter()
    {
        var any = false;
        for (var i = 0; i < ItemCount; i++)
        {
            if (ContainerFromIndex(i) is not { } container) continue;
            var visible = Matches(Items[i], _filter.Text);
            container.IsVisible = visible;
            any |= visible;
        }
        _noMatch.IsVisible = !any && ItemCount > 0;
    }

    private Control? FirstVisibleItem() =>
        Enumerable.Range(0, ItemCount).Select(ContainerFromIndex)
            .FirstOrDefault(c => c is { IsVisible: true, IsEnabled: true });

    private void FilterKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                FirstVisibleItem()?.Focus(NavigationMethod.Directional);
                e.Handled = true;
                break;
            case Key.Enter:
                if (FirstVisibleItem() is { } first && IndexFromContainer(first) is var index and >= 0)
                {
                    SelectedIndex = index;
                    IsDropDownOpen = false;
                }
                e.Handled = true;
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Space, Home, End and Up typed in the filter box stay with it: the ComboBox would otherwise
        // pick or move the selection. They are not marked handled, so the typed text still arrives.
        if (_filter.IsFocused && e.Key is Key.Space or Key.Home or Key.End or Key.Up) return;
        base.OnKeyDown(e);
    }
}
