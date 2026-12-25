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
}
