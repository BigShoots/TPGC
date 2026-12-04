using System.Globalization;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Series;

/// <summary>
/// Compares the builder with step lists produced by the older product for the same choices
/// (<see cref="SpecFixtures"/>): order, names, code values, input maximum, slot, stimulus,
/// saturation, target chromaticity and relative target luminance.
/// </summary>
public class SeriesBuilderSpecTests
{
    private static SeriesOptions Grey(GreyscaleSet set, SignalMode signal, SignalRange range, int bits,
        TargetGamma gamma = TargetGamma.Bt1886) => new()
    {
        Type = SeriesType.Greyscale,
        Greyscale = set,
        Signal = signal,
        Range = range,
        BitDepth = bits,
        Gamma = gamma,
    };

    private static SeriesOptions Colors(ColorSet set, SignalMode signal, SignalRange range, int bits,
        TargetGamma gamma = TargetGamma.Bt1886) => new()
    {
        Type = SeriesType.Colors,
        Colors = set,
        Signal = signal,
        Range = range,
        BitDepth = bits,
        Gamma = gamma,
    };

    private static SeriesOptions Sats(SaturationSet set, SignalMode signal, SignalRange range, int bits,
        TargetGamma gamma = TargetGamma.Bt1886) => new()
    {
        Type = SeriesType.Saturations,
        Saturations = set,
        Signal = signal,
        Range = range,
        BitDepth = bits,
        Gamma = gamma,
    };

    private const SignalRange Full = SignalRange.Full;
    private const SignalRange Limited = SignalRange.Limited;
    private const SignalMode Sdr = SignalMode.Sdr;
    private const SignalMode Hdr = SignalMode.Hdr10;
    private const SignalMode Hlg = SignalMode.Hlg;
    private const SignalMode Dv = SignalMode.DolbyVision;

    // The options that correspond to each fixture.
    private static readonly Dictionary<string, SeriesOptions> Cases = new()
    {
        ["g21_sdr_full8_24"] = Grey(GreyscaleSet.Points21, Sdr, Full, 8, TargetGamma.Gamma24),
        ["g21_sdr_lim8_bt1886"] = Grey(GreyscaleSet.Points21, Sdr, Limited, 8),
        ["g11_sdr_full10_srgb"] = Grey(GreyscaleSet.Points11, Sdr, Full, 10, TargetGamma.Srgb),
        ["g11_sdr_lim12_22"] = Grey(GreyscaleSet.Points11, Sdr, Limited, 12, TargetGamma.Gamma22),
        ["g11_sdr_patlim_full"] = Grey(GreyscaleSet.Points11, Sdr, Full, 8, TargetGamma.Gamma24) with { PatternRange = Limited },
        ["g30_hdr_full10"] = Grey(GreyscaleSet.Points30, Hdr, Full, 10, TargetGamma.St2084),
        ["g30_sdr"] = Grey(GreyscaleSet.Points30, Sdr, Full, 8, TargetGamma.Gamma24),
        ["g21_hdr_lim10"] = Grey(GreyscaleSet.Points21, Hdr, Limited, 10, TargetGamma.St2084),
        ["g11_hlg_full10"] = Grey(GreyscaleSet.Points11, Hlg, Full, 10),
        ["g11_dv_rel"] = Grey(GreyscaleSet.Points11, Dv, Full, 12) with { DvMapMode = DvMapMode.Relative },
        ["g11_dv_abs"] = Grey(GreyscaleSet.Points11, Dv, Limited, 12) with { DvMapMode = DvMapMode.Absolute },
        ["g2_sdr_rgb_full8"] = Grey(GreyscaleSet.TwoPoint, Sdr, Full, 8, TargetGamma.Gamma24),
        ["g2_sdr_ycc_lim10"] = Grey(GreyscaleSet.TwoPoint, Sdr, Limited, 10, TargetGamma.Gamma24) with
        {
            ColorFormat = 1, TwoPointLow = 20, TwoPointHigh = 109,
        },
        ["g2_sdr_ycc_full8"] = Grey(GreyscaleSet.TwoPoint, Sdr, Full, 8, TargetGamma.Gamma24) with
        {
            ColorFormat = 2, TwoPointLow = 80.5, TwoPointHigh = 40,
        },
        ["g2_hdr_rgb_full10"] = Grey(GreyscaleSet.TwoPoint, Hdr, Full, 10, TargetGamma.St2084) with
        {
            TwoPointLow = 120, TwoPointHigh = 130,
        },
        ["g2_dv"] = Grey(GreyscaleSet.TwoPoint, Dv, Full, 12) with { ColorFormat = 1, TwoPointLow = 5, TwoPointHigh = 105 },
        ["lg26_sdr_lim10_rgb"] = Grey(GreyscaleSet.Lg26, Sdr, Limited, 10),
        ["lg26_sdr_lim10_ycc"] = Grey(GreyscaleSet.Lg26, Sdr, Limited, 10, TargetGamma.Gamma22) with { ColorFormat = 1 },
        ["lg26_sdr_full10"] = Grey(GreyscaleSet.Lg26, Sdr, Full, 10, TargetGamma.Gamma24) with { PatternRange = Limited },
        ["lg26_sdr_lim8_ycc"] = Grey(GreyscaleSet.Lg26, Sdr, Limited, 8, TargetGamma.Srgb) with { ColorFormat = 2 },
        ["lg26_sdr_full8"] = Grey(GreyscaleSet.Lg26, Sdr, Full, 8, TargetGamma.Gamma24),
        ["lg26_hdr_lim10"] = Grey(GreyscaleSet.Lg26, Hdr, Limited, 10, TargetGamma.St2084),
        ["lg26_hdr_lim8"] = Grey(GreyscaleSet.Lg26, Hdr, Limited, 8, TargetGamma.St2084),
        ["lg26_dv"] = Grey(GreyscaleSet.Lg26, Dv, Full, 12),
        ["g11_custom"] = Grey(GreyscaleSet.Points11, Sdr, Full, 8, TargetGamma.Gamma24) with
        {
            CustomStimulus = [0, 12, 22, 28, 41, 50, 60, 70, 65, 90, 120],
            CustomStimulusR = [0, 11, 22, 28, 41, 50, 60, 70, 65, 90, 100],
        },
        ["g11_custom_hdr"] = Grey(GreyscaleSet.Points11, Hdr, Full, 10, TargetGamma.St2084) with
        {
            CustomStimulus = [0, 12, 22, 28, 41, 50, 60, 70, 80, 90, 100],
        },

        ["c30_sdr_full8_24"] = Colors(ColorSet.ColorCheckerClassic, Sdr, Full, 8, TargetGamma.Gamma24),
        ["c30_sdr_lim10_bt1886"] = Colors(ColorSet.ColorCheckerClassic, Sdr, Limited, 10),
        ["c30_sdr_full8_srgb_p3"] = Colors(ColorSet.ColorCheckerClassic, Sdr, Full, 8, TargetGamma.Srgb) with { TargetGamut = "p3d65" },
        ["c30_sdr_2020c_22"] = Colors(ColorSet.ColorCheckerClassic, Sdr, Full, 8, TargetGamma.Gamma22) with { Bt2020Container = true },
        ["c30_sdr_customwhite"] = Colors(ColorSet.ColorCheckerClassic, Sdr, Full, 8, TargetGamma.Gamma24) with
        {
            CustomWhite = new Chromaticity(0.3, 0.31),
        },
        ["c30_sdr_p3dci"] = Colors(ColorSet.ColorCheckerClassic, Sdr, Full, 8, TargetGamma.Gamma24) with { TargetGamut = "p3dci" },
        ["c30_hdr_full10"] = Colors(ColorSet.ColorCheckerClassic, Hdr, Full, 10, TargetGamma.St2084),
        ["c30_hdr_lim10_w650"] = Colors(ColorSet.ColorCheckerClassic, Hdr, Limited, 10, TargetGamma.St2084) with
        {
            TargetWhiteNits = 650, TargetGamut = "bt2020",
        },
        ["c30_hdr_dci"] = Colors(ColorSet.ColorCheckerClassic, Hdr, Full, 10, TargetGamma.St2084) with
        {
            MaxLuminance = 4000, Primaries = MasteringPrimaries.P3Dci,
        },
        ["c30_hlg_full10"] = Colors(ColorSet.ColorCheckerClassic, Hlg, Full, 10),
        ["c30_hlg_p3"] = Colors(ColorSet.ColorCheckerClassic, Hlg, Full, 10) with
        {
            MaxLuminance = 600, Primaries = MasteringPrimaries.P3D65,
        },
        ["c30_dv_rel"] = Colors(ColorSet.ColorCheckerClassic, Dv, Full, 12) with { DvMapMode = DvMapMode.Relative },
        ["c30_dv_abs"] = Colors(ColorSet.ColorCheckerClassic, Dv, Full, 12) with { DvMapMode = DvMapMode.Absolute },
        ["c29_sdr_full8"] = Colors(ColorSet.HcfrGcdClassic, Sdr, Full, 8, TargetGamma.Gamma24),
        ["c29_sdr_lim10_p3"] = Colors(ColorSet.HcfrGcdClassic, Sdr, Limited, 10, TargetGamma.Gamma22) with { TargetGamut = "p3d65" },
        ["c29_hdr_full10"] = Colors(ColorSet.HcfrGcdClassic, Hdr, Full, 10, TargetGamma.St2084),
        ["c29_hlg_full10"] = Colors(ColorSet.HcfrGcdClassic, Hlg, Full, 10),
        ["c29_dv_rel"] = Colors(ColorSet.HcfrGcdClassic, Dv, Full, 12) with { DvMapMode = DvMapMode.Relative },
        ["c29_dv_abs"] = Colors(ColorSet.HcfrGcdClassic, Dv, Full, 12) with { DvMapMode = DvMapMode.Absolute },

        ["s24_sdr_full8_24"] = Sats(SaturationSet.Sweep, Sdr, Full, 8, TargetGamma.Gamma24),
        ["s24_sdr_lim10_srgb_p3"] = Sats(SaturationSet.Sweep, Sdr, Limited, 10, TargetGamma.Srgb) with { TargetGamut = "p3d65" },
        ["s24_hdr_full10"] = Sats(SaturationSet.Sweep, Hdr, Full, 10, TargetGamma.St2084),
        ["s24_hdr_lim10_w700"] = Sats(SaturationSet.Sweep, Hdr, Limited, 10, TargetGamma.St2084) with { TargetWhiteNits = 700 },
        ["s24_hlg_full10"] = Sats(SaturationSet.Sweep, Hlg, Full, 10),
        ["s24_dv_rel"] = Sats(SaturationSet.Sweep, Dv, Full, 12) with { DvMapMode = DvMapMode.Relative },
        ["s24_dv_abs"] = Sats(SaturationSet.Sweep, Dv, Full, 12) with { DvMapMode = DvMapMode.Absolute },
        ["s25_sdr_full8"] = Sats(SaturationSet.ConstantLuminance, Sdr, Full, 8, TargetGamma.Gamma24),
        ["s25_hdr_full10"] = Sats(SaturationSet.ConstantLuminance, Hdr, Full, 10, TargetGamma.St2084),
        ["s25_hlg_lim10"] = Sats(SaturationSet.ConstantLuminance, Hlg, Limited, 10),
        ["s25_dv_rel"] = Sats(SaturationSet.ConstantLuminance, Dv, Full, 12) with { DvMapMode = DvMapMode.Relative },
        ["s24_sdr_measured"] = Sats(SaturationSet.Sweep, Sdr, Limited, 8, TargetGamma.Gamma24) with
        {
            UseMeasuredWhite = true, UseMeasuredBlack = true,
        },

        ["lat3"] = new SeriesOptions { Type = SeriesType.Lattice, BitDepth = 8, Lattice = new LatticeOptions { Size = 3 } },
        ["lat4g"] = new SeriesOptions
        {
            Type = SeriesType.Lattice, Range = Limited, BitDepth = 10,
            Lattice = new LatticeOptions
            {
                Size = 4, GreyPoints = 5, ThresholdPercent = 10, Order = LatticeOrder.Grid, Reverse = true, LightSpacing = true,
            },
        },
        ["lat3pq"] = new SeriesOptions
        {
            Type = SeriesType.Lattice, Signal = Hdr, BitDepth = 10, Gamma = TargetGamma.St2084,
            Lattice = new LatticeOptions { Size = 3, GreyPoints = 3, LightSpacing = true, Pq = true, PeakNits = 600 },
        },
    };

    public static IEnumerable<object[]> CaseNames() => SpecFixtures.Rows.Keys.Select(k => new object[] { k });

    [Fact]
    public void Every_fixture_has_options_and_every_case_a_fixture()
    {
        Assert.Equal(SpecFixtures.Rows.Keys.OrderBy(k => k), Cases.Keys.OrderBy(k => k));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Series_matches_the_older_product(string name)
    {
        var options = Cases[name];
        var series = SeriesBuilder.Build(options);
        string[] rows = SpecFixtures.Rows[name].Split(';');
        Assert.Equal(rows.Length, series.Steps.Count);
        bool greyscale = options.Type == SeriesType.Greyscale;
        for (int i = 0; i < rows.Length; i++)
        {
            string[] f = rows[i].Split(',');
            var step = series.Steps[i];
            string where = $"{name} step {i} ({f[0]})";
            Assert.True(f[0] == step.Name, $"{where}: name {step.Name}");
            Assert.True(Parse(f[1]) == step.Patch.R && Parse(f[2]) == step.Patch.G && Parse(f[3]) == step.Patch.B,
                $"{where}: codes {step.Patch.R},{step.Patch.G},{step.Patch.B} expected {f[1]},{f[2]},{f[3]}");
            Assert.True((int)Parse(f[4]) == step.Patch.InputMax, $"{where}: input max {step.Patch.InputMax}");
            if (greyscale) Close(Parse(f[5]), step.NominalPercent, where + " slot");
            if (f[6] != "") Close(Parse(f[6]), step.StimulusPercent, where + " stimulus");
            if (f[7] != "") Close(Parse(f[7]), step.SaturationPercent, where + " saturation");
            else Assert.True(step.SaturationPercent is null, where + ": saturation set");
            if (f[8] != "")
            {
                Close(Parse(f[8]), step.TargetChromaticity?.X, where + " target x");
                Close(Parse(f[9]), step.TargetChromaticity?.Y, where + " target y");
            }
            else Assert.True(step.TargetChromaticity is null, where + ": target chromaticity set");
            if (f[10] != "") Close(Parse(f[10]), step.TargetRelativeLuminance, where + " target luminance");
            else Assert.True(step.TargetRelativeLuminance is null, where + ": target luminance set");
        }
    }

    private static double Parse(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    // The fixtures hold ten significant digits.
    private static void Close(double expected, double? actual, string what)
    {
        Assert.True(actual is not null, what + ": missing");
        double tolerance = Math.Max(1e-12, Math.Abs(expected) * 2e-9);
        Assert.True(Math.Abs(expected - actual!.Value) <= tolerance, $"{what}: {actual} expected {expected}");
    }
}
