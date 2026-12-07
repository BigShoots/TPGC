using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tpgc.App.Views;

/// <summary>A small modal message: a title, a message and OK, or a confirm with a second button.</summary>
public sealed class MessageWindow : Window
{
    private bool _confirmed;

    private MessageWindow(string title, string message, string ok, string? cancel, bool error,
        bool defaultToCancel = false, HyperlinkButton? link = null)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var okButton = new Button { Content = ok, IsDefault = !defaultToCancel, MinWidth = 80, Classes = { "accent" } };
        okButton.Click += (_, _) =>
        {
            _confirmed = true;
            Close();
        };
        buttons.Children.Add(okButton);
        if (cancel is not null)
        {
            var cancelButton = new Button { Content = cancel, IsCancel = true, IsDefault = defaultToCancel, MinWidth = 80 };
            cancelButton.Click += (_, _) => Close();
            buttons.Children.Add(cancelButton);
        }
        else
        {
            okButton.IsCancel = true;
        }
        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = error ? new SolidColorBrush(Color.Parse("#FF6B6B")) : Brushes.White },
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            },
        };
        if (link is not null) body.Children.Add(link);
        body.Children.Add(buttons);
        Content = new Border
        {
            Classes = { "window-body" },
            Padding = new Thickness(20),
            Child = body,
        };
        PopupTitleBar.Apply(this);
    }

    /// <summary>Shows a message with OK.</summary>
    public static Task ShowAsync(Window owner, string title, string message, bool error = false) =>
        new MessageWindow(title, message, "OK", null, error).ShowDialog(owner);

    /// <summary>Asks a question; true when the first button is pressed.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string ok,
        string cancel = "Cancel", bool defaultToCancel = false, HyperlinkButton? link = null)
    {
        var window = new MessageWindow(title, message, ok, cancel, false, defaultToCancel, link);
        await window.ShowDialog(owner);
        return window._confirmed;
    }
}
