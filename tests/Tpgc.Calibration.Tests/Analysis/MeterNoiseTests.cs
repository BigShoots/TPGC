using System;
using System.Linq;
using Tpgc.Calibration.Analysis;
using Tpgc.Core.Color;
using Xunit;

namespace Tpgc.Calibration.Tests.Analysis;

public class MeterNoiseTests
{
    [Theory]
    [InlineData("i1 DisplayPro, ColorMunki Display", null, "i1d3")]
    [InlineData("Calibrite Display Plus HL", null, "i1d3")]
    [InlineData("Datacolor SpyderX", null, "spyder")]
    [InlineData("i1 Pro 2", null, "i1pro")]
    [InlineData("Klein K-10", null, "klein")]
    [InlineData("JETI specbos 1211", null, "refspectro")]
    [InlineData("Konica Minolta CS-2000", null, "refspectro")]
    [InlineData("Renamed OEM", "0765:5020", "i1d3")]
    [InlineData("Simulated meter (no hardware)", null, "simulated")]
    [InlineData("Something else", null, "generic")]
    public void Meters_map_to_their_model_family(string name, string? usb, string key) =>
        Assert.Equal(key, MeterNoise.ModelKey(name, usb));

    [Fact]
    public void The_band_is_wide_near_black_and_narrow_near_white_in_lstar()
    {
        var model = MeterNoise.Models["i1d3"];
        // 100 cd/m² white; a 0.1 cd/m² near-black grey and a 50 cd/m² grey.
        var dark = new BalanceNoiseBasis(false, 0.1, 100, 0.001, 0.001, 0.001, 1);
        var mid = new BalanceNoiseBasis(false, 50, 100, 0.5, 0.5, 0.5, 1);
        var d = MeterNoise.ModelBand(dark, model)!.Value;
        var m = MeterNoise.ModelBand(mid, model)!.Value;
        // Dark: 2 · 903.3 · (0.002 + 0.0025·0.1) / 100 ≈ 0.0406 L*.
        Assert.Equal(0.0406, d.R, 3);
        // Mid: 2 · (116/3)·0.5^(-2/3) · (0.002 + 0.125) / 100 ≈ 0.156 L*.
        Assert.Equal(0.156, m.R, 3);
    }

    [Fact]
    public void The_perceptual_gain_and_low_light_averaging_scale_the_band()
    {
        var model = MeterNoise.Models["i1d3"];
        var basis = new BalanceNoiseBasis(false, 0.1, 100, 0.001, 0.001, 0.001, 1);
        var plain = MeterNoise.ModelBand(basis, model)!.Value.R;
        Assert.Equal(plain * 20, MeterNoise.ModelBand(basis with { Gain = 20 }, model)!.Value.R, 9);
        Assert.Equal(plain / 2, MeterNoise.ModelBand(basis, model, reads: 4)!.Value.R, 9);
        Assert.Equal(3, MeterNoise.AveragedReads(0.1, 3, 1.0));
        Assert.Equal(1, MeterNoise.AveragedReads(5, 3, 1.0));
    }

    [Fact]
    public void The_chromaticity_view_uses_relative_noise()
    {
        var model = MeterNoise.Models["i1d3"];
        var band = MeterNoise.ModelBand(new BalanceNoiseBasis(true, 10, 100, 0, 0, 0, 1), model)!.Value;
        Assert.Equal(2 * (0.002 + 0.025) / 10 * 100, band.R, 9);
        Assert.Equal(band.R, band.B);
    }

    [Fact]
    public void Measured_noise_is_never_below_the_model()
    {
        var model = MeterNoise.Models["i1d3"];
        var basis = new BalanceNoiseBasis(false, 50, 100, 0.5, 0.5, 0.5, 1);
        var low = MeterNoise.Band(MeterNoiseSource.Measured, basis, model, measuredSigma: (0.001, 0.001, 0.001, 5))!;
        Assert.True(low.Measured);
        Assert.True(low.AtModel);
        Assert.Equal(MeterNoise.ModelBand(basis, model)!.Value.R, low.R, 9);
        var high = MeterNoise.Band(MeterNoiseSource.Measured, basis, model, measuredSigma: (1, 0.001, 0.001, 5))!;
        Assert.Equal(2, high.R, 9);
        Assert.False(high.AtModel);
        Assert.Null(MeterNoise.Band(MeterNoiseSource.Off, basis, model));
    }

    [Fact]
    public void Whiskers_merge_when_the_channels_agree()
    {
        var model = MeterNoise.Models["generic"];
        var same = new MeterNoiseBand(0.5, 0.5, 0.5, false, model, 1, 0, false);
        Assert.Single(MeterNoise.Whiskers(same, 10));
        var apart = new MeterNoiseBand(0.5, 1.5, 0.5, false, model, 1, 0, false);
        Assert.Equal("RGB", new string(MeterNoise.Whiskers(apart, 10).Select(w => w.Channel).ToArray()));
    }

    [Fact]
    public void Robust_sigma_ignores_one_wild_read()
    {
        var calm = MeterNoise.RobustSigma([1.0, 1.1, 0.9, 1.05, 0.95])!.Value;
        var wild = MeterNoise.RobustSigma([1.0, 1.1, 0.9, 1.05, 0.95, 40])!.Value;
        Assert.InRange(wild, calm * 0.8, calm * 1.6);
    }

    [Fact]
    public void Values_are_formatted_to_two_significant_figures_below_a_tenth()
    {
        Assert.Equal("0.038", MeterNoise.Format(0.03812));
        Assert.Equal("0.16", MeterNoise.Format(0.156));
        Assert.Equal("12.3", MeterNoise.Format(12.34));
    }

    [Fact]
    public void A_burst_counts_from_four_reads_and_restarts_on_another_step()
    {
        var history = new MeterNoiseHistory();
        var t = new DateTime(2026, 1, 1);
        (double, double, double)? Dev(CieXyz s) => (s.Y, s.Y, s.Y);
        foreach (var y in new[] { 9.0, 10.0, 10.2 }) history.Record("50", new CieXyz(y, y, y), t = t.AddSeconds(2));
        Assert.Null(history.Sigma("50", Dev));
        history.Record("50", new CieXyz(9.8, 9.8, 9.8), t = t.AddSeconds(2));
        var sigma = history.Sigma("50", Dev)!.Value;
        Assert.Equal(3, sigma.Count);
        Assert.InRange(sigma.R, 0.05, 0.4);
        history.Record("60", new CieXyz(20, 20, 20), t = t.AddSeconds(2));
        history.Record("50", new CieXyz(10, 10, 10), t.AddSeconds(2));
        Assert.Equal(1, history.Count("50"));
    }

    [Fact]
    public void A_long_pause_or_a_context_change_starts_over()
    {
        var history = new MeterNoiseHistory();
        var t = new DateTime(2026, 1, 1);
        history.SyncContext("a");
        history.Record("50", new CieXyz(1, 1, 1), t);
        history.Record("50", new CieXyz(1, 1, 1), t.AddMinutes(3));
        Assert.Equal(1, history.Count("50"));
        history.SyncContext("b");
        Assert.Equal(0, history.Count("50"));
    }

    [Fact]
    public void Greyscale_points_carry_a_basis_and_samples_rederive_against_the_same_white()
    {
        static GreyscaleInput Grey(double level, double y) => new(level, Illuminants.D65.ToXyz(y));
        var report = GreyscaleAnalysis.Analyze([Grey(0, 0.05), Grey(50, 21.8), Grey(100, 100)], GreyscaleTarget.PowerLaw(2.2));
        var mid = report.Points.Single(p => p.StimulusPercent == 50);
        Assert.NotNull(mid.BalanceNoise);
        Assert.Equal(100, mid.BalanceNoise!.WhiteY, 9);
        var same = GreyscaleAnalysis.SampleBalance(report, 50, mid.Measured)!.Value;
        Assert.Equal(mid.Red!.Value, same.R, 9);
        Assert.Equal(mid.Blue!.Value, same.B, 9);
    }
}
