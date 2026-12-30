using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Reports;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.App.Services;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Patterns;
using Tpgc.Lg;
using Tpgc.Lg.Calibration.Greyscale;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

// Full Auto Cal (PGenerator+ meterStartFullAutoCal): display type, a confirm dialog with the
// picture mode and options, an optional Pre-Cal report, the greyscale wizard steps, then
// greyscale -> 3D LUT (SDR, HDR10) or greyscale -> Dolby Vision configuration (DV), the
// Shadow Fix stage for HDR10 when ticked, and a Post-Cal report on demand.
public partial class CalibrationPageViewModel
{
    private bool _wizardFull;

    /// <summary>
    /// True while Full Auto Cal holds one LG calibration session from the greyscale commit through the
    /// 3D LUT and tone map. The shadow fix and the fine tune read the finished picture, so it ends before them.
    /// </summary>
    private bool _fullHoldSession;

    /// <summary>True when the stages write into the session Full Auto Cal holds open.</summary>
    private bool InHeldSession => _fullHoldSession && _lg?.CalibrationModeActive == true;

    /// <summary>A 1D curve bind: inside the held session (no CAL_START or CAL_END), or a session of its own.</summary>
    private Tpgc.Lg.Calibration.LgCalibrationStepOptions CurveBindOptions() => InHeldSession
        ? new Tpgc.Lg.Calibration.LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true }
        : new Tpgc.Lg.Calibration.LgCalibrationStepOptions { CalibrationModeActive = false, KeepCalibrationMode = false };

    /// <summary>Ends the session Full Auto Cal held, once. Returns a note for the results when the TV did not confirm.</summary>
    private async Task<string> EndHeldSessionAsync()
    {
        var held = _fullHoldSession;
        _fullHoldSession = false;
        if (!held || _lg is null || !_lg.CalibrationModeActive) return "";
        try
        {
            // Ends the adopted session (the one the greyscale commit kept open) and clears the service's record of it.
            var end = await _lg.EndCalibrationModeAsync(_lg.CalibrationPictureMode, SignalToken, CancellationToken.None);
            return end.Ok ? "" : " The TV did not confirm leaving calibration mode; restart the TV before another calibration.";
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return " Leaving calibration mode failed (" + error.Message + "); restart the TV before another calibration.";
        }
    }
    private bool _fullConfigured;
    private bool _fullPreCalSkipped;

    /// <summary>True when the Pre-Cal step chose the Pre-Cal saved by an earlier run that did not finish.</summary>
    private bool _fullUseSavedPreCal;

    /// <summary>True on the Pre-Cal step when a recent Pre-Cal for this signal is saved, so it can be reused.</summary>
    [ObservableProperty]
    public partial bool FullHasSavedPreCal { get; set; }
    private bool _fullSeriesRunning;

    /// <summary>What the before or after readings are doing, for the run card; empty when none run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsReportReads), nameof(FullResultsCanReopen))]
    public partial string ReportReadsText { get; set; } = "";

    [ObservableProperty]
    public partial string ReportReadsTitle { get; set; } = "";

    [ObservableProperty]
    public partial double ReportReadsProgress { get; set; }

    public bool ShowsReportReads => ReportReadsText.Length > 0 && !AutomationActive;

    private void ReportReads(string text, double progress)
    {
        SetAutoCalStatus(text);
        ReportReadsText = text;
        ReportReadsProgress = progress;
    }
    private bool _fullStopRequested;
    private bool _lastSeriesCompleted;
    private ushort[]? _fullRetryPayload;
    private readonly List<ReportSnapshot> _fullPreSnapshots = [];
    private readonly List<ReportSnapshot> _fullPostSnapshots = [];

    /// <summary>When the Pre-Cal side was rebuilt from the saved runs after a restart: when it was measured.</summary>
    private DateTimeOffset? _fullPreRestoredFrom;

    public bool WizardIsFullConfirm => WizardPhase == "fullconfirm";
    public bool WizardIsPreCal => WizardPhase == "precal";
    public bool WizardShowsGreyResults => WizardIsResults && WizardRows.Count > 0;

    /// <summary>Runs the 3D LUT stage with status and live measurements sent back to Calibration.</summary>
    public Func<string, string?, Action<string>?, Action<MeasurementSeries, SeriesProgress?>?, CancellationToken, Task<LutWorkflowResult>>? RunFull3dLut { get; set; }

    /// <summary>Uploads a solved payload again from the 3D LUT page.</summary>
    public Func<ushort[], Task<LutWorkflowResult>>? RetryFull3dUpload { get; set; }

    /// <summary>The lattice series the 3D LUT page offers.</summary>
    public Func<IReadOnlyList<LutChoice>>? FullLatticeSeries { get; set; }

    // ---- Confirm dialog ----

    public ObservableCollection<LgPictureModeOption> FullPictureModes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullModeConfirmText), nameof(FullCanContinue))]
    public partial LgPictureModeOption? FullPictureMode { get; set; }

    /// <summary>True when the TV reports its picture mode; false (2016-2021 sets) asks the operator to confirm it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullNeedsModeConfirm), nameof(FullCanContinue))]
    public partial bool FullModeReportable { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullCanContinue))]
    public partial bool FullModeConfirmed { get; set; }

    [ObservableProperty]
    public partial string FullModeHint { get; set; } = "";

    public bool FullNeedsModeConfirm => !FullModeReportable && FullPictureModes.Count > 0;

    public string FullModeConfirmText => FullPictureMode is { } m
        ? $"I checked the TV: it is in {m.Label} (Settings → Picture → Picture Mode)"
        : "Select the picture mode first";

    public bool FullCanContinue => FullPictureMode is not null && (FullModeReportable || FullModeConfirmed);

    [ObservableProperty]
    public partial bool FullDarkDetail { get; set; }

    [ObservableProperty]
    public partial bool FullShadowFix { get; set; }

    /// <summary>Fine tunes the LUT that is on the TV; the flag asks for the thorough set.</summary>
    public Func<ushort[], bool, Action<string>, CancellationToken, Task<LutWorkflowResult>>? TuneFullLut { get; set; }

    /// <summary>The live cube of the 3D LUT stage and the fine tune.</summary>
    public LutBuild LutBuild
    {
        get;
        set
        {
            field = value;
            value.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LutBuild.IsVisible)) OnPropertyChanged(nameof(ShowDeltaEBars));
            };
        }
    } = new();

    /// <summary>One choice that sets Dark Detail, the shadow fix and the 3D LUT; Advanced shows them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullIsAdvanced), nameof(FullLevelHint), nameof(FullShowsShadowFix), nameof(FullShowsProfiling), nameof(FullIsLattice), nameof(FullCanTuneAfter))]
    public partial KeyChoice? FullLevel { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<KeyChoice> FullLevels { get; set; } = [];

    public bool FullIsAdvanced => FullLevel?.Key == CalibrationLevels.Advanced;
    public string FullLevelHint => CalibrationLevels.Describe(Signal, FullLevel?.Key ?? "");

    /// <summary>Fine tune after one of the larger profiles.</summary>
    [ObservableProperty]
    public partial bool FullTuneAfter { get; set; }

    public bool FullCanTuneAfter => FullShowsProfiling && CalibrationLevels.CanTuneAfter(FullProfiling?.Key);

    private CalibrationLevels.LutPlan FullPlan => Signal == SignalMode.DolbyVision
        ? new("", false, false) : CalibrationLevels.Plan(FullProfiling?.Key, FullTuneAfter);

    // A level only sets the options, so the run has one source. Advanced puts the last hand-picked ones back.
    partial void OnFullLevelChanged(KeyChoice? value)
    {
        if (value is null) return;
        var preset = CalibrationLevels.For(Signal, value.Key);
        FullDarkDetail = preset?.DarkDetail ?? _settings.FullAutoCalDarkDetail;
        FullShadowFix = preset?.ShadowFix ?? _settings.FullAutoCalShadowFix;
        FullTuneAfter = preset is null && _settings.FullAutoCalTuneAfter;
        var lut = preset?.Lut ?? _settings.FullAutoCalProfiling ?? "finetune";
        FullProfiling = FullProfilingChoices.FirstOrDefault(c => c.Key == lut) ?? FullProfilingChoices[0];
    }

    public bool FullShowsShadowFix => FullIsAdvanced && Signal == SignalMode.Hdr10;
    public bool FullShowsProfiling => FullIsAdvanced && Signal is SignalMode.Sdr or SignalMode.Hdr10;
    public string FullProfilingLabel => Signal == SignalMode.Hdr10 ? "3D LUT builder" : "3D LUT profiling";

    [ObservableProperty]
    public partial IReadOnlyList<LutChoice> FullProfilingChoices { get; set; } = LutChoices(false);

    /// <summary>The ways to make a 3D LUT. HDR10 takes the matrix ones only.</summary>
    internal static IReadOnlyList<LutChoice> LutChoices(bool matrixOnly) => matrixOnly ? AllLutChoices[..3] : AllLutChoices;

    private static readonly LutChoice[] AllLutChoices =
    [
        new("Matrix + Fine tune (recommended)", "finetune"),
        new("Matrix + Thorough fine tune", "thorough"),
        new("Matrix only (5 patches)", "matrix"),
        new("Skeleton WRGB (45 patches)", "skeleton"),
        new("Hybrid 3³ (63 patches)", "hybrid3"),
        new("Hybrid 5³ (161 patches)", "hybrid5"),
        new("Hybrid 9³ (765 patches)", "hybrid9"),
        new("Lattice series… (N³ only)", "lattice"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullIsLattice), nameof(FullCanTuneAfter), nameof(FullProfilingHint))]
    public partial LutChoice? FullProfiling { get; set; }

    public bool FullIsLattice => FullShowsProfiling && FullProfiling?.Key == "lattice";

    public ObservableCollection<LutChoice> FullLatticeChoices { get; } = [];

    [ObservableProperty]
    public partial LutChoice? FullLattice { get; set; }

    public string FullProfilingHint
    {
        get
        {
            int grid = _lg?.Session?.Capabilities.LutGrid ?? 0;
            var size = grid is 17 or 33 ? $"{grid}³" : "17³ or 33³ (set by the TV model)";
            if (CalibrationLevels.DescribeLut(Signal, FullProfiling?.Key) is { Length: > 0 } hint) return $"{hint} The upload is {size}.";
            return $"Skeleton = multi-level WRGB ramps. Hybrid = skeleton + volume cube, deduped. Lattice = N³ only. All produce a {size} upload.";
        }
    }

    public string FullLead => Signal switch
    {
        SignalMode.DolbyVision => "Runs the Dolby Vision calibration in one pass:",
        SignalMode.Hdr10 => "Runs the HDR10 calibration in one pass:",
        _ => "Runs the calibration in one pass:",
    };

    public string FullStages => string.Join("\n", (Signal switch
    {
        SignalMode.DolbyVision => new[]
        {
            "Optional before report of the current state.",
            "Reset clears the active LG greyscale DDC state.",
            "HDR greyscale AutoCal.",
            "Builds the Dolby Vision profile and uploads it to the TV.",
            "Tone Mapping Shadow Fix, unless the level is Fast: measures the 5 to 65% greys as the TV shows them and corrects the 1D LUT.",
        },
        SignalMode.Hdr10 => new[]
        {
            "Optional before report of the current HDR state.",
            "Reset clears the LG greyscale DDC state and the 3D LUT baseline.",
            "HDR greyscale AutoCal.",
            "HDR10 3D LUT AutoCal, with a verified upload to the TV.",
            "Tone map and optional Tone Mapping Shadow Fix.",
            "Optional fine tune of the 3D LUT.",
        },
        _ => new[]
        {
            "Optional before report of the current state.",
            "Reset clears the LG greyscale DDC state and the 3D LUT baseline.",
            "Greyscale AutoCal on the LG greyscale points.",
            "Colour-only 3D LUT AutoCal, with a verified upload to the TV.",
            "Optional fine tune of the 3D LUT.",
        },
    }).Select((t, i) => $"{i + 1}. {t}"));

    // ---- Results ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullResultsCanReopen))]
    public partial bool FullResultsOpen { get; set; }

    /// <summary>True after the results of a finished Full Auto Cal were closed: they can be shown again until the next run.</summary>
    public bool FullResultsCanReopen => FullResultsOpen && !GreyWizardOpen && !ShowsReportReads && !AutomationActive;

    private SignalMode _fullResultsSignal;

    private static string SignalLabelOf(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };

    /// <summary>Shows the results again, for a Post-Cal report that was stopped or not made yet.</summary>
    [RelayCommand]
    private void ReopenFullResults()
    {
        if (!FullResultsCanReopen || _wizardCts is not null) return;
        if (Signal != _fullResultsSignal)
        {
            SetAutoCalStatus($"These results are from {SignalLabelOf(_fullResultsSignal)}. Choose that signal first.", true);
            return;
        }
        _wizardFull = true;
        WizardPhase = "results";
        GreyWizardOpen = true;
    }

    [ObservableProperty]
    public partial string FullDurationText { get; set; } = "";

    [ObservableProperty]
    public partial string FullWorstText { get; set; } = "";

    [ObservableProperty]
    public partial string FullApplyAllStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool FullApplyAllBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardShowsGreyResults))]
    public partial bool FullRetryOpen { get; set; }

    [ObservableProperty]
    public partial string FullRetryDetail { get; set; } = "";

    [ObservableProperty]
    public partial bool FullRetryBusy { get; set; }

    [ObservableProperty]
    public partial bool FullPostReportBusy { get; set; }

    [ObservableProperty]
    public partial string FullPostReportText { get; set; } = "📄 Generate Post-Cal Report";

    private string FullStepText() => WizardPhase switch
    {
        "displaytype" => "Full Auto Cal · Display type",
        "fullconfirm" => "Full Auto Cal · Workflow",
        "precal" => "Full Auto Cal · Pre-Cal report",
        "targets" => "Full Auto Cal · Calibration targets",
        "usecase" => "Full Auto Cal · Use case",
        "gamma" => "Full Auto Cal · Gamma target",
        "reset" => "Full Auto Cal · Picture mode reset",
        "luminance" => "Full Auto Cal · 100% luminance",
        "confirm" => "Full Auto Cal · Start",
        "running" => "Full Auto Cal · Calibrating",
        "results" => "Full Auto Cal · Results",
        _ => "Full Auto Cal",
    };

    private void ResetFullState()
    {
        // The wizard is closing or starting over: the meter goes back to its own observer.
        ReleaseWizardObserver();
        _fullConfigured = false;
        _fullPreCalSkipped = false;
        _fullUseSavedPreCal = false;
        _fullStopRequested = false;
        _fullRetryPayload = null;
        _fullPreSnapshots.Clear();
        _fullPostSnapshots.Clear();
        _fullPreRestoredFrom = null;
        FullResultsOpen = false;
        FullRetryOpen = false;
        FullRetryDetail = "";
        FullApplyAllStatus = "";
        FullDurationText = "";
        FullWorstText = "";
        FullPostReportBusy = false;
        FullPostReportText = "📄 Generate Post-Cal Report";
    }

    /// <summary>▶ Full Auto Cal: display type first, then the workflow dialog.</summary>
    [RelayCommand]
    private Task StartFullAutoCalAsync()
    {
        if (!DemoAutoCal && (_lg is null || !_lg.IsConnected))
        {
            SetAutoCalStatus(AutoCalTvConnectionHint, true);
            return Task.CompletedTask;
        }
        if (!DemoAutoCal) RunLog.Settings("Full Auto Cal", _settings, _generators);
        return BeginWizardAsync(true);
    }

    // The picture modes that can take calibration data (PGenerator+ meterFullAutoCalModeCalibratable).
    private static readonly Regex CalibratableMode = new(
        "^(?:isf)?expert[12]$|^cinema$|^filmmaker(?:mode)?$|^game$|^technicolor(?:expert)?$|^hdr(?:cinema|filmmaker(?:mode)?|game|technicolor(?:expert)?)$|^dolby(?:vision|hdr)(?:cinema|cinemabright|cinemadark|filmmaker|game)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether the TV reports its picture mode: the reviewed profile's answer, else by model
    /// (2016-2021 OLEDs cannot, 2022 and newer can).
    /// </summary>
    internal static bool? PictureModeReportable(string model, bool? profile)
    {
        if (profile is { } p) return p;
        if (Regex.IsMatch(model ?? "", @"OLED\d*[A-Z](6|7|8|9|X|1)", RegexOptions.IgnoreCase)) return false;
        if (Regex.IsMatch(model ?? "", @"OLED\d*[A-Z](2|3|4|5)", RegexOptions.IgnoreCase)) return true;
        return null;
    }

    private bool? TvModeReportable()
    {
        if (DemoAutoCal || _lg?.Session is not { } session) return true;
        bool? profile = session.Capabilities.Data["runtime"] is System.Text.Json.Nodes.JsonObject runtime && runtime["picturemode_readable"] is not null
            ? session.Capabilities.PictureModeReadable(session.Generation)
            : session.Generation.PictureModeReadForbidden ? false
            : session.Generation.GenerationId == "lg2022plus_oled" ? true : null;
        return PictureModeReportable(session.ModelName, profile);
    }

    partial void OnFullPictureModeChanged(LgPictureModeOption? value) => FullModeConfirmed = false;

    private void ShowFullConfirm()
    {
        FullPictureModes.Clear();
        var current = _wizardTv?.PictureMode ?? "";
        IReadOnlyList<LgPictureModeOption> options;
        bool? reportable;
        if (DemoAutoCal || _lg?.Session is not { } session)
        {
            options = Signal switch
            {
                SignalMode.Hdr10 => [new("hdrCinema", "Cinema"), new("hdrFilmMaker", "Filmmaker Mode")],
                SignalMode.DolbyVision => [new("dolbyVisionCinema", "Cinema"), new("dolbyVisionFilmMaker", "Filmmaker Mode")],
                _ => [new("expert1", "Expert (Bright Space)"), new("expert2", "Expert (Dark Space)"), new("cinema", "Cinema"), new("filmMaker", "Filmmaker Mode")],
            };
            reportable = true;
        }
        else
        {
            options = _lg.PictureModeOptions(SignalToken, current);
            reportable = TvModeReportable();
        }
        foreach (var o in options.Where(o => CalibratableMode.IsMatch(o.Value))) FullPictureModes.Add(o);
        var canonical = DemoAutoCal || _lg is null ? current : _lg.CanonicalPictureMode(current, SignalToken);
        FullPictureMode = FullPictureModes.FirstOrDefault(o => string.Equals(o.Value, canonical, StringComparison.OrdinalIgnoreCase))
            ?? FullPictureModes.FirstOrDefault(o => string.Equals(o.Value, current, StringComparison.OrdinalIgnoreCase));
        FullModeReportable = reportable != false;
        FullModeConfirmed = false;
        var signalName = Signal switch { SignalMode.Hdr10 => "HDR10", SignalMode.DolbyVision => "Dolby Vision", _ => "SDR" };
        FullModeHint = FullPictureModes.Count == 0
            ? $"This TV has no picture mode that takes calibration data with a {signalName} signal, so Full Auto Cal cannot run in this signal mode."
            : FullModeReportable
                ? "The calibration is saved into this picture mode. TPGC switches the TV to it when you continue."
                : "The calibration is saved into this picture mode. This TV cannot report which mode it is in, so set the same mode on the TV with the remote.";
        FullLatticeChoices.Clear();
        if (FullLatticeSeries is { } lattices)
            foreach (var l in lattices()) FullLatticeChoices.Add(l);
        FullLattice = FullLatticeChoices.FirstOrDefault(c => c.Key == "cube5") ?? FullLatticeChoices.FirstOrDefault();
        FullProfilingChoices = LutChoices(Signal == SignalMode.Hdr10);
        FullLevels = [.. CalibrationLevels.For(Signal).Select(l => new KeyChoice(l.Label, l.Key))];
        FullLevel = null;
        FullLevel = FullLevels.First(l => l.Key == CalibrationLevels.Normalize(_settings.AutoCalLevel, Signal));
        OnPropertyChanged(nameof(FullProfilingLabel));
        OnPropertyChanged(nameof(FullNeedsModeConfirm));
        OnPropertyChanged(nameof(FullShowsShadowFix));
        OnPropertyChanged(nameof(FullShowsProfiling));
        OnPropertyChanged(nameof(FullIsLattice));
        OnPropertyChanged(nameof(FullProfilingHint));
        OnPropertyChanged(nameof(FullLead));
        OnPropertyChanged(nameof(FullStages));
        WizardTitle = "Full Auto Cal";
        SetWizardStatus("Review the workflow before starting.");
        WizardPhase = "fullconfirm";
    }

    /// <summary>▶ Continue on the workflow dialog: selects the picture mode, then the Pre-Cal question.</summary>
    [RelayCommand]
    private async Task FullConfirmContinueAsync()
    {
        if (FullPictureMode is not { } mode || !FullCanContinue)
        {
            SetWizardStatus(FullPictureModes.Count == 0 ? FullModeHint : "Select the picture mode and confirm the TV is in it before continuing", true);
            return;
        }
        if (FullLevel is { } level) _settings.AutoCalLevel = level.Key;
        if (FullIsAdvanced)
        {
            // HDR10 and Dolby Vision do not offer every option; the others keep their last choice.
            _settings.FullAutoCalDarkDetail = FullDarkDetail;
            if (Signal == SignalMode.Hdr10) _settings.FullAutoCalShadowFix = FullShadowFix;
            if (FullCanTuneAfter) _settings.FullAutoCalTuneAfter = FullTuneAfter;
            if (FullProfiling is { } method) _settings.FullAutoCalProfiling = method.Key;
        }
        SaveSettingsQuietly();
        var current = _wizardTv?.PictureMode ?? "";
        bool same = string.Equals(mode.Value, current, StringComparison.OrdinalIgnoreCase)
            || (!DemoAutoCal && _lg is not null && string.Equals(mode.Value, _lg.CanonicalPictureMode(current, SignalToken), StringComparison.OrdinalIgnoreCase));
        // When no readback is available the operator has already confirmed the mode on the TV.
        if (!same && (FullModeReportable || current.Length > 0) && !DemoAutoCal && _lg is not null)
        {
            SetWizardStatus($"Switching the TV to {mode.Label}...");
            try
            {
                var selection = await _lg.SelectPictureModeAsync(mode.Value, SignalToken, _wizardTv?.InputKey ?? "");
                if (!selection.Verified && !selection.Switched && (FullModeReportable || selection.ErrorCode == "unknown-picture-mode-label"))
                {
                    SetWizardStatus($"The TV did not switch to {mode.Label}. Select it with the remote, then continue.", true);
                    return;
                }
            }
            catch (Exception error)
            {
                if (FullModeReportable)
                {
                    SetWizardStatus("The picture mode could not be changed: " + error.Message, true);
                    return;
                }
            }
        }
        if (_wizardTv is { } tv) _wizardTv = tv with { PictureMode = mode.Value };
        // Every read of the run (reports and stages) in the CIE 1931 2° observer, as the reference forces for
        // Auto Cal: one switch here, held until the wizard closes, so a spectrometer recalibrates only once.
        if (await HoldWizardObserverAsync() is { } observerProblem)
        {
            SetWizardStatus(observerProblem, true);
            return;
        }
        _fullConfigured = true;
        ShowCalibrationTargets();
    }

    private void ShowPreCalChoices()
    {
        WizardTitle = "Pre-Cal Report Measurements";
        var savedPreCal = SavedPreCal();
        FullHasSavedPreCal = savedPreCal is not null;
        SetWizardStatus(savedPreCal is { } saved
            ? string.Create(CultureInfo.CurrentCulture, $"A Pre-Cal measured {saved.Measured.ToLocalTime():yyyy-MM-dd HH:mm} is saved for this signal (from a run that did not finish). Use it as the before side of the report, or measure a new one to replace it.")
            : "Capture the before measurements for the Full Auto Cal report.");
        WizardPhase = "precal";
    }

    /// <summary>▶ Measure Pre-Cal: Greyscale 21pt, ColorChecker and Sat Sweep, kept as the before side of the report.</summary>
    [RelayCommand]
    private async Task FullMeasurePreCalAsync()
    {
        _fullPreCalSkipped = false;
        _fullUseSavedPreCal = false;
        _fullPreRestoredFrom = null;
        var runs = new List<PreCalRun>();
        var started = DateTimeOffset.Now;
        var ok = await MeasureReportSeriesAsync("Pre-Cal", _fullPreSnapshots, runs);
        if (ok) SavePreCal(started, runs);
        if (!ok)
        {
            if (_fullStopRequested)
            {
                StopFullFromWizard("Pre-cal report measurements were cancelled.");
                return;
            }
            GreyWizardOpen = true;
            WizardPhase = "precal";
            SetWizardStatus(ErrorText.Length > 0 ? "Pre-Cal measurements failed: " + ErrorText : "Pre-Cal measurements did not complete.", true);
            return;
        }
        GreyWizardOpen = true;
        SetWizardStatus("Pre-Cal measurements saved.");
        WizardOptionsContinue();
    }

    [RelayCommand]
    private void FullSkipPreCal()
    {
        _fullPreCalSkipped = true;
        _fullUseSavedPreCal = false;
        _fullPreSnapshots.Clear();
        WizardOptionsContinue();
    }

    /// <summary>Use saved Pre-Cal: the before side of the report is rebuilt from the saved runs at report time.</summary>
    [RelayCommand]
    private void FullUseSavedPreCal()
    {
        if (SavedPreCal() is null)
        {
            FullHasSavedPreCal = false;
            SetWizardStatus("The saved Pre-Cal is no longer available; measure a new one or skip.", true);
            return;
        }
        _fullPreCalSkipped = false;
        _fullUseSavedPreCal = true;
        _fullPreSnapshots.Clear();
        WizardOptionsContinue();
    }

    private void StopFullFromWizard(string message)
    {
        _fullStopRequested = false;
        GreyWizardOpen = false;
        WizardPhase = "";
        _wizardFull = false;
        ResetFullState();
        SetAutoCalStatus(message, true);
        _ = ClearPanelQuietlyAsync();
    }

    /// <summary>The three report series (PGenerator+ meterFullAutoCalReportSeries), in order.</summary>
    private static readonly (int Tab, string Key, string Label)[] ReportSeries =
    [
        (0, "21", "Greyscale 21pt"),
        (1, "classic", "ColorChecker"),
        (1, "sat", "Sat Sweep"),
    ];

    /// <summary>The curve the HDR reports are scored against. The TV's own Dolby Vision patterns never leave gamma 2.2.</summary>
    private string ReportEotf => Signal == SignalMode.DolbyVision && TvDrawsPatterns ? "2.2" : "st2084";

    /// <summary>
    /// Measures the report series with the wizard hidden, and keeps a copy of each as a snapshot;
    /// <paramref name="runs"/>, when given, collects the saved run of each series.
    /// </summary>
    private async Task<bool> MeasureReportSeriesAsync(string prefix, List<ReportSnapshot> into, List<PreCalRun>? runs = null,
        IReadOnlyList<string>? only = null, Action<string, int, ReportSnapshot>? measured = null)
    {
        var chosen = only is null ? ReportSeries : ReportSeries.Where(s => only.Contains(s.Key)).ToArray();
        into.Clear();
        int tab = SeriesTab;
        var eotf = SelectedEotf;
        var gamut = SelectedGamut;
        GreyWizardOpen = false;
        _fullSeriesRunning = true;
        _fullStopRequested = false;
        string? restoreMapMode = null;
        bool observerHeld = false;
        ReportReadsTitle = prefix == "Post-Cal" ? "Full Auto Cal: after readings" : "Full Auto Cal: before readings";
        ReportReads($"Preparing the {prefix} readings", 0);
        // Held across all series: a bright TPGC window between them would undo an OLED's rest on black.
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, WizardStop);
        try
        {
            // As the reference, the before/after reads are taken in the CIE 1931 2° observer the LG targets are
            // defined in, whatever observer the Measurement Options give the meter. Inside a Full Auto Cal run the
            // wizard already holds it, so this only counts.
            if (await HoldStandardObserverAsync() is { } observerProblem)
            {
                SetAutoCalStatus(observerProblem, true);
                return false;
            }
            observerHeld = true;
            // As the reference, the before/after reads are scored against fixed targets: ST 2084 for HDR10 and
            // Dolby Vision, and for Dolby Vision the P3-D65 gamut with the DV engine in Absolute map mode.
            if (Signal is SignalMode.Hdr10 or SignalMode.DolbyVision)
                SelectedEotf = EotfChoices.FirstOrDefault(c => c.Key == ReportEotf) ?? SelectedEotf;
            if (Signal == SignalMode.DolbyVision)
            {
                SelectedGamut = GamutChoices.FirstOrDefault(c => c.Key == "p3d65") ?? SelectedGamut;
                try
                {
                    restoreMapMode = await SetDvMapModeAsync("1", CancellationToken.None);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    SetAutoCalStatus("Failed to switch the Dolby Vision map mode to Absolute: " + error.Message, true);
                    return false;
                }
            }
            for (int i = 0; i < chosen.Length; i++)
            {
                if (prefix == "Post-Cal" && i < 2 && IsOledType() && _generators.Current != null)
                {
                    // Nothing else may use the panel or the meter while it cools.
                    IsBusy = true;
                    try
                    {
                        var opts = WizardGreyOptions();
                        await _generators.ShowPatchAsync(GreyPatch(Tpgc.Lg.Calibration.Greyscale.LgGreyscaleLadder.Black(opts), opts));
                        for (int remaining = i == 0 ? CalibrationLevels.RestSeconds(Signal != SignalMode.Sdr) : 25; remaining > 0; remaining--)
                        {
                            if (_fullStopRequested) return false;
                            ReportReads($"Panel cooldown before {chosen[i].Label} · {remaining} s left", 100.0 * i / chosen.Length);
                            await Task.Delay(1000);
                        }
                    }
                    finally { IsBusy = false; }
                    if (_fullStopRequested) return false;
                }
                var (seriesTab, key, label) = chosen[i];
                SeriesTab = seriesTab;
                if (seriesTab == 0) SelectedGreyscale = GreyscaleChoices.FirstOrDefault(c => c.Key == key) ?? SelectedGreyscale;
                else SelectedColor = ColorChoices.FirstOrDefault(c => c.Key == key) ?? SelectedColor;
                ReportReads($"{prefix} {label} ({i + 1} of {chosen.Length})", 100.0 * i / chosen.Length);
                _lastSeriesCompleted = false;
                await RunSeriesAsync(null);
                if (_fullStopRequested || !_lastSeriesCompleted) return false;
                if (_snapshots.FirstOrDefault(s => s.Key == CurrentSeriesKey()) is not { } snapshot)
                {
                    SetAutoCalStatus($"No report data was captured for {prefix} {label}.", true);
                    return false;
                }
                into.Add(ScoredBothWays(snapshot, $"{prefix.ToLowerInvariant()}-{key}", $"{prefix} {label}"));
                measured?.Invoke(key, i, into[^1]);
                if (_currentRunId is { } runId && _pendingSessionRuns.Count == 0) runs?.Add(new PreCalRun(key, label, runId));
            }
            SetAutoCalStatus($"{prefix} measurements saved");
            return true;
        }
        finally
        {
            _fullSeriesRunning = false;
            ReportReadsText = "";
            SeriesTab = tab;
            // The series that were read stay selected: the charts hold their readings, and another series
            // would be drawn as targets without any.
            if (eotf is not null) SelectedEotf = eotf;
            if (gamut is not null) SelectedGamut = gamut;
            KeepRunOnCharts();
            if (observerHeld) await ReleaseStandardObserverAsync();
            if (restoreMapMode is not null)
            {
                try
                {
                    await SetDvMapModeAsync(restoreMapMode, CancellationToken.None);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    SetAutoCalStatus("The Dolby Vision map mode could not be switched back: " + error.Message, true);
                }
            }
        }
    }

    private static ReportSnapshot CopySnapshot(ReportSnapshot s, string key, string label) => new()
    {
        Key = key,
        Label = label,
        Measured = s.Measured,
        IsColor = s.IsColor,
        Meter = s.Meter,
        GreyDeltaEName = s.GreyDeltaEName,
        ColorDeltaEName = s.ColorDeltaEName,
        GreyAnalysis = s.GreyAnalysis,
        ColorAnalysis = s.ColorAnalysis,
        Readings = s.Readings,
        Cards = s.Cards.ToList(),
        Luminance = s.Luminance,
        Balance = s.Balance,
        Gamma = s.Gamma,
        GammaTitle = s.GammaTitle,
        Eotf = s.Eotf,
        GreyError = s.GreyError,
        GreyErrorTitle = s.GreyErrorTitle,
        BalanceTitle = s.BalanceTitle,
        GreyRows = s.GreyRows.ToList(),
        TwoPointLow = s.TwoPointLow,
        TwoPointHigh = s.TwoPointHigh,
        TwoPointLowTitle = s.TwoPointLowTitle,
        TwoPointHighTitle = s.TwoPointHighTitle,
        Cie = s.Cie,
        ColorError = s.ColorError,
        ColorErrorTitle = s.ColorErrorTitle,
        ColorRows = s.ColorRows.ToList(),
        Averages = s.Averages.ToList(),
        GreyParts = s.GreyParts,
        ColorParts = s.ColorParts,
    };

    /// <summary>
    /// The stages after a committed Full greyscale: the Dolby Vision configuration (DV) or the
    /// colour-only 3D LUT (SDR, HDR10 matrix), then the results.
    /// </summary>
    private async Task RunFullStagesAsync(LgGreyscaleResult grey, string commit, bool demo, CancellationToken ct)
    {
        try
        {
            await RunFullStagesCoreAsync(grey, commit, demo, ct);
        }
        finally
        {
            // Closes the session if no stage needed it closed, whatever the stages did.
            var note = await EndHeldSessionAsync();
            if (note.Length > 0) WizardResultSummary += note;
        }
    }

    private async Task RunFullStagesCoreAsync(LgGreyscaleResult grey, string commit, bool demo, CancellationToken ct)
    {
        ShowWizardResults(grey, commit);
        WizardToneMapOffered = false;
        WizardPhase = "running";
        WizardProgress = 55;
        string stageText;
        bool ok;
        string worst = "";
        bool exportOnly = false;
        if (Signal == SignalMode.DolbyVision)
        {
            WizardTitle = "Full Auto Cal: Dolby Vision profile";
            SetWizardStatus("Measuring the Dolby Vision profile patches...");
            if (demo)
            {
                await Task.Delay(800, CancellationToken.None);
                (ok, stageText) = (true, "Dolby Vision configuration measured and uploaded (demo).");
            }
            else
            {
                (ok, stageText) = await DvConfigCoreAsync(m => SetWizardStatus(m), ct, OnAutoCalProfileProgress, _wizardTv?.PictureMode);
            }
            if (ok && !demo) ArchiveCalibration("full", grey.Dpg, grey.WhiteReference, null, "Full Auto Cal (Dolby Vision)");
            stageText = ok ? "Full Auto Cal complete: greyscale and Dolby Vision profile finished. " + stageText : "The Dolby Vision profile stage failed: " + stageText;
            if (ok && FullShadowFix)
            {
                WizardTitle = "Full Auto Cal · Tone mapping";
                WizardProgress = 75;
                var shadow = await DvShadowFixAsync(grey.Dpg, grey.WhiteReference, demo, ct);
                stageText += " Shadow Fix: " + shadow.Message;
            }
        }
        else
        {
            WizardTitle = "Full Auto Cal: 3D LUT";
            var method = FullPlan.Method;
            SetWizardStatus("Starting 3D LUT AutoCal");
            LutWorkflowResult lut;
            if (demo || RunFull3dLut is null)
            {
                await Task.Delay(800, CancellationToken.None);
                lut = demo
                    ? new LutWorkflowResult(true, "3D LUT uploaded (demo).") { Verified = true, Summary = "demo solve", MethodKey = method }
                    : LutWorkflowResult.Fail("The 3D LUT page is not available.");
            }
            else
            {
                lut = await RunFull3dLut(method, FullLattice?.Key, m => SetWizardStatus(m), OnAutoCalProfileProgress, ct);
                if (!lut.Ok && !lut.WasCancelled && !lut.UploadFailed && !ct.IsCancellationRequested)
                {
                    // One retry after a short wait, as the WebUI does when the stage cannot start.
                    SetWizardStatus("3D LUT AutoCal did not start; retrying once...");
                    await Task.Delay(4000, CancellationToken.None);
                    lut = await RunFull3dLut(method, FullLattice?.Key, m => SetWizardStatus(m), OnAutoCalProfileProgress, ct);
                }
            }
            if (lut.UploadFailed && lut.Payload is { } payload)
            {
                _fullRetryPayload = payload;
                FullRetryDetail = lut.Message.Length > 0 ? lut.Message : "The TV did not verify the upload.";
                FullRetryOpen = true;
                WizardTitle = "3D LUT was not committed";
                SetWizardStatus("The 3D LUT upload was not verified.", true);
                FinishFullTiming();
                WizardPhase = "results";
                return;
            }
            ok = lut.Ok;
            stageText = "";
            var unsmoothed = ok && !demo ? ArchiveCalibration("full", grey.Dpg, grey.WhiteReference, lut.Payload, "Full Auto Cal") : null;
            var curveFinal = false;
            if (ok && Signal == SignalMode.Hdr10)
            {
                if (!lut.Verified)
                {
                    // As the reference: the tone map (and so the shadow fix) only follows a verified 3D LUT.
                    stageText += " The HDR tone map was not uploaded because the 3D LUT upload was not verified.";
                }
                else
                {
                    // The HDR10 tone map at the calibrated peak, with the calibrated curve.
                    SetWizardStatus(string.Create(CultureInfo.InvariantCulture, $"Uploading the HDR tone map (peak {grey.WhiteReference:0} cd/m²)..."));
                    WizardProgress = 75;
                    var (toneMapped, toneText) = await FullToneMapAsync(grey, demo);
                    stageText += toneText;
                    // The TV's own tone mapping, which the shadow fix corrects, only runs outside calibration mode.
                    var ended = FullShadowFix && toneMapped ? await EndHeldSessionAsync() : "";
                    if (ended.Length > 0)
                    {
                        stageText += ended + " Shadow Fix was skipped.";
                    }
                    else if (FullShadowFix && toneMapped)
                    {
                        WizardTitle = "Full Auto Cal · Tone mapping";
                        SetWizardStatus("Loading the calibrated tone curve");
                        var shadow = await ShadowFixCoreAsync(grey.Dpg, grey.WhiteReference, lut.Payload, demo, ct);
                        stageText += " Shadow Fix: " + shadow.Message;
                        // The shadow fix ends with its own low-end smoothing.
                        curveFinal = shadow.Ok;
                    }
                    else if (FullShadowFix)
                    {
                        stageText += " Shadow Fix was skipped because the tone map was not uploaded.";
                    }
                }
            }
            // The last write to the 1D DPG: smooth its low end, as the reference does after every stage.
            if (ok && !curveFinal && !ct.IsCancellationRequested)
            {
                WizardProgress = 82;
                SetWizardStatus("Smoothing the low end of the tone curve...");
                stageText += await FullSmoothCurveAsync(grey, lut.Payload, demo, unsmoothed);
            }
            if (ok && !demo && FullPlan.Tune && lut.Verified && lut.Payload is { } original && TuneFullLut != null)
            {
                string exit = await EndHeldSessionAsync();
                if (exit.Length > 0) stageText += exit + " Fine tune skipped.";
                else
                {
                    WizardProgress = 85;
                    WizardTitle = "Full Auto Cal · Fine tune";
                    var tuned = await TuneFullLut(original, FullPlan.IsThorough, m => SetWizardStatus(m), ct);
                    stageText += " " + tuned.Message;
                    ct.ThrowIfCancellationRequested();
                }
            }
            exportOnly = ok && !lut.Verified;
            stageText = ok
                ? "Full Auto Cal complete: greyscale and 3D LUT finished." + (lut.Verified ? " 3D LUT uploaded and verified." : " 3D LUT uploaded.") + stageText
                : lut.WasCancelled ? "Full Auto Cal stopped during the 3D LUT stage." : "Full Auto Cal could not finish the 3D LUT stage: " + lut.Message;
            // A matrix LUT has no lattice to report on.
            worst = lut.Summary.Length > 0 && method != "matrix" ? "3D LUT: " + lut.Summary : "";
        }
        if (ok)
        {
            stageText += _fullPreSnapshots.Count > 0 || _fullUseSavedPreCal
                ? " Click Generate Post-Cal Report to read Greyscale 21pt, ColorChecker, Sat Sweep again and build a before/after report."
                : " Click Generate Post-Cal Report to read Greyscale 21pt, ColorChecker, Sat Sweep and build a post-cal report.";
        }
        _ = exportOnly;
        WizardTitle = ok ? "Full Auto Cal complete" : "Full Auto Cal did not finish";
        WizardResultSummary = stageText + "\n\nGreyscale: " + WizardResultSummary;
        FullWorstText = worst;
        FinishFullTiming();
        _fullResultsSignal = Signal;
        FullResultsOpen = ok;
        WizardToneMapOffered = false;
        WizardProgress = 100;
        SetWizardStatus(ok ? "All stages finished." : stageText, !ok);
        WizardPhase = "results";
    }

    /// <summary>
    /// Smooths the low end of the calibrated curve and binds it on its own (CAL_START, gamma stages off, curve,
    /// CAL_END), then saves it to Calibration History. The unsmoothed curve stays on the TV if this fails.
    /// </summary>
    private async Task<string> FullSmoothCurveAsync(LgGreyscaleResult grey, ushort[]? lut3d, bool demo, string? unsmoothed)
    {
        var (smoothed, changed) = LgDpgCurve.SmoothLowEnd(grey.Dpg);
        if (changed == 0) return "";
        var done = string.Create(CultureInfo.InvariantCulture, $" Low end of the tone curve smoothed ({changed} entries).");
        if (demo) return done;
        try
        {
            var result = await _lg!.RunAsync("Smoothing the low end of the tone curve", async _ =>
            {
                var calibration = await AutoCalSessionAsync(SignalToken, _wizardTv?.PictureMode);
                return await calibration.Upload1dLutAsync(smoothed.Select(v => (double)v).ToArray(), CurveBindOptions());
            });
            if (!result.Ok) return " The smoothed tone curve was not accepted, so the unsmoothed curve stays: " + result.Message;
            var saved = ArchiveCalibration("smoothed", smoothed, grey.WhiteReference, lut3d, "Full Auto Cal, low end smoothed");
            // The first record is the same calibration before this step. A run with a shadow fix does not come
            // here and keeps the record from before the fix.
            if (saved is not null && unsmoothed is not null) LgArchive?.Delete(unsmoothed);
            return done;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return " The smoothed tone curve was not accepted, so the unsmoothed curve stays: " + error.Message;
        }
    }

    private async Task<(bool Ok, string Text)> FullToneMapAsync(LgGreyscaleResult grey, bool demo)
    {
        if (demo) return (true, string.Create(CultureInfo.InvariantCulture, $" Tone map uploaded at {grey.WhiteReference:0} cd/m²."));
        try
        {
            var dpg = grey.Dpg.Select(v => (double)v).ToArray();
            var result = await _lg!.RunAsync("Uploading the HDR tone map", async _ =>
            {
                var calibration = await AutoCalSessionAsync("hdr10", _wizardTv?.PictureMode);
                // The tone map belongs to the session the 3D LUT upload held open; a second
                // CAL_START would close it. Open one only when nothing is held.
                if (_lg.CalibrationModeActive != true)
                {
                    var start = await calibration.StartAsync(calibration.UploadSessionBlock);
                    if (!start.Ok) return start;
                }
                return await calibration.UploadToneMapAsync(grey.WhiteReference, dpg,
                    new Tpgc.Lg.Calibration.LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = _fullHoldSession });
            });
            if (result.Skipped) StartupLog.Write("Projector tone map: " + result.Message);
            if (result is { Ok: true, Skipped: true }) return (true, " The projector refused the tone map and keeps its own.");
            if (result.Ok) ToneMapLiveY = grey.WhiteReference;
            return result.Ok
                ? (true, string.Create(CultureInfo.InvariantCulture, $" Tone map uploaded at {grey.WhiteReference:0} cd/m²."))
                : (false, " The tone map upload failed: " + result.Message);
        }
        catch (Exception error)
        {
            return (false, " The tone map upload failed: " + error.Message);
        }
    }

    private void FinishFullTiming()
    {
        var t = DateTime.UtcNow - _wizardRunStarted;
        FullDurationText = "Total calibration time: " + (t.TotalHours >= 1
            ? $"{(int)t.TotalHours}h {t.Minutes:00}m {t.Seconds:00}s"
            : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s" : $"{Math.Max(0, t.Seconds)}s");
    }

    /// <summary>Retry upload: sends the exact solved payload again.</summary>
    [RelayCommand]
    private async Task FullRetryUploadAsync()
    {
        if (_fullRetryPayload is not { } payload || RetryFull3dUpload is null || FullRetryBusy) return;
        FullRetryBusy = true;
        SetWizardStatus("Retrying LG 3D LUT upload: reusing the exact generated payload");
        try
        {
            var result = await RetryFull3dUpload(payload);
            if (_lg is not null) await _lg.RestoreGamutAsync(SignalToken);
            if (result.Ok)
            {
                FullRetryOpen = false;
                _fullRetryPayload = null;
                WizardTitle = "Full Auto Cal complete";
                WizardResultSummary = "Full Auto Cal complete: greyscale and 3D LUT finished." + (result.Verified ? " 3D LUT uploaded and verified." : " 3D LUT uploaded.")
                    + " Click Generate Post-Cal Report to read Greyscale 21pt, ColorChecker, Sat Sweep and build a report.\n\nGreyscale: " + WizardResultSummary;
                _fullResultsSignal = Signal;
                FullResultsOpen = true;
                SetWizardStatus("3D LUT upload retry finished.");
            }
            else
            {
                FullRetryDetail = result.Message.Length > 0 ? result.Message : "The TV did not verify the upload.";
                SetWizardStatus("The retry did not verify the upload.", true);
            }
        }
        finally
        {
            FullRetryBusy = false;
        }
    }

    /// <summary>Apply to All Inputs: the TV copies the calibrated picture mode to every input.</summary>
    [RelayCommand]
    private async Task FullApplyAllInputsAsync()
    {
        if (FullApplyAllBusy) return;
        if (DemoAutoCal)
        {
            FullApplyAllStatus = "Demo run: nothing was sent to a TV.";
            return;
        }
        if (_lg is null || !_lg.IsConnected)
        {
            FullApplyAllStatus = "Connect the LG TV first.";
            return;
        }
        FullApplyAllBusy = true;
        FullApplyAllStatus = "Asking the TV to apply the settings to all inputs...";
        try
        {
            var result = await _lg.ApplyToAllInputsAsync();
            FullApplyAllStatus = result.Message.Length > 0 ? result.Message
                : result.Ok ? "Applied picture settings to all inputs" : "The TV did not accept Apply to All Inputs.";
        }
        catch (Exception error)
        {
            FullApplyAllStatus = "Apply to All Inputs failed: " + error.Message;
        }
        finally
        {
            FullApplyAllBusy = false;
        }
    }

    /// <summary>Generate Post-Cal Report: calibration mode off, the three series again, then an HTML report.</summary>
    [RelayCommand]
    private async Task FullGeneratePostReportAsync()
    {
        if (FullPostReportBusy) return;
        if (!DemoAutoCal && AutoCalBlocker() is { } blocked)
        {
            SetWizardStatus(blocked, true);
            return;
        }
        FullPostReportBusy = true;
        FullPostReportText = "Reading Post-Cal...";
        try
        {
            if (!DemoAutoCal && _lg is not null && _lg.CalibrationModeActive)
            {
                SetWizardStatus("Ending LG calibration mode");
                bool off = false;
                for (int attempt = 1; attempt <= 3 && !off; attempt++)
                {
                    try
                    {
                        var end = await _lg.EndCalibrationModeAsync(_wizardTv?.PictureMode ?? "", SignalToken);
                        off = end.Ok || !_lg.CalibrationModeActive;
                    }
                    catch (Exception)
                    {
                        off = !_lg.CalibrationModeActive;
                    }
                    if (!off) await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
                }
                if (!off)
                {
                    SetWizardStatus("LG calibration mode must be off before post-cal report measurements", true);
                    return;
                }
                await Task.Delay(1500);
            }
            // After a restart the Pre-Cal side is rebuilt from its saved runs, before the Post-Cal reads take the charts.
            if (_fullUseSavedPreCal && _fullPreSnapshots.Count == 0 && SavedPreCal() is { } saved) RestorePreCal(saved);
            var ok = await MeasureReportSeriesAsync("Post-Cal", _fullPostSnapshots);
            GreyWizardOpen = true;
            if (!ok)
            {
                SetWizardStatus(_fullStopRequested ? "Post-cal report measurements were stopped. Click Generate Post-Cal Report to start them again." : "Full Auto Cal report failed: " + (ErrorText.Length > 0 ? ErrorText : "the measurements did not complete."), true);
                _fullStopRequested = false;
                return;
            }
            BuildFullComparison();
            SetWizardStatus("Generating Full Auto Cal report");
            await WriteFullReportAsync();
        }
        finally
        {
            FullPostReportBusy = false;
            FullPostReportText = "📄 Generate Post-Cal Report";
        }
    }

    private async Task WriteFullReportAsync()
    {
        if (PickSaveFile is null || RenderReportCharts is null) return;
        // Both scorings are kept, so the report can be opened again either way.
        var made = DateTimeOffset.Now;
        string withLuminance = FullReportHtml(true, made), colourOnly = FullReportHtml(false, made);
        bool kept = false;
        try
        {
            PastReports.Save(new PastReport
            {
                Made = made, Signal = Signal, PictureMode = _wizardTv?.PictureMode ?? "", Display = _wizardTv?.Model ?? "",
                Before = _fullPreSnapshots.Count > 0,
            }, withLuminance, colourOnly);
            kept = true;
            // The before side has been reported: a later run does not offer it again.
            FullAutoCalPreCal.Delete(PreCalFolder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupLog.Failure("The report could not be kept for Previous reports", error);
        }
        var path = await PickSaveFile($"tpgc_full_autocal_report_{made:yyyyMMdd_HHmm}.html", ".html");
        if (string.IsNullOrEmpty(path))
        {
            if (kept) SetWizardStatus("The report was not saved to a file. You can open it with Previous reports.");
            return;
        }
        try
        {
            await File.WriteAllTextAsync(path, ReportIncludeLuminance ? withLuminance : colourOnly);
            FullAutoCalPreCal.Delete(PreCalFolder);
            SetWizardStatus("Full Auto Cal report saved: " + Path.GetFileName(path));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SetWizardStatus("The report could not be written: " + error.Message, true);
        }
    }

    private string FullReportHtml(bool includeLuminance, DateTimeOffset made)
    {
        var sections = new List<ReportSection>();
        if (Signal == SignalMode.DolbyVision && TvDrawsPatterns)
            sections.Add(Notice("About these measurements", "The TV drew these patterns itself. They skip the Dolby Vision tone mapping and follow gamma 2.2 of the peak, so they are scored against that curve. To check ST 2084 tracking in Absolute mode, measure with an external pattern generator such as PGenerator."));
        if (_fullPreRestoredFrom is { } restored)
            sections.Add(Notice("Pre-Cal Measurements", string.Create(CultureInfo.CurrentCulture, $"The Pre-Cal measurements were restored from the runs saved {restored.ToLocalTime():yyyy-MM-dd HH:mm}, before TPGC was restarted during this Full Auto Cal.")));
        else if (_fullPreCalSkipped)
            sections.Add(Notice("Pre-Cal Measurements", "Pre-Cal measurements were skipped for this Full Auto Cal run, so this report has no before charts."));
        else if (_fullPreSnapshots.Count == 0)
            sections.Add(Notice("Pre-Cal Measurements", "No Pre-Cal (\"before\") measurements were captured for this run. Pre-Cal charts are only recorded by the Full Auto Cal wizard's Pre-Cal step at the start of a run."));
        foreach (var s in _fullPreSnapshots.Concat(_fullPostSnapshots))
        {
            var scored = (includeLuminance ? s.WithLuminance : s.ColourOnly) ?? s;
            sections.Add(Section(scored, RenderReportCharts!(scored)));
        }
        return HtmlReport.Write("TPGC Full Auto Cal Report",
            $"TPGC · {_meters.CurrentChoice?.Label ?? "meter"} · ΔE {(includeLuminance ? "includes" : "does not include")} the luminance error", made.LocalDateTime, sections);
    }

    private static ReportSection Notice(string title, string text) => new(title, text, [], [], []);

    private static string PreCalFolder => Tpgc.App.Services.AppPaths.DataDirectory;

    /// <summary>The Pre-Cal kept in the data folder for this signal mode, when it is recent.</summary>
    private FullAutoCalPreCal? SavedPreCal() =>
        FullAutoCalPreCal.Load(PreCalFolder) is { } saved && saved.Matches(Signal, DateTimeOffset.Now) ? saved : null;

    /// <summary>Keeps the Pre-Cal run ids in the data folder, so a restart mid-run still gives a before/after report.</summary>
    private void SavePreCal(DateTimeOffset measured, IReadOnlyList<PreCalRun> runs)
    {
        if (runs.Count != ReportSeries.Length) return;
        try
        {
            new FullAutoCalPreCal { Measured = measured, Signal = Signal, PictureMode = _wizardTv?.PictureMode ?? "", Runs = runs.ToList() }.Save(PreCalFolder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The in-memory Pre-Cal still serves this run; only a restart loses it.
        }
    }

    /// <summary>
    /// Rebuilds the Pre-Cal snapshots from the saved runs, scored as Pre-Cal was (ST 2084 for HDR10 and
    /// Dolby Vision, P3-D65 for Dolby Vision). Returns false and leaves no Pre-Cal when a run is missing.
    /// </summary>
    private bool RestorePreCal(FullAutoCalPreCal saved)
    {
        if (_sessions is null || IsBusy || IsRunningSeries) return false;
        var records = saved.Runs.Select(r => (Run: r, Record: _sessions.Load(r.RunId))).ToList();
        if (records.Any(r => r.Record is null)) return false;
        var eotf = SelectedEotf;
        var gamut = SelectedGamut;
        var restored = new List<ReportSnapshot>();
        try
        {
            if (Signal is SignalMode.Hdr10 or SignalMode.DolbyVision)
                SelectedEotf = EotfChoices.FirstOrDefault(c => c.Key == ReportEotf) ?? SelectedEotf;
            if (Signal == SignalMode.DolbyVision)
                SelectedGamut = GamutChoices.FirstOrDefault(c => c.Key == "p3d65") ?? SelectedGamut;
            foreach (var (run, record) in records)
            {
                var known = _snapshots.Select(s => s.Key).ToHashSet();
                if (!OpenSession(record!) || _snapshots.FirstOrDefault(s => s.Key == _runKey) is not { } snapshot) return false;
                restored.Add(ScoredBothWays(snapshot, "pre-cal-" + run.Key, "Pre-Cal " + run.Label));
                // The run belongs to the Full Auto Cal report, not to the series list of Generate report.
                if (!known.Contains(snapshot.Key)) _snapshots.Remove(snapshot);
            }
        }
        finally
        {
            if (eotf is not null) SelectedEotf = eotf;
            if (gamut is not null) SelectedGamut = gamut;
            GenerateReportCommand.NotifyCanExecuteChanged();
        }
        _fullPreSnapshots.Clear();
        _fullPreSnapshots.AddRange(restored);
        _fullPreRestoredFrom = saved.Measured;
        _fullPreCalSkipped = false;
        _fullUseSavedPreCal = false;
        return true;
    }
}
