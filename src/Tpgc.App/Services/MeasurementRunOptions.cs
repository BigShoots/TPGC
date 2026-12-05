using System;
using Tpgc.Calibration.Runner;
using Tpgc.Core.Settings;

namespace Tpgc.App.Services;

/// <summary>How a series is shown and read, from the Measurement Options; shared by every page that measures.</summary>
public static class MeasurementRunOptions
{
    public static SeriesRunOptions From(AppSettings settings, bool hdr)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var insert = settings.PatternInsertion;
        var patchInsert = insert && (hdr ? settings.PatchInsertEnabledHdr : settings.PatchInsertEnabledSdr);
        return new SeriesRunOptions
        {
            SettleDelay = TimeSpan.FromMilliseconds(Math.Clamp(settings.SettleMilliseconds, 0, 30000)),
            PatternDelay = TimeSpan.FromMilliseconds(Math.Clamp(settings.PatternDelayMilliseconds, 0, 30000)),
            TimeInsertion = insert && settings.TimeInsertEnabled
                ? new PatchInsertion(TimeSpan.FromSeconds(hdr ? settings.TimeInsertSecondsHdr : settings.TimeInsertSecondsSdr), 0,
                    TimeSpan.FromSeconds(settings.TimeInsertDurationSeconds), settings.TimeInsertLevel)
                : null,
            PatchInsertion = patchInsert
                ? new PatchInsertion(TimeSpan.Zero, Math.Max(1, settings.PatchInsertEvery),
                    TimeSpan.FromSeconds(settings.PatchInsertDurationSeconds), settings.PatchInsertLevel)
                : null,
            LowLightSamples = settings.LowLightEnabled ? Math.Clamp(settings.LowLightSamples, 2, 5) : 1,
            LowLightTrigger = settings.LowLightTrigger,
            IdlePatch = settings.StabilizationEnabled
                ? like => SeriesRunner.Grey(like, settings.StabilizationStimulus) with
                {
                    WindowPercent = Math.Clamp(settings.StabilizationWindowPercent, 1, 100),
                    AplPercent = null,
                    Name = "Stabilization",
                }
                : null,
        };
    }
}
