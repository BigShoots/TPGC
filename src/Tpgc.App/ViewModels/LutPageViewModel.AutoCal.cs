using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Calibration;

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
    [NotifyPropertyChangedFor(nameof(AutoCalIsLattice), nameof(AutoCalIsImported), nameof(AutoCalExplanation), nameof(AutoCalCount))]
    public partial LutChoice? AutoCalMethod { get; set; }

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

    private ProfilingSeries? AutoCalSeries() => AutoCalMethod is { Key: not "imported" } m ? SeriesForKey(m.Key, AutoCalLattice?.Key) : null;

    public string AutoCalExplanation => AutoCalIsImported
        ? "Uploads the chosen .cube to the TV's 3D LUT for the current picture mode. Nothing is measured. The cube is resampled to the TV's grid when its size differs."
        : (AutoCalSeries() is { } s
            ? "Resets the TV's 3D LUT to unity, measures the series, solves a LUT and uploads it to the current picture mode. The LUT is also saved to the library.\n\n" + (s.Method == "matrix" ? "Matrix (5-point): white, red, green, blue and black." : s.Explanation)
            : "");

    public string AutoCalCount
    {
        get
        {
            int grid = _lg?.Session?.Capabilities.LutGrid ?? 0;
            string output = grid is 17 or 33 ? $" · Output: full {grid}³ LUT upload" : "";
            if (AutoCalIsImported) return "Profile measurements: none" + output;
            return AutoCalSeries() is { } s ? $"Profile measurements: {s.PatchCount.ToString("N0", CultureInfo.InvariantCulture)} patches" + output : "";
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

    private bool CanOpenAutoCal() => !IsBusy && _lg is not null;

    /// <summary>Opens the 3D LUT AutoCal start modal.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenAutoCal))]
    private async Task OpenAutoCalAsync()
    {
        if (ConfirmFirstAutoCalAsync is { } confirm && !await confirm()) return;
        if (ConfirmTvPictureModeAsync is { } mode && !await mode(Signal, null)) return;
        ErrorText = "";
        AutoCalMethods.Clear();
        foreach (var m in AllMethods.Where(m => !HdrMatrixOnly || m.Key == "matrix")) AutoCalMethods.Add(m);
        AutoCalMethods.Add(new LutChoice("Imported .cube (upload only, no measuring)", "imported"));
        var keepLattice = AutoCalLattice?.Key;
        FillLatticeChoices(AutoCalLattices);
        AutoCalLattice = AutoCalLattices.FirstOrDefault(c => c.Key == keepLattice) ?? AutoCalLattices.FirstOrDefault(c => c.Key == "cube5");
        AutoCalCubes.Clear();
        foreach (var e in Library.List(includeMadVr: false)) AutoCalCubes.Add(new LutChoice(e.Name, e.Name));
        AutoCalCube = AutoCalCubes.FirstOrDefault();
        var last = HdrMatrixOnly ? "matrix" : _prefs.LastAutoCalMethod ?? "hybrid3";
        AutoCalMethod = AutoCalMethods.FirstOrDefault(m => m.Key == last) ?? AutoCalMethods[0];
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
        _prefs.LastAutoCalMethod = AutoCalMethod?.Key;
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
            return;
        }

        if (AutoCalSeries() is not { } profile) return;
        if (_meters.Current is null || _generators.Current is null)
        {
            ErrorText = _meters.Current is null ? "Connect the meter on the Calibration tab first." : "Start a pattern generator first.";
            return;
        }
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
        var request = RequestFor(readings, profile, _prefs.AutoCalCubeSize, includeGreyscale: false, solveOnly: false);
        var result = await RunSolveAsync(request, readings.Count);
        if (result is null) return;
        ushort[] lut;
        try
        {
            lut = await Task.Run(() => LutSolver.GenerateLgPayload(result, grid));
            var export = Library.Export(result, _lg.CalibrationPictureMode is { Length: > 0 } mode ? mode : null, null, lut);
            RefreshLibrary();
            ViewSolved(export.CubeName);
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
        if (_lg is null || _lg.Session is not { } session) return LutWorkflowResult.Fail("Connect the LG TV first.");
        int grid = session.Capabilities.LutGrid;
        if (grid is not (17 or 33)) return LutWorkflowResult.Fail("This TV model has no reviewed 3D LUT profile, so nothing can be uploaded.");
        if (UnsupportedSignal() is { } unsupported) return LutWorkflowResult.Fail(unsupported);
        if (HdrMatrixOnly) methodKey = "matrix";
        if (SeriesForKey(methodKey, latticeKey) is not { } profile) return LutWorkflowResult.Fail("Unknown 3D LUT profiling method " + methodKey + ".");
        ErrorText = "";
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
        status?.Invoke("Solving the 3D LUT...");
        var request = RequestFor(readings, profile, _prefs.AutoCalCubeSize is 33 ? 33 : 17, includeGreyscale: false, solveOnly: false);
        var result = await RunSolveAsync(request, readings.Count);
        if (result is null) return LutWorkflowResult.Fail(ErrorText.Length > 0 ? ErrorText : "The 3D LUT solve failed.");
        ushort[] lut;
        string summary;
        try
        {
            lut = await Task.Run(() => LutSolver.GenerateLgPayload(result, grid), CancellationToken.None);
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
                return await calibration.Upload3dLutAsync(payload, upload, get, WorkflowStepOptions());
            });
            if (result.Ok)
            {
                StatusText = "3D LUT uploaded to the TV" + (result.Verified ? " and verified." : ".");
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
    public Action<ushort[], string, string, string>? Lut3dUploaded { get; set; }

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
                return await calibration.Upload3dLutAsync(payload, upload, get);
            });
            if (result.Ok)
            {
                StatusText = "3D LUT uploaded to the TV" + (result.Verified ? " and verified." : ".");
                Lut3dUploaded?.Invoke(payload, SignalKey, label, pictureMode);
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
