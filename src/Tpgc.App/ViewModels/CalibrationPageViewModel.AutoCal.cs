using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg.Patterns;
using Tpgc.Lg.Calibration;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

// LG Auto Cal also offers individual passes, including DV Config in Dolby Vision and Tone Map in HDR10.
public partial class CalibrationPageViewModel
{
    public bool IsAutoCalTab => SeriesTab == 2;

    public LgPageViewModel? LgConnection { get; set; }

    /// <summary>The individual Auto Cal pass with settings open, if any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoCalIsDv), nameof(AutoCalIsToneMap))]
    public partial string AutoCalChoice { get; set; } = "";

    public bool AutoCalIsDv => AutoCalChoice == "dv-profile";
    public bool AutoCalIsToneMap => AutoCalChoice == "tone-map";

    /// <summary>3D LUT is replaced by DV Config in Dolby Vision; Tone Map is HDR10 only.</summary>
    public bool AutoCalShows3dLut => Signal != SignalMode.DolbyVision;
    public bool AutoCalShowsDv => Signal == SignalMode.DolbyVision;
    public bool AutoCalShowsToneMap => Signal == SignalMode.Hdr10;
    public bool AutoCalSignalSupported => Signal != SignalMode.Hlg;

    /// <summary>What the Auto Cal tab is doing, or why it cannot run.</summary>
    [ObservableProperty]
    public partial string AutoCalStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool AutoCalStatusIsError { get; set; }

    /// <summary>The 100 % white peak of the last tone-map read, in cd/m².</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToneMapLiveText), nameof(ToneMapFill))]
    public partial double? ToneMapLiveY { get; set; }

    public string ToneMapLiveText => ToneMapLiveY is { } y ? y.ToString("0.00", CultureInfo.InvariantCulture) : "--";

    /// <summary>The white bar of the tone-map panel, scaled 0 to 2000 cd/m².</summary>
    public double ToneMapFill => ToneMapLiveY is { } y ? Math.Clamp(y / 2000, 0, 1) * 100 : 0;

    /// <summary>Shown after a DV Config pass, until OK: success or failure, and its message.</summary>
    [ObservableProperty]
    public partial bool DvDoneOpen { get; set; }

    [ObservableProperty]
    public partial bool DvDoneOk { get; set; }

    [ObservableProperty]
    public partial string DvDoneTitle { get; set; } = "";

    [ObservableProperty]
    public partial string DvDoneMessage { get; set; } = "";

    /// <summary>Opens the 3D LUT AutoCal start dialog of the 3D LUT page.</summary>
    public Func<Task>? Open3dLutAutoCal { get; set; }

    public Func<Task<bool>>? ConfirmFirstAutoCalAsync { get; set; }

    private const string SimulatedAutoCal = "AutoCal is not available with the Simulated Meter. Connect a real meter to calibrate a display.";

    [RelayCommand]
    private void SelectAutoCalChoice(string? choice)
    {
        AutoCalChoice = choice switch
        {
            "tone-map" when AutoCalShowsToneMap => choice,
            "dv-profile" when AutoCalShowsDv => choice,
            _ => "",
        };
        SetAutoCalStatus(AutoCalChoice switch
        {
            "tone-map" => "Idle — press Measure & Upload for a short white flash + peak read, then tone-map upload.",
            "dv-profile" => "Measures black, white, red, green and blue, then uploads the Dolby Vision configuration to the TV.",
            _ => "",
        });
    }

    private void RefreshAutoCalChoices()
    {
        OnPropertyChanged(nameof(AutoCalShows3dLut));
        OnPropertyChanged(nameof(AutoCalShowsDv));
        OnPropertyChanged(nameof(AutoCalShowsToneMap));
        OnPropertyChanged(nameof(AutoCalSignalSupported));
        SelectAutoCalChoice(AutoCalChoice);
    }

    private void SetAutoCalStatus(string text, bool error = false)
    {
        AutoCalStatus = text;
        AutoCalStatusIsError = error;
    }

    /// <summary>Why an Auto Cal pass cannot start now, or null.</summary>
    private const string AutoCalTvConnectionHint = "Connect your TV in Devices, LG TV first.";

    private string? AutoCalBlocker()
    {
        if (IsBusy) return "Meter operation already in progress";
        if (_meters.CurrentChoice?.IsSimulated == true) return SimulatedAutoCal;
        if (_meters.Current is null) return "No meter detected";
        if (_lg is null || !_lg.IsConnected) return AutoCalTvConnectionHint;
        if (_generators.Current is null) return "Start a pattern generator in Devices, Pattern Generator first.";
        if (Signal == SignalMode.DolbyVision && _lg.Session?.Capabilities.IsProjector == true) return "LG projectors take SDR and HDR10, not Dolby Vision.";
        return null;
    }

    /// <summary>
    /// Opens a hold on the CIE 1931 2° observer for an LG Auto Cal stage, as the reference forces for every
    /// Auto Cal read; returns the problem to show, or null. Each successful call needs one release.
    /// </summary>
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

    private Task ReleaseStandardObserverAsync() => _meters.StandardObserver.ReleaseAsync();

    /// <summary>True while the greyscale or Full Auto Cal wizard holds the observer; released when the wizard closes.</summary>
    private bool _wizardObserverHeld;

    /// <summary>One observer hold for the whole wizard run, so a spectrometer is reopened once; null or the problem.</summary>
    private async Task<string?> HoldWizardObserverAsync()
    {
        if (_wizardObserverHeld) return null;
        var problem = await HoldStandardObserverAsync();
        if (problem is null) _wizardObserverHeld = true;
        return problem;
    }

    private void ReleaseWizardObserver()
    {
        if (!_wizardObserverHeld) return;
        _wizardObserverHeld = false;
        _ = ReleaseStandardObserverAsync();
    }

    public IReadOnlyList<KeyChoice> DvRangeChoices { get; } =
    [
        new("Auto", "auto"), new("Legal (256-3760)", "legal"), new("Full (0-4095)", "full")
    ];

    [ObservableProperty] public partial KeyChoice? SelectedDvRange { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DvRangeSummary))]
    public partial string DvRangeStatus { get; set; } = "";

    public string DvRangeSummary
    {
        get
        {
            if (_settings.DvPatchRange != "auto") return "";
            if (DvRangeStatus.Length > 0) return DvRangeStatus;
            bool saved = DvTvKey.Length > 0 && _settings.DvMeasuredRanges.ContainsKey(DvTvKey);
            return (saved ? "Last check" : "Default") + (ResolveDvFull() ? " full (0-4095)" : " legal (256-3760)");
        }
    }

    partial void OnSelectedDvRangeChanged(KeyChoice? value)
    {
        if (value is null || _settings.DvPatchRange == value.Key) return;
        _settings.DvPatchRange = value.Key;
        SaveSettingsQuietly();
        DvRangeStatus = "";
        OnPropertyChanged(nameof(DvRangeSummary));
        if (AutoCalShowsDv) RebuildThumbs();
    }

    // The TV's own patterns skip the Dolby Vision mapping: a C2 drew them at gamma 2.2 of the peak
    // whatever map mode its HDMI signal asked for.
    private bool DvAbsoluteOutput => AutoCalShowsDv && !TvDrawsPatterns && (_fullSeriesRunning
        || (_generators.Current is PGeneratorRemoteGenerator { CurrentConfig: { } config }
            && config.Raw.TryGetValue("dv_map_mode", out var mode) && mode == "1"));
    private bool ManualDvFull => AutoCalShowsDv && !DvAbsoluteOutput && ResolveDvFull();
    private bool TvDrawsPatterns => _generators.Current is LgTvPatternGenerator;
    private string DvTvKey
    {
        get
        {
            if (_lg?.Session?.Generation is not { } tv) return "";
            var device = !string.IsNullOrEmpty(tv.DeviceUuid) ? tv.DeviceUuid : tv.ModelName;
            // The TV's own patterns take full-range codes where the same TV reads its HDMI input as legal,
            // so the two answers are kept apart.
            return string.IsNullOrEmpty(device) ? "" : $"{device}|{tv.SoftwareVersion}{(TvDrawsPatterns ? "|tv patterns" : "")}";
        }
    }

    private bool ResolveDvFull() => _settings.DvPatchRange switch
    {
        "full" => true,
        "legal" => false,
        _ => DvTvKey.Length > 0 && _settings.DvMeasuredRanges.TryGetValue(DvTvKey, out var full)
            ? full : TvDrawsPatterns || LgDvPatchRange.DefaultFull(_lg?.Session?.Generation)
    };

    private async Task<bool> ProbeDvRangeAsync(Action<string> status, CancellationToken ct)
    {
        if (_settings.DvPatchRange is "legal" or "full") return ResolveDvFull();
        var meter = _meters.Current ?? throw new InvalidOperationException("No meter detected");
        var key = DvTvKey;
        var settings = MeasurementRunOptions.From(_settings, hdr: true);
        var insertion = new ReadInsertion(settings.TimeInsertion, settings.PatchInsertion);
        // Send raw source codes with a zero surround. Read directly so OLED
        // black normalisation cannot erase the lift at code 256.
        async Task<double> Read(int code)
        {
            ct.ThrowIfCancellationRequested();
            status($"Checking Dolby Vision patch range at code {code}...");
            var patch = AutoCalPatch(new("DV range check", "probe", code, code, code, 4095, 100.0 * code / 4095), SignalMode.DolbyVision)
                with { Range = SignalRange.Full, AplPercent = 0 };
            bool inserted = await insertion.RunAsync((frame, token) => _generators.ShowPatchAsync(frame, token), patch, ct, settleBeforePatch: false);
            await _generators.ShowPatchAsync(patch, ct);
            if (inserted) await Task.Delay(SeriesRunner.AfterInsertion, ct);
            await Task.Delay(Math.Max(code == 3760 ? 3000 : 1000, SettleMilliseconds), ct);
            return (await meter.ReadAsync(ct)).Y;
        }

        bool? measured = null;
        try
        {
            measured = LgDvPatchRange.Probe(await Read(0), await Read(256), await Read(3760));
        }
        catch (Tpgc.Core.Meters.MeterException) when (!ct.IsCancellationRequested && meter.IsOpen)
        {
            // An isolated failed sample leaves the saved or model-based choice intact.
        }
        ct.ThrowIfCancellationRequested();
        if (key != DvTvKey) throw new InvalidOperationException("The connected TV changed during the range check.");
        if (measured.HasValue && key.Length > 0)
        {
            _settings.DvMeasuredRanges[key] = measured.Value;
            SaveSettingsQuietly();
        }
        bool full = measured ?? ResolveDvFull();
        DvRangeStatus = (measured.HasValue ? "Measured" : "Check inconclusive. Using fallback")
            + (full ? " full range (0-4095)." : " legal range (256-3760).");
        status(DvRangeStatus);
        return full;
    }

    private PatchRequest AutoCalPatch(LgAutoCalPatch patch, SignalMode signal) => new()
    {
        R = patch.R,
        G = patch.G,
        B = patch.B,
        InputMax = patch.InputMax,
        Range = SignalRange.Limited,
        Signal = signal,
        WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100),
        AplPercent = _settings.MeasurementAplPercent,
        MaxLuminance = MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000,
        Name = patch.Name,
    };

    private async Task<LgCalibrationSession> AutoCalSessionAsync(string signal, string? selectedMode = null)
    {
        var session = _lg!.Session ?? throw new InvalidOperationException("The TV is not connected.");
        var mode = _lg.CalibrationPictureMode;
        // An unreportable TV cannot rediscover the operator's selection at reset or upload.
        if (mode.Length == 0 && session.Generation.PictureModeReadForbidden)
            mode = selectedMode ?? LgConnection?.ConfirmedMode(signal) ?? "";
        return await LgCalibrationSession.ForPictureModeAsync(session, mode.Length > 0 ? mode : null, signal);
    }

    private LgCalibrationStepOptions? AutoCalStepOptions() => _lg?.CalibrationModeActive == true
        ? new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true }
        : null;

    /// <summary>DV Config: measures the five profile patches and uploads the Dolby Vision configuration.</summary>
    [RelayCommand]
    private async Task MeasureUploadDvConfigAsync()
    {
        if (Signal != SignalMode.DolbyVision)
        {
            SetAutoCalStatus("DV Config requires Dolby Vision signal mode", true);
            return;
        }
        if (AutoCalBlocker() is { } blocked)
        {
            SetAutoCalStatus(blocked, true);
            return;
        }
        if (ConfirmFirstAutoCalAsync is { } confirm && !await confirm()) return;
        if (!await TvPictureModeReadyAsync()) return;
        IsBusy = true;
        ErrorText = "";
        bool ok;
        string message;
        try
        {
            if (await HoldStandardObserverAsync() is { } observerProblem)
            {
                SetAutoCalStatus(observerProblem, true);
                return;
            }
            try
            {
                (ok, message) = await DvConfigCoreAsync(m => SetAutoCalStatus(m), CancellationToken.None);
            }
            finally
            {
                await ReleaseStandardObserverAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
        SetAutoCalStatus(message, !ok);
        DvDoneOk = ok;
        DvDoneTitle = ok ? "Dolby Vision configuration uploaded" : "DV Config pass failed";
        DvDoneMessage = message;
        DvDoneOpen = true;
    }

    /// <summary>How many times an all-zero reading of a lit DV profile patch is measured again.</summary>
    private const int DvZeroReReads = 2;

    /// <summary>Measures the five DV profile patches and uploads the Dolby Vision configuration.</summary>
    private async Task<(bool Ok, string Message)> DvConfigCoreAsync(Action<string> status, CancellationToken ct,
        Action<MeasurementSeries, SeriesProgress?>? live = null, string? selectedMode = null)
    {
        var meter = _meters.Current ?? throw new InvalidOperationException("No meter detected");
        var readings = new Dictionary<string, LgAutoCalReading>();
        bool ok = false;
        string message;
        // The reference measures the profile with the DV engine in Relative map mode and switches back afterwards.
        string? restoreMapMode;
        try
        {
            status("Switching the Dolby Vision map mode to Relative...");
            restoreMapMode = await SetDvMapModeAsync("2", ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return (false, "Failed to switch the Dolby Vision map mode: " + error.Message);
        }
        try
        {
            int index = 0;
            bool full = selectedMode is not null && _wizardOptions is { Signal: Tpgc.Lg.Calibration.Greyscale.LgGreyscaleSignal.DolbyVision } grey
                ? !grey.Limited : await ProbeDvRangeAsync(status, ct);
            var patches = full ? LgAutoCalPatches.DvFullProfile : LgAutoCalPatches.DvProfile;
            var profile = new MeasurementSeries
            {
                Title = "Dolby Vision profile", Type = "colors", Signal = SignalMode.DolbyVision,
                Steps = patches.Select(p => new SeriesStep
                {
                    Name = p.Name,
                    Kind = SeriesStepKind.Custom,
                    Patch = AutoCalPatch(p, SignalMode.DolbyVision) with { Range = full ? SignalRange.Full : SignalRange.Limited },
                    IsBlackReference = p.Kind == "black",
                    IsWhiteReference = p.Kind == "white",
                }).ToList(),
            };
            live?.Invoke(profile, null);
            // Pattern insertion before each read, as the reference's DV profile worker does.
            var run = MeasurementRunOptions.From(_settings, hdr: true);
            var insertion = new ReadInsertion(run.TimeInsertion, run.PatchInsertion);
            foreach (var patch in patches)
            {
                index++;
                status($"Measuring Dolby Vision profile: {patch.Name} ({index} of {patches.Count})");
                var step = profile.Steps[index - 1];
                var request = step.Patch;
                var inserted = await insertion.RunAsync((frame, token) =>
                {
                    live?.Invoke(profile, new SeriesProgress(SeriesPhase.Inserting, index - 1, profile.Steps.Count, step));
                    return _generators.ShowPatchAsync(frame, token);
                }, request, ct, settleBeforePatch: false);
                await _generators.ShowPatchAsync(request, ct);
                if (inserted) await Task.Delay(SeriesRunner.AfterInsertion, ct);
                live?.Invoke(profile, new SeriesProgress(SeriesPhase.Reading, index - 1, profile.Steps.Count, step));
                var delay = patch.Kind == "white" ? LgAutoCalPatches.DvWhiteDelayMilliseconds(SettleMilliseconds) : Math.Max(0, SettleMilliseconds);
                await Task.Delay(delay, ct);
                var reading = await meter.ReadAsync(ct);
                double sum = reading.X + reading.Y + reading.Z;
                // An all-zero reading of a lit patch is measured again before giving up.
                for (int retry = 0; retry < DvZeroReReads && patch.Kind != "black" && !(sum > 0); retry++)
                {
                    await Task.Delay(400, ct);
                    reading = await meter.ReadAsync(ct);
                    sum = reading.X + reading.Y + reading.Z;
                }
                Show(reading);
                if (patch.Kind != "black" && !(sum > 0))
                    throw new InvalidOperationException($"Meter returned an unusable all-zero reading for the {patch.Kind} patch that survived {DvZeroReReads} re-measures; check the meter is aimed at the patch, awake, and still connected.");
                readings[patch.Kind] = new LgAutoCalReading(sum > 0 ? reading.X / sum : 0, sum > 0 ? reading.Y / sum : 0, reading.Y);
                live?.Invoke(profile, new SeriesProgress(SeriesPhase.StepDone, index - 1, profile.Steps.Count, step,
                    new SeriesReading(index - 1, step, reading, 1)));
            }
            await _generators.ClearAsync();
            var model = "";
            try
            {
                model = (await _lg!.GetStatusAsync()).Model;
            }
            catch (Exception)
            {
                // The model only names the file's comment header.
            }
            var measurements = LgAutoCalPatches.DvMeasurements(readings, model);
            status("Uploading Dolby Vision profile...");
            var result = await _lg!.RunAsync("Uploading the Dolby Vision configuration", async _ =>
            {
                var calibration = await AutoCalSessionAsync("dv", selectedMode);
                return await calibration.UploadDolbyVisionConfigAsync(measurements, AutoCalStepOptions());
            });
            ok = result.Ok;
            message = ok ? "Dolby Vision configuration measured and uploaded" : result.Message.Length > 0 ? result.Message : "Dolby Vision profile upload failed";
            if (ok)
            {
                message += string.Create(CultureInfo.InvariantCulture,
                    $" (Tmax {measurements.WhiteLuminance:0.#} cd/m², Tmin {Math.Max(measurements.BlackLuminance, 0.0001):0.####} cd/m²).");
                ArchiveDvConfig(measurements, model, message);
            }
        }
        catch (Exception error)
        {
            message = error.Message;
            try
            {
                await _generators.ClearAsync();
            }
            catch (Exception)
            {
                // Clearing the panel is best effort after a failure.
            }
        }
        if (restoreMapMode is not null)
        {
            try
            {
                await SetDvMapModeAsync(restoreMapMode, CancellationToken.None);
            }
            catch (Exception error)
            {
                message += " The Dolby Vision map mode could not be switched back: " + error.Message;
            }
        }
        return (ok, message);
    }

    /// <summary>
    /// Sets the PGenerator's Dolby Vision map mode (1 Absolute, 2 Relative) and waits for its renderer.
    /// Returns the mode to restore afterwards, or null when nothing changed or the generator is not a PGenerator.
    /// </summary>
    private async Task<string?> SetDvMapModeAsync(string mode, CancellationToken ct)
    {
        if (_generators.Current is not PGeneratorRemoteGenerator device) return null;
        var config = device.CurrentConfig ?? await device.GetConfigAsync(ct);
        var current = config.Raw.TryGetValue("dv_map_mode", out var value) && value == "1" ? "1" : "2";
        if (current == mode) return null;
        await device.SetConfigAsync(new PGeneratorConfigChange { Extra = new Dictionary<string, string> { ["dv_map_mode"] = mode } }, ct);
        // The generator answers before the TV has Dolby Vision back. Until then the TV refuses calibration mode
        // and still accepts LUT writes that do nothing.
        await _generators.ShowPatchAsync(DvMidGrey(), ct);
        await Task.Delay(DvSignalReturn, ct);
        return current;
    }

    private static readonly TimeSpan DvSignalReturn = TimeSpan.FromSeconds(8);

    [RelayCommand]
    private void CloseDvDone() => DvDoneOpen = false;

    /// <summary>The picture mode and peak of this session's last standalone tone-map upload.</summary>
    private (string PictureMode, double Peak)? _toneMapUpload;

    /// <summary>A short 100 % HDR white flash read for the peak, cleared straight after. Does not upload anything.</summary>
    private async Task<double> MeasureHdrPeakAsync()
    {
        var meter = _meters.Current ?? throw new InvalidOperationException("No meter detected.");
        using var stop = new CancellationTokenSource();
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, stop.Cancel);
        try
        {
            await _generators.ShowPatchAsync(AutoCalPatch(LgAutoCalPatches.HdrPeakWhite(limited: true), SignalMode.Hdr10));
            await Task.Delay(250 + LgAutoCalPatches.PeakFlashDelayMilliseconds(SettleMilliseconds), stop.Token);
            var reading = await meter.ReadAsync(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Show(reading);
            ToneMapLiveY = reading.Y > 0 ? reading.Y : ToneMapLiveY;
            return reading.Y;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0; // Esc in the patch window: no peak, which the callers report as a failed reading.
        }
        finally
        {
            await _generators.ClearAsync();
        }
    }

    /// <summary>Tone Map: a short 100 % white flash for the peak, then the HDR tone-map upload.</summary>
    [RelayCommand]
    private async Task MeasureUploadToneMapAsync()
    {
        if (Signal != SignalMode.Hdr10)
        {
            SetAutoCalStatus("HDR tone map requires HDR10 signal mode", true);
            return;
        }
        if (AutoCalBlocker() is { } blocked)
        {
            SetAutoCalStatus(blocked == "No meter detected" ? "No meter detected." : blocked, true);
            return;
        }
        if (ConfirmFirstAutoCalAsync is { } confirm && !await confirm()) return;
        if (!await TvPictureModeReadyAsync()) return;
        IsBusy = true;
        ErrorText = "";
        if (await HoldStandardObserverAsync() is { } observerProblem)
        {
            IsBusy = false;
            SetAutoCalStatus(observerProblem, true);
            return;
        }
        try
        {
            SetAutoCalStatus("Short white flash — measuring peak (then off immediately)...");
            var peak = await MeasureHdrPeakAsync();
            if (!(peak > 0))
            {
                SetAutoCalStatus("Measurement failed — check meter placement and try again.", true);
                return;
            }
            ToneMapLiveY = peak;
            SetAutoCalStatus(string.Create(CultureInfo.InvariantCulture, $"Measured {peak:0.0} cd/m² (white off) — uploading HDR tone map..."));
            var uploadMode = "";
            var result = await _lg!.RunAsync("Uploading the HDR tone map", async _ =>
            {
                var calibration = await AutoCalSessionAsync("hdr10");
                uploadMode = calibration.ActivePictureMode;
                var dpg = _sessionHdrDpg?.Select(v => (double)v).ToArray();
                return await calibration.UploadToneMapAsync(peak, dpg, AutoCalStepOptions());
            });
            if (result.Ok)
            {
                _toneMapUpload = (uploadMode, peak);
                SetAutoCalStatus(string.Create(CultureInfo.InvariantCulture, $"Uploaded tone map at peak {peak:0.0} cd/m²."));
            }
            else
                SetAutoCalStatus(result.Message.Length > 0 ? result.Message : "HDR tone map upload failed", true);
        }
        catch (Exception error)
        {
            SetAutoCalStatus("HDR tone map upload failed: " + error.Message, true);
        }
        finally
        {
            if (_lg is not null) await _lg.RestoreGamutAsync("hdr10");
            await ReleaseStandardObserverAsync();
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Start3dLutAutoCalAsync()
    {
        if (Signal == SignalMode.DolbyVision)
        {
            SetAutoCalStatus("DV uses the dedicated Dolby Vision profile phase, not the 3D LUT AutoCal", true);
            return;
        }
        if (Open3dLutAutoCal is not { } open)
        {
            SetAutoCalStatus("The 3D LUT page is not available.", true);
            return;
        }
        await open();
    }
}
