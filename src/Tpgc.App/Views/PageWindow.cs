using System;
using Avalonia;
using Avalonia.Controls;
using Tpgc.App.Services;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

/// <summary>
/// A device or settings page in its own window, opened from the main window's menus. The window is as
/// tall as the page needs and follows it when parts appear or go, up to the height of the screen; after
/// that, and once the user has resized it, the page scrolls. Sessions keeps a fixed size because its
/// lists fill whatever they are given.
/// </summary>
public sealed class PageWindow : Window
{
    private const double ScreenMargin = 24;

    public PageWindow(PageViewModel page)
    {
        Title = page.Title + " - TPGC";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        double zoom = UiPreferences.Zoom;
        double width = page.Title switch
        {
            "LG TV" => 1004,
            "Pattern Generator" => 800,
            "Sessions" => 1080,
            "Measurement Options" => 742,
            _ => 720,
        };
        Width = width * zoom;
        MinWidth = 560;
        if (page.Title == "Sessions")
        {
            Height = 640 * zoom;
            MinHeight = 400;
        }
        else
        {
            MinHeight = 120;
            SizeToContent = SizeToContent.Height;
        }
        Content = new Border { Classes = { "window-body" }, Child = new ContentControl { Content = page } };
        UiPreferences.Follow(this);
        PopupTitleBar.Apply(this);
    }

    /// <summary>Limits the window to the screen it opens on. Call before showing it.</summary>
    public void FitTo(Window owner)
    {
        if ((owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary) is not { } screen) return;
        double height = screen.WorkingArea.Height / screen.Scaling - 2 * ScreenMargin;
        double width = screen.WorkingArea.Width / screen.Scaling - 2 * ScreenMargin;
        if (Width > width) Width = Math.Max(MinWidth, width);
        if (SizeToContent == SizeToContent.Manual) Height = Math.Min(Height, height);
        else MaxHeight = Math.Max(MinHeight, height);
        Resized += (_, e) =>
        {
            // The user took over the size, so the screen limit goes too.
            if (e.Reason == WindowResizeReason.User) MaxHeight = double.PositiveInfinity;
            else KeepOnScreen();
        };
    }

    // A page that grows (a TV connects, HDR10 is chosen) must not push its end below the screen.
    private void KeepOnScreen()
    {
        if (WindowState != WindowState.Normal || Screens.ScreenFromWindow(this) is not { } screen) return;
        int margin = (int)(ScreenMargin * screen.Scaling);
        int height = (int)((FrameSize?.Height ?? ClientSize.Height) * screen.Scaling);
        int bottom = screen.WorkingArea.Bottom - margin;
        if (Position.Y + height <= bottom) return;
        Position = new PixelPoint(Position.X, Math.Max(screen.WorkingArea.Y, bottom - height));
    }
}
