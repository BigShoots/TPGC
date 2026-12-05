using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>One bar: a label, a value and its colour.</summary>
public sealed record ChartBar(string Label, double Value, Color Color);

/// <summary>What a bar chart shows.</summary>
public sealed record BarChartData
{
    public IReadOnlyList<ChartBar> Bars { get; init; } = [];
    public string Title { get; init; } = "";

    /// <summary>Horizontal guide lines, for example the visibility thresholds of a colour error.</summary>
    public IReadOnlyList<double> Guides { get; init; } = [];
}

/// <summary>A small vertical bar chart with a value axis and labels under the bars.</summary>
public sealed class BarChart : Control
{
    public static readonly StyledProperty<BarChartData?> DataProperty =
        AvaloniaProperty.Register<BarChart, BarChartData?>(nameof(Data));

    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#232842"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#8089AD"));
    private static readonly IPen GuidePen = new Pen(new SolidColorBrush(Color.Parse("#9AA3C7")), 1, new DashStyle([4, 3], 0));
    private static readonly Typeface LabelFace = new("Inter");

    static BarChart()
    {
        AffectsRender<BarChart>(DataProperty);
    }

    public BarChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>Colour of a bar for a colour error: green below 1, amber below 3, red above.</summary>
    public static Color ErrorColor(double deltaE) =>
        deltaE < 1 ? Color.Parse("#3FB27F") : deltaE < 3 ? Color.Parse("#E0A43A") : Color.Parse("#E05252");

    public override void Render(DrawingContext context)
    {
        var data = Data ?? new BarChartData();
        const double left = 40, right = 8, top = 22, bottom = 96;
        var plotW = Math.Max(10, Bounds.Width - left - right);
        var plotH = Math.Max(10, Bounds.Height - top - bottom);
        if (data.Title.Length > 0) Label(context, data.Title, new Point(left, 2), 11);
        if (data.Bars.Count == 0) return;

        var max = Math.Max(data.Bars.Max(b => b.Value), data.Guides.DefaultIfEmpty(0).Max());
        var step = NiceStep(max / 4);
        var yMax = Math.Max(step, Math.Ceiling(max / step) * step);
        double Y(double v) => top + plotH - v / yMax * plotH;

        for (var v = 0.0; v <= yMax + 1e-9; v += step)
        {
            context.DrawLine(new Pen(GridBrush, 1), new Point(left, Y(v)), new Point(left + plotW, Y(v)));
            Label(context, v.ToString(step < 1 ? "0.0" : "0", CultureInfo.InvariantCulture), new Point(4, Y(v) - 7), 10);
        }
        foreach (var guide in data.Guides) context.DrawLine(GuidePen, new Point(left, Y(guide)), new Point(left + plotW, Y(guide)));

        var slot = plotW / data.Bars.Count;
        var width = Math.Max(2, slot * 0.7);
        for (var i = 0; i < data.Bars.Count; i++)
        {
            var bar = data.Bars[i];
            var x = left + i * slot + (slot - width) / 2;
            var height = Math.Max(0, bar.Value) / yMax * plotH;
            context.DrawRectangle(new SolidColorBrush(bar.Color), null, new Rect(x, top + plotH - height, width, height));
            // Labels run down at an angle; steeper when the bars are narrow so they do not overlap.
            var text = new FormattedText(bar.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 10, LabelBrush);
            var angle = slot < 26 ? Math.PI / 2 : Math.PI / 4;
            var anchor = new Point(x + width / 2 + (slot < 26 ? 6 : -2), top + plotH + 4);
            var turn = Matrix.CreateTranslation(-anchor.X, -anchor.Y) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(anchor.X, anchor.Y);
            using (context.PushTransform(turn))
            {
                context.DrawText(text, anchor);
            }
        }
    }

    private static double NiceStep(double raw)
    {
        if (!(raw > 0)) return 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var fraction = raw / magnitude;
        return (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10) * magnitude;
    }

    private static void Label(DrawingContext context, string text, Point at, double size)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, size, LabelBrush);
        context.DrawText(formatted, at);
    }
}
