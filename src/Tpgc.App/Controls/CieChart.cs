using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using Tpgc.Core.Color;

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

    private static readonly IPen LocusPen = new Pen(new SolidColorBrush(Color.Parse("#8A8A8A")), 1.2);
    private static readonly IPen GamutPen = new Pen(new SolidColorBrush(Color.Parse("#E8E8E8")), 1.2);
    private static readonly IPen WhitePen = new Pen(new SolidColorBrush(Color.Parse("#E8E8E8")), 1);

    private WriteableBitmap? _fill;
    private Size _fillSize;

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
        var originX = left + Math.Max(0, (plotW - xMax * scale) / 2);
        var originY = top + yMax * scale;
        Point Map(double x, double y) => new(originX + x * scale, originY - y * scale);
        var plot = new Rect(Map(0, yMax), Map(xMax, 0));

        context.DrawRectangle(ChartTheme.PlotBrush, null, plot);
        var grid = new Pen(ChartTheme.GridBrush, 1);
        for (var i = 0; i <= 8; i++)
        {
            var v = i / 10.0;
            context.DrawLine(grid, Map(v, 0), Map(v, yMax));
            var text = ChartTheme.Format(v.ToString("0.0", CultureInfo.InvariantCulture), 10);
            context.DrawText(text, Map(v, 0) + new Point(-text.Width / 2, 4));
        }
        for (var i = 0; i <= 9; i++)
        {
            var v = i / 10.0;
            context.DrawLine(grid, Map(0, v), Map(xMax, v));
            var text = ChartTheme.Format(v.ToString("0.0", CultureInfo.InvariantCulture), 10);
            context.DrawText(text, Map(0, v) + new Point(-text.Width - 6, -text.Height / 2));
        }

        // The horseshoe filled with the colours it stands for, dimmed so the marks stay readable.
        var fill = Fill(plot.Size, scale);
        // The bitmap holds device pixels; map all of it onto the plot.
        if (fill is not null) context.DrawImage(fill, new Rect(fill.Size), plot);

        var locus = new StreamGeometry();
        using (var g = locus.Open())
        {
            g.BeginFigure(Map(Locus[0].X, Locus[0].Y), true);
            for (var i = 1; i < Locus.Length; i++) g.LineTo(Map(Locus[i].X, Locus[i].Y));
            g.EndFigure(true);
        }
        context.DrawGeometry(null, LocusPen, locus);
        context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), plot);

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
            if (data.GamutName.Length > 0)
            {
                context.DrawText(ChartTheme.Format(data.GamutName, 11, ChartTheme.TextBrush), Map(0.45, 0.86));
            }
        }
        if (data.WhitePoint is { } white)
        {
            var w = Map(white.X, white.Y);
            context.DrawLine(WhitePen, w + new Point(-6, 0), w + new Point(6, 0));
            context.DrawLine(WhitePen, w + new Point(0, -6), w + new Point(0, 6));
        }

        var outline = new Pen(Brushes.Black, 1);
        foreach (var point in data.Points)
        {
            var target = Map(point.TargetX, point.TargetY);
            var brush = new SolidColorBrush(point.Color);
            context.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(target.X - 4.5, target.Y - 4.5, 9, 9));
            context.DrawRectangle(null, new Pen(brush, 1.5), new Rect(target.X - 4.5, target.Y - 4.5, 9, 9));
            if (point.MeasuredX is { } mx && point.MeasuredY is { } my)
            {
                var measured = Map(mx, my);
                context.DrawLine(new Pen(Brushes.White, 1), target, measured);
                context.DrawEllipse(brush, outline, measured, 4, 4);
            }
        }

        var legend = ChartTheme.Format("□ target   ● measured", 11);
        context.DrawText(legend, new Point(plot.Right - legend.Width - 6, plot.Top + 6));
        context.DrawText(ChartTheme.Format("CIE 1931 xy", 11), new Point(left, 3));
    }

    /// <summary>The coloured horseshoe as a bitmap the size of the plot, made again only when the size changes.</summary>
    private WriteableBitmap? Fill(Size size, double scale)
    {
        if (size.Width < 4 || size.Height < 4) return null;
        if (_fill is not null && _fillSize == size) return _fill;
        var dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var w = (int)Math.Ceiling(size.Width * dpi);
        var h = (int)Math.Ceiling(size.Height * dpi);
        var pixels = new int[w * h];
        var s = scale * dpi;
        for (var row = 0; row < h; row++)
        {
            var y = 0.9 - (row + 0.5) / s;
            if (y <= 0.001) continue;
            for (var col = 0; col < w; col++)
            {
                var x = (col + 0.5) / s;
                if (!InsideLocus(x, y)) continue;
                var rgb = RgbColorSpace.Bt709.FromXyz(new Chromaticity(x, y).ToXyz(1));
                var r = Math.Max(0, rgb.R); var g = Math.Max(0, rgb.G); var b = Math.Max(0, rgb.B);
                var peak = Math.Max(r, Math.Max(g, b));
                if (!(peak > 0)) continue;
                int Encode(double v) => (int)Math.Round(255 * 0.62 * TransferFunctions.SrgbEncodeBounded(v / peak));
                pixels[row * w + col] = unchecked((int)0xFF000000) | (Encode(r) << 16) | (Encode(g) << 8) | Encode(b);
            }
        }
        _fill?.Dispose();
        _fill = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = _fill.Lock())
        {
            for (var row = 0; row < h; row++)
            {
                Marshal.Copy(pixels, row * w, buffer.Address + row * buffer.RowBytes, w);
            }
        }
        _fillSize = size;
        return _fill;
    }

    private static bool InsideLocus(double x, double y)
    {
        var inside = false;
        for (int i = 0, j = Locus.Length - 1; i < Locus.Length; j = i++)
        {
            var a = Locus[i];
            var b = Locus[j];
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }
}
