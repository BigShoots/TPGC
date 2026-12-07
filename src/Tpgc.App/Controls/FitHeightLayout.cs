using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tpgc.App.Controls;

/// <summary>Fits a settings form to the available height while keeping a minimum readable scale.</summary>
public sealed class FitHeightLayout : LayoutTransformControl
{
    private const double MinimumScale = 0.75;
    private double _scale = 1;

    public static readonly StyledProperty<double> AvailableHeightProperty =
        AvaloniaProperty.Register<FitHeightLayout, double>(nameof(AvailableHeight));

    static FitHeightLayout() => AffectsMeasure<FitHeightLayout>(AvailableHeightProperty);

    public double AvailableHeight
    {
        get => GetValue(AvailableHeightProperty);
        set => SetValue(AvailableHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Measure at the unscaled column width so text wrapping cannot cause the fit to oscillate.
        Child?.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        var naturalHeight = Child?.DesiredSize.Height ?? 0;
        var scale = AvailableHeight > 0 && naturalHeight > 0
            ? Math.Clamp(AvailableHeight / naturalHeight, MinimumScale, 1)
            : 1;
        if (Math.Abs(scale - _scale) > 0.001)
        {
            _scale = scale;
            LayoutTransform = scale == 1 ? null : new ScaleTransform(scale, scale);
        }
        return base.MeasureOverride(availableSize);
    }
}
