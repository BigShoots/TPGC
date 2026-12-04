using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>One line of a chart.</summary>
public sealed record ChartLine(string Name, Color Color, IReadOnlyList<Point> Points, bool Dashed = false, bool Markers = true);

/// <summary>What a chart shows: its lines and the range of its axes.</summary>
public sealed record ChartData
{
    public IReadOnlyList<ChartLine> Lines { get; init; } = [];
    public double XMin { get; init; }
    public double XMax { get; init; } = 100;
    public double YMin { get; init; }
    public double YMax { get; init; } = 100;
    public double XStep { get; init; } = 10;
    public double YStep { get; init; } = 10;

    /// <summary>A horizontal guide line, for example the target value; null for none.</summary>
    public double? Reference { get; init; }

    /// <summary>Number format of the labels on the vertical axis.</summary>
    public string YFormat { get; init; } = "0";

    public static ChartData Empty { get; } = new();
}

/// <summary>A small line chart with a grid, axis labels and a legend.</summary>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<ChartData?> DataProperty =
        AvaloniaProperty.Register<LineChart, ChartData?>(nameof(Data));

    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#232842"));
    private static readonly IBrush AxisBrush = new SolidColorBrush(Color.Parse("#3A4168"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#8089AD"));
    private static readonly IBrush ReferenceBrush = new SolidColorBrush(Color.Parse("#9AA3C7"));
    private static readonly Typeface LabelFace = new("Inter");

    static LineChart()
    {
        AffectsRender<LineChart>(DataProperty);
    }

    public ChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var data = Data ?? ChartData.Empty;
        const double left = 46, right = 12, top = 26, bottom = 24;
        var plot = new Rect(left, top, Math.Max(10, Bounds.Width - left - right), Math.Max(10, Bounds.Height - top - bottom));
        var xSpan = data.XMax - data.XMin;
        var ySpan = data.YMax - data.YMin;
        if (xSpan <= 0 || ySpan <= 0) return;

        double MapX(double x) => plot.Left + (x - data.XMin) / xSpan * plot.Width;
        double MapY(double y) => plot.Bottom - (y - data.YMin) / ySpan * plot.Height;

        var grid = new Pen(GridBrush, 1);
        for (var x = data.XMin; x <= data.XMax + xSpan * 1e-9; x += data.XStep)
        {
            var px = Math.Round(MapX(x)) + 0.5;
            context.DrawLine(grid, new Point(px, plot.Top), new Point(px, plot.Bottom));
            DrawLabel(context, x.ToString("0", CultureInfo.InvariantCulture), new Point(px, plot.Bottom + 4), HorizontalAlignment.Center);
        }
        for (var y = data.YMin; y <= data.YMax + ySpan * 1e-9; y += data.YStep)
        {
            var py = Math.Round(MapY(y)) + 0.5;
            context.DrawLine(grid, new Point(plot.Left, py), new Point(plot.Right, py));
            DrawLabel(context, y.ToString(data.YFormat, CultureInfo.InvariantCulture), new Point(plot.Left - 6, py - 7), HorizontalAlignment.Right);
        }
        context.DrawRectangle(null, new Pen(AxisBrush, 1), plot);

        if (data.Reference is { } reference && reference >= data.YMin && reference <= data.YMax)
        {
            var py = Math.Round(MapY(reference)) + 0.5;
            context.DrawLine(new Pen(ReferenceBrush, 1, new DashStyle([4, 4], 0)), new Point(plot.Left, py), new Point(plot.Right, py));
        }

        using (context.PushClip(plot.Inflate(3)))
        {
            foreach (var line in data.Lines)
            {
                var brush = new SolidColorBrush(line.Color);
                var pen = new Pen(brush, 2, line.Dashed ? new DashStyle([5, 4], 0) : null, PenLineCap.Round, PenLineJoin.Round);
                var points = line.Points
                    .Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))
                    .Select(p => new Point(MapX(p.X), MapY(Math.Clamp(p.Y, data.YMin - ySpan, data.YMax + ySpan))))
                    .ToList();
                for (var i = 1; i < points.Count; i++) context.DrawLine(pen, points[i - 1], points[i]);
                if (line.Markers)
                {
                    foreach (var point in points) context.DrawEllipse(brush, null, point, 3, 3);
                }
            }
        }

        // Legend along the top.
        var cursor = plot.Left;
        foreach (var line in data.Lines)
        {
            var brush = new SolidColorBrush(line.Color);
            context.DrawLine(new Pen(brush, 2, line.Dashed ? new DashStyle([3, 3], 0) : null), new Point(cursor, 11), new Point(cursor + 18, 11));
            var text = Format(line.Name);
            context.DrawText(text, new Point(cursor + 24, 3));
            cursor += 24 + text.Width + 18;
        }
    }

    private enum HorizontalAlignment
    {
        Center,
        Right,
    }

    private static FormattedText Format(string text) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 11, LabelBrush);

    private static void DrawLabel(DrawingContext context, string text, Point anchor, HorizontalAlignment alignment)
    {
        var formatted = Format(text);
        var x = alignment == HorizontalAlignment.Center ? anchor.X - formatted.Width / 2 : anchor.X - formatted.Width;
        context.DrawText(formatted, new Point(x, anchor.Y));
    }
}
