using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Profiling;
using Tpgc.Calibration.Runner;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

public partial class DisplayProfilingPageViewModel
{
    // ---- Closed-loop MHC2 refine: rebuild from the saved characterization, measure through applied profiles ----

    /// <summary>Why closed-loop refinement cannot run on a profile, or an empty string.</summary>
    private string ClosedLoopReason(IccProfileItem item)
    {
        if (!(item.Entry.HasMhc2 && item.Entry.HasClut)) return "Closed-loop refinement is only available for Windows HDR cLUT profiles.";
        if (_generators.Current is not BuiltInPatchGenerator)
            return "Closed-loop refinement has to apply the profile and remeasure through the built-in patch generator.";
        if (_meters.Current is null) return "Connect the meter on the Calibration tab first.";
        SavedMeasurements? saved;
        try
        {
            saved = Library.ReadMeasurements(item.Name);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            saved = null;
        }
        if (saved is null) return "This profile has no saved characterization.";
        return Mhc2ClosedLoop.MeasurementProblem(saved.Readings, saved.Mhc2Readings ?? [], IccCatalog.Category("windows-hdr").InputMax);
    }

    [RelayCommand]
    private async Task ChooseClosedLoopAsync()
    {
        IsFineTuneModeOpen = false;
        var item = _fineTuneModeItem;
        _fineTuneModeItem = null;
        if (item is not null && CanClosedLoop) await RunClosedLoopAsync(item);
    }

    private async Task RunClosedLoopAsync(IccProfileItem item)
    {
        if (_generators.Current is not BuiltInPatchGenerator generator || _meters.Current is not { } meter)
        {
            ErrorText = ClosedLoopReason(item);
            return;
        }
        var saved = Library.ReadMeasurements(item.Name);
        var problem = saved is null
            ? "This profile has no saved characterization."
            : Mhc2ClosedLoop.MeasurementProblem(saved.Readings, saved.Mhc2Readings ?? [], IccCatalog.Category("windows-hdr").InputMax);
        if (saved is null || problem.Length > 0)
        {
            ErrorText = problem;
            return;
        }
        var builder = CreateBuilder(out var missing);
        if (builder is null)
        {
            ErrorText = missing;
            return;
        }
        ErrorText = "";
        StatusText = "";
        IsRunning = true;
        IsFineTuning = true;
        _run = new CancellationTokenSource();
        var token = _run.Token;
        var suspended = _generators.SuspendCorrections();
        bool wasFullscreen = generator.IsFullscreen;
        // Windows MHC2 is graded on a fullscreen HDR swapchain.
        generator.SetFullscreen(true);
        generator.SetCorrection(ProfileCorrection.System);
        var host = new ClosedLoopHost(this, builder, generator, meter, saved, item.Name);
        string? final = null;
        bool applied = false;
        try
        {
            var result = await Mhc2ClosedLoop.RunAsync(host, saved.Mhc2Readings ?? [], token);
            final = result.FileName;
            // The refined profile is what the user asked for: leave it applied.
            ShowProgress("Applying " + final, "", indeterminate: true);
            await host.InstallAsync(final, clut: false, token);
            applied = true;
            StatusText = $"Closed-loop refinement of {item.Name} is complete: {final} is applied.";
            Toasts.Show(StatusText);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Closed-loop refinement stopped.";
        }
        catch (Exception error) when (error is IccProfileException or IOException or UnauthorizedAccessException or InvalidOperationException or PatternGeneratorException)
        {
            ErrorText = error.Message;
        }
        finally
        {
            // Anything short of the refined profile applied puts the parent back.
            if (!applied) await host.RestoreParentAsync();
            generator.SetCorrection(ProfileCorrection.System);
            generator.SetFullscreen(wasFullscreen);
            suspended.Dispose();
            IsFineTuning = false;
            EndRun();
            RefreshProfiles(final);
        }
    }

    /// <summary>Builds the stage profiles, applies them, and measures through them with the built-in patch generator.</summary>
    private sealed class ClosedLoopHost(
        DisplayProfilingPageViewModel page, IccProfileBuilder builder, BuiltInPatchGenerator generator, IMeter meter,
        SavedMeasurements saved, string parent) : IMhc2ClosedLoopHost
    {
        private readonly IccCategory _category = IccCatalog.Category("windows-hdr");
        private readonly string _name = Mhc2ClosedLoop.OutputName(parent);
        private bool _installed;

        private IccBuildConfig BaseConfig()
        {
            var build = saved.BuildConfig ?? new IccBuildConfig();
            return build with
            {
                ProfileType = "windows-hdr",
                ProfileModel = build.Model.Family == "clut" ? build.ProfileModel : "clut",
                CalibrationMode = "profile",
                B2aGrid = build.B2aGrid == 33 ? 33 : 65,
                ReuseSignature = saved.ReuseSignature,
                Name = _name,
            };
        }

        public async Task<Mhc2StageBuild> BuildAsync(string stage, IReadOnlyList<ProfileReading> mhc2Readings, string? feedbackContract, CancellationToken token)
        {
            var config = BaseConfig() with
            {
                Stage = stage,
                Mhc2Readings = stage == "mhc2-seed" ? null : mhc2Readings.ToList(),
                // The final build checks that its feedback rows came from the current provisional profiles.
                Mhc2FeedbackContract = feedbackContract,
            };
            config = stage switch
            {
                // The seed carries the fitted characterization with an identity MHC2.
                "mhc2-seed" => config with { Name = _name + " Null MHC2 Seed", CalibrationMode = "none" },
                "mhc2-provisional" => config with { Name = _name + " MHC2 Peak Probe" },
                "mhc2-feedback-provisional" => config with { Name = _name + " MHC2 Final Feedback Base" },
                _ => config,
            };
            var label = stage switch
            {
                "mhc2-seed" => "Building the null MHC2 seed",
                "mhc2-provisional" => "Building the peak probe profile",
                "mhc2-feedback-provisional" => "Building the feedback profiles",
                _ => "Building the closed-loop profile",
            };
            page.ShowProgress(label, "", indeterminate: true);
            var status = new Progress<string>(message => page.StatusText = message);
            var result = await Task.Run(() => builder.BuildAsync(config, saved.Readings, status, token), token);
            return new Mhc2StageBuild(result.FileName, result.Mhc2PeakCodes, result.Mhc2FeedbackProfiles, result.Mhc2FeedbackContract);
        }

        public async Task InstallAsync(string file, bool clut, CancellationToken token)
        {
            if (page.Library.PathOf(file) is not { } path) throw new IccProfileException(file + " was not found in the profile library.");
            page.ShowProgress("Applying " + file, "", indeterminate: true);
            generator.SetCorrection(ProfileCorrection.System);
            var bytes = await File.ReadAllBytesAsync(path, token);
            await generator.InstallProfileAsync(Path.GetFileName(path), bytes, token);
            _installed = true;
            // Installing hands the display to system handling; a cLUT probe asks for the profile's own cLUT after it.
            if (clut) generator.SetCorrection(ProfileCorrection.Clut);

            // "Applied" only means Windows accepted the association; the effective transform can lag
            // by minutes. Wait for the generator to report it, then for the light itself to hold steady.
            page.ShowProgress("Waiting for " + file + " to take effect", "", indeterminate: true);
            await generator.WaitForAppliedTransformAsync(Path.GetFileName(path), BuiltInPatchGenerator.AppliedTransformTimeout, token);
            Status("Profile applied. Verifying the effective transform is stable before measuring...");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Mhc2ClosedLoop.VerifyTransformSettledAsync(
                async t => (await MeasureAsync([Mhc2ActivePath.InstallSentinelStep()], "Install sentinel", t))[0].Y,
                (delay, t) =>
                {
                    page.ShowProgress("Verifying the transform is stable", "Next sentinel read in " + delay.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s", indeterminate: true);
                    return Task.Delay(delay, t);
                },
                () => clock.Elapsed,
                token);
        }

        public async Task RestoreParentAsync()
        {
            if (!_installed) return;
            try
            {
                generator.SetCorrection(ProfileCorrection.System);
                if (page.Library.PathOf(parent) is { } path)
                    await generator.InstallProfileAsync(Path.GetFileName(path), await File.ReadAllBytesAsync(path), CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PatternGeneratorException or InvalidOperationException)
            {
                page.ErrorText += " " + parent + " could not be applied again: " + error.Message;
            }
        }

        public async Task<IReadOnlyList<ProfileReading>> MeasureAsync(IReadOnlyList<ProfilePatch> patches, string label, CancellationToken token)
        {
            var series = IccMeasurement.ToSeries(patches, _category, page.SelectedPatchSize.Key, page.ProfilingPeak, label);
            int count = series.Steps.Count;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            page.ShowProgress("Measuring " + label, $"0 / {count.ToString(CultureInfo.InvariantCulture)}");
            var progress = new Progress<SeriesProgress>(update =>
            {
                int done = update.Index + (update.Phase == SeriesPhase.StepDone ? 1 : 0);
                page.ProgressCount = RunEta.Describe(done, update.Count, clock.Elapsed.TotalSeconds);
                page.ProgressPercent = 100.0 * done / Math.Max(1, update.Count);
            });
            var runner = new SeriesRunner(generator, meter);
            var options = new SeriesRunOptions
            {
                SettleDelay = TimeSpan.FromMilliseconds(Math.Clamp(page._settings.SettleMilliseconds, 0, 30000)),
                ClearWhenDone = false,
            };
            var result = await Task.Run(() => runner.RunAsync(series, options, progress, token), token);
            if (result.Cancelled) throw new OperationCanceledException(token);
            if (!result.Completed) throw new InvalidOperationException(result.Error ?? label + " did not complete.");
            return result.Readings.Select(r => IccMeasurement.ToReading(r.Step, r.Measurement.X, r.Measurement.Y, r.Measurement.Z)).ToList();
        }

        public Task DeleteAsync(string file)
        {
            try
            {
                page.Library.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // An intermediate profile left behind is harmless; the history shows it.
            }
            return Task.CompletedTask;
        }

        public void Status(string message) => page.StatusText = message;
    }
}
