using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Profiling;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>One step of the fine-tune progress list.</summary>
public sealed partial class FineTuneStepRow(string key, string label) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Marker), nameof(IsActive), nameof(IsDone), nameof(IsError), nameof(IsMuted))]
    public partial FineTuneStepState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    public partial string Detail { get; set; } = "";

    public bool HasDetail => Detail.Length > 0;

    public string Marker => State switch
    {
        FineTuneStepState.Active => "●",
        FineTuneStepState.Done => "✓",
        FineTuneStepState.Error => "✕",
        FineTuneStepState.Skipped => "—",
        _ => "○",
    };

    public bool IsActive => State == FineTuneStepState.Active;
    public bool IsDone => State == FineTuneStepState.Done;
    public bool IsError => State == FineTuneStepState.Error;
    public bool IsMuted => State is FineTuneStepState.Pending or FineTuneStepState.Skipped;
}

/// <summary>A row of the session passes table of the fine-tune report.</summary>
public sealed record FineTunePassRow(string Pass, string InRange, string Rolloff, string Colour, string State, bool Kept);

/// <summary>A row of the colour patches table of the fine-tune report.</summary>
public sealed record FineTuneColourRow(string Patch, string Target, string Measured, string De);

/// <summary>A row of the measured grey error table of the fine-tune report.</summary>
public sealed record FineTuneGreyRow(string Level, string Target, string Before, string After);

public partial class DisplayProfilingPageViewModel : IFineTuneObserver
{
    // ---- Fine tune: apply the profile, measure through it, correct it, repeat ----

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FineTuneCommand), nameof(InstallProfileCommand), nameof(InstallReportCommand))]
    public partial bool IsFineTuning { get; set; }

    partial void OnIsFineTuningChanged(bool value) =>
        MeasurementActivity.Shared.Set("display-fine-tune", value, "Display Profiling", () => _fineTuneCancel?.Cancel());

    private CancellationTokenSource? _fineTuneCancel;

    private bool CanFineTune(IccProfileItem? item) =>
        !IsRunning && !IsInstalling && !IsFineTuning && item?.Entry.Tunable == true
        && _generators.Current is BuiltInPatchGenerator && _meters.Current is not null;

    /// <summary>What Fine tune does, or why it is unavailable now.</summary>
    public string FineTuneTip => _generators.Current is not BuiltInPatchGenerator
        ? "Start the built-in patch generator on the display the profile is for: Fine tune applies the profile there and measures through it."
        : _meters.Current is null
            ? "Connect the meter on the Calibration tab first."
            : "Apply this profile, read grey and colour patches through it, and write a fine-tuned copy. Each pass corrects the profile and re-checks until improvement stops; the best measured pass is kept.";

    /// <summary>Fine tune of a history row: profiles with an MHC2 and a cLUT ask which refinement to run.</summary>
    [RelayCommand(CanExecute = nameof(CanFineTune))]
    private async Task FineTuneAsync(IccProfileItem? item)
    {
        if (item is null) return;
        if (item.Entry.HasMhc2 && item.Entry.HasClut)
        {
            _fineTuneModeItem = item;
            FineTuneModeFile = item.Name;
            FineTuneModeReason = ClosedLoopReason(item);
            IsFineTuneModeOpen = true;
            return;
        }
        await RunFineTuneAsync(item);
    }

    // ---- Mode choice (MHC2 + cLUT profiles) ----

    private IccProfileItem? _fineTuneModeItem;

    [ObservableProperty]
    public partial bool IsFineTuneModeOpen { get; set; }

    [ObservableProperty]
    public partial string FineTuneModeFile { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFineTuneModeReason), nameof(CanClosedLoop), nameof(ClosedLoopTip))]
    public partial string FineTuneModeReason { get; set; } = "";

    public bool HasFineTuneModeReason => FineTuneModeReason.Length > 0;

    public bool CanClosedLoop => FineTuneModeReason.Length == 0;

    public string ClosedLoopTip => CanClosedLoop
        ? "Rebuild from the saved characterization and run the closed-loop peak and curve-feedback stages"
        : FineTuneModeReason;

    public string FineTuneModeMessage =>
        "Grey and colour loop is the standard Fine Tune pass. Closed-loop MHC2 refine rebuilds from the saved characterization, then measures peak drive and curve-feedback patches through applied profiles.";

    [RelayCommand]
    private void CancelFineTuneMode()
    {
        IsFineTuneModeOpen = false;
        _fineTuneModeItem = null;
    }

    [RelayCommand]
    private async Task ChooseGreyColourLoopAsync()
    {
        IsFineTuneModeOpen = false;
        var item = _fineTuneModeItem;
        _fineTuneModeItem = null;
        if (item is not null) await RunFineTuneAsync(item);
    }

    // ---- Progress ----

    public ObservableCollection<FineTuneStepRow> FineTuneSteps { get; } = [];

    [ObservableProperty]
    public partial bool IsFineTuneProgressOpen { get; set; }

    [ObservableProperty]
    public partial string FineTunePassLabel { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneFileText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFineTuneNotes))]
    public partial string FineTuneNotes { get; set; } = "";

    public bool HasFineTuneNotes => FineTuneNotes.Length > 0;

    /// <summary>A one-line state of the session, shown on the history card while the dialog is hidden.</summary>
    [ObservableProperty]
    public partial string FineTuneBanner { get; set; } = "";

    private int _fineTunePass;
    private int _fineTuneMaxPasses = 4;
    private bool _fineTuneColour = true;
    private string _fineTuneParent = "";
    private readonly List<string> _fineTuneNoteLines = [];

    private void OpenFineTuneProgress(string file, bool tuneColor, int maxPasses)
    {
        _fineTunePass = 0;
        _fineTuneMaxPasses = maxPasses;
        _fineTuneColour = tuneColor;
        _fineTuneParent = file;
        _fineTuneNoteLines.Clear();
        FineTuneNotes = "";
        FineTuneSteps.Clear();
        foreach (var (key, label) in Tpgc.Calibration.Profiling.FineTuneSteps.All)
        {
            var row = new FineTuneStepRow(key, label);
            if (key == Tpgc.Calibration.Profiling.FineTuneSteps.Color && !tuneColor)
            {
                row.State = FineTuneStepState.Skipped;
                row.Detail = "Skipped — this profile tunes from grey reads alone";
            }
            FineTuneSteps.Add(row);
        }
        FineTunePassLabel = "Preparing session...";
        FineTuneFileText = "Fine-tuning " + file + " — each pass applies the current profile, measures it, corrects it, and re-checks until improvement stops. The best measured pass is kept.";
        FineTuneBanner = "Fine-tuning " + file + ": preparing...";
        IsFineTuneProgressOpen = true;
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    void IFineTuneObserver.Pass(int pass) => OnUi(() =>
    {
        _fineTunePass = pass;
        FineTunePassLabel = $"Pass {pass} of up to {_fineTuneMaxPasses}";
        foreach (var step in FineTuneSteps)
        {
            if (step.Key == Tpgc.Calibration.Profiling.FineTuneSteps.Finalize) continue;
            if (step.Key == Tpgc.Calibration.Profiling.FineTuneSteps.Color && !_fineTuneColour) continue;
            step.State = FineTuneStepState.Pending;
            step.Detail = "";
        }
    });

    void IFineTuneObserver.Step(string key, FineTuneStepState state, string? detail) => OnUi(() =>
    {
        if (FineTuneSteps.FirstOrDefault(s => s.Key == key) is not { } step) return;
        step.State = state;
        if (detail is not null) step.Detail = detail;
        if (state == FineTuneStepState.Active)
        {
            var what = key switch
            {
                "apply" => "applying",
                "grey" => detail is { } d && d.StartsWith("Reading level ", StringComparison.Ordinal) ? "reading " + d["Reading level ".Length..] : "reading",
                "color" => detail is { } c && c.StartsWith("Reading patch ", StringComparison.Ordinal) ? "colour " + c["Reading patch ".Length..] : "colour",
                "tune" => "tuning",
                "evaluate" => "evaluating",
                _ => "keeping best pass",
            };
            FineTuneBanner = _fineTunePass > 0 && key != "finalize"
                ? $"Fine-tuning {_fineTuneParent}: pass {_fineTunePass}, {what}..."
                : $"Fine-tuning {_fineTuneParent}: {what}...";
        }
    });

    void IFineTuneObserver.Note(string text) => OnUi(() => AddFineTuneNote(text));

    void IFineTuneObserver.Error(string message) => OnUi(() =>
    {
        var step = FineTuneSteps.FirstOrDefault(s => s.State == FineTuneStepState.Active);
        if (step is not null)
        {
            step.State = FineTuneStepState.Error;
            step.Detail = message;
        }
        else AddFineTuneNote(message);
    });

    private void AddFineTuneNote(string text)
    {
        _fineTuneNoteLines.Add(text);
        FineTuneNotes = string.Join(Environment.NewLine, _fineTuneNoteLines);
    }

    /// <summary>Stops the session after the current step; the best measured pass is kept.</summary>
    [RelayCommand]
    private void CancelFineTune()
    {
        if (IsFineTuning && _fineTuneCancel is { IsCancellationRequested: false } cancel)
        {
            AddFineTuneNote("Cancel requested — stopping after the current step and keeping the best measured pass.");
            cancel.Cancel();
        }
        IsFineTuneProgressOpen = false;
    }

    /// <summary>Hides the progress dialog; the session carries on.</summary>
    [RelayCommand]
    private void HideFineTune() => IsFineTuneProgressOpen = false;

    [RelayCommand]
    private void ShowFineTuneProgress() => IsFineTuneProgressOpen = true;

    // ---- Session ----

    private async Task RunFineTuneAsync(IccProfileItem item)
    {
        if (Library.PathOf(item.Name) is not { } path) return;
        if (_generators.Current is not BuiltInPatchGenerator generator)
        {
            ErrorText = "Start the built-in patch generator on the display the profile is for first.";
            return;
        }
        if (_meters.Current is not { } meter)
        {
            ErrorText = "Connect the meter on the Calibration tab first.";
            return;
        }
        if (ObserverProblem() is { } observer)
        {
            ErrorText = observer;
            return;
        }
        FineTuneCapability capability;
        try
        {
            capability = IccFineTune.Inspect(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or IccProfileException)
        {
            ErrorText = "The profile could not be read: " + error.Message;
            return;
        }
        if (!capability.Tunable)
        {
            ErrorText = item.Name + " has no stage a fine-tune can edit.";
            return;
        }
        // A null target in a saved configuration means the original default white.
        var savedConfig = Library.ReadMeasurements(item.Name)?.BuildConfig;
        var targetWhite = savedConfig is null ? _settings.SelectedWhite : savedConfig.TargetWhite;
        bool hdr = capability.TuneMode != "sdr";
        ErrorText = "";
        IsFineTuning = true;
        _fineTuneCancel = new CancellationTokenSource();
        var options = new FineTuneLoopOptions { Hdr = hdr, TuneColor = capability.TuneColor };
        OpenFineTuneProgress(item.Name, capability.TuneColor, options.MaxPasses);
        // Measure through the applied profile only: no calibration LUT of TPGC's own, and the OS
        // applies the display profile (an HDR cLUT-only profile goes through the patch window's own
        // cLUT instead). Windows MHC2 is graded on a fullscreen HDR swapchain.
        var suspended = _generators.SuspendCorrections();
        bool wasFullscreen = generator.IsFullscreen;
        var correction = capability.MeasuresThroughOwnClut ? ProfileCorrection.Clut : ProfileCorrection.System;
        generator.SetCorrection(correction);
        if (capability.HasMhc2) generator.SetFullscreen(true);
        var host = new FineTuneHost(generator, targetWhite, meter, correction, hdr, SelectedPatchSize.Key, ProfilingRunOptions(hdr),
            CalibrationTargetContext.ParseTargetGamma(_settings.TargetEotf) ?? TargetGamma.Bt1886,
            _settings.TargetGamut is { Length: > 0 } gamut && gamut != "auto" ? gamut : null);
        var check = RunnerFactory() is { } runner ? IccFineTune.ArgyllProfileCheck(runner) : null;
        var loop = new IccFineTuneLoop(host, this, Library.Directory, check,
            tune: (request, ct) => Task.Run(() => IccFineTune.RunAsync(request with { TargetWhite = targetWhite }, Library.Directory, check, ct), ct));
        FineTuneLoopResult result;
        try
        {
            result = await loop.RunAsync(path, options, _fineTuneCancel.Token);
        }
        finally
        {
            generator.SetFullscreen(wasFullscreen);
            suspended.Dispose();
            _fineTuneCancel.Dispose();
            _fineTuneCancel = null;
            IsFineTuning = false;
            FineTuneBanner = "";
        }
        RefreshProfiles(result.File.Length > 0 ? result.File : null);
        if (result.Ok)
        {
            IsFineTuneProgressOpen = false;
            ShowFineTuneReport(result);
            StatusText = $"Fine-tuned {result.Parent} into {result.File}.";
            Tpgc.App.Services.Toasts.Show(StatusText);
        }
        else
        {
            // The dialog stays open with the failed step marked, so the user can see where it stopped.
            if (!result.Cancelled) IsFineTuneProgressOpen = true;
            ErrorText = result.Error ?? "Fine-tuning failed";
            if (result.Selection is { Status: "ok" } restored) StatusText = "Kept the best measured pass as " + restored.File + ".";
        }
    }

    /// <summary>Applies profiles and measures through them with the built-in patch generator.</summary>
    private sealed class FineTuneHost(BuiltInPatchGenerator generator, Tpgc.Core.Color.Chromaticity? targetWhite, IMeter meter, ProfileCorrection correction, bool hdr, string patchSize, SeriesRunOptions runOptions, TargetGamma sdrGamma, string? targetGamut) : IFineTuneHost
    {
        private const double MasterNits = 1000;
        private MeasurementSeries? _colours;

        public int ColorPatchCount => Colours().Steps.Count;

        public async Task InstallAsync(string profilePath, CancellationToken cancellationToken)
        {
            var bytes = await File.ReadAllBytesAsync(profilePath, cancellationToken);
            generator.SetCorrection(correction);
            await generator.InstallProfileAsync(Path.GetFileName(profilePath), bytes, cancellationToken);
            // Installing hands the display to system handling; ask for the cLUT again when it is measured.
            generator.SetCorrection(correction);
        }

        private (int Window, int? Apl) Window()
        {
            if (patchSize.StartsWith("apl_", StringComparison.Ordinal) && int.TryParse(patchSize[4..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var a))
                return (10, Math.Clamp(a, 1, 100));
            return (int.TryParse(patchSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) ? Math.Clamp(w, 1, 100) : 10, null);
        }

        private async Task<SeriesResult> RunAsync(MeasurementSeries series, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            var report = new Progress<SeriesProgress>(update =>
            {
                if (update.Phase == SeriesPhase.StepDone) progress?.Report(update.Index + 1);
            });
            var result = await Task.Run(() => new SeriesRunner(generator, meter).RunAsync(series, runOptions with { ClearWhenDone = false },
                report, cancellationToken), cancellationToken);
            if (result.Cancelled) throw new OperationCanceledException(cancellationToken);
            if (!result.Completed) throw new InvalidOperationException(result.Error ?? "Fine-tune reads did not complete");
            return result;
        }

        public async Task<IReadOnlyList<FineTuneReading>> ReadGreyAsync(IReadOnlyList<FineTunePatch> patches, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            var (window, apl) = Window();
            var series = new MeasurementSeries
            {
                Type = "icc-finetune",
                Title = "Fine tune grey ladder",
                Signal = hdr ? SignalMode.Hdr10 : SignalMode.Sdr,
                Steps = patches.Select(p => new SeriesStep
                {
                    Name = p.Name,
                    Kind = SeriesStepKind.Greyscale,
                    StimulusPercent = p.Percent,
                    Patch = new PatchRequest
                    {
                        R = p.Code, G = p.Code, B = p.Code, InputMax = p.InputMax, WindowPercent = window, AplPercent = apl,
                        Signal = hdr ? SignalMode.Hdr10 : SignalMode.Sdr, Range = SignalRange.Full,
                        MaxLuminance = MasterNits, MaxCll = (int)MasterNits, Name = p.Name,
                    },
                }).ToList(),
            };
            var result = await RunAsync(series, progress, cancellationToken);
            return result.Readings.Select(r => new FineTuneReading
            {
                Name = r.Step.Name,
                RCode = (int)Math.Round(r.Step.Patch.R),
                GCode = (int)Math.Round(r.Step.Patch.G),
                BCode = (int)Math.Round(r.Step.Patch.B),
                InputMax = r.Step.Patch.InputMax,
                MaxLuma = hdr ? r.Step.Patch.MaxLuminance : null,
                X = r.Measurement.X,
                Y = r.Measurement.Y,
                Z = r.Measurement.Z,
            }).ToList();
        }

        /// <summary>The 30-patch ColorChecker Classic chart (24 patches and the six gamut corners) with its targets.</summary>
        private MeasurementSeries Colours()
        {
            if (_colours is not null) return _colours;
            var (window, apl) = Window();
            _colours = SeriesBuilder.Build(new SeriesOptions
            {
                CustomWhite = targetWhite,
                Type = SeriesType.Colors,
                Colors = ColorSet.ColorCheckerClassic,
                ColorPrimaries = true,
                Signal = hdr ? SignalMode.Hdr10 : SignalMode.Sdr,
                Range = SignalRange.Full,
                BitDepth = 10,
                Gamma = hdr ? TargetGamma.St2084 : sdrGamma,
                WindowPercent = window,
                AplPercent = apl,
                MaxLuminance = MasterNits,
                MaxCll = (int)MasterNits,
                TargetGamut = targetGamut,
            });
            return _colours;
        }

        public async Task<IReadOnlyList<FineTuneColorReading>> ReadColorsAsync(IProgress<int>? progress, CancellationToken cancellationToken)
        {
            var result = await RunAsync(Colours(), progress, cancellationToken);
            var list = new List<FineTuneColorReading>();
            foreach (var r in result.Readings)
            {
                if (r.Step.TargetChromaticity is not { } target) continue;
                // HDR targets are relative to the 1000 cd/m² master, SDR targets to the profile white.
                double? yn = hdr
                    ? (r.Step.TargetLuminance is { } nits ? nits / MasterNits : r.Step.TargetRelativeLuminance)
                    : r.Step.TargetRelativeLuminance;
                list.Add(new FineTuneColorReading
                {
                    Name = r.Step.Name,
                    TargetX = target.X,
                    TargetY = target.Y,
                    TargetYn = yn,
                    MaxLuma = hdr ? MasterNits : null,
                    X = r.Measurement.X,
                    Y = r.Measurement.Y,
                    Z = r.Measurement.Z,
                });
            }
            return list;
        }
    }

    // ---- Report ----

    [ObservableProperty]
    public partial bool IsFineTuneReportOpen { get; set; }

    [ObservableProperty]
    public partial string FineTuneReportTitle { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneReportFile { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneKeptText { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneColourIntro { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneColourNote { get; set; } = "";

    [ObservableProperty]
    public partial bool HasFineTuneSelfCheck { get; set; }

    [ObservableProperty]
    public partial string FineTuneSelfCheckBefore { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneSelfCheckBeforePeak { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneSelfCheckAfter { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneSelfCheckAfterPeak { get; set; } = "";

    [ObservableProperty]
    public partial string FineTuneSelfCheckNote { get; set; } = "";

    public ObservableCollection<FineTunePassRow> FineTunePassRows { get; } = [];
    public ObservableCollection<FineTuneColourRow> FineTuneColourRows { get; } = [];
    public ObservableCollection<FineTuneGreyRow> FineTuneGreyRows { get; } = [];

    public bool HasFineTunePasses => FineTunePassRows.Count > 0;
    public bool HasFineTuneColours => FineTuneColourRows.Count > 0;
    public bool HasFineTuneGrey => FineTuneGreyRows.Count > 0;

    private static string F2(double? value) => value is { } v && double.IsFinite(v) ? v.ToString("0.00", CultureInfo.InvariantCulture) : "--";

    /// <summary>Fills the fine-tune report from a finished session and opens it.</summary>
    public void ShowFineTuneReport(FineTuneLoopResult session)
    {
        var result = session.Result ?? new FineTuneResult();
        FineTuneReportTitle = "Fine-tune " + (result.Converged ? "converged" : "complete");
        FineTuneReportFile = session.File + " from " + session.Parent;
        FineTunePassRows.Clear();
        foreach (var p in session.Passes)
        {
            FineTunePassRows.Add(new FineTunePassRow(
                p.Pass.ToString(CultureInfo.InvariantCulture),
                F2(p.De.InrangeMean) + " / " + F2(p.De.InrangeMax),
                F2(p.De.RolloffMean) + " / " + F2(p.De.RolloffMax),
                F2(p.ColorMean),
                p.Selected ? "kept" : p.Converged ? "converged" : "measured",
                p.Selected));
        }
        FineTuneKeptText = session.Selection is { } s
            ? $"Kept pass {s.BestPass ?? 0} as the best measured result (score {F2(s.BestScore)}, worst grey {F2(s.BestWorstDe)} dE ITP)."
            : !result.Converged
                ? $"Corrections applied: mean {F2(result.MeanCorrectionPct)}%, max {F2(result.MaxCorrectionPct)}% across {result.ReadsUsed ?? 0} measured levels."
                : "";
        FineTuneColourRows.Clear();
        if (result.ColorLevels.Count > 0)
        {
            int patches = result.ColorDe?.Patches is > 0 ? result.ColorDe.Patches : result.ColorLevels.Count;
            FineTuneColourIntro = $"{patches} chromatic patches, mean {F2(result.ColorDe?.Mean)} dE2000 before this pass. Largest errors:";
            foreach (var c in result.TopColorPatches(4))
                FineTuneColourRows.Add(new FineTuneColourRow(c.Name, F2(c.TargetNits), F2(c.MeasuredNits), F2(c.De2000)));
            bool mhc2 = result.Mode.StartsWith("mhc2", StringComparison.Ordinal);
            bool clut = result.ColorLevels.Any(c => c.PostMatrixDe2000 is not null) || !mhc2;
            FineTuneColourNote = (mhc2 && clut
                ? "The MHC2 matrix removes the global colour residual, then the cLUT corrects the remaining local error."
                : mhc2 ? "The MHC2 matrix removes the bounded global colour residual."
                : "The cLUT cells around each measured colour were adjusted by their interpolation share.") + " The grey corridor is corrected separately.";
        }
        else
        {
            FineTuneColourIntro = "";
            FineTuneColourNote = "";
        }
        HasFineTuneSelfCheck = result.SelfCheck is not null;
        if (result.SelfCheck is { } sc)
        {
            FineTuneSelfCheckBefore = F2(sc.BeforeAvg);
            FineTuneSelfCheckBeforePeak = F2(sc.BeforePeak);
            FineTuneSelfCheckAfter = F2(sc.AfterAvg);
            FineTuneSelfCheckAfterPeak = F2(sc.AfterPeak);
            FineTuneSelfCheckNote = sc.Note;
        }
        FineTuneGreyRows.Clear();
        foreach (var level in result.Levels)
            FineTuneGreyRows.Add(new FineTuneGreyRow(F2(level.Pct) + "%", F2(level.TargetNits), F2(level.BeforeErrPct) + "%", F2(level.PredictedErrPct) + "%"));
        OnPropertyChanged(nameof(HasFineTunePasses));
        OnPropertyChanged(nameof(HasFineTuneColours));
        OnPropertyChanged(nameof(HasFineTuneGrey));
        IsFineTuneReportOpen = true;
    }

    [RelayCommand]
    private void CloseFineTuneReport() => IsFineTuneReportOpen = false;

    /// <summary>
    /// UI-test hook (TPGC_DEMO_FINETUNE=progress, report, mode or closedloop): shows the progress
    /// dialog part way through a session, the report of a finished one, the mode choice with
    /// closed-loop available, or a closed-loop refine part way, with sample values. Nothing is
    /// measured or installed.
    /// </summary>
    public void DemoFineTune(string stage)
    {
        const string parent = "Living-Room-OLED-HDR.icc";
        if (stage == "mode")
        {
            FineTuneModeFile = parent;
            FineTuneModeReason = "";
            IsFineTuneModeOpen = true;
            return;
        }
        if (stage == "closedloop")
        {
            IsRunning = true;
            StatusText = "Applying the provisional final MHC2 profile for closed-loop verification...";
            ShowProgress("Measuring MHC2 red feedback probe", "6 / 11 · about 1 min left", percent: 55);
            return;
        }
        if (stage == "progress")
        {
            OpenFineTuneProgress(parent, tuneColor: true, maxPasses: 4);
            IFineTuneObserver o = this;
            o.Note("Pass 1: 66% pipeline canary 431.6 cd/m²");
            o.Note("Pass 1: worst grey 3.84 dE, colour mean 2.71");
            o.Pass(2);
            o.Step("apply", FineTuneStepState.Done, "Installed Living-Room-OLED-HDR-FineTuned.icc");
            o.Note("Pass 2: 66% pipeline canary 430.2 cd/m²");
            o.Step("grey", FineTuneStepState.Active, "Reading level 17/27");
            return;
        }
        static FineTuneBeforeDe De(double a, double b, double c, double d) => new() { InrangeMean = a, InrangeMax = b, RolloffMean = c, RolloffMax = d };
        static double Pq(double signal)
        {
            double p = Math.Pow(signal, 1 / 78.84375);
            return 10000 * Math.Pow(Math.Max(0, p - 0.8359375) / (18.8515625 - 18.6875 * p), 1 / 0.1593017578125);
        }
        double[] pct = [0, 5, 10, 15, 20, 25, 30, 40, 50, 55, 58, 60, 62, 64, 66, 68, 70, 72, 74, 75, 76, 78, 80, 85, 90, 95, 100];
        var levels = pct.Select((p, i) => new FineTuneLevel
        {
            Pct = p,
            TargetNits = Math.Min(Pq(p / 100), 1000),
            BeforeErrPct = Math.Round(Math.Sin(i * 0.7) * 3.2 + (i > 20 ? -4 : 0), 2),
            PredictedErrPct = Math.Round(Math.Sin(i * 0.7) * 0.9, 2),
        }).ToList();
        var colours = new[] { ("Red", 262.1, 248.4, 3.41), ("Blue Sky", 199.6, 207.0, 2.88), ("Cyan", 787.0, 760.3, 2.52), ("Purple", 66.3, 63.0, 2.11), ("Foliage", 135.8, 134.1, 1.40) }
            .Select(c => new FineTuneColorLevel { Name = c.Item1, TargetNits = c.Item2, MeasuredNits = c.Item3, De2000 = c.Item4 }).ToList();
        var passes = new List<FineTunePass>
        {
            new(1, new FineTuneResult { Pass = 1, WorstDe = 3.84, SelectionScore = 3.84, BeforeDe = De(1.92, 3.84, 2.41, 3.10), ColorDe = new FineTuneColorDe { Mean = 2.71, Max = 4.9, Patches = 24 } }),
            new(2, new FineTuneResult { Pass = 2, WorstDe = 1.62, SelectionScore = 1.62, BeforeDe = De(0.81, 1.62, 1.12, 1.48), ColorDe = new FineTuneColorDe { Mean = 1.74, Max = 3.41, Patches = 24 } }) { Selected = true },
            new(3, new FineTuneResult { Pass = 3, WorstDe = 1.66, SelectionScore = 1.66, BeforeDe = De(0.79, 1.66, 1.09, 1.51), ColorDe = new FineTuneColorDe { Mean = 1.71, Max = 3.30, Patches = 24 } }),
        };
        var kept = passes[1].Result with
        {
            File = "Living-Room-OLED-HDR-FineTuned.icc",
            Mode = "mhc2+clut",
            Levels = levels,
            ColorLevels = colours,
            SelfCheck = new FineTuneSelfCheck { BeforeAvg = 0.62, BeforePeak = 2.31, AfterAvg = 0.66, AfterPeak = 2.40, Note = "The tuned profile still fits its characterization; the corrections are local." },
        };
        ShowFineTuneReport(new FineTuneLoopResult
        {
            Ok = true,
            Parent = parent,
            Result = kept,
            Passes = passes,
            Selection = new FineTuneFinalizeResult { File = kept.File, BestPass = 2, BestScore = 1.62, BestWorstDe = 1.62 },
        });
    }
}
