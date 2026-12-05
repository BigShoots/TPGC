using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tpgc.App.Views;

/// <summary>Help, About: the product name, version and what it does.</summary>
public sealed class AboutWindow : Window
{
    public AboutWindow(string version)
    {
        Title = "About TPGC";
        Width = 440;
        Height = 230;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var close = new Button { Content = "OK", IsDefault = true, IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        Content = new Border
        {
            Classes = { "window-body" },
            Padding = new Thickness(20),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "TPGC", FontSize = 20, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = "Test Pattern Generator and Calibrator", Classes = { "muted" } },
                    new TextBlock { Text = $"Version {version}", Classes = { "muted" } },
                    new TextBlock { Text = "Display calibration with a meter and a pattern generator: greyscale and colour measurement, 3D LUTs, display profiles and LG TV calibration.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) },
                    close,
                },
            },
        };
    }
}
