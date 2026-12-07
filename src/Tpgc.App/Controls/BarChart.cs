using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Tpgc.App.Controls;

/// <summary>One bar: a label, a value and its colour.</summary>
/// <param name="Target">For a colour patch, the colour it should be; fills the swatch when shown by itself.</param>
/// <param name="Actual">For a colour patch, the colour that was measured; drawn as the right half of the swatch.</param>
/// <param name="Base">
/// When set below <paramref name="Value"/>, the bar is drawn split: a base up to this value in
/// <paramref name="BaseColor"/> (the colour-only error) and a luminance cap above it.
/// </param>
/// <param name="Detail">More lines for the hover read-out, for example the reading behind the bar.</param>
public sealed record ChartBar(string Label, double? Value, Color Color, Color? Target = null, Color? Actual = null,
    double? Base = null, Color? BaseColor = null, string? Detail = null);

/// <summary>A horizontal guide line, for example a colour error threshold.</summary>
public sealed record ChartGuide(double Value, Color Color);

/// <summary>What a bar chart shows.</summary>
public sealed record BarChartData
{
    public IReadOnlyList<ChartBar> Bars { get; init; } = [];

    /// <summary>Horizontal guide lines, for example the visibility thresholds of a colour error.</summary>
    public IReadOnlyList<ChartGuide> Guides { get; init; } = [];

    /// <summary>Draw each bar's value above it.</summary>
    public bool ShowValues { get; init; } = true;

    /// <summary>Number format of the values above the bars.</summary>
    public string ValueFormat { get; init; } = "0.00";

    /// <summary>The smallest top of the value axis, so small errors do not fill the chart.</summary>
    public double MinimumTop { get; init; } = 2;

    /// <summary>Text in the top left corner of the plot, for example the white point.</summary>
    public string Annotation { get; init; } = "";

    /// <summary>Summary text right-aligned above the bars.</summary>
    public string RightAnnotation { get; init; } = "";

    /// <summary>
    /// Before and after mode: each bar is an after value drawn in the accent colour (not its own), with
    /// a legend; when <see cref="Before"/> is given, its earlier value stands as a muted bar to its left.
    /// </summary>
    public bool Paired { get; init; }

    /// <summary>In <see cref="Paired"/> mode, the earlier value of each bar (by index), or null for after bars only.</summary>
    public IReadOnlyList<double?>? Before { get; init; }

    /// <summary>Legend names of the grouped bars.</summary>
    public string BeforeLabel { get; init; } = "Before";
    public string AfterLabel { get; init; } = "After";

    /// <summary>Bar indexes a series boundary is drawn in front of, with the name of the series that starts there.</summary>
    public IReadOnlyList<(int Index, string Name)> Breaks { get; init; } = [];

    /// <summary>The usual thresholds of a colour error: 1 (not visible) and 3 (just visible).</summary>
    public static IReadOnlyList<ChartGuide> ErrorGuides { get; } =
        [new(1, Color.FromArgb(0x90, 0x4C, 0xAF, 0x50)), new(3, Color.FromArgb(0x90, 0xFF, 0x98, 0x00))];
}

/// <summary>
/// A vertical bar chart for errors per step or per patch, with value labels, threshold guides
/// and, for colour patches, a target and measured swatch under each bar.
/// </summary>
public sealed class BarChart : Control
{
    public static readonly StyledProperty<BarChartData?> DataProperty =
        AvaloniaProperty.Register<BarChart, BarChartData?>(nameof(Data));

    /// <summary>The label of the bar being read right now, marked with a breathing band; null for none.</summary>
    public static readonly StyledProperty<string?> LiveLabelProperty =
        AvaloniaProperty.Register<BarChart, string?>(nameof(LiveLabel));

    static BarChart()
    {
        AffectsRender<BarChart>(DataProperty, FocusLabelProperty, LiveLabelProperty);
    }

    private readonly LivePulse _pulse;

    public BarChart() => _pulse = new LivePulse(this);

    public string? LiveLabel
    {
        get => GetValue(LiveLabelProperty);
        set => SetValue(LiveLabelProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LiveLabelProperty) _pulse.Set(LiveLabel is not null && TopLevel.GetTopLevel(this) is not null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _pulse.Set(LiveLabel is not null);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _pulse.Set(false);
    }

    public BarChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>Colour of a bar for a colour error: green below 1, amber below 3, red above.</summary>
    public static Color ErrorColor(double deltaE) => ChartTheme.ErrorColor(deltaE);

    /// <summary>The luminance part of a split bar: a light blue that brightens towards its top.</summary>
    private static readonly IBrush LuminanceCap = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0x70, 0x88, 0xDD, 0xFF), 0),
            new GradientStop(Color.FromArgb(0xE0, 0xB8, 0xEC, 0xFF), 1),
        },
    };

    /// <summary>The label of the bar in focus; the other bars are dimmed. Null for none.</summary>
    public static readonly StyledProperty<string?> FocusLabelProperty =
        AvaloniaProperty.Register<BarChart, string?>(nameof(FocusLabel));

    public string? FocusLabel
    {
        get => GetValue(FocusLabelProperty);
        set => SetValue(FocusLabelProperty, value);
    }

    /// <summary>Raised with the label of the bar under a left click.</summary>
    public event EventHandler<string>? BarClicked;

    private Point? _pointer;
    private Rect _plot;
    private double _slot;
    private int _first;
    private int _shown;

    // Zoom as on the line charts: a dragged box picks the bars and the value window, the wheel
    // on the value axis lowers the top (zero stays the floor), a double-click resets.
    private (double X0, double X1, double Y0, double Y1) _view = (0, 1, 0, 1);
    private double _topZoom = 1;
    private Point? _dragStart;
    private Point _dragEnd;

    public bool IsZoomed => _view != (0, 1, 0, 1) || Math.Abs(_topZoom - 1) > 1e-9;

    public void ResetZoom()
    {
        _view = (0, 1, 0, 1);
        _topZoom = 1;
        InvalidateVisual();
    }

    private Rect HelpGlyph => new(_plot.Left - 36, _plot.Top - 19, 14, 14);

    private Point Clamp(Point p) => new(Math.Clamp(p.X, _plot.Left, _plot.Right), Math.Clamp(p.Y, _plot.Top, _plot.Bottom));

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Data is not { Bars.Count: > 0 } || _slot <= 0) return;
        var p = e.GetPosition(this);
        var onAxis = p.X < _plot.Left && p.Y >= _plot.Top && p.Y <= _plot.Bottom;
        if (e.ClickCount >= 2 && (onAxis || _plot.Contains(p)))
        {
            ResetZoom();
            _dragStart = null;
            e.Handled = true;
            return;
        }
        if (p.X < _plot.Left || p.X >= _plot.Right || p.Y < _plot.Top || p.Y > Bounds.Height) return;
        _dragStart = p;
        _dragEnd = p;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is not { } start) return;
        _dragStart = null;
        e.Pointer.Capture(null);
        var raw = e.GetPosition(this);
        var end = Clamp(raw);
        var from = Clamp(start);
        InvalidateVisual();
        if (Math.Abs(end.X - from.X) >= 8 && Math.Abs(end.Y - from.Y) >= 8)
        {
            var lx0 = (Math.Min(from.X, end.X) - _plot.Left) / _plot.Width;
            var lx1 = (Math.Max(from.X, end.X) - _plot.Left) / _plot.Width;
            var ly0 = 1 - (Math.Max(from.Y, end.Y) - _plot.Top) / _plot.Height;
            var ly1 = 1 - (Math.Min(from.Y, end.Y) - _plot.Top) / _plot.Height;
            var v = _view;
            _view = (v.X0 + lx0 * (v.X1 - v.X0), v.X0 + lx1 * (v.X1 - v.X0), v.Y0 + ly0 * (v.Y1 - v.Y0), v.Y0 + ly1 * (v.Y1 - v.Y0));
            e.Handled = true;
            return;
        }
        if (Data is not { Bars.Count: > 0 } data || _shown <= 0) return;
        if (raw.X < _plot.Left || raw.X >= _plot.Right) return;
        e.Handled = true;
        var index = _first + Math.Clamp((int)((raw.X - _plot.Left) / _slot), 0, _shown - 1);
        if (index < data.Bars.Count) BarClicked?.Invoke(this, data.Bars[index].Label);
    }

    protected override void OnPointerCaptureLost(Avalonia.Input.PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragStart is null) return;
        _dragStart = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var p = e.GetPosition(this);
        if (p.X >= _plot.Left || p.Y < _plot.Top - 4 || p.Y > _plot.Bottom + 4) return;
        _topZoom = Math.Clamp(_topZoom * Math.Pow(1.18, e.Delta.Y), 1, 200);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        if (_dragStart is not null) _dragEnd = Clamp(_pointer.Value);
        InvalidateVisual();
    }

    protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    /// <summary>
    /// One before and after pair centred on <paramref name="cx"/>: the before bar to the left, the after
    /// bar to the right, edges on whole pixels so the bars stay crisp. Without a before side the after
    /// bar stands alone at full width.
    /// </summary>
    private static void DrawPair(DrawingContext context, BarChartData data, Rect plot, Func<double, double> y, double cx, double slot,
        double? beforeValue, double? afterValue, Color beforeColor, Color afterColor, bool hasBefore, bool showValues)
    {
        var groupWidth = Math.Clamp(slot * (hasBefore ? 0.78 : 0.62), hasBefore ? 4 : 3, hasBefore ? 48 : 34);
        var gap = groupWidth >= 14 ? 2 : groupWidth >= 8 ? 1 : 0;
        var leftEdge = Math.Round(cx - groupWidth / 2);
        var rightEdge = Math.Round(cx + groupWidth / 2);
        var bottom = Math.Round(plot.Bottom);
        var parts = hasBefore
            ? new[] { (Value: beforeValue, Color: beforeColor, X0: leftEdge, X1: Math.Max(leftEdge + 1, Math.Round(cx - gap / 2.0))),
                      (Value: afterValue, Color: afterColor, X0: Math.Min(rightEdge - 1, Math.Round(cx + gap / 2.0)), X1: rightEdge) }
            : [(Value: afterValue, Color: afterColor, X0: leftEdge, X1: Math.Max(leftEdge + 1, rightEdge))];
        foreach (var (value, color, x0, x1) in parts)
        {
            var mid = (x0 + x1) / 2;
            if (value is not { } v)
            {
                // Not measured on this side: a small tick on the axis.
                context.DrawRectangle(ChartTheme.AxisBrush, null, new Rect(Math.Round(mid) - 1, bottom - 2, 2, 2));
                continue;
            }
            var top = Math.Min(bottom - 1, Math.Round(y(Math.Max(0, v))));
            context.DrawRectangle(new SolidColorBrush(color), null, new Rect(x0, top, x1 - x0, bottom - top));
            if (!showValues) continue;
            var text = ChartTheme.Format(v.ToString(data.ValueFormat, CultureInfo.InvariantCulture), 9, ChartTheme.TextBrush);
            context.DrawText(text, new Point(mid - text.Width / 2, Math.Max(plot.Top - 2, top - text.Height - 1)));
        }
    }

    public override void Render(DrawingContext context)
    {
        var data = Data ?? new BarChartData();
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        // The bars in view: the zoom box picks a run of them.
        var all = data.Bars;
        var first = Math.Clamp((int)Math.Floor(_view.X0 * all.Count + 1e-9), 0, Math.Max(0, all.Count - 1));
        var last = Math.Clamp((int)Math.Ceiling(_view.X1 * all.Count - 1e-9) - 1, first, Math.Max(0, all.Count - 1));
        var bars = all.Count == 0 ? all : all.Skip(first).Take(last - first + 1).ToList();
        _first = first;
        _shown = bars.Count;
        var zoomed = IsZoomed;
        var swatches = bars.Any(b => b.Target is not null || b.Actual is not null);
        var n = Math.Max(1, bars.Count);
        const double left = ChartTheme.PatchPlotLeft, right = ChartTheme.PatchPlotRight, top = 22;
        var width = Math.Max(10, Bounds.Width - left - right);
        var slot = width / n;

        // Labels go flat under the bars when they fit, otherwise they turn to read downwards.
        var labels = bars.Select(b => ChartTheme.Format(b.Label, 10)).ToList();
        var widest = labels.Count == 0 ? 0 : labels.Max(t => t.Width);
        var flat = widest <= slot - 4;
        var labelBand = flat ? 16 : Math.Min(90, widest * (slot < 22 ? 1 : 0.72) + 8);
        var swatchBand = swatches ? Math.Clamp(slot * 0.6, 10, 18) + 6 : 0;
        var plot = new Rect(left, top, width, Math.Max(10, Bounds.Height - top - labelBand - swatchBand - 4));

        _plot = plot;
        _slot = slot;
        context.DrawRectangle(ChartTheme.PlotBrush, null, plot);
        var paired = data.Paired;
        var before = paired ? data.Before : null;
        double? BeforeAt(int index) => before is not null && index < before.Count ? before[index] : null;
        var beforeColor = ChartTheme.Muted;
        var afterColor = ChartTheme.Accent;
        var annotationLeft = left;
        if (paired)
        {
            // Legend: a swatch and name per side, in the top left corner.
            foreach (var (name, color) in before is null
                ? [(data.AfterLabel, afterColor)]
                : new[] { (data.BeforeLabel, beforeColor), (data.AfterLabel, afterColor) })
            {
                var text = ChartTheme.Format(name, 11, ChartTheme.TextBrush);
                context.DrawRectangle(new SolidColorBrush(color), null, new Rect(annotationLeft, 3 + Math.Round((text.Height - 9) / 2), 9, 9));
                context.DrawText(text, new Point(annotationLeft + 13, 3));
                annotationLeft += 13 + text.Width + 12;
            }
        }
        var annotationRight = plot.Right;
        if (data.RightAnnotation.Length > 0)
        {
            var summary = ChartTheme.Format(data.RightAnnotation, 11, ChartTheme.MutedBrush);
            summary.MaxTextWidth = plot.Width;
            summary.MaxLineCount = 1;
            summary.Trimming = TextTrimming.CharacterEllipsis;
            annotationRight -= summary.Width;
            context.DrawText(summary, new Point(annotationRight, 3));
            annotationRight -= 10;
        }
        if (data.Annotation.Length > 0 && annotationRight - annotationLeft > 10)
        {
            var annotation = ChartTheme.Format(data.Annotation, 11, ChartTheme.TextBrush);
            annotation.MaxTextWidth = annotationRight - annotationLeft;
            annotation.MaxLineCount = 1;
            annotation.Trimming = TextTrimming.CharacterEllipsis;
            context.DrawText(annotation, new Point(annotationLeft, 3));
        }
        if (bars.Count == 0)
        {
            ChartTheme.DrawEmpty(context, plot);
            return;
        }

        var max = all.Select(b => b.Value ?? 0).DefaultIfEmpty(0).Max();
        if (before is not null) max = Math.Max(max, before.Select(v => v ?? 0).DefaultIfEmpty(0).Max());
        var yMax = Math.Max(data.MinimumTop, Math.Ceiling(max * 1.2 * 2) / 2);
        var step = ChartTheme.NiceStep(yMax / 5);
        yMax = Math.Ceiling(yMax / step - 1e-9) * step;
        // The value window: the wheel lowers the top, the zoom box picks a band of it.
        var shownTop = yMax / _topZoom;
        var yLo = _view.Y0 * shownTop;
        var yHi = _view.Y1 * shownTop;
        if (zoomed) step = ChartTheme.NiceStep((yHi - yLo) / 5);
        double Y(double v) => plot.Bottom - Math.Clamp((v - yLo) / (yHi - yLo), 0, 1) * plot.Height;

        var grid = new Pen(ChartTheme.GridBrush, 1);
        var decimals = Math.Clamp((int)Math.Ceiling(-Math.Log10(step) - 1e-9), 0, 4);
        var format = decimals == 0 ? "0" : "0." + new string('0', decimals);
        for (var v = Math.Ceiling(yLo / step - 1e-9) * step; v <= yHi + 1e-9; v += step)
        {
            var py = Math.Round(Y(v)) + 0.5;
            context.DrawLine(grid, new Point(plot.Left, py), new Point(plot.Right, py));
            var text = ChartTheme.Format((Math.Abs(v) < step * 1e-6 ? 0 : v).ToString(format, CultureInfo.InvariantCulture), 10);
            context.DrawText(text, new Point(plot.Left - 6 - text.Width, py - text.Height / 2));
        }
        foreach (var guide in data.Guides.Where(g => g.Value >= yLo && g.Value <= yHi))
        {
            var py = Math.Round(Y(guide.Value)) + 0.5;
            context.DrawLine(new Pen(new SolidColorBrush(guide.Color), 1, new DashStyle([5, 4], 0)), new Point(plot.Left, py), new Point(plot.Right, py));
        }

        var barWidth = Math.Clamp(slot * 0.62, 3, 34);
        var showValues = data.ShowValues && slot >= (before is null ? 22 : 56);
        // Series boundaries: a quiet dashed line in front of the first bar of each later series, with its name.
        foreach (var (index, name) in data.Breaks)
        {
            var at = index - first;
            if (at <= 0 || at >= bars.Count) continue;
            var bx = Math.Round(plot.Left + slot * at) + 0.5;
            context.DrawLine(new Pen(ChartTheme.AxisBrush, 1, new DashStyle([3, 3], 0)), new Point(bx, plot.Top), new Point(bx, plot.Bottom));
            if (name.Length > 0)
            {
                var text = ChartTheme.Format(name, 10, ChartTheme.MutedBrush);
                context.DrawText(text, new Point(bx + 4, plot.Top + 3));
            }
        }
        if (bars.Count > 0 && data.Breaks.Count > 0 && data.Breaks.Where(b => b.Index <= first).Select(b => b.Name).LastOrDefault() is { Length: > 0 } firstName)
            context.DrawText(ChartTheme.Format(firstName, 10, ChartTheme.MutedBrush), new Point(plot.Left + 4, plot.Top + 3));
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var cx = plot.Left + slot * i + slot / 2;
            if (paired)
            {
                DrawPair(context, data, plot, Y, cx, slot, before is null ? null : BeforeAt(first + i), bar.Value, beforeColor, afterColor, before is not null, showValues);
            }
            else if (bar.Value is { } value)
            {
                var y = Y(Math.Max(0, value));
                var rect = new Rect(cx - barWidth / 2, y, barWidth, Math.Max(1.5, plot.Bottom - y));
                if (bar.Base is { } b && b >= 0 && b < value)
                {
                    // Colour-only base, then the luminance part as a lit cap on top of it.
                    var by = Y(b);
                    context.DrawRectangle(new SolidColorBrush(bar.BaseColor ?? bar.Color), null, new Rect(rect.X, by, rect.Width, Math.Max(1, plot.Bottom - by)));
                    var cap = new Rect(rect.X, y, rect.Width, Math.Max(1, by - y));
                    context.DrawRectangle(LuminanceCap, null, cap);
                    context.DrawRectangle(null, new Pen(new SolidColorBrush(ChartTheme.DeltaLuminance), 1), cap.Deflate(0.5));
                    context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x12, 0x13, 0x14)), 1), new Point(rect.X, by), new Point(rect.Right, by));
                }
                else
                {
                    context.DrawRectangle(new SolidColorBrush(bar.Color), null, rect);
                }
                if (showValues)
                {
                    var text = ChartTheme.Format(value.ToString(data.ValueFormat, CultureInfo.InvariantCulture), 10, ChartTheme.TextBrush);
                    context.DrawText(text, new Point(cx - text.Width / 2, Math.Max(plot.Top - 2, y - text.Height - 1)));
                }
            }
            else
            {
                context.DrawRectangle(ChartTheme.AxisBrush, null, new Rect(cx - 1, plot.Bottom - 2, 2, 2));
            }

            var below = plot.Bottom + 4;
            if (swatches)
            {
                var size = Math.Clamp(slot * 0.6, 10, 18);
                var sw = new Rect(cx - size / 2, below + 1, size, size);
                if (bar.Target is { } t)
                {
                    var targetSwatch = bar.Actual is null ? sw : new Rect(sw.X, sw.Y, sw.Width / 2, sw.Height);
                    context.DrawRectangle(new SolidColorBrush(t), null, targetSwatch);
                }
                if (bar.Actual is { } a) context.DrawRectangle(new SolidColorBrush(a), null, new Rect(sw.X + sw.Width / 2, sw.Y, sw.Width / 2, sw.Height));
                context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), sw);
                below += swatchBand;
            }

            var label = labels[i];
            if (flat)
            {
                context.DrawText(label, new Point(cx - label.Width / 2, below));
            }
            else
            {
                var angle = slot < 22 ? Math.PI / 2 : Math.PI / 4;
                var anchor = new Point(cx + (slot < 22 ? 6 : -2), below);
                var turn = Matrix.CreateTranslation(-anchor.X, -anchor.Y) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(anchor.X, anchor.Y);
                using (context.PushTransform(turn))
                {
                    context.DrawText(label, anchor);
                }
            }
        }
        context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), plot);

        // Chart focus: dim every slot but the focused bar's and mark it under the axis.
        var focus = FocusLabel is { } fl ? bars.ToList().FindIndex(b => b.Label == fl) : -1;
        if (focus >= 0)
        {
            var fx = plot.Left + slot * focus;
            if (fx > plot.Left) context.DrawRectangle(ChartTheme.FocusVeil, null, new Rect(plot.Left, plot.Top, fx - plot.Left, plot.Height));
            if (fx + slot < plot.Right) context.DrawRectangle(ChartTheme.FocusVeil, null, new Rect(fx + slot, plot.Top, plot.Right - fx - slot, plot.Height));
            context.DrawRectangle(ChartTheme.AccentBrush, null, new Rect(fx + 1, plot.Bottom + 1, slot - 2, 3));
        }

        var live = LiveLabel is { } ll ? bars.ToList().FindIndex(b => b.Label == ll) : -1;
        if (live >= 0)
            ChartTheme.DrawLiveMarker(context, plot, plot.Left + slot * live + slot / 2, slot, _pulse.Value);
        if (_dragStart is { } dragStart) ChartTheme.DrawZoomBox(context, new Rect(Clamp(dragStart), _dragEnd));
        if (zoomed) ChartTheme.DrawZoomedHint(context, plot);
        ChartTheme.DrawZoomHelp(context, HelpGlyph, _pointer, Bounds.Width);

        // Hover: outline the bar under the pointer and show its name and value.
        if (_dragStart is null && _pointer is { } pointer && pointer.X >= plot.Left && pointer.X < plot.Right && pointer.Y >= plot.Top && pointer.Y <= Bounds.Height)
        {
            var index = Math.Clamp((int)((pointer.X - plot.Left) / slot), 0, bars.Count - 1);
            var bar = bars[index];
            var cx = plot.Left + slot * index + slot / 2;
            var highlight = new Rect(cx - slot / 2 + 1, plot.Top, slot - 2, plot.Height);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)), null, highlight);
            var title = ChartTheme.Format(bar.Label, 11, ChartTheme.TextBrush, bold: true);
            string Shown(double? v) => v is { } d ? d.ToString(data.ValueFormat, CultureInfo.InvariantCulture) : "not measured";
            var valueText = before is not null
                ? $"{data.BeforeLabel} {Shown(BeforeAt(first + index))}  →  {data.AfterLabel} {Shown(bar.Value)}"
                : paired ? $"{data.AfterLabel} {Shown(bar.Value)}" : Shown(bar.Value);
            if (bar.Value is { } tv && bar.Base is { } tb && tb < tv)
                valueText += string.Create(CultureInfo.InvariantCulture, $"  (colour {tb.ToString(data.ValueFormat, CultureInfo.InvariantCulture)}, luminance +{(tv - tb).ToString(data.ValueFormat, CultureInfo.InvariantCulture)})");
            var value = ChartTheme.Format(valueText, 11, ChartTheme.TextBrush);
            FormattedText? detail = null;
            if (!string.IsNullOrEmpty(bar.Detail))
            {
                detail = ChartTheme.Format(bar.Detail, 10, ChartTheme.MutedBrush);
                detail.MaxTextWidth = 340;
            }
            var boxWidth = Math.Max(Math.Max(title.Width, value.Width), detail?.Width ?? 0) + 16;
            var height = title.Height + value.Height + 10 + (detail is null ? 0 : detail.Height + 4);
            var bx = cx + 12 + boxWidth > plot.Right ? cx - 12 - boxWidth : cx + 12;
            var by = Math.Clamp(pointer.Y - height / 2, plot.Top, Math.Max(plot.Top, plot.Bottom - height));
            context.DrawRectangle(ChartTheme.TooltipBrush, new Pen(ChartTheme.AxisBrush, 1), new Rect(bx, by, boxWidth, height), 4, 4);
            context.DrawText(title, new Point(bx + 8, by + 4));
            context.DrawText(value, new Point(bx + 8, by + 4 + title.Height + 2));
            if (detail is not null) context.DrawText(detail, new Point(bx + 8, by + 4 + title.Height + 2 + value.Height + 4));
        }
    }
}
