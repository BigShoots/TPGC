using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>One patch on the chromaticity chart: where it should be and where it measured.</summary>
public sealed record CiePoint(string Name, double TargetX, double TargetY, double? MeasuredX, double? MeasuredY, Color Color);

/// <summary>What the chromaticity chart shows.</summary>
public sealed record CieChartData
{
    /// <summary>Corners of the target gamut (red, green, blue), in CIE 1931 xy.</summary>
    public IReadOnlyList<Point> Gamut { get; init; } = [];

    public string GamutName { get; init; } = "";
    public Point? WhitePoint { get; init; }
    public IReadOnlyList<CiePoint> Points { get; init; } = [];
}

/// <summary>CIE 1931 xy chromaticity chart with the spectral locus, a gamut, targets and readings.</summary>
public sealed class CieChart : Control
{
    public static readonly StyledProperty<CieChartData?> DataProperty =
        AvaloniaProperty.Register<CieChart, CieChartData?>(nameof(Data));

    // CIE 1931 2 degree spectral locus, 380 to 700 nm.
    private static readonly Point[] Locus =
    [
        new(0.1741, 0.0050), new(0.1738, 0.0049), new(0.1733, 0.0048), new(0.1726, 0.0048), new(0.1714, 0.0051),
        new(0.1689, 0.0069), new(0.1644, 0.0109), new(0.1566, 0.0177), new(0.1440, 0.0297), new(0.1241, 0.0578),
        new(0.1096, 0.0868), new(0.0913, 0.1327), new(0.0687, 0.2007), new(0.0454, 0.2950), new(0.0235, 0.4127),
        new(0.0082, 0.5384), new(0.0039, 0.6548), new(0.0139, 0.7502), new(0.0389, 0.8120), new(0.0743, 0.8338),
        new(0.1142, 0.8262), new(0.1547, 0.8059), new(0.1929, 0.7816), new(0.2296, 0.7543), new(0.2658, 0.7243),
        new(0.3016, 0.6923), new(0.3373, 0.6589), new(0.3731, 0.6245), new(0.4087, 0.5896), new(0.4441, 0.5547),
        new(0.4788, 0.5202), new(0.5125, 0.4866), new(0.5448, 0.4544), new(0.5752, 0.4242), new(0.6029, 0.3965),
        new(0.6270, 0.3725), new(0.6658, 0.3340), new(0.6915, 0.3083), new(0.7079, 0.2920), new(0.7190, 0.2809),
        new(0.7260, 0.2740), new(0.7300, 0.2700), new(0.7334, 0.2666), new(0.7347, 0.2653),
    ];

    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#333337"));
    private static readonly IBrush LabelBrush = new SolidColorBrush(Color.Parse("#9A9A9A"));
    private static readonly IPen LocusPen = new Pen(new SolidColorBrush(Color.Parse("#B0B0B0")), 1.5);
    private static readonly IPen GamutPen = new Pen(new SolidColorBrush(Color.Parse("#D0D0D0")), 1, new DashStyle([4, 3], 0));
    private static readonly IBrush LocusFill = new SolidColorBrush(Color.Parse("#2A2A2E"));
    private static readonly Typeface LabelFace = new("Inter");

    static CieChart()
    {
        AffectsRender<CieChart>(DataProperty);
    }

    public CieChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var data = Data ?? new CieChartData();
        const double left = 36, bottom = 22, top = 22, right = 8;
        const double xMax = 0.8, yMax = 0.9;
        var plotW = Math.Max(10, Bounds.Width - left - right);
        var plotH = Math.Max(10, Bounds.Height - top - bottom);
        // Keep x and y on the same scale so the diagram is not stretched.
        var scale = Math.Min(plotW / xMax, plotH / yMax);
        var originX = left;
        var originY = top + yMax * scale;
        Point Map(double x, double y) => new(originX + x * scale, originY - y * scale);

        for (var v = 0.0; v <= 0.8001; v += 0.1)
        {
            context.DrawLine(new Pen(GridBrush, 1), Map(v, 0), Map(v, yMax));
            Label(context, v.ToString("0.0", CultureInfo.InvariantCulture), Map(v, 0) + new Point(-8, 4));
        }
        for (var v = 0.0; v <= 0.9001; v += 0.1)
        {
            context.DrawLine(new Pen(GridBrush, 1), Map(0, v), Map(xMax, v));
            Label(context, v.ToString("0.0", CultureInfo.InvariantCulture), Map(0, v) + new Point(-30, -7));
        }

        var locus = new StreamGeometry();
        using (var g = locus.Open())
        {
            g.BeginFigure(Map(Locus[0].X, Locus[0].Y), true);
            for (var i = 1; i < Locus.Length; i++) g.LineTo(Map(Locus[i].X, Locus[i].Y));
            g.EndFigure(true);
        }
        context.DrawGeometry(LocusFill, LocusPen, locus);

        if (data.Gamut.Count >= 3)
        {
            var gamut = new StreamGeometry();
            using (var g = gamut.Open())
            {
                g.BeginFigure(Map(data.Gamut[0].X, data.Gamut[0].Y), false);
                for (var i = 1; i < data.Gamut.Count; i++) g.LineTo(Map(data.Gamut[i].X, data.Gamut[i].Y));
                g.EndFigure(true);
            }
            context.DrawGeometry(null, GamutPen, gamut);
            if (data.GamutName.Length > 0) Label(context, data.GamutName, Map(0.45, 0.85));
        }
        if (data.WhitePoint is { } white)
        {
            var w = Map(white.X, white.Y);
            context.DrawLine(GamutPen, w + new Point(-5, 0), w + new Point(5, 0));
            context.DrawLine(GamutPen, w + new Point(0, -5), w + new Point(0, 5));
        }

        foreach (var point in data.Points)
        {
            var target = Map(point.TargetX, point.TargetY);
            var brush = new SolidColorBrush(point.Color);
            context.DrawRectangle(null, new Pen(brush, 1.5), new Rect(target.X - 4, target.Y - 4, 8, 8));
            if (point.MeasuredX is { } mx && point.MeasuredY is { } my)
            {
                var measured = Map(mx, my);
                context.DrawLine(new Pen(brush, 1), target, measured);
                context.DrawEllipse(brush, new Pen(Brushes.Black, 0.8), measured, 3.5, 3.5);
            }
        }

        Label(context, "□ target   ● measured", new Point(left + plotW - 150, top - 18));
    }

    private static void Label(DrawingContext context, string text, Point at)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 11, LabelBrush);
        context.DrawText(formatted, at);
    }
}
