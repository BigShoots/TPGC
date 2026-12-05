using System.Globalization;
using Tpgc.Calibration.Analysis;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Tests.Analysis;

public class MeasurementCsvTests
{
    private static string[] Cells(string line) => line.Split(',');

    [Fact]
    public void A_greyscale_run_has_one_row_per_reading_with_gamma_balance_and_both_error_variants()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Greyscale, Gamma = TargetGamma.Gamma22 });
        // A display at gamma 2.2 with a slightly warm white.
        var white = new Chromaticity(0.3170, 0.3290);
        var readings = series.Steps.Select(step =>
        {
            // The display responds to the signal the code carries (8-bit 50 % is code 128).
            var level = (step.SignalPercent ?? step.StimulusPercent ?? 100) / 100;
            return new ColorInput(step, white.ToXyz(Math.Max(1e-4, 100 * Math.Pow(level, 2.2))));
        }).ToList();

        var csv = MeasurementCsv.Write(readings, new GreyscaleTarget { Gamma = 2.2 }, hdr: false, Illuminants.D65);
        var lines = csv.TrimEnd('\n').Split('\n');

        Assert.Equal(MeasurementCsv.Header, lines[0]);
        Assert.Equal(readings.Count + 1, lines.Length);
        var header = Cells(lines[0]);
        var fifty = lines.Skip(1).Select(Cells).Single(c => c[header.ToList().IndexOf("IRE")] == "50");
        double Value(string column) => double.Parse(fifty[Array.IndexOf(header, column)], CultureInfo.InvariantCulture);

        Assert.Equal(2.2, Value("Gamma"), 2);
        Assert.Equal(100 * Math.Pow(128 / 255.0, 2.2), Value("Luminance"), 3);
        // A warm white: more red than blue.
        Assert.True(Value("R_bal") > Value("B_bal"));
        // At gamma 2.2 there is no luminance error, so both variants agree.
        Assert.Equal(Value("dE2000"), Value("dE2000_wY"), 3);
        Assert.True(Value("dEITP") > 0);
    }

    [Fact]
    public void Names_with_commas_are_quoted()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Greyscale, Gamma = TargetGamma.Gamma22 });
        var step = series.Steps[0] with { Name = "Grey, near black" };
        var csv = MeasurementCsv.Write([new ColorInput(step, Illuminants.D65.ToXyz(1))], new GreyscaleTarget(), hdr: false, Illuminants.D65);
        Assert.Contains("\"Grey, near black\"", csv);
    }
}
