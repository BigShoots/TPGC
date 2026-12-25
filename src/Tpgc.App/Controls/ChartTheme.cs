using System.Globalization;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>
/// Colours and text used by every chart, so the charts share one look with the application
/// theme: a dark (or, in the light theme, white) plot area, quiet grid lines and the usual red,
/// green and blue channel colours.
/// </summary>
public static class ChartTheme
{
    internal const double PatchPlotLeft = 40, PatchPlotRight = 10;
    internal const double LinePlotLeft = 44, LinePlotRight = 22;

    /// <summary>True while the light application theme is in use; the colours below follow it.</summary>
    public static bool IsLight { get; private set; }

    /// <summary>Raised after the theme changes, so charts can redraw.</summary>
    public static event System.Action? Changed;

    public static Color PlotBackground { get; private set; }
    public static Color Grid { get; private set; }
    public static Color Axis { get; private set; }
    public static Color Label { get; private set; }
    public static Color Text { get; private set; }
    public static Color Reference { get; private set; }
    public static Color Red { get; private set; }
    public static Color Green { get; private set; }
    public static Color Blue { get; private set; }
    public static Color Measured { get; private set; }
    public static Color Target { get; private set; }
    public static Color Gamma { get; private set; }
    /// <summary>The xyY deviation bars: Δx, Δy and ΔY.</summary>
    public static Color DeltaX { get; private set; }
    public static Color DeltaY { get; private set; }
    public static Color DeltaLuminance { get; private set; }
    public static Color Muted { get; private set; }
    public static Color Good { get; private set; }
    public static Color Fair { get; private set; }
    public static Color Poor { get; private set; }
    /// <summary>The selection accent, a lighter tone of the application accent so it reads on the plot.</summary>
    public static Color Accent { get; private set; }
    /// <summary>CIE chart lines: spectral locus, target gamut and measured gamut.</summary>
    public static Color Locus { get; private set; }
    public static Color Gamut { get; private set; }
    public static Color MeasuredGamut { get; private set; }
    /// <summary>Background of the hover boxes drawn on a plot.</summary>
    public static Color Tooltip { get; private set; }

    public static IBrush PlotBrush { get; private set; } = Brushes.Transparent;
    public static IBrush AccentBrush { get; private set; } = Brushes.Transparent;
    public static IBrush GridBrush { get; private set; } = Brushes.Transparent;
    public static IBrush AxisBrush { get; private set; } = Brushes.Transparent;
    public static IBrush MutedBrush { get; private set; } = Brushes.Transparent;
    public static IBrush LabelBrush { get; private set; } = Brushes.Transparent;
    public static IBrush TextBrush { get; private set; } = Brushes.Transparent;
    public static IBrush ReferenceBrush { get; private set; } = Brushes.Transparent;
    public static IBrush TooltipBrush { get; private set; } = Brushes.Transparent;

    /// <summary>Dims the rest of a plot while one step is in focus.</summary>
    public static IBrush FocusVeil { get; private set; } = Brushes.Transparent;

    static ChartTheme() => Build();

    /// <summary>Switches every chart colour to the light or dark set and tells the charts.</summary>
    public static void SetLight(bool light)
    {
        if (IsLight == light) return;
        IsLight = light;
        Build();
        Changed?.Invoke();
    }

    private static void Build()
    {
        Color Pick(string dark, string light) => Color.Parse(IsLight ? light : dark);
        PlotBackground = Pick("#121314", "#FFFFFF");
        Grid = Pick("#232427", "#E6E8EB");
        Axis = Pick("#3A3B3D", "#B8BCC2");
        Label = Pick("#9D9D9D", "#5A6068");
        Text = Pick("#CCCCCC", "#1F2328");
        Reference = Pick("#7A7A7A", "#8A8F98");
        Red = Pick("#F14C4C", "#D93636");
        Green = Pick("#4CAF50", "#2E8B3A");
        Blue = Pick("#42A5F5", "#1E7BD6");
        Measured = Pick("#E8E8E8", "#2B2F33");
        Target = Pick("#8A8F98", "#8A8F98");
        Gamma = Pick("#E2C08D", "#A8741A");
        DeltaX = Pick("#FF44BB", "#D6249A");
        DeltaY = Pick("#FFDD44", "#B89400");
        DeltaLuminance = Pick("#88DDFF", "#1F95C8");
        Muted = Pick("#888888", "#8A8F98");
        // The error colours of PGenerator+, in both themes.
        Good = Color.Parse("#4CAF50");
        Fair = Color.Parse("#FF9800");
        Poor = Color.Parse("#FF4444");
        Accent = Pick("#4AA3D6", "#22719A");
        Locus = Pick("#8A8A8A", "#7A7F87");
        Gamut = Pick("#E8E8E8", "#3A3F45");
        MeasuredGamut = Pick("#E2C08D", "#A8741A");
        Tooltip = Pick("#202122", "#FFFFFF");
        PlotBrush = new SolidColorBrush(PlotBackground);
        AccentBrush = new SolidColorBrush(Accent);
        GridBrush = new SolidColorBrush(Grid);
        AxisBrush = new SolidColorBrush(Axis);
        MutedBrush = new SolidColorBrush(Muted);
        LabelBrush = new SolidColorBrush(Label);
        TextBrush = new SolidColorBrush(Text);
        ReferenceBrush = new SolidColorBrush(Reference);
        TooltipBrush = new SolidColorBrush(Tooltip);
        FocusVeil = new SolidColorBrush(Color.FromArgb(0x6B, PlotBackground.R, PlotBackground.G, PlotBackground.B));
    }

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

    /// <summary>True while a chart is drawn into a report, where there is nothing to point at or zoom.</summary>
    internal static bool IsPicture { get; set; }

    /// <summary>The "?" by the axis; its help box opens while the pointer is over it.</summary>
    public static void DrawZoomHelp(DrawingContext context, Avalonia.Rect glyph, Avalonia.Point? pointer, double width)
    {
        if (IsPicture) return;
        context.DrawEllipse(null, new Pen(MutedBrush, 1), glyph.Center, 6, 6);
        var q = Format("?", 9, MutedBrush, bold: true);
        context.DrawText(q, new Avalonia.Point(glyph.Center.X - q.Width / 2, glyph.Center.Y - q.Height / 2));
        if (pointer is not { } over || !glyph.Inflate(3).Contains(over)) return;
        var help = Format(ZoomHelp, 10, TextBrush);
        help.MaxTextWidth = System.Math.Min(320, System.Math.Max(120, width - glyph.Right - 16));
        var box = new Avalonia.Rect(glyph.Right + 6, glyph.Top, help.Width + 16, help.Height + 10);
        context.DrawRectangle(TooltipBrush, new Pen(AxisBrush, 1), box, 4, 4);
        context.DrawText(help, new Avalonia.Point(box.Left + 8, box.Top + 5));
    }

    /// <summary>The note in the plot's bottom right corner while it is zoomed.</summary>
    public static void DrawZoomedHint(DrawingContext context, Avalonia.Rect plot)
    {
        var hint = Format("Zoomed · double-click to reset", 9, TextBrush);
        var at = new Avalonia.Point(plot.Right - 8 - hint.Width, plot.Bottom - 6 - hint.Height);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xD8, Tooltip.R, Tooltip.G, Tooltip.B)), new Pen(AxisBrush, 1),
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
    public static void DrawLiveMarker(DrawingContext context, Avalonia.Rect plot, double x, double slotWidth, double pulse)
    {
        if (x < plot.Left - 1 || x > plot.Right + 1) return;
        var halfWidth = Math.Max(3, slotWidth / 2 - 1);
        var alpha = (byte)(0x20 + 0x30 * pulse);
        var band = new Avalonia.Rect(x - halfWidth, plot.Top, halfWidth * 2, plot.Height).Intersect(plot);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(alpha, Accent.R, Accent.G, Accent.B)), null, band);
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
