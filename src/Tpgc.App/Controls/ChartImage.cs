using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Tpgc.App.Controls;

/// <summary>Draws a chart control off screen to a PNG, for reports.</summary>
public static class ChartImage
{
    /// <param name="chart">A chart control that is not on screen.</param>
    /// <param name="width">Width in device-independent pixels.</param>
    /// <param name="height">Height in device-independent pixels.</param>
    /// <param name="scale">Pixels per device-independent pixel; 2 keeps text sharp when printed.</param>
    public static byte[] Render(Control chart, double width, double height, double scale = 2)
    {
        // The scale is a layout transform on a 96 DPI bitmap. A high-DPI bitmap scales text drawn
        // after a pushed clip twice, which threw legends and tags off the picture.
        chart.Width = width;
        chart.Height = height;
        var root = new LayoutTransformControl
        {
            LayoutTransform = new ScaleTransform(scale, scale),
            Child = new Border { Background = ChartTheme.PlotBrush, Child = chart },
        };
        var size = new Size(width * scale, height * scale);
        root.Measure(size);
        root.Arrange(new Rect(size));
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height), new Vector(96, 96));
        ChartTheme.IsPicture = true;
        try { bitmap.Render(root); }
        finally { ChartTheme.IsPicture = false; }
        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }
}
