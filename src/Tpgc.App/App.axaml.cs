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
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = desktop.Args?.Contains(CompanionHostLauncher.Argument, System.StringComparer.OrdinalIgnoreCase) == true
                ? CompanionHostLauncher.CreateStandalone()
                : new MainWindow
                {
                    DataContext = new MainViewModel(),
                };
        }

        base.OnFrameworkInitializationCompleted();
    }
}