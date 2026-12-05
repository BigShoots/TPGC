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
}
