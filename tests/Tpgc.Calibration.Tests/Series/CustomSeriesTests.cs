using System;
using System.Linq;
using System.Text;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Series;

public class CustomSeriesCodesTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(16, 64)]
    [InlineData(128, 512)]
    [InlineData(235, 940)]
    [InlineData(254, 1016)]
    [InlineData(255, 1023)]
    public void Eight_bit_to_ten_bit_keeps_full_scale(int code8, int code10) =>
        Assert.Equal(code10, CustomSeriesCodes.To10(code8));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 1)]
    [InlineData(6, 2)]
    [InlineData(64, 16)]
    [InlineData(940, 235)]
    [InlineData(1020, 255)]
    [InlineData(1023, 255)]
    public void Ten_bit_to_eight_bit_rounds_halves_up(int code10, int code8) =>
        Assert.Equal(code8, CustomSeriesCodes.To8(code10));

    [Fact]
    public void Clamp_rounds_and_limits()
    {
        Assert.Equal(0, CustomSeriesCodes.Clamp(-4, 255));
        Assert.Equal(255, CustomSeriesCodes.Clamp(300, 255));
        Assert.Equal(13, CustomSeriesCodes.Clamp(12.5, 255));
        Assert.Equal(0, CustomSeriesCodes.Clamp(double.NaN, 255));
    }

    [Fact]
    public void Sanitize_prefers_ten_bit_and_cleans_names_and_targets()
    {
        var p = CustomSeriesPatch.Sanitize("  [Red], \"one\" {x}\\  ", 3, [10, 20, 30], [400, null, 1023], 12000, 0.64001, 0.33);
        Assert.Equal("Red one x", p.Name);
        Assert.Equal((400, 100), (p.R10, p.R8));
        Assert.Equal((20, 80), (p.G8, p.G10));
        Assert.Equal((1023, 255), (p.B10, p.B8));
        Assert.Equal(10000, p.TargetNits);
        Assert.Equal(0.64, p.TargetX);
        Assert.Equal(0.33, p.TargetY);

        var blank = CustomSeriesPatch.Sanitize("", 7, [1, 1, 1], [null, null, null], 0, 0.3, null);
        Assert.Equal("Patch 7", blank.Name);
        Assert.Null(blank.TargetNits);
        Assert.Null(blank.TargetX);
        Assert.Null(blank.TargetY);
        Assert.Equal(40, CustomSeriesPatch.Sanitize(new string('a', 60), 0, [0, 0, 0], [null, null, null]).Name.Length);
    }

    [Fact]
    public void Mode_and_range_keys()
    {
        Assert.Equal("hdr", CustomSeriesKeys.Mode(SignalMode.Hlg));
        Assert.Equal("hdr", CustomSeriesKeys.Mode("HDR10"));
        Assert.Equal("dv", CustomSeriesKeys.Mode("dv"));
        Assert.Equal("sdr", CustomSeriesKeys.Mode("anything"));
        Assert.Equal("full", CustomSeriesKeys.Range("Extended"));
        Assert.Equal("limited", CustomSeriesKeys.Range("legal"));
        Assert.Equal("", CustomSeriesKeys.Range(null));
        Assert.Equal("Any", CustomSeriesKeys.RangeLabel(""));
    }
}

public class CustomSeriesLibraryTests
{
    private static CustomPatchSeries Grey(string name = "My grey", string mode = "sdr", string range = "full") => new()
    {
        Name = name,
        Category = CustomSeriesCategory.Greyscale,
        Mode = mode,
        Range = range,
        Patches = [CustomSeriesPatch.From8("Black", 0, 0, 0), CustomSeriesPatch.From8("Mid", 128, 128, 128), CustomSeriesPatch.From8("White", 255, 255, 255)],
    };

    [Fact]
    public void Empty_or_unreadable_text_starts_empty()
    {
        Assert.Empty(CustomSeriesLibrary.Load(null).Series);
        Assert.Empty(CustomSeriesLibrary.Load("not json").Series);
        Assert.Equal(1001, CustomSeriesLibrary.Load("").NextId);
        Assert.Throws<FormatException>(() => CustomSeriesLibrary.Parse("[1,2]"));
    }

    [Fact]
    public void Add_update_remove_and_round_trip()
    {
        var library = new CustomSeriesLibrary();
        var added = library.Add(Grey());
        Assert.Equal(1001, added.Id);
        var second = library.Add(Grey("", "hdr10", "legal") with { Category = CustomSeriesCategory.Color });
        Assert.Equal(1002, second.Id);
        Assert.Equal("Imported 1002", second.Name);
        Assert.Equal("hdr", second.Mode);
        Assert.Equal("limited", second.Range);

        Assert.True(library.Update(added with { Name = "Renamed" }));
        Assert.False(library.Update(added with { Id = 5000 }));

        var again = CustomSeriesLibrary.Parse(library.ToJson());
        Assert.Equal(1003, again.NextId);
        Assert.Equal(["Renamed", "Imported 1002"], again.Series.Select(s => s.Name));
        Assert.Equal(CustomSeriesCategory.Color, again.Series[1].Category);
        Assert.Equal(added.Patches, again.ById(1001)!.Patches);
        Assert.Contains("\"format\":\"pgenerator-custom-series-v1\"", library.ToJson());
        Assert.Contains("\"kind\":\"manual\"", library.ToJson());

        Assert.True(again.Remove(1001));
        Assert.Null(again.ById(1001));
        Assert.Equal(1003, again.NextId);
    }

    [Fact]
    public void Reads_a_pgenerator_store_and_repairs_ids_and_names()
    {
        const string json = """
        {
          "format": "pgenerator-custom-series-v1",
          "next_id": 1001,
          "series": [
            { "id": 1005, "name": "A [x]", "category": "greyscale", "mode": "sdr", "range": "limited",
              "patches": [ { "name": "Step", "r8": 16, "g8": 16, "b8": 16 }, { "name": "Step", "r10": "940", "g10": 940, "b10": 940 } ] },
            { "id": 1005, "name": "", "category": "color", "mode": "hlg", "patches": [ { "r8": 200, "g8": 20, "b8": 20, "target_x": 0.6, "target_y": 0.3 } ] },
            { "id": 950, "name": "Lattice", "kind": "lattice", "params": { "size": 5 } },
            { "name": "No id", "category": "color", "mode": "dv", "range": "full", "patches": [] }
          ]
        }
        """;
        var library = CustomSeriesLibrary.Parse(json);
        Assert.Equal(3, library.Series.Count);
        Assert.Equal([1005, 1006, 1007], library.Series.Select(s => s.Id));
        Assert.Equal(1008, library.NextId);
        var first = library.Series[0];
        Assert.Equal("A x", first.Name);
        Assert.Equal(["Step", "Step #2"], first.Patches.Select(p => p.Name));
        Assert.Equal(235, first.Patches[1].R8);
        var second = library.Series[1];
        Assert.Equal("Custom 2", second.Name);
        Assert.Equal("hdr", second.Mode);
        Assert.Equal("", second.Range);
        Assert.Equal("Patch 0", second.Patches[0].Name);
        Assert.Equal(0.6, second.Patches[0].TargetX);
    }

    [Fact]
    public void For_mode_matches_mode_and_range_and_untagged_series()
    {
        var library = new CustomSeriesLibrary();
        library.Add(Grey("Full SDR"));
        library.Add(Grey("Limited SDR", range: "limited"));
        library.Add(Grey("Any SDR", range: ""));
        library.Add(Grey("HDR", mode: "hdr", range: "limited"));
        Assert.Equal(["Full SDR", "Any SDR"], library.ForMode(CustomSeriesCategory.Greyscale, "sdr", "full").Select(s => s.Name));
        Assert.Equal(["HDR"], library.ForMode(CustomSeriesCategory.Greyscale, "hdr", "limited").Select(s => s.Name));
        Assert.Empty(library.ForMode(CustomSeriesCategory.Color, "sdr", "full"));
    }

    [Fact]
    public void Add_cuts_long_lists()
    {
        var library = new CustomSeriesLibrary();
        var patches = Enumerable.Range(0, CustomSeriesLibrary.MaxPatches + 5).Select(i => CustomSeriesPatch.From8("P" + i, i % 256, 0, 0)).ToList();
        var added = library.Add(Grey() with { Patches = patches });
        Assert.Equal(CustomSeriesLibrary.MaxPatches, added.Patches.Count);
    }
}

public class CustomSeriesFilesTests
{
    private static CustomPatchSeries Sample(string range) => new()
    {
        Name = "Sample",
        Category = CustomSeriesCategory.Color,
        Range = range,
        Patches =
        [
            CustomSeriesPatch.From8("Red, 75%", 191, 16, 16),
            CustomSeriesPatch.From10("", 940, 940, 940),
        ],
    };

    [Fact]
    public void Writes_calman_csv()
    {
        Assert.Equal("191,16,16\r\n235,235,235\r\n", CustomSeriesFiles.Write(Sample("limited"), CustomSeriesExportFormat.CalmanCsv));
    }

    [Fact]
    public void Writes_colourspace_csv_with_the_range_of_the_series()
    {
        Assert.Equal("# Bitdepth 10\r\n# Range Legal\r\n1,764,64,64,Red 75%\r\n2,940,940,940,Patch 0\r\n",
            CustomSeriesFiles.Write(Sample("limited"), CustomSeriesExportFormat.ColourSpaceCsv));
        Assert.StartsWith("# Bitdepth 10\r\n# Range Full\r\n", CustomSeriesFiles.Write(Sample("full"), CustomSeriesExportFormat.ColourSpaceCsv));
        Assert.Equal("", CustomSeriesFiles.Write(Sample("full") with { Patches = [] }, CustomSeriesExportFormat.CalmanCsv));
    }

    [Theory]
    [InlineData("My Grey Ramp!", CustomSeriesExportFormat.CalmanCsv, "my-grey-ramp-calman.csv")]
    [InlineData("--", CustomSeriesExportFormat.ColourSpaceCsv, "custom-series-colourspace.csv")]
    public void Export_file_names(string name, CustomSeriesExportFormat format, string expected) =>
        Assert.Equal(expected, CustomSeriesFiles.ExportFileName(name, format));

    [Fact]
    public void Round_trips_a_colourspace_export()
    {
        var text = CustomSeriesFiles.Write(Sample("limited"), CustomSeriesExportFormat.ColourSpaceCsv);
        var parsed = CustomSeriesFiles.ParseCsv(text);
        Assert.Equal(10, parsed.Bits);
        Assert.Equal(Sample("limited").Patches.Select(p => (p.R10, p.G10, p.B10)), parsed.Patches.Select(p => (p.R10, p.G10, p.B10)));
        Assert.Equal(["Red 75%", "Patch 0"], parsed.Patches.Select(p => p.Name));
        Assert.Equal("limited", CustomSeriesFiles.DetectRange(text, "whatever_full.csv"));
    }

    [Fact]
    public void Reads_calman_triplets_as_eight_bit()
    {
        var parsed = CustomSeriesFiles.ParseCsv("16,16,16\n\n128,64,32 , mid tone\r\n235,235,235\nR,G,B\n");
        Assert.Equal(8, parsed.Bits);
        Assert.Equal(3, parsed.SourceCount);
        Assert.Equal((128, 64, 32), (parsed.Patches[1].R8, parsed.Patches[1].G8, parsed.Patches[1].B8));
        Assert.Equal((512, 256, 128), (parsed.Patches[1].R10, parsed.Patches[1].G10, parsed.Patches[1].B10));
        Assert.Equal("mid tone", parsed.Patches[1].Name);
        Assert.Equal("Patch 0", parsed.Patches[0].Name);
    }

    [Fact]
    public void Bit_depth_comes_from_header_then_hint_then_codes()
    {
        // A low-stimulus 10-bit list looks 8-bit by its codes alone; the file name hint fixes it.
        const string low = "64,64,64\n100,100,100\n";
        Assert.Equal(8, CustomSeriesFiles.ParseCsv(low).Bits);
        var hinted = CustomSeriesFiles.ParseCsv(low, 10);
        Assert.Equal(10, hinted.Bits);
        Assert.Equal(64, hinted.Patches[0].R10);
        Assert.Equal(16, hinted.Patches[0].R8);

        Assert.Equal(10, CustomSeriesFiles.ParseCsv("0,0,0\n1023,1023,1023\n").Bits);
        Assert.Equal(8, CustomSeriesFiles.ParseCsv("# Bit depth: 8\n1,2,3,4\n", 10).Bits);

        // Twelve-bit codes are stored as 10-bit; a 12-bit header reads as 10-bit, as in the WebUI.
        var twelve = CustomSeriesFiles.ParseCsv("4095,2048,256\n", 12);
        Assert.Equal((1023, 512, 64), (twelve.Patches[0].R10, twelve.Patches[0].G10, twelve.Patches[0].B10));
        Assert.Equal(10, CustomSeriesFiles.ParseCsv("# Bitdepth 12\n1,4095,0,0\n").Bits);
    }

    [Fact]
    public void Long_csv_files_are_cut()
    {
        var text = string.Concat(Enumerable.Repeat("1,2,3\n", CustomSeriesLibrary.MaxPatches + 2));
        var parsed = CustomSeriesFiles.ParseCsv(text);
        Assert.True(parsed.Truncated);
        Assert.Equal(CustomSeriesLibrary.MaxPatches + 2, parsed.SourceCount);
        Assert.Equal(CustomSeriesLibrary.MaxPatches, parsed.Patches.Count);
    }

    [Theory]
    [InlineData("grey_ramp_10bit_10b_legal.csv", 10)]
    [InlineData("Grey 8-bit.csv", 8)]
    [InlineData("set 8b_full.csv", 8)]
    [InlineData("set_8b_full.csv", 10)]
    [InlineData("HDR 12 bit.csv", 12)]
    [InlineData("plain.csv", 10)]
    public void Detects_bit_depth_from_names(string name, int bits) => Assert.Equal(bits, CustomSeriesFiles.DetectBits(name));

    [Theory]
    [InlineData("SG_limited_HDR_10bit", "hdr")]
    [InlineData("pq-sweep", "hdr")]
    [InlineData("ST2084 grey", "hdr")]
    [InlineData("hdrish", "sdr")]
    [InlineData("SDR grey", "sdr")]
    public void Detects_mode_from_names(string name, string mode) => Assert.Equal(mode, CustomSeriesFiles.DetectMode(name));

    [Theory]
    [InlineData("grey full.csv", "full")]
    [InlineData("grey PC range", "full")]
    [InlineData("codes 0-255", "full")]
    [InlineData("grey_full_8bit", "limited")]
    [InlineData("grey legal", "limited")]
    public void Detects_range_from_names(string name, string range) => Assert.Equal(range, CustomSeriesFiles.DetectRange(name));

    [Fact]
    public void A_csv_range_header_wins_over_the_file_name()
    {
        Assert.Equal("full", CustomSeriesFiles.DetectRange("# Bitdepth 10\n# Range Extended\n1,2,3,4", "x legal.csv"));
        Assert.Equal("limited", CustomSeriesFiles.DetectRange("# Range: Video\n", "x full.csv"));
        Assert.Equal("full", CustomSeriesFiles.DetectRange("1,2,3\n", "x full.csv"));
    }

    [Theory]
    [InlineData(0, 8, false, 16)]
    [InlineData(100, 8, false, 235)]
    [InlineData(50, 8, true, 128)]
    [InlineData(100, 10, false, 940)]
    [InlineData(100, 12, true, 1023)]
    [InlineData(150, 10, true, 1023)]
    [InlineData(-5, 10, false, 64)]
    public void Percent_to_code(double percent, int bits, bool full, int code) =>
        Assert.Equal(code, CustomSeriesFiles.PercentToCode(percent, bits, full));

    private const string Ccfx = """
        <?xml version="1.0" encoding="utf-16"?>
        <ColorFile xmlns="urn:example">
          <ColorSets>
            <ColorSet Name="Grey 10 Point SDR 8-bit full">
              <ColorDefinitions>
                <ColorDefinition Name="0%" DataType="RGB" Data1="0" Data2="0" Data3="0" />
                <ColorDefinition Name="50%" DataType="RGB" Data1="50" Data2="50" Data3="50" />
                <ColorDefinition Data1="100" Data2="100" Data3="100" />
              </ColorDefinitions>
            </ColorSet>
            <ColorSet Name="Skin_HDR_10bit">
              <ColorDefinitions>
                <ColorDefinition Name="White" DataType="XnYnZn" Data1="0.95047" Data2="1" Data3="1.08883" />
                <ColorDefinition Name="Red" Data1="75.5abc" Data2="" Data3="10" />
              </ColorDefinitions>
            </ColorSet>
            <ColorSet Name="Empty" />
            <ColorSet>
              <ColorDefinitions><ColorDefinition Data1="1" Data2="2" Data3="3" /></ColorDefinitions>
            </ColorSet>
          </ColorSets>
        </ColorFile>
        """;

    [Fact]
    public void Reads_ccfx_sets()
    {
        var sets = CustomSeriesFiles.ParseCcfx(Ccfx);
        Assert.Equal(["Grey 10 Point SDR 8-bit full", "Skin_HDR_10bit", "Set 4"], sets.Select(s => s.Name));
        Assert.Equal(["0%", "50%", "#3"], sets[0].Patches.Select(p => p.Name));
        var white = sets[1].Patches[0];
        Assert.Equal(100, white.R, 1);
        Assert.Equal(100, white.G, 1);
        Assert.Equal(100, white.B, 1);
        Assert.Equal((75.5, 0, 10), (sets[1].Patches[1].R, sets[1].Patches[1].G, sets[1].Patches[1].B));

        Assert.Equal(8, CustomSeriesFiles.DetectBits(sets[0].Name));
        Assert.Equal("full", CustomSeriesFiles.DetectRange(sets[0].Name));
        Assert.Equal("hdr", CustomSeriesFiles.DetectMode(sets[1].Name));
        Assert.Equal("limited", CustomSeriesFiles.DetectRange(sets[1].Name));

        var patches = sets[0].Patches.Select((p, i) => CustomSeriesFiles.ToPatch(p, 8, true, i)).ToList();
        Assert.Equal([0, 128, 255], patches.Select(p => p.R8));
        Assert.Equal(CustomSeriesCategory.Greyscale, CustomSeriesFiles.CategoryOf(patches));
        var hdr = sets[1].Patches.Select((p, i) => CustomSeriesFiles.ToPatch(p, 10, false, i)).ToList();
        Assert.Equal(940, hdr[0].G10);
        Assert.Equal(CustomSeriesCategory.Color, CustomSeriesFiles.CategoryOf(hdr));
        Assert.Equal(CustomSeriesCategory.Color, CustomSeriesFiles.CategoryOf([]));
    }

    [Fact]
    public void Reads_utf16_ccfx_bytes()
    {
        var withBom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Ccfx)).ToArray();
        Assert.Equal(3, CustomSeriesFiles.ParseCcfx(CustomSeriesFiles.DecodeText(withBom)).Count);
        var noBom = Encoding.Unicode.GetBytes(Ccfx);
        Assert.Equal(3, CustomSeriesFiles.ParseCcfx(CustomSeriesFiles.DecodeText(noBom)).Count);
        Assert.Equal("1,2,3", CustomSeriesFiles.DecodeText(Encoding.UTF8.GetBytes("1,2,3")));
    }

    [Fact]
    public void Bad_ccfx_is_a_format_error() =>
        Assert.Throws<FormatException>(() => CustomSeriesFiles.ParseCcfx("<ColorFile><ColorSet>"));
}

public class CustomSeriesBuilderTests
{
    private static readonly CustomPatchSeries GreySeries = new()
    {
        Id = 1001,
        Name = "Near black",
        Category = CustomSeriesCategory.Greyscale,
        Range = "limited",
        Patches =
        [
            CustomSeriesPatch.From10("Black", 64, 64, 64),
            CustomSeriesPatch.From10("2%", 82, 82, 82),
            CustomSeriesPatch.From10("White", 940, 940, 940),
        ],
    };

    [Fact]
    public void Greyscale_codes_are_sent_as_authored_at_ten_bit()
    {
        var series = SeriesBuilder.Build(new SeriesOptions
        {
            Type = SeriesType.Custom, Custom = GreySeries, Signal = SignalMode.Hdr10, Range = SignalRange.Limited, BitDepth = 10, Gamma = TargetGamma.St2084,
        });
        Assert.Equal("greyscale", series.Type);
        Assert.Equal("Near black", series.Title);
        Assert.Equal(["Black", "2%", "White"], series.Steps.Select(s => s.Name));
        var step = series.Steps[1];
        Assert.Equal(SeriesStepKind.Greyscale, step.Kind);
        Assert.Equal(82, step.Patch.R);
        Assert.Equal(1023, step.Patch.InputMax);
        Assert.Equal(SignalRange.Limited, step.Patch.Range);
        Assert.Equal(2.1, step.StimulusPercent);
        Assert.True(series.Steps[2].IsWhiteReference);
        Assert.True(series.Steps[0].IsBlackReference);
    }

    [Fact]
    public void Eight_bit_output_uses_the_eight_bit_codes()
    {
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Custom, Custom = GreySeries, BitDepth = 8, Range = SignalRange.Full });
        Assert.Equal([16, 21, 235], series.Steps.Select(s => s.Patch.R));
        Assert.Equal(255, series.Steps[0].Patch.InputMax);
        // The series keeps its limited tag whatever the output range.
        Assert.Equal(SignalRange.Limited, series.Steps[0].Patch.Range);
        Assert.Equal(100, series.Steps[2].StimulusPercent);
        Assert.Equal(Math.Pow(0.023, 2.4), series.Steps[1].TargetRelativeLuminance!.Value, 6);
    }

    [Fact]
    public void Colour_targets_come_from_the_codes_unless_given()
    {
        var custom = new CustomPatchSeries
        {
            Name = "Colours",
            Category = CustomSeriesCategory.Color,
            Range = "full",
            Patches =
            [
                CustomSeriesPatch.From8("Red", 255, 0, 0),
                CustomSeriesPatch.Sanitize("Picked", 1, [200, 100, 50], [null, null, null], null, 0.5, 0.4),
                CustomSeriesPatch.From8("Grey", 128, 128, 128),
            ],
        };
        var series = SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Custom, Custom = custom, Range = SignalRange.Full });
        Assert.Equal("colors", series.Type);
        // No white in the list: a white reference leads.
        Assert.Equal("White Ref", series.Steps[0].Name);
        Assert.True(series.Steps[0].IsWhiteReference);
        Assert.Equal(SeriesStepKind.Reference, series.Steps[0].Kind);
        var red = series.Steps[1];
        Assert.Equal(SeriesStepKind.ColorChecker, red.Kind);
        Assert.Equal(RgbColorSpace.Bt709.Red.X, red.TargetChromaticity!.Value.X, 3);
        Assert.Equal(RgbColorSpace.Bt709.Red.Y, red.TargetChromaticity!.Value.Y, 3);
        Assert.Equal(RgbColorSpace.Bt709.RgbToXyz.M10, red.TargetRelativeLuminance!.Value, 6);
        Assert.Equal(new Chromaticity(0.5, 0.4), series.Steps[2].TargetChromaticity);
        Assert.Equal(RgbColorSpace.Bt709.White, series.Steps[3].TargetChromaticity);
    }

    [Fact]
    public void Hdr_colour_uses_the_entered_luminance()
    {
        var custom = new CustomPatchSeries
        {
            Name = "HDR",
            Category = CustomSeriesCategory.Color,
            Mode = "hdr",
            Range = "limited",
            Patches =
            [
                CustomSeriesPatch.From10("White", 940, 940, 940),
                CustomSeriesPatch.Sanitize("Red", 1, [null, null, null], [600, 64, 64], 50),
                CustomSeriesPatch.From10("Green", 64, 600, 64),
            ],
        };
        var series = SeriesBuilder.Build(new SeriesOptions
        {
            Type = SeriesType.Custom, Custom = custom, Signal = SignalMode.Hdr10, Gamma = TargetGamma.St2084, Range = SignalRange.Limited, BitDepth = 10, MaxLuminance = 1000,
        });
        Assert.Equal(3, series.Steps.Count);
        Assert.True(series.Steps[0].IsWhiteReference);
        Assert.Equal(50, series.Steps[1].TargetLuminance!.Value, 6);
        Assert.Equal(RgbColorSpace.Bt2020.Green.X, series.Steps[2].TargetChromaticity!.Value.X, 3);
        var nits = TransferFunctions.PqDecode((600 - 64) / 876.0);
        Assert.Equal(nits * RgbColorSpace.Bt2020.RgbToXyz.M11, series.Steps[2].TargetLuminance!.Value, 3);
    }

    [Fact]
    public void An_empty_or_missing_series_cannot_be_built()
    {
        Assert.Throws<ArgumentException>(() => SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Custom }));
        Assert.Throws<ArgumentException>(() => SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Custom, Custom = GreySeries with { Patches = [] } }));
    }
}
