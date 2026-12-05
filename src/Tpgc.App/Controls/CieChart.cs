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

/// <summary>
/// Chromaticity chart (CIE 1931 xy or CIE 1976 u′v′) with the spectral locus, a gamut, targets,
/// readings and optional luminance-error rings. Wheel zooms about the pointer, drag pans,
/// double-click resets; the focused patch gets a magnified inset.
/// </summary>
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

    /// <summary>The CIE 1931 2° spectral locus in xy, 380 to 700 nm.</summary>
    public static IReadOnlyList<Point> LocusPoints => Locus;

    private static IPen LocusPen => new Pen(new SolidColorBrush(ChartTheme.Locus), 1.2);
    private static IPen GamutPen => new Pen(new SolidColorBrush(ChartTheme.Gamut), 1.2, new DashStyle([5, 3], 0));
    private static IPen WhitePen => new Pen(new SolidColorBrush(ChartTheme.Gamut), 1);

    private WriteableBitmap? _fill;
    private (Size Size, string Diagram) _fillKey;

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

    /// <summary>"xy" for CIE 1931 xy, "uv" for CIE 1976 u′v′.</summary>
    public static readonly StyledProperty<string> DiagramProperty =
        AvaloniaProperty.Register<CieChart, string>(nameof(Diagram), "xy");

    /// <summary>Draw a ring around each measured dot sized and coloured by its luminance error.</summary>
    public static readonly StyledProperty<bool> LuminanceRingsProperty =
        AvaloniaProperty.Register<CieChart, bool>(nameof(LuminanceRings));

    static CieChart()
    {
        AffectsRender<CieChart>(DataProperty, FocusNameProperty, ShowTargetsProperty, ShowGamutProperty, ShowLocusProperty, DiagramProperty, LuminanceRingsProperty);
        DiagramProperty.Changed.AddClassHandler<CieChart>((chart, _) => chart.ResetView());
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

    public string Diagram
    {
        get => GetValue(DiagramProperty);
        set => SetValue(DiagramProperty, value);
    }

    public bool LuminanceRings
    {
        get => GetValue(LuminanceRingsProperty);
        set => SetValue(LuminanceRingsProperty, value);
    }

    /// <summary>Raised with the name of the patch under a left click.</summary>
    public event EventHandler<string>? PointClicked;

    private bool IsUv => Diagram == "uv";

    /// <summary>The extent of the whole diagram in its own coordinates.</summary>
    private (double A, double B) Extent => IsUv ? (0.65, 0.6) : (0.8, 0.9);

    /// <summary>CIE 1931 xy to CIE 1976 u′v′.</summary>
    public static (double U, double V) ToUv(double x, double y)
    {
        var d = -2 * x + 12 * y + 3;
        return Math.Abs(d) < 1e-12 ? (0, 0) : (4 * x / d, 9 * y / d);
    }

    /// <summary>CIE 1976 u′v′ to CIE 1931 xy.</summary>
    public static (double X, double Y) FromUv(double u, double v)
    {
        var d = 6 * u - 16 * v + 12;
        return Math.Abs(d) < 1e-12 ? (0, 0) : (9 * u / d, 4 * v / d);
    }

    private (double A, double B) ToDiagram(double x, double y) => IsUv ? ToUv(x, y) : (x, y);

    // View: zoom about a centre in diagram coordinates. Zoom 1 shows the whole diagram.
    private double _zoom = 1;
    private (double A, double B)? _center;
    private Point? _pointer;
    private Point? _panFrom;
    private (double A, double B) _panCenter;
    private Func<double, double, Point>? _map;
    private double _scale;
    private Rect _plot;

    private void ResetView()
    {
        _zoom = 1;
        _center = null;
        InvalidateVisual();
    }

    private (double A, double B) Center => _center ?? (Extent.A / 2, Extent.B / 2);

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_panFrom is { } from && _scale > 0)
        {
            _center = (_panCenter.A - (at.X - from.X) / _scale, _panCenter.B + (at.Y - from.Y) / _scale);
        }
        _pointer = at;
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
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            ResetView();
            return;
        }
        if (Hit(e.GetPosition(this)) is { } hit)
        {
            e.Handled = true;
            PointClicked?.Invoke(this, hit.Name);
            return;
        }
        if (!_plot.Contains(point.Position)) return;
        e.Handled = true;
        _panFrom = point.Position;
        _panCenter = Center;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panFrom is null) return;
        _panFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_scale <= 0 || !_plot.Contains(e.GetPosition(this))) return;
        e.Handled = true;
        var at = e.GetPosition(this);
        // Keep the diagram point under the pointer where it is.
        var a = Center.A + (at.X - _plot.Center.X) / _scale;
        var b = Center.B - (at.Y - _plot.Center.Y) / _scale;
        var next = Math.Clamp(_zoom * Math.Pow(1.25, e.Delta.Y), 1, 60);
        var ratio = _zoom / next;
        _zoom = next;
        if (_zoom <= 1.0001)
        {
            ResetView();
            return;
        }
        _center = (a - (a - Center.A) * ratio, b - (b - Center.B) * ratio);
        InvalidateVisual();
    }

    /// <summary>The patch whose measured dot (or, when shown, target square) is nearest the pointer, within 12 pixels.</summary>
    private CiePoint? Hit(Point pointer)
    {
        if (_map is not { } map || Data is not { } data || !_plot.Contains(pointer)) return null;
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

    /// <summary>A round grid step that gives about <paramref name="lines"/> lines across the range.</summary>
    private static double GridStep(double range, int lines)
    {
        var raw = range / lines;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var n = raw / magnitude;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * magnitude;
    }

    public override void Render(DrawingContext context)
    {
        var data = Data ?? new CieChartData();
        const double left = 40, bottom = 22, top = 22, right = 8;
        var plot = new Rect(left, top, Math.Max(10, Bounds.Width - left - right), Math.Max(10, Bounds.Height - top - bottom));
        _plot = plot;
        var (extA, extB) = Extent;
        // Keep both axes on the same scale so the diagram is not stretched.
        var baseScale = Math.Min(plot.Width / extA, plot.Height / extB);
        var scale = baseScale * _zoom;
        _scale = scale;
        var center = Center;
        Point MapDiagram(double a, double b) => new(plot.Center.X + (a - center.A) * scale, plot.Center.Y - (b - center.B) * scale);
        Point Map(double x, double y)
        {
            var (a, b) = ToDiagram(x, y);
            return MapDiagram(a, b);
        }
        _map = Map;

        context.DrawRectangle(ChartTheme.PlotBrush, null, plot);
        var minA = center.A - plot.Width / 2 / scale;
        var maxA = center.A + plot.Width / 2 / scale;
        var minB = center.B - plot.Height / 2 / scale;
        var maxB = center.B + plot.Height / 2 / scale;
        var grid = new Pen(ChartTheme.GridBrush, 1);
        var step = GridStep(Math.Max(maxA - minA, maxB - minB), 9);
        var format = step >= 0.1 ? "0.0" : step >= 0.01 ? "0.00" : step >= 0.001 ? "0.000" : "0.0000";
        using (context.PushClip(new Rect(plot.X - left, plot.Y - 8, plot.Width + left, plot.Height + bottom + 8)))
        {
            for (var v = Math.Max(0, Math.Ceiling(minA / step) * step); v <= maxA + 1e-9; v += step)
            {
                if (Math.Abs(v) < step * 1e-6) v = 0;
                var x = MapDiagram(v, 0).X;
                context.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
                var text = ChartTheme.Format(v.ToString(format, CultureInfo.InvariantCulture), 10);
                context.DrawText(text, new Point(x - text.Width / 2, plot.Bottom + 4));
            }
            for (var v = Math.Max(0, Math.Ceiling(minB / step) * step); v <= maxB + 1e-9; v += step)
            {
                if (Math.Abs(v) < step * 1e-6) v = 0;
                var y = MapDiagram(0, v).Y;
                context.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                var text = ChartTheme.Format(v.ToString(format, CultureInfo.InvariantCulture), 10);
                context.DrawText(text, new Point(plot.Left - text.Width - 6, y - text.Height / 2));
            }
        }

        using (context.PushClip(plot))
        {
            // The horseshoe filled with the colours it stands for, dimmed so the marks stay readable.
            if (ShowLocus)
            {
                var extentRect = new Rect(MapDiagram(0, extB), MapDiagram(extA, 0));
                var fill = Fill(new Size(extA * baseScale, extB * baseScale), baseScale);
                if (fill is not null) context.DrawImage(fill, new Rect(fill.Size), extentRect);
                var locus = new StreamGeometry();
                using (var g = locus.Open())
                {
                    g.BeginFigure(Map(Locus[0].X, Locus[0].Y), true);
                    for (var i = 1; i < Locus.Length; i++) g.LineTo(Map(Locus[i].X, Locus[i].Y));
                    g.EndFigure(true);
                }
                context.DrawGeometry(null, LocusPen, locus);
            }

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
            }
            if (data.WhitePoint is { } white)
            {
                var w = Map(white.X, white.Y);
                context.DrawLine(WhitePen, w + new Point(-6, 0), w + new Point(6, 0));
                context.DrawLine(WhitePen, w + new Point(0, -6), w + new Point(0, 6));
            }

            DrawMarks(context, data, Map, 1);

            // Chart focus: an accent ring on the selected patch.
            if (FocusName is { } focusName && data.Points.FirstOrDefault(p => p.Name == focusName) is { } focused)
            {
                var at = focused.MeasuredX is { } fx && focused.MeasuredY is { } fy ? Map(fx, fy) : Map(focused.TargetX, focused.TargetY);
                context.DrawEllipse(null, new Pen(ChartTheme.AccentBrush, 2), at, 9, 9);
            }
        }
        context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), plot);

        var legend = ChartTheme.Format(ShowTargets ? "□ target   ● measured" : "● measured", 11);
        context.DrawText(legend, new Point(plot.Right - legend.Width - 6, plot.Top + 6));
        var title = IsUv ? "u′  v′" : "x  y";
        if (_zoom > 1.001) title = $"{_zoom.ToString("0.0", CultureInfo.InvariantCulture)}× · wheel zoom · drag pan · dbl-click reset";
        context.DrawText(ChartTheme.Format(title, 11, ChartTheme.LabelBrush), new Point(left, 3));
        var corner2 = (ShowGamut && data.GamutName.Length > 0 ? data.GamutName + "   " : "") + (LuminanceRings ? "Ring = |ΔY|%" : "Chroma only");
        var cornerText = ChartTheme.Format(corner2, 10, ChartTheme.LabelBrush);
        context.DrawText(cornerText, new Point(plot.Left + 6, plot.Bottom - cornerText.Height - 4));

        DrawInset(context, data, plot);

        if (_pointer is { } pointer && _panFrom is null && Hit(pointer) is { } hover) DrawTooltip(context, hover, pointer, plot);
    }

    /// <summary>Target squares, target-to-measured lines, measured dots and the ΔY rings.</summary>
    private void DrawMarks(DrawingContext context, CieChartData data, Func<double, double, Point> map, double size)
    {
        var outline = new Pen(Brushes.Black, 1);
        foreach (var point in data.Points)
        {
            var target = map(point.TargetX, point.TargetY);
            var brush = new SolidColorBrush(point.Color);
            var half = 4.5 * size;
            if (ShowTargets)
            {
                context.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(target.X - half, target.Y - half, half * 2, half * 2));
                context.DrawRectangle(null, new Pen(brush, 1.5), new Rect(target.X - half, target.Y - half, half * 2, half * 2));
            }
            if (point.MeasuredX is not { } mx || point.MeasuredY is not { } my) continue;
            var measured = map(mx, my);
            if (ShowTargets) context.DrawLine(new Pen(Brushes.White, 1, new DashStyle([3, 2], 0)), target, measured);
            if (LuminanceRings && point.TargetLuminance is { } t && t > 0 && point.MeasuredLuminance is { } m)
            {
                var percent = (m - t) / t * 100;
                var magnitude = Math.Abs(percent);
                var ring = magnitude < 1 ? Color.Parse("#4CAF50") : magnitude < 3 ? Color.Parse("#FF9800") : Color.Parse("#F44336");
                var radius = (6 + Math.Min(magnitude, 10) * 1.2) * size;
                context.DrawEllipse(null, new Pen(new SolidColorBrush(ring), 1.6), measured, radius, radius);
                if (magnitude >= 1)
                {
                    var arrow = ChartTheme.Format(percent > 0 ? "▲" : "▼", 8, new SolidColorBrush(ring));
                    context.DrawText(arrow, new Point(measured.X + radius * 0.75, measured.Y - radius * 0.75 - arrow.Height / 2));
                }
            }
            context.DrawEllipse(brush, outline, measured, 4 * size, 4 * size);
        }
    }

    /// <summary>A magnified view of the focused patch: its target, its reading and the miss between them.</summary>
    private void DrawInset(DrawingContext context, CieChartData data, Rect plot)
    {
        if (FocusName is not { } name || data.Points.FirstOrDefault(p => p.Name == name) is not { } focus) return;
        if (focus.MeasuredX is not { } mx || focus.MeasuredY is not { } my) return;
        var side = Math.Min(150, Math.Min(plot.Width, plot.Height) * 0.32);
        if (side < 80) return;
        var box = new Rect(plot.Right - side - 8, plot.Top + 26, side, side);
        var (ta, tb) = ToDiagram(focus.TargetX, focus.TargetY);
        var (ma, mb) = ToDiagram(mx, my);
        var span = Math.Max(0.004, Math.Max(Math.Abs(ma - ta), Math.Abs(mb - tb)) * 2.6);
        var ca = (ta + ma) / 2;
        var cb = (tb + mb) / 2;
        var s = side / span;
        Point MapInset(double x, double y)
        {
            var (a, b) = ToDiagram(x, y);
            return new Point(box.Center.X + (a - ca) * s, box.Center.Y - (b - cb) * s);
        }
        context.DrawRectangle(ChartTheme.TooltipBrush, new Pen(ChartTheme.AxisBrush, 1), box, 4, 4);
        using (context.PushClip(box))
        {
            var only = data with { Points = [focus] };
            DrawMarks(context, only, MapInset, 1.4);
        }
        var label = ChartTheme.Format($"{focus.Name}  ±{(span / 2).ToString("0.000", CultureInfo.InvariantCulture)}", 10, ChartTheme.LabelBrush);
        context.DrawText(label, new Point(box.Left + 5, box.Bottom - label.Height - 3));
    }

    private static IPen MeasuredGamutPen => new Pen(new SolidColorBrush(ChartTheme.MeasuredGamut), 1.2);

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
            var (tu, tv) = ToUv(p.TargetX, p.TargetY);
            var (mu, mv) = ToUv(mx, my);
            lines.Add($"Δu′v′ {F(Math.Sqrt((mu - tu) * (mu - tu) + (mv - tv) * (mv - tv)), "0.0000")}");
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
        context.DrawRectangle(ChartTheme.TooltipBrush, new Pen(ChartTheme.AxisBrush, 1), new Rect(bx, by, width, height), 4, 4);
        context.DrawText(title, new Point(bx + 8, by + 4));
        var cursor = by + 4 + title.Height + 2;
        foreach (var text in texts)
        {
            context.DrawText(text, new Point(bx + 8, cursor));
            cursor += text.Height;
        }
    }

    /// <summary>
    /// The coloured horseshoe over the whole diagram extent at twice the device resolution, made
    /// again only when the size or the diagram changes; zoomed views draw part of it.
    /// </summary>
    private WriteableBitmap? Fill(Size size, double scale)
    {
        if (size.Width < 4 || size.Height < 4) return null;
        if (_fill is not null && _fillKey == (size, Diagram)) return _fill;
        var dpi = (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * 2;
        var w = (int)Math.Ceiling(size.Width * dpi);
        var h = (int)Math.Ceiling(size.Height * dpi);
        var pixels = new int[w * h];
        var s = scale * dpi;
        var extB = Extent.B;
        var uv = IsUv;
        System.Threading.Tasks.Parallel.For(0, h, row =>
        {
            var b = extB - (row + 0.5) / s;
            if (b <= 0.001) return;
            for (var col = 0; col < w; col++)
            {
                var a = (col + 0.5) / s;
                var (x, y) = uv ? FromUv(a, b) : (a, b);
                if (y <= 0.001 || !InsideLocus(x, y)) continue;
                var rgb = RgbColorSpace.Bt709.FromXyz(new Chromaticity(x, y).ToXyz(1));
                var r = Math.Max(0, rgb.R); var g = Math.Max(0, rgb.G); var bl = Math.Max(0, rgb.B);
                var peak = Math.Max(r, Math.Max(g, bl));
                if (!(peak > 0)) continue;
                int Encode(double v) => (int)Math.Round(255 * 0.62 * TransferFunctions.SrgbEncodeBounded(v / peak));
                pixels[row * w + col] = unchecked((int)0xFF000000) | (Encode(r) << 16) | (Encode(g) << 8) | Encode(bl);
            }
        });
        _fill?.Dispose();
        _fill = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = _fill.Lock())
        {
            for (var row = 0; row < h; row++)
            {
                Marshal.Copy(pixels, row * w, buffer.Address + row * buffer.RowBytes, w);
            }
        }
        _fillKey = (size, Diagram);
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
