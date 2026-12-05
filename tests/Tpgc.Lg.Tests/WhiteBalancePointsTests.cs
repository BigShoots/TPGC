using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration.Greyscale;
using Xunit;

namespace Tpgc.Lg.Tests;

public class WhiteBalancePointsTests
{
    [Fact]
    public void Steps_map_to_the_22_points_black_is_read_only_and_others_unsupported()
    {
        Assert.Equal(22, LgWhiteBalancePoints.Levels.Count);
        var t = LgWhiteBalancePoints.Target(7.5);
        Assert.True(t.IsAdjustable);
        Assert.Equal(2, t.Index);
        Assert.Equal("7.5%", t.Label);
        Assert.Equal(21, LgWhiteBalancePoints.Target(100).Index);
        Assert.Equal(LgWhiteBalanceTargetKind.ReadOnly, LgWhiteBalancePoints.Target(0).Kind);
        Assert.Equal(LgWhiteBalanceTargetKind.Unsupported, LgWhiteBalancePoints.Target(3.3).Kind);
        Assert.Equal(LgWhiteBalanceTargetKind.Unsupported, LgWhiteBalancePoints.Target(109).Kind);
    }

    [Fact]
    public void Menu_values_are_whole_units_inside_the_range()
    {
        Assert.Equal(3, LgWhiteBalancePoints.MenuValue(2.5));
        Assert.Equal(-3, LgWhiteBalancePoints.MenuValue(-2.5));
        Assert.Equal(50, LgWhiteBalancePoints.MenuValue(80));
        Assert.Equal(-50, LgWhiteBalancePoints.MenuValue(-51));
        Assert.Equal(0, LgWhiteBalancePoints.MenuValue(double.NaN));
        Assert.Equal("+4", LgWhiteBalancePoints.Format(4));
        Assert.Equal("-2", LgWhiteBalancePoints.Format(-2));
        Assert.Equal("0", LgWhiteBalancePoints.Format(0));
        Assert.Equal("Brightness", LgWhiteBalancePoints.ChannelLabel("lum"));
        Assert.Equal("G", LgWhiteBalancePoints.ChannelLabel("g"));
    }

    private static JsonObject Picture(bool withLuminance)
    {
        JsonArray Table(int seed) => new(Enumerable.Range(0, 22).Select(i => (JsonNode?)JsonValue.Create(i == 11 ? seed : 0)).ToArray());
        var picture = new JsonObject
        {
            ["pictureMode"] = "expert1",
            ["whiteBalanceRed"] = Table(2),
            ["whiteBalanceGreen"] = Table(-1),
            // Some firmware answers with strings.
            ["whiteBalanceBlue"] = new JsonArray(Enumerable.Range(0, 22).Select(i => (JsonNode?)JsonValue.Create(i == 11 ? "-4" : "0")).ToArray()),
        };
        if (withLuminance) picture["adjustingLuminance"] = Table(5);
        return picture;
    }

    [Fact]
    public void Reads_values_including_string_tables()
    {
        var picture = Picture(true);
        Assert.Equal(2, LgWhiteBalancePoints.Read(picture, "whiteBalanceRed", 11));
        Assert.Equal(-4, LgWhiteBalancePoints.Read(picture, "whiteBalanceBlue", 11));
        Assert.Null(LgWhiteBalancePoints.Read(picture, "whiteBalanceBlue", 30));
        Assert.True(LgWhiteBalancePoints.Supports(picture, "adjustingLuminance"));
        Assert.False(LgWhiteBalancePoints.Supports(Picture(false), "adjustingLuminance"));
    }

    [Fact]
    public void A_write_changes_one_channel_of_one_point_and_carries_the_other_tables()
    {
        var picture = Picture(false);
        var target = LgWhiteBalancePoints.Target(50);
        var settings = LgWhiteBalancePoints.BuildWrite(picture, target, "g", 0)!;
        Assert.Equal("22", (string?)settings["whiteBalanceMethod"]);
        Assert.Equal("50", (string?)settings["whiteBalanceIre"]);
        Assert.Equal(0, (int)settings["whiteBalanceGreen"]![11]!);
        Assert.Equal(2, (int)settings["whiteBalanceRed"]![11]!);
        Assert.Equal(-4, (int)settings["whiteBalanceBlue"]![11]!);
        Assert.False(settings.ContainsKey("adjustingLuminance"));
        // The source picture is left alone until the write is accepted.
        Assert.Equal(-1, LgWhiteBalancePoints.Read(picture, "whiteBalanceGreen", 11));
        var merged = LgWhiteBalancePoints.Merge(picture, settings);
        Assert.Equal(0, LgWhiteBalancePoints.Read(merged, "whiteBalanceGreen", 11));
        Assert.Equal("expert1", (string?)merged["pictureMode"]);
    }

    [Fact]
    public void No_write_for_black_a_missing_table_or_an_unknown_channel()
    {
        var picture = Picture(false);
        Assert.Null(LgWhiteBalancePoints.BuildWrite(picture, LgWhiteBalancePoints.Target(0), "r", 1));
        Assert.Null(LgWhiteBalancePoints.BuildWrite(picture, LgWhiteBalancePoints.Target(50), "lum", 1));
        Assert.Null(LgWhiteBalancePoints.BuildWrite(picture, LgWhiteBalancePoints.Target(50), "x", 1));
        var withLum = LgWhiteBalancePoints.BuildWrite(Picture(true), LgWhiteBalancePoints.Target(50), "lum", 60)!;
        Assert.Equal(50, (int)withLum["adjustingLuminance"]![11]!);
    }
}
