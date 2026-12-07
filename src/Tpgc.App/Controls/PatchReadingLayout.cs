using System;
using Avalonia;
using Avalonia.Controls;

namespace Tpgc.App.Controls;

/// <summary>Places patch values on the left and the bars on the right, with a stacked layout when the pane is narrow.</summary>
public sealed class PatchReadingLayout : Panel
{
    private const double Gap = 12;
    private const double MinimumDetailWidth = 260;

    public static readonly StyledProperty<double> MinimumBarsWidthProperty =
        AvaloniaProperty.Register<PatchReadingLayout, double>(nameof(MinimumBarsWidth), 240);

    static PatchReadingLayout() => AffectsMeasure<PatchReadingLayout>(MinimumBarsWidthProperty);

    public double MinimumBarsWidth
    {
        get => GetValue(MinimumBarsWidthProperty);
        set => SetValue(MinimumBarsWidthProperty, value);
    }

    private double SideBySideWidth => MinimumDetailWidth + Gap + MinimumBarsWidth;

    private double DetailWidth(double width) =>
        Math.Clamp(width * 0.49, MinimumDetailWidth, Math.Min(400, width - Gap - MinimumBarsWidth));

    protected override Size MeasureOverride(Size availableSize)
    {
        var details = Children[0];
        var bars = Children[1];
        if (!bars.IsVisible)
        {
            details.Measure(availableSize);
            return details.DesiredSize;
        }

        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : SideBySideWidth;
        var beside = width >= SideBySideWidth;
        var detailsWidth = beside ? DetailWidth(width) : width;
        var barsWidth = beside ? width - detailsWidth - Gap : width;
        details.Measure(new Size(detailsWidth, double.PositiveInfinity));
        bars.Measure(new Size(barsWidth, double.PositiveInfinity));
        var height = beside ? Math.Max(details.DesiredSize.Height, bars.DesiredSize.Height)
            : details.DesiredSize.Height + Gap + bars.DesiredSize.Height;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var details = Children[0];
        var bars = Children[1];
        if (!bars.IsVisible)
        {
            details.Arrange(new Rect(finalSize));
        }
        else if (finalSize.Width >= SideBySideWidth)
        {
            var detailsWidth = DetailWidth(finalSize.Width);
            var barsWidth = finalSize.Width - detailsWidth - Gap;
            details.Arrange(new Rect(0, 0, detailsWidth, finalSize.Height));
            bars.Arrange(new Rect(detailsWidth + Gap, 0, barsWidth, finalSize.Height));
        }
        else
        {
            var detailsHeight = details.DesiredSize.Height;
            details.Arrange(new Rect(0, 0, finalSize.Width, detailsHeight));
            bars.Arrange(new Rect(0, detailsHeight + Gap, finalSize.Width,
                Math.Max(0, finalSize.Height - detailsHeight - Gap)));
        }
        return finalSize;
    }
}
