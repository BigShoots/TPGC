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

    /// <summary>Name of the most recent reading with chromaticity in this chart.</summary>
    public string? LastMeasuredName { get; init; }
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
    public static readonly StyledProperty<bool> ShowUnselectedMeasurementsProperty =
        AvaloniaProperty.Register<CieChart, bool>(nameof(ShowUnselectedMeasurements), true);

    public bool ShowUnselectedMeasurements
    {
        get => GetValue(ShowUnselectedMeasurementsProperty);
        set => SetValue(ShowUnselectedMeasurementsProperty, value);
    }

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
    private (Size Size, string Key, double Dpi) _fillKey;

    /// <summary>The name of the patch in focus, ringed in the accent colour. Null for none.</summary>
    public static readonly StyledProperty<string?> FocusNameProperty =
        AvaloniaProperty.Register<CieChart, string?>(nameof(FocusName));

    /// <summary>The active measurement takes priority in the zoom inset.</summary>
    public static readonly StyledProperty<string?> LiveNameProperty =
        AvaloniaProperty.Register<CieChart, string?>(nameof(LiveName));

    /// <summary>Follow the most recent measurement when no patch has focus.</summary>
    public static readonly StyledProperty<bool> ShowAutomaticInsetProperty =
        AvaloniaProperty.Register<CieChart, bool>(nameof(ShowAutomaticInset));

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
        AffectsRender<CieChart>(DataProperty, FocusNameProperty, LiveNameProperty, ShowAutomaticInsetProperty,
            ShowUnselectedMeasurementsProperty, ShowTargetsProperty, ShowGamutProperty, ShowLocusProperty, DiagramProperty, LuminanceRingsProperty);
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

    public string? LiveName
    {
        get => GetValue(LiveNameProperty);
        set => SetValue(LiveNameProperty, value);
    }

    public bool ShowAutomaticInset
    {
        get => GetValue(ShowAutomaticInsetProperty);
        set => SetValue(ShowAutomaticInsetProperty, value);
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
    private bool IsMb => Diagram is "mb" or "mb10";
    private bool IsOpponent => Diagram == "opp";
    private bool IsCone => IsMb || IsOpponent;
    private bool TenDegree => Diagram == "mb10";

    /// <summary>xy, u′v′ and the cone-opponent space keep both axes on one scale; MacLeod-Boynton does not.</summary>
    private bool Isotropic => !IsMb;

    /// <summary>
    /// The default view in diagram coordinates. xy and u′v′ show the whole diagram; the cone
    /// diagrams frame the gamut, white and patches, since their locus runs far beyond any display.
    /// </summary>
    private (double MinA, double MinB, double MaxA, double MaxB) Frame
    {
        get
        {
            if (IsUv) return (0, 0, 0.65, 0.6);
            if (!IsCone) return (0, 0, 0.8, 0.9);
            if (_frameCache is { } cached && ReferenceEquals(_frameData, Data) && _frameDiagram == Diagram) return cached;
            var frame = ConeFrame();
            _frameCache = frame;
            _frameData = Data;
            _frameDiagram = Diagram;
            return frame;
        }
    }

    private (double, double, double, double)? _frameCache;
    private CieChartData? _frameData;
    private string _frameDiagram = "";

    private (double MinA, double MinB, double MaxA, double MaxB) ConeFrame()
    {
        var data = Data ?? new CieChartData();
        var corners = new List<(double A, double B)>();
        void Add(double x, double y)
        {
            var d = ToDiagram(x, y);
            if (double.IsFinite(d.A) && double.IsFinite(d.B)) corners.Add(d);
        }
        // Frame the patches and white; the gamut only when there are no patches. A series of
        // primaries frames the gamut anyway, and a small set (a hue circle) stays readable.
        if (data.WhitePoint is { } w) Add(w.X, w.Y);
        foreach (var p in data.Points)
        {
            Add(p.TargetX, p.TargetY);
            if (p.MeasuredX is { } mx && p.MeasuredY is { } my) Add(mx, my);
        }
        if (corners.Count < 3)
            foreach (var g in data.Gamut) Add(g.X, g.Y);
        if (corners.Count < 2) Add(0.3127, 0.329);
        if (corners.Count < 2)
            return IsMb ? (0.5, 0, 0.9, 4) : (-200, -200, 200, 200);
        double minA = corners.Min(c => c.A), maxA = corners.Max(c => c.A);
        double minB = corners.Min(c => c.B), maxB = corners.Max(c => c.B);
        double padA = Math.Max(maxA - minA, IsMb ? 0.02 : 20) * 0.12;
        double padB = Math.Max(maxB - minB, IsMb ? 0.2 : 20) * 0.12;
        minA -= padA; maxA += padA; maxB += padB;
        minB = IsMb ? 0 : minB - padB;
        if (IsMb) minA = Math.Max(0.45, minA);
        return (minA, minB, maxA, maxB);
    }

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

    private (double A, double B) ToDiagram(double x, double y)
    {
        if (IsUv) return ToUv(x, y);
        if (!IsCone) return (x, y);
        if (ConeChromaticity.FromXy(x, y, TenDegree) is not { } mb) return (double.NaN, double.NaN);
        return IsOpponent ? ConeChromaticity.ToOpponent(mb.L, mb.S) : (mb.L, mb.S);
    }

    /// <summary>Diagram coordinates back to xy. Static so the parallel fill can call it off the UI thread.</summary>
    private static (double X, double Y) FromDiagram(string diagram, double a, double b)
    {
        switch (diagram)
        {
            case "uv": return FromUv(a, b);
            case "mb": return ConeChromaticity.ToXy(a, b, false);
            case "mb10": return ConeChromaticity.ToXy(a, b, true);
            case "opp":
                var (l, s) = ConeChromaticity.FromOpponent(a, b);
                return ConeChromaticity.ToXy(l, s);
            default: return (a, b);
        }
    }

    private static readonly Dictionary<string, IReadOnlyList<(double A, double B)>> LocusCache = [];

    /// <summary>The spectrum locus in the coordinates of the current diagram.</summary>
    private IReadOnlyList<(double A, double B)> DiagramLocus
    {
        get
        {
            var key = Diagram;
            lock (LocusCache)
            {
                if (LocusCache.TryGetValue(key, out var cached)) return cached;
                IReadOnlyList<(double A, double B)> locus = key switch
                {
                    "uv" => Locus.Select(p => ToUv(p.X, p.Y)).ToList(),
                    "mb" => ConeChromaticity.DisplayLocus(false),
                    "mb10" => ConeChromaticity.DisplayLocus(true),
                    "opp" => ConeChromaticity.OpponentLocus(),
                    _ => Locus.Select(p => (p.X, p.Y)).ToList(),
                };
                LocusCache[key] = locus;
                return locus;
            }
        }
    }

    // View: zoom about a centre in diagram coordinates. Zoom 1 shows the whole diagram.
    private double _zoom = 1;
    private (double A, double B)? _center;
    private Point? _pointer;
    private Point? _panFrom;
    private (double A, double B) _panCenter;
    private Func<double, double, Point>? _map;
    private double _scaleA, _scaleB;
    private Rect _plot;

    private void ResetView()
    {
        _zoom = 1;
        _center = null;
        InvalidateVisual();
    }

    private (double A, double B) Center
    {
        get
        {
            if (_center is { } c) return c;
            var f = Frame;
            return ((f.MinA + f.MaxA) / 2, (f.MinB + f.MaxB) / 2);
        }
    }

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_panFrom is { } from && _scaleA > 0 && _scaleB > 0)
        {
            _center = (_panCenter.A - (at.X - from.X) / _scaleA, _panCenter.B + (at.Y - from.Y) / _scaleB);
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
        if (_scaleA <= 0 || _scaleB <= 0 || !_plot.Contains(e.GetPosition(this))) return;
        e.Handled = true;
        var at = e.GetPosition(this);
        // Keep the diagram point under the pointer where it is.
        var a = Center.A + (at.X - _plot.Center.X) / _scaleA;
        var b = Center.B - (at.Y - _plot.Center.Y) / _scaleB;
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
            if (ShowsMeasurement(point) && point.MeasuredX is { } mx && point.MeasuredY is { } my) candidates.Add(map(mx, my));
            if (ShowTargets || (ShowUnselectedMeasurements && candidates.Count == 0)) candidates.Add(map(point.TargetX, point.TargetY));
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
        var frame = Frame;
        var frameWidth = Math.Max(1e-9, frame.MaxA - frame.MinA);
        var frameHeight = Math.Max(1e-9, frame.MaxB - frame.MinB);
        var baseA = plot.Width / frameWidth;
        var baseB = plot.Height / frameHeight;
        // Keep both axes on the same scale so the diagram is not stretched (MacLeod-Boynton aside).
        if (Isotropic) baseA = baseB = Math.Min(baseA, baseB);
        var scaleA = baseA * _zoom;
        var scaleB = baseB * _zoom;
        _scaleA = scaleA;
        _scaleB = scaleB;
        var center = Center;
        Point MapDiagram(double a, double b) => new(plot.Center.X + (a - center.A) * scaleA, plot.Center.Y - (b - center.B) * scaleB);
        Point Map(double x, double y)
        {
            var (a, b) = ToDiagram(x, y);
            return MapDiagram(a, b);
        }
        _map = Map;

        context.DrawRectangle(ChartTheme.PlotBrush, null, plot);
        var minA = center.A - plot.Width / 2 / scaleA;
        var maxA = center.A + plot.Width / 2 / scaleA;
        var minB = center.B - plot.Height / 2 / scaleB;
        var maxB = center.B + plot.Height / 2 / scaleB;
        var grid = new Pen(ChartTheme.GridBrush, 1);
        var stepA = Isotropic ? GridStep(Math.Max(maxA - minA, maxB - minB), 9) : GridStep(maxA - minA, Math.Max(3, (int)(plot.Width / 70)));
        var stepB = Isotropic ? stepA : GridStep(maxB - minB, Math.Max(3, (int)(plot.Height / 45)));
        static string StepFormat(double step) => step >= 1 ? "0" : step >= 0.1 ? "0.0" : step >= 0.01 ? "0.00" : step >= 0.001 ? "0.000" : "0.0000";
        var formatA = StepFormat(stepA);
        var formatB = StepFormat(stepB);
        // Only the cone-opponent axes run negative.
        var floor = IsOpponent ? double.NegativeInfinity : 0;
        using (context.PushClip(new Rect(plot.X - left, plot.Y - 8, plot.Width + left, plot.Height + bottom + 8)))
        {
            for (var v = Math.Max(floor, Math.Ceiling(minA / stepA) * stepA); v <= maxA + 1e-9; v += stepA)
            {
                if (Math.Abs(v) < stepA * 1e-6) v = 0;
                var x = MapDiagram(v, 0).X;
                context.DrawLine(grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
                var text = ChartTheme.Format(v.ToString(formatA, CultureInfo.InvariantCulture), 10);
                context.DrawText(text, new Point(x - text.Width / 2, plot.Bottom + 4));
            }
            for (var v = Math.Max(floor, Math.Ceiling(minB / stepB) * stepB); v <= maxB + 1e-9; v += stepB)
            {
                if (Math.Abs(v) < stepB * 1e-6) v = 0;
                var y = MapDiagram(0, v).Y;
                context.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                var text = ChartTheme.Format(v.ToString(formatB, CultureInfo.InvariantCulture), 10);
                context.DrawText(text, new Point(plot.Left - text.Width - 6, y - text.Height / 2));
            }
        }

        void DrawLocus(Func<double, double, Point> mapDiagram)
        {
            if (!ShowLocus) return;
            // The cone diagrams fill a margin around the frame too, so panning keeps colour.
            var marginA = IsCone ? frameWidth * 0.5 : 0;
            var marginB = IsCone ? frameHeight * 0.5 : 0;
            var region = (MinA: frame.MinA - marginA, MinB: Math.Max(IsOpponent ? double.NegativeInfinity : 0, frame.MinB - marginB), MaxA: frame.MaxA + marginA, MaxB: frame.MaxB + marginB);
            var extentRect = new Rect(mapDiagram(region.MinA, region.MaxB), mapDiagram(region.MaxA, region.MinB));
            var locus = SmoothLocus(DiagramLocus, mapDiagram);
            var fill = Fill(region, baseA, baseB);
            if (fill is not null)
            {
                using (context.PushGeometryClip(locus))
                    context.DrawImage(fill, new Rect(fill.Size), extentRect);
            }
            context.DrawGeometry(null, LocusPen, locus);
        }

        using (context.PushClip(plot))
        {
            DrawLocus(MapDiagram);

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
        var title = Diagram switch
        {
            "uv" => "u′  v′",
            "mb" or "mb10" => "L/(L+M)  S/(L+M)  (relative cone trolands)",
            "opp" => "L−M  S−(L+M)  (threshold-scaled, white at 0,0)",
            _ => "x  y",
        };
        if (_zoom > 1.001) title = $"{_zoom.ToString("0.0", CultureInfo.InvariantCulture)}× · wheel zoom · drag pan · dbl-click reset";
        context.DrawText(ChartTheme.Format(title, 11, ChartTheme.LabelBrush), new Point(left, 3));
        var corner2 = (ShowGamut && data.GamutName.Length > 0 ? data.GamutName + Coverage(data) + "   " : "") + (LuminanceRings ? "Ring = |ΔY|%" : "Chroma only");
        var cornerText = ChartTheme.Format(corner2, 10, ChartTheme.LabelBrush);
        context.DrawText(cornerText, new Point(plot.Left + 6, plot.Bottom - cornerText.Height - 4));

        var inset = DrawInset(context, data, plot, DrawLocus);

        if (_pointer is { } pointer && _panFrom is null && !(inset?.Contains(pointer) ?? false) && Hit(pointer) is { } hover)
            DrawTooltip(context, hover, pointer, plot, IsCone ? (IsMb ? "lMB/sMB" : "L−M/S") : null, ToDiagram);
    }

    // Shown once red, green and blue are measured. The cone diagrams have no usual coverage figure.
    private string Coverage(CieChartData data)
    {
        if (IsCone || data.MeasuredGamut.Count < 3 || data.Gamut.Count < 3) return "";
        var percent = GamutCoverage.Percent(data.MeasuredGamut.Select(p => ToDiagram(p.X, p.Y)).ToArray(), data.Gamut.Select(p => ToDiagram(p.X, p.Y)).ToArray());
        return percent is { } p ? string.Create(CultureInfo.InvariantCulture, $" · covers {p:0.0}%") : "";
    }

    /// <summary>Target squares, target-to-measured lines, measured dots and the ΔY rings.</summary>
    private void DrawMarks(DrawingContext context, CieChartData data, Func<double, double, Point> map, double size)
    {
        var outline = new Pen(Brushes.Black, 1);
        if (ShowTargets)
        {
            var targetOutline = new Pen(Brushes.Black, 3);
            var half = 4.5 * size;
            foreach (var point in data.Points)
            {
                var target = map(point.TargetX, point.TargetY);
                var box = new Rect(target.X - half, target.Y - half, half * 2, half * 2);
                context.DrawRectangle(null, targetOutline, box);
                context.DrawRectangle(null, new Pen(new SolidColorBrush(point.Color), 1.5), box);
            }
        }
        foreach (var point in data.Points)
        {
            if (!ShowsMeasurement(point) || point.MeasuredX is not { } mx || point.MeasuredY is not { } my) continue;
            var measured = map(mx, my);
            var brush = new SolidColorBrush(point.Color);
            if (ShowTargets) context.DrawLine(new Pen(Brushes.White, 1, new DashStyle([3, 2], 0)), map(point.TargetX, point.TargetY), measured);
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

    private bool ShowsMeasurement(CiePoint point) =>
        ShowUnselectedMeasurements || point.Name == FocusName || point.Name == LiveName;

    private CiePoint? InsetPatch(CieChartData data)
    {
        CiePoint? Find(string? name) => name is null ? null : data.Points.FirstOrDefault(p => p.Name == name);
        return Find(LiveName) ?? Find(FocusName) ?? (ShowAutomaticInset ? Find(data.LastMeasuredName) : null);
    }

    /// <summary>A target-centred view of the active, selected or most recently measured patch.</summary>
    private Rect? DrawInset(DrawingContext context, CieChartData data, Rect plot, Action<Func<double, double, Point>> drawLocus)
    {
        if (InsetPatch(data) is not { } focus) return null;
        bool measured = focus.MeasuredX is not null && focus.MeasuredY is not null;
        if (!measured && !ShowTargets) return null;
        var side = Math.Min(130, Math.Min(plot.Width, plot.Height) * 0.40);
        if (side < 72) return null;
        var (ta, tb) = ToDiagram(focus.TargetX, focus.TargetY);
        var (ma, mb) = measured ? ToDiagram(focus.MeasuredX!.Value, focus.MeasuredY!.Value) : (ta, tb);
        if (!double.IsFinite(ta + tb + ma + mb)) return null;

        var frame = Frame;
        var frameWidth = frame.MaxA - frame.MinA;
        var ratio = Isotropic ? 1 : (frame.MaxB - frame.MinB) / Math.Max(1e-9, frameWidth);
        var minimum = IsCone ? frameWidth * 0.005 : 0.004;
        var maximum = IsCone ? frameWidth * 0.05 : 0.05;
        var distance = Math.Max(Math.Abs(ma - ta), Math.Abs(mb - tb) / ratio);
        var half = measured ? Math.Clamp(distance * 1.6, minimum, maximum) : maximum;
        var range = half.ToString(half >= 10 ? "0" : half >= 1 ? "0.0" : "0.000", CultureInfo.InvariantCulture);
        var caption = $"{focus.Name}  ±{range}";
        if (LuminanceRings && focus.TargetLuminance is > 0 && focus.MeasuredLuminance is { } y)
            caption += FormattableString.Invariant($"  ΔY {(y / focus.TargetLuminance.Value - 1) * 100:+0.0;-0.0;0.0}%");
        var label = ChartTheme.Format(caption, 10, ChartTheme.TextBrush);
        label.MaxTextWidth = Math.Max(1, plot.Width - 22);
        label.MaxLineCount = 1;
        label.Trimming = TextTrimming.CharacterEllipsis;
        var right = plot.Right - 8;
        var heading = new Rect(right - label.Width - 12, plot.Top + 26, label.Width + 12, label.Height + 6);
        var box = new Rect(right - side, heading.Bottom + 2, side, side);
        if (box.Bottom > plot.Bottom) return null;
        var graph = box.Deflate(6);
        var scale = graph.Width / (2 * half);
        Point MapDiagram(double a, double b) => new(graph.Center.X + (a - ta) * scale, graph.Center.Y - (b - tb) * scale / ratio);
        Point Map(double x, double y)
        {
            var (a, b) = ToDiagram(x, y);
            return MapDiagram(a, b);
        }
        Point MapFocus(double x, double y)
        {
            var p = Map(x, y);
            return new Point(Math.Clamp(p.X, graph.Left, graph.Right), Math.Clamp(p.Y, graph.Top, graph.Bottom));
        }

        var border = new Pen(ChartTheme.AxisBrush, 1);
        context.DrawRectangle(ChartTheme.TooltipBrush, border, heading, 3, 3);
        context.DrawText(label, new Point(heading.Left + 6, heading.Top + 3));
        context.DrawRectangle(ChartTheme.TooltipBrush, border, box, 3, 3);
        using (context.PushClip(graph))
        {
            drawLocus(MapDiagram);
            foreach (var point in data.Points)
            {
                if (point == focus || !ShowsMeasurement(point) || point.MeasuredX is not { } nx || point.MeasuredY is not { } ny) continue;
                var dot = Map(nx, ny);
                if (graph.Contains(dot))
                    context.DrawEllipse(new SolidColorBrush(point.Color, 0.65), null, dot, 3, 3);
            }
        }
        using (context.PushClip(box))
            DrawMarks(context, data with { Points = [focus] }, MapFocus, 1.1);
        return heading.Union(box);
    }

    private static IPen MeasuredGamutPen => new Pen(new SolidColorBrush(ChartTheme.MeasuredGamut), 1.2);

    private static StreamGeometry SmoothLocus(IReadOnlyList<(double A, double B)> samples, Func<double, double, Point> map)
    {
        // Use monotone tangents on each axis so the curve passes through the samples without overshooting.
        static double Tangent(double before, double after) =>
            before * after > 0 ? 2 * before * after / (before + after) : 0;

        Point Control((double A, double B) a, (double A, double B) b, (double A, double B) c, double sign) =>
            map(b.A + sign * Tangent(b.A - a.A, c.A - b.A) / 3,
                b.B + sign * Tangent(b.B - a.B, c.B - b.B) / 3);

        var locus = new StreamGeometry();
        using var path = locus.Open();
        path.BeginFigure(map(samples[0].A, samples[0].B), isFilled: true);
        for (var i = 0; i < samples.Count - 1; i++)
        {
            var a = samples[i];
            var b = samples[i + 1];
            var previous = i > 0 ? samples[i - 1] : (2 * a.A - b.A, 2 * a.B - b.B);
            var next = i + 2 < samples.Count ? samples[i + 2] : (2 * b.A - a.A, 2 * b.B - a.B);
            path.CubicBezierTo(Control(previous, a, b, 1), Control(a, b, next, -1), map(b.A, b.B));
        }
        // The straight closure is the line of purples on the xy and u′v′ diagrams.
        path.EndFigure(isClosed: true);
        return locus;
    }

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
    private static void DrawTooltip(DrawingContext context, CiePoint p, Point pointer, Rect plot, string? coneLabel,
        Func<double, double, (double A, double B)> toDiagram)
    {
        static string F(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        string Cone(double x, double y)
        {
            var (a, b) = toDiagram(x, y);
            var format = Math.Abs(a) >= 10 || Math.Abs(b) >= 10 ? "0.0" : "0.0000";
            return $"{F(a, format)}  {F(b, format)}";
        }
        var lines = new List<string> { $"Target    x {F(p.TargetX, "0.0000")}  y {F(p.TargetY, "0.0000")}" };
        if (coneLabel is not null)
        {
            lines.Add($"Target    {coneLabel} {Cone(p.TargetX, p.TargetY)}");
            if (p.MeasuredX is { } cx && p.MeasuredY is { } cy) lines.Add($"Measured  {coneLabel} {Cone(cx, cy)}");
        }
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
    private WriteableBitmap? Fill((double MinA, double MinB, double MaxA, double MaxB) region, double scaleA, double scaleB)
    {
        var size = new Size((region.MaxA - region.MinA) * scaleA, (region.MaxB - region.MinB) * scaleB);
        if (size.Width < 4 || size.Height < 4 || size.Width > 8000 || size.Height > 8000) return null;
        var dpi = (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * 2;
        var key = (size, Diagram + "|" + region.ToString(), dpi);
        if (_fill is not null && _fillKey == key) return _fill;
        var w = (int)Math.Ceiling(size.Width * dpi);
        var h = (int)Math.Ceiling(size.Height * dpi);
        var pixels = new int[w * h];
        var sA = scaleA * dpi;
        var sB = scaleB * dpi;
        var cone = IsCone;
        var diagram = Diagram;
        // Most of a cone diagram's frame is high-S violet, so it is dimmed further to keep marks readable.
        var strength = cone ? 0.4 : 0.62;
        System.Threading.Tasks.Parallel.For(0, h, row =>
        {
            var b = region.MaxB - (row + 0.5) / sB;
            if (!cone && b <= 0.001) return;
            for (var col = 0; col < w; col++)
            {
                var a = region.MinA + (col + 0.5) / sA;
                var (x, y) = FromDiagram(diagram, a, b);
                if (y <= 0.001) continue;
                var rgb = RgbColorSpace.Bt709.FromXyz(new Chromaticity(x, y).ToXyz(1));
                var r = Math.Max(0, rgb.R); var g = Math.Max(0, rgb.G); var bl = Math.Max(0, rgb.B);
                var peak = Math.Max(r, Math.Max(g, bl));
                if (!(peak > 0)) continue;
                int Encode(double v) => (int)Math.Round(255 * strength * TransferFunctions.SrgbEncodeBounded(v / peak));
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
        _fillKey = key;
        return _fill;
    }

}
