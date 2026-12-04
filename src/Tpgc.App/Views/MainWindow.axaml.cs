using System.Linq;
using Avalonia.Controls;
using Tpgc.App.Services;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class MainWindow : Window
{
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        DisplayCatalog.Provider = () => Screens.All
            .Select((screen, index) =>
            {
                var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? $"Display {index + 1}" : screen.DisplayName!;
                var size = $"{screen.Bounds.Width} x {screen.Bounds.Height}";
                return new DisplayChoice(name, $"{name} ({size}{(screen.IsPrimary ? ", main display" : "")})", screen.IsPrimary);
            })
            .ToList();
        Closing += async (_, e) =>
        {
            // Stop the patch generator before the window goes away.
            if (_closing || DataContext is not MainViewModel model) return;
            e.Cancel = true;
            _closing = true;
            await model.Meters.CloseAsync();
            await model.Generators.StopAsync();
            await model.Lg.DisconnectAsync();
            Close();
        };
    }
}
