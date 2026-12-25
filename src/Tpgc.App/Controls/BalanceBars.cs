using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>
/// One bar of a <see cref="BalanceBars"/> chart: its deviation from the centre line and the value
/// printed under it.
/// </summary>
/// <param name="Label">Short name drawn above the bar (R, G, B, x, y, Y, ΔE).</param>
/// <param name="Deviation">Distance from the centre line; positive draws upwards.</param>
/// <param name="Text">The value printed under the bar.</param>
public sealed record DeltaBar(string Label, double? Deviation, Color Color, string Text);

/// <summary>
/// Vertical bars around a centre line, the way the live reading shows them: the red, green and
/// blue balance around 100 % by default, or any set of <see cref="Bars"/> (the RGB balance with
/// its colour error, or the xyY deviation of a colour patch). A bar above the line means too much.
/// </summary>
public sealed class BalanceBars : Control
{
    public static readonly StyledProperty<double?> RedProperty = AvaloniaProperty.Register<BalanceBars, double?>(nameof(Red));
    public static readonly StyledProperty<double?> GreenProperty = AvaloniaProperty.Register<BalanceBars, double?>(nameof(Green));
    public static readonly StyledProperty<double?> BlueProperty = AvaloniaProperty.Register<BalanceBars, double?>(nameof(Blue));

    public static readonly StyledProperty<IReadOnlyList<DeltaBar>?> BarsProperty =
        AvaloniaProperty.Register<BalanceBars, IReadOnlyList<DeltaBar>?>(nameof(Bars));

    public static readonly StyledProperty<bool> ShowTracksProperty =
        AvaloniaProperty.Register<BalanceBars, bool>(nameof(ShowTracks));

    static BalanceBars() => AffectsRender<BalanceBars>(RedProperty, GreenProperty, BlueProperty, BarsProperty, ShowTracksProperty);

    /// <summary>Draw a vertical track for each channel in place of a shared numerical axis.</summary>
    public bool ShowTracks { get => GetValue(ShowTracksProperty); set => SetValue(ShowTracksProperty, value); }

    public double? Red { get => GetValue(RedProperty); set => SetValue(RedProperty, value); }
    public double? Green { get => GetValue(GreenProperty); set => SetValue(GreenProperty, value); }
    public double? Blue { get => GetValue(BlueProperty); set => SetValue(BlueProperty, value); }

    /// <summary>The bars to draw instead of <see cref="Red"/>, <see cref="Green"/> and <see cref="Blue"/>.</summary>
    public IReadOnlyList<DeltaBar>? Bars { get => GetValue(BarsProperty); set => SetValue(BarsProperty, value); }

    /// <summary>Percent bars around 100: the red, green and blue balance.</summary>
    public static IReadOnlyList<DeltaBar> Rgb(double? r, double? g, double? b) =>
    [
        Percent("R", r, ChartTheme.Red),
        Percent("G", g, ChartTheme.Green),
        Percent("B", b, ChartTheme.Blue),
    ];

    /// <summary>A bar for a value shown around 100.</summary>
    public static DeltaBar Percent(string label, double? value, Color color) =>
        new(label, value is { } v && double.IsFinite(v) ? v - 100 : null, color,
            value is { } t && double.IsFinite(t) ? t.ToString("0.0", CultureInfo.InvariantCulture) : "--");

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(ChartTheme.PlotBrush, bounds, 4);
        var bars = Bars ?? Rgb(Red, Green, Blue);
        if (bars.Count == 0) return;
        const double labelHeight = 16, headHeight = 14;
        var left = ShowTracks ? 4 : 30;
        var right = ShowTracks ? 4 : 6;
        var plot = new Rect(bounds.X + left, bounds.Y + 4 + headHeight, Math.Max(0, bounds.Width - left - right),
            Math.Max(0, bounds.Height - 10 - labelHeight - headHeight));
        if (plot.Width < 20 || plot.Height < 10) return;

        var mid = plot.Y + plot.Height / 2;
        var half = plot.Height / 2;

        var grid = new Pen(ChartTheme.GridBrush, 1);
        var axis = new Pen(ChartTheme.ReferenceBrush, 1, new DashStyle([4, 3], 0));
        if (!ShowTracks)
        {
            foreach (var mark in Marks)
                foreach (var side in (ReadOnlySpan<int>)[1, -1])
                {
                    var y = mid - side * Share(mark) * half;
                    context.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                    if (mark == Marks[^1]) Label(context, (100 + side * mark).ToString("0", CultureInfo.InvariantCulture), plot.Left - 4, y);
                }
            context.DrawLine(axis, new Point(plot.Left, mid), new Point(plot.Right, mid));
            Label(context, "100", plot.Left - 4, mid);
        }

        var slot = plot.Width / bars.Count;
        var barWidth = Math.Min(28, slot * (ShowTracks ? 0.55 : 0.5));
        var trackWidth = Math.Max(2, slot - 5);
        var centreLine = new Pen(ChartTheme.ReferenceBrush, 1);
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var cx = plot.Left + slot * (i + 0.5);
            if (ShowTracks)
            {
                var track = new Rect(cx - trackWidth / 2, plot.Top, trackWidth, plot.Height);
                context.FillRectangle(ChartTheme.GridBrush, track, 4);
                context.DrawLine(centreLine, new Point(track.Left + 3, mid), new Point(track.Right - 3, mid));
                using (context.PushOpacity(0.35))
                    foreach (var mark in Marks)
                        foreach (var side in (ReadOnlySpan<int>)[1, -1])
                        {
                            var y = Math.Round(mid - side * Share(mark) * half) + 0.5;
                            context.DrawLine(centreLine, new Point(track.Left + 1, y), new Point(track.Left + 6, y));
                            context.DrawLine(centreLine, new Point(track.Right - 6, y), new Point(track.Right - 1, y));
                        }
            }
            var head = ChartTheme.Format(bar.Label, 10, ShowTracks ? new SolidColorBrush(bar.Color) : ChartTheme.LabelBrush,
                bold: ShowTracks);
            context.DrawText(head, new Point(cx - head.Width / 2, bounds.Y + 3));
            if (bar.Deviation is { } v && double.IsFinite(v))
            {
                var h = Math.Sign(v) * Share(v) * half;
                var top = h >= 0 ? mid - h : mid;
                context.FillRectangle(new SolidColorBrush(bar.Color), new Rect(cx - barWidth / 2, top, barWidth, Math.Max(1, Math.Abs(h))), 2);
            }
            var known = bar.Deviation is { } k && double.IsFinite(k);
            var label = known ? bar.Text : "--";
            if (known && ShowTracks) label += "%";
            var text = ChartTheme.Format(label, ShowTracks ? 10 : 11, known ? ChartTheme.TextBrush : ChartTheme.LabelBrush,
                bold: ShowTracks);
            context.DrawText(text, new Point(cx - text.Width / 2, plot.Bottom + 3));
        }
    }

    /// <summary>
    /// Length of a bar as a share of its half of the plot, 0 to 1. The scale is fixed: an error always
    /// has the same length, whatever the other bars show, and a larger one is always longer. It is
    /// close to a straight line for the first few percent and then flattens.
    /// </summary>
    internal static double Share(double deviation)
    {
        const double knee = 15;
        var v = Math.Min(100, Math.Abs(deviation));
        return v / (v + knee) * (100 + knee) / 100;
    }

    /// <summary>Marks on the scale, in percent.</summary>
    private static readonly double[] Marks = [5, 20];

    private static void Label(DrawingContext context, string value, double right, double centreY)
    {
        var text = ChartTheme.Format(value, 10, ChartTheme.LabelBrush);
        context.DrawText(text, new Point(right - text.Width, centreY - text.Height / 2));
    }
}
