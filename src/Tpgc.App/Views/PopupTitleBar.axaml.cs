using Avalonia.Controls;
using Avalonia.Controls.Chrome;

namespace Tpgc.App.Views;

public partial class PopupTitleBar : UserControl
{
    public PopupTitleBar() => InitializeComponent();

    internal static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows() || window.Content is not Control content) return;

        var titleBar = new PopupTitleBar();
        window.ExtendClientAreaToDecorationsHint = true;
        window.ExtendClientAreaTitleBarHeightHint = titleBar.Height;
        var buttons = TitleBarDecorations.CloseButton;
        if (window.CanResize)
            buttons |= TitleBarDecorations.MinimizeButton | TitleBarDecorations.MaximizeButton;
        WindowDrawnDecorations.SetTitleBarDecorations(window, buttons);

        window.Content = null;
        DockPanel.SetDock(titleBar, Dock.Top);
        window.Content = new DockPanel { Children = { titleBar, content } };
    }
}
