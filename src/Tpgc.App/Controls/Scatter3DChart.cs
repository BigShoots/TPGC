using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>A mark in a 3D chart. Hollow marks are drawn as squares, filled ones as dots.</summary>
public sealed record Scatter3DPoint(double X, double Y, double Z, Color Color, bool Filled, string Name, string Tip = "");

/// <summary>A line in a 3D chart.</summary>
public sealed record Scatter3DLine(double X1, double Y1, double Z1, double X2, double Y2, double Z2, Color Color, double Width = 1, bool Dashed = false, string? MeasurementName = null, string? TargetName = null);

/// <summary>Text anchored at a 3D position.</summary>
public sealed record Scatter3DLabel(double X, double Y, double Z, string Text, Color? Color = null);

/// <summary>What a <see cref="Scatter3DChart"/> shows. Y is up; the chart fits the content box.</summary>
public sealed record Scatter3DData
{
    public IReadOnlyList<Scatter3DPoint> Points { get; init; } = [];
    public IReadOnlyList<Scatter3DLine> Lines { get; init; } = [];
    public IReadOnlyList<Scatter3DLabel> Labels { get; init; } = [];

    /// <summary>Text under the plot, for example a count.</summary>
    public string Footer { get; init; } = "";

    /// <summary>Fixed content box (min and max corner). Null fits the points and lines.</summary>
    public (double X, double Y, double Z, double X2, double Y2, double Z2)? Box { get; init; }
}

/// <summary>
/// A small 3D scatter chart with an orbit camera: left-drag rotates, right-drag pans, the wheel
/// zooms, a double-click resets the camera and a click on a mark raises <see cref="PointClicked"/>.
/// </summary>
public sealed class Scatter3DChart : Control
{
    public static readonly StyledProperty<bool> ShowUnselectedMeasurementsProperty =
        AvaloniaProperty.Register<Scatter3DChart, bool>(nameof(ShowUnselectedMeasurements), true);

    public bool ShowUnselectedMeasurements
    {
        get => GetValue(ShowUnselectedMeasurementsProperty);
        set => SetValue(ShowUnselectedMeasurementsProperty, value);
    }

    public static readonly StyledProperty<Scatter3DData?> DataProperty =
        AvaloniaProperty.Register<Scatter3DChart, Scatter3DData?>(nameof(Data));

    public static readonly StyledProperty<string?> FocusNameProperty =
        AvaloniaProperty.Register<Scatter3DChart, string?>(nameof(FocusName));

    static Scatter3DChart() => AffectsRender<Scatter3DChart>(DataProperty, FocusNameProperty, ShowUnselectedMeasurementsProperty);

    public Scatter3DData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public string? FocusName
    {
        get => GetValue(FocusNameProperty);
        set => SetValue(FocusNameProperty, value);
    }

    public event EventHandler<string>? PointClicked;

    private const double DefaultYaw = -0.75, DefaultPitch = 0.45;
    private double _yaw = DefaultYaw, _pitch = DefaultPitch, _zoom = 1;
    private Vector _pan;
    private Point? _dragFrom;
    private bool _dragRight, _dragged;
    private Point? _pointer;
    private readonly List<(Point At, Scatter3DPoint Point)> _projected = [];

    private void ResetCamera()
    {
        _yaw = DefaultYaw;
        _pitch = DefaultPitch;
        _zoom = 1;
        _pan = default;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var props = e.GetCurrentPoint(this).Properties;
        if (e.ClickCount == 2 && props.IsLeftButtonPressed)
        {
            ResetCamera();
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        _dragFrom = e.GetPosition(this);
        _dragRight = props.IsRightButtonPressed;
        _dragged = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        _pointer = at;
        if (_dragFrom is { } from)
        {
            var d = at - from;
            if (Math.Abs(d.X) + Math.Abs(d.Y) > 2) _dragged = true;
            if (_dragRight) _pan += d;
            else
            {
                _yaw += d.X * 0.01;
                _pitch = Math.Clamp(_pitch + d.Y * 0.01, -1.45, 1.45);
            }
            _dragFrom = at;
        }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is null) return;
        var click = !_dragged && !_dragRight;
        _dragFrom = null;
        e.Pointer.Capture(null);
        if (click && Hit(e.GetPosition(this)) is { } hit) PointClicked?.Invoke(this, hit.Name);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _zoom = Math.Clamp(_zoom * Math.Pow(1.15, e.Delta.Y), 0.3, 12);
        e.Handled = true;
        InvalidateVisual();
    }

    private Scatter3DPoint? Hit(Point at)
    {
        Scatter3DPoint? best = null;
        var bestDistance = 10.0;
        foreach (var (p, point) in _projected)
        {
            var d = Math.Sqrt((p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y));
            if (d < bestDistance)
            {
                bestDistance = d;
                best = point;
            }
        }
        return best;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(ChartTheme.PlotBrush, bounds, 4);
        _projected.Clear();
        var data = Data;
        if (data is null || (data.Points.Count == 0 && data.Lines.Count == 0))
        {
            var empty = ChartTheme.Format("No readings yet", 12, ChartTheme.LabelBrush);
            context.DrawText(empty, new Point((bounds.Width - empty.Width) / 2, (bounds.Height - empty.Height) / 2));
            return;
        }

        // Fit the content box into a unit cube centred on the origin, keeping proportions per axis.
        double x0, y0, z0, x1, y1, z1;
        if (data.Box is { } box) (x0, y0, z0, x1, y1, z1) = box;
        else
        {
            var xs = data.Points.Select(p => p.X).Concat(data.Lines.SelectMany(l => new[] { l.X1, l.X2 })).ToList();
            var ys = data.Points.Select(p => p.Y).Concat(data.Lines.SelectMany(l => new[] { l.Y1, l.Y2 })).ToList();
            var zs = data.Points.Select(p => p.Z).Concat(data.Lines.SelectMany(l => new[] { l.Z1, l.Z2 })).ToList();
            (x0, x1, y0, y1, z0, z1) = (xs.Min(), xs.Max(), ys.Min(), ys.Max(), zs.Min(), zs.Max());
        }
        double Span(double a, double b) => Math.Abs(b - a) < 1e-12 ? 1 : b - a;
        var sx = Span(x0, x1); var sy = Span(y0, y1); var sz = Span(z0, z1);
        var cy = Math.Cos(_yaw); var syw = Math.Sin(_yaw);
        var cp = Math.Cos(_pitch); var sp = Math.Sin(_pitch);
        var footerHeight = data.Footer.Length > 0 ? 18 : 0;
        var scale = Math.Min(bounds.Width, bounds.Height - footerHeight) * 0.42 * _zoom;
        var center = new Point(bounds.Width / 2 + _pan.X, (bounds.Height - footerHeight) / 2 + _pan.Y);

        (Point At, double Depth) Project(double x, double y, double z)
        {
            var nx = (x - x0) / sx - 0.5;
            var ny = (y - y0) / sy - 0.5;
            var nz = (z - z0) / sz - 0.5;
            // Yaw about Y, then pitch about X.
            var rx = nx * cy - nz * syw;
            var rz = nx * syw + nz * cy;
            var ry = ny * cp - rz * sp;
            var depth = ny * sp + rz * cp;
            var perspective = 1 / (1 + depth * 0.25);
            return (new Point(center.X + rx * scale * perspective, center.Y - ry * scale * perspective), depth);
        }

        using (context.PushClip(bounds))
        {
            foreach (var line in data.Lines)
            {
                if (!ShowUnselectedMeasurements && line.MeasurementName is { } measurement && measurement != FocusName) continue;
                var a = Project(line.X1, line.Y1, line.Z1).At;
                var b = Project(line.X2, line.Y2, line.Z2).At;
                var pen = line.Dashed
                    ? new Pen(new SolidColorBrush(line.Color), line.Width, new DashStyle([4, 3], 0))
                    : new Pen(new SolidColorBrush(line.Color), line.Width);
                context.DrawLine(pen, a, b);
            }

            // Far marks first so near ones sit on top.
            var marks = data.Points.Where(p => !p.Filled || ShowUnselectedMeasurements || p.Name == FocusName)
                .Select(p => (Point: p, Projection: Project(p.X, p.Y, p.Z)))
                .OrderByDescending(m => m.Projection.Depth).ToList();
            var outline = new Pen(Brushes.Black, 1);
            foreach (var (point, projection) in marks)
            {
                var at = projection.At;
                var size = Math.Clamp(4.2 / (1 + projection.Depth * 0.25), 2.5, 6);
                var brush = new SolidColorBrush(point.Color);
                if (point.Filled) context.DrawEllipse(brush, outline, at, size, size);
                else
                {
                    context.DrawRectangle(null, new Pen(Brushes.Black, 3), new Rect(at.X - size, at.Y - size, size * 2, size * 2));
                    context.DrawRectangle(null, new Pen(brush, 1.4), new Rect(at.X - size, at.Y - size, size * 2, size * 2));
                }
                _projected.Add((at, point));
            }
            if (FocusName is { } focus && marks.LastOrDefault(m => m.Point.Name == focus && m.Point.Filled) is { Point: not null } f)
                context.DrawEllipse(null, new Pen(ChartTheme.AccentBrush, 2), f.Projection.At, 9, 9);

            foreach (var label in data.Labels)
            {
                var at = Project(label.X, label.Y, label.Z).At;
                var text = ChartTheme.Format(label.Text, 11, label.Color is { } c ? new SolidColorBrush(c) : ChartTheme.TextBrush, bold: true);
                context.DrawText(text, new Point(at.X - text.Width / 2, at.Y - text.Height / 2));
            }
        }

        var help = ChartTheme.Format("drag rotate · right-drag pan · wheel zoom · dbl-click reset", 10, ChartTheme.LabelBrush);
        context.DrawText(help, new Point(bounds.Right - help.Width - 6, 4));
        if (data.Footer.Length > 0)
        {
            var footer = ChartTheme.Format(data.Footer, 11, ChartTheme.LabelBrush);
            context.DrawText(footer, new Point(6, bounds.Bottom - footer.Height - 3));
        }

        if (_pointer is { } pointer && _dragFrom is null && Hit(pointer) is { } hover)
        {
            var lines = new List<string> { hover.Name };
            if (hover.Tip.Length > 0) lines.AddRange(hover.Tip.Split('\n'));
            var texts = lines.Select((l, i) => ChartTheme.Format(l, 11, ChartTheme.TextBrush, bold: i == 0)).ToList();
            var width = texts.Max(t => t.Width) + 16;
            var height = texts.Sum(t => t.Height) + 8;
            var bx = pointer.X + 14 + width > bounds.Right ? pointer.X - 14 - width : pointer.X + 14;
            var by = Math.Clamp(pointer.Y - height / 2, 0, Math.Max(0, bounds.Bottom - height));
            context.DrawRectangle(ChartTheme.TooltipBrush, new Pen(ChartTheme.AxisBrush, 1), new Rect(bx, by, width, height), 4, 4);
            var cursor = by + 4;
            foreach (var t in texts)
            {
                context.DrawText(t, new Point(bx + 8, cursor));
                cursor += t.Height;
            }
        }
    }
}
