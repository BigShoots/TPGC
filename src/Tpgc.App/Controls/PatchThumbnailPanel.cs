using System;
using Avalonia;
using Avalonia.Controls;

namespace Tpgc.App.Controls;

/// <summary>Fills the strip with equally wide thumbnails while their labels have room to read.</summary>
public sealed class PatchThumbnailPanel : Panel
{
    public const double Spacing = 4;
    private const double MinimumWidth = 66;
    private const double MaximumWidth = 144;

    public static readonly StyledProperty<double> ViewportWidthProperty =
        AvaloniaProperty.Register<PatchThumbnailPanel, double>(nameof(ViewportWidth));

    static PatchThumbnailPanel() => AffectsMeasure<PatchThumbnailPanel>(ViewportWidthProperty);

    public double ViewportWidth
    {
        get => GetValue(ViewportWidthProperty);
        set => SetValue(ViewportWidthProperty, value);
    }

    internal static double TileWidth(double viewportWidth, int count) => count <= 0
        ? MinimumWidth
        : Math.Clamp((viewportWidth - (count - 1) * Spacing) / count, MinimumWidth, MaximumWidth);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = TileWidth(ViewportWidth, Children.Count);
        double height = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(StripWidth(width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = TileWidth(ViewportWidth, Children.Count);
        // Small sets stay centred instead of turning two or three patches into very wide banners.
        double x = Math.Max(0, (finalSize.Width - StripWidth(width)) / 2);
        foreach (var child in Children)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + Spacing;
        }
        return finalSize;
    }

    private double StripWidth(double tileWidth) =>
        Children.Count == 0 ? 0 : Children.Count * tileWidth + (Children.Count - 1) * Spacing;
}
