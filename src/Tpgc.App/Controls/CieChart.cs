using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using Tpgc.Core.Color;

namespace Tpgc.App.Controls;

/// <summary>One patch on the chromaticity chart: where it should be and where it measured.</summary>
/// <param name="TargetLuminance">Luminance the patch should have, cd/m²; null when unknown.</param>
/// <param name="MeasuredLuminance">Luminance measured, cd/m²; null when not measured.</param>
public sealed record CiePoint(string Name, double TargetX, double TargetY, double? MeasuredX, double? MeasuredY, Color Color,
    double? TargetLuminance = null, double? MeasuredLuminance = null);

/// <summary>What the chromaticity chart shows.</summary>
public sealed record CieChartData
{
    /// <summary>Corners of the target gamut (red, green, blue), in CIE 1931 xy.</summary>
    public IReadOnlyList<Point> Gamut { get; init; } = [];

    public string GamutName { get; init; } = "";
    public Point? WhitePoint { get; init; }
    public IReadOnlyList<CiePoint> Points { get; init; } = [];

    /// <summary>The measured red, green and blue primaries, when the series has them, for the measured gamut outline.</summary>
    public IReadOnlyList<Point> MeasuredGamut { get; init; } = [];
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
    private static readonly IPen GamutPen = new Pen(new SolidColorBrush(Color.Parse("#E8E8E8")), 1.2, new DashStyle([5, 3], 0));
    private static readonly IPen WhitePen = new Pen(new SolidColorBrush(Color.Parse("#E8E8E8")), 1);

    private WriteableBitmap? _fill;
    private Size _fillSize;

    /// <summary>The name of the patch in focus, ringed in the accent colour. Null for none.</summary>
    public static readonly StyledProperty<string?> FocusNameProperty =
        AvaloniaProperty.Register<CieChart, string?>(nameof(FocusName));

    /// <summary>Draw the target squares, also for patches not measured yet.</summary>
    public static readonly StyledProperty<bool> ShowTargetsProperty =
        AvaloniaProperty.Register<CieChart, bool>(nameof(ShowTargets), true);

    /// <summary>Draw the target gamut triangle (dashed, with R, G and B labels) and the measured gamut outline.</summary>
    public static readonly StyledProperty<bool> ShowGamutProperty =
        AvaloniaProperty.Register<CieChart, bool>(nameof(ShowGamut), true);

    /// <summary>Draw the spectral locus and its colour fill.</summary>
    public static readonly StyledProperty<bool> ShowLocusProperty =
        AvaloniaProperty.Register<CieChart, bool>(nameof(ShowLocus), true);

    static CieChart()
    {
        AffectsRender<CieChart>(DataProperty, FocusNameProperty, ShowTargetsProperty, ShowGamutProperty, ShowLocusProperty);
    }

    public CieChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public string? FocusName
    {
        get => GetValue(FocusNameProperty);
        set => SetValue(FocusNameProperty, value);
    }

    public bool ShowTargets
    {
        get => GetValue(ShowTargetsProperty);
        set => SetValue(ShowTargetsProperty, value);
    }

    public bool ShowGamut
    {
        get => GetValue(ShowGamutProperty);
        set => SetValue(ShowGamutProperty, value);
    }

    public bool ShowLocus
    {
        get => GetValue(ShowLocusProperty);
        set => SetValue(ShowLocusProperty, value);
    }

    /// <summary>Raised with the name of the patch under a left click.</summary>
    public event EventHandler<string>? PointClicked;

    private Point? _pointer;
    private Func<double, double, Point>? _map;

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

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Hit(e.GetPosition(this)) is not { } hit) return;
        e.Handled = true;
        PointClicked?.Invoke(this, hit.Name);
    }

    /// <summary>The patch whose measured dot (or, when shown, target square) is nearest the pointer, within 12 pixels.</summary>
    private CiePoint? Hit(Point pointer)
    {
        if (_map is not { } map || Data is not { } data) return null;
        CiePoint? best = null;
        var bestDistance = 12.0;
        foreach (var point in data.Points)
        {
            var candidates = new List<Point>();
            if (point.MeasuredX is { } mx && point.MeasuredY is { } my) candidates.Add(map(mx, my));
            if (ShowTargets || candidates.Count == 0) candidates.Add(map(point.TargetX, point.TargetY));
            foreach (var c in candidates)
            {
                var d = Math.Sqrt((c.X - pointer.X) * (c.X - pointer.X) + (c.Y - pointer.Y) * (c.Y - pointer.Y));
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = point;
                }
            }
        }
        return best;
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
        _map = Map;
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
        if (ShowLocus)
        {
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
        }
        context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), plot);

        if (ShowGamut && data.Gamut.Count >= 3)
        {
            context.DrawGeometry(null, GamutPen, Polygon(data.Gamut, Map));
            string[] names = ["R", "G", "B"];
            for (var i = 0; i < Math.Min(3, data.Gamut.Count); i++)
            {
                var corner = Map(data.Gamut[i].X, data.Gamut[i].Y);
                var label = ChartTheme.Format(names[i], 11, ChartTheme.TextBrush, bold: true);
                var offset = i switch { 0 => new Point(8, -label.Height / 2), 1 => new Point(-label.Width / 2, -label.Height - 6), _ => new Point(-label.Width - 8, 0) };
                context.DrawText(label, corner + offset);
            }
            if (data.MeasuredGamut.Count >= 3)
            {
                context.DrawGeometry(null, MeasuredGamutPen, Polygon(data.MeasuredGamut, Map));
            }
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
            if (ShowTargets)
            {
                context.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(target.X - 4.5, target.Y - 4.5, 9, 9));
                context.DrawRectangle(null, new Pen(brush, 1.5), new Rect(target.X - 4.5, target.Y - 4.5, 9, 9));
            }
            if (point.MeasuredX is { } mx && point.MeasuredY is { } my)
            {
                var measured = Map(mx, my);
                if (ShowTargets) context.DrawLine(new Pen(Brushes.White, 1), target, measured);
                context.DrawEllipse(brush, outline, measured, 4, 4);
            }
        }

        // Chart focus: an accent ring on the selected patch.
        if (FocusName is { } focusName && data.Points.FirstOrDefault(p => p.Name == focusName) is { } focused)
        {
            var at = focused.MeasuredX is { } fx && focused.MeasuredY is { } fy ? Map(fx, fy) : Map(focused.TargetX, focused.TargetY);
            context.DrawEllipse(null, new Pen(ChartTheme.AccentBrush, 2), at, 9, 9);
        }

        var legend = ChartTheme.Format(ShowTargets ? "□ target   ● measured" : "● measured", 11);
        context.DrawText(legend, new Point(plot.Right - legend.Width - 6, plot.Top + 6));
        context.DrawText(ChartTheme.Format("CIE 1931 xy", 11), new Point(left, 3));

        if (_pointer is { } pointer && Hit(pointer) is { } hover) DrawTooltip(context, hover, pointer, plot);
    }

    private static readonly IPen MeasuredGamutPen = new Pen(new SolidColorBrush(Color.Parse("#E2C08D")), 1.2);

    private static StreamGeometry Polygon(IReadOnlyList<Point> corners, Func<double, double, Point> map)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        g.BeginFigure(map(corners[0].X, corners[0].Y), false);
        for (var i = 1; i < corners.Count; i++) g.LineTo(map(corners[i].X, corners[i].Y));
        g.EndFigure(true);
        return geometry;
    }

    /// <summary>Name, target and measured chromaticity, their difference and the luminance error of a patch.</summary>
    private static void DrawTooltip(DrawingContext context, CiePoint p, Point pointer, Rect plot)
    {
        static string F(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        var lines = new List<string> { $"Target    x {F(p.TargetX, "0.0000")}  y {F(p.TargetY, "0.0000")}" };
        if (p.MeasuredX is { } mx && p.MeasuredY is { } my)
        {
            lines.Add($"Measured  x {F(mx, "0.0000")}  y {F(my, "0.0000")}");
            lines.Add($"Δx {F(mx - p.TargetX, "+0.0000;-0.0000")}   Δy {F(my - p.TargetY, "+0.0000;-0.0000")}");
        }
        else
        {
            lines.Add("Not measured");
        }
        if (p.TargetLuminance is { } ty) lines.Add($"Target Y {F(ty, "0.000")} cd/m²");
        if (p.MeasuredLuminance is { } y) lines.Add($"Measured Y {F(y, "0.000")} cd/m²");
        if (p.TargetLuminance is { } t && t > 0 && p.MeasuredLuminance is { } m)
            lines.Add($"ΔY {F(m - t, "+0.000;-0.000")} cd/m² ({F((m - t) / t * 100, "+0.0;-0.0")} %)");

        var title = ChartTheme.Format(p.Name, 11, ChartTheme.TextBrush, bold: true);
        var texts = lines.Select(l => ChartTheme.Format(l, 11, ChartTheme.TextBrush)).ToList();
        var width = Math.Max(title.Width, texts.Max(t => t.Width)) + 16;
        var height = title.Height + texts.Sum(t => t.Height) + 10;
        var bx = pointer.X + 14 + width > plot.Right ? pointer.X - 14 - width : pointer.X + 14;
        var by = Math.Clamp(pointer.Y - height / 2, plot.Top, Math.Max(plot.Top, plot.Bottom - height));
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#202122")), new Pen(ChartTheme.AxisBrush, 1), new Rect(bx, by, width, height), 4, 4);
        context.DrawText(title, new Point(bx + 8, by + 4));
        var cursor = by + 4 + title.Height + 2;
        foreach (var text in texts)
        {
            context.DrawText(text, new Point(bx + 8, cursor));
            cursor += text.Height;
        }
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
