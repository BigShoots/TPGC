using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Tpgc.App.Controls;

namespace Tpgc.App.Services;

/// <summary>Applies the dark or light application theme, including the chart colours.</summary>
public static class ThemeService
{
    public const string Dark = "dark";
    public const string Light = "light";

    /// <summary>Normalises a saved value: anything but "light" is dark.</summary>
    public static string Normalize(string? theme) => theme == Light ? Light : Dark;

    public static void Apply(string? theme)
    {
        var light = Normalize(theme) == Light;
        if (Application.Current is { } app)
            app.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        ChartTheme.SetLight(light);
        // Charts draw with the chart colours directly, so they are asked to draw again.
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var window in desktop.Windows)
                foreach (var visual in window.GetVisualDescendants())
                    if (visual is Control control) control.InvalidateVisual();
        }
    }
}
