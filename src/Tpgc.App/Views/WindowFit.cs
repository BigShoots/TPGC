using System;
using Avalonia;
using Avalonia.Controls;

namespace Tpgc.App.Views;

/// <summary>Keeps a window that sizes itself to its contents on the screen it opens on.</summary>
internal static class WindowFit
{
    private const double ScreenMargin = 24;

    /// <summary>
    /// Limits the window to the owner's screen; the contents scroll after that. Call before showing it.
    /// </summary>
    public static void FitTo(this Window window, Window owner)
    {
        if ((owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary) is not { } screen) return;
        double height = screen.WorkingArea.Height / screen.Scaling - 2 * ScreenMargin;
        double width = screen.WorkingArea.Width / screen.Scaling - 2 * ScreenMargin;
        if (window.Width > width) window.Width = Math.Max(window.MinWidth, width);
        if (window.SizeToContent == SizeToContent.Manual) window.Height = Math.Min(window.Height, height);
        else window.MaxHeight = Math.Max(window.MinHeight, height);
        window.Resized += (_, e) =>
        {
            // The user took over the size, so the screen limit goes too.
            if (e.Reason == WindowResizeReason.User) window.MaxHeight = double.PositiveInfinity;
            else KeepOnScreen(window);
        };
    }

    // Contents that grow (a TV connects, HDR10 is chosen) must not push the end below the screen.
    private static void KeepOnScreen(Window window)
    {
        if (window.WindowState != WindowState.Normal || window.Screens.ScreenFromWindow(window) is not { } screen) return;
        int margin = (int)(ScreenMargin * screen.Scaling);
        int height = (int)((window.FrameSize?.Height ?? window.ClientSize.Height) * screen.Scaling);
        int bottom = screen.WorkingArea.Bottom - margin;
        if (window.Position.Y + height <= bottom) return;
        window.Position = new PixelPoint(window.Position.X, Math.Max(screen.WorkingArea.Y, bottom - height));
    }
}
