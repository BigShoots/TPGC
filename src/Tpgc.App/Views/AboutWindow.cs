using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Tpgc.App.Views;

/// <summary>Help, About: the product name, version, what it does, the project page and the licence.</summary>
public sealed class AboutWindow : Window
{
    private static readonly Uri ProjectPage = new("https://github.com/BigShoots/TPGC");
    private static readonly Uri LicencePage = new("https://github.com/BigShoots/TPGC/blob/main/LICENSE");

    public AboutWindow(string version)
    {
        Title = "About TPGC";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        using var logoStream = AssetLoader.Open(new Uri("avares://Tpgc.App/Assets/tpgc_logo_dark.png"));
        var logo = new Bitmap(logoStream);
        Closed += (_, _) => logo.Dispose();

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
                    new Image
                    {
                        Source = logo,
                        Stretch = Stretch.Uniform,
                    },
                    new TextBlock { Text = "Test Pattern Generator and Calibration", Classes = { "muted" } },
                    new TextBlock { Text = $"Version {version}", Classes = { "muted" } },
                    new TextBlock { Text = "Use TPGC with a meter and pattern generator to measure greyscale and colour. You can also build 3D LUTs, create display profiles, and calibrate LG TVs.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) },
                    new HyperlinkButton { Content = "github.com/BigShoots/TPGC", NavigateUri = ProjectPage, Padding = new Thickness(0) },
                    new TextBlock { Text = "TPGC is free software, released under the GNU General Public License v3.0. It comes with no warranty.", TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, Margin = new Thickness(0, 8, 0, 0) },
                    new HyperlinkButton { Content = "Read the licence", NavigateUri = LicencePage, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 8) },
                    close,
                },
            },
        };
        PopupTitleBar.Apply(this);
    }
}
