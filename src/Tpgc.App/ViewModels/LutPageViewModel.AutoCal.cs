using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Calibration;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

public partial class LutPageViewModel
{
    // ---- 3D LUT AutoCal: measure and upload a LUT to an LG TV, or upload an imported one ----

    [ObservableProperty]
    public partial bool IsAutoCalOpen { get; set; }

    /// <summary>Methods of the AutoCal start modal: the profiling methods and an imported .cube.</summary>
    public ObservableCollection<LutChoice> AutoCalMethods { get; } = [];

    /// <summary>Cube series for the AutoCal lattice method.</summary>
    public ObservableCollection<LutChoice> AutoCalLattices { get; } = [];

    /// <summary>Library cubes that can be uploaded.</summary>
    public ObservableCollection<LutChoice> AutoCalCubes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoCalIsLattice), nameof(AutoCalIsImported), nameof(AutoCalExplanation), nameof(AutoCalCount), nameof(AutoCalCanTuneAfter))]
    public partial LutChoice? AutoCalMethod { get; set; }

    /// <summary>Fast, Standard and Thorough choose the method; Advanced lists them all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoCalIsAdvanced), nameof(AutoCalIsLattice), nameof(AutoCalCanTuneAfter))]
    public partial KeyChoice? AutoCalLevel { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<KeyChoice> AutoCalLevels { get; set; } = [];

    public bool AutoCalIsAdvanced => AutoCalLevel?.Key == CalibrationLevels.Advanced;

    partial void OnAutoCalLevelChanged(KeyChoice? value)
    {
        if (value is null) return;
        var key = CalibrationLevels.For(Signal, value.Key)?.Lut ?? _prefs.LastAutoCalMethod ?? "finetune";
        AutoCalMethod = AutoCalMethods.FirstOrDefault(m => m.Key == key) ?? AutoCalMethods.FirstOrDefault();
    }

    public bool AutoCalCanTuneAfter => AutoCalIsAdvanced && CalibrationLevels.CanTuneAfter(AutoCalMethod?.Key);
    private CalibrationLevels.LutPlan AutoCalPlan => CalibrationLevels.Plan(AutoCalMethod?.Key, AutoFineTune);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoCalCount), nameof(AutoCalExplanation))]
    public partial LutChoice? AutoCalLattice { get; set; }

    [ObservableProperty]
    public partial LutChoice? AutoCalCube { get; set; }

    [ObservableProperty]
    public partial bool AutoCalSize17 { get; set; } = true;

    [ObservableProperty]
    public partial bool AutoCalSize33 { get; set; }

    public bool AutoCalIsLattice => AutoCalMethod?.Key == "lattice";

    public bool AutoCalIsImported => AutoCalMethod?.Key == "imported";

    private ProfilingSeries? AutoCalSeries() => AutoCalMethod is { Key: not "imported" } m ? SeriesForKey(AutoCalPlan.Method, AutoCalLattice?.Key) : null;

    public string AutoCalExplanation => AutoCalIsImported
        ? "Uploads the chosen .cube to the TV's 3D LUT for the current picture mode. Nothing is measured. The cube is resampled to the TV's grid when its size differs."
        : (AutoCalSeries() is { } s
            ? "Resets the TV's 3D LUT to unity, measures the series, solves a LUT and uploads it to the current picture mode. The LUT is also saved to the library.\n\n" + (s.Method == "matrix" ? CalibrationLevels.DescribeLut(Signal, AutoCalMethod?.Key) : s.Explanation)
            : "");

    public string AutoCalCount
    {
        get
        {
            int grid = _lg?.Session?.Capabilities.LutGrid ?? 0;
            string output = grid is 17 or 33 ? $" · Output: full {grid}³ LUT upload" : "";
            if (AutoCalIsImported) return "Profile measurements: none" + output;
            string tune = AutoCalPlan.Tune ? $" · Fine tune: {LutFineTune.ColourCount(HdrMatrixOnly, AutoCalPlan.IsThorough)} colours" : "";
            return AutoCalSeries() is { } s ? $"Profile measurements: {s.PatchCount.ToString("N0", CultureInfo.InvariantCulture)} patches" + tune + output : "";
        }
    }

    /// <summary>The TV status line of the AutoCal modal.</summary>
    public string AutoCalTvText => _lg is null ? "LG TV control is not available."
        : !_lg.IsConnected ? "Connect the LG TV first (LG menu)."
        : _lg.Session!.Capabilities.LutGrid is 17 or 33 ? $"TV 3D LUT grid: {_lg.Session.Capabilities.LutGrid}³" + (_lg.CalibrationModeActive ? ", calibration mode is on" : "")
        : "This TV model has no reviewed 3D LUT profile, so nothing can be uploaded.";

    public Func<Task<bool>>? ConfirmFirstAutoCalAsync { get; set; }

    /// <summary>
    /// With the TV's own pattern generator, reminds the user to play the picture mode clip for the
    /// signal and choose the picture mode; false cancels. Set by the main window.
    /// </summary>
    public Func<SignalMode, double?, Task<bool>>? ConfirmTvPictureModeAsync { get; set; }

    /// <summary>Fine tune after one of the larger profiles; the matrix choices say so themselves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoCalCount))]
    public partial bool AutoFineTune { get; set; }

    public Func<string, string>? ConfirmedManualMode { get; set; }

    /// <summary>3D LUT AutoCal writes to an LG TV, so its card shows only while one is connected.</summary>
    [ObservableProperty]
    public partial bool AutoCalAvailable { get; set; }

    private bool IsOledDisplay => _settings.MeterDisplayType?.Contains("oled", StringComparison.OrdinalIgnoreCase) == true;

    public async Task<string> TuneHistoryAsync(LgCalibrationRecord record, Action<string> status)
    {
        if (record.Signal != SignalKey || Signal is not (SignalMode.Hdr10 or SignalMode.Sdr))
            return "Select the saved signal on the Calibration tab first.";
        if (_lg?.Session is null || record.Lut3d is null) return "Connect the LG TV first.";
        return (await TuneAsync(record.Lut3d, status, CancellationToken.None, record)).Message;
    }

    public async Task<LutWorkflowResult> TuneAsync(ushort[] payload, Action<string>? report, CancellationToken ct,
        LgCalibrationRecord? saved = null, bool thorough = false)
    {
        if (IsBusy || (saved != null && MeasurementActivity.Shared.IsMeasuring) || _lg?.Session is not { } session || _meters.Current is not { } meter || _generators.Current is null)
            return LutWorkflowResult.Fail("Connect the LG TV, generator and meter and finish any other measurement first.");
        if (_lg.CalibrationModeActive) return LutWorkflowResult.Fail("Leave calibration mode before fine tuning.");
        var signal = SignalKey;
        string mode = "";
        string manualMode = ConfirmedManualMode?.Invoke(signal) ?? "";
        var options = SignalOptions();
        var commands = LutCommands();
        var white = saved?.TargetWhite ?? _settings.SelectedWhite ?? new Tpgc.Core.Color.Chromaticity(.3127,.3290);
        var gamut = LutSolveRequest.SanitizeTargetGamut(saved?.Gamut ?? _settings.TargetGamut, signal);
        var gamma = LutSolveRequest.SanitizeTargetGamma(saved?.Gamma ?? _settings.TargetEotf, signal);
        void Status(string text)
        {
            StatusText = text;
            report?.Invoke(text);
        }
        void CheckMode()
        {
            if (_lg.Session != session || manualMode != (ConfirmedManualMode?.Invoke(signal) ?? "") || signal != SignalKey)
                throw new InvalidOperationException("The TV, signal or picture mode changed. Check the LUT in Calibration History.");
        }
        async Task Upload(ushort[] data)
        {
            CheckMode();
            if (LiveCube.IsVisible) LiveCube.Move(data, StatusText);
            var result = await _lg.RunAsync("Loading the 3D LUT", async _ =>
            {
                var calibration = await TvCalibrationAsync();
                if (calibration.ActivePictureMode != mode)
                    throw new InvalidOperationException("The picture mode changed. Check the saved LUT before continuing.");
                RunLog.Lut("Loading fine tuned 3D LUT", data);
                return await calibration.Upload3dLutAsync(data,commands.Upload,commands.Get);
            });
            StartupLog.Write($"3D LUT fine tune mode={mode} nodes={data.Length/3} accepted={result.WriteAccepted} verification={result.VerifyContract} attempts={result.Passes}");
            if (!result.Ok || !result.Verified)
                throw new InvalidOperationException("The TV did not confirm the LUT. Reupload the saved LUT before continuing. " + result.Message);
        }
        LutFineTune engine = null!;
        async Task<double[][]> Read(IReadOnlyList<LutFineTune.Patch> patches, CancellationToken token)
        {
            CheckMode();
            var series = SeriesBuilder.BuildPoints(options, patches.Select(p=>(p.Signal[0],p.Signal[1],p.Signal[2])), "3D LUT fine tune");
            var runner = new SeriesRunner(_generators.Selected,meter);
            var run = ForAutoCal(MeasurementRunOptions.From(_settings,signal=="hdr10",_meters.CurrentSettings?.CorrectionFile));
            LiveCube.Caption = engine.Stage;
            LiveCube.Expect(patches.Select(p => new LutBuildPoint(p.Name, engine.Position(p)[0], engine.Position(p)[1], engine.Position(p)[2], false, false, null)));
            var progress = new Progress<SeriesProgress>(p=>
            {
                if (p.Index >= patches.Count || !IsMeasuring) return;
                var patch = patches[p.Index];
                if (p.Phase is SeriesPhase.ShowingPatch) LiveCube.Reading(patch.Name);
                if (p.Reading?.Measurement is { } m) LiveCube.Done(patch.Name, engine.LiveError(patch, [m.X, m.Y, m.Z]));
                MeasurePercent = 100.0*p.Index/patches.Count;
                MeasureCounter = $"{engine.Stage}, {p.Index+1} of {patches.Count} · {patches[p.Index].Name}";
                Status(MeasureCounter);
            });
            var result = await Task.Run(()=>runner.RunAsync(series,run,progress,token),token);
            token.ThrowIfCancellationRequested();
            if (!result.Completed || result.Readings.Count != patches.Count)
                throw new InvalidOperationException(result.Error ?? "Incomplete fine tune measurements.");
            return result.Readings.Select(r=>new[]{r.Measurement.X,r.Measurement.Y,r.Measurement.Z}).ToArray();
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _run = stop;
        IsBusy = IsMeasuring = true;
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, stop.Cancel);
        bool held = false;
        try
        {
            if (await HoldStandardObserverAsync() is { } error) return LutWorkflowResult.Fail(error);
            held = true;
            stop.Token.ThrowIfCancellationRequested();
            mode = await _lg.RunAsync("Checking the picture mode", async _ => (await TvCalibrationAsync()).ActivePictureMode);
            if (saved != null)
            {
                if (saved.PictureMode.Length == 0 || !string.Equals(_lg.CanonicalPictureMode(mode, signal),
                    _lg.CanonicalPictureMode(saved.PictureMode, signal), StringComparison.OrdinalIgnoreCase))
                    return LutWorkflowResult.Fail("Select and confirm the saved picture mode first.");
                await Upload(payload);
            }
            LiveCube.Begin("Measuring colours through the LUT", payload);
            await Task.Delay(1100,stop.Token);
            engine = new LutFineTune(signal=="hdr10",gamut,gamma,white,session.Generation.LegacyNeutralGuard, inferWhite: saved is { TargetWhite: null }, thorough: thorough)
            {
                Discarded = errors => LiveCube.Restore(errors),
            };
            var best = await engine.RunAsync(payload,session.Capabilities.LutGrid,Read,Upload,Status,stop.Token,StartupLog.Write);
            string summary = $"Fine tune kept {(best.Round==0 ? "the original LUT" : "pass "+best.Round)}. Mean ΔE00 {best.Before.Mean:F2} → {best.After.Mean:F2}, highest {best.Before.Max:F2} → {best.After.Max:F2}.";
            // The readings leave an OLED warm, which is easy to mistake for a greyscale error.
            if (signal == "hdr10" && IsOledDisplay) summary += " Give the panel about 3 minutes to settle before you measure dark greys.";
            if (best.Round>0)
            {
                Lut3dUploaded?.Invoke(best.Payload,signal,summary,mode,engine.TargetWhite,gamut,gamma);
                if (LgCalibrationArchive.CubeText(best.Payload, "Fine tuned LG LUT") is { } text)
                {
                    var name = Library.ImportCube($"LG_{signal}_fine_tuned.cube",text);
                    RefreshLibrary();
                    if (saved == null)
                    {
                        SolvedName = name;
                        ViewSolved(name);
                    }
                }
            }
            StartupLog.Write($"3D LUT fine tune signal={signal} mode={mode} {summary}");
            Status(summary);
            return new(true,summary) { Payload=best.Payload, Verified=true };
        }
        catch (OperationCanceledException) { return LutWorkflowResult.Cancelled() with { Message = "Fine tune stopped. The best LUT measured so far is on the TV." }; }
        catch (Exception e) { return LutWorkflowResult.Fail("Fine tune failed. "+e.Message); }
        finally
        {
            try { if (held) await _meters.StandardObserver.ReleaseAsync(); }
            finally
            {
                LiveCube.End();
                _run = null;
                IsMeasuring = IsBusy = false;
            }
            // A fine tune from Calibration History is a run of its own; any other is part of one that does this at its end.
            if (saved != null) await _lg.RestoreGamutAsync(signal);
        }
    }

    /// <summary>
    /// The timing of every Auto Cal reading. The insertion comes before the first patch too: without it
    /// a C2 showed the white that follows a LUT upload 11% too dark.
    /// </summary>
    private SeriesRunOptions ForAutoCal(SeriesRunOptions options)
    {
        var minimumSettle = TimeSpan.FromMilliseconds(Signal == SignalMode.Hdr10 ? 1000 : 1800);
        return options with
        {
            InsertionBeforeFirstRead = true,
            SettleDelay = options.SettleDelay < minimumSettle ? minimumSettle : options.SettleDelay,
        };
    }

    private bool CanOpenAutoCal() => !IsBusy && _lg is not null;

    /// <summary>Opens the 3D LUT AutoCal start modal.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenAutoCal))]
    private async Task OpenAutoCalAsync()
    {
        if (ConfirmFirstAutoCalAsync is { } confirm && !await confirm()) return;
        if (ConfirmTvPictureModeAsync is { } mode && !await mode(Signal, null)) return;
        ErrorText = "";
        AutoCalMethods.Clear();
        foreach (var m in CalibrationPageViewModel.LutChoices(HdrMatrixOnly)) AutoCalMethods.Add(m);
        AutoCalMethods.Add(new LutChoice("Imported .cube (upload only, no measuring)", "imported"));
        var keepLattice = AutoCalLattice?.Key;
        FillLatticeChoices(AutoCalLattices);
        AutoCalLattice = AutoCalLattices.FirstOrDefault(c => c.Key == keepLattice) ?? AutoCalLattices.FirstOrDefault(c => c.Key == "cube5");
        AutoCalCubes.Clear();
        foreach (var e in Library.List(includeMadVr: false)) AutoCalCubes.Add(new LutChoice(e.Name, e.Name));
        AutoCalCube = AutoCalCubes.FirstOrDefault();
        AutoCalLevels = [.. CalibrationLevels.For(Signal).Select(l => new KeyChoice(l.Label, l.Key))];
        AutoCalLevel = null;
        AutoCalLevel = AutoCalLevels.First(l => l.Key == CalibrationLevels.Normalize(_settings.AutoCalLevel, Signal));
        AutoCalSize17 = _prefs.AutoCalCubeSize != 33;
        AutoCalSize33 = _prefs.AutoCalCubeSize == 33;
        OnPropertyChanged(nameof(AutoCalTvText));
        IsAutoCalOpen = true;
    }

    [RelayCommand]
    private void CancelAutoCal() => IsAutoCalOpen = false;

    /// <summary>Starts the AutoCal: an imported upload, or reset, measure, solve and upload.</summary>
    [RelayCommand]
    private async Task StartAutoCalAsync()
    {
        if (_lg is null || _lg.Session is not { } session)
        {
            ErrorText = "Connect the LG TV first.";
            return;
        }
        int grid = session.Capabilities.LutGrid;
        if (grid is not (17 or 33))
        {
            ErrorText = "This TV model has no reviewed 3D LUT profile, so nothing can be uploaded.";
            return;
        }
        if (UnsupportedSignal() is { } unsupported)
        {
            ErrorText = unsupported;
            return;
        }
        if (AutoCalIsAdvanced) _prefs.LastAutoCalMethod = AutoCalMethod?.Key;
        if (AutoCalLevel is { } level) _settings.AutoCalLevel = level.Key;
        _prefs.AutoCalCubeSize = AutoCalSize33 ? 33 : 17;
        SavePrefs();
        IsAutoCalOpen = false;
        ErrorText = "";

        if (AutoCalIsImported)
        {
            if (AutoCalCube is not { } choice)
            {
                ErrorText = "Import a .cube first.";
                return;
            }
            ushort[] payload;
            try
            {
                payload = CubeFile.ToLgPayload(ReadLibraryCube(choice.Key), grid);
            }
            catch (Exception error)
            {
                ErrorText = "Cannot use " + choice.Key + ": " + error.Message;
                return;
            }
            await UploadToTvAsync(payload, "Uploading " + choice.Key);
            await _lg.RestoreGamutAsync(SignalKey);
            return;
        }

        if (AutoCalSeries() is not { } profile) return;
        if (_meters.Current is null || _generators.Current is null)
        {
            ErrorText = _meters.Current is null ? "Connect the meter on the Calibration tab first." : "Start a pattern generator first.";
            return;
        }
        try
        {
            await MeasureAndUploadAsync(profile, grid);
        }
        finally
        {
            LiveCube.End();
            await _lg.RestoreGamutAsync(SignalKey);
        }
    }

    private async Task MeasureAndUploadAsync(ProfilingSeries profile, int grid)
    {
        // The display must be measured without a LUT of its own in the way.
        if (!await ResetTvLutAsync()) return;
        if (await HoldStandardObserverAsync() is { } observerProblem)
        {
            ErrorText = observerProblem;
            return;
        }
        List<LutReading>? readings;
        try
        {
            readings = await MeasureAsync(profile, driftAnchors: true, autoCal: true);
        }
        finally
        {
            await _meters.StandardObserver.ReleaseAsync();
        }
        if (readings is null) return;
        if (LutReadingCheck.Problem(readings) is { } unusable)
        {
            StartupLog.Write("3D LUT profile rejected: " + unusable);
            ErrorText = unusable;
            return;
        }
        var request = RequestFor(readings, profile, _prefs.AutoCalCubeSize, includeGreyscale: false, solveOnly: false);
        var result = await RunSolveAsync(request, readings.Count);
        if (result is null) return;
        ushort[] lut;
        try
        {
            lut = await Task.Run(() => LutSolver.GenerateLgPayload(result, grid));
            LiveCube.Move(lut, "Loading the 3D LUT on the TV");
            var export = Library.Export(result, _lg!.CalibrationPictureMode is { Length: > 0 } mode ? mode : null, null, lut);
            RefreshLibrary();
            ViewSolved(export.CubeName);
            SolvedName = export.CubeName;
            StatusText = "3D LUT solved: " + result.Report.Describe() + DriftNote();
        }
        catch (Exception error)
        {
            ErrorText = "The LUT could not be prepared for the TV: " + error.Message;
            return;
        }
        await UploadToTvAsync(lut, "Uploading the solved 3D LUT");
    }

    /// <summary>
    /// The 3D LUT stage of Full Auto Cal: resets the TV LUT to unity, measures the profiling
    /// series, solves a colour-only LUT, saves it to the library and uploads it, without the
    /// start modal. HDR10 always uses the matrix method.
    /// </summary>
    public async Task<LutWorkflowResult> RunWorkflowAutoCalAsync(string methodKey, string? latticeKey, Action<string>? status,
        Action<MeasurementSeries, SeriesProgress?>? live, CancellationToken ct)
    {
        try
        {
            return await RunWorkflowCoreAsync(methodKey, latticeKey, status, live, ct);
        }
        finally
        {
            LiveCube.End();
        }
    }

    private async Task<LutWorkflowResult> RunWorkflowCoreAsync(string methodKey, string? latticeKey, Action<string>? status,
        Action<MeasurementSeries, SeriesProgress?>? live, CancellationToken ct)
    {
        if (_lg is null || _lg.Session is not { } session) return LutWorkflowResult.Fail("Connect the LG TV first.");
        int grid = session.Capabilities.LutGrid;
        if (grid is not (17 or 33)) return LutWorkflowResult.Fail("This TV model has no reviewed 3D LUT profile, so nothing can be uploaded.");
        if (UnsupportedSignal() is { } unsupported) return LutWorkflowResult.Fail(unsupported);
        if (HdrMatrixOnly) methodKey = "matrix";
        if (SeriesForKey(methodKey, latticeKey) is not { } profile) return LutWorkflowResult.Fail("Unknown 3D LUT profiling method " + methodKey + ".");
        ErrorText = "";
        RunLog.Settings("3D LUT Auto Cal", _settings, _generators);
        // Inside Full Auto Cal's held session the greyscale stage already loaded and verified the unity 3D LUT,
        // so the reference leaves it alone; a standalone run resets it first.
        if (_lg?.CalibrationModeActive != true)
        {
            status?.Invoke("Resetting the TV's 3D LUT to unity...");
            if (!await ResetTvLutAsync(WorkflowStepOptions())) return LutWorkflowResult.Fail(ErrorText);
        }
        if (ct.IsCancellationRequested) return LutWorkflowResult.Cancelled();
        status?.Invoke($"Measuring {profile.Name} ({profile.PatchCount.ToString("N0", CultureInfo.InvariantCulture)} patches)...");
        // As the reference, the profile is read in the CIE 1931 2° observer; inside Full Auto Cal the run already holds it.
        if (await HoldStandardObserverAsync() is { } observerProblem) return LutWorkflowResult.Fail(observerProblem);
        List<LutReading>? readings;
        try
        {
            readings = await MeasureAsync(profile, driftAnchors: true, live: live, cancellationToken: ct, autoCal: true);
        }
        finally
        {
            await _meters.StandardObserver.ReleaseAsync();
        }
        if (ct.IsCancellationRequested) return LutWorkflowResult.Cancelled();
        if (readings is null) return LutWorkflowResult.Fail(ErrorText.Length > 0 ? ErrorText : "The 3D LUT measurement did not complete.");
        if (LutReadingCheck.Problem(readings) is { } unusable)
        {
            StartupLog.Write("3D LUT profile rejected: " + unusable);
            return LutWorkflowResult.Fail(unusable);
        }
        status?.Invoke("Solving the 3D LUT...");
        var request = RequestFor(readings, profile, _prefs.AutoCalCubeSize is 33 ? 33 : 17, includeGreyscale: false, solveOnly: false);
        var result = await RunSolveAsync(request, readings.Count);
        if (result is null) return LutWorkflowResult.Fail(ErrorText.Length > 0 ? ErrorText : "The 3D LUT solve failed.");
        ushort[] lut;
        string summary;
        try
        {
            lut = await Task.Run(() => LutSolver.GenerateLgPayload(result, grid), CancellationToken.None);
            LiveCube.Move(lut, "Loading the 3D LUT on the TV");
            var export = Library.Export(result, _lg.CalibrationPictureMode is { Length: > 0 } mode ? mode : null, null, lut);
            RefreshLibrary();
            ViewSolved(export.CubeName);
            summary = result.Report.Describe() + DriftNote();
            StatusText = "3D LUT solved: " + summary;
        }
        catch (Exception error)
        {
            return LutWorkflowResult.Fail("The LUT could not be prepared for the TV: " + error.Message);
        }
        if (ct.IsCancellationRequested) return LutWorkflowResult.Cancelled();
        status?.Invoke("Uploading the 3D LUT to the TV...");
        var upload = await UploadWorkflowPayloadAsync(lut);
        return upload with { Summary = summary, Payload = lut, MethodKey = methodKey };
    }

    /// <summary>Opens a hold on the CIE 1931 2° observer for the 3D LUT reads; the problem to show, or null.</summary>
    private async Task<string?> HoldStandardObserverAsync()
    {
        try
        {
            await _meters.StandardObserver.AcquireAsync();
            return null;
        }
        catch (Tpgc.Core.Meters.MeterException error)
        {
            return "The meter could not be switched to the CIE 1931 2° observer: " + error.Message;
        }
    }

    private string DriftNote() => _lastDrift is { Enabled: true } d ? ". " + d.Describe() : "";

    /// <summary>The lattice series the Full Auto Cal dialog offers.</summary>
    public IReadOnlyList<LutChoice> WorkflowLatticeChoices()
    {
        var list = new ObservableCollection<LutChoice>();
        FillLatticeChoices(list);
        return list;
    }

    /// <summary>Uploads a solved payload again (the Retry upload of a 3D LUT that was not committed).</summary>
    public async Task<LutWorkflowResult> UploadWorkflowPayloadAsync(ushort[] payload)
    {
        IsBusy = true;
        try
        {
            var result = await _lg!.RunAsync("Uploading the solved 3D LUT", async _ =>
            {
                var calibration = await TvCalibrationAsync();
                var (upload, get) = LutCommands();
                // Inside Full Auto Cal the held session carries on to the tone map.
                RunLog.Lut("Loading Full Auto Cal 3D LUT", payload);
                return await calibration.Upload3dLutAsync(payload, upload, get, WorkflowStepOptions());
            });
            StartupLog.Write($"Full Auto Cal 3D LUT signal={SignalKey} nodes={payload.Length/3} accepted={result.WriteAccepted} verification={result.VerifyContract} attempts={result.Passes}");
            if (result.Ok)
            {
                StatusText = result.ReadbackUnavailable ? "3D LUT accepted. Readback unavailable." : "3D LUT uploaded to the TV" + (result.Verified ? " and verified." : ".");
                return new LutWorkflowResult(true, StatusText) { Verified = result.Verified, Payload = payload };
            }
            ErrorText = "The 3D LUT upload failed: " + result.Message;
            return new LutWorkflowResult(false, result.Message.Length > 0 ? result.Message : "The TV did not verify the upload.") { UploadFailed = true, Payload = payload };
        }
        catch (Exception error)
        {
            ErrorText = "The 3D LUT upload failed: " + error.Message;
            return new LutWorkflowResult(false, error.Message) { UploadFailed = true, Payload = payload };
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Told about every 3D LUT this page uploads (payload, signal, label), for the calibration history.</summary>
    /// <remarks>The last argument is the picture mode the upload resolved to, so a restore lands in the same mode.</remarks>
    public Action<ushort[], string, string, string, Tpgc.Core.Color.Chromaticity, string?, string?>? Lut3dUploaded { get; set; }

    // A standalone run opens and ends its own calibration session, with the de-gamma/re-gamma
    // stages turned off, whatever an earlier run left behind; only Full Auto Cal reuses its session.
    private LgCalibrationStepOptions? WorkflowStepOptions() => _lg?.CalibrationModeActive == true
        ? new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true }
        : null;

    /// <summary>The TV's 3D LUT slot for the signal: BT.2020 for HDR10 (with its identity matrix), else the SDR slot.</summary>
    private (string? Upload, string? Get) LutCommands() => SignalKey == "hdr10"
        ? (LgCalibrationCommands.Bt2020Lut3d, LgCalibrationCommands.GetLut3d)
        : (null, null);

    /// <summary>Why 3D LUT AutoCal cannot run for the current signal, or null: only SDR and HDR10 have a LUT slot.</summary>
    private string? UnsupportedSignal() => Signal is SignalMode.Sdr or SignalMode.Hdr10
        ? null
        : "3D LUT AutoCal supports SDR and HDR10 only. Choose one of those signals on the Calibration tab.";

    private async Task<LgCalibrationSession> TvCalibrationAsync()
    {
        var session = _lg!.Session ?? throw new InvalidOperationException("The TV is not connected.");
        var mode = _lg.CalibrationPictureMode;
        if (mode.Length == 0) mode = ConfirmedManualMode?.Invoke(SignalKey) ?? "";
        return await LgCalibrationSession.ForPictureModeAsync(session, mode.Length > 0 ? mode : null, SignalKey);
    }

    private async Task<bool> ResetTvLutAsync(LgCalibrationStepOptions? options = null)
    {
        IsBusy = true;
        StatusText = "Resetting the TV's 3D LUT to unity...";
        try
        {
            var result = await _lg!.RunAsync("Resetting the 3D LUT", async _ =>
            {
                var calibration = await TvCalibrationAsync();
                var (upload, get) = LutCommands();
                return await calibration.Reset3dLutAsync(upload, get, options);
            });
            if (!result.Ok)
            {
                ErrorText = "The TV's 3D LUT could not be reset: " + result.Message;
                return false;
            }
            return true;
        }
        catch (Exception error)
        {
            ErrorText = "The TV's 3D LUT could not be reset: " + error.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task UploadToTvAsync(ushort[] payload, string label)
    {
        IsBusy = true;
        StatusText = label + "...";
        try
        {
            var pictureMode = "";
            var result = await _lg!.RunAsync(label, async _ =>
            {
                var calibration = await TvCalibrationAsync();
                pictureMode = calibration.ActivePictureMode;
                var (upload, get) = LutCommands();
                RunLog.Lut("Loading 3D LUT", payload);
                return await calibration.Upload3dLutAsync(payload, upload, get);
            });
            if (result.Ok)
            {
                StatusText = result.ReadbackUnavailable ? "3D LUT accepted. Readback unavailable." : "3D LUT uploaded to the TV" + (result.Verified ? " and verified." : ".");
                StartupLog.Write($"3D LUT mode={pictureMode} nodes={payload.Length/3} accepted={result.WriteAccepted} verification={result.VerifyContract} attempts={result.Passes}");
                Lut3dUploaded?.Invoke(payload, SignalKey, label, pictureMode, _settings.SelectedWhite ?? new(.3127,.3290), _settings.TargetGamut, _settings.TargetEotf);
                if (AutoCalPlan is { Tune: true } plan && result.Verified)
                {
                    IsBusy = false;
                    var tune = await TuneAsync(payload, null, CancellationToken.None, thorough: plan.IsThorough);
                    if (!tune.Ok) ErrorText = tune.Message;
                }
                if (!AutoCalIsImported && ErrorText.Length == 0)
                {
                    SolvedTitle = "3D LUT Auto Cal complete";
                    SolvedSummary = StatusText;
                    IsSolvedOpen = true;
                }
            }
            else
                ErrorText = "The 3D LUT upload failed: " + result.Message;
        }
        catch (Exception error)
        {
            ErrorText = "The 3D LUT upload failed: " + error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>The outcome of the 3D LUT stage of Full Auto Cal.</summary>
public sealed record LutWorkflowResult(bool Ok, string Message)
{
    public bool Verified { get; init; }
    public bool UploadFailed { get; init; }
    public bool WasCancelled { get; init; }
    public string Summary { get; init; } = "";
    public string MethodKey { get; init; } = "";
    public ushort[]? Payload { get; init; }

    public static LutWorkflowResult Fail(string message) => new(false, message);
    public static LutWorkflowResult Cancelled() => new(false, "3D LUT AutoCal stopped.") { WasCancelled = true };
}
