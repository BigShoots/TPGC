using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>One bar: a label, a value and its colour.</summary>
/// <param name="Target">For a colour patch, the colour it should be; drawn as the left half of a swatch under the bar.</param>
/// <param name="Actual">For a colour patch, the colour that was measured; drawn as the right half of the swatch.</param>
/// <param name="Base">
/// When set below <paramref name="Value"/>, the bar is drawn split: a base up to this value in
/// <paramref name="BaseColor"/> (the colour-only error) and a luminance cap above it.
/// </param>
public sealed record ChartBar(string Label, double? Value, Color Color, Color? Target = null, Color? Actual = null,
    double? Base = null, Color? BaseColor = null);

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

    static BarChart()
    {
        AffectsRender<BarChart>(DataProperty, FocusLabelProperty);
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

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Data is not { Bars.Count: > 0 } data || _slot <= 0) return;
        var p = e.GetPosition(this);
        if (p.X < _plot.Left || p.X >= _plot.Right || p.Y < _plot.Top || p.Y > Bounds.Height) return;
        e.Handled = true;
        var index = Math.Clamp((int)((p.X - _plot.Left) / _slot), 0, data.Bars.Count - 1);
        BarClicked?.Invoke(this, data.Bars[index].Label);
    }

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var data = Data ?? new BarChartData();
        var bars = data.Bars;
        var swatches = bars.Any(b => b.Target is not null || b.Actual is not null);
        var n = Math.Max(1, bars.Count);
        const double left = 40, right = 10, top = 22;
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
        if (data.Annotation.Length > 0) context.DrawText(ChartTheme.Format(data.Annotation, 11, ChartTheme.TextBrush), new Point(left, 3));
        if (bars.Count == 0)
        {
            ChartTheme.DrawEmpty(context, plot);
            return;
        }

        var max = bars.Select(b => b.Value ?? 0).DefaultIfEmpty(0).Max();
        var yMax = Math.Max(data.MinimumTop, Math.Ceiling(max * 1.2 * 2) / 2);
        var step = ChartTheme.NiceStep(yMax / 5);
        yMax = Math.Ceiling(yMax / step - 1e-9) * step;
        double Y(double v) => plot.Bottom - Math.Clamp(v / yMax, 0, 1) * plot.Height;

        var grid = new Pen(ChartTheme.GridBrush, 1);
        for (var v = 0.0; v <= yMax + 1e-9; v += step)
        {
            var py = Math.Round(Y(v)) + 0.5;
            context.DrawLine(grid, new Point(plot.Left, py), new Point(plot.Right, py));
            var text = ChartTheme.Format(v.ToString(step < 1 ? "0.0" : "0", CultureInfo.InvariantCulture), 10);
            context.DrawText(text, new Point(plot.Left - 6 - text.Width, py - text.Height / 2));
        }
        foreach (var guide in data.Guides.Where(g => g.Value <= yMax))
        {
            var py = Math.Round(Y(guide.Value)) + 0.5;
            context.DrawLine(new Pen(new SolidColorBrush(guide.Color), 1, new DashStyle([5, 4], 0)), new Point(plot.Left, py), new Point(plot.Right, py));
        }

        var barWidth = Math.Clamp(slot * 0.62, 3, 34);
        var showValues = data.ShowValues && slot >= 22;
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var cx = plot.Left + slot * i + slot / 2;
            if (bar.Value is { } value)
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
                if (bar.Target is { } t) context.DrawRectangle(new SolidColorBrush(t), null, new Rect(sw.X, sw.Y, sw.Width / 2, sw.Height));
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

        // Hover: outline the bar under the pointer and show its name and value.
        if (_pointer is { } pointer && pointer.X >= plot.Left && pointer.X < plot.Right && pointer.Y >= plot.Top && pointer.Y <= Bounds.Height)
        {
            var index = Math.Clamp((int)((pointer.X - plot.Left) / slot), 0, bars.Count - 1);
            var bar = bars[index];
            var cx = plot.Left + slot * index + slot / 2;
            var highlight = new Rect(cx - slot / 2 + 1, plot.Top, slot - 2, plot.Height);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)), null, highlight);
            var title = ChartTheme.Format(bar.Label, 11, ChartTheme.TextBrush, bold: true);
            var valueText = bar.Value is { } v ? v.ToString(data.ValueFormat, CultureInfo.InvariantCulture) : "not measured";
            if (bar.Value is { } tv && bar.Base is { } tb && tb < tv)
                valueText += string.Create(CultureInfo.InvariantCulture, $"  (colour {tb.ToString(data.ValueFormat, CultureInfo.InvariantCulture)}, luminance +{(tv - tb).ToString(data.ValueFormat, CultureInfo.InvariantCulture)})");
            var value = ChartTheme.Format(valueText, 11, ChartTheme.TextBrush);
            var boxWidth = Math.Max(title.Width, value.Width) + 16;
            var height = title.Height + value.Height + 10;
            var bx = cx + 12 + boxWidth > plot.Right ? cx - 12 - boxWidth : cx + 12;
            var by = Math.Clamp(pointer.Y - height / 2, plot.Top, Math.Max(plot.Top, plot.Bottom - height));
            context.DrawRectangle(new SolidColorBrush(Color.Parse("#202122")), new Pen(ChartTheme.AxisBrush, 1), new Rect(bx, by, boxWidth, height), 4, 4);
            context.DrawText(title, new Point(bx + 8, by + 4));
            context.DrawText(value, new Point(bx + 8, by + 4 + title.Height + 2));
        }
    }
}
