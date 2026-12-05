using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Sessions;

public class HcfrChcTests
{
    private static SessionRecord Run(SeriesOptions options, string type, string title, DateTimeOffset started)
    {
        var series = SeriesBuilder.Build(options);
        var readings = series.Steps.Select((s, i) => new SessionReading
        {
            Name = s.Name, Kind = s.Kind, StimulusPercent = s.StimulusPercent, SaturationPercent = s.SaturationPercent,
            R = s.Patch.R, G = s.Patch.G, B = s.Patch.B, InputMax = s.Patch.InputMax,
            X = 0.95 * (i + 1), Y = i + 1, Z = 1.09 * (i + 1),
            IsWhiteReference = s.IsWhiteReference,
        }).ToList();
        return new SessionRecord { Title = title, Type = type, Signal = options.Signal, Started = started, Completed = true, Readings = readings };
    }

    [Fact]
    public void A_document_round_trips()
    {
        var doc = new ChcDocument { GeneratorRange = "limited", Notes = "Calibration by: \r\nNote: test\r\n" };
        doc.Grayscale.AddRange([new ChcColor(0.01, 0.01, 0.012), ChcColor.Invalid, new ChcColor(95, 100, 108)]);
        doc.Saturations["red"] = [ChcColor.Invalid, new ChcColor(20, 10, 1), new ChcColor(30, 15, 1), new ChcColor(35, 18, 1), new ChcColor(41, 21, 2)];
        doc.ColorChecker.Add(new ChcIndexedColor(6, new ChcColor(11, 10, 7)));
        doc.ColorChecker.Add(new ChcIndexedColor(20, new ChcColor(40, 21, 2)));
        doc.Fixed["onOffWhite"] = new ChcColor(95, 100, 108);
        doc.Preferences.GammaOffsetType = 5;
        var bytes = HcfrChc.Serialize(doc);
        var back = HcfrChc.Parse(bytes);
        Assert.Equal(17, back.MeasurementVersion);
        Assert.Equal("limited", back.GeneratorRange);
        Assert.Equal(3, back.Grayscale.Count);
        Assert.False(back.Grayscale[1].Valid);
        Assert.Equal(100, back.Grayscale[2].Y);
        Assert.Equal(5, back.Saturations["green"].Count);
        Assert.Equal([6, 20], back.ColorChecker.Select(c => c.Index));
        Assert.Equal(1000, back.ColorCheckerDeclared);
        Assert.True(back.Fixed["onOffWhite"].Valid);
        Assert.False(back.Fixed["redPrimary"].Valid);
        Assert.Equal(5, back.Preferences.GammaOffsetType);
        Assert.Equal(doc.Notes, back.Notes);
        Assert.Equal("full", HcfrChc.Parse(HcfrChc.Serialize(new ChcDocument { GeneratorRange = "full" })).GeneratorRange);
    }

    [Fact]
    public void Bad_files_are_refused_with_a_reason()
    {
        Assert.Throws<ChcFormatException>(() => HcfrChc.Parse(System.Text.Encoding.ASCII.GetBytes("NOTAFILE00000000")));
        var good = HcfrChc.Serialize(new ChcDocument());
        var cut = good.AsSpan(0, 200).ToArray();
        var error = Assert.Throws<ChcFormatException>(() => HcfrChc.Parse(cut));
        Assert.Contains("Unexpected end", error.Message);
    }

    [Theory]
    [InlineData(new double[] { 0, 10, 20, 100 }, 11)]
    [InlineData(new double[] { 0, 50, 100 }, 3)]
    [InlineData(new double[] { 0, 5, 10, 95, 100 }, 21)]
    [InlineData(new double[] { 0, 33.3, 100 }, 4)]
    [InlineData(new double[] { 0, 0.4, 100 }, 0)]
    public void The_greyscale_ladder_is_found(double[] stimuli, int expect) => Assert.Equal(expect, HcfrSessionMap.Ladder(stimuli));

    [Fact]
    public void Sdr_runs_export_and_import_back()
    {
        var t = new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);
        var records = new[]
        {
            Run(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points11 }, "greyscale", "Greyscale 11", t),
            Run(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points21 }, "greyscale", "Older greyscale", t.AddHours(-1)),
            Run(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance }, "saturations", "Saturation HCFR", t),
            Run(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.ColorCheckerClassic }, "colors", "ColorChecker Classic + primaries (30)", t),
            Run(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points11, Signal = SignalMode.Hdr10 }, "greyscale", "HDR grey", t),
        };
        var export = HcfrSessionMap.Export(records, SignalMode.Sdr, "full", t);
        Assert.Equal(["Greyscale 11", "Saturation HCFR", "ColorChecker Classic + primaries (30)"], export.Sources);
        Assert.Equal(11, export.Document.Grayscale.Count);
        Assert.All(export.Document.Saturations.Values, l => Assert.Equal(5, l.Count));
        // SDR native neutral chips go to free measurements; black, white and the 18 colours keep their slots.
        Assert.Equal(20, export.Document.ColorChecker.Count);
        Assert.Equal(4, export.Document.Free.Count);
        Assert.True(export.Document.Fixed["redPrimary"].Valid);
        Assert.True(export.Document.Fixed["onOffWhite"].Valid);
        Assert.Contains("Exported from TPGC", export.Document.Notes);

        var parsed = HcfrChc.Parse(HcfrChc.Serialize(export.Document));
        var import = HcfrSessionMap.Import(parsed, "test.chc", t);
        Assert.Equal(SignalMode.Sdr, import.Signal);
        Assert.Equal("full", import.RgbRange);
        var grey = import.Records.Single(r => r.Title.EndsWith("greyscale"));
        Assert.Equal(11, grey.Readings.Count);
        Assert.Equal(50, grey.Readings[5].StimulusPercent);
        var sat = import.Records.Single(r => r.Type == "saturations");
        Assert.Contains(sat.Readings, r => r.Kind == SeriesStepKind.Saturation && r.TargetX is not null);
        var colors = import.Records.Single(r => r.Title.EndsWith("ColorChecker"));
        Assert.Contains(colors.Readings, r => r.Name == "Dark Skin");
        Assert.Contains(colors.Readings, r => r.Name == "100% Red");
        Assert.Contains(import.Records, r => r.Title.EndsWith("free measurements") && r.Readings.Count == 4);
    }

    [Fact]
    public void Export_needs_runs_of_the_signal()
    {
        Assert.Throws<InvalidOperationException>(() => HcfrSessionMap.Export([], SignalMode.Sdr, "full", DateTimeOffset.Now));
    }
}
