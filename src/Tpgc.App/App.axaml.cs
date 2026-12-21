using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System.Linq;
using Avalonia.Markup.Xaml;
using Tpgc.App.Services;
using Tpgc.App.ViewModels;
using Tpgc.App.Views;

namespace Tpgc.App;

public partial class App : Application
{
    public override void Initialize()
    {
        StartupLog.Write("Loading application resources");
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (desktop.Args?.Contains(CompanionHostLauncher.Argument, System.StringComparer.OrdinalIgnoreCase) == true)
                desktop.MainWindow = CompanionHostLauncher.CreateStandalone();
            else
            {
                StartupLog.Write("Creating main window");
                var window = new MainWindow();
                StartupLog.Write("Loading settings and workspaces");
                window.DataContext = new MainViewModel();
                desktop.MainWindow = window;
                StartupLog.Write("Main window ready to show");
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}