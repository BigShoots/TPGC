using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Tpgc.App.Services;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class MainWindow : Window
{
    private readonly Dictionary<PageViewModel, PageWindow> _windows = [];
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        UiPreferences.Follow(this);
        DisplayCatalog.Provider = () => Screens.All
            .Select((screen, index) =>
            {
                var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? $"Display {index + 1}" : screen.DisplayName!;
                var size = $"{screen.Bounds.Width} x {screen.Bounds.Height}";
                return new DisplayChoice(name, $"{name} ({size}{(screen.IsPrimary ? ", main display" : "")})", screen.IsPrimary);
            })
            .ToList();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel model) return;
            model.OpenWindowRequested += OpenPage;
            if (model.StartWindow is { } start) Opened += (_, _) => OpenPage(start);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.F11) ToggleFullScreen();
        };
        Closing += async (_, e) =>
        {
            // Stop the patch generator before the window goes away.
            if (_closing || DataContext is not MainViewModel model) return;
            e.Cancel = true;
            _closing = true;
            foreach (var window in _windows.Values.ToList()) window.Close();
            await model.Meters.CloseAsync();
            await model.Generators.StopAsync();
            await model.Lg.DisconnectAsync();
            Close();
        };
    }

    /// <summary>Shows a device or settings page in its own window, or brings it forward when it is open.</summary>
    private void OpenPage(PageViewModel page)
    {
        if (_windows.TryGetValue(page, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var window = new PageWindow(page);
        window.Closed += (_, _) => _windows.Remove(page);
        _windows[page] = window;
        window.Show(this);
    }

    private void ToggleFullScreen() =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    private void OnFullScreen(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model) return;
        await new AboutWindow(model.Version).ShowDialog(this);
    }
}
