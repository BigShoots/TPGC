using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Runner;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Calibration.Greyscale;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>One grey of the Shadow Fix panel.</summary>
/// <param name="State">ok, off, prev or wait.</param>
public sealed record ShadowFixCell(string Label, string Value, string Detail, string State)
{
    public bool IsOk => State == "ok";
    public bool IsOff => State == "off";
    public bool IsMuted => State is "prev" or "wait";
}

// Tone Mapping Shadow Fix (HDR10 and Dolby Vision): after the 3D LUT and tone map, or the Dolby Vision
// profile, are committed, measures the 5-65 % greys through the TV's own tone mapping and trims the
// calibrated curve so they land on the PQ target. Runs as a Full Auto Cal stage or on its own from the Tone
// Map panel, reloading the newest saved calibration of the picture mode.
public partial class CalibrationPageViewModel
{
    /// <summary>Where calibrations written to the TV are kept.</summary>
    public LgCalibrationArchive? LgArchive { get; set; }

    [ObservableProperty]
    public partial bool ShadowFixVisible { get; set; }

    [ObservableProperty]
    public partial string ShadowFixStageText { get; set; } = "";

    [ObservableProperty]
    public partial string ShadowFixActivity { get; set; } = "";

    public ObservableCollection<ShadowFixCell> ShadowFixCells { get; } = [];

    private CancellationTokenSource? _shadowCts;

    // The Dolby Vision map mode to go back to after the shadow fix; null when Absolute was already set.
    private string? _dvUserMapMode;

    /// <summary>The stage line of the panel (PGenerator+ meterShadowFixStageText).</summary>
    internal static string ShadowStageText(LgShadowFixProgress p)
    {
        string UpTo(int most) => most > 1 ? $" of up to {most}" : "";
        int read = p.Lifts.TryGetValue(Math.Max(1, p.Pass), out var row) ? row.Count : 0;
        return p.Stage switch
        {
            "prepare" => "Loading the calibrated tone curve",
            "probe" => "Finding which part of the curve sets each dark grey" + (p.ProbeSteps > 0 ? $", check {Math.Clamp(p.ProbeStep, 1, p.ProbeSteps)} of {p.ProbeSteps}" : ""),
            "correct" => $"Correcting the dark greys, pass {Math.Max(1, p.Pass)}" + (p.MaxPasses > 0 ? $" of up to {p.MaxPasses}" : ""),
            "tone" when p.Pass <= 1 => "Measuring the greys through the tone mapping" + (p.Anchors.Count > 0 ? $", {Math.Min(read + 1, p.Anchors.Count)} of {p.Anchors.Count}" : ""),
            "tone" => $"Correcting the greys, pass {p.Pass - 1}" + UpTo(p.MaxPasses - 1),
            "trim" when p.Pass <= 1 => "Measuring the mid-tones, 20 to 65% grey",
            "trim" => $"Correcting the mid-tones, pass {p.Pass - 1}" + UpTo(p.MaxPasses - 1),
            "finish" => "Saving the corrected tone curve to the TV",
            _ => "Measuring and trimming the shadow greys",
        };
    }

    /// <summary>The per-grey cells (PGenerator+ meterShadowFixCells).</summary>
    internal static IReadOnlyList<ShadowFixCell> ShadowCells(LgShadowFixProgress p)
    {
        var cells = new List<ShadowFixCell>();
        foreach (var ire in p.Anchors)
        {
            var label = ire.ToString("0", CultureInfo.InvariantCulture) + "% grey";
            if (p.Stage is "probe" or "prepare")
            {
                bool found = p.Resolved.Contains(ire);
                cells.Add(new ShadowFixCell(label, found ? "Found" : "–", found ? "" : "waiting", found ? "ok" : "wait"));
                continue;
            }
            double? lift = null;
            int from = 0;
            for (int pass = p.Pass; pass >= 1; pass--)
            {
                if (p.Lifts.TryGetValue(pass, out var row) && row.TryGetValue(ire, out var v))
                {
                    lift = v;
                    from = pass;
                    break;
                }
            }
            if (lift is not { } l)
            {
                cells.Add(new ShadowFixCell(label, "–", $"reading in pass {Math.Max(1, p.Pass)}", "wait"));
                continue;
            }
            double target = p.TargetLift > 0 ? p.TargetLift : 1;
            var value = (l / target * 100).ToString(p.Tolerance < 0.02 ? "0.0" : "0", CultureInfo.InvariantCulture) + "% of target";
            double factor = p.Stage != "tone" ? 1 : ire <= 7 ? 3 : ire <= 12 ? 2 : ire <= 17 ? 1.5 : 1;
            bool ok = Math.Abs(l - target) <= p.Tolerance * factor;
            // The tone fix reads a grey again only when it is off or beside one that moved.
            if (from != p.Pass && !(p.Stage == "tone" && ok))
                cells.Add(new ShadowFixCell(label, value, $"from pass {from}", "prev"));
            else
                cells.Add(new ShadowFixCell(label, value, ok ? "on target" : "being corrected", ok ? "ok" : "off"));
        }
        return cells;
    }

    private void OnShadowProgress(LgShadowFixProgress p)
    {
        ShadowFixVisible = true;
        ShadowFixStageText = ShadowStageText(p);
        if (_wizardFull && p.MaxPasses > 0)
            WizardProgress = Math.Max(WizardProgress, 75 + 7.0 * p.Pass / p.MaxPasses);
        if (WizardLiveCharts && _wizardCts?.IsCancellationRequested != true)
            SetWizardStatus(ShadowFixStageText);
        ShadowFixActivity = "";
        var cells = ShadowCells(p);
        ShadowFixCells.Clear();
        foreach (var c in cells) ShadowFixCells.Add(c);
    }

    /// <summary>Binds DPG curves and reads greys for the Shadow Fix engine.</summary>
    private sealed class ShadowDevice(CalibrationPageViewModel owner, double peak, bool dv = false) : ILgShadowFixDevice
    {
        private ReadInsertion? _insertion;
        private SeriesRunOptions? _run;
        private Tpgc.Core.Meters.MeterSettings? _sessionBefore;

        public async Task<(bool Bound, string Message)> BindAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken)
        {
            var values = dpg.Select(v => (double)v).ToArray();
            try
            {
                if (dv) return await BindDvAsync(values, cancellationToken);
                var result = await owner._lg!.RunAsync("Committing the HDR tone curve", async _ =>
                {
                    // Its own HDR session each bind, as the reference's DPG upload helper does: CAL_START
                    // with the HDR block, the de-gamma and re-gamma stages off, the curve, then CAL_END.
                    var calibration = await owner.AutoCalSessionAsync("hdr10");
                    // Inside Full Auto Cal's held session the curve is written without its own CAL_START/CAL_END.
                    return await calibration.Upload1dLutAsync(values, owner.CurveBindOptions(), cancellationToken);
                }, cancellationToken);
                return (result.Ok, result.Message.Length > 0 ? result.Message : result.Ok ? "ok" : "no response");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                return (false, error.Message);
            }
        }

        private async Task<(bool Bound, string Message)> BindDvAsync(double[] values, CancellationToken ct)
        {
            // The TV refuses calibration mode from an idle screen; a mid grey keeps Dolby Vision up.
            await Dispatcher.UIThread.InvokeAsync(() => owner._generators.ShowPatchAsync(owner.DvMidGrey(), ct));
            await Task.Delay(1500, ct);
            return await owner._lg!.RunAsync("Committing the Dolby Vision tone curve", async _ =>
            {
                var calibration = await owner.AutoCalSessionAsync("dv", owner._wizardTv?.PictureMode);
                // The TV's own patterns look the same in and out of calibration mode, so they cannot tell.
                var result = await calibration.CommitDolbyVisionCurveAsync(values, TimeSpan.FromSeconds(3),
                    owner.TvDrawsPatterns ? null : LeftCalibrationAsync, StartupLog.Write, ct);
                return (result.Ok, result.Message);
            }, ct);
        }

        // Reads a 20% grey: outside calibration mode it is what the Absolute map mode asks for, inside it follows
        // gamma 2.2 of the peak and is many times brighter.
        private async Task<bool> LeftCalibrationAsync(CancellationToken ct)
        {
            var step = LgShadowFix.Step(20, 1023, true, "20% grey, checking calibration mode");
            if (!LgShadowFix.TellsCalibrationMode(step, peak)) return false;
            await Task.Delay(2000, ct);
            var y = await ReadAsync(step, ct);
            var left = LgShadowFix.LeftCalibrationMode(step, peak, y);
            StartupLog.Write(FormattableString.Invariant(
                $"DV curve: 20% grey reads {y ?? 0:0.000} cd/m2 ({LgShadowFix.Target(step, peak):0.00} outside calibration mode), left calibration mode={left}"));
            return left;
        }

        public async Task<double?> ReadAsync(LgShadowStep step, CancellationToken cancellationToken)
        {
            var settings = owner._settings;
            // The engine works in 10-bit limited codes; Dolby Vision takes the same levels in 12 bits.
            int code = dv ? step.Code * 4 : step.Code;
            int inputMax = dv ? 4095 : step.InputMax;
            var range = step.Limited ? SignalRange.Limited : SignalRange.Full;
            double scale = 1;
            if (dv && owner.TvDrawsPatterns)
            {
                // The TV's own patterns stay at gamma 2.2 of the peak and ignore the Absolute map mode. Send the
                // code that asks for the same light, and take its rounding back out of the reading.
                double target = LgShadowFix.Target(step, peak);
                code = Math.Clamp((int)Math.Round(1023 * Math.Pow(target / peak, 1 / 2.2)), 1, 1023);
                (inputMax, range) = (1023, SignalRange.Full);
                scale = target / (peak * Math.Pow(code / 1023.0, 2.2));
            }
            var patch = new PatchRequest
            {
                R = code,
                G = code,
                B = code,
                InputMax = inputMax,
                Range = range,
                Signal = dv ? SignalMode.DolbyVision : SignalMode.Hdr10,
                WindowPercent = Math.Clamp(settings.PatchWindowPercent, 1, 100),
                AplPercent = settings.MeasurementAplPercent,
                MaxLuminance = owner.MasteringPeakNits is >= 100 and <= 10000 ? owner.MasteringPeakNits : 1000,
                Name = step.Name,
            };
            // Time and patch insertion from the Measurement Options, full field, as the reference worker
            // does before every shadow read: it keeps an OLED panel's ABL and the meter in the same state.
            _run ??= MeasurementRunOptions.From(settings, hdr: true);
            _insertion ??= new ReadInsertion(_run.TimeInsertion, _run.PatchInsertion, strategy: CodeStrategy.Hdr20Codes);
            // The Measurement Options low-light handler, as the reference worker applies it to every shadow
            // read: a grey whose target is below the trigger is read with the low-light integration.
            var meter = owner._meters.Current ?? throw new InvalidOperationException("The meter was disconnected.");
            var wanted = MeterSessionSwitch.LowLightMode(LgShadowFix.Target(step, peak), _run);
            var before = await MeterSessionSwitch.ChangeAsync(meter, s => s with { Integration = wanted }, unattended: true, cancellationToken);
            _sessionBefore ??= before;
            var inserted = await _insertion.RunAsync((p, t) => Dispatcher.UIThread.InvokeAsync(() => owner._generators.ShowPatchAsync(p, t)),
                patch, cancellationToken, settleBeforePatch: false);
            await Dispatcher.UIThread.InvokeAsync(() => owner._generators.ShowPatchAsync(patch, cancellationToken));
            if (inserted) await Task.Delay(SeriesRunner.AfterInsertion, cancellationToken);
            await Task.Delay(Math.Max(1000, settings.SettleMilliseconds), cancellationToken);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var reading = await meter.ReadAsync(cancellationToken);
                    Dispatcher.UIThread.Post(() => owner.Show(reading));
                    if (reading.Y > 0) return reading.Y * scale;
                    // Deep greys can read zero on a dark panel: accept it after the retries.
                    if (attempt == 3) return 0;
                    await Task.Delay(400, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    if (attempt == 3) return null;
                    await Task.Delay(TimeSpan.FromSeconds(1 + attempt), cancellationToken);
                }
            }
            return null;
        }

        /// <summary>Puts the meter back on the integration it was opened with, after a low-light read.</summary>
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
    }

    /// <summary>The demo panel of TPGC_DEMO_AUTOCAL: lifted shadows, a little hot in the mid-tones.</summary>
    private sealed class DemoShadowPanel(double peak) : ILgShadowFixDevice
    {
        private static readonly int[] Zones = [30, 46, 60, 80, 100, 130];
        private int[]? _base;
        private int[] _dpg = LgDpgCurve.Identity();

        public async Task<(bool Bound, string Message)> BindAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken)
        {
            await Task.Delay(400, cancellationToken);
            _dpg = dpg.ToArray();
            _base ??= _dpg;
            return (true, "ok");
        }

        private double Ratio(int i)
        {
            i = Math.Clamp(i, 1, 1023);
            var b = _base ?? _dpg;
            double now = (_dpg[i] + _dpg[1024 + i] + _dpg[2048 + i]) / 3.0, was = (b[i] + b[1024 + i] + b[2048 + i]) / 3.0;
            return was > 0 ? Math.Max(0, now / was) : 1;
        }

        public async Task<double?> ReadAsync(LgShadowStep step, CancellationToken cancellationToken)
        {
            await Task.Delay(30, cancellationToken);
            double target = LgShadowFix.Target(step, peak);
            int a = Array.IndexOf(LgShadowFix.AnchorIres, step.Ire);
            return a >= 0 && step.Ire <= 30
                ? target * 1.22 * Math.Pow(Ratio(Zones[a]), 2.4)
                : target * 1.035 * Math.Pow(Ratio((int)Math.Round(LgShadowFix.TrimIndex(target, peak))), 2.2);
        }
    }

    /// <summary>"model|picture mode" of the TV being calibrated, or null when either is unknown.</summary>
    private string? ShadowSeedKey()
    {
        var model = _wizardTv?.Model is { Length: > 0 } m ? m : _lg?.Session?.ModelName ?? "";
        var mode = _wizardTv?.PictureMode ?? "";
        return model.Length > 0 && mode.Length > 0 ? model.Trim().ToUpperInvariant() + "|" + mode.Trim().ToLowerInvariant() : null;
    }

    private LgShadowFixOptions ShadowOptions(IReadOnlyList<int> dpg, double peak, bool demo)
    {
        bool limited = _wizardOutput is not { } o || o.Range != SignalRange.Full;
        int inputMax = _wizardOutput is { BitDepth: < 10 } ? 255 : 1023;
        return new LgShadowFixOptions
        {
            UseMeasuredToneCurve = true,
            BaseDpg = dpg,
            Peak = peak,
            SeedCounts = !demo && ShadowSeedKey() is { } key && _settings.LgShadowSeeds.TryGetValue(key, out var seed) && seed > 0 ? seed : 0,
            InputMax = inputMax,
            Limited = limited,
            MaxLuma = MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000,
            Settle = demo ? TimeSpan.Zero : TimeSpan.FromMilliseconds(3500),
        };
    }

    /// <summary>Runs the engine and commits its curve with the 3D LUT and tone map. Shared by Full and the standalone button.</summary>
    /// <param name="reload">
    /// True for a standalone run: the saved 3D LUT and tone map (with <paramref name="dpg"/>) are put back on the TV
    /// first, so the shadows are measured through the calibration being corrected, not whatever the TV holds now.
    /// </param>
    private async Task<(bool Ok, string Message)> ShadowFixCoreAsync(IReadOnlyList<int> dpg, double peak, ushort[]? lut3d, bool demo, CancellationToken ct, bool reload = false)
    {
        if (!(peak > 0) || peak > 10000) return (false, "The peak luminance of this calibration is not saved. Measure it first.");
        ShadowFixVisible = true;
        ShadowFixCells.Clear();
        ShadowFixStageText = "Loading the calibrated tone curve";
        ShadowFixActivity = "";
        if (reload && !demo)
        {
            var (loaded, why) = await CommitHdrCalibrationAsync(lut3d, dpg, peak, ct);
            if (!loaded)
            {
                ShadowFixVisible = false;
                return (false, "The saved calibration could not be loaded before the shadow fix: " + why);
            }
        }
        LgShadowFixResult result;
        ShadowDevice? shadowDevice = demo ? null : new ShadowDevice(this, peak);
        try
        {
            ILgShadowFixDevice device = shadowDevice is null ? new DemoShadowPanel(peak) : shadowDevice;
            var engine = new LgShadowFix(ShadowOptions(dpg, peak, demo), device) { Progress = new Progress<LgShadowFixProgress>(OnShadowProgress), Log = StartupLog.Write };
            try
            {
                result = await Task.Run(() => engine.RunAsync(ct), CancellationToken.None);
            }
            finally
            {
                if (shadowDevice is not null) await shadowDevice.RestoreSessionAsync();
            }
        }
        catch (OperationCanceledException)
        {
            ShadowFixVisible = false;
            await ClearPanelQuietlyAsync();
            return (false, "Shadow fix stopped. Run it again or re-upload the calibration from Calibration History.");
        }
        catch (Exception error)
        {
            ShadowFixVisible = false;
            await ClearPanelQuietlyAsync();
            return (false, "Shadow fix failed: " + error.Message);
        }
        await ClearPanelQuietlyAsync();
        // Only a converged 5% count is a trustworthy start for the next run on this TV and picture mode.
        if (!demo && result.Status == "converged" && result.MCounts > 0 && ShadowSeedKey() is { } seedKey)
        {
            _settings.LgShadowSeeds[seedKey] = result.MCounts;
            try
            {
                _store?.Save(_settings);
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                // The seed only shortens later runs.
            }
        }
        if (!demo) StartupLog.Write($"shadow fix status={result.Status} passes={result.Passes} {result.Summary}");
        ShadowFixStageText = "Saving the corrected tone curve to the TV";

        // Final smoothing of the low end, then one session: 3D LUT, then the tone map with the curve (which ends calibration mode).
        var smoothed = result.ToneApplied ? result.Corrected : LgDpgCurve.SmoothLowEnd(result.Corrected).Item1;
        if (!demo)
        {
            var (saved, why) = await CommitHdrCalibrationAsync(lut3d, smoothed, peak, CancellationToken.None);
            if (!saved)
            {
                ShadowFixVisible = false;
                return (false, "The corrected tone curve was not saved: " + why);
            }
            ArchiveCalibration("shadow_fix", smoothed, peak, lut3d, result.Summary);
        }
        ShadowFixVisible = false;
        return (true, result.Summary);
    }

    /// <summary>
    /// The Shadow Fix of Dolby Vision, after its profile is on the TV: measured in the Absolute map mode, which is
    /// how the picture is watched, and corrected in the 1D LUT, the only curve a TV takes in Dolby Vision.
    /// </summary>
    private async Task<(bool Ok, string Message)> DvShadowFixAsync(IReadOnlyList<int> dpg, double peak, bool demo, CancellationToken ct)
    {
        if (!(peak > 0) || peak > 10000) return (false, "Skipped, because the peak luminance of this calibration is not known.");
        ShadowFixVisible = true;
        ShadowFixCells.Clear();
        ShadowFixStageText = "Loading the calibrated tone curve";
        ShadowFixActivity = "";
        string? restoreMapMode = null;
        ShadowDevice? shadowDevice = demo ? null : new ShadowDevice(this, peak, dv: true);
        try
        {
            if (!demo)
            {
                if (!TvDrawsPatterns) SetWizardStatus("Switching the Dolby Vision map mode to Absolute...");
                await SetDvMapModeAsync("1", ct);
                restoreMapMode = _dvUserMapMode;
                // The profile ends on bright patches, which lift the dark greys for a while. Correcting that lift
                // would leave them too dark once the panel has cooled.
                if (IsOledType())
                {
                    await _generators.ShowPatchAsync(DvGrey(256, "Black"), ct);
                    for (int remaining = CalibrationLevels.RestSeconds(true); remaining > 0; remaining--)
                    {
                        SetWizardStatus($"Panel cooldown before the shadow fix · {remaining} s left");
                        await Task.Delay(1000, ct);
                    }
                }
            }
            ILgShadowFixDevice device = shadowDevice is null ? new DemoShadowPanel(peak) : shadowDevice;
            var options = ShadowOptions(dpg, peak, demo) with { InputMax = 1023, Limited = true, SeedCounts = 0, ToneOnly = true };
            var engine = new LgShadowFix(options, device) { Progress = new Progress<LgShadowFixProgress>(OnShadowProgress), Log = StartupLog.Write };
            var result = await Task.Run(() => engine.RunAsync(ct), CancellationToken.None);
            var summary = result.Summary.Replace("HDR tone mapping", "Dolby Vision tone mapping", StringComparison.Ordinal);
            if (!demo) StartupLog.Write($"DV shadow fix status={result.Status} passes={result.Passes} {summary}");
            ShadowFixStageText = "Saving the corrected tone curve to the TV";
            if (shadowDevice is not null)
            {
                var (bound, why) = await shadowDevice.BindAsync(result.Corrected, CancellationToken.None);
                if (!bound) return (false, "The corrected curve was not saved: " + why);
                if (result.Changed) ArchiveCalibration("shadow_fix", result.Corrected, peak, null, summary);
            }
            return (true, summary);
        }
        catch (OperationCanceledException)
        {
            return (false, await KeepCalibratedDvCurveAsync(shadowDevice, dpg, "Stopped."));
        }
        catch (Exception error)
        {
            return (false, await KeepCalibratedDvCurveAsync(shadowDevice, dpg, error.Message));
        }
        finally
        {
            ShadowFixVisible = false;
            if (shadowDevice is not null) await shadowDevice.RestoreSessionAsync();
            await ClearPanelQuietlyAsync();
            if (restoreMapMode is not null)
            {
                try { await SetDvMapModeAsync(restoreMapMode, CancellationToken.None); }
                catch (Exception error) { StartupLog.Write("DV map mode not restored: " + error.Message); }
            }
        }
    }

    // A pass can be on the TV when the fix ends early; the greyscale result goes back.
    private static async Task<string> KeepCalibratedDvCurveAsync(ShadowDevice? device, IReadOnlyList<int> dpg, string why)
    {
        if (device is null) return why;
        var (bound, message) = await device.BindAsync(dpg, CancellationToken.None);
        return why + (bound ? " The calibrated curve is back on the TV." : " The calibrated curve could not be put back: " + message);
    }

    private PatchRequest DvMidGrey() => DvGrey(2008, "50% grey");

    private PatchRequest DvGrey(int code, string name) => new()
    {
        R = code, G = code, B = code, InputMax = 4095, Range = SignalRange.Limited, Signal = SignalMode.DolbyVision,
        WindowPercent = 100, MaxLuminance = MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : 1000, Name = name,
    };

    /// <summary>One HDR session: the 3D LUT (verified), then the tone map with the curve, which ends calibration mode.</summary>
    private async Task<(bool Ok, string Message)> CommitHdrCalibrationAsync(ushort[]? lut3d, IReadOnlyList<int> dpg, double peak, CancellationToken ct)
    {
        try
        {
            var commit = await _lg!.RunAsync("Saving the HDR calibration", async _ =>
            {
                var calibration = await AutoCalSessionAsync("hdr10");
                // Full Auto Cal's held session is already open; a second CAL_START would close it.
                var held = InHeldSession;
                if (!held)
                {
                    var start = await calibration.StartAsync(ct);
                    if (!start.Ok) return start;
                }
                var active = new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true };
                if (lut3d is { Length: > 0 })
                {
                    var lut = await calibration.Upload3dLutAsync(lut3d, options: active);
                    if (!lut.Ok || !lut.Verified)
                    {
                        if (!held) await calibration.EndAsync();
                        return new LgCalibrationResult { Ok = false, Message = "The 3D LUT upload was not verified: " + lut.Message };
                    }
                }
                return await calibration.UploadToneMapAsync(peak, dpg.Select(v => (double)v).ToArray(), new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = held });
            }, ct);
            return (commit.Ok, commit.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return (false, error.Message);
        }
    }

    /// <summary>Saves a calibration to Calibration History. Returns its id, or null when it was not saved.</summary>
    private string? ArchiveCalibration(string kind, IReadOnlyList<int>? dpg, double peak, ushort[]? lut3d, string note)
    {
        if (LgArchive is null) return null;
        try
        {
            return LgArchive.Save(new LgCalibrationRecord
            {
                Model = _wizardTv?.Model ?? _lg?.Session?.ModelName ?? "",
                PictureMode = _wizardTv?.PictureMode ?? _lg?.CalibrationPictureMode ?? "",
                Signal = SignalToken,
                Kind = kind,
                Dpg = dpg?.ToArray(),
                Peak = peak,
                TargetWhite = _settings.SelectedWhite ?? new(.3127,.3290),
                Gamma = _settings.TargetEotf, Gamut = _settings.TargetGamut,
                Lut3d = lut3d,
                Note = note,
            }).Id;
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            // History is best effort; the TV already holds the calibration.
            return null;
        }
    }

    private void ArchiveDvConfig(LgDolbyVisionMeasurements measurements, string model, string note)
    {
        if (LgArchive is null) return;
        try
        {
            LgArchive.Save(new LgCalibrationRecord
            {
                Model = model.Length > 0 ? model : _lg?.Session?.ModelName ?? "",
                PictureMode = _wizardTv?.PictureMode ?? _lg?.CalibrationPictureMode ?? "",
                Signal = "dv",
                Kind = "dv_config",
                DvConfig = measurements,
                Peak = measurements.WhiteLuminance,
                Note = note,
            });
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            // History is best effort; the TV already holds the configuration.
        }
    }

    /// <summary>Shadow Fix on the Tone Map panel: reloads the newest saved HDR10 calibration of the picture mode and trims it.</summary>
    [RelayCommand]
    private async Task ShadowFixAsync()
    {
        if (Signal != SignalMode.Hdr10)
        {
            SetAutoCalStatus("The shadow fix requires HDR10 signal mode", true);
            return;
        }
        if (_shadowCts is { } running)
        {
            running.Cancel();
            return;
        }
        if (AutoCalBlocker() is { } blocked)
        {
            SetAutoCalStatus(blocked == "No meter detected" ? "Connect a meter before running the shadow fix" : blocked, true);
            return;
        }
        string mode;
        try
        {
            _wizardTv = await _lg!.GetStatusAsync();
            mode = _wizardTv.PictureMode;
        }
        catch (Exception error)
        {
            SetAutoCalStatus("The TV did not answer: " + error.Message, true);
            return;
        }
        var saved = LgArchive?.Latest(mode, "hdr10");
        if (saved?.Dpg is not { } dpg)
        {
            SetAutoCalStatus($"No saved HDR tone curve was found for picture mode {mode}. Run a greyscale or Full Auto Cal on it first.", true);
            return;
        }
        var lut = LgArchive?.Latest3dLut(mode, "hdr10");
        if (lut is null)
        {
            SetAutoCalStatus($"No saved HDR 3D LUT was found for picture mode {mode}. Run a 3D LUT or Full Auto Cal on it first.", true);
            return;
        }
        // As the reference: the peak of a tone map uploaded in this session on this picture mode wins over the saved one.
        var peak = _toneMapUpload is { Peak: > 0 } uploaded && uploaded.PictureMode.Length > 0 && uploaded.PictureMode == mode
            ? uploaded.Peak
            : saved.Peak > 0 ? saved.Peak : 0;
        _shadowPending = (dpg, peak, lut);
        ShadowConfirmText = $"Run the Tone Mapping Shadow Fix on {(mode.Length > 0 ? mode : "the current picture mode")}?\n\nIt reloads the 3D LUT and tone curve saved by the last calibration of this picture mode, measures the 5 to 65% greys, trims the tone curve and saves the result to the TV.\n\nIt takes about 5 to 10 minutes. Keep the meter on the screen.";
        ShadowConfirmOpen = true;
    }

    private (int[] Dpg, double Peak, ushort[] Lut)? _shadowPending;

    [ObservableProperty]
    public partial bool ShadowConfirmOpen { get; set; }

    [ObservableProperty]
    public partial string ShadowConfirmText { get; set; } = "";

    [RelayCommand]
    private void ShadowConfirmCancel()
    {
        ShadowConfirmOpen = false;
        _shadowPending = null;
    }

    /// <summary>Run on the confirm modal: the standalone Shadow Fix.</summary>
    [RelayCommand]
    private async Task ShadowConfirmRunAsync()
    {
        ShadowConfirmOpen = false;
        if (_shadowPending is not { } pending) return;
        _shadowPending = null;
        var (dpg, peak, lut) = pending;
        IsBusy = true;
        _shadowCts = new CancellationTokenSource();
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, () => _shadowCts?.Cancel());
        SetAutoCalStatus("Starting the shadow fix...");
        var observerProblem = await HoldStandardObserverAsync();
        try
        {
            if (observerProblem is not null)
            {
                SetAutoCalStatus(observerProblem, true);
                return;
            }
            if (!(peak > 0))
            {
                SetAutoCalStatus("The peak of this calibration is not saved. Short white flash to measure it...");
                if (AutoCalBlocker() is null) peak = await MeasureHdrPeakAsync();
                if (!(peak > 0))
                {
                    SetAutoCalStatus("Peak measurement failed. Check meter placement and try again.", true);
                    return;
                }
            }
            SetAutoCalStatus("Shadow fix running: measuring and trimming the tone curve. Keep the meter on the screen.");
            var (ok, message) = await ShadowFixCoreAsync(dpg, peak, lut, false, _shadowCts.Token, reload: true);
            SetAutoCalStatus(ok ? "Shadow fix complete. " + message : message.StartsWith("Shadow fix", StringComparison.Ordinal) ? message : "Shadow fix failed: " + message, !ok);
        }
        finally
        {
            if (_lg is not null) await _lg.RestoreGamutAsync(SignalToken);
            if (observerProblem is null) await ReleaseStandardObserverAsync();
            _shadowCts.Dispose();
            _shadowCts = null;
            IsBusy = false;
        }
    }
}
