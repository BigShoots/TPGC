using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Automation;
using Tpgc.Calibration.Reports;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Display;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

// Runs the steps of an automation batch with the same code the Auto Cal wizard and the report
// series use, so a job and a calibration by hand give the same result.
public partial class CalibrationPageViewModel : IAutomationHost
{
    /// <summary>A batch is using this page: the charts follow it and the controls are locked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WizardOverlayVisible), nameof(PageUnlocked))]
    public partial bool AutomationActive { get; set; }

    public bool PageUnlocked => !AutomationActive;

    /// <summary>Stop was pressed on this page while a batch runs.</summary>
    public Action? AutomationStopRequested { get; set; }

    /// <summary>Shows the Automation page.</summary>
    public Action? OpenAutomation { get; set; }

    /// <summary>Where a run keeps its files.</summary>
    public Func<string, string>? AutomationRunFolder { get; set; }

    [RelayCommand]
    private void ViewAutomation() => OpenAutomation?.Invoke();

    /// <summary>Auto Cal needs an LG TV.</summary>
    public bool AutoCalAvailable => DemoAutoCal || _lg?.IsConnected == true;

    /// <summary>The TV was connected or lost: Auto Cal comes or goes with it.</summary>
    public void RefreshAutoCalAvailability()
    {
        if (!AutoCalAvailable && IsAutoCalTab) SeriesTab = 0;
        OnPropertyChanged(nameof(AutoCalAvailable));
    }

    /// <summary>The mode an Auto Cal is writing to, for TVs that cannot report it. Empty when none is running.</summary>
    internal string RunningAutoCalMode(string signal) =>
        (AutomationActive || WizardIsRunning) && signal == SignalToken && TvModeReportable() == false ? _wizardTv?.PictureMode ?? "" : "";

    private sealed record MeasurementSetup(string? Type, string? Correction, int Window, int Apl, bool Insertion, bool TimeInsert,
        double SecondsSdr, double SecondsHdr, double Duration, double Level, int Settle);

    private sealed record TargetSetup(string? Signal, string? Eotf, string? Gamut, string? White, bool CustomWhite, double? X, double? Y,
        int Tab, string? Grey, string? Color);

    private (string Type, string Profile)? _openedCorrection;
    private MeasurementSetup? _userMeasurement;
    private TargetSetup? _userTargets;
    private PGeneratorConfig? _userOutput;
    private LgTvStatus? _userTv;
    private bool _panelProtectionOff;

    // ---- Checks ----

    Task IAutomationHost.CaptureAsync(CancellationToken ct) => CaptureUserStateAsync(ct);

    private async Task CaptureUserStateAsync(CancellationToken ct)
    {
        _userMeasurement = new(SelectedDisplayType?.Key, SelectedCorrection?.Key, _settings.PatchWindowPercent, _settings.PatchAplPreset, _settings.PatternInsertion,
            _settings.TimeInsertEnabled, _settings.TimeInsertSecondsSdr, _settings.TimeInsertSecondsHdr, _settings.TimeInsertDurationSeconds, _settings.TimeInsertLevel, _settings.SettleMilliseconds);
        _userTargets = new(SelectedSignal?.Key, SelectedEotf?.Key, SelectedGamut?.Key, WhiteSource?.Key, CustomWhiteEnabled, CustomWhiteX, CustomWhiteY,
            SeriesTab, SelectedGreyscale?.Key, SelectedColor?.Key);
        (_userOutput, _userTv, _panelProtectionOff) = (null, null, false);
        AutomationActive = true;
        // What cannot be read now cannot be put back later; the equipment check reports why.
        try
        {
            if (_generators.Current is PGeneratorRemoteGenerator { IsConnected: true } device) _userOutput = await device.GetConfigAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            StartupLog.Failure("Automation could not read the generator's output", error);
        }
        try
        {
            if (_lg?.IsConnected == true) _userTv = await _lg.GetStatusAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            StartupLog.Failure("Automation could not read the TV's picture mode", error);
        }
    }

    Task<IReadOnlyList<AutomationCheck>> IAutomationHost.CheckEquipmentAsync(CancellationToken ct)
    {
        var checks = new List<AutomationCheck>();
        void Check(string name, string? problem, string ok) =>
            checks.Add(new(name, problem is null ? AutomationCheckLevel.Ok : AutomationCheckLevel.Error, problem ?? ok));
        Check("LG TV", AutoCalAvailable ? null : AutoCalTvConnectionHint, $"{_lg?.Session?.ModelName ?? "Demo TV"} is connected.");
        Check("Meter", _meters.Current is null ? "Connect a meter on the Calibration tab first."
            : _meters.CurrentChoice?.IsSimulated == true && !DemoAutoCal ? SimulatedAutoCal : null, $"{_meters.CurrentChoice?.Label ?? "The meter"} is ready.");
        Check("Pattern generator", _generators.Current is null ? "Start a pattern generator in Devices, Pattern Generator first." : null,
            $"{_generators.Current?.Info.DisplayName} is ready.");
        if (IsBusy) Check("Calibration", "Another measurement is running. Wait for it to finish or stop it.", "");
        if (_lg?.CalibrationModeActive == true) Check("Calibration mode", "The TV is still in calibration mode. End it in Devices, LG TV first.", "");
        if (_generators.Current is not (null or PGeneratorRemoteGenerator) && !DemoAutoCal)
            checks.Add(new("Signal switching", AutomationCheckLevel.Note, "This pattern generator cannot switch between SDR, HDR and Dolby Vision. Every job has to use the signal the TV is showing now."));
        return Task.FromResult<IReadOnlyList<AutomationCheck>>(checks);
    }

    async Task<IReadOnlyList<AutomationCheck>> IAutomationHost.CheckJobAsync(AutomationJob job, CancellationToken ct)
    {
        var checks = new List<AutomationCheck>();
        if (AutomationProblem(job) is { } problem)
        {
            checks.Add(new("Job settings", AutomationCheckLevel.Error, $"{job.Name}: {problem}"));
            return checks;
        }
        try
        {
            var warning = await SelectForJobAsync(job, ct);
            checks.Add(new("Signal and picture mode", warning is null ? AutomationCheckLevel.Ok : AutomationCheckLevel.Warning,
                warning ?? $"The TV is in {job.SignalLabel}, {AutomationModeLabel(job)}.", Requested: AutomationModeLabel(job)));
            if (DemoAutoCal) return checks;
            var snapshot = await _lg!.ReadDisplayControlsAsync(AutomationScope(job), ct);
            foreach (var (key, value) in job.Settings)
                if (SettingCell(snapshot, key) is not { Supported: true })
                    checks.Add(new(SettingLabel(key), AutomationCheckLevel.Note, $"{SettingLabel(key)} cannot be set on this TV in this mode. Check that it is “{value}” in the TV menu.", Requested: value));
            if (job.AutoCal && !snapshot.PanelLight.Writable)
                checks.Add(new(snapshot.PanelLight.Label, job.PanelToTarget ? AutomationCheckLevel.Error : AutomationCheckLevel.Warning,
                    job.PanelToTarget ? $"{job.Name}: the TV does not let its panel light be set, so a target luminance cannot be reached. Use a fixed brightness."
                        : $"The panel light cannot be set on this TV. Set it to {job.PanelValue} in the TV menu."));
            if (job.PanelProtectionOff && _lg.Session!.Capabilities.PanelProtectionSupport() != LgSupport.Supported)
                checks.Add(new("Panel protection", AutomationCheckLevel.Note, "Panel protection cannot be switched off on this TV. The job runs with it on."));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            checks.Add(new("Signal and picture mode", AutomationCheckLevel.Error, $"{job.Name}: {error.Message}"));
        }
        return checks;
    }

    // What can be told without touching the TV.
    private string? AutomationProblem(AutomationJob job)
    {
        if (job.DisplayType.Length > 0 && DisplayTypeChoices.All(c => c.Key != job.DisplayType)) return "its display type is not in the list any more. Choose another one.";
        if (job.MeterProfile.Length > 0 && !CorrectionChoices.Any(c => c.Key == job.MeterProfile && c.Enabled)) return "its meter profile is missing or does not fit this meter. Choose another one.";
        if (job.AutoCal && !CalibratableMode.IsMatch(job.PictureMode)) return $"{AutomationModeLabel(job)} cannot take calibration data. Choose another picture mode or clear AutoCal.";
        if (job.AutoCal && job.Mode == SignalMode.Hdr10 && LutChoices(true).All(c => c.Key != job.Lut)) return "HDR10 takes the matrix 3D LUT only. Choose one of the matrix builders.";
        if (job.AutoCal && job.Signal != "dv" && job.Lut == "lattice" && FullLatticeSeries?.Invoke().All(c => c.Key != job.Lattice) == true) return "its lattice series does not exist any more.";
        if (DemoAutoCal || _lg?.IsConnected != true) return null;
        var modes = _lg.PictureModeOptions(job.Signal, "");
        return modes.Count > 0 && modes.All(m => !string.Equals(m.Value, job.PictureMode, StringComparison.OrdinalIgnoreCase))
            ? $"this TV has no picture mode “{job.PictureMode}” with {job.SignalLabel}. Choose another one." : null;
    }

    private string AutomationModeLabel(AutomationJob job) => _lg?.PictureModeLabel(job.PictureMode, job.Signal) ?? job.PictureMode;

    // ---- Steps ----

    async Task<AutomationStageResult> IAutomationHost.RunAsync(AutomationStage stage, AutomationRunJob record, string runId, IProgress<AutomationProgress> progress, CancellationToken ct)
    {
        if (!AutoCalAvailable) throw new AutomationException("The LG TV is not connected. Connect it in Devices, LG TV, then resume.");
        if (_meters.Current is null) throw new AutomationException("The meter is not connected. Connect it, then resume.");
        var job = record.Job;
        switch (stage)
        {
            case AutomationStage.Select:
                ClearAutoCalChartSeries();
                var warning = await SelectForJobAsync(job, ct);
                // Readings from before this job would be judged against its targets.
                ForgetPlottedRuns(job.Mode);
                EmptyCharts();
                return new() { Message = $"{job.SignalLabel} · {AutomationModeLabel(job)} selected", Warnings = warning is null ? [] : [warning] };
            case AutomationStage.Settings:
                await PrepareMeterAsync(job);
                var protection = await SwitchPanelProtectionOffAsync(job);
                var applied = await ApplySettingsAsync(job, ct);
                return applied with { Warnings = [.. protection, .. applied.Warnings] };
            case AutomationStage.Before:
                return new() { Results = await MeasureForJobAsync(record, runId, true, progress, ct), Message = "Before readings saved" };
            case AutomationStage.Reset:
                return await ResetForJobAsync(job, progress, ct);
            case AutomationStage.PanelLight:
                return await SetPanelLightAsync(job, progress, ct);
            case AutomationStage.Calibrate:
                return await CalibrateForJobAsync(record, progress, ct);
            case AutomationStage.ApplyAll:
                if (DemoAutoCal) return new() { Message = "Applied picture settings to all inputs (demo)" };
                var all = await _lg!.ApplyToAllInputsAsync(ct);
                if (!all.Ok) throw new AutomationException(all.Message.Length > 0 ? all.Message : "The TV did not accept Apply to All Inputs.");
                return new() { Message = all.Message.Length > 0 ? all.Message : "Applied picture settings to all inputs" };
            case AutomationStage.After:
                return new() { Results = await MeasureForJobAsync(record, runId, false, progress, ct), Message = "After readings saved" };
            default:
                await SaveJobReportAsync(record, runId);
                return new();
        }
    }

    private LgPictureScope AutomationScope(AutomationJob job) => new() { TvInput = _wizardTv?.InputKey ?? "", PictureMode = job.PictureMode, SignalMode = job.Signal };

    // Puts the generator, the page and the TV on this job's signal and mode. Returns a warning when the TV cannot confirm the mode.
    private async Task<string?> SelectForJobAsync(AutomationJob job, CancellationToken ct)
    {
        _fullPreSnapshots.Clear();
        _fullPostSnapshots.Clear();
        if (DemoAutoCal)
        {
            ShowJobTargets(job);
            _wizardTv = new LgTvStatus("OLED65C2", "Demo TV", "", job.PictureMode, job.Signal, "HDMI 1", "hdmi1");
            _wizardOutput = null;
            await Task.Delay(300, ct);
            return null;
        }
        bool switched = false;
        if (_generators.Current is PGeneratorRemoteGenerator device)
        {
            if (!device.IsConnected) throw new AutomationException("The PGenerator is not connected. Connect it in Devices, Pattern Generator, then resume.");
            var output = await device.GetConfigAsync(ct);
            var (format, range) = (job.ColorFormat switch { "rgb" => PGeneratorColorFormat.Rgb, "ycc422" => PGeneratorColorFormat.YCbCr422, _ => PGeneratorColorFormat.YCbCr444 },
                job.FullRange ? SignalRange.Full : SignalRange.Limited);
            // The PGenerator picks the format of its Dolby Vision output from the transport it is set to.
            bool dv = job.Mode == SignalMode.DolbyVision;
            var change = new PGeneratorConfigChange
            {
                Signal = output.Signal != job.Mode ? job.Mode : null,
                ColorFormat = !dv && output.ColorFormat != format ? format : null,
                Range = !dv && output.Range != range ? range : null,
                BitDepth = !dv && output.BitDepth != job.BitDepth ? job.BitDepth : null,
            };
            if (change != new PGeneratorConfigChange())
            {
                output = await device.SetConfigAsync(change, ct);
                switched = true;
            }
            _wizardOutput = output;
        }
        else _wizardOutput = null;
        ShowJobTargets(job);
        if (switched) await Task.Delay(TimeSpan.FromSeconds(job.SettleSeconds), ct);
        await WaitForTvSignalAsync(job, ct);

        var tv = await _lg!.GetStatusAsync(ct);
        var selection = await _lg.SelectPictureModeAsync(job.PictureMode, job.Signal, tv.InputKey, ct);
        if (selection is { Verified: false, Switched: false })
            throw new AutomationException(selection.Message.Length > 0 ? selection.Message : $"The TV did not switch to {AutomationModeLabel(job)}.");
        // The switch resets the TV's HDMI link, which can leave the renderer showing the old frame.
        if (selection.Verified && selection.Route != "already-active" && !string.Equals(selection.Before, selection.After, StringComparison.Ordinal)
            && _generators.Current is PGeneratorRemoteGenerator renderer)
        {
            await renderer.RestartRendererAsync(ct);
            await Task.Delay(TimeSpan.FromSeconds(job.SettleSeconds), ct);
        }
        _wizardTv = tv with { PictureMode = job.PictureMode, Signal = job.Signal == "hlg" ? "hdr10" : job.Signal };
        return selection.Verified ? null : $"This TV cannot report its picture mode. It was told to switch to {AutomationModeLabel(job)}; check that the TV shows it.";
    }

    private async Task WaitForTvSignalAsync(AutomationJob job, CancellationToken ct)
    {
        if (TvModeReportable() == false) return;
        for (int waited = 0; ; waited += 2)
        {
            var mode = await _lg!.Client!.GetCurrentPictureModeAsync(ct);
            // A TV that says nothing cannot be waited for.
            if (mode.Length == 0 || LgPictureModes.SignalCompatible(mode, job.Signal)) return;
            if (waited >= 35 || _generators.Current is not PGeneratorRemoteGenerator)
                throw new AutomationException(_generators.Current is PGeneratorRemoteGenerator
                    ? $"The TV did not change to {job.SignalLabel} within 35 seconds. Check the HDMI input, then resume."
                    : $"The TV is not showing {job.SignalLabel}, and this pattern generator cannot switch it. Change the signal at the source, then resume.");
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }

    private void ShowJobTargets(AutomationJob job)
    {
        SelectedSignal = SignalChoices.First(c => c.Key == job.Signal);
        if (EotfChoices.FirstOrDefault(c => c.Key == job.Gamma) is { } eotf) SelectedEotf = eotf;
        if (GamutChoices.FirstOrDefault(c => c.Key == job.Gamut) is { } gamut) SelectedGamut = gamut;
        SetWhiteTarget(job.White, true, job.WhiteX, job.WhiteY);
    }

    private void SetWhiteTarget(string? source, bool custom, double? x, double? y)
    {
        (_loadingWhite, _loadingTargets) = (true, true);
        try
        {
            WhiteSource = WhiteSources.FirstOrDefault(c => c.Key == source) ?? WhiteSources[^1];
            _settings.WhiteSource = WhiteSource.Key;
            (CustomWhiteX, CustomWhiteY, CustomWhiteEnabled, WhiteError) = (x, y, custom, "");
        }
        finally
        {
            (_loadingWhite, _loadingTargets) = (false, false);
        }
        TargetsChanged(true);
    }

    // The display type, meter profile, window and delays of the job. The meter restarts only when its profile changed.
    private async Task PrepareMeterAsync(AutomationJob job)
    {
        if (job.DisplayType.Length > 0 && SelectedDisplayType?.Key != job.DisplayType) SelectedDisplayType = DisplayTypeChoices.First(c => c.Key == job.DisplayType);
        if (job.DisplayType.Length > 0 && SelectedCorrection?.Key != job.MeterProfile) SelectedCorrection = CorrectionChoices.First(c => c.Key == job.MeterProfile);
        ApplyDisplayTypeProfile(job.PatchWindow);
        SettleMilliseconds = _settings.SettleMilliseconds = job.DelayMs;
        SaveSettingsQuietly();
        await ReopenForCorrectionAsync();
        // One observer hold for the whole batch, so a spectrometer is set up once.
        if (!DemoAutoCal && await HoldWizardObserverAsync() is { } problem) throw new AutomationException(problem);
    }

    private async Task ReopenForCorrectionAsync()
    {
        if (_openedCorrection is null || _openedCorrection == (SelectedDisplayType?.Key ?? DefaultDisplayType, SelectedCorrection?.Key ?? "") || _meters.CurrentChoice is not { } choice) return;
        if (_wizardObserverHeld)
        {
            _wizardObserverHeld = false;
            await ReleaseStandardObserverAsync();
        }
        await OpenMeterAsync(choice, reopening: true);
        if (_meters.Current is null) throw new AutomationException("The meter did not start with this job's profile: " + ErrorText);
    }

    private async Task<IReadOnlyList<string>> SwitchPanelProtectionOffAsync(AutomationJob job)
    {
        if (!job.PanelProtectionOff || _panelProtectionOff || DemoAutoCal || _lg!.Session!.Capabilities.PanelProtectionSupport() != LgSupport.Supported) return [];
        // Set first: a request that fails half way still has to be undone.
        _panelProtectionOff = true;
        var results = await _lg.RunAsync("Switching off LG panel protection", c => c.SetPanelProtectionAsync(false));
        return results.All(r => r.Dispatched) ? [] : ["The TV did not accept switching off all of its panel protection. Long patches may dim."];
    }

    // ---- TV settings ----

    private static string SettingLabel(string key) => LgDisplayControls.Items.FirstOrDefault(i => i.Key == key)?.Label ?? key;

    private static LgDisplayControlCell? SettingCell(LgDisplayControlSnapshot snapshot, string key) =>
        LgDisplayControls.Build(snapshot.Values, snapshot.Contracts, snapshot.PanelLight, snapshot.UnsupportedKeys).FirstOrDefault(c => c.Key == key);

    private static bool SameSetting(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && Math.Abs(x - y) < 0.01);

    private async Task<AutomationStageResult> ApplySettingsAsync(AutomationJob job, CancellationToken ct)
    {
        if (DemoAutoCal)
        {
            await Task.Delay(500, ct);
            return new() { Checks = [.. job.Settings.Select(s => new AutomationCheck(SettingLabel(s.Key), AutomationCheckLevel.Ok, $"{SettingLabel(s.Key)} is {s.Value}", Requested: s.Value, Reported: s.Value))] };
        }
        var checks = await WriteSettingsAsync(AutomationScope(job), job.Settings, job.PanelToTarget ? null : job.PanelValue, ct);
        int set = checks.Count(c => c.Level == AutomationCheckLevel.Ok);
        return new()
        {
            Message = $"{set} of {checks.Count} TV settings confirmed", Checks = checks,
            Warnings = [.. checks.Where(c => c.Level == AutomationCheckLevel.Warning).Select(c => $"{c.Name}: {c.Message}")],
        };
    }

    /// <summary>Writes picture settings one by one, reads each back, and says what the TV did with it.</summary>
    private async Task<List<AutomationCheck>> WriteSettingsAsync(LgPictureScope scope, IEnumerable<KeyValuePair<string, string>> settings, int? panelLight, CancellationToken ct)
    {
        var snapshot = await _lg!.ReadDisplayControlsAsync(scope, ct);
        var checks = new List<AutomationCheck>();
        // Energy saving dims the panel and locks other controls, so it goes first. The panel light goes last.
        var wanted = settings.Select(s => (s.Key, s.Value)).OrderBy(s => s.Key == "energySaving" ? 0 : 1).ToList();
        if (snapshot.PanelLight.Writable && panelLight is { } light) wanted.Add((snapshot.PanelLight.WireKey, light.ToString(CultureInfo.InvariantCulture)));
        foreach (var (key, value) in wanted)
        {
            ct.ThrowIfCancellationRequested();
            var cell = SettingCell(snapshot, key);
            var label = key == snapshot.PanelLight.WireKey ? snapshot.PanelLight.Label : SettingLabel(key);
            if (cell is not { Supported: true })
            {
                checks.Add(new(label, AutomationCheckLevel.Note, $"Not controllable on this TV in this mode. Check that it is “{value}” in the TV menu.", Requested: value));
                continue;
            }
            if (SameSetting(cell.DisplayValue, value))
            {
                checks.Add(new(label, AutomationCheckLevel.Ok, "Already set", Requested: value, Reported: cell.DisplayValue));
                continue;
            }
            var write = await _lg.WriteDisplayControlAsync(label, key, LgDisplayControls.ValueToSend(cell, value), snapshot.Contracts.GetValueOrDefault(key), scope, cell.Value, ct);
            var reported = write.Readback is { } read ? LgDisplayControls.CurrentValue(key, new JsonObject { [key] = read.DeepClone() })?.ToString() ?? "" : "";
            checks.Add(write.Verified ? new(label, AutomationCheckLevel.Ok, "Set and read back", Requested: value, Reported: reported)
                : write.Accepted && reported.Length == 0 ? new(label, AutomationCheckLevel.Warning, "Sent, but the TV did not report it back. Check it in the TV menu.", Requested: value)
                : new(label, AutomationCheckLevel.Warning, $"The TV kept “{(reported.Length > 0 ? reported : cell.DisplayValue)}”. Set it to “{value}” in the TV menu.", Requested: value, Reported: reported.Length > 0 ? reported : cell.DisplayValue));
        }
        return checks;
    }

    // ---- Calibration ----

    private async Task<AutomationStageResult> ResetForJobAsync(AutomationJob job, IProgress<AutomationProgress> progress, CancellationToken ct)
    {
        _wizardFull = true;
        // The job writes its own settings after the reset.
        _wizardSkipStartSettings = true;
        WizardGamma = job.Gamma is "2.2" or "srgb" ? job.Gamma : "bt1886";
        WizardResetDone = false;
        _calibrationLogId = Guid.NewGuid().ToString("N")[..10];
        using (Follow(progress, () => new(WizardStatus), nameof(WizardStatus))) await WizardResetAsync();
        if (!WizardResetDone) throw new AutomationException(WizardStatus);
        ct.ThrowIfCancellationRequested();
        var applied = await ApplySettingsAsync(job, ct);
        return applied with { Message = "Calibration reset. " + applied.Message };
    }

    private async Task<AutomationStageResult> SetPanelLightAsync(AutomationJob job, IProgress<AutomationProgress> progress, CancellationToken ct)
    {
        if (job.Mode != SignalMode.Sdr)
        {
            _wizardSetupY = 0;
            return new() { Message = $"Panel light at {job.PanelValue}. The calibrated 100% point sets the peak." };
        }
        await LoadPanelLightAsync();
        async Task SetAsync(int level)
        {
            if (DemoAutoCal || !WizardPanelLightAvailable || _panelLightKey.Length == 0)
            {
                _loadingPanelLight = true;
                WizardPanelLight = level;
                _loadingPanelLight = false;
                return;
            }
            var write = await _lg!.WriteDisplayControlAsync(WizardPanelLightLabel, _panelLightKey, JsonValue.Create(level), null, AutomationScope(job), null, ct);
            if (!write.Accepted) throw new AutomationException($"The TV refused {WizardPanelLightLabel} {level}.");
            await Task.Delay(1500, ct);
        }
        async Task<double> ReadWhiteAsync()
        {
            await _generators.ShowPatchAsync(GreyPatch(WizardWhiteStep(), WizardGreyOptions()), ct);
            await Task.Delay(Math.Max(1000, job.DelayMs), ct);
            var reading = await _meters.Current!.ReadAsync(ct);
            Show(reading);
            return reading.Y > 0 ? reading.Y : throw new AutomationException("The meter read no light from 100% white. Check that it is on the screen, then resume.");
        }
        IsBusy = true;
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, WizardStop);
        try
        {
            int level = job.PanelToTarget ? (int)Math.Round(WizardPanelLight) : job.PanelValue;
            if (!job.PanelToTarget) await SetAsync(level);
            var reads = new List<(int Level, double Y)> { (level, await ReadWhiteAsync()) };
            while (job.PanelToTarget && reads.Count < 10 && AutomationPanelLight.Next(reads, job.PanelTarget) is { } next)
            {
                progress.Report(new(string.Create(CultureInfo.InvariantCulture, $"100% white is {reads[^1].Y:0.0} cd/m². Trying {WizardPanelLightLabel} {next}"), reads.Count, 10, "tries"));
                await SetAsync(next);
                reads.Add((next, await ReadWhiteAsync()));
            }
            var best = job.PanelToTarget ? AutomationPanelLight.Best(reads, job.PanelTarget) : reads[0];
            if (best != reads[^1])
            {
                await SetAsync(best.Level);
                best = (best.Level, await ReadWhiteAsync());
            }
            _wizardSetupY = Math.Clamp(best.Y, 10, 10000);
            var text = string.Create(CultureInfo.InvariantCulture, $"100% white is {best.Y:0.0} cd/m² at {WizardPanelLightLabel} {best.Level}");
            bool missed = job.PanelToTarget && Math.Abs(best.Y - job.PanelTarget) > job.PanelTarget * 0.03;
            return new() { Message = text, Warnings = missed ? [string.Create(CultureInfo.InvariantCulture, $"{text}, which is as close to {job.PanelTarget:0.#} cd/m² as this TV gets.")] : [] };
        }
        finally
        {
            IsBusy = false;
            await ClearPanelQuietlyAsync();
        }
    }

    private async Task<AutomationStageResult> CalibrateForJobAsync(AutomationRunJob record, IProgress<AutomationProgress> progress, CancellationToken ct)
    {
        var job = record.Job;
        FullProfilingChoices = LutChoices(job.Mode == SignalMode.Hdr10);
        FullProfiling = FullProfilingChoices.FirstOrDefault(c => c.Key == job.Lut) ?? FullProfilingChoices[0];
        FullLattice = job.Lut == "lattice" ? FullLatticeSeries?.Invoke().FirstOrDefault(c => c.Key == job.Lattice) : null;
        (FullDarkDetail, FullShadowFix, FullTuneAfter) = (job.DarkDetail, job.RunsShadowFix, job.TuneAfter);
        (WizardTargetDe, _wizardFull, _wizardResult) = (job.TargetDeltaE, true, null);
        (FullResultsOpen, FullRetryOpen, WizardRetryOffered) = (false, false, false);
        WizardResultSummary = "";
        try
        {
            using (Follow(progress, () => new($"{WizardTitle}: {WizardStatus}", (int)WizardProgress, 100, "%"), nameof(WizardStatus), nameof(WizardProgress)))
            using (ct.Register(() => _wizardCts?.Cancel()))
            {
                GreyWizardOpen = true;
                await WizardStartAsync();
                ct.ThrowIfCancellationRequested();
                // The LUT was solved but the TV did not confirm it: send the same one once more.
                if (FullRetryOpen) await FullRetryUploadAsync();
            }
            if (_wizardResult is { Completed: true } grey)
            {
                record.Lut1d = true;
                record.Peak = Math.Round(grey.WhiteReference, 1);
                var points = grey.Anchors.Where(a => !a.Skipped && !a.Step.IsPeak && double.IsFinite(a.DeltaE)).ToList();
                record.GreyDeltaE = points.Count > 0 ? Math.Round(points.Average(a => a.DeltaE), 2) : null;
            }
            if (!FullResultsOpen) throw new AutomationException(FullRetryOpen ? "The TV did not confirm the 3D LUT: " + FullRetryDetail : WizardResultSummary.Length > 0 ? CalibrationSummary() : WizardStatus);
            record.Lut3d = job.Mode != SignalMode.DolbyVision;
            record.Summary = CalibrationSummary();
            // The run goes on after these, so they would be missed in a finished message.
            var warnings = Regex.Split(record.Summary, @"(?<=\.)\s+").Where(s => Regex.IsMatch(s, @"\b(failed|skipped|not (uploaded|accepted|verified|confirmed?)|did not|could not)\b", RegexOptions.IgnoreCase)).ToList();
            return new() { Message = $"Calibrated in {FullDurationText.Replace("Total calibration time: ", "")}", Warnings = warnings };
        }
        finally
        {
            GreyWizardOpen = false;
            WizardPhase = "";
            _wizardFull = false;
            (FullResultsOpen, FullRetryOpen, _fullRetryPayload) = (false, false, null);
        }
    }

    // The wizard's own text also points at its buttons.
    private string CalibrationSummary() => Regex.Replace(WizardResultSummary, @"\s*Click Generate Post-Cal Report[^\n]*", "").Trim();

    // ---- Readings ----

    private async Task<IReadOnlyList<AutomationSeriesResult>> MeasureForJobAsync(AutomationRunJob record, string runId, bool before, IProgress<AutomationProgress> progress, CancellationToken ct)
    {
        var job = record.Job;
        var keys = before ? job.BeforeSeries : job.AfterSeries;
        var results = new List<AutomationSeriesResult>();
        int done = 0;
        bool ok;
        using (Follow(progress, () => new(IsRunningSeries && ProgressText.Length > 0 ? $"{AutoCalStatus} · {ProgressText}" : AutoCalStatus, 100 * done + (IsRunningSeries ? (int)ProgressPercent : 0), 100 * keys.Count, "%"),
            nameof(AutoCalStatus), nameof(ProgressText)))
        using (ct.Register(() => { _fullStopRequested = true; _run?.Cancel(); }))
        {
            ok = await MeasureReportSeriesAsync(before ? "Pre-Cal" : "Post-Cal", before ? _fullPreSnapshots : _fullPostSnapshots, only: keys, measured: (key, _, snapshot) =>
            {
                done++;
                results.Add(SeriesFigures(key, before) with { Charts = SaveCharts(runId, record, before, key, snapshot) });
            });
        }
        ct.ThrowIfCancellationRequested();
        _fullStopRequested = false;
        await ClearPanelQuietlyAsync();
        return ok ? results : throw new AutomationException(ErrorText.Length > 0 ? ErrorText : AutoCalStatus.Length > 0 ? AutoCalStatus : "The readings did not finish.");
    }

    // Greys are scored with the page's formula, colours always in ΔE 2000.
    private AutomationSeriesResult SeriesFigures(string key, bool before)
    {
        static double? Round(double? v) => v is { } d && double.IsFinite(d) ? Math.Round(d, 2) : null;
        if (key == "21")
        {
            var worst = _greyReport?.Points.Where(p => p.StimulusPercent > 0 && p.DeltaE is not null).MaxBy(p => p.DeltaE);
            return new(key, "Greyscale 21pt", before, Round(_greyReport?.AverageDeltaE), Round(_greyReport?.MaxDeltaE), worst is null ? null : string.Create(CultureInfo.InvariantCulture, $"{worst.StimulusPercent:0.#}%"),
                _currentRunId, Round(_greyReport?.WhiteLuminance), _greyReport?.BlackLuminance, (_greyReport?.DeltaEName ?? "ΔE ITP") + (GreyRefIncludesGamma ? "" : " without luminance"));
        }
        var report = ColorAnalysis.Analyze(_colorReadings, _runSignal != SignalMode.Sdr, options: ColorOptions() with { Formula = DeltaEFormula.De2000 });
        return new(key, key == "sat" ? "Sat Sweep" : "ColorChecker", before, Round(report.AverageDeltaE), Round(report.MaxDeltaE), report.Points.Where(p => p.DeltaE is not null).MaxBy(p => p.DeltaE)?.Name,
            _currentRunId, Formula: report.DeltaEName + (report.Options.IncludeLuminance ? " with luminance" : ""));
    }

    private List<AutomationChart>? SaveCharts(string runId, AutomationRunJob record, bool before, string key, ReportSnapshot snapshot)
    {
        if (AutomationRunFolder is not { } folder || RenderReportCharts is not { } render) return null;
        try
        {
            var directory = Directory.CreateDirectory(folder(runId)).FullName;
            var charts = new List<AutomationChart>();
            foreach (var image in render(snapshot))
            {
                var file = $"{record.Job.Id}-{(before ? "before" : "after")}-{key}-{charts.Count + 1}.png";
                File.WriteAllBytes(Path.Combine(directory, file), image.Png);
                charts.Add(new(file, image.Title));
            }
            return charts;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupLog.Failure("Automation charts could not be saved", error);
            return null;
        }
    }

    private async Task SaveJobReportAsync(AutomationRunJob record, string runId)
    {
        if (AutomationRunFolder is not { } folder || RenderReportCharts is not { } render || _fullPreSnapshots.Count + _fullPostSnapshots.Count == 0) return;
        var sections = _fullPreSnapshots.Concat(_fullPostSnapshots).Select(s => Section(s, render(s))).ToList();
        if (record.Summary.Length > 0) sections.Insert(_fullPreSnapshots.Count, Notice("Calibration", record.Summary));
        var file = record.Job.Id + "-report.html";
        Directory.CreateDirectory(folder(runId));
        await File.WriteAllTextAsync(Path.Combine(folder(runId), file), HtmlReport.Write("TPGC · " + record.Job.Name, $"TPGC · {_meters.CurrentChoice?.Label ?? "meter"}", DateTime.Now, sections));
        record.Report = file;
    }

    // Reports the page's own status while a step runs.
    private Following Follow(IProgress<AutomationProgress> progress, Func<AutomationProgress> read, params string[] properties)
    {
        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (properties.Contains(e.PropertyName) && read() is { Message.Length: > 0 } now) progress.Report(now);
        }
        PropertyChanged += Changed;
        return new(() => PropertyChanged -= Changed);
    }

    private sealed class Following(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    // ---- Afterwards ----

    async Task<string> IAutomationHost.RestoreAsync(bool keepLast, CancellationToken ct)
    {
        var problems = new List<string>();
        async Task Try(string what, Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) { problems.Add($"{what}: {error.Message}"); }
        }

        await ClearPanelQuietlyAsync();
        if (_lg?.CalibrationModeActive == true)
            await Try("The TV did not leave calibration mode", async () =>
            {
                var end = await _lg.EndCalibrationModeAsync(_lg.CalibrationPictureMode, SignalToken, ct);
                if (!end.Ok) throw new AutomationException(end.Message);
            });
        if (_panelProtectionOff)
            await Try("Panel protection could not be switched back on", async () =>
            {
                var results = await (_lg?.IsConnected == true ? _lg : throw new AutomationException("the TV is not connected."))
                    .RunAsync("Switching on LG panel protection", c => c.SetPanelProtectionAsync(true));
                if (results.Any(r => !r.Dispatched)) throw new AutomationException("the TV refused it.");
                _panelProtectionOff = false;
            });
        if (!keepLast)
        {
            if (_userOutput is { } output && _generators.Current is PGeneratorRemoteGenerator device)
                await Try("The generator's output could not be restored", async () =>
                {
                    var now = await device.GetConfigAsync(ct);
                    if ((now.Signal, now.ColorFormat, now.Range, now.BitDepth) != (output.Signal, output.ColorFormat, output.Range, output.BitDepth))
                    {
                        await device.SetConfigAsync(new() { Signal = output.Signal, ColorFormat = output.ColorFormat, Range = output.Range, BitDepth = output.BitDepth > 0 ? output.BitDepth : null }, ct);
                        await Task.Delay(TimeSpan.FromSeconds(8), ct);
                    }
                    _userOutput = null;
                });
            if (_userTv is { PictureMode.Length: > 0 } tv && _lg is { IsConnected: true })
                await Try("The TV's picture mode could not be restored", async () =>
                {
                    var back = await _lg.SelectPictureModeAsync(tv.PictureMode, tv.Signal, tv.InputKey, ct);
                    if (back is { Verified: false, Switched: false }) throw new AutomationException(back.Message);
                    _userTv = null;
                });
            if (_userTargets is { } targets) ShowTargets(targets);
        }
        _userTargets = null;
        if (_userMeasurement is { } setup) await Try("The meter could not go back to its own profile", () => RestoreMeasurementAsync(setup));
        _userMeasurement = null;
        // The page is the user's again even when the TV needs another try; that is offered on the Automation page.
        AutomationActive = false;
        return string.Join(" ", problems);
    }

    private void ShowTargets(TargetSetup t)
    {
        SelectedSignal = SignalChoices.FirstOrDefault(c => c.Key == t.Signal) ?? SelectedSignal;
        SelectedEotf = EotfChoices.FirstOrDefault(c => c.Key == t.Eotf) ?? SelectedEotf;
        SelectedGamut = GamutChoices.FirstOrDefault(c => c.Key == t.Gamut) ?? SelectedGamut;
        SetWhiteTarget(t.White, t.CustomWhite, t.X, t.Y);
        // The series that were read stay selected, as the charts still hold their readings.
        if (_greys.Count == 0) SelectedGreyscale = GreyscaleChoices.FirstOrDefault(c => c.Key == t.Grey) ?? SelectedGreyscale;
        if (_colorReadings.Count == 0) SelectedColor = ColorChoices.FirstOrDefault(c => c.Key == t.Color) ?? SelectedColor;
        SeriesTab = t.Tab == 2 && !AutoCalAvailable ? 0 : t.Tab;
        KeepRunOnCharts();
    }

    private async Task RestoreMeasurementAsync(MeasurementSetup s)
    {
        if (SelectedDisplayType?.Key != s.Type) SelectedDisplayType = DisplayTypeChoices.FirstOrDefault(c => c.Key == s.Type) ?? SelectedDisplayType;
        if (SelectedCorrection?.Key != s.Correction) SelectedCorrection = CorrectionChoices.FirstOrDefault(c => c.Key == s.Correction) ?? SelectedCorrection;
        (_settings.PatchWindowPercent, _settings.PatchAplPreset, _settings.PatternInsertion, _settings.TimeInsertEnabled) = (s.Window, s.Apl, s.Insertion, s.TimeInsert);
        (_settings.TimeInsertSecondsSdr, _settings.TimeInsertSecondsHdr, _settings.TimeInsertDurationSeconds, _settings.TimeInsertLevel) = (s.SecondsSdr, s.SecondsHdr, s.Duration, s.Level);
        SettleMilliseconds = _settings.SettleMilliseconds = s.Settle;
        SaveSettingsQuietly();
        MeasurementSettingsWritten?.Invoke();
        await ReopenForCorrectionAsync();
        ReleaseWizardObserver();
    }
}
