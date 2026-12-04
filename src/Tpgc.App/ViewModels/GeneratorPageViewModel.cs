using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

public sealed record GeneratorKind(string Id, string Name, string Summary, bool Available);

public partial class GeneratorPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly DispatcherTimer _statusTimer;

    public GeneratorPageViewModel(GeneratorService generators)
    {
        _generators = generators;
        Kinds =
        [
            new("builtin", "Built-in", "This computer shows the patterns on a display you choose.", true),
            new("pgenerator", "PGenerator", "A PGenerator on the network shows the patterns.", false),
            new("madtpg", "madTPG", "madVR's test pattern generator shows the patterns.", false),
            new("lg", "LG TV (internal)", "The TV's own pattern generator shows the patterns. No video connection is needed.", false),
        ];
        SelectedKind = Kinds[0];
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => RefreshStatus();
        _statusTimer.Start();
        RefreshDisplays();
    }

    public override string Title => "Pattern Generator";
    public override string Icon => Icons.Monitor;

    public ObservableCollection<GeneratorKind> Kinds { get; }
    public ObservableCollection<DisplayChoice> Displays { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBuiltIn))]
    [NotifyPropertyChangedFor(nameof(KindUnavailable))]
    public partial GeneratorKind SelectedKind { get; set; }

    [ObservableProperty]
    public partial DisplayChoice? SelectedDisplay { get; set; }

    [ObservableProperty]
    public partial bool Fullscreen { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(ShowPatchCommand), nameof(ShowGreyCommand))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Stopped";

    [ObservableProperty]
    public partial string DetailText { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial int WindowPercent { get; set; } = 10;

    [ObservableProperty]
    public partial int GreyLevel { get; set; } = 50;

    [ObservableProperty]
    public partial bool Hdr { get; set; }

    public bool IsBuiltIn => SelectedKind.Id == "builtin";
    public bool KindUnavailable => !SelectedKind.Available;
    public bool IsStopped => !IsRunning;

    [RelayCommand]
    private void RefreshDisplays()
    {
        var keep = SelectedDisplay?.Name;
        Displays.Clear();
        foreach (var display in DisplayCatalog.List()) Displays.Add(display);
        SelectedDisplay = Displays.FirstOrDefault(d => d.Name == keep)
            ?? Displays.FirstOrDefault(d => !d.IsPrimary)
            ?? Displays.FirstOrDefault();
    }

    private bool CanStart() => !IsRunning && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        ErrorText = "";
        IsBusy = true;
        StatusText = "Starting…";
        try
        {
            await _generators.StartBuiltInAsync(SelectedDisplay?.Name, Fullscreen);
            IsRunning = true;
            RefreshStatus();
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            StatusText = "Stopped";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private async Task StopAsync()
    {
        await _generators.StopAsync();
        IsRunning = false;
        StatusText = "Stopped";
        DetailText = "";
    }

    /// <summary>Shows a colour given as "r,g,b" in 8-bit values.</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task ShowPatchAsync(string rgb)
    {
        var parts = rgb.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        return SendAsync(parts[0], parts[1], parts[2]);
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private Task ShowGreyAsync()
    {
        var code = Math.Round(GreyLevel * 255.0 / 100.0);
        return SendAsync(code, code, code);
    }

    private async Task SendAsync(double r, double g, double b)
    {
        ErrorText = "";
        // The quick-test swatches are 8-bit values; in HDR they are sent as the same
        // fraction of the 10-bit PQ code range.
        var scale = Hdr ? 1023.0 / 255.0 : 1.0;
        try
        {
            await _generators.ShowPatchAsync(new PatchRequest
            {
                R = Math.Round(r * scale),
                G = Math.Round(g * scale),
                B = Math.Round(b * scale),
                InputMax = Hdr ? 1023 : 255,
                Signal = Hdr ? SignalMode.Hdr10 : SignalMode.Sdr,
                WindowPercent = Math.Clamp(WindowPercent, 1, 100),
            });
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
    }

    private void RefreshStatus()
    {
        if (_generators.Current is not BuiltInPatchGenerator generator)
        {
            if (IsRunning)
            {
                IsRunning = false;
                StatusText = "Stopped";
                DetailText = "";
            }
            return;
        }
        var status = generator.Status;
        var stale = DateTimeOffset.UtcNow - status.LastSeen > TimeSpan.FromSeconds(5);
        StatusText = stale ? "Not responding" : $"Running on {(status.Display.Length > 0 ? status.Display : "the selected display")}";
        var hdr = status.HdrActive ? $"HDR on, peak {status.OutputMaxLuminance:F0} cd/m²" : "HDR off";
        var bits = status.OutputBitsPerColor > 0 ? $", {status.OutputBitsPerColor}-bit output" : "";
        DetailText = $"{hdr}{bits}. Patch generator {status.Version}.";
    }
}
