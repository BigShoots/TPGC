using System.IO;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Series;
using Xunit;

namespace Tpgc.Calibration.Tests.Lut;

public class CustomLatticeSeriesFileTests
{
    [Fact]
    public void Export_then_import_keeps_every_setting_but_the_identifier()
    {
        var original = new CustomLatticeSeries
        {
            Id = 1004, Name = "Dense 12", Size = 12, GreyPoints = 21, SkipBelowPercent = 2.5,
            Order = LatticeOrder.Grid, Reverse = true, LightSpacing = true, SignalMode = "hdr10",
        };
        var text = CustomSeriesStore.Export([original]);
        Assert.Contains(CustomSeriesStore.FileFormat, text);
        Assert.DoesNotContain("1004", text);
        var back = Assert.Single(CustomSeriesStore.Import(text));
        Assert.Equal(original with { Id = 0 }, back);
    }

    [Fact]
    public void Import_accepts_a_bare_object_and_clamps_out_of_range_values()
    {
        var back = Assert.Single(CustomSeriesStore.Import("""{"name":"Huge [x]","size":99,"greyPoints":1,"skipBelowPercent":-5,"signalMode":"weird"}"""));
        Assert.Equal(50, back.Size);
        Assert.Equal(0, back.GreyPoints);
        Assert.Equal(0, back.SkipBelowPercent);
        Assert.Equal("Huge x", back.Name);
        Assert.Equal("sdr", back.SignalMode);
        Assert.Equal(LatticeOrder.Spread, back.Order);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"series":[]}""")]
    [InlineData("""[{"name":"no size"}]""")]
    public void Import_rejects_files_without_series(string text) =>
        Assert.Throws<InvalidDataException>(() => CustomSeriesStore.Import(text));
}
