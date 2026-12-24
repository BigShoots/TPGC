using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;
using Tpgc.Meters;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The steps an instrument asks for while it is in use anywhere in the application: the refresh
/// patch is shown without asking, the rest (cover the sensor, the white tile, aim at the screen)
/// appear in a strip under the menu until the operator confirms or cancels them.
/// </summary>
public partial class MeterPromptViewModel : ObservableObject, IMeterPromptHandler
{
    private readonly GeneratorService _generators;
    private readonly AppSettings _settings;
    private TaskCompletionSource? _step;

    public MeterPromptViewModel(GeneratorService generators, AppSettings settings)
    {
        _generators = generators;
        _settings = settings;
    }

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Message { get; set; } = "";

    [ObservableProperty]
    public partial string ContinueLabel { get; set; } = "Continue";

    /// <summary>The title, button and hint for each step.</summary>
    public static (string Title, string Continue, string Hint) Describe(MeterPromptKind kind) => kind switch
    {
        MeterPromptKind.DarkCalibration => ("Meter setup: cover the sensor", "Continue",
            "Close the sensor cap, or lay the meter face down on a dark surface, then continue."),
        MeterPromptKind.WhiteTileCalibration => ("Meter setup: white tile", "Continue",
            "Place the spectrometer flat on its white calibration tile, then continue."),
        MeterPromptKind.CalibrationRetry => ("Meter setup: calibration failed", "Try again",
            "The tile calibration did not succeed. Re-seat the spectrometer on its tile, then try again."),
        MeterPromptKind.PositionOnScreen => ("Meter setup: device ready?", "Device ready",
            "Calibration is done. Aim the meter at the patch area of the screen, then confirm."),
        _ => ("Meter setup", "Continue", ""),
    };

    async Task IMeterPromptHandler.HandleAsync(MeterPrompt prompt, CancellationToken cancellationToken)
    {
        if (prompt.Kind == MeterPromptKind.RefreshCalibration)
        {
            // An 80 % full-field white in the signal of the last patch; the meter reads its refresh rate.
            var like = _generators.LastPatch;
            var patch = new PatchRequest
            {
                R = 204, G = 204, B = 204, InputMax = 255, WindowPercent = 100,
                Signal = like?.Signal ?? SignalMode.Sdr,
                Name = "Refresh calibration",
            };
            if (_generators.Current is not null)
                await Dispatcher.UIThread.InvokeAsync(() => _generators.ShowPatchAsync(patch, cancellationToken));
            await Task.Delay(Math.Max(300, _settings.SettleMilliseconds), cancellationToken);
            return;
        }
        await Dispatcher.UIThread.InvokeAsync(() => _generators.AskUncoveredAsync(() => AskAsync(prompt, cancellationToken),
            TimeSpan.FromMilliseconds(Math.Max(300, _settings.SettleMilliseconds)), cancellationToken));
    }

    /// <summary>Opens the strip for a step and completes when the operator confirms it.</summary>
    public Task AskAsync(MeterPrompt prompt, CancellationToken cancellationToken)
    {
        _step?.TrySetCanceled();
        var step = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _step = step;
        var (title, label, hint) = Describe(prompt.Kind);
        Title = title;
        ContinueLabel = label;
        Message = string.IsNullOrWhiteSpace(prompt.Message) ? hint : $"{hint} ({prompt.Message.Trim()})";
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
    }

    [RelayCommand]
    private void Continue()
    {
        var step = _step;
        Close();
        step?.TrySetResult();
    }

    [RelayCommand]
    private void Cancel()
    {
        var step = _step;
        Close();
        step?.TrySetCanceled();
    }

    private void Close()
    {
        _step = null;
        IsOpen = false;
    }
}
