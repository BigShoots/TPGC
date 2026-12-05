using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The live reading panel: the last reading beside its target, with the deviations
/// (Δx, Δy, ΔY, Δu′v′), the colour error and the RGB balance, as in the PGenerator+ patch reading.
/// </summary>
public sealed record LiveReadout(
    string Name,
    string Luminance, string TargetLuminance, string DeltaLuminance,
    string X, string TargetX, string DeltaX,
    string Y, string TargetY, string DeltaY,
    string Cct, string TargetCct,
    string Uv, string TargetUv, string DeltaUv,
    string DeltaE, string DeltaEName, IBrush DeltaEBrush,
    string Xyz, string TargetXyz,
    double? Red, double? Green, double? Blue)
{
    public bool HasDeltaE => DeltaE.Length > 0;
    public bool HasBalance => Red is not null && Green is not null && Blue is not null && !IsColor;

    /// <summary>True for a colour patch: the panel shows its RGB and xyY bars instead of the grey balance.</summary>
    public bool IsColor { get; init; }

    /// <summary>The colour balance with its colour error bar, and the xyY deviation, for a colour patch.</summary>
    public IReadOnlyList<DeltaBar>? RgbBars { get; init; }
    public IReadOnlyList<DeltaBar>? XyyBars { get; init; }

    /// <summary>The target and measured colour as swatches.</summary>
    public IBrush? TargetSwatch { get; init; }
    public IBrush? MeasuredSwatch { get; init; }

    /// <summary>The code values sent for the patch, with their bit depth.</summary>
    public string WireRgb { get; init; } = "";

    /// <summary>The measured response as code values on the scale of the wire codes.</summary>
    public string MeasuredRgb { get; init; } = "";

    /// <summary>The luminance error in cd/m².</summary>
    public string DeltaLuminanceAbsolute { get; init; } = "";

    /// <summary>Greyscale: the meter noise at this step and which channels sit inside it.</summary>
    public string NoiseNote { get; init; } = "";

    public bool HasNoiseNote => NoiseNote.Length > 0;
    public bool HasSwatches => TargetSwatch is not null;
    public bool HasWireRgb => WireRgb.Length > 0;
    public bool HasMeasuredRgb => MeasuredRgb.Length > 0;
}

public partial class CalibrationPageViewModel
{
    [ObservableProperty]
    public partial LiveReadout? Live { get; set; }

    private GreyscaleReport? _greyReport;
    private ColorReport? _colorReport;

    /// <summary>A reading with no patch to compare to: the target is the white point at the measured luminance.</summary>
    private void ShowLive(string name, CieXyz measured)
    {
        double? r = null, g = null, b = null;
        if (measured.Y > 0)
        {
            try
            {
                var space = TargetSpace;
                var balance = RgbBalance.UnitLuminance(measured, measured, null, BalanceReference.ChromaOnly, space);
                if (balance.HasChroma)
                {
                    var neutral = space.FromXyz(TargetWhitePoint.ToUnitXyz());
                    r = balance.R / neutral.R;
                    g = balance.G / neutral.G;
                    b = balance.B / neutral.B;
                }
            }
            catch (ArgumentException)
            {
                // A target white with no valid chromaticity: no balance to show.
            }
        }
        Live = Readout(name, measured, TargetWhitePoint, null, null, "", r, g, b);
    }

    /// <summary>Shows a series reading against its step's target, once the analysis has scored it.</summary>
    private void ShowLive(SeriesStep step, CieXyz measured)
    {
        if (step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is { } level
            && _greyReport?.Points.LastOrDefault(p => Math.Abs(p.StimulusPercent - level) < 1e-6) is { } grey)
        {
            Live = Readout(step.Name, measured, TargetWhitePoint, grey.TargetLuminance,
                level > 0 ? grey.DeltaE : null, _greyReport.DeltaEName, grey.Red, grey.Green, grey.Blue) with
            {
                WireRgb = WireRgb(step.Patch),
                MeasuredRgb = MeasuredRgb(measured, step.Patch, _greyReport.WhiteLuminance, _greyReport.BlackLuminance),
                DeltaLuminanceAbsolute = DeltaLuminance(measured, grey.TargetLuminance),
                NoiseNote = level > 0 ? NoiseNote(NoiseBand(_greyReport, grey), grey.Red, grey.Green, grey.Blue) : "",
            };
            return;
        }
        if (_colorReport?.Points.LastOrDefault(p => p.Name == step.Name) is { } color)
        {
            Live = ColorReadout(step, measured, color, _colorReport);
            return;
        }
        ShowLive(step.Name, measured);
        if (Live is { } plain) Live = plain with { WireRgb = WireRgb(step.Patch) };
    }

    /// <summary>
    /// A colour patch: its RGB balance against the target (chroma only or with luminance, as the
    /// colour analysis is set) with the colour error as a fourth bar, and its xyY deviation.
    /// </summary>
    private LiveReadout ColorReadout(SeriesStep step, CieXyz measured, ColorPoint color, ColorReport report)
    {
        var readout = Readout(step.Name, measured, color.Target, color.TargetLuminance, color.DeltaE, report.DeltaEName, null, null, null);
        (double R, double G, double B)? balance = null;
        if (report.White is { } white && measured.Y > 0)
        {
            var black = ColorBlack() ?? new CieXyz(0, 0, 0);
            var withLuminance = ColorIncludeLuminance && color.TargetLuminance is > 0;
            var targetY = withLuminance ? color.TargetLuminance!.Value : measured.Y;
            try
            {
                balance = ColorPatchBalance.Compute(measured, color.Target.ToXyz(targetY), white, black, TargetSpace, withLuminance);
            }
            catch (ArgumentException)
            {
                // A target with no valid chromaticity: no balance to show.
            }
        }
        var rgb = BalanceBars.Rgb(balance?.R, balance?.G, balance?.B).ToList();
        rgb.Add(color.DeltaE is { } e
            ? new DeltaBar("ΔE", e, ChartTheme.ErrorColor(e), e.ToString("0.00", CultureInfo.InvariantCulture))
            : new DeltaBar("ΔE", null, ChartTheme.Muted, "--"));
        var (x, y, lum) = ColorPatchBalance.XyyBars(measured, color.Target, color.TargetLuminance);
        return readout with
        {
            IsColor = true,
            RgbBars = rgb,
            XyyBars =
            [
                BalanceBars.Percent("x", x, ChartTheme.DeltaX),
                BalanceBars.Percent("y", y, ChartTheme.DeltaY),
                BalanceBars.Percent("Y", lum, ChartTheme.DeltaLuminance),
            ],
            TargetSwatch = new SolidColorBrush(Swatch(color.Target)),
            MeasuredSwatch = color.MeasuredChromaticity is { } mc ? new SolidColorBrush(Swatch(mc)) : null,
            WireRgb = WireRgb(step.Patch),
            MeasuredRgb = report.White is { } w ? MeasuredRgb(measured, step.Patch, w.Y, ColorBlack()?.Y ?? 0) : "",
            DeltaLuminanceAbsolute = DeltaLuminance(measured, color.TargetLuminance),
        };
    }

    private CieXyz? ColorBlack() =>
        _colorReadings.Where(r => r.Step.IsBlackReference).Select(r => (CieXyz?)r.Measured).LastOrDefault();

    /// <summary>
    /// The reading as code values: each channel back through the target curve, against the target
    /// white and black (or the measured ones when they follow the measurement).
    /// </summary>
    private string MeasuredRgb(CieXyz measured, PatchRequest patch, double measuredWhite, double measuredBlack)
    {
        var white = TargetWhiteFollowsMeasured || TargetWhiteNits is not > 0 ? measuredWhite : TargetWhiteNits.Value;
        var black = TargetBlackFollowsMeasured || TargetBlackNits is not >= 0 ? measuredBlack : TargetBlackNits.Value;
        if (!(white > 0)) return "";
        var context = CalibrationTargetContext.Create(new CalibrationTargetRequest
        {
            Caller = TargetCaller.Chart,
            Mode = _runSignal,
            Gamma = Eotf,
            TargetGamut = TargetSpace.Key,
            PqScale = DiffuseScale,
        });
        if (context is null) return "";
        double? master = HdrRollOff && MasteringPeakNits is >= 100 and <= 10000 ? MasteringPeakNits : null;
        var codes = MeasuredSignal.Codes(measured, TargetSpace, _runSignal, s => context.ChartTargetLuminance(s, white, black, master) ?? 0, white, black, patch);
        return codes is { } c ? string.Create(CultureInfo.InvariantCulture, $"{c.R} {c.G} {c.B}") : "";
    }

    /// <summary>The code values sent for a patch, as the generator puts them on the wire.</summary>
    private static string WireRgb(PatchRequest patch)
    {
        var bits = patch.InputMax switch { 1023 => 10, 4095 => 12, 65535 => 16, _ => 8 };
        return string.Create(CultureInfo.InvariantCulture,
            $"{Math.Round(patch.R):0} {Math.Round(patch.G):0} {Math.Round(patch.B):0}  ({bits}-bit{(patch.Range == SignalRange.Limited ? ", limited" : "")})");
    }

    private static string DeltaLuminance(CieXyz measured, double? target) =>
        target is { } t && t > 0 ? string.Create(CultureInfo.InvariantCulture, $"{measured.Y - t:+0.000;-0.000;0.000} cd/m²") : "";

    private static LiveReadout Readout(string name, CieXyz m, Chromaticity target, double? targetLuminance,
        double? deltaE, string deltaEName, double? r, double? g, double? b)
    {
        var lit = m.Sum > 0;
        var c = lit ? m.ToChromaticity() : (Chromaticity?)null;
        var uv = lit ? m.ToUv() : (CieUv?)null;
        var tuv = target.ToUv();
        var cct = c is { } cc ? ColorTemperature.McCamy(cc) : null;
        var tcct = ColorTemperature.McCamy(target);
        var targetXyz = targetLuminance is { } ty && ty > 0 && target.Y > 0 ? target.ToXyz(ty) : (CieXyz?)null;
        return new LiveReadout(
            string.IsNullOrEmpty(name) ? "Patch reading" : name,
            Lum(m.Y), targetLuminance is { } t ? Lum(t) : "",
            targetLuminance is { } t2 && t2 > 0 ? Inv($"{(m.Y - t2) / t2 * 100:+0.00;-0.00;0.00} %") : "",
            F(c?.X, "0.0000"), Inv($"{target.X:0.0000}"), c is { } c1 ? Inv($"{c1.X - target.X:+0.0000;-0.0000;0.0000}") : "",
            F(c?.Y, "0.0000"), Inv($"{target.Y:0.0000}"), c is { } c2 ? Inv($"{c2.Y - target.Y:+0.0000;-0.0000;0.0000}") : "",
            cct is { } k && k is > 1000 and < 25000 ? Inv($"{k:0} K") : "",
            tcct is { } tk && tk is > 1000 and < 25000 ? Inv($"{tk:0} K") : "",
            uv is { } u ? Inv($"{u.U:0.0000} {u.V:0.0000}") : "",
            Inv($"{tuv.U:0.0000} {tuv.V:0.0000}"),
            uv is { } u2 ? Inv($"{Math.Sqrt(Math.Pow(u2.U - tuv.U, 2) + Math.Pow(u2.V - tuv.V, 2)):0.0000}") : "",
            deltaE is { } e ? Inv($"{e:0.00}") : "",
            deltaEName,
            deltaE is { } e2 ? new SolidColorBrush(ChartTheme.ErrorColor(e2)) : Brushes.Transparent,
            Inv($"X {m.X:0.000}   Y {m.Y:0.000}   Z {m.Z:0.000}"),
            targetXyz is { } txyz ? Inv($"X {txyz.X:0.000}   Y {txyz.Y:0.000}   Z {txyz.Z:0.000}") : "",
            r, g, b);

        static string Lum(double y) => y >= 10 ? Inv($"{y:0.00}") : Inv($"{y:0.0000}");
        static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        static string F(double? v, string format) => v is { } d ? d.ToString(format, CultureInfo.InvariantCulture) : "";
    }
}
