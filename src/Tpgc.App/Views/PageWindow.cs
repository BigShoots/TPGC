using Avalonia;
using Avalonia.Controls;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

/// <summary>A device or settings page in its own window, opened from the main window's menus.</summary>
public sealed class PageWindow : Window
{
    public PageWindow(PageViewModel page)
    {
        Title = page.Title + " - TPGC";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        (Width, Height) = page.Title switch
        {
            "LG TV" => (1180, 860),
            "Pattern Generator" => (880, 780),
            "Output Signal" => (720, 820),
            "Sessions" => (1080, 640),
            "Measurement Options" => (760, 900),
            _ => (720, 560),
        };
        MinWidth = 560;
        MinHeight = 400;
        if (page is OutputPageViewModel output) FitOutput(output);
        Content = new Border { Classes = { "window-body" }, Child = new ContentControl { Content = page } };
        Tpgc.App.Services.UiPreferences.Follow(this);
        PopupTitleBar.Apply(this);
    }

    /// <summary>
    /// Output Signal holds one note until a PGenerator is attached: open compact, and grow to the
    /// full form when a device appears.
    /// </summary>
    private void FitOutput(OutputPageViewModel output)
    {
        const double full = 820;
        if (!output.HasDevice) Height = MinHeight;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(OutputPageViewModel.HasDevice) && output.HasDevice && Height < full) Height = full;
        }
        output.PropertyChanged += Changed;
        Closed += (_, _) => output.PropertyChanged -= Changed;
    }
}
