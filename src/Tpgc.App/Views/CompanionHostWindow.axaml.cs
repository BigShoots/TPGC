using System.Linq;
using Avalonia.Controls;
using Tpgc.App.Services;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

/// <summary>TPGC Companion: this computer shows the patches of TPGC on another computer.</summary>
public partial class CompanionHostWindow : Window
{
    public CompanionHostWindow()
    {
        InitializeComponent();
        UiPreferences.Follow(this);
        // Run on its own (TPGC --companion) the main window never opens, so list the displays here.
        DisplayCatalog.Provider ??= () => [];
        if (!DisplayCatalog.List().Any())
            DisplayCatalog.Provider = () => Screens.All
                .Select((screen, index) =>
                {
                    var name = string.IsNullOrWhiteSpace(screen.DisplayName) ? $"Display {index + 1}" : screen.DisplayName!;
                    return new DisplayChoice(name, $"{name} ({screen.Bounds.Width} x {screen.Bounds.Height}{(screen.IsPrimary ? ", main display" : "")})", screen.IsPrimary);
                })
                .ToList();
        Opened += (_, _) =>
        {
            if (DataContext is not CompanionHostViewModel model) return;
            model.RefreshDisplaysCommand.Execute(null);
            if (model.StartCommand.CanExecute(null)) model.StartCommand.Execute(null);
        };
        Closed += async (_, _) =>
        {
            if (DataContext is CompanionHostViewModel model) await model.DisposeAsync();
        };
    }
}
