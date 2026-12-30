using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using Tpgc.Core.Settings;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tpgc.App.Services;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class MainWindow : Window
{
    private static readonly Uri CoffeeLink = new("https://buymeacoffee.com/bigshoots");
    private readonly Dictionary<PageViewModel, PageWindow> _windows = [];
    private bool _closeInProgress;
    private bool _closeApproved;
    private GridLength _liveInfoWidth = new(290);

    public MainWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsWindows())
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 36;
            WindowDrawnDecorations.SetTitleBarDecorations(this,
                TitleBarDecorations.MinimizeButton | TitleBarDecorations.MaximizeButton | TitleBarDecorations.CloseButton);
            TitleBarDragArea.MinHeight = ExtendClientAreaTitleBarHeightHint;
            TitleBarBrand.IsVisible = true;
            TitleBarDragArea.IsVisible = true;
            CaptionButtonSpace.IsVisible = true;
        }
        UiPreferences.Follow(this);
        DisplayCatalog.Provider = () => Screens.All
            .Select((screen, index) =>
            {
                var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? $"Display {index + 1}" : screen.DisplayName!;
                var size = $"{screen.Bounds.Width} x {screen.Bounds.Height}";
                return new DisplayChoice(name, $"{name} ({size}{(screen.IsPrimary ? ", main display" : "")})", screen.IsPrimary) { Size = $"{screen.Bounds.Width}x{screen.Bounds.Height}" };
            })
            .ToList();
        DisplayCatalog.AppDisplay = () =>
        {
            if (Screens.ScreenFromWindow(this) is not { } on) return null;
            for (var i = 0; i < Screens.All.Count; i++)
                if (Screens.All[i].Bounds == on.Bounds)
                    return string.IsNullOrWhiteSpace(on.DisplayName) ? $"Display {i + 1}" : on.DisplayName;
            return null;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainViewModel model) return;
            model.OpenWindowRequested += OpenPage;
            model.ShowAutoCalWelcome = ShowAutoCalWelcomeAsync;
            model.ShowPictureModeClip = (signal, peak, state) => PictureModeClipWindow.ConfirmAsync(this, signal, peak, state);
            // A development run can show the picture mode reminder (TPGC_DEMO_PICTURE_MODE: Sdr, Hdr10, Hlg or DolbyVision).
            if (System.Enum.TryParse<Tpgc.Core.Patterns.SignalMode>(System.Environment.GetEnvironmentVariable("TPGC_DEMO_PICTURE_MODE"), out var demoSignal))
                Opened += (_, _) => _ = PictureModeClipWindow.ConfirmAsync(this, demoSignal, null,
                    "The TV reports HDR video in picture mode Filmmaker Mode.");
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.LiveInfoOpen)) UpdateLiveInfoPane(model.LiveInfoOpen);
            };
            UpdateLiveInfoPane(model.LiveInfoOpen);
            if (model.StartWindow is { } start) Opened += (_, _) => OpenPage(start);
            Opened += (_, _) => _ = CheckForUpdatesQuietlyAsync(model);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.F11) ToggleFullScreen();
        };
        Opened += OnFirstOpen;
        Closing += OnClosing;
    }

    private void OnFirstOpen(object? sender, EventArgs e)
    {
        Opened -= OnFirstOpen;
        StartupLog.Write("Main window opened");
        // Give layout and rendering priority over starting an external process.
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || DataContext is not MainViewModel model) return;
            var calibration = model.Calibration;
            if (calibration.Meters.Count == 0 && calibration.DetectCommand.CanExecute(null))
                calibration.DetectCommand.Execute(null);
            else
                StartupLog.Write("Skipped automatic meter scan because a scan or other operation already started");
        }, DispatcherPriority.Background);
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeApproved || DataContext is not MainViewModel model) return;
        e.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;
        try
        {
            if (model.Automation.IsLive)
            {
                await MessageWindow.ShowAsync(this, "Automation is running", "Stop the batch on the Automation tab before closing TPGC, so the TV and the generator are put back.");
                return;
            }
            if (!await model.Calibration.FinishMeasurementForCloseAsync())
            {
                await MessageWindow.ShowAsync(this, "Calibration in progress", "Finish or stop the current calibration before closing TPGC.");
                return;
            }
            if (model.Calibration.SaveSessionForClose() is { } problem
                && !await MessageWindow.ConfirmAsync(this, "Session could not be saved",
                    problem + "\n\nKeep TPGC open to retry saving, or close without the unsaved readings.",
                    "Close without saving", "Keep open", defaultToCancel: true))
            {
                return;
            }
            foreach (var window in _windows.Values.ToList()) window.Close();
            await model.Meters.CloseAsync();
            await model.Generators.StopAsync();
            await model.Lg.DisconnectAsync();
            _closeApproved = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
        }
        catch (Exception error)
        {
            await MessageWindow.ShowAsync(this, "Could not close TPGC", error.Message, error: true);
        }
        finally
        {
            _closeInProgress = false;
        }
    }

    private void UpdateLiveInfoPane(bool open)
    {
        var pane = MainWorkspace.ColumnDefinitions[2];
        if (!open && pane.Width.Value > 0) _liveInfoWidth = pane.Width;
        MainWorkspace.ColumnDefinitions[1].Width = new GridLength(open ? 6 : 0);
        pane.Width = open ? _liveInfoWidth : new GridLength(0);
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
        window.FitTo(this);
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

    private async void OnFullAutoCalReports(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel model) await new PastReportsWindow { DataContext = model.Calibration.PastReportsDialog() }.ShowDialog(this);
    }

    private async void OnDiagnosticBundle(object? sender, RoutedEventArgs e) => await SaveDiagnosticsAsync(false);

    private async void OnSubmitLogs(object? sender, RoutedEventArgs e) => await SaveDiagnosticsAsync(true);

    private async Task SaveDiagnosticsAsync(bool forSharing)
    {
        var path = await PickSaveAsync("Save diagnostic bundle", $"tpgc-diagnostics-{DateTime.Now:yyyy-MM-dd-HHmm}", ".zip", "Zip archive");
        if (path is null) return;
        try
        {
            var model = DataContext as MainViewModel;
            var sessions = model?.Sessions;
            var lg = model?.LgPage.ModeDiagnostic();
            var version = Version;
            var result = await Task.Run(() => DataBackup.DiagnosticBundle(AppPaths.DataDirectory, path, version,
                lg: lg, includeSettings: !forSharing, meter: model?.Settings,
                autoCal: sessions?.List().Where(s => s.IsAutoCal || s.Title == "LG Auto Cal greyscale")
                    .Select(s => new AutoCalDiagnostic(s.Started.ToUniversalTime(), s.Signal, s.Type == "greyscale", s.ReadingCount))));
            await MessageWindow.ShowAsync(this, "Diagnostic bundle saved", result.Message +
                "\n\nNothing was uploaded. Review the ZIP before attaching it to your TPGC bug report on GitHub.");
        }
        catch (Exception error)
        {
            await MessageWindow.ShowAsync(this, "Diagnostic bundle failed", error.Message, error: true);
        }
    }

    private Task<bool> ShowAutoCalWelcomeAsync() =>
        MessageWindow.ConfirmAsync(this, "Thanks for using TPGC",
            "TPGC is free to use, including AutoCal.\n\nIf you find it useful and want to support my work, you can buy me a coffee. You can also find the link in the Help menu.",
            "Continue", link: new HyperlinkButton { Content = "Buy me a coffee", NavigateUri = CoffeeLink });

    private async void OnBuyMeACoffee(object? sender, RoutedEventArgs e)
    {
        if (!await Launcher.LaunchUriAsync(CoffeeLink))
            Toasts.Show("Couldn't open the support link in your browser.", error: true);
    }

    private UpdateWindow? _updateWindow;

    private void OnCheckForUpdates(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model) return;
        if (_updateWindow is { } open)
        {
            open.Activate();
            return;
        }
        var update = new UpdateViewModel(model.CurrentVersion, model.Settings, model.Store)
        {
            OpenPage = url => Launcher.LaunchUriAsync(new Uri(url)),
            CanExitForInstall = () => model.Calibration.FinishMeasurementForCloseAsync(),
        };
        var window = new UpdateWindow { DataContext = update };
        update.ExitForInstall = () =>
        {
            window.Close();
            Close();
        };
        _updateWindow = window;
        window.Closed += (_, _) => _updateWindow = null;
        window.Show(this);
    }

    /// <summary>At startup, a toast when GitHub has a newer release (unless turned off, or a test run).</summary>
    private static async Task CheckForUpdatesQuietlyAsync(MainViewModel model)
    {
        if (!model.Settings.CheckForUpdatesAtStartup || Environment.GetEnvironmentVariable("TPGC_NO_UPDATE_CHECK") == "1") return;
        if (await UpdateViewModel.QuietCheckAsync(model.CurrentVersion) is { } notice) Toasts.Show(notice);
    }

    private async void OnAbout(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel model) return;
        await new AboutWindow(model.Version).ShowDialog(this);
    }
}
