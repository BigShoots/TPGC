using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Tpgc.Core.Settings;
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

    private async Task<string?> PickSaveAsync(string title, string name, string extension, string type)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = name,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(type) { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    private string Version => (DataContext as MainViewModel)?.Version ?? "";

    private async void OnExportData(object? sender, RoutedEventArgs e)
    {
        var path = await PickSaveAsync("Export settings and data", $"tpgc-{DateTime.Now:yyyy-MM-dd}", DataBackup.Extension, "TPGC backup");
        if (path is null) return;
        try
        {
            var result = await Task.Run(() => DataBackup.Export(AppPaths.DataDirectory, path, Version));
            await MessageWindow.ShowAsync(this, "Settings and data exported", result.Message);
        }
        catch (Exception error)
        {
            await MessageWindow.ShowAsync(this, "Export failed", error.Message, error: true);
        }
    }

    private async void OnImportData(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import settings and data",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("TPGC backup") { Patterns = ["*" + DataBackup.Extension] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        if (!await MessageWindow.ConfirmAsync(this, "Import settings and data",
                "The backup replaces the settings, sessions, series, profiles and LUTs it contains. The files it replaces are kept in the backups folder of the data folder. TV pairing keys are not in a backup. Restart TPGC after the import.", "Import"))
            return;
        try
        {
            var result = await Task.Run(() => DataBackup.Import(path, AppPaths.DataDirectory));
            await MessageWindow.ShowAsync(this, "Settings and data imported", result.Message);
        }
        catch (Exception error)
        {
            await MessageWindow.ShowAsync(this, "Import failed", error.Message, error: true);
        }
    }

    private async void OnDiagnosticBundle(object? sender, RoutedEventArgs e)
    {
        var path = await PickSaveAsync("Save diagnostic bundle", $"tpgc-diagnostics-{DateTime.Now:yyyy-MM-dd-HHmm}", ".zip", "Zip archive");
        if (path is null) return;
        try
        {
            var result = await Task.Run(() => DataBackup.DiagnosticBundle(AppPaths.DataDirectory, path, Version));
            await MessageWindow.ShowAsync(this, "Diagnostic bundle saved", result.Message);
        }
        catch (Exception error)
        {
            await MessageWindow.ShowAsync(this, "Diagnostic bundle failed", error.Message, error: true);
        }
    }

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model) return;
        await new AboutWindow(model.Version).ShowDialog(this);
    }
}
