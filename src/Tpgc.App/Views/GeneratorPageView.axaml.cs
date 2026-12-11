using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Tpgc.App.Views;

public partial class GeneratorPageView : UserControl
{
    public GeneratorPageView()
    {
        InitializeComponent();
    }

    private async void OnCopyModeClips(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || sender is not Button button) return;
        button.IsEnabled = false;
        try
        {
            await PictureModeClipWindow.CopyToUsbAsync(top, text =>
            {
                ModeClipsStatus.Text = text;
                ModeClipsStatus.IsVisible = text.Length > 0;
            });
        }
        finally
        {
            button.IsEnabled = true;
        }
    }
}
