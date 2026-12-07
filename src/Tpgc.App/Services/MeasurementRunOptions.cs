using System;
using Tpgc.Calibration.Runner;
using Tpgc.Core.Meters;
using Tpgc.Core.Settings;

namespace Tpgc.App.Services;

/// <summary>How a series is shown and read, from the Measurement Options; shared by every page that measures.</summary>
public static class MeasurementRunOptions
{
    /// <param name="settings">The saved options.</param>
    /// <param name="hdr">True for an HDR signal (its own insertion timing).</param>
    /// <param name="correctionFile">The correction file the meter session uses, or null; an OLED file stores the 0 % grey as zero.</param>
    /// <param name="patternInsertion">A page's own insertion switch (Display Profiling), or null for the Calibration one; the timing is shared.</param>
    public static SeriesRunOptions From(AppSettings settings, bool hdr, string? correctionFile = null, bool? patternInsertion = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var insert = patternInsertion ?? settings.PatternInsertion;
        var patchInsert = insert && (hdr ? settings.PatchInsertEnabledHdr : settings.PatchInsertEnabledSdr);
        return new SeriesRunOptions
        {
            SettleDelay = TimeSpan.FromMilliseconds(Math.Clamp(settings.SettleMilliseconds, 0, 30000)),
            PatternDelay = TimeSpan.FromMilliseconds(Math.Clamp(settings.PatternDelayMilliseconds, 0, AppSettings.MaxPatternDelayMilliseconds)),
            TimeInsertion = insert && settings.TimeInsertEnabled
                ? new PatchInsertion(TimeSpan.FromSeconds(hdr ? settings.TimeInsertSecondsHdr : settings.TimeInsertSecondsSdr), 0,
                    TimeSpan.FromSeconds(settings.TimeInsertDurationSeconds), settings.TimeInsertLevel)
                : null,
            PatchInsertion = patchInsert
                ? new PatchInsertion(TimeSpan.Zero, Math.Max(1, settings.PatchInsertEvery),
                    TimeSpan.FromSeconds(settings.PatchInsertDurationSeconds), settings.PatchInsertLevel)
                : null,
            FullFieldInsertion = true,
            LowLightIntegration = settings.LowLightEnabled ? IntegrationModes.FromReadCount(settings.LowLightSamples) : IntegrationMode.Off,
            LowLightTrigger = settings.LowLightTrigger,
            // A step's expected luminance is its target scaled by a fixed target white; with the
            // white following the measurement only absolute and zero targets are known up front.
            ExpectedWhiteLuminance = settings.TargetWhiteNits is > 0 ? settings.TargetWhiteNits : null,
            ExpectedBlackLuminance = settings.TargetBlackNits is >= 0 ? settings.TargetBlackNits : null,
            ZeroOledBlack = SeriesRunOptions.IsOledCorrection(correctionFile),
            IdlePatch = settings.StabilizationEnabled
                ? like => SeriesRunner.Grey(like, settings.StabilizationStimulus) with
                {
                    WindowPercent = Math.Clamp(settings.StabilizationWindowPercent, 1, 100),
                    AplPercent = settings.StabilizationAplPercent,
                    Name = "Stabilization",
                }
                : null,
        };
    }
}
