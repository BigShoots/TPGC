using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>
/// Red, green and blue balance of one reading as three vertical bars around 100 %, the way the
/// live reading shows it: a bar above the line means too much of that channel.
/// </summary>
public sealed class BalanceBars : Control
{
    public static readonly StyledProperty<double?> RedProperty = AvaloniaProperty.Register<BalanceBars, double?>(nameof(Red));
    public static readonly StyledProperty<double?> GreenProperty = AvaloniaProperty.Register<BalanceBars, double?>(nameof(Green));
    public static readonly StyledProperty<double?> BlueProperty = AvaloniaProperty.Register<BalanceBars, double?>(nameof(Blue));

    static BalanceBars() => AffectsRender<BalanceBars>(RedProperty, GreenProperty, BlueProperty);

    public double? Red { get => GetValue(RedProperty); set => SetValue(RedProperty, value); }
    public double? Green { get => GetValue(GreenProperty); set => SetValue(GreenProperty, value); }
    public double? Blue { get => GetValue(BlueProperty); set => SetValue(BlueProperty, value); }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(ChartTheme.PlotBrush, bounds, 4);
        const double labelHeight = 16;
        var plot = new Rect(bounds.X + 30, bounds.Y + 6, Math.Max(0, bounds.Width - 36), Math.Max(0, bounds.Height - 12 - labelHeight));
        if (plot.Width < 20 || plot.Height < 10) return;

        double?[] values = [Red, Green, Blue];
        Color[] colors = [ChartTheme.Red, ChartTheme.Green, ChartTheme.Blue];
        var deviation = 5.0;
        foreach (var v in values)
            if (v is { } d && double.IsFinite(d)) deviation = Math.Max(deviation, Math.Ceiling(Math.Abs(d - 100) / 5) * 5);
        var mid = plot.Y + plot.Height / 2;
        var scale = plot.Height / 2 / deviation;

        var grid = new Pen(ChartTheme.GridBrush, 1);
        var axis = new Pen(ChartTheme.ReferenceBrush, 1, new DashStyle([4, 3], 0));
        context.DrawLine(grid, new Point(plot.Left, plot.Top), new Point(plot.Right, plot.Top));
        context.DrawLine(grid, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));
        context.DrawLine(axis, new Point(plot.Left, mid), new Point(plot.Right, mid));
        Label(context, (100 + deviation).ToString("0", CultureInfo.InvariantCulture), plot.Left - 4, plot.Top);
        Label(context, "100", plot.Left - 4, mid);
        Label(context, (100 - deviation).ToString("0", CultureInfo.InvariantCulture), plot.Left - 4, plot.Bottom);

        var slot = plot.Width / 3;
        var barWidth = Math.Min(28, slot * 0.5);
        for (var i = 0; i < 3; i++)
        {
            var cx = plot.Left + slot * (i + 0.5);
            if (values[i] is { } v && double.IsFinite(v))
            {
                var h = Math.Clamp(v - 100, -deviation, deviation) * scale;
                var top = h >= 0 ? mid - h : mid;
                context.FillRectangle(new SolidColorBrush(colors[i]), new Rect(cx - barWidth / 2, top, barWidth, Math.Max(1, Math.Abs(h))), 2);
                var text = ChartTheme.Format(v.ToString("0.0", CultureInfo.InvariantCulture), 11, ChartTheme.TextBrush);
                context.DrawText(text, new Point(cx - text.Width / 2, plot.Bottom + 3));
            }
            else
            {
                var text = ChartTheme.Format("--", 11, ChartTheme.LabelBrush);
                context.DrawText(text, new Point(cx - text.Width / 2, plot.Bottom + 3));
            }
        }
    }

    private static void Label(DrawingContext context, string value, double right, double centreY)
    {
        var text = ChartTheme.Format(value, 10, ChartTheme.LabelBrush);
        context.DrawText(text, new Point(right - text.Width, centreY - text.Height / 2));
    }
}
