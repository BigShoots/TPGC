using System;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;

namespace Tpgc.App.ViewModels;

public partial class MainViewModel
{
    private DispatcherTimer? _toastTimer;

    [ObservableProperty]
    public partial string ToastText { get; set; } = "";

    [ObservableProperty]
    public partial bool ToastError { get; set; }

    [ObservableProperty]
    public partial bool ToastVisible { get; set; }

    private void HookToasts()
    {
        Toasts.Shown += (message, error) => Dispatcher.UIThread.Post(() => ShowToast(message, error));
    }

    private void ShowToast(string message, bool error)
    {
        ToastText = message;
        ToastError = error;
        ToastVisible = true;
        _toastTimer ??= new DispatcherTimer();
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(error ? 8 : 4);
        _toastTimer.Tick -= OnToastTimer;
        _toastTimer.Tick += OnToastTimer;
        _toastTimer.Start();
    }

    private void OnToastTimer(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        ToastVisible = false;
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastTimer?.Stop();
        ToastVisible = false;
    }
}
