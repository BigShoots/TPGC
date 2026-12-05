using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>One line of a chart.</summary>
/// <param name="Tag">Short text drawn after the last point, for example "R"; null for none.</param>
public sealed record ChartLine(string Name, Color Color, IReadOnlyList<Point> Points, bool Dashed = false, bool Markers = true, string? Tag = null);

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

    /// <summary>
    /// The x positions to label and draw grid lines at, usually the measured steps; null to
    /// label every <see cref="XStep"/>.
    /// </summary>
    public IReadOnlyList<double>? XTicks { get; init; }

    /// <summary>A horizontal guide line, for example the target value; null for none.</summary>
    public double? Reference { get; init; }

    /// <summary>Number format of the labels on the vertical axis.</summary>
    public string YFormat { get; init; } = "0";

    /// <summary>Text in the top left corner of the plot, for example an average.</summary>
    public string Annotation { get; init; } = "";

    public static ChartData Empty { get; } = new();
}

/// <summary>A line chart in the style of calibration software: dark plot, grid, legend and end tags.</summary>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<ChartData?> DataProperty =
        AvaloniaProperty.Register<LineChart, ChartData?>(nameof(Data));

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
        const double left = 44, right = 22, top = 22, bottom = 22;
        var plot = new Rect(left, top, Math.Max(10, Bounds.Width - left - right), Math.Max(10, Bounds.Height - top - bottom));
        var xSpan = data.XMax - data.XMin;
        var ySpan = data.YMax - data.YMin;
        if (xSpan <= 0 || ySpan <= 0) return;

        double MapX(double x) => plot.Left + (x - data.XMin) / xSpan * plot.Width;
        double MapY(double y) => plot.Bottom - (y - data.YMin) / ySpan * plot.Height;

        context.DrawRectangle(ChartTheme.PlotBrush, null, plot);
        if (data.Lines.All(l => l.Points.Count == 0))
        {
            ChartTheme.DrawEmpty(context, plot);
            return;
        }
        var grid = new Pen(ChartTheme.GridBrush, 1);

        // Vertical grid and x labels; labels that would run into the previous one are skipped.
        var ticks = data.XTicks ?? Steps(data.XMin, data.XMax, data.XStep);
        var lastLabelRight = double.NegativeInfinity;
        foreach (var x in ticks)
        {
            if (x < data.XMin - xSpan * 1e-9 || x > data.XMax + xSpan * 1e-9) continue;
            var px = Math.Round(MapX(x)) + 0.5;
            context.DrawLine(grid, new Point(px, plot.Top), new Point(px, plot.Bottom));
            var text = ChartTheme.Format(x.ToString("0.#", CultureInfo.InvariantCulture), 10);
            var lx = px - text.Width / 2;
            if (lx > lastLabelRight + 3)
            {
                context.DrawText(text, new Point(lx, plot.Bottom + 4));
                lastLabelRight = lx + text.Width;
            }
        }
        foreach (var y in Steps(data.YMin, data.YMax, data.YStep))
        {
            var py = Math.Round(MapY(y)) + 0.5;
            context.DrawLine(grid, new Point(plot.Left, py), new Point(plot.Right, py));
            var text = ChartTheme.Format(y.ToString(data.YFormat, CultureInfo.InvariantCulture), 10);
            context.DrawText(text, new Point(plot.Left - 6 - text.Width, py - text.Height / 2));
        }
        context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), plot);

        if (data.Reference is { } reference && reference >= data.YMin && reference <= data.YMax)
        {
            var py = Math.Round(MapY(reference)) + 0.5;
            context.DrawLine(new Pen(ChartTheme.ReferenceBrush, 1, new DashStyle([4, 4], 0)), new Point(plot.Left, py), new Point(plot.Right, py));
        }

        using (context.PushClip(plot.Inflate(4)))
        {
            foreach (var line in data.Lines)
            {
                var brush = new SolidColorBrush(line.Color);
                var pen = new Pen(brush, line.Dashed ? 1.5 : 2, line.Dashed ? new DashStyle([5, 4], 0) : null, PenLineCap.Round, PenLineJoin.Round);
                var points = Mapped(line);
                if (points.Count > 1)
                {
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open())
                    {
                        g.BeginFigure(points[0], false);
                        for (var i = 1; i < points.Count; i++) g.LineTo(points[i]);
                        g.EndFigure(false);
                    }
                    context.DrawGeometry(null, pen, geometry);
                }
                if (line.Markers)
                {
                    var outline = new Pen(ChartTheme.PlotBrush, 1);
                    foreach (var point in points) context.DrawEllipse(brush, outline, point, 3.2, 3.2);
                }
            }
        }

        // Tags such as R, G and B after the last point of each line.
        foreach (var line in data.Lines)
        {
            if (line.Tag is null) continue;
            var points = Mapped(line);
            if (points.Count == 0) continue;
            var last = points[^1];
            var text = ChartTheme.Format(line.Tag, 11, new SolidColorBrush(line.Color), bold: true);
            context.DrawText(text, new Point(Math.Min(last.X + 5, Bounds.Width - text.Width), Math.Clamp(last.Y, plot.Top, plot.Bottom) - text.Height / 2));
        }

        // Legend, right aligned above the plot.
        var cursor = plot.Right;
        foreach (var line in data.Lines.Reverse())
        {
            var text = ChartTheme.Format(line.Name, 11);
            cursor -= text.Width;
            context.DrawText(text, new Point(cursor, 3));
            cursor -= 20;
            var brush = new SolidColorBrush(line.Color);
            context.DrawLine(new Pen(brush, 2, line.Dashed ? new DashStyle([3, 3], 0) : null), new Point(cursor, 11), new Point(cursor + 14, 11));
            cursor -= 14;
        }
        if (data.Annotation.Length > 0)
        {
            context.DrawText(ChartTheme.Format(data.Annotation, 11, ChartTheme.TextBrush), new Point(plot.Left, 3));
        }

        List<Point> Mapped(ChartLine line) => line.Points
            .Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))
            .Select(p => new Point(MapX(p.X), MapY(Math.Clamp(p.Y, data.YMin - ySpan, data.YMax + ySpan))))
            .ToList();
    }

    private static IEnumerable<double> Steps(double min, double max, double step)
    {
        if (!(step > 0)) yield break;
        var count = (int)Math.Floor((max - min) / step + 1e-9);
        for (var i = 0; i <= count; i++) yield return min + i * step;
    }
}
