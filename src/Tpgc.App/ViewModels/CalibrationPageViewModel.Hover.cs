using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;

namespace Tpgc.App.ViewModels;

// The hover read-out shared by the greyscale charts (the PGenerator+ chart tooltip): the reading
// behind a step with its target, chromaticity, balance, meter noise, gamma and colour error.
public partial class CalibrationPageViewModel
{
    private Dictionary<double, string> _greyHover = [];

    private static string Fmt(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>The detail lines of every step, keyed by stimulus percent.</summary>
    private Dictionary<double, string> GreyHoverDetails(GreyscaleReport report, bool split)
    {
        var details = new Dictionary<double, string>();
        var perceptual = report.Target.BalanceFormula == RgbBalanceFormula.Perceptual;
        foreach (var p in report.Points)
        {
            var lines = new List<string>();
            var read = $"Read Y {Fmt(p.Measured.Y, "0.000")} cd/m²";
            if (p.TargetLuminance > 0 || p.StimulusPercent == 0) read += $"    Target Y {Fmt(p.TargetLuminance, "0.000")} cd/m²";
            lines.Add(read);
            if (p.Measured.Y > 0 && p.Measured.X + p.Measured.Y + p.Measured.Z > 0)
            {
                var c = p.Measured.ToChromaticity();
                lines.Add((p.Cct is { } cct ? $"CCT {Fmt(cct, "0")} K    " : "") + $"x {Fmt(c.X, "0.0000")}   y {Fmt(c.Y, "0.0000")}");
            }
            if (p.Measured.Y == 0) lines.Add("RGB balance and gamma need a nonzero light reading.");
            else if (p.StimulusPercent > 0)
            {
                lines.Add(p.Red is { } r && p.Green is { } g && p.Blue is { } b
                    ? $"R {Fmt(r, "0.000")}   G {Fmt(g, "0.000")}   B {Fmt(b, "0.000")}"
                    : "R/G/B: none (no chroma at this level)");
                if (perceptual && p.BalanceNoise is { Gain: > 1.0005 } basis) lines.Add($"Perceptual gain {Fmt(basis.Gain, "0.00")}x");
                var noise = NoiseNote(NoiseBand(report, p), p.Red, p.Green, p.Blue);
                if (noise.Length > 0) lines.Add(noise);
            }
            if (p.AtClip) lines.Add("Gamma: at panel clip (excluded)");
            else if (p.Gamma is { } gamma) lines.Add($"Gamma {Fmt(gamma, "0.00")}" + (p.TargetGamma is { } tg ? $"   (target {Fmt(tg, "0.00")})" : ""));
            if (p.DeltaE is { } de)
            {
                var text = $"{report.DeltaEName} {Fmt(de, "0.00")}";
                if (split && p.DeltaEChroma is { } chroma)
                {
                    var part = System.Math.Min(chroma, de);
                    text += $"  (chroma {Fmt(part, "0.00")} + luminance {Fmt(de - part, "0.00")})";
                }
                lines.Add(text);
                if (report.Target.Formula != DeltaEFormula.De2000 && p.DeltaE2000 is { } de2000) lines.Add($"Reference ΔE 2000 {Fmt(de2000, "0.00")}");
            }
            details[p.StimulusPercent] = string.Join("\n", lines);
        }
        return details;
    }

    /// <summary>The ΔE bars add the luminance error to the detail.</summary>
    private string ErrorBarDetail(GreyscalePoint p)
    {
        var text = _greyHover.TryGetValue(p.StimulusPercent, out var d) ? d : "";
        if (p.LuminanceErrorPercent is { } error) text += (text.Length > 0 ? "\n" : "") + $"Y error {Fmt(error, "+0.00;-0.00;0.00")} %";
        return text;
    }
}
