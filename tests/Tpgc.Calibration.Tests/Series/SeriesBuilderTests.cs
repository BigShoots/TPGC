using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Series;

/// <summary>Checks with values worked out by hand: counts, order, flags and the patch fields.</summary>
public class SeriesBuilderTests
{
    private static SeriesOptions Grey(GreyscaleSet set, SignalMode signal = SignalMode.Sdr,
        SignalRange range = SignalRange.Full, int bits = 8) => new()
    {
        Type = SeriesType.Greyscale,
        Greyscale = set,
        Signal = signal,
        Range = range,
        BitDepth = bits,
        Gamma = signal == SignalMode.Hdr10 ? TargetGamma.St2084 : TargetGamma.Gamma24,
    };

    [Theory]
    [InlineData(GreyscaleSet.TwoPoint, SignalMode.Sdr, SignalRange.Full, 2)]
    [InlineData(GreyscaleSet.Points11, SignalMode.Sdr, SignalRange.Full, 11)]
    [InlineData(GreyscaleSet.Points21, SignalMode.Sdr, SignalRange.Full, 21)]
    [InlineData(GreyscaleSet.Points30, SignalMode.Hdr10, SignalRange.Full, 30)]
    [InlineData(GreyscaleSet.Points30, SignalMode.Sdr, SignalRange.Full, 21)]
    [InlineData(GreyscaleSet.Points30, SignalMode.Hlg, SignalRange.Full, 21)]
    [InlineData(GreyscaleSet.Points101, SignalMode.Sdr, SignalRange.Full, 101)]
    [InlineData(GreyscaleSet.Lg26, SignalMode.Sdr, SignalRange.Limited, 28)]
    [InlineData(GreyscaleSet.Lg26, SignalMode.Sdr, SignalRange.Full, 28)]
    [InlineData(GreyscaleSet.Lg26, SignalMode.Hdr10, SignalRange.Limited, 21)]
    [InlineData(GreyscaleSet.Lg26, SignalMode.DolbyVision, SignalRange.Full, 21)]
    public void Greyscale_sets_have_the_expected_number_of_steps(GreyscaleSet set, SignalMode signal, SignalRange range, int count)
    {
        var series = SeriesBuilder.Build(Grey(set, signal, range, 10));
        Assert.Equal(count, series.Steps.Count);
        Assert.Equal("greyscale", series.Type);
        Assert.Equal(signal, series.Signal);
        Assert.All(series.Steps, s => Assert.Equal(SeriesStepKind.Greyscale, s.Kind));
    }

    [Theory]
    [InlineData(SeriesType.Colors, ColorSet.ColorCheckerClassic, SaturationSet.Sweep, 30)]
    [InlineData(SeriesType.Colors, ColorSet.HcfrGcdClassic, SaturationSet.Sweep, 30)]
    [InlineData(SeriesType.Saturations, ColorSet.ColorCheckerClassic, SaturationSet.Sweep, 25)]
    [InlineData(SeriesType.Saturations, ColorSet.ColorCheckerClassic, SaturationSet.ConstantLuminance, 31)]
    public void Colour_series_have_the_expected_number_of_steps(SeriesType type, ColorSet colors, SaturationSet saturations, int count)
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = type, Colors = colors, Saturations = saturations });
        Assert.Equal(count, series.Steps.Count);
    }

    [Fact]
    public void Point_counts_map_to_sets_as_in_the_older_product()
    {
        Assert.Equal(GreyscaleSet.TwoPoint, SeriesBuilder.GreyscaleSetForPoints(2, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Points11, SeriesBuilder.GreyscaleSetForPoints(11, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Points21, SeriesBuilder.GreyscaleSetForPoints(21, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Points101, SeriesBuilder.GreyscaleSetForPoints(100, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Points101, SeriesBuilder.GreyscaleSetForPoints(256, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Points30, SeriesBuilder.GreyscaleSetForPoints(30, SignalMode.Hdr10));
        Assert.Equal(GreyscaleSet.Points21, SeriesBuilder.GreyscaleSetForPoints(30, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Lg26, SeriesBuilder.GreyscaleSetForPoints(26, SignalMode.Sdr, lgLadder: true));
        Assert.Equal(GreyscaleSet.Points21, SeriesBuilder.GreyscaleSetForPoints(26, SignalMode.Sdr));
        Assert.Equal(GreyscaleSet.Points21, SeriesBuilder.GreyscaleSetForPoints(17, SignalMode.Sdr));
        Assert.Equal(ColorSet.HcfrGcdClassic, SeriesBuilder.ColorSetForPoints(29));
        Assert.Equal(ColorSet.ColorCheckerClassic, SeriesBuilder.ColorSetForPoints(30));
        Assert.Equal(SaturationSet.ConstantLuminance, SeriesBuilder.SaturationSetForPoints(25));
        Assert.Equal(SaturationSet.Sweep, SeriesBuilder.SaturationSetForPoints(24));
    }

    [Fact]
    public void Greyscale_starts_with_white_then_rises_from_black()
    {
        var steps = SeriesBuilder.Build(Grey(GreyscaleSet.Points101)).Steps;
        Assert.Equal("100%", steps[0].Name);
        Assert.True(steps[0].IsWhiteReference);
        Assert.Equal("0%", steps[1].Name);
        Assert.True(steps[1].IsBlackReference);
        Assert.Equal(Enumerable.Range(0, 100).Select(i => (double?)i), steps.Skip(1).Select(s => s.NominalPercent));
        Assert.Single(steps, s => s.IsWhiteReference);
        Assert.Single(steps, s => s.IsBlackReference);
        // 50 % of 255 is 127.5, which rounds up.
        var half = steps.Single(s => s.Name == "50%");
        Assert.Equal(128, half.Patch.R);
        Assert.Equal(Math.Pow(128 / 255.0, 2.4), half.TargetRelativeLuminance!.Value, 12);
        Assert.Null(half.TargetChromaticity);
    }

    [Fact]
    public void Content_light_level_follows_the_mastering_peak_when_not_set()
    {
        var options = Grey(GreyscaleSet.Points11, SignalMode.Hdr10, SignalRange.Limited, 10) with { MaxLuminance = 4000 };
        Assert.Equal(4000, SeriesBuilder.Build(options).Steps[0].Patch.MaxCll);
    }

    [Fact]
    public void Patches_carry_the_window_signal_and_metadata()
    {
        var options = Grey(GreyscaleSet.Points11, SignalMode.Hdr10, SignalRange.Limited, 10) with
        {
            WindowPercent = 18, AplPercent = 25, MaxLuminance = 4000, MinLuminance = 0.0005, MaxCll = 3000, MaxFall = 300,
        };
        var step = SeriesBuilder.Build(options).Steps[0];
        Assert.Equal("100%", step.Patch.Name);
        Assert.Equal(940, step.Patch.R);
        Assert.Equal(1023, step.Patch.InputMax);
        Assert.Equal(18, step.Patch.WindowPercent);
        Assert.Equal(25, step.Patch.AplPercent);
        Assert.Equal(SignalMode.Hdr10, step.Patch.Signal);
        Assert.Equal(SignalRange.Limited, step.Patch.Range);
        Assert.Equal(4000, step.Patch.MaxLuminance);
        Assert.Equal(0.0005, step.Patch.MinLuminance);
        Assert.Equal(3000, step.Patch.MaxCll);
        Assert.Equal(300, step.Patch.MaxFall);
        // HDR greyscale targets are not known until white has been measured.
        Assert.Null(step.TargetRelativeLuminance);
    }

    [Fact]
    public void Dolby_vision_patches_are_twelve_bit_limited_whatever_the_range()
    {
        var grey = SeriesBuilder.Build(Grey(GreyscaleSet.Points11, SignalMode.DolbyVision, SignalRange.Full, 8)).Steps[0];
        Assert.Equal(3760, grey.Patch.G);
        Assert.Equal(4095, grey.Patch.InputMax);
        Assert.Equal(SignalRange.Limited, grey.Patch.Range);
        var color = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Signal = SignalMode.DolbyVision }).Steps[1];
        Assert.Equal("Black", color.Name);
        Assert.Equal(256, color.Patch.G);
        Assert.Equal(SignalRange.Limited, color.Patch.Range);
    }

    [Theory]
    [InlineData(10, new[] { 0, 14, 20, 28, 41, 51, 72, 102, 153, 205, 256, 307, 358, 409, 460, 512, 614, 716, 818, 921, 1023 })]
    [InlineData(8, new[] { 0, 4, 5, 7, 10, 13, 18, 26, 38, 51, 64, 77, 89, 102, 115, 128, 153, 179, 204, 230, 255 })]
    public void Lg_hdr_ladder_in_full_range_uses_the_full_range_table(int bits, int[] codes)
    {
        // The older product limits these codes to the legal range, which collapses the lowest
        // slots onto black and stops white at legal white. The builder sends the table as it is.
        var steps = SeriesBuilder.Build(Grey(GreyscaleSet.Lg26, SignalMode.Hdr10, SignalRange.Full, bits)).Steps;
        Assert.Equal(codes.Select(c => (double)c), steps.Select(s => s.Patch.G));
        Assert.Equal(bits == 10 ? 1023 : 255, steps[0].Patch.InputMax);
        Assert.Equal(SignalRange.Full, steps[0].Patch.Range);
        Assert.Equal(0, steps[0].NominalPercent);
        Assert.True(steps[0].IsBlackReference);
        Assert.Equal(100, steps[^1].NominalPercent);
        Assert.True(steps[^1].IsWhiteReference);
    }

    [Fact]
    public void Lg_sdr_full_ladder_reads_the_mid_points_twice()
    {
        var steps = SeriesBuilder.Build(Grey(GreyscaleSet.Lg26, bits: 10)).Steps;
        Assert.Equal(new double?[] { 0, 100, 50, 25, 75, 95, 90, 85, 80, 75 }, steps.Take(10).Select(s => s.NominalPercent));
        Assert.Equal(2, steps.Count(s => s.NominalPercent == 75));
        Assert.Equal(2, steps.Count(s => s.NominalPercent == 50));
        Assert.Equal(2, steps.Count(s => s.NominalPercent == 25));
        Assert.Equal(2.3, steps[^1].NominalPercent);
        Assert.All(steps, s => Assert.Equal(Illuminants.D65, s.TargetChromaticity));
    }

    [Fact]
    public void Lg_sdr_limited_ycbcr_ladder_reaches_the_top_of_the_container()
    {
        var steps = SeriesBuilder.Build(Grey(GreyscaleSet.Lg26, SignalMode.Sdr, SignalRange.Limited, 10) with { ColorFormat = 1 }).Steps;
        Assert.Equal(new double?[] { 100, 0, 2.3 }, steps.Take(3).Select(s => s.NominalPercent));
        Assert.Equal(new double?[] { 99, 105, 109 }, steps.Skip(25).Select(s => s.NominalPercent));
        Assert.Equal(940, steps[0].Patch.G);
        // 109 % is 1023, taken back as (1023 - 64) / 876 = 109.47 %, and sent as the top code.
        Assert.Equal(1023, steps[^1].Patch.G);
        Assert.Equal((1023 - 64) * 100.0 / 876, steps[^1].StimulusPercent!.Value, 12);
        // Legal white against a peak at 109 %.
        Assert.Equal(Math.Pow(100 / 109.0, 2.4), steps[0].TargetRelativeLuminance!.Value, 12);
    }

    [Fact]
    public void Slots_are_available_for_matching_custom_lists()
    {
        Assert.Equal(new double[] { 0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 },
            SeriesBuilder.GreyscaleSlots(Grey(GreyscaleSet.Points11)));
        Assert.Equal(new double[] { 30, 100 }, SeriesBuilder.GreyscaleSlots(Grey(GreyscaleSet.TwoPoint)));
        Assert.Equal(28, SeriesBuilder.GreyscaleSlots(Grey(GreyscaleSet.Lg26, range: SignalRange.Limited)).Count);
    }

    [Fact]
    public void Greyscale_steps_are_judged_at_the_signal_their_code_carries()
    {
        // 8-bit full: 10 % is code 26, which carries 26/255 = 10.196 %.
        var full = SeriesBuilder.Build(Grey(GreyscaleSet.Points11)).Steps;
        Assert.Equal(26 / 255.0 * 100, full.Single(s => s.Name == "10%").SignalPercent!.Value, 9);
        Assert.Equal(100, full.Single(s => s.Name == "100%").SignalPercent!.Value, 9);
        Assert.Equal(0, full.Single(s => s.Name == "0%").SignalPercent!.Value, 9);
        // 8-bit limited: 10 % is code 38, (38 - 16) / 219.
        var limited = SeriesBuilder.Build(Grey(GreyscaleSet.Points11, range: SignalRange.Limited)).Steps;
        Assert.Equal(22 / 219.0 * 100, limited.Single(s => s.Name == "10%").SignalPercent!.Value, 9);
        // 10-bit limited: 10 % is code 152, (152 - 64) / 876.
        var ten = SeriesBuilder.Build(Grey(GreyscaleSet.Points11, range: SignalRange.Limited, bits: 10)).Steps;
        Assert.Equal(88 / 876.0 * 100, ten.Single(s => s.Name == "10%").SignalPercent!.Value, 9);
        // The LG ladders keep their own stimulus.
        Assert.All(SeriesBuilder.Build(Grey(GreyscaleSet.Lg26)).Steps, s => Assert.Null(s.SignalPercent));
    }

    [Fact]
    public void A_custom_greyscale_is_judged_on_its_slot()
    {
        var custom = SeriesBuilder.Build(Grey(GreyscaleSet.Points11) with { CustomStimulus = [0, 12, 21, 33, 40, 52, 60, 71, 80, 90, 100] }).Steps;
        Assert.Equal(12, custom.Single(s => s.Name == "10%").StimulusPercent!.Value, 9);
        Assert.All(custom, s => Assert.Equal(s.NominalPercent, s.SignalPercent));
    }

    [Fact]
    public void A_custom_list_of_the_wrong_length_leaves_the_codes_alone()
    {
        var plain = SeriesBuilder.Build(Grey(GreyscaleSet.Points11)).Steps;
        var custom = SeriesBuilder.Build(Grey(GreyscaleSet.Points11) with { CustomStimulus = [0, 50, 100] }).Steps;
        Assert.Equal(plain.Select(s => s.Patch.G), custom.Select(s => s.Patch.G));
        // The target of a custom greyscale sits on the slot, not on the rounded code.
        Assert.Equal(Math.Pow(0.5, 2.4), custom.Single(s => s.Name == "50%").TargetRelativeLuminance!.Value, 12);
    }

    [Fact]
    public void Colour_series_marks_references_and_kinds()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors });
        var steps = series.Steps;
        Assert.Equal("colors", series.Type);
        Assert.Equal(new[] { "White", "Black", "Gray 35", "Gray 50", "Gray 65", "Gray 80", "Dark Skin" },
            steps.Take(7).Select(s => s.Name));
        Assert.True(steps[0].IsWhiteReference);
        Assert.True(steps[1].IsBlackReference);
        Assert.All(steps.Take(24), s => Assert.Equal(SeriesStepKind.ColorChecker, s.Kind));
        Assert.Equal(new[] { "100% Red", "100% Green", "100% Blue", "100% Cyan", "100% Magenta", "100% Yellow" },
            steps.Skip(24).Select(s => s.Name));
        Assert.All(steps.Skip(24).Take(3), s => Assert.Equal(SeriesStepKind.Primary, s.Kind));
        Assert.All(steps.Skip(27), s => Assert.Equal(SeriesStepKind.Secondary, s.Kind));
        Assert.All(steps.Skip(24), s => Assert.Equal(100, s.SaturationPercent));
        // BT.709 red at 75 % signal: code 191 of 255, and the red primary as the target.
        Assert.Equal((191d, 0d, 0d), (steps[24].Patch.R, steps[24].Patch.G, steps[24].Patch.B));
        Assert.Equal(0.64, steps[24].TargetChromaticity!.Value.X, 6);
        Assert.Equal(0.33, steps[24].TargetChromaticity!.Value.Y, 6);
    }

    [Fact]
    public void Measured_references_already_in_a_colour_series_stay_in_front()
    {
        var plain = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors }).Steps;
        var measured = SeriesBuilder.Build(new SeriesOptions
        {
            Type = SeriesType.Colors, UseMeasuredWhite = true, UseMeasuredBlack = true,
        }).Steps;
        Assert.Equal(plain.Select(s => s.Name), measured.Select(s => s.Name));
    }

    [Fact]
    public void A_saturation_sweep_gets_a_black_reference_when_black_is_to_be_measured()
    {
        var options = new SeriesOptions { Type = SeriesType.Saturations, Range = SignalRange.Limited, UseMeasuredBlack = true };
        var steps = SeriesBuilder.Build(options).Steps;
        Assert.Equal(26, steps.Count);
        Assert.Equal("Black Ref", steps[0].Name);
        Assert.Equal(SeriesStepKind.Reference, steps[0].Kind);
        Assert.True(steps[0].IsBlackReference);
        Assert.Equal(16, steps[0].Patch.G);
        Assert.Equal("White", steps[1].Name);
        Assert.True(steps[1].IsWhiteReference);
        Assert.Equal("Red 25%", steps[2].Name);
        Assert.Equal(SeriesStepKind.Saturation, steps[2].Kind);
        Assert.Equal(25, steps[2].SaturationPercent);

        var saved = SeriesBuilder.Build(options with { HasSavedBlackReference = true }).Steps;
        Assert.Equal(25, saved.Count);
        Assert.Equal("White", saved[0].Name);
    }

    [Fact]
    public void Lattice_leads_with_the_corners_and_can_drop_dark_nodes()
    {
        var all = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Lattice, Lattice = new LatticeOptions { Size = 3 } });
        Assert.Equal("lattice", all.Type);
        Assert.Equal(27, all.Steps.Count);
        Assert.Equal(new[] { "100/100/100", "100/0/0", "0/100/0", "0/0/100", "0/0/0" }, all.Steps.Take(5).Select(s => s.Name));
        Assert.True(all.Steps[0].IsWhiteReference);
        Assert.True(all.Steps[4].IsBlackReference);
        Assert.Equal(27, all.Steps.Select(s => s.Name).Distinct().Count());

        // With a 5 % threshold the nodes 0/0/0 (luma 0 %) and 0/0/50 (3.6 %) fall away; blue (7.2 %) stays.
        var bright = SeriesBuilder.Build(new SeriesOptions
        {
            Type = SeriesType.Lattice, Lattice = new LatticeOptions { Size = 3, ThresholdPercent = 5, Order = LatticeOrder.Grid },
        });
        Assert.Equal(25, bright.Steps.Count);
        Assert.DoesNotContain(bright.Steps, s => s.Name is "0/0/0" or "0/0/50");
    }

    [Fact]
    public void A_lattice_with_a_grey_ramp_has_one_white_reference()
    {
        var steps = SeriesBuilder.Build(new SeriesOptions
        {
            Type = SeriesType.Lattice, Lattice = new LatticeOptions { Size = 3, GreyPoints = 3 },
        }).Steps;
        Assert.Equal(new[] { "G 100%", "G 0%", "G 50%", "100/100/100" }, steps.Take(4).Select(s => s.Name));
        Assert.Single(steps, s => s.IsWhiteReference);
        Assert.Single(steps, s => s.IsBlackReference);
        Assert.True(steps[0].IsWhiteReference);
        Assert.True(steps[1].IsBlackReference);
    }

    [Fact]
    public void Reference_tables_hold_the_classic_patch_set()
    {
        Assert.Equal(4, ColorCheckerPatches.ClassicNeutrals.Count);
        Assert.Equal(18, ColorCheckerPatches.ClassicColors.Count);
        Assert.Equal(22, ColorCheckerPatches.HcfrGcdClassic.Count);
        Assert.Equal(ColorCheckerPatches.ClassicNeutrals.Select(p => p.Name).Concat(ColorCheckerPatches.ClassicColors.Select(p => p.Name)),
            ColorCheckerPatches.HcfrGcdClassic.Select(p => p.Name));
        Assert.Equal(3, ColorCheckerPatches.GamutCorners.Count(p => p.IsPrimary));
        Assert.All(ColorCheckerPatches.ClassicColors, p => Assert.True(p.Chromaticity.IsValid && p.Luminance is > 0 and < 1));
    }

    [Fact]
    public void Values_that_cannot_be_built_are_refused()
    {
        Assert.Throws<ArgumentException>(() => SeriesBuilder.Build(new SeriesOptions { BitDepth = 9 }));
        Assert.Throws<ArgumentException>(() => SeriesBuilder.Build(new SeriesOptions { ColorFormat = 3 }));
        Assert.Throws<ArgumentException>(() => SeriesBuilder.Build(new SeriesOptions { WindowPercent = 0 }));
        Assert.Throws<ArgumentException>(() => SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, TargetGamut = "rec601" }));
        Assert.Throws<ArgumentNullException>(() => SeriesBuilder.Build(null!));
    }
}
