using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.Views;

/// <summary>
/// Tells the user to put the TV in the signal and picture mode of the run before the TV's own
/// pattern generator is used: play the picture mode clip for that signal from a USB stick on
/// repeat, then pick the picture mode. Continue or Cancel; the clips can be copied from here.
/// </summary>
public sealed class PictureModeClipWindow : Window
{
    private bool _confirmed;

    /// <summary>The folder the clips are installed in.</summary>
    public static string ClipFolder => Path.Combine(Tpgc.App.Services.AppPaths.InstallDirectory, "ModeClips");

    private PictureModeClipWindow(SignalMode signal, double? masteringPeak, string? tvState)
    {
        var clip = LgPictureModeClips.For(signal, masteringPeak);
        var name = LgPictureModeClips.SignalName(signal);
        Title = $"Put the TV in {name}";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted", "small" }, IsVisible = false };
        var copy = new Button { Content = "Copy clips to a USB stick..." };
        var ok = new Button { Content = "Continue", IsDefault = true, MinWidth = 80, Classes = { "accent" } };
        copy.Click += async (_, _) =>
        {
            // The window stays until the copy has finished.
            copy.IsEnabled = ok.IsEnabled = false;
            try
            {
                await CopyToUsbAsync(this, text =>
                {
                    status.Text = text;
                    status.IsVisible = text.Length > 0;
                });
            }
            finally
            {
                copy.IsEnabled = ok.IsEnabled = true;
            }
        };
        ok.Click += (_, _) =>
        {
            _confirmed = true;
            Close();
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
        cancel.Click += (_, _) => Close();
        var buttons = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(copy, Dock.Left);
        buttons.Children.Add(copy);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(ok);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);

        var steps = new StackPanel { Spacing = 6 };
        steps.Children.Add(Step(1, Plain("Copy the picture mode clips to a USB stick and plug it into the TV.")));
        steps.Children.Add(Step(2, Plain("On the TV, play "), Bold(clip.FileName), Plain(" from the stick and turn on Repeat in the player.")));
        steps.Children.Add(Step(3, Plain("While it plays, choose the picture mode to calibrate (for example Filmmaker Mode or Cinema) in the TV's picture settings. "
            + $"The TV keeps separate {name} picture modes, so this is the one the calibration goes into.")));
        steps.Children.Add(Step(4, Plain("Leave the clip playing until TPGC has finished. The patches are drawn over it.")));

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = Title, FontSize = 15, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "The TV's own pattern generator draws over whatever the TV is playing and uses its signal and picture mode. "
                         + $"The TV needs {name} video before TPGC measures. If an HDMI source already sends {name}, keep it on and continue. Otherwise play a clip:",
                },
                steps,
            },
        };
        foreach (var other in LgPictureModeClips.Alternatives(clip))
            body.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Classes = { "muted", "small" },
                Text = $"If the TV does not switch to {name} with that clip, play {other.FileName} instead.",
            });
        if (!string.IsNullOrWhiteSpace(tvState))
            body.Children.Add(new Border { Classes = { "info" }, Child = new TextBlock { Text = tvState, TextWrapping = TextWrapping.Wrap, FontSize = 12 } });
        body.Children.Add(status);
        body.Children.Add(buttons);
        Content = new Border { Classes = { "window-body" }, Padding = new Thickness(20), Child = body };
        PopupTitleBar.Apply(this);
    }

    private static Run Plain(string text) => new(text);

    private static Run Bold(string text) => new(text) { FontWeight = FontWeight.SemiBold };

    private static Control Step(int number, params Inline[] text)
    {
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
        line.Inlines!.AddRange(text);
        var row = new DockPanel();
        var index = new TextBlock { Text = $"{number}.", Width = 20, FontWeight = FontWeight.SemiBold };
        DockPanel.SetDock(index, Dock.Left);
        row.Children.Add(index);
        row.Children.Add(line);
        return row;
    }

    /// <summary>Asks the user to put the TV in <paramref name="signal"/>; true to go on.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, SignalMode signal, double? masteringPeak, string? tvState)
    {
        var window = new PictureModeClipWindow(signal, masteringPeak, tvState);
        await window.ShowDialog(owner);
        return window._confirmed;
    }

    /// <summary>
    /// Asks for the USB stick (a folder) and copies every clip into a "TPGC picture mode clips" folder on it.
    /// <paramref name="report"/> gets progress and the result; an empty text clears it.
    /// </summary>
    public static async Task CopyToUsbAsync(TopLevel owner, Action<string> report)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the USB stick to copy the picture mode clips to",
            AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } destination)
        {
            report("");
            return;
        }
        try
        {
            var target = await LgPictureModeClips.CopyAsync(ClipFolder, destination,
                new Progress<string>(file => report($"Copying {file}...")));
            report($"Copied to {target}. Eject the stick before unplugging it.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            report("The clips could not be copied: " + error.Message);
        }
    }
}
