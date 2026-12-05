using System;
using System.Globalization;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Controls;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;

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
    public bool HasBalance => Red is not null && Green is not null && Blue is not null;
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
                level > 0 ? grey.DeltaE : null, _greyReport.DeltaEName, grey.Red, grey.Green, grey.Blue);
            return;
        }
        if (_colorReport?.Points.LastOrDefault(p => p.Name == step.Name) is { } color)
        {
            Live = Readout(step.Name, measured, color.Target, color.TargetLuminance, color.DeltaE, _colorReport.DeltaEName, null, null, null);
            return;
        }
        ShowLive(step.Name, measured);
    }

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
