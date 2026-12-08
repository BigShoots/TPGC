using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Analysis;

/// <summary>
/// The measurement export of the calibration page: one row per measured patch with its codes,
/// XYZ, chromaticity, gamma, RGB balance and three colour error formulas, each once without
/// and once with the luminance error (the PGenerator+ "Export CSV" column layout).
/// </summary>
public static class MeasurementCsv
{
    public const string Header =
        "Step,Name,IRE,R_code,G_code,B_code,X,Y,Z,x,y,Luminance,CCT,Gamma,R_bal,G_bal,B_bal,dEuv,dEuv_wY,dE2000,dE2000_wY,dEITP,dEITP_wY";

    private static readonly DeltaEFormula[] Formulas = [DeltaEFormula.Luv76, DeltaEFormula.De2000, DeltaEFormula.Itp];

    /// <summary>Writes the readings in the order they were measured.</summary>
    /// <param name="greyTarget">The greyscale target in use (curve, white, black, white point, Grey World).</param>
    /// <param name="colorTargetWhite">The target white point for colour errors.</param>
    public static string Write(IReadOnlyList<ColorInput> readings, GreyscaleTarget greyTarget, bool hdr, Chromaticity colorTargetWhite)
    {
        var greys = readings
            .Where(r => r.Step.Kind == SeriesStepKind.Greyscale && r.Step.StimulusPercent is not null)
            .Select(r => new GreyscaleInput(r.Step.StimulusPercent!.Value, r.Measured, r.Step.SignalPercent,
                r.Step.HasAuthoredLuminance ? r.Step.TargetLuminance : null,
                r.Step.HasAuthoredChromaticity ? r.Step.TargetChromaticity : null))
            .ToList();

        // Each formula twice: without the luminance error and with it.
        var greyReports = new Dictionary<(DeltaEFormula, bool), Dictionary<double, GreyscalePoint>>();
        GreyscaleReport? baseReport = null;
        foreach (var formula in Formulas)
        {
            foreach (var withY in new[] { false, true })
            {
                var report = GreyscaleAnalysis.Analyze(greys, greyTarget with
                {
                    Formula = formula,
                    Reference = withY ? GreyReference.AbsoluteWithGamma : GreyReference.AbsoluteWithoutGamma,
                });
                baseReport ??= report;
                greyReports[(formula, withY)] = report.Points
                    .GroupBy(p => p.StimulusPercent)
                    .ToDictionary(g => g.Key, g => g.Last());
            }
        }

        var colorReports = new Dictionary<(DeltaEFormula, bool), Dictionary<string, ColorPoint>>();
        foreach (var formula in Formulas)
        {
            foreach (var withY in new[] { false, true })
            {
                var report = ColorAnalysis.Analyze(readings, hdr, options: new ColorDeltaEOptions
                {
                    Formula = formula,
                    IncludeLuminance = withY,
                    TargetWhite = colorTargetWhite,
                });
                colorReports[(formula, withY)] = report.Points
                    .GroupBy(p => p.Name)
                    .ToDictionary(g => g.Key, g => g.Last());
            }
        }

        var csv = new StringBuilder(Header).Append('\n');
        for (var i = 0; i < readings.Count; i++)
        {
            var reading = readings[i];
            var step = reading.Step;
            var xyz = reading.Measured;
            var sum = xyz.X + xyz.Y + xyz.Z;
            double? x = sum > 0 ? xyz.X / sum : null;
            double? y = sum > 0 ? xyz.Y / sum : null;
            var cct = x is { } cx && y is { } cy ? ColorTemperature.McCamy(cx, cy) : null;
            if (cct is not (> 1000 and < 25000)) cct = null;

            GreyscalePoint? grey = null;
            var isGrey = step.Kind == SeriesStepKind.Greyscale && step.StimulusPercent is not null;
            if (isGrey && baseReport is not null) grey = greyReports[(Formulas[0], false)].GetValueOrDefault(step.StimulusPercent!.Value);

            double? DeltaE(DeltaEFormula formula, bool withY)
            {
                if (isGrey)
                {
                    // Black has no colour of its own to score.
                    if (step.StimulusPercent <= 0) return null;
                    return greyReports[(formula, withY)].GetValueOrDefault(step.StimulusPercent!.Value)?.DeltaE;
                }
                return colorReports[(formula, withY)].GetValueOrDefault(step.Name)?.DeltaE;
            }

            var cells = new List<string>
            {
                (i + 1).ToString(CultureInfo.InvariantCulture),
                Quote(step.Name),
                F(step.StimulusPercent ?? step.NominalPercent, "0.##"),
                F(step.Patch.R, "0.##"),
                F(step.Patch.G, "0.##"),
                F(step.Patch.B, "0.##"),
                F(xyz.X, "0.######"),
                F(xyz.Y, "0.######"),
                F(xyz.Z, "0.######"),
                F(x, "0.######"),
                F(y, "0.######"),
                F(xyz.Y, "0.####"),
                F(cct, "0"),
                F(grey is { AtClip: false } ? grey.Gamma : null, "0.####"),
                F(grey?.Red, "0.###"),
                F(grey?.Green, "0.###"),
                F(grey?.Blue, "0.###"),
            };
            foreach (var formula in Formulas)
            {
                cells.Add(F(DeltaE(formula, false), "0.####"));
                cells.Add(F(DeltaE(formula, true), "0.####"));
            }
            csv.Append(string.Join(",", cells)).Append('\n');
        }
        return csv.ToString();
    }

    private static string F(double? value, string format) =>
        value is { } v && double.IsFinite(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "";

    private static string Quote(string text) =>
        text.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
}
