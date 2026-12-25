using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Tpgc.App.Controls;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

/// <summary>
/// Draws a 3D LUT being built: its grid, which slides to the new place when the LUT changes, and the
/// measured colours, coloured by their error. Drag rotates, a double click resets the view.
/// </summary>
public sealed class LutBuildView : Control
{
    public static readonly StyledProperty<float[]?> GridProperty = AvaloniaProperty.Register<LutBuildView, float[]?>(nameof(Grid));
    public static readonly StyledProperty<ImmutableArray<LutBuildPoint>> PointsProperty =
        AvaloniaProperty.Register<LutBuildView, ImmutableArray<LutBuildPoint>>(nameof(Points), []);

    private const double DefaultYaw = 0.9, DefaultPitch = 0.5, Distance = 3.2;
    private static readonly TimeSpan MoveTime = TimeSpan.FromSeconds(1.6);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _yaw = DefaultYaw, _pitch = DefaultPitch;
    private Point? _drag;
    private float[]? _from, _to;
    private DateTime _moveStart, _pulseStart = DateTime.UtcNow;

    static LutBuildView()
    {
        AffectsRender<LutBuildView>(PointsProperty);
        ClipToBoundsProperty.OverrideDefaultValue<LutBuildView>(true);
    }

    public LutBuildView() => _timer.Tick += (_, _) => InvalidateVisual();

    public float[]? Grid { get => GetValue(GridProperty); set => SetValue(GridProperty, value); }
    public ImmutableArray<LutBuildPoint> Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Animate();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GridProperty)
        {
            _from = Moving() ? Current() : _to ?? Grid;
            _to = Grid;
            _moveStart = DateTime.UtcNow;
        }
        if (change.Property == GridProperty || change.Property == PointsProperty || change.Property == IsVisibleProperty) Animate();
    }

    private bool Moving() => DateTime.UtcNow - _moveStart < MoveTime;

    // The timer runs only while something moves: the grid, or the ring of the colour being read.
    private void Animate()
    {
        InvalidateVisual();
        _timer.IsEnabled = IsEffectivelyVisible && (Moving() || Points.Any(p => p.IsCurrent));
    }

    private float[]? Current()
    {
        if (_to is null || _from is null || _from.Length != _to.Length) return _to;
        double t = Math.Clamp((DateTime.UtcNow - _moveStart) / MoveTime, 0, 1);
        float k = (float)(t * t * (3 - 2 * t));
        if (k >= 1) return _to;
        var now = new float[_to.Length];
        for (int i = 0; i < now.Length; i++) now[i] = _from[i] + (_to[i] - _from[i]) * k;
        return now;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount == 2)
        {
            (_yaw, _pitch) = (DefaultYaw, DefaultPitch);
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

    private (Point At, double Z, double Persp) Project(double r, double g, double b)
    {
        double px = r - 0.5, py = g - 0.5, pz = b - 0.5;
        double cy = Math.Cos(_yaw), sy = Math.Sin(_yaw), cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        double x1 = px * cy - pz * sy, z1 = px * sy + pz * cy;
        double y2 = py * cp + z1 * sp, z2 = -py * sp + z1 * cp;
        double persp = Distance / (Distance + z2), size = Math.Min(Bounds.Width, Bounds.Height * 1.08) * 0.45;
        return (new Point(Bounds.Width * 0.5 + x1 * size * persp, Bounds.Height * 0.49 - y2 * size * persp), z2, persp);
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        context.FillRectangle(ChartTheme.PlotBrush, area);
        if (area.Width < 20 || area.Height < 20) return;
        byte ink = ChartTheme.IsLight ? (byte)0 : (byte)255;
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(90, ink, ink, ink)), 1);
        for (int a = 0; a < 8; a++)
            for (int bit = 1; bit < 8; bit <<= 1)
                if ((a & bit) == 0) context.DrawLine(edge, Project(a & 1, a >> 1 & 1, a >> 2).At, Project((a | bit) & 1, (a | bit) >> 1 & 1, (a | bit) >> 2).At);

        var centre = Project(0.5, 0.5, 0.5).At;
        string[] names = ["K", "R", "G", "Y", "B", "M", "C", "W"];
        for (int a = 0; a < 8; a++)
        {
            var at = Project(a & 1, a >> 1 & 1, a >> 2).At;
            var away = at - centre;
            double length = Math.Max(1, Math.Sqrt(away.X * away.X + away.Y * away.Y));
            var text = new FormattedText(names[a], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), 12, ChartTheme.LabelBrush);
            context.DrawText(text, new Point(at.X + away.X / length * 12 - text.Width / 2, at.Y + away.Y / length * 12 - text.Height / 2));
        }

        double unit = Math.Clamp(Math.Min(area.Width, area.Height) / 300, 0.7, 2);
        if (Current() is { } grid)
        {
            int n = LutBuild.Steps;
            var home = LutBuild.Identity();
            var trail = new Pen(new SolidColorBrush(Color.FromArgb(64, ink, ink, ink)), 0.7 * unit);
            foreach (int i in Enumerable.Range(0, n * n * n).Select(i => i * 3).OrderByDescending(i => Project(home[i], home[i + 1], home[i + 2]).Z))
            {
                var start = Project(home[i], home[i + 1], home[i + 2]);
                var end = Project(grid[i], grid[i + 1], grid[i + 2]);
                double moved = Math.Abs(grid[i] - home[i]) + Math.Abs(grid[i + 1] - home[i + 1]) + Math.Abs(grid[i + 2] - home[i + 2]);
                if (moved > 0.004) context.DrawLine(trail, start.At, end.At);
                var colour = Color.FromArgb(moved > 0.004 ? (byte)220 : (byte)110, (byte)(home[i] * 255), (byte)(home[i + 1] * 255), (byte)(home[i + 2] * 255));
                double size = 1.5 * unit * end.Persp;
                context.DrawEllipse(new SolidColorBrush(colour), null, end.At, size, size);
            }
        }
        double pulse = 0.5 + 0.5 * Math.Sin((DateTime.UtcNow - _pulseStart).TotalSeconds * 5);
        foreach (var p in Points.OrderByDescending(p => Project(p.R, p.G, p.B).Z).ThenBy(p => p.IsCurrent))
        {
            var (at, _, persp) = Project(p.R, p.G, p.B);
            var own = Color.FromRgb((byte)(Math.Clamp(p.R, 0, 1) * 255), (byte)(Math.Clamp(p.G, 0, 1) * 255), (byte)(Math.Clamp(p.B, 0, 1) * 255));
            double size = 3.6 * unit * persp;
            var ring = p.Error is { } e ? ChartTheme.ErrorColor(e) : Color.FromArgb(p.Read ? (byte)230 : (byte)120, ink, ink, ink);
            context.DrawEllipse(p.Read ? new SolidColorBrush(own) : null, new Pen(new SolidColorBrush(ring), (p.Error is null ? 1 : 2) * unit), at, size, size);
            if (p.IsCurrent) context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(120 + 135 * pulse), ink, ink, ink)), 1.6 * unit), at, size + (3 + 3 * pulse) * unit, size + (3 + 3 * pulse) * unit);
        }
        if (_timer.IsEnabled && !Moving() && !Points.Any(p => p.IsCurrent)) _timer.Stop();
    }
}
