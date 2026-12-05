using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Tpgc.App.Controls;

/// <summary>One line of a chart.</summary>
/// <param name="Tag">Short text drawn after the last point, for example "R"; null for none.</param>
public sealed record ChartLine(string Name, Color Color, IReadOnlyList<Point> Points, bool Dashed = false, bool Markers = true, string? Tag = null);

/// <summary>
/// An error bar centred on <paramref name="Center"/> with a half-width per channel; drawn as one
/// neutral bar when the three land within a pixel of each other, otherwise one per channel.
/// </summary>
public sealed record ChartErrorBar(double X, double Center, double HalfR, double HalfG, double HalfB);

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

    /// <summary>
    /// Draw the vertical axis on a logarithmic scale; <see cref="YMin"/> must then be above zero
    /// and grid lines fall on powers of ten.
    /// </summary>
    public bool LogY { get; init; }

    /// <summary>Number format of the values in the hover read-out.</summary>
    public string ValueFormat { get; init; } = "0.###";

    /// <summary>Text after the x value in the hover read-out, for example "%".</summary>
    public string XUnit { get; init; } = "%";

    /// <summary>Error bars drawn under the lines, for example the meter noise; null for none.</summary>
    public IReadOnlyList<ChartErrorBar>? ErrorBars { get; init; }

    /// <summary>A small note at the top right of the plot that explains the error bars.</summary>
    public string ErrorBarLegend { get; init; } = "";

    /// <summary>An extra line in the hover read-out per x value; null for none.</summary>
    public IReadOnlyDictionary<double, string>? HoverNotes { get; init; }

    public static ChartData Empty { get; } = new();
}

/// <summary>A line chart in the style of calibration software: dark plot, grid, legend and end tags.</summary>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<ChartData?> DataProperty =
        AvaloniaProperty.Register<LineChart, ChartData?>(nameof(Data));

    /// <summary>The step in focus (an x value); the rest of the plot is dimmed. Null for none.</summary>
    public static readonly StyledProperty<double?> FocusXProperty =
        AvaloniaProperty.Register<LineChart, double?>(nameof(FocusX));

    /// <summary>The step being read right now (an x value), marked with a breathing band; null for none.</summary>
    public static readonly StyledProperty<double?> LiveXProperty =
        AvaloniaProperty.Register<LineChart, double?>(nameof(LiveX));

    static LineChart()
    {
        AffectsRender<LineChart>(DataProperty, FocusXProperty, LiveXProperty);
    }

    private readonly LivePulse _pulse;

    public LineChart() => _pulse = new LivePulse(this);

    public double? LiveX
    {
        get => GetValue(LiveXProperty);
        set => SetValue(LiveXProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LiveXProperty) _pulse.Set(LiveX is not null && IsAttachedToVisualTree());
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _pulse.Set(LiveX is not null);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _pulse.Set(false);
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;

    public double? FocusX
    {
        get => GetValue(FocusXProperty);
        set => SetValue(FocusXProperty, value);
    }

    /// <summary>Raised with the x value of the measured step nearest a left click in the plot.</summary>
    public event EventHandler<double>? PointClicked;

    private Rect _plot;
    private Func<double, double>? _mapX;
    private double _xMin, _xMax;

    // Zoom, as in the PGenerator+ greyscale charts: drag a box inside the plot to show only that
    // section, scroll on the vertical axis to zoom vertically, double-click to reset. The view is
    // kept as fractions of the full axes so it survives new readings.
    private (double X0, double X1, double Y0, double Y1) _view = (0, 1, 0, 1);
    private double _yZoom = 1;
    private Point? _dragStart;
    private Point _dragEnd;

    /// <summary>True when the plot shows less than the whole data range.</summary>
    public bool IsZoomed => _view != (0, 1, 0, 1) || Math.Abs(_yZoom - 1) > 1e-9;

    /// <summary>Shows the whole data range again.</summary>
    public void ResetZoom()
    {
        _view = (0, 1, 0, 1);
        _yZoom = 1;
        InvalidateVisual();
    }

    private Rect HelpGlyph => new(_plot.Left - 40, _plot.Top - 19, 14, 14);

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Data is null) return;
        var p = e.GetPosition(this);
        var onAxis = p.X < _plot.Left && p.Y >= _plot.Top && p.Y <= _plot.Bottom;
        if (e.ClickCount >= 2 && (onAxis || _plot.Contains(p)))
        {
            ResetZoom();
            _dragStart = null;
            e.Handled = true;
            return;
        }
        if (!_plot.Inflate(4).Contains(p)) return;
        _dragStart = p;
        _dragEnd = p;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is not { } start) return;
        _dragStart = null;
        e.Pointer.Capture(null);
        var end = Clamp(e.GetPosition(this));
        start = Clamp(start);
        if (Math.Abs(end.X - start.X) >= 8 && Math.Abs(end.Y - start.Y) >= 8)
        {
            // A box: zoom to it, within the current view.
            var lx0 = (Math.Min(start.X, end.X) - _plot.Left) / _plot.Width;
            var lx1 = (Math.Max(start.X, end.X) - _plot.Left) / _plot.Width;
            var ly0 = 1 - (Math.Max(start.Y, end.Y) - _plot.Top) / _plot.Height;
            var ly1 = 1 - (Math.Min(start.Y, end.Y) - _plot.Top) / _plot.Height;
            var v = _view;
            _view = (v.X0 + lx0 * (v.X1 - v.X0), v.X0 + lx1 * (v.X1 - v.X0), v.Y0 + ly0 * (v.Y1 - v.Y0), v.Y0 + ly1 * (v.Y1 - v.Y0));
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        InvalidateVisual();
        // A click: the measured step nearest to it.
        if (Data is not { } data || _mapX is not { } mapX) return;
        var xs = VisibleXs(data);
        if (xs.Count == 0) return;
        e.Handled = true;
        PointClicked?.Invoke(this, xs.MinBy(x => Math.Abs(mapX(x) - end.X)));
    }

    protected override void OnPointerCaptureLost(Avalonia.Input.PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragStart is null) return;
        _dragStart = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var p = e.GetPosition(this);
        if (Data is not { LogY: false } || p.X >= _plot.Left || p.Y < _plot.Top - 4 || p.Y > _plot.Bottom + 4) return;
        // Up zooms in by 1.18 per notch, down zooms back out; never wider than the full range.
        _yZoom = Math.Clamp(_yZoom * Math.Pow(1.18, e.Delta.Y), 1, 200);
        InvalidateVisual();
        e.Handled = true;
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, _plot.Left, _plot.Right), Math.Clamp(p.Y, _plot.Top, _plot.Bottom));

    private List<double> VisibleXs(ChartData data)
    {
        var tolerance = (_xMax - _xMin) * 1e-9;
        return data.Lines.SelectMany(l => l.Points).Where(q => double.IsFinite(q.X) && double.IsFinite(q.Y))
            .Select(q => q.X).Where(x => x >= _xMin - tolerance && x <= _xMax + tolerance).Distinct().ToList();
    }

    public ChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    private Point? _pointer;

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        if (_dragStart is not null) _dragEnd = Clamp(_pointer.Value);
        InvalidateVisual();
    }

    protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var data = Data ?? ChartData.Empty;
        // Paint the whole control so the axis gutters take the wheel and double-clicks too.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        const double left = 44, right = 22, top = 22, bottom = 22;
        var plot = new Rect(left, top, Math.Max(10, Bounds.Width - left - right), Math.Max(10, Bounds.Height - top - bottom));
        var log = data.LogY && data.YMin > 0 && data.YMax > data.YMin;
        double Scale(double y) => log ? Math.Log10(Math.Max(y, data.YMin * 1e-3)) : y;
        double Unscale(double v) => log ? Math.Pow(10, v) : v;
        // The visible window: the vertical zoom about the middle, then the zoom box.
        var fullLow = Scale(data.YMin);
        var fullHigh = Scale(data.YMax);
        if (!log && _yZoom > 1)
        {
            var mid = (fullLow + fullHigh) / 2;
            var half = (fullHigh - fullLow) / 2 / _yZoom;
            (fullLow, fullHigh) = (mid - half, mid + half);
        }
        var yLow = fullLow + _view.Y0 * (fullHigh - fullLow);
        var ySpan = (_view.Y1 - _view.Y0) * (fullHigh - fullLow);
        var xMin = data.XMin + _view.X0 * (data.XMax - data.XMin);
        var xMax = data.XMin + _view.X1 * (data.XMax - data.XMin);
        var xSpan = xMax - xMin;
        if (xSpan <= 0 || ySpan <= 0) return;
        var yMin = Unscale(yLow);
        var yMax = Unscale(yLow + ySpan);
        var zoomed = IsZoomed;

        double MapX(double x) => plot.Left + (x - xMin) / xSpan * plot.Width;
        double MapY(double y) => plot.Bottom - (Scale(y) - yLow) / ySpan * plot.Height;
        _plot = plot;
        _mapX = MapX;
        _xMin = xMin;
        _xMax = xMax;

        context.DrawRectangle(ChartTheme.PlotBrush, null, plot);
        if (data.Lines.All(l => l.Points.Count == 0))
        {
            ChartTheme.DrawEmpty(context, plot);
            return;
        }
        var grid = new Pen(ChartTheme.GridBrush, 1);

        // Vertical grid and x labels; labels that would run into the previous one are skipped.
        var ticks = data.XTicks ?? Steps(data.XMin, data.XMax, data.XStep);
        if (zoomed && data.XTicks is null) ticks = Steps(Math.Ceiling(xMin / NiceStep(xSpan)) * NiceStep(xSpan), xMax, NiceStep(xSpan));
        var lastLabelRight = double.NegativeInfinity;
        foreach (var x in ticks)
        {
            if (x < xMin - xSpan * 1e-9 || x > xMax + xSpan * 1e-9) continue;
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
        // Zoomed in, the grid gets its own round step and enough decimals to tell the lines apart.
        var yStep = zoomed && !log ? NiceStep(yMax - yMin) : data.YStep;
        var yFormat = zoomed && !log ? "0." + new string('0', Math.Clamp((int)Math.Ceiling(-Math.Log10(yStep) - 1e-9), 0, 6)) : data.YFormat;
        if (yFormat == "0.") yFormat = "0";
        var yLines = log ? Decades(yMin, yMax)
            : zoomed ? Steps(Math.Ceiling(yMin / yStep - 1e-9) * yStep, yMax, yStep)
            : Steps(data.YMin, data.YMax, data.YStep);
        foreach (var y in yLines)
        {
            var py = Math.Round(MapY(y)) + 0.5;
            context.DrawLine(grid, new Point(plot.Left, py), new Point(plot.Right, py));
            var text = ChartTheme.Format(y.ToString(log ? "0.####" : yFormat, CultureInfo.InvariantCulture), 10);
            context.DrawText(text, new Point(plot.Left - 6 - text.Width, py - text.Height / 2));
        }
        context.DrawRectangle(null, new Pen(ChartTheme.AxisBrush, 1), plot);

        if (data.Reference is { } reference && reference >= yMin && reference <= yMax)
        {
            var py = Math.Round(MapY(reference)) + 0.5;
            context.DrawLine(new Pen(ChartTheme.ReferenceBrush, 1, new DashStyle([4, 4], 0)), new Point(plot.Left, py), new Point(plot.Right, py));
        }

        if (data.ErrorBars is { Count: > 0 } errorBars && !log)
        {
            DrawErrorBars(context, data, errorBars, plot, MapX, MapY, yMin, yMax);
        }

        using (context.PushClip(zoomed ? plot : plot.Inflate(4)))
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
            if (zoomed && (last.X < plot.Left - 1 || last.X > plot.Right + 1)) continue;
            var text = ChartTheme.Format(line.Tag, 11, new SolidColorBrush(line.Color), bold: true);
            context.DrawText(text, new Point(Math.Min(last.X + 5, Bounds.Width - text.Width), Math.Clamp(last.Y, plot.Top, plot.Bottom) - text.Height / 2));
        }

        if (FocusX is { } focus) DrawFocus(context, data, plot, MapX, MapY, focus);
        if (LiveX is { } live && live >= xMin && live <= xMax)
        {
            var gap = VisibleXs(data).Where(v => Math.Abs(v - live) > 1e-9).Select(v => Math.Abs(MapX(v) - MapX(live))).DefaultIfEmpty(30).Min();
            ChartTheme.DrawLiveMarker(context, plot, MapX(live), Math.Clamp(gap / 2, 3, 14), _pulse.Value);
        }
        if (_dragStart is { } dragStart)
        {
            ChartTheme.DrawZoomBox(context, new Rect(Clamp(dragStart), _dragEnd));
        }
        else
        {
            DrawHover(context, data, plot, MapX, MapY);
        }
        if (zoomed) ChartTheme.DrawZoomedHint(context, plot);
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
        // Last, so its help box is above everything else.
        ChartTheme.DrawZoomHelp(context, HelpGlyph, _pointer, Bounds.Width);

        List<Point> Mapped(ChartLine line) => line.Points
            .Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))
            .Select(p => new Point(MapX(p.X), MapY(log ? Math.Max(p.Y, yMin * 0.5) : Math.Clamp(p.Y, yMin - ySpan, yMax + ySpan))))
            .ToList();
    }

    /// <summary>
    /// Chart focus: dims the plot outside the band of the focused step, marks each line's value
    /// there and puts an accent tab under the axis.
    /// </summary>
    private static void DrawFocus(DrawingContext context, ChartData data, Rect plot, Func<double, double> mapX, Func<double, double> mapY, double focus)
    {
        var xs = data.Lines.SelectMany(l => l.Points).Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).Select(p => p.X).Distinct().OrderBy(x => x).ToList();
        if (xs.Count == 0 || !xs.Any(x => Math.Abs(x - focus) < 1e-6)) return;
        var px = mapX(focus);
        var gaps = xs.Where(x => Math.Abs(x - focus) >= 1e-6).Select(x => Math.Abs(mapX(x) - px)).DefaultIfEmpty(40).Min();
        var band = Math.Clamp(gaps / 2, 4, 30);
        if (px - band > plot.Left) context.DrawRectangle(ChartTheme.FocusVeil, null, new Rect(plot.Left, plot.Top, px - band - plot.Left, plot.Height));
        if (px + band < plot.Right) context.DrawRectangle(ChartTheme.FocusVeil, null, new Rect(px + band, plot.Top, plot.Right - px - band, plot.Height));
        foreach (var line in data.Lines)
        {
            var hit = line.Points.Where(p => Math.Abs(p.X - focus) < 1e-6 && double.IsFinite(p.Y)).Select(p => (double?)p.Y).FirstOrDefault();
            if (hit is not { } value) continue;
            var py = mapY(value);
            if (py < plot.Top - 4 || py > plot.Bottom + 4) continue;
            context.DrawEllipse(new SolidColorBrush(line.Color), new Pen(ChartTheme.AccentBrush, 2), new Point(px, py), 5, 5);
        }
        context.DrawRectangle(ChartTheme.AccentBrush, null, new Rect(px - band, plot.Bottom + 1, band * 2, 3));
    }

    /// <summary>A crosshair at the measured step nearest the pointer, with every line's value there.</summary>
    private void DrawHover(DrawingContext context, ChartData data, Rect plot, Func<double, double> mapX, Func<double, double> mapY)
    {
        if (_pointer is not { } pointer || !plot.Inflate(4).Contains(pointer)) return;
        var xs = VisibleXs(data);
        if (xs.Count == 0) return;
        var x = xs.MinBy(v => Math.Abs(mapX(v) - pointer.X));
        var px = Math.Round(mapX(x)) + 0.5;
        context.DrawLine(new Pen(ChartTheme.TextBrush, 1, new DashStyle([2, 3], 0)), new Point(px, plot.Top), new Point(px, plot.Bottom));

        var rows = new List<(Color Color, FormattedText Text)>();
        foreach (var line in data.Lines)
        {
            var hit = line.Points.Where(p => p.X == x && double.IsFinite(p.Y)).Select(p => (double?)p.Y).FirstOrDefault();
            if (hit is not { } value) continue;
            var py = mapY(value);
            if (py >= plot.Top - 4 && py <= plot.Bottom + 4)
            {
                context.DrawEllipse(new SolidColorBrush(line.Color), new Pen(ChartTheme.TextBrush, 1.5), new Point(px, py), 4.5, 4.5);
            }
            rows.Add((line.Color, ChartTheme.Format($"{line.Name}  {value.ToString(data.ValueFormat, CultureInfo.InvariantCulture)}", 11, ChartTheme.TextBrush)));
        }
        if (rows.Count == 0) return;
        var title = ChartTheme.Format(x.ToString("0.##", CultureInfo.InvariantCulture) + data.XUnit, 11, ChartTheme.TextBrush, bold: true);
        FormattedText? note = null;
        if (data.HoverNotes is { } notes && notes.TryGetValue(x, out var noteText) && noteText.Length > 0)
        {
            note = ChartTheme.Format(noteText, 10, ChartTheme.MutedBrush);
            note.MaxTextWidth = 340;
        }
        var width = Math.Max(Math.Max(title.Width, rows.Max(r => r.Text.Width + 14)), note?.Width ?? 0) + 16;
        var height = 8 + title.Height + rows.Sum(r => r.Text.Height) + (note is null ? 0 : note.Height + 4) + 6;
        var bx = px + 12 + width > plot.Right ? px - 12 - width : px + 12;
        var by = Math.Clamp(pointer.Y - height / 2, plot.Top, Math.Max(plot.Top, plot.Bottom - height));
        var box = new Rect(bx, by, width, height);
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#202122")), new Pen(ChartTheme.AxisBrush, 1), box, 4, 4);
        context.DrawText(title, new Point(bx + 8, by + 4));
        var cursor = by + 4 + title.Height + 2;
        foreach (var (color, text) in rows)
        {
            context.DrawRectangle(new SolidColorBrush(color), null, new Rect(bx + 8, cursor + text.Height / 2 - 3, 6, 6));
            context.DrawText(text, new Point(bx + 20, cursor));
            cursor += text.Height;
        }
        if (note is not null) context.DrawText(note, new Point(bx + 8, cursor + 4));
    }

    /// <summary>
    /// Thin error bars under the lines at low opacity. An end beyond the visible axis is left open
    /// (no cap), so a clipped bar never reads as its size.
    /// </summary>
    private static void DrawErrorBars(DrawingContext context, ChartData data, IReadOnlyList<ChartErrorBar> bars, Rect plot,
        Func<double, double> mapX, Func<double, double> mapY, double yMin, double yMax)
    {
        var pxPerUnit = plot.Height / (yMax - yMin);
        using (context.PushClip(plot))
        using (context.PushOpacity(0.55))
        {
            foreach (var bar in bars)
            {
                var halves = new[] { bar.HalfR, bar.HalfG, bar.HalfB };
                if (!halves.All(h => double.IsFinite(h) && h > 0)) continue;
                var px = Math.Round(mapX(bar.X)) + 0.5;
                IEnumerable<(Color Color, double Half, double Dx)> whiskers = (halves.Max() - halves.Min()) * pxPerUnit < 1
                    ? [(ChartTheme.Muted, halves.Max(), 0)]
                    : [(ChartTheme.Red, bar.HalfR, -3), (ChartTheme.Green, bar.HalfG, 0), (ChartTheme.Blue, bar.HalfB, 3)];
                foreach (var (color, half, dx) in whiskers)
                {
                    var pen = new Pen(new SolidColorBrush(color), 1.5);
                    var x = px + dx;
                    var hi = bar.Center + half;
                    var lo = bar.Center - half;
                    var yHi = mapY(hi);
                    var yLo = mapY(lo);
                    context.DrawLine(pen, new Point(x, yHi), new Point(x, yLo));
                    if (hi <= yMax) context.DrawLine(pen, new Point(x - 3, yHi), new Point(x + 3, yHi));
                    if (lo >= yMin) context.DrawLine(pen, new Point(x - 3, yLo), new Point(x + 3, yLo));
                }
            }
        }
        if (data.ErrorBarLegend.Length > 0)
        {
            var text = ChartTheme.Format(data.ErrorBarLegend, 9, ChartTheme.MutedBrush);
            context.DrawText(text, new Point(plot.Right - 6 - text.Width, plot.Top + 4));
        }
    }

    /// <summary>A round grid step (1, 2, 2.5 or 5 times a power of ten) giving four to eight divisions.</summary>
    internal static double NiceStep(double span)
    {
        if (!(span > 0) || !double.IsFinite(span)) return 1;
        var raw = span / 8;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 })
            if (m * magnitude >= raw * 0.999) return m * magnitude;
        return 10 * magnitude;
    }

    private static IEnumerable<double> Decades(double min, double max)
    {
        for (var e = Math.Floor(Math.Log10(min)); e <= Math.Ceiling(Math.Log10(max)); e++)
        {
            var v = Math.Pow(10, e);
            if (v >= min * 0.999 && v <= max * 1.001) yield return v;
        }
    }

    private static IEnumerable<double> Steps(double min, double max, double step)
    {
        if (!(step > 0)) yield break;
        var count = (int)Math.Floor((max - min) / step + 1e-9);
        for (var i = 0; i <= count; i++) yield return min + i * step;
    }
}
