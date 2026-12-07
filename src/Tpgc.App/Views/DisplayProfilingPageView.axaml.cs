using System.Threading.Tasks;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Tpgc.App.Services;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class DisplayProfilingPageView : UserControl
{
    public DisplayProfilingPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DisplayProfilingPageViewModel model)
        {
            model.PickSaveFile = PickSaveFileAsync;
            model.PickInstallDisplay = PickInstallDisplayAsync;
        }
    }

    private Task<ProfileDisplay?> PickInstallDisplayAsync(string profile, IReadOnlyList<ProfileDisplay> displays)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return Task.FromResult<ProfileDisplay?>(null);
        var selector = new ComboBox
        {
            ItemsSource = displays,
            SelectedIndex = displays.Count == 1 ? 0 : -1,
            PlaceholderText = "Choose the display that this profile was made for",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var install = new Button { Content = "Install & Apply", Classes = { "accent" }, IsEnabled = selector.SelectedIndex >= 0 };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var dialog = new Window
        {
            Title = "Apply ICC profile",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Classes = { "window-body" },
                Padding = new Thickness(16),
                Child = new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = profile, TextWrapping = TextWrapping.Wrap },
                        selector,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 8,
                            Children = { cancel, install },
                        },
                    },
                },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(selector, "Destination display");
        selector.SelectionChanged += (_, _) => install.IsEnabled = selector.SelectedItem is ProfileDisplay;
        install.Click += (_, _) => dialog.Close(selector.SelectedItem as ProfileDisplay);
        cancel.Click += (_, _) => dialog.Close(null);
        PopupTitleBar.Apply(dialog);
        return dialog.ShowDialog<ProfileDisplay?>(owner);
    }

    private async Task<string?> PickSaveFileAsync(string suggestedName, string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save " + extension,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension + " file") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }
}
