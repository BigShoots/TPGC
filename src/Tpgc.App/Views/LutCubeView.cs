using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Tpgc.Calibration.Lut;

namespace Tpgc.App.Views;

/// <summary>
/// Shows the contents of a 3D LUT in signal RGB space: a hollow square at each input node, a
/// filled dot where the LUT sends it, and a faint line between them. Drag rotates, the wheel
/// zooms and a double click resets the view.
/// </summary>
public sealed class LutCubeView : Control
{
    /// <summary>The cube to draw, or null for an empty viewer.</summary>
    public static readonly StyledProperty<CubeLut?> CubeProperty = AvaloniaProperty.Register<LutCubeView, CubeLut?>(nameof(Cube));

    /// <summary>Draw the input node boxes and displacement lines.</summary>
    public static readonly StyledProperty<bool> ShowTargetsProperty = AvaloniaProperty.Register<LutCubeView, bool>(nameof(ShowTargets), true);

    /// <summary>Draw every node instead of a subset of at most nine per axis.</summary>
    public static readonly StyledProperty<bool> FullLatticeProperty = AvaloniaProperty.Register<LutCubeView, bool>(nameof(FullLattice));

    /// <summary>Marker size multiplier, 0.2 to 5.</summary>
    public static readonly StyledProperty<double> MarkerSizeProperty = AvaloniaProperty.Register<LutCubeView, double>(nameof(MarkerSize), 1);

    private const double DefaultYaw = 0.9, DefaultPitch = 0.5, Distance = 3.2;
    private double _yaw = DefaultYaw, _pitch = DefaultPitch, _scale = 1;
    private Point? _drag;

    private static IPen EdgePen => new Pen(new SolidColorBrush(Tpgc.App.Controls.ChartTheme.IsLight ? Color.FromArgb(200, 120, 128, 140) : Color.FromArgb(115, 132, 148, 178)), 1);
    private static IBrush BackgroundBrush => Tpgc.App.Controls.ChartTheme.PlotBrush;
    private static IBrush Footer => Tpgc.App.Controls.ChartTheme.LabelBrush;
    private static readonly Typeface Face = new("Inter");

    static LutCubeView()
    {
        AffectsRender<LutCubeView>(CubeProperty, ShowTargetsProperty, FullLatticeProperty, MarkerSizeProperty);
        FocusableProperty.OverrideDefaultValue<LutCubeView>(true);
        ClipToBoundsProperty.OverrideDefaultValue<LutCubeView>(true);
    }

    public CubeLut? Cube { get => GetValue(CubeProperty); set => SetValue(CubeProperty, value); }
    public bool ShowTargets { get => GetValue(ShowTargetsProperty); set => SetValue(ShowTargetsProperty, value); }
    public bool FullLattice { get => GetValue(FullLatticeProperty); set => SetValue(FullLatticeProperty, value); }
    public double MarkerSize { get => GetValue(MarkerSizeProperty); set => SetValue(MarkerSizeProperty, value); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount == 2)
        {
            _yaw = DefaultYaw;
            _pitch = DefaultPitch;
            _scale = 1;
            InvalidateVisual();
            return;
        }
        _drag = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is not { } last) return;
        var now = e.GetPosition(this);
        _yaw += (now.X - last.X) * 0.01;
        _pitch = Math.Clamp(_pitch + (now.Y - last.Y) * 0.01, -1.2, 1.2);
        _drag = now;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Cube is null) return;
        _scale = Math.Clamp(_scale * (e.Delta.Y > 0 ? 1.1 : 0.9), 0.3, 4);
        InvalidateVisual();
        e.Handled = true;
    }

    private (double X, double Y, double Z, double Persp) Project(double fr, double fg, double fb, double w, double h)
    {
        double px = fr - 0.5, py = fg - 0.5, pz = fb - 0.5;
        double cy = Math.Cos(_yaw), sy = Math.Sin(_yaw), cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        double x1 = px * cy - pz * sy, z1 = px * sy + pz * cy, y1 = py;
        double y2 = y1 * cp + z1 * sp, z2 = -y1 * sp + z1 * cp;
        double persp = Distance / (Distance + z2);
        // Larger than the web viewer's 0.36: the desktop viewport is wide, and at 0.46 the nearest
        // corner still stays inside the view at any rotation (about 0.95 x baseSize from the centre).
        double baseSize = Math.Min(w, h) * 0.46 * _scale;
        return (w * 0.5 + x1 * baseSize * persp, h * 0.52 - y2 * baseSize * persp, z2, persp);
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        context.FillRectangle(BackgroundBrush, new Rect(0, 0, w, h));
        var cube = Cube;
        if (w < 10 || h < 10) return;
        var corners = new[] { (0, 0, 0), (1, 0, 0), (0, 1, 0), (1, 1, 0), (0, 0, 1), (1, 0, 1), (0, 1, 1), (1, 1, 1) }
            .Select(c => Project(c.Item1, c.Item2, c.Item3, w, h)).ToArray();
        int[][] edges = [[0, 1], [0, 2], [0, 4], [1, 3], [1, 5], [2, 3], [2, 6], [3, 7], [4, 5], [4, 6], [5, 7], [6, 7]];
        foreach (var e in edges) context.DrawLine(EdgePen, new Point(corners[e[0]].X, corners[e[0]].Y), new Point(corners[e[1]].X, corners[e[1]].Y));
        Label(context, "R", "#F14C4C", corners[1].X + 8, corners[1].Y + 4);
        Label(context, "G", "#4CAF50", corners[2].X - 8, corners[2].Y - 6);
        Label(context, "B", "#42A5F5", corners[4].X - 8, corners[4].Y + 10);
        Label(context, "W", Tpgc.App.Controls.ChartTheme.IsLight ? "#2B2F33" : "#E8E8E8", corners[7].X + 8, corners[7].Y - 6);
        if (cube is null || !cube.Ok || cube.Size < 2)
        {
            Text(context, "Select a solved LUT or import a .cube to view it here.", 8, h - 18, Footer);
            return;
        }
        int n = cube.Size;
        int per = FullLattice ? n : Math.Min(9, n);
        var axis = new List<int>();
        for (int k = 0; k < per; k++)
        {
            int idx = (int)Math.Round(k * (n - 1.0) / (per - 1), MidpointRounding.AwayFromZero);
            if (!axis.Contains(idx)) axis.Add(idx);
        }
        var nodes = new List<(double Fr, double Fg, double Fb, double Or, double Og, double Ob)>();
        foreach (var b in axis)
        foreach (var g in axis)
        foreach (var r in axis)
        {
            double fr = r / (n - 1.0), fg = g / (n - 1.0), fb = b / (n - 1.0);
            var o = cube.At(r, g, b);
            nodes.Add((fr, fg, fb, Math.Clamp(o[0], 0, 1), Math.Clamp(o[1], 0, 1), Math.Clamp(o[2], 0, 1)));
        }
        double scale = Math.Clamp(_scale, 0.35, 3);
        bool dense = axis.Count > 9;
        double msz = (dense ? 0.4 : 1) * Math.Clamp(MarkerSize, 0.2, 5);
        var drawn = nodes.Select(nd => (Node: nd, In: Project(nd.Fr, nd.Fg, nd.Fb, w, h), Out: Project(nd.Or, nd.Og, nd.Ob, w, h)))
            .OrderByDescending(d => d.In.Z).ToList();
        var ink = Tpgc.App.Controls.ChartTheme.IsLight ? (byte)0 : (byte)255;
        var connector = new Pen(new SolidColorBrush(Color.FromArgb(71, ink, ink, ink)), Math.Max(dense ? 0.25 : 0.4, 0.7 * scale * msz));
        var outline = new Pen(new SolidColorBrush(Color.FromArgb(128, ink, ink, ink)), 0.6);
        foreach (var d in drawn)
        {
            var color = Color.FromRgb((byte)Math.Round(d.Node.Fr * 255), (byte)Math.Round(d.Node.Fg * 255), (byte)Math.Round(d.Node.Fb * 255));
            var brush = new SolidColorBrush(color);
            bool moved = Math.Abs(d.Node.Or - d.Node.Fr) + Math.Abs(d.Node.Og - d.Node.Fg) + Math.Abs(d.Node.Ob - d.Node.Fb) > 0.004;
            if (ShowTargets)
            {
                double sq = Math.Max(dense ? 0.4 : 1, 2.4 * d.In.Persp * scale * msz);
                context.DrawRectangle(null, new Pen(brush, Math.Max(dense ? 0.3 : 0.5, 0.9 * scale * msz)), new Rect(d.In.X - sq, d.In.Y - sq, sq * 2, sq * 2));
                if (moved) context.DrawLine(connector, new Point(d.In.X, d.In.Y), new Point(d.Out.X, d.Out.Y));
            }
            double mr = Math.Max(dense ? 0.85 : 1.1, 2.5 * d.Out.Persp * scale * msz);
            context.DrawEllipse(brush, dense ? null : outline, new Point(d.Out.X, d.Out.Y), mr, mr);
        }
        var footer = n + "³ LUT" + (axis.Count < n ? " · showing " + axis.Count + "³ subset" : "") + " · hollow = input node, filled = LUT output";
        Text(context, footer, 8, h - 18, Footer);
    }

    private static void Label(DrawingContext context, string text, string color, double x, double y)
        => Text(context, text, x - 3, y - 10, new SolidColorBrush(Color.Parse(color)));

    private static void Text(DrawingContext context, string text, double x, double y, IBrush brush)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10, brush);
        context.DrawText(formatted, new Point(x, y));
    }
}
