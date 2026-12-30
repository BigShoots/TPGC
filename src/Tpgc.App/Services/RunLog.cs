using System;
using System.Linq;
using Tpgc.Core.Settings;

namespace Tpgc.App.Services;

/// <summary>What a calibration started with and what it sent to the TV, for the log.</summary>
internal static class RunLog
{
    /// <summary>The generator, delays and pattern insertion of a run.</summary>
    public static void Settings(string run, AppSettings settings, GeneratorService generators) => StartupLog.Write(FormattableString.Invariant(
        $"{run}: patterns={generators.Current?.Info.Id ?? "none"} meter delay={settings.SettleMilliseconds} ms pattern delay={settings.PatternDelayMilliseconds} ms window={settings.PatchWindowPercent}% apl={settings.MeasurementAplPercent} insertion={settings.PatternInsertion}/{settings.TimeInsertEnabled} display type={settings.MeterDisplayType} gamut={settings.TargetGamut} eotf={settings.TargetEotf}"));

    /// <summary>What the cube does to black, white, the primaries and the secondaries, in 12-bit codes.</summary>
    public static void Lut(string what, ushort[] payload)
    {
        int n = (int)Math.Round(Math.Cbrt(payload.Length / 3.0));
        if (n < 2 || n * n * n * 3 != payload.Length) return;
        int last = n - 1;
        string At(int r, int g, int b)
        {
            int i = 3 * (r + n * (g + n * b));
            return $"{payload[i]}/{payload[i + 1]}/{payload[i + 2]}";
        }
        StartupLog.Write($"{what}: {n} points, red {At(last, 0, 0)} green {At(0, last, 0)} blue {At(0, 0, last)} cyan {At(0, last, last)} magenta {At(last, 0, last)} yellow {At(last, last, 0)} white {At(last, last, last)} black {At(0, 0, 0)}");
    }
}
