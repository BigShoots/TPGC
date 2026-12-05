using System.Linq;
using Tpgc.Calibration.Series;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Series;

public class ColorCheckerSgTests
{
    [Fact]
    public void Sg_lab_converts_to_d65_with_bradford()
    {
        // 2B: Lab (33.02, 52.00, -10.30) under D50.
        var xyz = ColorCheckerPatches.Sg.Single(p => p.Name == "2B").ToD65Xyz();
        Assert.Equal(0.074075, xyz.Y, 4);
        var sum = xyz.X + xyz.Y + xyz.Z;
        Assert.Equal(0.41979, xyz.X / sum, 4);
        Assert.Equal(0.22476, xyz.Y / sum, 4);
    }

    [Fact]
    public void The_sg_table_has_96_patches_and_19_skin_names()
    {
        Assert.Equal(96, ColorCheckerPatches.Sg.Count);
        Assert.Equal(19, ColorCheckerPatches.SgSkinNames.Count);
        Assert.All(ColorCheckerPatches.SgSkinNames, n => Assert.Contains(ColorCheckerPatches.Sg, p => p.Name == n));
    }

    [Fact]
    public void Sg_series_keeps_full_code_anchors_and_drops_out_of_gamut_references()
    {
        var sdr = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerSg }).Steps;
        Assert.Equal("White", sdr[0].Name);
        Assert.True(sdr[0].IsWhiteReference);
        Assert.Contains(sdr, s => s.Name == "Black" && s.IsBlackReference);
        // BT.709 cannot hold every SG patch; BT.2020 holds more of them.
        Assert.InRange(sdr.Count, 60, 95);
        var wide = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerSg, TargetGamut = "bt2020" }).Steps;
        Assert.True(wide.Count > sdr.Count);
        Assert.True(wide.Count <= 96);
        // No gamut corners are appended.
        Assert.DoesNotContain(sdr, s => s.Name == "Cyan");
    }

    [Fact]
    public void Skin_series_is_a_subset_of_the_sg_names()
    {
        var skin = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerSgSkin }).Steps;
        Assert.InRange(skin.Count, 10, 19);
        Assert.All(skin, s => Assert.Contains(s.Name, ColorCheckerPatches.SgSkinNames));
    }

    [Fact]
    public void The_24_patch_sets_leave_out_the_gamut_corners()
    {
        var full = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors }).Steps;
        var classic = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, ColorPrimaries = false }).Steps;
        var hcfr = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic, ColorPrimaries = false }).Steps;
        Assert.Equal(30, full.Count);
        Assert.Equal(24, classic.Count);
        Assert.Equal(24, hcfr.Count);
        Assert.Equal(full.Take(24).Select(s => s.Name), classic.Select(s => s.Name));
    }

    [Fact]
    public void Sg_series_builds_for_hdr10()
    {
        var hdr = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerSg, Signal = SignalMode.Hdr10 }).Steps;
        Assert.True(hdr.Count > 60);
        Assert.All(hdr, s => Assert.InRange(s.TargetRelativeLuminance ?? 0, 0, 1.0001));
    }
}
