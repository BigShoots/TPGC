using Tpgc.Core.Color;

namespace Tpgc.Tests.Color;

public class ConeChromaticityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equal_energy_white_sits_at_relative_cone_troland_origin(bool ten)
    {
        var mb = ConeChromaticity.FromXyz(new CieXyz(1, 1, 1), ten)!.Value;
        Assert.Equal(0.66, mb.L, 6);
        Assert.Equal(1.0, mb.S, 5);
    }

    [Theory]
    [InlineData(false, 0.3134524493, 0.3308018280)]
    [InlineData(true, 0.3137862795, 0.3312747630)]
    public void D65_in_the_170_2_observer_matches_the_published_mb_coordinates(bool ten, double x, double y)
    {
        var mb = ConeChromaticity.FromXy(x, y, ten)!.Value;
        var d65 = ConeChromaticity.D65(ten);
        Assert.Equal(d65.L, mb.L, 2e-5);
        Assert.Equal(d65.S, mb.S, 1e-3);
    }

    [Fact]
    public void Mb_and_xy_round_trip()
    {
        foreach (var (x, y) in new[] { (0.64, 0.33), (0.30, 0.60), (0.15, 0.06), (0.3127, 0.329) })
        {
            var mb = ConeChromaticity.FromXy(x, y)!.Value;
            var (bx, by) = ConeChromaticity.ToXy(mb.L, mb.S);
            Assert.Equal(x, bx, 6);
            Assert.Equal(y, by, 6);
        }
    }

    [Fact]
    public void Opponent_space_is_centred_on_d65_and_inverts()
    {
        var white = ConeChromaticity.D65(false);
        var (ox, oy) = ConeChromaticity.ToOpponent(white.L, white.S);
        Assert.Equal(0, ox, 9);
        Assert.Equal(0, oy, 9);
        var red = ConeChromaticity.FromXy(0.64, 0.33)!.Value;
        var (rx, ry) = ConeChromaticity.ToOpponent(red.L, red.S);
        Assert.True(rx > 0 && ry < 0, "Red is L-heavy and S-poor");
        var (l, s) = ConeChromaticity.FromOpponent(rx, ry);
        Assert.Equal(red.L, l, 9);
        Assert.Equal(red.S, s, 9);
    }

    private static bool Inside(IReadOnlyList<(double A, double B)> poly, double a, double b)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (ai, bi) = poly[i];
            var (aj, bj) = poly[j];
            if ((bi > b) != (bj > b) && a < (aj - ai) * (b - bi) / (bj - bi) + ai) inside = !inside;
        }
        return inside;
    }

    [Fact]
    public void Display_locus_encloses_white_and_the_bt709_primaries()
    {
        var locus = ConeChromaticity.DisplayLocus();
        Assert.Equal(66, locus.Count);
        foreach (var (x, y) in new[] { (0.3127, 0.329), (0.64, 0.33), (0.30, 0.60), (0.15, 0.06) })
        {
            var mb = ConeChromaticity.FromXy(x, y)!.Value;
            Assert.True(Inside(locus, mb.L, mb.S), $"{x},{y}");
        }
        var opp = ConeChromaticity.OpponentLocus();
        Assert.True(Inside(opp, 0, 0));
    }

    [Fact]
    public void Paper_coordinates_map_equal_energy_to_itself_and_name_their_focal_colours()
    {
        var (l, s) = ConeChromaticity.PaperToChart(0.66, 1.0);
        Assert.Equal(0.66, l, 6);
        Assert.Equal(1.0, s, 5);
        foreach (var focal in ConeChromaticity.PaperFocalColours)
        {
            Assert.True(ConeChromaticity.PaperGamutContains(focal.L, focal.S), focal.Name);
            Assert.Equal(focal.Name, ConeChromaticity.PaperRegion(focal.L, focal.S));
        }
        Assert.False(ConeChromaticity.PaperGamutContains(0.66, 3.5));
    }
}
