using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Tpgc.App.Services;
using Tpgc.Calibration.Runner;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Calibration.Greyscale;
using Tpgc.Lg.Patterns;
using Tpgc.Lg.Protocol;
using Tpgc.Meters.Corrections;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>One finished point of a greyscale Auto Cal, for the wizard's table.</summary>
public sealed record GreyAutoCalRow(string Label, string Luminance, string Target, string DeltaE, string Attempts, bool Pass);

// The LG greyscale Auto Cal wizard (PGenerator+ #meterAutoCalOverlay): display type, use case,
// gamma target, options, picture-mode reset, luminance setup, confirm, run and results.
public partial class CalibrationPageViewModel
{
    /// <summary>The wizard is on screen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardLiveCharts), nameof(WizardOverlayVisible), nameof(ShowManualMeasurementControls), nameof(FullResultsCanReopen))]
    public partial bool GreyWizardOpen { get; set; }

    /// <summary>displaytype, usecase, gamma, options, reset, luminance, confirm, running or results.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardIsDisplayType), nameof(WizardIsTargets), nameof(WizardIsUseCase), nameof(WizardIsGamma), nameof(WizardIsOptions),
        nameof(WizardIsReset), nameof(WizardIsLuminance), nameof(WizardIsConfirm), nameof(WizardIsRunning), nameof(WizardIsResults),
        nameof(WizardShowsBack), nameof(WizardStepText), nameof(WizardShowsResetContinue), nameof(WizardIsFullConfirm), nameof(WizardIsPreCal),
        nameof(WizardShowsGreyResults), nameof(WizardLiveCharts), nameof(WizardOverlayVisible), nameof(ShowManualMeasurementControls))]
    public partial string WizardPhase { get; set; } = "";

    public bool WizardIsDisplayType => WizardPhase == "displaytype";
    public bool WizardIsTargets => WizardPhase == "targets";
    public bool WizardIsUseCase => WizardPhase == "usecase";
    public bool WizardIsGamma => WizardPhase == "gamma";
    public bool WizardIsOptions => WizardPhase == "options";
    public bool WizardIsReset => WizardPhase == "reset";
    public bool WizardIsLuminance => WizardPhase == "luminance";
    public bool WizardIsConfirm => WizardPhase == "confirm";
    public bool WizardIsRunning => WizardPhase == "running";
    public bool WizardIsResults => WizardPhase == "results";
    public bool WizardLiveCharts => GreyWizardOpen && WizardIsRunning;
    public bool WizardOverlayVisible => GreyWizardOpen && !WizardIsRunning && !AutomationActive;
    public bool ShowManualMeasurementControls => (IsGreyscaleTab || IsColorTab) && !WizardLiveCharts;
    public bool WizardShowsBack => WizardIsConfirm && Signal == SignalMode.Sdr;
    public bool WizardShowsResetContinue => WizardIsReset && WizardResetDone;

    /// <summary>The wizard's headline and status line.</summary>
    [ObservableProperty]
    public partial string WizardTitle { get; set; } = "LG Auto Cal";

    [ObservableProperty]
    public partial string WizardStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool WizardStatusIsError { get; set; }

    public string WizardStepText => _wizardFull ? FullStepText() : WizardPhase switch
    {
        "displaytype" => "Step 1 · Display type",
        "targets" => "Step 2 · Calibration targets",
        "usecase" => "Step 2 · Use case",
        "gamma" => "Step 3 · Gamma target",
        "options" => "Step 4 · Options",
        "reset" => "Step 5 · Picture mode reset",
        "luminance" => "Step 6 · 100% luminance",
        "confirm" => "Step 7 · Start",
        "running" => "Calibrating",
        "results" => "Results",
        _ => "",
    };

    // Display type.
    public string WizardDisplayTypeSummary
    {
        get
        {
            if (IsOledType())
            {
                double freq = Signal == SignalMode.Sdr ? _settings.TimeInsertSecondsSdr : _settings.TimeInsertSecondsHdr;
                return string.Create(CultureInfo.InvariantCulture,
                    $"OLED profile: patch size 10% Window, pattern insertion enabled ({freq:0.#} s frequency, {_settings.TimeInsertDurationSeconds:0.#} s duration, {_settings.TimeInsertLevel:0.#}% level).");
            }
            if (IsProjectorType)
                return "Projector profile: full-field patches, pattern insertion disabled. Set Energy Saving to its brightest choice. The reset puts the light level at 0, so set the laser level after it and leave it alone during the run.";
            return "LCD/QNED profile: patch size 10% APL (window on black), pattern insertion disabled.";
        }
    }

    private bool IsProjectorType => SelectedDisplayType?.Key.StartsWith("projector", StringComparison.Ordinal) == true;

    private bool IsOledType()
    {
        var text = (SelectedDisplayType?.Key ?? "") + " " + (SelectedCorrection?.Key ?? "") + " " + (SelectedCorrection?.Label ?? "");
        return Regex.IsMatch(text, "oled|wrgb", RegexOptions.IgnoreCase);
    }

    // Use case.
    [ObservableProperty]
    public partial string WizardUseCase { get; set; } = "keep";

    [ObservableProperty]
    public partial string WizardOutputText { get; set; } = "";

    public bool WizardCanSetOutput => Signal != SignalMode.DolbyVision;
    public bool WizardHdrUseCaseNote => Signal == SignalMode.Hdr10;

    // Gamma target.
    [ObservableProperty]
    public partial string WizardGamma { get; set; } = "bt1886";

    // Options.
    [ObservableProperty]
    public partial bool WizardDarkDetail { get; set; }

    public string WizardOptionsText => Signal == SignalMode.Sdr
        ? "The picture mode reset and 100% luminance setup will follow. SDR uses the measured 100% white as the calibration peak; the wizard reads the active 100% patch to seed the 109% headroom reference and the greyscale ladder."
        : "The picture mode reset will follow. HDR uses the calibrated 100% point as its peak reference.";

    // Reset.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardResetButtonText))]
    public partial bool WizardResetRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardShowsResetContinue))]
    public partial bool WizardResetDone { get; set; }

    public string WizardResetButtonText => WizardResetRunning ? "Resetting..." : "Reset";

    // Luminance setup.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardLiveText), nameof(WizardLiveFill), nameof(WizardExpectedText))]
    public partial double? WizardLiveY { get; set; }

    private double _wizardLiveScale = 100;

    public string WizardLiveText => WizardLiveY is { } y ? y.ToString("0.00", CultureInfo.InvariantCulture) : "--";

    /// <summary>
    /// What 100% white usually measures after an SDR Auto Cal, from its luminance at the panel light
    /// step: the white balance correction takes some light away.
    /// </summary>
    public string WizardExpectedText => Signal == SignalMode.Sdr && WizardLiveY is > 0 and { } y
        ? string.Create(CultureInfo.InvariantCulture, $"Expected after Auto Cal: about {y * 0.85:0} cd/m²")
        : "";

    public double WizardLiveFill => WizardLiveY is { } y ? Math.Clamp(y / _wizardLiveScale, 0, 1) * 100 : 0;

    public string WizardLiveScaleText => string.Create(CultureInfo.InvariantCulture, $"0 – {_wizardLiveScale:0} cd/m²");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardPanelLightText))]
    public partial string WizardPanelLightLabel { get; set; } = "Panel light";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardPanelLightText))]
    public partial double WizardPanelLight { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardPanelLightText))]
    public partial bool WizardPanelLightAvailable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardPanelLightText))]
    public partial string WizardPanelLightState { get; set; } = "";

    public string WizardPanelLightText => WizardPanelLightAvailable
        ? $"{WizardPanelLightLabel}: {WizardPanelLight:0}{WizardPanelLightState}"
        : $"{WizardPanelLightLabel}: --{WizardPanelLightState}";

    // Confirm.
    [ObservableProperty]
    public partial double WizardTargetDe { get; set; } = 0.5;

    public string WizardConfirmText => Signal == SignalMode.Sdr
        ? "The active LG picture mode has been reset. Auto Cal will use the current 100% white luminance and selected gamma target, then calibrate the LG greyscale sequence (26 points with a YCbCr Limited signal, 24 otherwise): the peak first, then 50%, 25% and 75%, then every point from the top down. 0% is read for black level. The closest result is kept when the target cannot be reached."
        : "The active LG picture mode has been reset. HDR Auto Cal will calibrate 100% first and use that measured peak as the reference, then calibrate the LG greyscale points from top to bottom. 0% is read for black level. The closest result is kept when the target cannot be reached.";

    [ObservableProperty]
    public partial string WizardConfirmSummary { get; set; } = "";

    // Running and results.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardSteps))]
    public partial double WizardProgress { get; set; }

    public string WizardSteps
    {
        get
        {
            if (!_wizardFull) return "";
            var steps = new List<(string Label, int At)> { ("Greyscale", 0) };
            steps.Add(Signal == SignalMode.DolbyVision ? ("Dolby Vision", 55) : ("3D LUT", 55));
            if (Signal == SignalMode.Hdr10) steps.Add(("Tone mapping", 75));
            if (FullPlan.Tune) steps.Add(("Fine tune", 85));
            int current = steps.FindLastIndex(s => WizardProgress >= s.At);
            return string.Join("    ", steps.Select((s,i) => (i < current ? "✓ " : i == current ? "▶ " : "") + s.Label));
        }
    }

    public ObservableCollection<GreyAutoCalRow> WizardRows { get; } = [];

    [ObservableProperty]
    public partial string WizardResultSummary { get; set; } = "";

    [ObservableProperty]
    public partial bool WizardToneMapOffered { get; set; }

    [ObservableProperty]
    public partial bool WizardRetryOffered { get; set; }

    [ObservableProperty]
    public partial string WizardToneMapText { get; set; } = "";

    private CancellationTokenSource? _wizardCts;
    private CancellationTokenSource? _luminanceCts;
    private LgTvStatus? _wizardTv;
    private LgGreyscaleOptions? _wizardOptions;
    private LgGreyscaleResult? _wizardResult;

    /// <summary>The HDR10 curve of the last real greyscale run this session, or null.</summary>
    private int[]? _sessionHdrDpg;
    private double _wizardSetupY;
    private PGeneratorConfig? _wizardOutput;
    private readonly SemaphoreSlim _panelLightLane = new(1, 1);
    private int _panelLightPending;
    private string _panelLightKey = "";

    private string SignalToken => Signal switch
    {
        SignalMode.Hdr10 => "hdr10",
        SignalMode.DolbyVision => "dv",
        _ => "sdr",
    };

    private LgGreyscaleSignal WizardSignal => Signal switch
    {
        SignalMode.Hdr10 => LgGreyscaleSignal.Hdr10,
        SignalMode.DolbyVision => LgGreyscaleSignal.DolbyVision,
        _ => LgGreyscaleSignal.Sdr,
    };

    // UI-test hook (like TPGC_DEMO_METER_PROMPT): TPGC_DEMO_AUTOCAL=1 runs the wizard without a TV
    // and calibrates a simulated panel, so the screens can be checked without touching a display.
    private static readonly bool DemoAutoCal = Environment.GetEnvironmentVariable("TPGC_DEMO_AUTOCAL") == "1";

    private string _calibrationLogId = "";

    private async Task LogResetLutsAsync(LgCalibrationSession calibration, string phase)
    {
        if (_lg?.Session is not { } session || (!session.Capabilities.ReadbackSupported(session.Generation) && !session.Capabilities.IsProjector)) return;
        try
        {
            var one = await calibration.GetAsync("reset_read_1d", LgCalibrationCommands.GetLut1d, TimeSpan.FromSeconds(6));
            var three = await calibration.GetAsync("reset_read_3d", LgCalibrationCommands.GetLut3d, TimeSpan.FromSeconds(6));
            var dpg = LgLuts.Decode1d(one?.Payload);
            var cube = LgLuts.Decode3d(three?.Payload, out var n);
            if (session.Capabilities.IsProjector)
                StartupLog.Write($"run={_calibrationLogId} reset={phase} projector 1D values={LgLuts.DeclaredValueCount(one?.Payload)} ({LgResponses.Failure(one).Message}), 3D values={LgLuts.DeclaredValueCount(three?.Payload)} ({LgResponses.Failure(three).Message})");
            string moved = "unknown";
            if (cube != null && n is 17 or 33)
            {
                var unity = LgLuts.Unity3d(n);
                moved = Enumerable.Range(0,n).Count(i =>
                {
                    int at = 3*i*(n*n+n+1);
                    return !cube.AsSpan(at,3).SequenceEqual(unity.AsSpan(at,3));
                }).ToString(CultureInfo.InvariantCulture);
            }
            StartupLog.Write($"run={_calibrationLogId} reset={phase} 1D changed samples={dpg?.Zip(LgLuts.Unity1d()).Count(t=>t.First!=t.Second).ToString() ?? "unknown"} 3D grid={n} moved greys={moved}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StartupLog.Write($"run={_calibrationLogId} reset={phase} LUT readback unavailable {ex.GetType().Name}");
        }
    }

    private void SetWizardStatus(string text, bool error = false)
    {
        WizardStatus = text;
        WizardStatusIsError = error;
    }

    /// <summary>▶ Auto Cal on the Greyscale choice: checks the setup, then opens the wizard on Display Type.</summary>
    [RelayCommand]
    private Task StartGreyAutoCalAsync() => BeginWizardAsync(false);

    private async Task BeginWizardAsync(bool full)
    {
        if (!AutoCalSignalSupported)
        {
            SetAutoCalStatus("LG Auto Cal runs in SDR, HDR10 and Dolby Vision.", true);
            return;
        }
        if (!DemoAutoCal && AutoCalBlocker() is { } blocked)
        {
            SetAutoCalStatus(blocked, true);
            return;
        }
        if (ConfirmFirstAutoCalAsync is { } confirm && !await confirm()) return;
        if (!DemoAutoCal && !await TvPictureModeReadyAsync()) return;
        try
        {
            _wizardTv = DemoAutoCal ? new LgTvStatus("OLED65C2", "Demo TV", "", Signal switch { SignalMode.Hdr10 => "hdrCinema", SignalMode.DolbyVision => "dolbyVisionCinema", _ => "expert1" }, SignalToken, "HDMI 1", "hdmi1") : await _lg!.GetStatusAsync();
        }
        catch (Exception error)
        {
            SetAutoCalStatus("The TV did not answer: " + error.Message, true);
            return;
        }
        if (!full && _wizardTv.PictureMode.Length == 0 && TvModeReportable() == false)
        {
            var confirmed = LgConnection?.ConfirmedMode(SignalToken, _wizardTv);
            if (string.IsNullOrEmpty(confirmed))
            {
                SetAutoCalStatus("In Devices > LG TV, select the picture mode shown on the TV and confirm it before starting Auto Cal.", true);
                return;
            }
            _wizardTv = _wizardTv with { PictureMode = confirmed };
        }
        // Full Auto Cal has its own mandatory on-TV confirmation for older LGs.
        if (_wizardTv.PictureMode.Length == 0 && !(full && TvModeReportable() == false))
        {
            SetAutoCalStatus(Signal switch
            {
                SignalMode.DolbyVision => "Select a Dolby Vision picture mode on the TV (for example DV Filmmaker or DV Cinema Home) before Auto Cal.",
                SignalMode.Hdr10 => "Select an HDR picture mode on the TV before Auto Cal.",
                _ => "Select an LG picture mode on the TV before Auto Cal.",
            }, true);
            return;
        }
        _wizardOutput = null;
        if (_generators.Current is PGeneratorRemoteGenerator device && device.IsConnected)
        {
            try
            {
                _wizardOutput = await device.GetConfigAsync();
            }
            catch (Exception)
            {
                // The output is described as unknown; the run then assumes the signal's usual format.
            }
        }
        _calibrationLogId = Guid.NewGuid().ToString("N")[..10];
        _wizardFull = full;
        OnPropertyChanged(nameof(WizardSteps));
        // A new Full Auto Cal replaces the before and after charts of the last one.
        if (full) ClearFullComparison();
        ResetFullState();
        WizardRows.Clear();
        WizardResultSummary = "";
        WizardToneMapOffered = false;
        WizardRetryOffered = false;
        WizardResetDone = false;
        WizardLiveY = null;
        _wizardLiveScale = 100;
        _wizardResult = null;
        WizardDarkDetail = false;
        WizardTargetDe = 0.5;
        WizardUseCase = "keep";
        WizardGamma = (_settings.TargetEotf ?? "") is "2.2" or "srgb" ? _settings.TargetEotf! : "bt1886";
        WizardTitle = "Display Type";
        SetWizardStatus("Select the panel type and meter profile.");
        OnPropertyChanged(nameof(WizardDisplayTypeSummary));
        OnPropertyChanged(nameof(WizardCanSetOutput));
        OnPropertyChanged(nameof(WizardHdrUseCaseNote));
        OnPropertyChanged(nameof(WizardOptionsText));
        OnPropertyChanged(nameof(WizardConfirmText));
        WizardPhase = "displaytype";
        GreyWizardOpen = true;
    }

    partial void OnSelectedCorrectionChanged(CorrectionChoice? value)
    {
        if (WhiteDisplay?.Key == "" && !_loadingDisplayTypes) ResolveAlternative();
        OnPropertyChanged(nameof(WizardDisplayTypeSummary));
        if (_loadingDisplayTypes || value is null) return;
        _settings.MeterCorrection = value.Key.Length > 0 ? value.Key : null;
        // As in PGenerator+: a correction file made for an OLED sets a 10 % window, one for an LCD or a
        // projector full field; Auto goes back to the display type's own patch size.
        int? window = value.Key.Length == 0
            ? DisplayTypeList.DefaultPatchWindow(SelectedDisplayType?.Key)
            : DisplayTypeList.DefaultPatchWindow(CorrectionCatalog.Shared.Files.FirstOrDefault(f => f.Token == value.Key));
        if (window is { } w && (w != _settings.PatchWindowPercent || _settings.PatchAplPreset != 0))
        {
            _settings.PatchWindowPercent = w;
            _settings.PatchAplPreset = 0;
            MeasurementSettingsWritten?.Invoke();
        }
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText = $"The settings could not be saved: {error.Message}";
        }
    }

    [RelayCommand]
    private void WizardDisplayTypeContinue()
    {
        ApplyDisplayTypeProfile();
        if (_wizardFull && !_fullConfigured)
        {
            ShowFullConfirm();
            return;
        }
        ShowCalibrationTargets();
    }

    // OLED: a window with pattern insertion; LCD/QNED: 10 % APL without insertion. A projector gets
    // full-field patches: a small window on black lets its automatic laser or iris dimming change
    // the light between patches.
    private void ApplyDisplayTypeProfile(int? window = null)
    {
        bool oled = IsOledType(), projector = !oled && IsProjectorType;
        _settings.PatchWindowPercent = window ?? (projector ? 100 : 10);
        _settings.PatchAplPreset = oled || projector ? 0 : 10;
        _settings.PatternInsertion = oled;
        // A projector settles more slowly after a patch change. A longer delay the user has set stays.
        if (projector) _settings.PatternDelayMilliseconds = Math.Max(_settings.PatternDelayMilliseconds, 1500);
        if (oled)
        {
            _settings.TimeInsertEnabled = true;
            _settings.TimeInsertSecondsSdr = 45;
            _settings.TimeInsertSecondsHdr = 5;
            _settings.TimeInsertDurationSeconds = 5;
            _settings.TimeInsertLevel = 25;
        }
        SaveSettingsQuietly();
        MeasurementSettingsWritten?.Invoke();
    }

    private void ShowCalibrationTargets()
    {
        WizardTitle = "Calibration targets";
        SetWizardStatus("Choose the white point for this calibration.");
        WizardPhase = "targets";
    }

    private void ShowUseCase()
    {
        WizardOutputText = _wizardOutput is { } o
            ? $"The PGenerator sends {FormatName(o.ColorFormat)}, {(o.Range == SignalRange.Limited ? "Limited" : "Full")} range, {o.BitDepth}-bit."
            : "This output is set outside TPGC; Keep current output settings uses it as it is.";
        WizardTitle = "Display Use Case";
        SetWizardStatus("Choose how this display is normally used.");
        WizardPhase = "usecase";
    }

    private static string FormatName(PGeneratorColorFormat format) => format switch
    {
        PGeneratorColorFormat.YCbCr444 => "YCbCr 4:4:4",
        PGeneratorColorFormat.YCbCr422 => "YCbCr 4:2:2",
        _ => "RGB",
    };

    [RelayCommand]
    private async Task WizardUseCaseContinueAsync(CancellationToken cancellationToken)
    {
        if (WhiteError.Length > 0 || (CustomWhiteEnabled && CustomWhiteOverride is null))
        {
            SetWizardStatus(WhiteError.Length > 0 ? WhiteError : "Enter a valid target white point.", true);
            return;
        }
        if (WizardIsTargets && WizardCanSetOutput)
        {
            ShowUseCase();
            return;
        }
        if (WizardCanSetOutput && WizardUseCase != "keep")
        {
            var (format, range) = WizardUseCase == "tv"
                ? (PGeneratorColorFormat.YCbCr444, SignalRange.Limited)
                : (PGeneratorColorFormat.Rgb, SignalRange.Full);
            if (_generators.Current is not PGeneratorRemoteGenerator device || !device.IsConnected)
            {
                SetWizardStatus("Only a PGenerator's output can be changed from here. Choose Keep current output settings, or set the output format on the source.", true);
                return;
            }
            var current = _wizardOutput;
            if (current is null || current.ColorFormat != format || current.Range != range || current.BitDepth != 10)
            {
                SetWizardStatus("Applying output settings and restarting the signal…");
                try
                {
                    var client = _lg?.Client;
                    var output = await device.SetConfigAsync(new PGeneratorConfigChange { ColorFormat = format, Range = range, BitDepth = 10 }, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!DemoAutoCal && client is not null && _wizardTv is { PictureMode.Length: > 0 } tv && TvModeReportable() == true)
                    {
                        SetWizardStatus($"Waiting for the TV to return to {SignalName(Signal)} (up to 35 seconds)...");
                        await client.WaitForSignalLockAsync(SignalToken, tv.PictureMode, tv.InputKey, cancellationToken);
                    }
                    else
                    {
                        // Older sets cannot confirm the mode. Keep the normal settling delay.
                        await Task.Delay(TimeSpan.FromSeconds(8), cancellationToken);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (client != _lg?.Client || device != _generators.Current)
                        throw new InvalidOperationException("The TV or generator changed. Restart Auto Cal.");
                    _wizardOutput = output;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    if (!cancellationToken.IsCancellationRequested)
                        SetWizardStatus("Could not confirm the output settings. " + error.Message, true);
                    return;
                }
                SetWizardStatus("Output settings applied.");
            }
            if (Signal == SignalMode.Sdr) WizardGamma = WizardUseCase == "tv" ? "bt1886" : "2.2";
        }
        if (Signal == SignalMode.Sdr)
        {
            WizardTitle = "Gamma Target";
            SetWizardStatus("Pick the curve the greyscale will be calibrated to.");
            WizardPhase = "gamma";
            return;
        }
        GoToOptions();
    }

    [RelayCommand]
    private void WizardGammaContinue()
    {
        var choice = EotfChoices.FirstOrDefault(c => c.Key == WizardGamma);
        if (choice is not null) SelectedEotf = choice;
        GoToOptions();
    }

    private void GoToOptions()
    {
        // Full Auto Cal has no options step: Dark Detail comes from its confirm dialog.
        if (_wizardFull)
        {
            ShowPreCalChoices();
            return;
        }
        WizardTitle = "Greyscale Auto Cal options";
        SetWizardStatus("Choose post-cal cleanup before reset.");
        WizardPhase = "options";
    }

    [RelayCommand]
    private void WizardOptionsContinue()
    {
        WizardTitle = "Before LG Auto Cal";
        SetWizardStatus("Click Reset to reset the LG picture mode before Auto Cal.");
        WizardResetDone = false;
        WizardPhase = "reset";
    }

    private LgPictureScope WizardScope() => new()
    {
        TvInput = _wizardTv?.InputKey ?? "",
        PictureMode = _wizardTv?.PictureMode ?? "",
        SignalMode = SignalToken,
    };

    /// <summary>
    /// The pre-flight reset: the starting picture settings written, the white balance points
    /// cleared (SDR), then in one calibration session the menu levels (SDR), an identity colour
    /// matrix, an identity 3D LUT and an identity 1D DPG.
    /// </summary>
    [RelayCommand]
    private async Task WizardResetAsync()
    {
        if (WizardResetRunning) return;
        if (DemoAutoCal || _lg is null)
        {
            if (!DemoAutoCal) return;
            WizardResetRunning = true;
            await Task.Delay(600);
            WizardResetRunning = false;
            WizardResetDone = true;
            WizardTitle = "LG picture mode reset complete";
            SetWizardStatus("Click Continue when ready.");
            return;
        }
        WizardResetRunning = true;
        var notes = new List<string>();
        var skipStartSettings = _wizardSkipStartSettings;
        _wizardSkipStartSettings = false;
        try
        {
            if (!skipStartSettings) await WriteStartSettingsAsync(notes);
            if (Signal == SignalMode.Sdr)
            {
                SetWizardStatus("Clearing white balance points before Auto Cal...");
                try
                {
                    var zeros = new JsonArray(Enumerable.Range(0, 22).Select(_ => (JsonNode?)JsonValue.Create(0)).ToArray());
                    var settings = new JsonObject
                    {
                        ["whiteBalanceMethod"] = "22",
                        ["whiteBalanceIre"] = "109",
                        ["whiteBalanceRed"] = zeros.DeepClone(),
                        ["whiteBalanceGreen"] = zeros.DeepClone(),
                        ["whiteBalanceBlue"] = zeros.DeepClone(),
                        // Per-point luminance offsets from an earlier session would skew every reading.
                        ["adjustingLuminance"] = zeros.DeepClone(),
                    };
                    var cleared = await _lg.RunAsync("Clearing LG white balance", c => c.SetPictureSettingsAsync(settings, WizardScope()));
                    if (!cleared.Accepted && cleared.ErrorCode.Length > 0) notes.Add("White balance points not cleared: " + cleared.Message);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    notes.Add("White balance points not cleared: " + error.Message);
                }
            }
            SetWizardStatus(Signal switch
            {
                SignalMode.DolbyVision => "Preparing Dolby Vision calibration state...",
                SignalMode.Hdr10 => "Preparing HDR calibration state...",
                _ => "Writing the identity calibration baseline...",
            });
            var result = await _lg.RunAsync("Resetting LG calibration data", async client =>
            {
                var calibration = await AutoCalSessionAsync(SignalToken, _wizardTv?.PictureMode);
                var start = await calibration.StartAsync(calibration.UploadSessionBlock);
                if (!start.Ok) return start;
                try
                {
                    StartupLog.Write($"run={_calibrationLogId} reset mode={calibration.CalibrationMode} signal={SignalToken} format={_wizardOutput?.ColorFormat} range={_wizardOutput?.Range} bits={_wizardOutput?.BitDepth}");
                    await LogResetLutsAsync(calibration,"before");
                    if (await calibration.CheckAssumedLutSizeAsync() is { } sizeProblem)
                    {
                        StartupLog.Write($"run={_calibrationLogId} 3D LUT size check {calibration.AssumedLutSizeReport}");
                        await calibration.EndAsync();
                        return new LgCalibrationResult { Message = sizeProblem };
                    }
                    if (calibration.AssumedLutSizeReport.Length > 0) StartupLog.Write($"run={_calibrationLogId} 3D LUT size check {calibration.AssumedLutSizeReport}");
                    var refused = await calibration.ClearFactorySlotsAsync();
                    StartupLog.Write($"run={_calibrationLogId} factory reset refused={string.Join(",", refused)}");
                    if (refused.Count > 0) notes.Add("Factory reset refused for " + string.Join(", ", refused));
                    if (!await calibration.DisableGammaStagesAsync()) notes.Add("The TV did not confirm turning its de-gamma/re-gamma stages off.");
                    if (Signal == SignalMode.Sdr)
                    {
                        // The reference SDR picture defaults, written inside the session. A projector takes
                        // contrast 80 and light level 0; its owner sets the laser level afterwards.
                        bool projector = calibration.Session.Capabilities.IsProjector;
                        int contrastLevel = projector ? 80 : 85;
                        string contrastText = contrastLevel.ToString(CultureInfo.InvariantCulture);
                        await calibration.SetMenuValueAsync(LgCalibrationCommands.BrightnessUi, 50);
                        await calibration.SetMenuValueAsync(LgCalibrationCommands.ContrastUi, contrastLevel);
                        if (_wizardFull)
                        {
                            for (int attempt = 1; attempt <= 3; attempt++)
                            {
                                var defaults = new JsonObject { ["contrast"] = contrastLevel, ["brightness"] = 50 };
                                var write = await client.SetPictureSettingsAsync(defaults, WizardScope());
                                var actual = await client.GetPictureSettingsAsync(["contrast", "brightness"], WizardScope());
                                var contrast = actual["contrast"]?.ToString();
                                var brightness = actual["brightness"]?.ToString();
                                StartupLog.Write($"SDR defaults attempt={attempt} accepted={write.Accepted}, contrast={contrast ?? "unknown"}, brightness={brightness ?? "unknown"}");
                                if (contrast == contrastText && brightness == "50") break;
                                bool wrong = (contrast is not null && contrast != contrastText) || brightness is not (null or "50");
                                if (!wrong && (write.Accepted || attempt == 3))
                                {
                                    notes.Add($"The TV did not report both levels. Check contrast {contrastText} and brightness 50.");
                                    break;
                                }
                                if (attempt == 3)
                                    throw new InvalidOperationException($"The TV reports contrast {contrast ?? "unknown"} and brightness {brightness ?? "unknown"}. Set contrast to {contrastText} and brightness to 50 and retry.");
                                await Task.Delay(1200 * attempt);
                            }
                        }
                        await calibration.SetMenuValueAsync(LgCalibrationCommands.BacklightUi, projector ? 0 : 80);
                        await calibration.SetMenuValueAsync(LgCalibrationCommands.ColorUi, 50);
                        // Dynamic Contrast would move the greys while they are measured. A set that does not
                        // take the setting this way keeps its own value.
                        var dynamicContrast = await calibration.Session.RequestAsync("sdr_reset_dynamic_contrast_off", "settings/setSystemSettings",
                            new JsonObject { ["category"] = "picture", ["settings"] = new JsonObject { ["dynamicContrast"] = "off" } }, TimeSpan.FromSeconds(6));
                        StartupLog.Write($"run={_calibrationLogId} dynamic contrast off accepted={LgResponses.IsOk(dynamicContrast)}");
                        await calibration.SetColorMatrixAsync(false, [1, 0, 0, 0, 1, 0, 0, 0, 1], 0);
                    }
                    else
                    {
                        await calibration.SetColorMatrixAsync(true, [1, 0, 0, 0, 1, 0, 0, 0, 1]);
                    }
                    var lut = Signal == SignalMode.Sdr
                        ? await calibration.Reset3dLutAsync(options: new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true })
                        : await calibration.Reset3dLutAsync(LgCalibrationCommands.Bt2020Lut3d, LgCalibrationCommands.GetLut3d, new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true });
                    // A TV does not keep a 3D LUT in Dolby Vision, so there is nothing to read back.
                    if (!lut.Ok && Signal != SignalMode.DolbyVision) notes.Add("3D LUT baseline not confirmed: " + lut.Message);
                    if (!lut.Ok && _wizardFull && calibration.Session.Capabilities.IsProjector)
                    {
                        StartupLog.Write($"run={_calibrationLogId} projector refused the 3D LUT: {lut.Message}");
                        await calibration.EndAsync();
                        return new LgCalibrationResult { Message = "The projector refused the 3D LUT, so a full calibration cannot finish: " + lut.Message + ". Greyscale Auto Cal can still be tried." };
                    }
                    var identity = LgDpgCurve.Identity().Select(v => (double)v).ToArray();
                    var baseline = await calibration.Upload1dLutAsync(identity, new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true });
                    if (baseline.Ok) await LogResetLutsAsync(calibration,"after");
                    var exit = await calibration.EndAsync();
                    return exit.Ok ? baseline : exit;
                }
                catch
                {
                    await calibration.EndAsync();
                    throw;
                }
            });
            if (!result.Ok)
            {
                WizardTitle = "Reset failed";
                SetWizardStatus((result.Message.Length > 0 ? result.Message : "The TV rejected the calibration reset.") + " Check the TV connection, then click Reset to try again.", true);
                return;
            }
            WizardResetDone = true;
            WizardTitle = "LG picture mode reset complete";
            SetWizardStatus((notes.Count > 0 ? string.Join(" ", notes) + " " : "") + "Click Continue when ready.");
        }
        catch (Exception error)
        {
            WizardTitle = "Reset failed";
            SetWizardStatus(error.Message + ". Check the TV connection, then click Reset to try again.", true);
        }
        finally
        {
            WizardResetRunning = false;
        }
    }

    private bool _wizardSkipStartSettings;

    /// <summary>
    /// Writes the picture settings a calibration starts from, the same ones Automation uses, before
    /// calibration mode opens. LG sets refuse a settings reset over the network but take each value.
    /// The panel light is left to the next step. What the TV did not take is added to the notes.
    /// </summary>
    private async Task WriteStartSettingsAsync(List<string> notes)
    {
        SetWizardStatus("Setting the TV to the calibration starting settings...");
        try
        {
            var settings = Tpgc.Calibration.Automation.AutomationReference.PictureDefaults(SignalToken, WizardGamma);
            if (_lg!.Session?.Capabilities.IsProjector == true)
            {
                if (Signal == SignalMode.Sdr) settings["contrast"] = "80";
                settings.Remove("energySaving"); // set in the projector's own menu
            }
            var checks = await WriteSettingsAsync(WizardScope(), settings, null, CancellationToken.None);
            foreach (var check in checks) StartupLog.Write($"run={_calibrationLogId} start setting {check.Name}: {check.Level} wanted={check.Requested} reported={check.Reported} {check.Message}");
            var open = checks.Where(c => c.Level == Tpgc.Calibration.Automation.AutomationCheckLevel.Warning).Select(c => $"{c.Name} {c.Requested}").ToList();
            if (open.Count > 0) notes.Add("The TV did not confirm these settings, so check them in its picture menu: " + string.Join(", ", open) + ".");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            StartupLog.Write($"run={_calibrationLogId} start settings failed: {error.Message}");
            notes.Add("The starting picture settings were not written: " + error.Message);
        }
    }

    [RelayCommand]
    private async Task WizardResetContinueAsync()
    {
        if (!WizardResetDone)
        {
            SetWizardStatus("Run the LG picture mode reset first.", true);
            return;
        }
        if (Signal == SignalMode.Sdr)
        {
            await StartLuminanceSetupAsync();
            return;
        }
        ShowConfirm();
    }

    // The 100 % white the luminance setup reads: legal white on a Limited signal, the peak on Full.
    private LgGreyscaleStep WizardWhiteStep()
    {
        var options = WizardGreyOptions();
        int max = LgGreyscaleLadder.InputMax(options);
        int code = options.Limited ? (options.EffectiveBits == 10 ? 940 : 235) : max;
        return new LgGreyscaleStep { Ire = 100, TargetStimulus = 100, Code = code, InputMax = max, DpgIndex = 1023, IsPeak = true };
    }

    private async Task StartLuminanceSetupAsync()
    {
        WizardTitle = "Set 100% luminance";
        WizardPhase = "luminance";
        WizardLiveY = null;
        _luminanceCts?.Cancel();
        _luminanceCts = new CancellationTokenSource();
        var ct = _luminanceCts.Token;
        SetWizardStatus("Loading the LG panel light control before the live white read...");
        await LoadPanelLightAsync();
        var white = WizardWhiteStep();
        var meter = _meters.Current;
        if (meter is null && !DemoAutoCal)
        {
            SetWizardStatus("No meter detected", true);
            return;
        }
        // The live white read is the first read of the wizard: the observer hold starts here and lasts until it closes.
        if (!DemoAutoCal && await HoldWizardObserverAsync() is { } observerProblem)
        {
            SetWizardStatus(observerProblem, true);
            return;
        }
        int reads = 0;
        // The panel light is set in TPGC during this read, so TPGC is not covered.
        using var cover = _generators.Cover.Begin(PatchCoverage.Shared, WizardStop);
        try
        {
            if (_generators.Current is not null) await _generators.ShowPatchAsync(GreyPatch(white, WizardGreyOptions()), ct);
            else if (!DemoAutoCal) throw new InvalidOperationException("Start a pattern generator in Devices, Pattern Generator first.");
            SetWizardStatus("Starting live white meter read...");
            while (!ct.IsCancellationRequested)
            {
                if (Volatile.Read(ref _panelLightPending) > 0)
                {
                    SetWizardStatus($"Waiting for the {WizardPanelLightLabel} change before the next meter read...");
                    for (int i = 0; i < 300 && Volatile.Read(ref _panelLightPending) > 0; i++) await Task.Delay(100, ct);
                    await Task.Delay(120, ct);
                }
                int full = Math.Max(1000, _settings.SettleMilliseconds);
                await Task.Delay(reads == 0 ? Math.Min(full, 800) : 150, ct);
                try
                {
                    var reading = meter is null
                        ? new Tpgc.Core.Meters.Measurement(1.9 * WizardPanelLight * 0.9505, 1.9 * WizardPanelLight, 1.9 * WizardPanelLight * 1.089)
                        : await meter.ReadAsync(ct);
                    reads++;
                    Show(reading);
                    if (reading.Y > 0)
                    {
                        double padded = reading.Y * 1.1;
                        double step = padded > 1000 ? 500 : padded > 250 ? 100 : 50;
                        _wizardLiveScale = Math.Max(_wizardLiveScale, Math.Max(100, Math.Ceiling(padded / step) * step));
                        OnPropertyChanged(nameof(WizardLiveScaleText));
                        WizardLiveY = reading.Y;
                        SetWizardStatus(string.Create(CultureInfo.InvariantCulture, $"Live white is {reading.Y:0.00} cd/m². Adjust {WizardPanelLightLabel}, then Continue when ready."));
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    SetWizardStatus(error.Message, true);
                    await Task.Delay(500, ct);
                }
                await Task.Delay(50, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Continue, Back or Stop ended the loop.
        }
        catch (Exception error)
        {
            SetWizardStatus("The live white read stopped: " + error.Message, true);
        }
    }

    private async Task LoadPanelLightAsync()
    {
        WizardPanelLightAvailable = false;
        _panelLightKey = "";
        if (DemoAutoCal)
        {
            WizardPanelLightLabel = "OLED Pixel Brightness";
            _loadingPanelLight = true;
            WizardPanelLight = 80;
            _loadingPanelLight = false;
            WizardPanelLightAvailable = true;
            WizardPanelLightState = "";
            return;
        }
        try
        {
            var snapshot = await _lg!.ReadDisplayControlsAsync(WizardScope());
            var binding = snapshot.PanelLight;
            WizardPanelLightLabel = binding.Label;
            if (binding.Readable && snapshot.Values[binding.WireKey] is JsonValue v
                && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                _panelLightKey = binding.WireKey;
                _loadingPanelLight = true;
                WizardPanelLight = value;
                _loadingPanelLight = false;
                WizardPanelLightAvailable = binding.Writable;
                WizardPanelLightState = binding.Writable ? "" : " (read only on this TV)";
            }
            else
            {
                WizardPanelLightState = " (this TV did not expose a panel light control)";
            }
        }
        catch (Exception error)
        {
            WizardPanelLightState = " (" + error.Message + ")";
        }
    }

    private bool _loadingPanelLight;
    private CancellationTokenSource? _panelLightDebounce;

    partial void OnWizardPanelLightChanged(double value)
    {
        if (_loadingPanelLight || !WizardPanelLightAvailable || (_panelLightKey.Length == 0 && !DemoAutoCal)) return;
        _panelLightDebounce?.Cancel();
        _panelLightDebounce = new CancellationTokenSource();
        var token = _panelLightDebounce.Token;
        Interlocked.Increment(ref _panelLightPending);
        WizardPanelLightState = " (queued...)";
        _ = CommitPanelLightAsync((int)Math.Round(Math.Clamp(value, 0, 100)), token);
    }

    private async Task CommitPanelLightAsync(int value, CancellationToken token)
    {
        try
        {
            await Task.Delay(160, token);
            await _panelLightLane.WaitAsync(token);
            try
            {
                if (DemoAutoCal)
                {
                    await Task.Delay(300, token);
                    WizardPanelLightState = "";
                    return;
                }
                WizardPanelLightState = " (updating...)";
                var write = await _lg!.WriteDisplayControlAsync(WizardPanelLightLabel, _panelLightKey, JsonValue.Create(value), null, WizardScope(), null);
                WizardPanelLightState = write.Accepted ? "" : " (the TV refused the change)";
            }
            finally
            {
                _panelLightLane.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // A newer value replaced this one.
        }
        catch (Exception error)
        {
            WizardPanelLightState = " (" + error.Message + ")";
        }
        finally
        {
            Interlocked.Decrement(ref _panelLightPending);
        }
    }

    [RelayCommand]
    private void WizardLuminanceContinue()
    {
        if (WizardLiveY is not > 0 || Volatile.Read(ref _panelLightPending) > 0)
        {
            SetWizardStatus("Wait for the first 100% luminance read.", true);
            return;
        }
        _wizardSetupY = Math.Clamp(WizardLiveY.Value, 10, 10000);
        _luminanceCts?.Cancel();
        ShowConfirm();
    }

    [RelayCommand]
    private async Task WizardBackAsync()
    {
        if (Signal == SignalMode.Sdr) await StartLuminanceSetupAsync();
    }

    private void ShowConfirm()
    {
        WizardTitle = "Ready to start LG Auto Cal";
        SetWizardStatus("Review the workflow and choose the target error.");
        WizardConfirmSummary = Signal == SignalMode.Sdr
            ? string.Create(CultureInfo.InvariantCulture, $"Setup 100%: {_wizardSetupY:0.00} cd/m². {WizardPanelLightLabel}: {(WizardPanelLightAvailable ? WizardPanelLight.ToString("0", CultureInfo.InvariantCulture) : "--")}.")
            : "HDR uses 100% panel light. The first calibrated 100% read sets the peak reference.";
        OnPropertyChanged(nameof(WizardConfirmText));
        OnPropertyChanged(nameof(WizardShowsBack));
        WizardPhase = "confirm";
    }

    private LgGreyscaleOptions WizardGreyOptions()
    {
        int bits;
        bool limited, ycc;
        if (_wizardOutput is { } o)
        {
            bits = o.BitDepth >= 10 ? 10 : 8;
            limited = o.Range != SignalRange.Full;
            ycc = o.ColorFormat != PGeneratorColorFormat.Rgb;
        }
        else
        {
            // Without a PGenerator, the computer's output is RGB Full (10-bit in HDR). The TV's own
            // generator takes video levels in SDR, super-white included, as a YCbCr Limited signal does.
            bits = IsHdr || TvDrawsSdr ? 10 : 8;
            limited = TvDrawsSdr;
            ycc = TvDrawsSdr;
        }
        if (Signal == SignalMode.DolbyVision)
        {
            bits = 10;
            limited = !ResolveDvFull();
            ycc = true;
        }
        return new LgGreyscaleOptions
        {
            Signal = WizardSignal,
            Bits = bits,
            Limited = limited,
            Ycc = ycc,
            TargetGamma = Signal == SignalMode.Sdr ? WizardGamma : "2.2",
            TargetDeltaE = Math.Round(Math.Clamp(double.IsFinite(WizardTargetDe) && WizardTargetDe > 0 ? WizardTargetDe : 0.5, 0.1, 10), 1),
            DarkDetail = _wizardFull ? FullDarkDetail : WizardDarkDetail,
            FullWorkflow = _wizardFull,
            // The Targets card: a custom white point, and a manual black level. Target White is for charts and
            // normal readings: this run measures the peak and calibrates down from it, so a typed level would be
            // taken as that peak and leave every grey below it wrong. The panel light sets how bright white is.
            WhiteX = TargetWhitePoint.X,
            WhiteY = TargetWhitePoint.Y,
            TargetBlackLuminance = !TargetBlackFollowsMeasured && TargetBlackNits is >= 0 ? TargetBlackNits : null,
            FallbackWhiteLuminance = Signal == SignalMode.Sdr && _wizardSetupY > 0 ? _wizardSetupY : null,
        };
    }

    private PatchRequest GreyPatch(LgGreyscaleStep step, LgGreyscaleOptions options) => new()
    {
        R = step.Code,
        G = step.Code,
        B = step.Code,
        InputMax = step.InputMax,
        Range = options.Limited ? SignalRange.Limited : SignalRange.Full,
        Signal = Signal,
        WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100),
        AplPercent = _settings.MeasurementAplPercent,
        MaxLuminance = MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000,
        Name = step.Label,
    };

    /// <summary>▶ Start: enters calibration mode, runs the greyscale and commits the final curve.</summary>
    [RelayCommand]
    private async Task WizardStartAsync()
    {
        if (!DemoAutoCal && AutoCalBlocker() is { } blocked)
        {
            SetWizardStatus(blocked, true);
            return;
        }
        if (!DemoAutoCal && await HoldWizardObserverAsync() is { } observerProblem)
        {
            SetWizardStatus(observerProblem, true);
            return;
        }
        WizardRetryOffered = false;
        WizardTargetDe = Math.Round(Math.Clamp(double.IsFinite(WizardTargetDe) && WizardTargetDe > 0 ? WizardTargetDe : 0.5, 0.1, 10), 1);
        _wizardOptions = WizardGreyOptions();
        var options = _wizardOptions;
        WizardRows.Clear();
        WizardProgress = 0;
        WizardTitle = $"{SignalName(Signal)} greyscale Auto Cal";
        WizardPhase = "running";
        _wizardRunStarted = DateTime.UtcNow;
        SetWizardStatus("Entering LG calibration mode...");
        IsBusy = true;
        if (DemoAutoCal || Signal != SignalMode.DolbyVision) BeginAutoCalGreyscale(options);
        // Dolby Vision checks the patch range first; its ladder is laid out after that.
        else
        {
            BeginPlot(false, Signal);
            SeriesTab = 0;
            EmptyCharts();
        }
        ErrorText = "";
        _wizardCts = new CancellationTokenSource();
        var ct = _wizardCts.Token;
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, WizardStop);
        var progress = new Progress<LgGreyscaleProgress>(p =>
        {
            if (_wizardCts?.Token == ct && WizardIsRunning) OnGreyProgress(p);
        });
        LgCalibrationSession? calibration = null;
        if (DemoAutoCal)
        {
            try
            {
                var demo = new LgGreyscaleAutoCal(options, new DemoPanel(this)) { Progress = progress, RetryDelayUnit = TimeSpan.Zero };
                var result = await Task.Run(() => demo.RunAsync(ct), CancellationToken.None);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                _wizardResult = result;
                if (_wizardFull && result.Completed) await RunFullStagesAsync(result, "Demo run: nothing was written to a TV.", true, ct);
                else ShowWizardResults(result, "Demo run: nothing was written to a TV.");
            }
            finally
            {
                IsBusy = false;
                LiveStimulus = null;
                LiveBar = null;
                _wizardCts?.Dispose();
                _wizardCts = null;
            }
            return;
        }
        string? restoreMapMode = null;
        _dvUserMapMode = null;
        try
        {
            if (Signal == SignalMode.DolbyVision && _generators.Current is PGeneratorRemoteGenerator)
            {
                SetWizardStatus("Switching the Dolby Vision map mode to Relative...");
                restoreMapMode = await SetDvMapModeAsync("2", ct);
                // Relative was the user's own setting when nothing had to change.
                _dvUserMapMode = restoreMapMode is null ? "2" : null;
            }
            calibration = await _lg!.RunAsync("Entering LG calibration mode", async _ =>
            {
                var c = await AutoCalSessionAsync(SignalToken, _wizardTv?.PictureMode);
                var start = await c.StartAsync(c.UploadSessionBlock, ct);
                if (!start.Ok) throw new InvalidOperationException(start.Message);
                // Every upload of the run keeps the session open, so the gamma stages are turned off once here.
                await c.DisableGammaStagesAsync(ct);
                return c;
            }, ct);
            if (Signal == SignalMode.DolbyVision)
            {
                bool full = await ProbeDvRangeAsync(m => SetWizardStatus(m), ct);
                options = _wizardOptions = options with { Limited = !full };
                BeginAutoCalGreyscale(options);
            }
            var device = new WizardDevice(this, calibration, options);
            var run = new LgGreyscaleAutoCal(options, device)
            {
                Progress = progress,
                Log = StartupLog.Write,
            };
            LgGreyscaleResult result;
            try
            {
                result = await Task.Run(() => run.RunAsync(ct), CancellationToken.None);
            }
            finally
            {
                await device.RestoreSessionAsync();
            }
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            _wizardResult = result;
            // A standalone Tone Map later in this session sends this curve with the peak, as the reference does.
            if (Signal == SignalMode.Hdr10 && result.Completed && result.Dpg.Length == 3072) _sessionHdrDpg = result.Dpg;
            try
            {
                await _generators.ClearAsync();
            }
            catch (Exception)
            {
                // Clearing the panel is best effort.
            }

            // Commit: the final curve and CAL_END on the same connection.
            string commit;
            bool committed = false;
            if (result.Completed)
            {
                SetWizardStatus("Committing the calibrated 1D LUT to the picture mode...");
                // Full Auto Cal (SDR and HDR10) keeps this session open for the 3D LUT, tone map and shadow fix,
                // and ends it once when the stages finish; Dolby Vision and a plain greyscale run end it here.
                var hold = _wizardFull && Signal != SignalMode.DolbyVision;
                var final = await _lg.RunAsync("Saving the LG calibration", _ =>
                    calibration.Upload1dLutAsync(result.Dpg.Select(v => (double)v).ToArray(), new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = hold }), CancellationToken.None);
                _fullHoldSession = hold && final.Ok && calibration.IsActive;
                if (_fullHoldSession) _lg.AdoptCalibration(calibration);
                committed = final.Ok;
                commit = final.Ok ? "The calibrated 1D LUT was saved to the picture mode." : "The final save was not confirmed: " + final.Message;
                if (!final.Ok && calibration.IsActive) await _lg.RunAsync("Leaving LG calibration mode", _ => calibration.EndAsync(), CancellationToken.None);
            }
            else
            {
                var end = await _lg.RunAsync("Leaving LG calibration mode", _ => calibration.EndAsync(), CancellationToken.None);
                if (!end.Ok && calibration.IsActive) _lg.AdoptCalibration(calibration);
                commit = end.Ok ? "Calibration mode ended." : "The TV did not confirm leaving calibration mode. Restart the TV before another calibration.";
                WizardRetryOffered = end.Ok && !end.EndTolerated && !calibration.IsActive &&
                    result.ExitReason is "pattern_failed" or "read_failed" or "white_no_reading" or "upload_failed";
            }
            if (committed && !_wizardFull) ArchiveCalibration("greyscale", result.Dpg, result.WhiteReference, null, "Greyscale Auto Cal");
            if (_wizardFull && committed) await RunFullStagesAsync(result, commit, false, ct);
            else ShowWizardResults(result, commit);
        }
        catch (Exception error)
        {
            if (calibration?.IsActive == true)
            {
                try
                {
                    await _lg!.RunAsync("Leaving LG calibration mode", _ => calibration.EndAsync(), CancellationToken.None);
                }
                catch (Exception)
                {
                    // Reported below; the TV may need a restart.
                }
            }
            WizardTitle = $"{SignalName(Signal)} greyscale Auto Cal failed";
            SetWizardStatus(error.Message, true);
            WizardResultSummary = error.Message;
            WizardPhase = "results";
        }
        finally
        {
            if (restoreMapMode is not null && _lg?.CalibrationModeActive != true)
            {
                try
                {
                    await SetDvMapModeAsync(restoreMapMode, CancellationToken.None);
                }
                catch (Exception error)
                {
                    WizardResultSummary += " The Dolby Vision map mode could not be restored. " + error.Message;
                }
            }
            // Every stage has closed its calibration session by now, whether the run finished or not.
            if (_lg is not null && await _lg.RestoreGamutAsync(SignalToken) is { Length: > 0 } gamut) WizardResultSummary += " " + gamut;
            IsBusy = false;
            LiveStimulus = null;
            LiveBar = null;
            _wizardCts?.Dispose();
            _wizardCts = null;
        }
    }

    private void OnGreyProgress(LgGreyscaleProgress p)
    {
        if (p.Phase == "sample" && p.Step is { } sample && p.Reading is { } measured)
        {
            PlotAutoCalGrey(sample, measured);
            return;
        }
        if (_wizardCts?.IsCancellationRequested == true) return;
        var name = p.Step is { } s ? s.Label : "LG Auto Cal";
        var text = p.Message.Length > 0 ? p.Message : name;
        if (p.DeltaE is { } de && !text.Contains("ΔE", StringComparison.Ordinal)) text += string.Create(CultureInfo.InvariantCulture, $" | ΔE {de:0.00}");
        SetWizardStatus(text);
        if (p.TotalSteps > 0) WizardProgress = Math.Clamp((_wizardFull ? 55.0 : 100.0) * Math.Max(0, p.StepNumber - 1) / p.TotalSteps, 0, 100);

    }

    private DateTime _wizardRunStarted;

    private void ShowWizardResults(LgGreyscaleResult result, string commit)
    {
        WizardRows.Clear();
        var target = _wizardOptions?.EffectiveTargetDeltaE ?? 0.5;
        foreach (var a in result.Anchors)
        {
            var limit = _wizardOptions is { } o ? LgGreyscaleMath.Limits(o, a.Step.Ire).Target : target;
            WizardRows.Add(new GreyAutoCalRow(
                a.Step.Label,
                a.Skipped ? "--" : Lum(a.Reading.Y),
                Lum(a.TargetLuminance),
                a.Skipped ? "skipped" : a.DeltaE.ToString("0.00", CultureInfo.InvariantCulture),
                a.Iterations.ToString(CultureInfo.InvariantCulture),
                !a.Skipped && a.DeltaE <= limit));
        }
        var body = result.Anchors.Where(a => !a.Skipped && !a.Step.IsPeak && double.IsFinite(a.DeltaE)).ToList();
        string stats = body.Count > 0
            ? string.Create(CultureInfo.InvariantCulture,
                $"Average ΔE ITP {body.Average(a => a.DeltaE):0.00}, max {body.Max(a => a.DeltaE):0.00} at {body.MaxBy(a => a.DeltaE)!.Step.Label}. White {result.WhiteReference:0.0} cd/m², black {result.BlackLuminance:0.0000} cd/m².")
            : "";
        WizardResultSummary = $"{result.Message} {stats} {commit}".Trim();
        var outcome = result.Completed ? "complete" : result.ExitReason == "cancelled" ? "stopped" : "did not finish";
        WizardTitle = $"{SignalName(Signal)} greyscale Auto Cal {outcome}";
        SetWizardStatus(result.Completed ? $"{result.Anchors.Count} points in {result.Iterations} attempts, {RunTime(DateTime.UtcNow - _wizardRunStarted)}." : result.Message, !result.Completed && result.ExitReason != "cancelled");
        WizardToneMapOffered = result.Completed && Signal == SignalMode.Hdr10;
        WizardToneMapText = string.Create(CultureInfo.InvariantCulture,
            $"HDR10 greyscale done. Re-read the 100% peak and upload the HDR tone map for the calibrated {result.WhiteReference:0} cd/m² white?");
        WizardProgress = _wizardFull && result.Completed ? 55 : 100;
        WizardPhase = "results";
    }

    private static string RunTime(TimeSpan t) => t.TotalHours >= 1
        ? $"{(int)t.TotalHours} h {t.Minutes} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(0, t.Seconds)} s";

    private static string Lum(double y) => y >= 10 ? y.ToString("0.00", CultureInfo.InvariantCulture) : y.ToString("0.0000", CultureInfo.InvariantCulture);

    [RelayCommand]
    private Task WizardRetryAsync() => WizardIsResults && WizardRetryOffered && !IsBusy
        ? WizardStartAsync()
        : Task.CompletedTask;

    [RelayCommand]
    private async Task WizardToneMapAsync()
    {
        WizardToneMapOffered = false;
        GreyWizardOpen = false;
        AutoCalChoice = "tone-map";
        // The tone map holds the observer too, so the greyscale's hold is let go only after it.
        await MeasureUploadToneMapAsync();
        ReleaseWizardObserver();
    }

    /// <summary>■ Stop or Close: ends the luminance loop or the run, and closes the wizard.</summary>
    [RelayCommand]
    private void WizardStop()
    {
        if (AutomationActive)
        {
            AutomationStopRequested?.Invoke();
            return;
        }
        WizardUseCaseContinueCommand.Cancel();
        _luminanceCts?.Cancel();
        if (_fullSeriesRunning)
        {
            _fullStopRequested = true;
            _run?.Cancel();
            return;
        }
        if (_wizardCts is { } cts)
        {
            SetWizardStatus("Stopping Auto Cal…");
            cts.Cancel();
            return;
        }
        // The results of a finished Full Auto Cal stay until the next run, so its report can still be made.
        var keepResults = WizardIsResults && FullResultsOpen;
        GreyWizardOpen = false;
        WizardRetryOffered = false;
        WizardPhase = "";
        _wizardFull = false;
        if (keepResults) ReleaseWizardObserver();
        else ResetFullState();
        _ = ClearPanelQuietlyAsync();
    }

    private async Task ClearPanelQuietlyAsync()
    {
        try
        {
            await _generators.ClearAsync();
        }
        catch (Exception)
        {
            // Nothing is shown, or the generator is gone.
        }
    }

    /// <summary>How long a projector's first patch stays up before it is read.</summary>
    private static readonly TimeSpan ProjectorNotice = TimeSpan.FromSeconds(15);

    /// <summary>Shows patches and reads the meter for the greyscale engine, and uploads its curves to the TV.</summary>
    private sealed class WizardDevice(CalibrationPageViewModel owner, LgCalibrationSession calibration, LgGreyscaleOptions options) : ILgGreyscaleDevice
    {
        private readonly ReadInsertion _insertion = AutoCalInsertion(owner._settings, options.IsHdr);
        private PatchRequest? _confirmedPatch;
        private long _firstPatchShown;
        private readonly SeriesRunOptions _run = MeasurementRunOptions.From(owner._settings, options.IsHdr);
        private Tpgc.Core.Meters.MeterSettings? _sessionBefore;
        private bool _noticeGone = !calibration.Session.Capabilities.IsProjector;

        private static ReadInsertion AutoCalInsertion(Tpgc.Core.Settings.AppSettings settings, bool hdr)
        {
            var run = MeasurementRunOptions.From(settings, hdr);
            return new ReadInsertion(run.TimeInsertion, run.PatchInsertion,
                strategy: hdr ? CodeStrategy.Hdr20Codes : CodeStrategy.Autocal26Codes);
        }

        public async Task<CieXyz> ReadAsync(LgGreyscaleStep step, CancellationToken cancellationToken)
        {
            var settings = owner._settings;
            var patch = owner.GreyPatch(step, options);
            // The Low Light Handler of the Measurement Options: a patch whose target is below the trigger is averaged.
            var wanted = MeterSessionSwitch.LowLightMode(step.ExpectedLuminance, _run);
            var before = await MeterSessionSwitch.ChangeAsync(owner._meters.Current, s => s with { Integration = wanted }, unattended: true, cancellationToken);
            _sessionBefore ??= before;
            var inserted = await _insertion.RunAsync((frame, token) => Dispatcher.UIThread.InvokeAsync(async () =>
            {
                _confirmedPatch = null;
                owner.SetWizardStatus($"Pattern insertion before {step.Label}");
                await owner._generators.ShowPatchAsync(frame, token);
            }), patch, cancellationToken, settleBeforePatch: false);
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Repeated reads of an accepted LG patch need a new meter sample but no new switch.
                if (owner._generators.Current is LgTvPatternGenerator && _confirmedPatch == patch
                    && owner._generators.LastPatch == patch) return;
                _confirmedPatch = null;
                await owner._generators.ShowPatchAsync(patch, cancellationToken);
                _confirmedPatch = patch;
                if (_firstPatchShown == 0) _firstPatchShown = Stopwatch.GetTimestamp();
            });
            if (inserted) await Task.Delay(SeriesRunner.AfterInsertion, cancellationToken);
            int settle = Math.Max(Math.Max(1000, settings.SettleMilliseconds), options.IsHdr ? 1000 : 1800);
            if (step.IsPeak && !options.IsHdr) settle = Math.Max(settle, 3000);
            await Task.Delay(settle, cancellationToken);
            await WaitForNoticeAsync(cancellationToken);
            var meter = owner._meters.Current ?? throw new InvalidOperationException("The meter was disconnected.");
            var reading = await meter.ReadAsync(cancellationToken);
            Dispatcher.UIThread.Post(() => owner.Show(reading));
            return new CieXyz(reading.X, reading.Y, reading.Z);
        }

        /// <summary>Puts the meter back on the mode it was opened with, after a low-light read.</summary>
        public async Task RestoreSessionAsync()
        {
            if (_sessionBefore is not { } before) return;
            _sessionBefore = null;
            try
            {
                if (owner._meters.Current is { IsOpen: true } meter)
                    await MeterSessionSwitch.RestoreAsync(meter, before, CancellationToken.None);
            }
            catch (Tpgc.Core.Meters.MeterException)
            {
                // The next series or read reopens the meter as it needs it.
            }
        }

        // A projector shows a notice in a corner for a few seconds when calibration mode starts. Its
        // patches fill the picture, so the notice lies on them: the first patch stays up until it is gone.
        private async Task WaitForNoticeAsync(CancellationToken cancellationToken)
        {
            if (_noticeGone) return;
            while (ProjectorNotice - Stopwatch.GetElapsedTime(_firstPatchShown) is var left && left > TimeSpan.Zero)
            {
                Dispatcher.UIThread.Post(() => owner.SetWizardStatus(
                    $"Waiting for the projector's on-screen notice to clear · {Math.Ceiling(left.TotalSeconds):0} s left"));
                await Task.Delay(left < TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1), cancellationToken);
            }
            _noticeGone = true;
        }

        public async Task UploadAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken)
        {
            // Present the patch again after changing the TV's calibration state.
            _confirmedPatch = null;
            var values = dpg.Select(v => (double)v).ToArray();
            var result = await owner._lg!.RunAsync("Uploading LG 1D LUT", _ =>
                calibration.Upload1dLutAsync(values, new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true }, cancellationToken), cancellationToken);
            if (!result.Ok) throw new InvalidOperationException(result.Message.Length > 0 ? result.Message : "The TV rejected the 1D LUT.");
        }
    }

    /// <summary>The TPGC_DEMO_AUTOCAL panel: a tinted 2.2-gamma display behind the 1D LUT, read a little noisily.</summary>
    private sealed class DemoPanel(CalibrationPageViewModel owner) : ILgGreyscaleDevice
    {
        private int[] _dpg = LgDpgCurve.Identity();
        private readonly Random _random = new(11);

        public async Task<CieXyz> ReadAsync(LgGreyscaleStep step, CancellationToken cancellationToken)
        {
            await Task.Delay(40, cancellationToken);
            if (step.IsBlack) return new CieXyz(0, 0, 0);
            double peak = owner._wizardSetupY > 0 ? owner._wizardSetupY * 1.08 : 150;
            double Channel(int c, double tint) => tint * peak * Math.Pow(Math.Clamp(_dpg[c * 1024 + step.DpgIndex] / 32736.0, 0, 2), 2.15);
            double r = Channel(0, 1.06), g = Channel(1, 1.0), b = Channel(2, 0.9);
            double n = 1 + 0.002 * (_random.NextDouble() - 0.5);
            var xyz = new CieXyz((0.4124 * r + 0.3576 * g + 0.1805 * b) * n, (0.2126 * r + 0.7152 * g + 0.0722 * b) * n, (0.0193 * r + 0.1192 * g + 0.9505 * b) * n);
            return xyz;
        }

        public Task UploadAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken)
        {
            _dpg = dpg.ToArray();
            return Task.CompletedTask;
        }
    }
}
