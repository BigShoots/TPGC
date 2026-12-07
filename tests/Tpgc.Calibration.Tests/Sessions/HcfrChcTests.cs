using Tpgc.Calibration.Series;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Sessions;

public class HcfrChcTests
{
    private static SessionRecord Run(SeriesOptions options, string type, string title, DateTimeOffset started, bool keyed = false, string session = "")
    {
        var series = SeriesBuilder.Build(options);
        var readings = series.Steps.Select((s, i) => new SessionReading
        {
            Name = s.Name, Kind = s.Kind, StimulusPercent = s.StimulusPercent, SaturationPercent = s.SaturationPercent,
            R = s.Patch.R, G = s.Patch.G, B = s.Patch.B, InputMax = s.Patch.InputMax,
            Range = s.Patch.Range == SignalRange.Limited ? SignalRange.Limited : null,
            MaxLuminance = s.Patch.Signal == SignalMode.Sdr ? null : s.Patch.MaxLuminance,
            X = 0.95 * (i + 1), Y = i + 1, Z = 1.09 * (i + 1),
            TargetX = s.TargetChromaticity?.X, TargetY = s.TargetChromaticity?.Y,
            IsWhiteReference = s.IsWhiteReference, IsBlackReference = s.IsBlackReference,
        }).ToList();
        return new SessionRecord
        {
            Title = title, Type = type, Signal = options.Signal, Started = started, Completed = true, Readings = readings,
            SeriesKey = keyed ? series.Key : null, Session = session,
        };
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);

    private static ChcColor C(double y) => new(0.95 * y, y, 1.09 * y);

    // A document with every group HCFR keeps: 11-step greyscale, near black and white, the sweeps,
    // the 24 Classic slots, the six fixed colours and three free measurements.
    private static ChcDocument FullDocument(string range = "full")
    {
        var doc = new ChcDocument { GeneratorRange = range };
        doc.Grayscale = Enumerable.Range(0, 11).Select(i => C(i * 10 + 0.01)).ToList();
        doc.NearBlack = Enumerable.Range(1, 5).Select(i => C(0.1 * i)).ToList();
        doc.NearWhite = Enumerable.Range(96, 5).Select(i => C(i + 0.5)).ToList();
        foreach (var hue in ChcDocument.SaturationNames) doc.Saturations[hue] = Enumerable.Range(0, 5).Select(i => C(20 + i)).ToList();
        doc.ColorChecker = Enumerable.Range(0, 24).Select(i => new ChcIndexedColor(i, C(30 + i))).ToList();
        foreach (var key in new[] { "redPrimary", "greenPrimary", "bluePrimary", "cyanSecondary", "magentaSecondary", "yellowSecondary" }) doc.Fixed[key] = C(60);
        doc.Free = [C(70), C(71), C(72)];
        return doc;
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
    public void A_full_range_hdr_run_exports_as_full_and_an_older_run_falls_back()
    {
        var t = new DateTimeOffset(2026, 12, 4, 20, 0, 0, TimeSpan.Zero);
        var options = new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points11, Signal = SignalMode.Hdr10, Range = SignalRange.Full };
        var older = Run(options, "greyscale", "HDR grey", t);
        // Older files wrote no range for full: the caller's default decides.
        Assert.All(older.Readings, r => Assert.Null(r.Range));
        Assert.Equal("limited", HcfrSessionMap.Export([older], SignalMode.Hdr10, "limited", t).Document.GeneratorRange);
        // New runs record Full, so the HDR default of limited no longer mislabels them.
        var current = older with { Readings = older.Readings.Select(r => r with { Range = SignalRange.Full }).ToList() };
        Assert.Equal("full", HcfrSessionMap.Export([current], SignalMode.Hdr10, "limited", t).Document.GeneratorRange);
        var limited = current with { Readings = current.Readings.Select(r => r with { Range = SignalRange.Limited }).ToList() };
        Assert.Equal("limited", HcfrSessionMap.Export([limited], SignalMode.Hdr10, "full", t).Document.GeneratorRange);
    }

    [Fact]
    public void An_import_exports_back_to_its_own_groups()
    {
        var doc = FullDocument();
        doc.Preferences.DeltaEFormula = 1;
        var import = HcfrSessionMap.Import(HcfrChc.Parse(HcfrChc.Serialize(doc)), "a.chc", T0);
        Assert.All(import.Records, r => Assert.NotNull(r.HcfrGroup));
        Assert.Single(import.Records.Select(r => r.Session).Distinct());
        Assert.StartsWith("hcfr-", import.Records[0].Session);

        // The newest runs are near white (+2 ms) and free measurements (+5 ms); neither may take another group's place.
        var export = HcfrSessionMap.Export(import.Records, SignalMode.Sdr, "full", T0).Document;
        Assert.Equal(11, export.Grayscale.Count);
        Assert.Equal(doc.Grayscale[5].Y, export.Grayscale[5].Y, 9);
        Assert.Equal(doc.NearBlack.Select(c => c.Y), export.NearBlack.Select(c => c.Y));
        Assert.Equal(doc.NearWhite.Select(c => c.Y), export.NearWhite.Select(c => c.Y));
        Assert.Equal(24, export.ColorChecker.Count);
        Assert.Equal(Enumerable.Range(0, 24), export.ColorChecker.Select(c => c.Index));
        Assert.Equal([70.0, 71.0, 72.0], export.Free.Select(c => c.Y));
        Assert.Equal(doc.Saturations["red"].Select(c => c.Y), export.Saturations["red"].Select(c => c.Y));
        // The file's own preferences go back out.
        Assert.Equal(1, export.Preferences.DeltaEFormula);
    }

    [Fact]
    public void Export_takes_only_the_session_of_the_selected_run()
    {
        var a = Run(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points11 }, "greyscale", "A grey", T0, session: "A") with { Id = "a1" };
        var aSat = Run(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance }, "saturations", "A sat", T0, session: "A") with { Id = "a2" };
        var bGrey = Run(new SeriesOptions { Type = SeriesType.Greyscale, Greyscale = GreyscaleSet.Points21 }, "greyscale", "B grey", T0.AddHours(1), session: "B") with { Id = "b1" };
        var bColor = Run(new SeriesOptions { Type = SeriesType.Colors }, "colors", "B colours", T0.AddHours(1), session: "B") with { Id = "b2" };
        var old = Run(new SeriesOptions { Type = SeriesType.Greyscale }, "greyscale", "Old", T0.AddHours(2)) with { Id = "o1" };
        var all = new[] { a, aSat, bGrey, bColor, old };

        var runs = HcfrSessionMap.SessionRuns(all, a);
        Assert.Equal(["A sat", "A grey"], runs.Select(r => r.Title));
        var export = HcfrSessionMap.Export(runs, SignalMode.Sdr, "full", T0);
        Assert.Equal(["A grey", "A sat"], export.Sources);
        Assert.Equal(11, export.Document.Grayscale.Count);
        Assert.Empty(export.Document.ColorChecker);
        Assert.Equal(["Old"], HcfrSessionMap.SessionRuns(all, old).Select(r => r.Title));
    }

    [Fact]
    public void Prime_white_is_white_at_the_chroma_level()
    {
        // HDR10 constant luminance: HCFR's 94.37844 cd/m2 reference.
        var hdr = new SeriesOptions { Signal = SignalMode.Hdr10, Gamma = TargetGamma.St2084, Range = SignalRange.Limited, BitDepth = 10 };
        var hdrSat = Run(hdr with { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance }, "saturations", "s", T0, keyed: true);
        var hdrDoc = HcfrSessionMap.Export([hdrSat], SignalMode.Hdr10, "limited", T0).Document;
        Assert.Equal(SeriesBuilder.HcfrPqReferenceNits, hdrDoc.Fixed["primeWhite"].Y, 6);

        // Native SDR sweep: the 75 % drive level of the white reading.
        var sdrSat = Run(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.Sweep }, "saturations", "s", T0, keyed: true);
        var white = sdrSat.Readings.First(r => r.Kind == SeriesStepKind.Reference);
        double level = SeriesBuilder.SaturationWhiteLevel(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.Sweep });
        Assert.InRange(level, 0.45, 0.55);
        var sdrDoc = HcfrSessionMap.Export([sdrSat], SignalMode.Sdr, "full", T0).Document;
        Assert.Equal(white.Y * level, sdrDoc.Fixed["primeWhite"].Y, 9);

        // SDR constant luminance is authored against unit white: unscaled.
        var clSat = Run(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance }, "saturations", "s", T0, keyed: true);
        Assert.Equal(clSat.Readings.First(r => r.Kind == SeriesStepKind.Reference).Y, HcfrSessionMap.Export([clSat], SignalMode.Sdr, "full", T0).Document.Fixed["primeWhite"].Y, 9);
    }

    [Fact]
    public void Export_preferences_follow_the_run_targets()
    {
        var hdr = new SeriesOptions { Signal = SignalMode.Hdr10, Gamma = TargetGamma.St2084, Range = SignalRange.Limited, BitDepth = 10, MaxLuminance = 4000 };
        var p3 = HcfrSessionMap.Export([Run(hdr with { Type = SeriesType.Colors }, "colors", "c", T0, keyed: true)], SignalMode.Hdr10, "limited", T0).Document;
        Assert.Equal(8, p3.Preferences.ColorStandard);
        Assert.Equal(4000, p3.Preferences.MasterMaxLuminance);
        Assert.Equal(5, p3.Preferences.GammaOffsetType);
        Assert.Equal(0.68, p3.Preferences.ManualRedX, 6);
        Assert.Equal("limited", p3.GeneratorRange);

        var bt2020 = HcfrSessionMap.Export([Run(hdr with { Type = SeriesType.Colors, TargetGamut = "bt2020" }, "colors", "c", T0, keyed: true)], SignalMode.Hdr10, "limited", T0).Document;
        Assert.Equal(7, bt2020.Preferences.ColorStandard);
        Assert.Equal(0.708, bt2020.Preferences.ManualRedX, 6);

        var custom = HcfrSessionMap.Export([Run(new SeriesOptions { Type = SeriesType.Colors, CustomWhite = new Chromaticity(0.3, 0.32) }, "colors", "c", T0, keyed: true)], SignalMode.Sdr, "full", T0).Document;
        Assert.Equal(2, custom.Preferences.ColorStandard);
        Assert.Equal(10, custom.Preferences.WhiteTarget);
        Assert.Equal(0.3, custom.Preferences.ManualWhiteX, 4);
    }

    [Fact]
    public void Import_targets_follow_the_document_preferences()
    {
        Chromaticity RedTarget(int colorStandard)
        {
            var doc = FullDocument("limited");
            doc.Preferences.GammaOffsetType = 5;
            doc.Preferences.ColorStandard = colorStandard;
            doc.Preferences.MasterMaxLuminance = 4000;
            var import = HcfrSessionMap.Import(doc, "h.chc", T0);
            var sat = import.Records.Single(r => r.HcfrGroup == HcfrSessionMap.GroupSaturations);
            Assert.NotNull(sat.HcfrPreferences);
            Assert.Equal(colorStandard, sat.HcfrPreferences!.ColorStandard);
            Assert.Equal(4000, sat.Readings[0].MaxLuminance);
            var red = sat.Readings.Single(r => r.Name == "Red 100%");
            return new Chromaticity(red.TargetX!.Value, red.TargetY!.Value);
        }
        Assert.Equal(0.708, RedTarget(7).X, 3);
        Assert.Equal(0.68, RedTarget(8).X, 3);
    }

    [Theory]
    [InlineData(ColorSet.ColorCheckerSg, 6)]
    [InlineData(ColorSet.ColorCheckerSgSkin, 4)]
    public void ColorChecker_sg_sets_map_to_their_hcfr_modes(ColorSet set, int mode)
    {
        var run = Run(new SeriesOptions { Type = SeriesType.Colors, Colors = set }, "colors", "Renamed run", T0, keyed: true);
        var export = HcfrSessionMap.Export([run], SignalMode.Sdr, "full", T0);
        var doc = export.Document;
        Assert.Equal(mode, doc.Preferences.ColorCheckerMode);
        var slots = mode == 6 ? HcfrSessionMap.SgSlots : HcfrSessionMap.SgSkinSlots;
        var named = run.Readings.Where(r => r.Kind == SeriesStepKind.ColorChecker).ToList();
        Assert.Equal(named.Count, doc.ColorChecker.Count);
        Assert.All(doc.ColorChecker, c => Assert.Equal(named.Single(r => r.Name == slots[c.Index]).Y, c.Color.Y));
        Assert.Empty(doc.Free);

        var import = HcfrSessionMap.Import(HcfrChc.Parse(HcfrChc.Serialize(doc)), "sg.chc", T0);
        var colors = import.Records.Single(r => r.HcfrGroup == HcfrSessionMap.GroupColorChecker);
        Assert.Equal(mode == 6 ? "sg96" : "sgskin", colors.SeriesKey);
        Assert.Equal(named.Select(r => r.Name).Order(), colors.Readings.Where(r => r.Kind == SeriesStepKind.ColorChecker).Select(r => r.Name).Order());
        Assert.Contains(colors.Readings, r => r.Name == "White" && r.IsWhiteReference && r.TargetX is not null);
        Assert.Equal(mode, HcfrSessionMap.Export(import.Records, SignalMode.Sdr, "full", T0).Document.Preferences.ColorCheckerMode);
    }

    [Fact]
    public void Import_keeps_reference_flags_and_the_generator_range()
    {
        var limited = HcfrSessionMap.Import(FullDocument("limited"), "l.chc", T0);
        var grey = limited.Records.Single(r => r.HcfrGroup == HcfrSessionMap.GroupGrayscale);
        Assert.Equal(16, grey.Readings[0].R);
        Assert.Equal(235, grey.Readings[^1].R);
        Assert.Equal(SignalRange.Limited, grey.Readings[^1].Range);
        var colors = limited.Records.Single(r => r.HcfrGroup == HcfrSessionMap.GroupColorChecker);
        Assert.Contains(colors.Readings, r => r.Name == "White" && r.IsWhiteReference);
        Assert.Contains(colors.Readings, r => r.Name == "Black" && r.IsBlackReference);
        Assert.Equal("limited", HcfrSessionMap.Export(limited.Records, SignalMode.Sdr, "full", T0).Document.GeneratorRange);

        var full = HcfrSessionMap.Import(FullDocument("full"), "f.chc", T0).Records.Single(r => r.HcfrGroup == HcfrSessionMap.GroupGrayscale);
        Assert.Equal(255, full.Readings[^1].R);
        Assert.Equal(SignalRange.Full, full.Readings[^1].Range);
    }

    [Fact]
    public void Slots_follow_the_series_key_not_the_title()
    {
        Assert.Equal("satcl", SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance }).Key);
        Assert.Equal("hcfr", SeriesBuilder.Build(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic }).Key);
        var sat = Run(new SeriesOptions { Type = SeriesType.Saturations, Saturations = SaturationSet.ConstantLuminance }, "saturations", "My sweep", T0, keyed: true);
        var gcd = Run(new SeriesOptions { Type = SeriesType.Colors, Colors = ColorSet.HcfrGcdClassic }, "colors", "My colours", T0, keyed: true);
        var export = HcfrSessionMap.Export([sat, gcd], SignalMode.Sdr, "full", T0);
        Assert.DoesNotContain(export.Warnings, w => w.Contains("variable luminance"));
        Assert.Equal(24, export.Document.ColorChecker.Count);
        Assert.Empty(export.Document.Free);
        // Without a key (older files) the title still decides.
        var unkeyed = HcfrSessionMap.Export([sat with { SeriesKey = null }], SignalMode.Sdr, "full", T0);
        Assert.Contains(unkeyed.Warnings, w => w.Contains("variable luminance"));
    }

    [Fact]
    public void Hcfr_fields_survive_the_session_store()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tpgc-hcfr-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SessionStore(folder);
            var record = HcfrSessionMap.Import(FullDocument("limited"), "s.chc", T0).Records.Single(r => r.HcfrGroup == HcfrSessionMap.GroupColorChecker);
            var back = store.Load(store.Save(record).Id)!;
            Assert.Equal(HcfrSessionMap.GroupColorChecker, back.HcfrGroup);
            Assert.Equal("hcfr", back.SeriesKey);
            Assert.Equal("limited", back.HcfrRange);
            Assert.Equal(record.Session, back.Session);
            Assert.Equal(record.HcfrPreferences!.DiffuseLuminance, back.HcfrPreferences!.DiffuseLuminance);
            Assert.True(back.HcfrPreferences.UserBlack.Valid);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Export_needs_runs_of_the_signal()
    {
        Assert.Throws<InvalidOperationException>(() => HcfrSessionMap.Export([], SignalMode.Sdr, "full", DateTimeOffset.Now));
    }
}
