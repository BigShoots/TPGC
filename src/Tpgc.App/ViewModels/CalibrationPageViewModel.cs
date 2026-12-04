using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

/// <summary>One line of the readings table.</summary>
public sealed record ReadingRow(string Name, string Luminance, string X, string Y, string Cct, string Xyz);

public partial class CalibrationPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly MeterService _meters;
    private readonly AppSettings _settings;
    private readonly SessionStore? _sessions;
    private readonly Action? _sessionSaved;
    private CancellationTokenSource? _run;

    public CalibrationPageViewModel(GeneratorService generators, MeterService meters, AppSettings settings, SessionStore? sessions = null, Action? sessionSaved = null)
    {
        _generators = generators;
        _meters = meters;
        _settings = settings;
        _sessions = sessions;
        _sessionSaved = sessionSaved;
        SettleMilliseconds = settings.SettleMilliseconds;
        DetectCommand.Execute(null);
    }

    public override string Title => "Calibration";
    public override string Icon => Icons.Target;

    public ObservableCollection<MeterChoice> Meters { get; } = [];
    public ObservableCollection<ReadingRow> Readings { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial MeterChoice? SelectedMeter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisconnected))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ReadCommand), nameof(MeasureGreyscaleCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ReadCommand), nameof(MeasureGreyscaleCommand), nameof(DetectCommand), nameof(StopRunCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRunCommand))]
    public partial bool IsRunningSeries { get; set; }

    [ObservableProperty]
    public partial string MeterStatus { get; set; } = "Not connected";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial int SettleMilliseconds { get; set; } = 500;

    [ObservableProperty]
    public partial string LastLuminance { get; set; } = "";

    [ObservableProperty]
    public partial string LastChromaticity { get; set; } = "";

    [ObservableProperty]
    public partial string LastCct { get; set; } = "";

    [ObservableProperty]
    public partial string LastXyz { get; set; } = "";

    public bool IsDisconnected => !IsConnected;

    private bool CanDetect() => !IsBusy;

    /// <summary>Looks for instruments connected to this computer.</summary>
    [RelayCommand(CanExecute = nameof(CanDetect))]
    private async Task DetectAsync()
    {
        ErrorText = "";
        IsBusy = true;
        MeterStatus = IsConnected ? MeterStatus : "Looking for meters…";
        try
        {
            var keep = SelectedMeter?.Label;
            var (choices, problem) = await _meters.DetectAsync();
            Meters.Clear();
            foreach (var choice in choices) Meters.Add(choice);
            SelectedMeter = Meters.FirstOrDefault(m => m.Label == keep) ?? Meters.FirstOrDefault();
            if (!IsConnected)
            {
                var found = choices.Count(c => !c.IsSimulated);
                MeterStatus = found switch
                {
                    0 => "No meter found. Plug one in and look again, or use the simulated meter.",
                    1 => "1 meter found.",
                    _ => $"{found} meters found.",
                };
            }
            if (problem is not null) ErrorText = problem;
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanConnect() => !IsBusy && !IsConnected && SelectedMeter is not null;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (SelectedMeter is not { } choice) return;
        ErrorText = "";
        IsBusy = true;
        MeterStatus = "Connecting…";
        try
        {
            await _meters.OpenAsync(choice, new MeterSettings
            {
                DisplayType = _settings.MeterDisplayType,
                CorrectionFile = _settings.MeterCorrection,
            });
            IsConnected = true;
            MeterStatus = $"Connected: {choice.Label}";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            MeterStatus = "Not connected";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUseMeter() => IsConnected && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task DisconnectAsync()
    {
        await _meters.CloseAsync();
        IsConnected = false;
        MeterStatus = "Not connected";
    }

    /// <summary>Reads whatever is under the meter now.</summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task ReadAsync()
    {
        ErrorText = "";
        IsBusy = true;
        ProgressText = "Reading…";
        try
        {
            var measurement = await _meters.ReadAsync();
            Show(measurement);
            Readings.Insert(0, Row(_generators.LastPatch?.Name ?? "Reading", measurement));
            ProgressText = "";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            ProgressText = "";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Measures grey from 0 to 100 percent in steps of 10 through the selected generator.</summary>
    [RelayCommand(CanExecute = nameof(CanUseMeter))]
    private async Task MeasureGreyscaleAsync()
    {
        ErrorText = "";
        if (_generators.Current is null)
        {
            ErrorText = "Start a pattern generator on the Pattern Generator page first.";
            return;
        }
        if (_meters.Current is not { } meter) return;

        IsBusy = true;
        IsRunningSeries = true;
        Readings.Clear();
        _run = new CancellationTokenSource();
        var series = new MeasurementSeries
        {
            Type = "greyscale",
            Title = "Greyscale, 11 points",
            Steps = Enumerable.Range(0, 11).Select(step =>
            {
                var code = Math.Round(step * 10 * 255.0 / 100.0);
                return new SeriesStep
                {
                    Name = $"{step * 10}%",
                    Kind = SeriesStepKind.Greyscale,
                    StimulusPercent = step * 10,
                    Patch = new PatchRequest
                    {
                        R = code,
                        G = code,
                        B = code,
                        Name = $"{step * 10}%",
                        WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100),
                    },
                };
            }).ToList(),
        };
        var progress = new Progress<SeriesProgress>(update =>
        {
            ProgressPercent = 100.0 * (update.Index + (update.Phase == SeriesPhase.StepDone ? 1 : 0)) / update.Count;
            ProgressText = update.Phase switch
            {
                SeriesPhase.StepDone => $"{update.Step.Name} measured ({update.Index + 1} of {update.Count})",
                SeriesPhase.Reading => $"Reading {update.Step.Name} ({update.Index + 1} of {update.Count})",
                _ => $"Showing {update.Step.Name} ({update.Index + 1} of {update.Count})",
            };
            if (update.Reading is { } reading)
            {
                Show(reading.Measurement);
                Readings.Add(Row(reading.Step.Name, reading.Measurement));
            }
        });
        try
        {
            var runner = new SeriesRunner(_generators.Selected, meter);
            var result = await Task.Run(() => runner.RunAsync(series, new SeriesRunOptions
            {
                SettleDelay = TimeSpan.FromMilliseconds(Math.Clamp(SettleMilliseconds, 0, 30000)),
            }, progress, _run.Token));
            // Progress reports are queued to this thread; let them arrive before the summary replaces them.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (result.Error is not null) ErrorText = result.Error;
            if (result.Readings.Count > 0 && _sessions is not null)
            {
                _sessions.Save(SessionRecord.FromResult(result, _generators.Current?.Info.DisplayName ?? "", _meters.CurrentChoice?.Label ?? ""));
                _sessionSaved?.Invoke();
            }
            ProgressText = result.Completed
                ? $"Done: {result.Readings.Count} patches in {result.Duration.TotalSeconds:F0} s."
                : result.Cancelled ? $"Stopped after {result.Readings.Count} of {series.Steps.Count} patches." : "Stopped.";
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
        }
        finally
        {
            _run.Dispose();
            _run = null;
            IsRunningSeries = false;
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunningSeries))]
    private void StopRun() => _run?.Cancel();

    private void Show(Measurement measurement)
    {
        var row = Row("", measurement);
        LastLuminance = $"{row.Luminance} cd/m²";
        LastChromaticity = row.X.Length > 0 ? $"x {row.X}   y {row.Y}" : "";
        LastCct = row.Cct.Length > 0 ? $"{row.Cct} K" : "";
        LastXyz = row.Xyz;
    }

    internal static ReadingRow Row(string name, Measurement measurement)
    {
        var xyz = new CieXyz(measurement.X, measurement.Y, measurement.Z);
        var sum = measurement.X + measurement.Y + measurement.Z;
        var x = sum > 0 ? measurement.X / sum : 0;
        var y = sum > 0 ? measurement.Y / sum : 0;
        var cct = sum > 0 ? ColorTemperature.McCamy(x, y) : null;
        var luminance = measurement.Y >= 10 ? measurement.Y.ToString("F2") : measurement.Y.ToString("F4");
        return new ReadingRow(
            name,
            luminance,
            sum > 0 ? x.ToString("F4") : "",
            sum > 0 ? y.ToString("F4") : "",
            cct is { } kelvin && kelvin is > 1000 and < 25000 ? kelvin.ToString("F0") : "",
            $"X {xyz.X:F3}   Y {xyz.Y:F3}   Z {xyz.Z:F3}");
    }
}
