using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Generators.Manual;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The patch request of "Your own source": a strip under the menu names the patch to show, with
/// its code values and 8-bit video levels, and waits until the operator says it is on screen.
/// </summary>
public partial class ManualPatchPromptViewModel : ObservableObject, IManualPatchPrompt
{
    private TaskCompletionSource<bool>? _step;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShownCommand))]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Codes { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoLevels))]
    public partial string VideoLevels { get; set; } = "";

    public bool HasVideoLevels => VideoLevels.Length > 0;

    [ObservableProperty]
    public partial string Layout { get; set; } = "";

    [ObservableProperty]
    public partial IBrush Swatch { get; set; } = Brushes.Black;

    Task<bool> IManualPatchPrompt.AskAsync(ManualPatch patch, CancellationToken cancellationToken) =>
        Dispatcher.UIThread.InvokeAsync(() => AskAsync(patch, cancellationToken));

    /// <summary>Opens the strip for a patch; true once the operator confirms it, false when they stop.</summary>
    public Task<bool> AskAsync(ManualPatch patch, CancellationToken cancellationToken)
    {
        _step?.TrySetResult(false);
        var step = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _step = step;
        Title = $"Show on your source: {patch.Title}";
        Codes = patch.Codes;
        VideoLevels = patch.VideoLevels;
        Layout = $"{patch.Layout}, {patch.Signal}";
        var (r, g, b) = patch.Fractions;
        Swatch = new SolidColorBrush(Color.FromRgb(Byte(r), Byte(g), Byte(b)));
        IsOpen = true;
        var registration = cancellationToken.Register(() =>
        {
            step.TrySetCanceled(cancellationToken);
            Dispatcher.UIThread.Post(() => { if (_step == step) Close(); });
        });
        return step.Task.ContinueWith(t =>
        {
            registration.Dispose();
            return t;
        }, TaskScheduler.Default).Unwrap();

        // The swatch is a reminder of the colour, drawn with the monitor's usual gamma.
        static byte Byte(double fraction) => (byte)Math.Round(Math.Clamp(fraction, 0, 1) * 255);
    }

    /// <summary>Enter confirms too, but only while a patch is asked for.</summary>
    [RelayCommand(CanExecute = nameof(IsOpen))]
    private void Shown()
    {
        var step = _step;
        Close();
        step?.TrySetResult(true);
    }

    [RelayCommand]
    private void Stop()
    {
        var step = _step;
        Close();
        step?.TrySetResult(false);
    }

    private void Close()
    {
        _step = null;
        IsOpen = false;
    }
}
