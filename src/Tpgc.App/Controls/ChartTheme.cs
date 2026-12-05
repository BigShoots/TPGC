using System.Globalization;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>
/// Colours and text used by every chart, so the charts share one look with the application
/// theme: a dark plot area, quiet grid lines and the usual red, green and blue channel colours.
/// </summary>
public static class ChartTheme
{
    public static readonly Color PlotBackground = Color.Parse("#121314");
    public static readonly Color Grid = Color.Parse("#232427");
    public static readonly Color Axis = Color.Parse("#3A3B3D");
    public static readonly Color Label = Color.Parse("#9D9D9D");
    public static readonly Color Text = Color.Parse("#CCCCCC");
    public static readonly Color Reference = Color.Parse("#7A7A7A");

    public static readonly Color Red = Color.Parse("#F14C4C");
    public static readonly Color Green = Color.Parse("#4CAF50");
    public static readonly Color Blue = Color.Parse("#42A5F5");
    public static readonly Color Measured = Color.Parse("#E8E8E8");
    public static readonly Color Target = Color.Parse("#8A8F98");
    public static readonly Color Gamma = Color.Parse("#E2C08D");

    /// <summary>The xyY deviation bars: Δx, Δy and ΔY.</summary>
    public static readonly Color DeltaX = Color.Parse("#FF44BB");
    public static readonly Color DeltaY = Color.Parse("#FFDD44");
    public static readonly Color DeltaLuminance = Color.Parse("#88DDFF");
    public static readonly Color Muted = Color.Parse("#888888");

    public static readonly Color Good = Color.Parse("#4CAF50");
    public static readonly Color Fair = Color.Parse("#FF9800");
    public static readonly Color Poor = Color.Parse("#F44336");

    /// <summary>The selection accent, a lighter tone of the application accent so it reads on the plot.</summary>
    public static readonly Color Accent = Color.Parse("#4AA3D6");

    public static readonly IBrush PlotBrush = new SolidColorBrush(PlotBackground);
    public static readonly IBrush AccentBrush = new SolidColorBrush(Accent);

    /// <summary>Dims the rest of a plot while one step is in focus.</summary>
    public static readonly IBrush FocusVeil = new SolidColorBrush(Color.FromArgb(0x6B, 0x12, 0x13, 0x14));
    public static readonly IBrush GridBrush = new SolidColorBrush(Grid);
    public static readonly IBrush AxisBrush = new SolidColorBrush(Axis);
    public static readonly IBrush MutedBrush = new SolidColorBrush(Muted);
    public static readonly IBrush LabelBrush = new SolidColorBrush(Label);
    public static readonly IBrush TextBrush = new SolidColorBrush(Text);
    public static readonly IBrush ReferenceBrush = new SolidColorBrush(Reference);

    public static readonly Typeface Face = new("Segoe UI, Inter");
    public static readonly Typeface BoldFace = new("Segoe UI, Inter", FontStyle.Normal, FontWeight.SemiBold);

    /// <summary>Colour of a colour error: green below 1 (not visible), amber below 3, red above.</summary>
    public static Color ErrorColor(double deltaE) => deltaE < 1 ? Good : deltaE < 3 ? Fair : Poor;

    public static FormattedText Format(string text, double size = 11, IBrush? brush = null, bool bold = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? BoldFace : Face, size, brush ?? LabelBrush);

    /// <summary>The plot of a chart with nothing to show yet: an outline and a short note in the middle.</summary>
    public static void DrawEmpty(DrawingContext context, Avalonia.Rect plot)
    {
        context.DrawRectangle(null, new Pen(AxisBrush, 1), plot);
        var text = Format("No readings yet", 12);
        context.DrawText(text, new Avalonia.Point(plot.Center.X - text.Width / 2, plot.Center.Y - text.Height / 2));
    }

    /// <summary>A round step for an axis: 1, 2 or 5 times a power of ten.</summary>
    public static double NiceStep(double raw)
    {
        if (!(raw > 0)) return 1;
        var magnitude = System.Math.Pow(10, System.Math.Floor(System.Math.Log10(raw)));
        var fraction = raw / magnitude;
        return (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10) * magnitude;
    }

    /// <summary>How the plot zoom works, shown by the "?" next to the vertical axis.</summary>
    public const string ZoomHelp = "Drag a box inside the plot to show only that section. Scroll on the Y axis to zoom vertically. Double-click the plot or the Y axis to reset.";

    /// <summary>The "?" by the axis; its help box opens while the pointer is over it.</summary>
    public static void DrawZoomHelp(DrawingContext context, Avalonia.Rect glyph, Avalonia.Point? pointer, double width)
    {
        context.DrawEllipse(null, new Pen(MutedBrush, 1), glyph.Center, 6, 6);
        var q = Format("?", 9, MutedBrush, bold: true);
        context.DrawText(q, new Avalonia.Point(glyph.Center.X - q.Width / 2, glyph.Center.Y - q.Height / 2));
        if (pointer is not { } over || !glyph.Inflate(3).Contains(over)) return;
        var help = Format(ZoomHelp, 10, TextBrush);
        help.MaxTextWidth = System.Math.Min(320, System.Math.Max(120, width - glyph.Right - 16));
        var box = new Avalonia.Rect(glyph.Right + 6, glyph.Top, help.Width + 16, help.Height + 10);
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#202122")), new Pen(AxisBrush, 1), box, 4, 4);
        context.DrawText(help, new Avalonia.Point(box.Left + 8, box.Top + 5));
    }

    /// <summary>The note in the plot's bottom right corner while it is zoomed.</summary>
    public static void DrawZoomedHint(DrawingContext context, Avalonia.Rect plot)
    {
        var hint = Format("Zoomed · double-click to reset", 9, TextBrush);
        var at = new Avalonia.Point(plot.Right - 8 - hint.Width, plot.Bottom - 6 - hint.Height);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xD8, 0x20, 0x21, 0x22)), new Pen(AxisBrush, 1),
            new Avalonia.Rect(at.X - 5, at.Y - 2, hint.Width + 10, hint.Height + 4), 3, 3);
        context.DrawText(hint, at);
    }

    /// <summary>The box being dragged out for a zoom.</summary>
    public static void DrawZoomBox(DrawingContext context, Avalonia.Rect box) =>
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x2E, 0x42, 0x85, 0xF4)), new Pen(new SolidColorBrush(Color.Parse("#66A3FF")), 1), box);

    /// <summary>
    /// The marker of the patch being read: an accent band over the plot height with a tab above
    /// it, its strength following <paramref name="pulse"/> (0..1) so it breathes while the meter reads.
    /// </summary>
    public static void DrawLiveMarker(DrawingContext context, Avalonia.Rect plot, double x, double halfWidth, double pulse)
    {
        if (x < plot.Left - 1 || x > plot.Right + 1) return;
        var alpha = (byte)(0x20 + 0x30 * pulse);
        var band = new Avalonia.Rect(x - halfWidth, plot.Top, halfWidth * 2, plot.Height).Intersect(plot);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(alpha, Accent.R, Accent.G, Accent.B)), null, band);
        var line = new Pen(new SolidColorBrush(Color.FromArgb((byte)(0x90 + 0x6F * pulse), Accent.R, Accent.G, Accent.B)), 1.5);
        context.DrawLine(line, new Avalonia.Point(x, plot.Top), new Avalonia.Point(x, plot.Bottom));
        var tab = new StreamGeometry();
        using (var g = tab.Open())
        {
            g.BeginFigure(new Avalonia.Point(x - 5, plot.Top - 7), true);
            g.LineTo(new Avalonia.Point(x + 5, plot.Top - 7));
            g.LineTo(new Avalonia.Point(x, plot.Top - 1));
            g.EndFigure(true);
        }
        context.DrawGeometry(AccentBrush, null, tab);
    }
}
