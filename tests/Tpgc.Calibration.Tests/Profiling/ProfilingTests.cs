using System.Globalization;
using Tpgc.Calibration.Profiling;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Tests.Profiling;

public class PatchSetTests
{
    [Theory]
    [InlineData("matrix", "small", 55, 17)]
    [InlineData("matrix", "medium", 95, 27)]
    [InlineData("matrix", "large", 225, 57)]
    [InlineData("clut", "small", 175, 44)]
    [InlineData("clut", "medium", 425, 107)]
    [InlineData("clut", "large", 1000, 263)]
    public void Presets_match_the_webui_counts(string family, string preset, int patches, int neutral)
    {
        var p = PatchSetSettings.Preset(family, preset)!;
        Assert.Equal(patches, p.PatchCount);
        Assert.Equal(neutral, p.NeutralPatchCount);
        Assert.False(p.IsBelowMinimum);
        Assert.Equal(family == "clut", p.AutoPrecondition);
        Assert.Equal(preset, p.MatchingPreset(family));
    }

    [Fact]
    public void Preset_labels_and_table_resolution()
    {
        Assert.Equal("Medium, 425 patches, 107 neutral", PatchSetSettings.PresetLabel("clut", "medium", 0, 0));
        Assert.Equal("Small, 56 patches, 17 neutral", PatchSetSettings.PresetLabel("matrix", "small", 1, 0));
        Assert.Equal("Custom, 300 patches", PatchSetSettings.PresetLabel("clut", "custom", 0, 300));
        Assert.Equal("medium", PatchSetSettings.PresetTableResolution("clut", "small"));
        Assert.Equal("high", PatchSetSettings.PresetTableResolution("clut", "large"));
        Assert.Null(PatchSetSettings.Preset("clut", "custom"));
    }

    [Fact]
    public void Structured_minimum_counts_cubes()
    {
        var s = new PatchSetSettings { WhitePatches = 2, BlackPatches = 2, GreySteps = 10, SingleChannelSteps = 5, CubeSteps = 3, CubeSurfaceSteps = 4, BccSteps = 3 };
        // 2 + 2 + 10 + 3*3 = 23; cube 27; surface 64 - 8 = 56; bcc 27 + 8 = 35.
        Assert.Equal(23 + 27 + 56 + 35, s.StructuredMinimum);
        Assert.True((s with { PatchCount = 140 }).IsBelowMinimum);
        Assert.Equal("custom", (PatchSetSettings.Preset("clut", "medium")! with { PatchCount = 426 }).MatchingPreset("clut"));
    }

    [Fact]
    public void Clamped_keeps_values_in_range()
    {
        var s = new PatchSetSettings { PatchCount = 5, WhitePatches = 99, GreySteps = 1, NeutralEmphasis = 3, DarkEmphasis = double.NaN }.Clamped();
        Assert.Equal(34, s.PatchCount);
        Assert.Equal(32, s.WhitePatches);
        Assert.Equal(2, s.GreySteps);
        Assert.Equal(1, s.NeutralEmphasis);
        Assert.Equal(0.2, s.DarkEmphasis);
        Assert.True(PatchSetSettings.PreRead.PatchCount == 34 && !PatchSetSettings.PreRead.UsesPreRead);
    }
}

public class ArgyllCommandTests
{
    [Fact]
    public void Targen_arguments()
    {
        var args = ArgyllCommands.Targen(PatchSetSettings.Preset("clut", "medium")! with { CubeSurfaceSteps = 3 }, "out", "pre.icc");
        Assert.Equal(["-v", "-d3", "-e4", "-B4", "-s17", "-g101", "-m0", "-M3", "-f425", "-A1.0", "-N0.500", "-V1.600", "-p1.0", "-G", "-c", "pre.icc", "out"], args);
        var fast = ArgyllCommands.Targen(PatchSetSettings.PreRead with { GoodOptimization = false }, "o");
        Assert.DoesNotContain("-G", fast);
        Assert.DoesNotContain("-c", fast);
    }

    [Fact]
    public void Colprof_arguments()
    {
        var clut = ArgyllCommands.Colprof(new ArgyllCommands.ColprofOptions
        {
            Model = IccCatalog.Model("xyz_clut_debug_matrix"),
            Category = IccCatalog.Category("kde-hdr"),
            TableResolution = "ultra",
            Description = "Living \"Room\"",
            DarkEmphasis = 0.5,
            AverageDeviation = 0.75,
            Icc44 = true,
        }, "base", "out.icc");
        Assert.Equal(["-4", "-qu", "-aY", "-A", "TPGC", "-M", "HDR ICC for KDE system-wide color management", "-D", "Living 'Room'",
            "-C", "Created from user measurements by TPGC", "-V2.500", "-r", "0.75", "-O", "out.icc", "base"], clut);
        var matrix = ArgyllCommands.Colprof(new ArgyllCommands.ColprofOptions { Model = IccCatalog.Model("matrix_only"), Category = IccCatalog.Category("sdr"), TableResolution = "low" }, "b", "o");
        Assert.Contains("-am", matrix);
        Assert.Contains("-ql", matrix);
        Assert.DoesNotContain(matrix, a => a.StartsWith("-V", StringComparison.Ordinal));
        Assert.Throws<IccProfileException>(() => ArgyllCommands.Colprof(new ArgyllCommands.ColprofOptions { Model = IccCatalog.Model("matrix"), Category = IccCatalog.Category("sdr"), AverageDeviation = 6 }, "b", "o"));
    }

    [Fact]
    public void Timeouts()
    {
        Assert.Equal(TimeSpan.FromSeconds(300), ArgyllCommands.TargenTimeout(425));
        Assert.Equal(TimeSpan.FromSeconds(1800), ArgyllCommands.TargenTimeout(11106 * 2));
        Assert.Equal(TimeSpan.FromSeconds(3600), ArgyllCommands.ColprofTimeout(IccCatalog.Model("clut"), "high", 450));
        Assert.Equal(TimeSpan.FromSeconds(180), ArgyllCommands.ColprofTimeout(IccCatalog.Model("matrix"), "medium", 100));
        Assert.Equal(TimeSpan.FromSeconds(45), ArgyllCommands.ProfcheckTimeout(100));
    }

    [Fact]
    public void Parses_profcheck_output()
    {
        const string output = "[2.512345] 7: 50.0 25.0 0.0 -> ...\n[0.103000] 2: 100 100 100\n[1.000000] 99: x\nProfile check complete, errors(CIEDE2000): max. = 2.512345, avg. = 0.700000, RMS = 1.100000\n";
        var parsed = ArgyllCommands.ParseProfcheck(output);
        Assert.Equal(2.512345, parsed.Peak);
        Assert.Equal(0.7, parsed.Average);
        Assert.Equal(1.1, parsed.Rms);
        Assert.Equal(3, parsed.Patches.Count);
        Assert.Throws<IccProfileException>(() => ArgyllCommands.ParseProfcheck("nothing"));
    }

    [Fact]
    public void Ti1_patches_are_named()
    {
        const string ti1 = "CTI1\nBEGIN_DATA_FORMAT\nSAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z\nEND_DATA_FORMAT\nBEGIN_DATA\n"
            + "1 100.0 100.0 100.0 95 100 108\n2 0 0 0 1 1 1\n3 50 50 50 1 1 1\n4 100 0 0 1 1 1\n5 0 100 0 1 1 1\n6 0 0 100 1 1 1\n7 10 20 30 1 1 1\nEND_DATA\n";
        var patches = ProfileData.ParseTi1(ti1);
        Assert.Equal(["ICC White", "ICC Black", "ICC Grey 50", "ICC Red 100", "ICC Green 100", "ICC Blue 100", "ICC Optimized 7"], patches.Select(p => p.Name));
        Assert.Equal(0.3, patches[6].B, 9);
        Assert.Throws<IccProfileException>(() => ProfileData.ParseTi1("CTI1\n"));
    }
}

public class ProfileDataTests
{
    private static List<ProfileReading> Readings() => new SimulatedDisplay().Read(SimulatedDisplay.Chart(9, 3));

    [Fact]
    public void Normalize_needs_sixteen_readings_of_one_depth()
    {
        var readings = Readings();
        Assert.Throws<IccProfileException>(() => ProfileData.Normalize(readings.Take(15)));
        var mixed = readings.Take(20).Append(readings[0] with { InputMax = 1023 }).ToList();
        Assert.Throws<IccProfileException>(() => ProfileData.Normalize(mixed));
        var withBad = readings.Append(readings[0] with { X = -1 }).Append(readings[0] with { Y = double.NaN }).ToList();
        Assert.Equal(readings.Count, ProfileData.Normalize(withBad).Count);
    }

    [Fact]
    public void Summary_averages_repeats_robustly()
    {
        var rows = ProfileData.Normalize(Readings());
        var white = rows.First(r => r.R == 1 && r.G == 1 && r.B == 1);
        var repeats = rows.Where(r => !(r.R == 1 && r.G == 1 && r.B == 1))
            .Concat([white, white with { Y = white.Y + 1 }, white with { Y = white.Y - 1 }, white with { Y = white.Y + 50 }]).ToList();
        var s = ProfileData.Summarize(repeats);
        // Four readings: the highest and lowest are dropped.
        Assert.Equal(white.Y + 0.5, s.White.Y, 6);
        Assert.True(ProfileData.HasAnchors(rows));
        Assert.False(ProfileData.HasAnchors(rows.Where(r => !(r.R == 1 && r.G == 0 && r.B == 0)).ToList()));
    }

    [Fact]
    public void Ti3_is_normalised_to_white_and_round_trips()
    {
        var rows = ProfileData.Normalize(Readings());
        var text = ProfileData.MakeTi3(rows, "Test \"name\"", "Meter", new DateTime(2026, 12, 4, 10, 0, 0));
        Assert.Contains("CREATED \"Fri Dec 04 10:00:00 2026\"", text);
        Assert.Contains("PROFILE_DESCRIPTION \"Test 'name'\"", text);
        Assert.Contains("NUMBER_OF_SETS " + rows.Count, text);
        var back = ProfileData.ParseTi3(text);
        Assert.Equal(rows.Count, back.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            Assert.Equal(rows[i].R, back[i].R, 6);
            Assert.Equal(rows[i].Y, back[i].Y, 4);
        }
    }
}

public class IccFileTests
{
    /// <summary>A minimal profile: header and two tags.</summary>
    internal static byte[] MinimalProfile()
    {
        var header = new byte[128];
        "acsp"u8.CopyTo(header.AsSpan(36));
        "mntr"u8.CopyTo(header.AsSpan(12));
        "RGB "u8.CopyTo(header.AsSpan(16));
        "XYZ "u8.CopyTo(header.AsSpan(20));
        header[8] = 2;
        header[9] = 0x20;
        var profile = header.Concat(new byte[4]).ToArray();
        return IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["wtpt"] = IccFile.XyzTag(0.9642, 1, 0.8249), ["cprt"] = IccFile.TextTag("x") });
    }

    [Fact]
    public void Rebuild_replaces_adds_and_removes_tags()
    {
        var p = MinimalProfile();
        Assert.Equal(["wtpt", "cprt"], IccFile.ReadTags(p).Select(t => t.Signature));
        var q = IccFile.Rebuild(p, new Dictionary<string, byte[]?> { ["cprt"] = null, ["lumi"] = IccFile.XyzTag(0, 120, 0), ["wtpt"] = IccFile.XyzTag(0.95, 1, 1.09) });
        var tags = IccFile.TagMap(q);
        Assert.Equal(["wtpt", "lumi"], IccFile.ReadTags(q).Select(t => t.Signature));
        Assert.Equal(120, IccFile.ReadXyz(tags["lumi"])!.Value.Y, 4);
        Assert.Equal(0.95, IccFile.ReadXyz(tags["wtpt"])!.Value.X, 4);
        Assert.Equal(q.Length, (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(q));
        var info = IccFile.Header(q);
        Assert.Equal("2.2.0", info.IccVersion);
        Assert.Equal("Display device profile", info.ProfileClass);
        Assert.Equal(2, info.TagCount);
        Assert.Throws<IccProfileException>(() => IccFile.ReadTags(new byte[200]));
    }

    [Fact]
    public void Vcgt_mhc2_and_cicp_tags_round_trip()
    {
        var curves = DisplayCalibration.Identity(256);
        curves[2][128] = 0.4;
        var vcgt = IccFile.ReadVcgt(IccFile.VcgtTag(curves))!;
        Assert.Equal(256, vcgt[0].Length);
        Assert.Equal(0.4, vcgt[2][128], 4);

        var matrix = new double[,] { { 0.9, 0.05, 0 }, { 0.01, 1, 0 }, { 0, -0.02, 0.97 } };
        var tag = IccFile.Mhc2Tag(0.12, 180.5, matrix, curves);
        var read = IccFile.ReadMhc2(tag)!.Value;
        Assert.Equal(0.12, read.Min, 4);
        Assert.Equal(180.5, read.Peak, 4);
        Assert.Equal(-0.02, read.Matrix[2, 1], 4);
        Assert.Equal(0.4, read.Curves[2][128], 4);

        var cicp = IccFile.CicpTag(new Cicp(9, 16, 0, 1));
        var profile = IccFile.Rebuild(IccFileTests.MinimalProfile(), new Dictionary<string, byte[]?> { ["cicp"] = cicp });
        Assert.Equal("hdr10", IccFile.SignalMode(IccFile.TagMap(profile)));
        var sdr = IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["cicp"] = IccFile.CicpTag(new Cicp(1, 13, 0, 1)) });
        Assert.Equal("sdr", IccFile.SignalMode(IccFile.TagMap(sdr)));
        var hdrMhc2 = IccFile.Rebuild(IccFileTests.MinimalProfile(), new Dictionary<string, byte[]?> { ["MHC2"] = IccFile.Mhc2Tag(0, 600, matrix, curves) });
        Assert.Equal("hdr10", IccFile.SignalMode(IccFile.TagMap(hdrMhc2)));
    }

    [Fact]
    public void Curves_and_white_luminance()
    {
        byte[] gamma = [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, 2, 0x33];
        var table = IccFile.ReadCurve(gamma);
        Assert.Equal(4096, table.Length);
        Assert.Equal(0, table[0]);
        Assert.Equal(1, table[^1], 12);
        Assert.Equal(Math.Pow(2048 / 4095.0, 2 + 0x33 / 256.0), table[2048], 9);
        var targ = IccFile.TextTag("CTI3\nLUMINANCE_XYZ_CDM2 \"190.1 201.5 210.0\"\n");
        Assert.Equal(201.5, IccFile.WhiteLuminance(new Dictionary<string, byte[]> { ["targ"] = targ }));
        Assert.Equal(99.0, IccFile.WhiteLuminance(new Dictionary<string, byte[]> { ["lumi"] = IccFile.XyzTag(0, 99, 0) })!.Value, 3);
    }
}

public class DisplayCalibrationTests
{
    [Theory]
    [InlineData("srgb")]
    [InlineData("gamma22")]
    [InlineData("gamma24")]
    [InlineData("bt1886")]
    public void Sdr_curves_give_the_target_response_and_d65(string transfer)
    {
        var display = new SimulatedDisplay();
        var rows = ProfileData.Normalize(display.Read(SimulatedDisplay.Chart(33, 3)));
        var s = ProfileData.Summarize(rows);
        var cal = DisplayCalibration.SdrCurves(rows, s, transfer);
        Assert.False(cal.FellBackToIdentity);
        Assert.True(cal.NeutralGains.Max() <= 1 + 1e-9);
        double black = s.Black.Y, whiteCal = cal.CalibratedWhite;
        foreach (var v in new[] { 0.25, 0.5, 0.75, 1.0 })
        {
            int at = (int)Math.Round(v * (DisplayCalibration.VcgtEntries - 1));
            var (x, y, z) = display.Measure(cal.Curves[0][at], cal.Curves[1][at], cal.Curves[2][at]);
            var xy = new CieXyz(x, y, z).ToChromaticity();
            // White point lands near D65 at every level.
            Assert.InRange(xy.X, 0.3127 - 0.006, 0.3127 + 0.006);
            Assert.InRange(xy.Y, 0.3290 - 0.006, 0.3290 + 0.006);
            double expected = black + (whiteCal - black) * DisplayCalibration.TargetLinear(v, transfer, black / s.White.Y);
            Assert.InRange(y, expected * 0.95, expected * 1.05);
        }
    }

    [Fact]
    public void Target_transfers()
    {
        Assert.Equal(TransferFunctions.SrgbDecode(0.5), DisplayCalibration.TargetLinear(0.5, "srgb"), 12);
        Assert.Equal(Math.Pow(0.5, 2.4), DisplayCalibration.TargetLinear(0.5, "gamma24"), 12);
        Assert.Equal(0, DisplayCalibration.TargetLinear(0, "bt1886", 0.001), 9);
        Assert.Equal(1, DisplayCalibration.TargetLinear(1, "bt1886", 0.001), 9);
    }

    [Fact]
    public void Curves_invert_and_reexpress_rows()
    {
        var curve = Enumerable.Range(0, 1024).Select(i => Math.Pow(i / 1023.0, 1.1)).ToArray();
        Assert.Equal(511 / 1023.0, DisplayCalibration.InverseCurve(curve, curve[511]), 6);
        var rows = new List<ProfileRow> { new("a", 0.5, 0.25, 1, 255, 1, 1, 1) };
        var mapped = DisplayCalibration.ApplyToRows(rows, [curve, curve, curve]);
        Assert.Equal(0.5, Math.Pow(mapped[0].R, 1.1), 3);
        Assert.Equal(1, mapped[0].B, 9);
        var cal = DisplayCalibration.CalFile([curve, curve, curve], new DateTime(2026, 1, 1));
        Assert.Contains("NUMBER_OF_SETS 1024", cal);
        Assert.Contains("RGB_I RGB_R RGB_G RGB_B", cal);
    }

    [Fact]
    public void Isotonic_pools_violations()
    {
        var fit = DisplayCalibration.Isotonic([(0, 0), (0.25, 0.3), (0.5, 0.2), (0.75, 0.6), (1, 1)]);
        Assert.Equal(0.25, fit[1].Response, 9);
        Assert.Equal(0.25, fit[2].Response, 9);
        Assert.Equal(1, fit[4].Response, 9);
    }

    [Fact]
    public void Mhc2_sdr_and_identity()
    {
        var display = new SimulatedDisplay();
        var rows = ProfileData.Normalize(display.Read(SimulatedDisplay.Chart(33, 3)));
        var s = ProfileData.Summarize(rows);
        var mhc2 = DisplayCalibration.SdrMhc2(rows, s, "srgb");
        Assert.Equal(256, mhc2.Curves[0].Length);
        Assert.Equal(0, mhc2.Curves[1][0]);
        Assert.Equal(1, mhc2.Curves[1][^1]);
        Assert.True(mhc2.PeakLuminance <= s.White.Y + 1e-9);
        var check = DisplayCalibration.CheckMhc2(IccFile.Mhc2Tag(mhc2.MinLuminance, mhc2.PeakLuminance, mhc2.Matrix, mhc2.Curves), mhc2)!;
        Assert.Equal("passed", check.Status);
        Assert.Equal("monotonic", check.Curves);

        var identity = DisplayCalibration.IdentityMhc2(s, hdr: true, peakLuminance: 640);
        Assert.Equal(4096, identity.Curves[0].Length);
        var idCheck = DisplayCalibration.CheckMhc2(IccFile.Mhc2Tag(identity.MinLuminance, identity.PeakLuminance, identity.Matrix, identity.Curves), identity)!;
        Assert.Equal("identity", idCheck.Curves);
        Assert.Equal(640, idCheck.MetadataWhiteLuminanceNits, 3);
    }
}

public class ValidationAndReuseTests
{
    [Theory]
    [InlineData(0.9, 1.4, 3.9, "Excellent")]
    [InlineData(1.5, 2.0, 6.0, "Good")]
    [InlineData(2.5, 3.5, 9.0, "Fair")]
    [InlineData(0.5, 0.5, 11, "Poor")]
    public void Rating(double avg, double rms, double peak, string expected) => Assert.Equal(expected, IccValidation.RatingFor(avg, rms, peak));

    [Fact]
    public void Validation_statistics_and_json()
    {
        var rows = ProfileData.Normalize(new SimulatedDisplay().Read(SimulatedDisplay.Chart(5, 2)));
        var patches = Enumerable.Range(1, rows.Count).Select(i => (i, i * 0.1)).ToList();
        var check = new ArgyllCommands.ProfcheckOutput(rows.Count * 0.1, 1.2, 1.4, patches);
        var v = IccValidation.FromProfcheck(check, rows, IccFileTests.MinimalProfile(), IccCatalog.Model("clut"), "custom");
        Assert.Equal(10, v.WorstPatches.Count);
        Assert.Equal(rows.Count * 0.1, v.WorstPatches[0].De00, 6);
        Assert.Equal(rows.Count, v.AllPatches.Count);
        Assert.NotNull(v.MedianDe00);
        Assert.Equal(Math.Round(100.0 * 10 / rows.Count, 1), v.Distribution!.Within1Percent);
        Assert.Contains("Saved characterization: white xy", v.CharacterizationLine);
        Assert.Contains("Profile structure: ICC 2.2.0", v.StructureLine);
        var back = IccValidation.FromJson(v.ToJson())!;
        Assert.Equal(v.AverageDe00, back.AverageDe00);
        Assert.Equal(v.WorstPatches.Count, back.WorstPatches.Count);
        Assert.Equal(v.Characterization, back.Characterization);
        Assert.Null(IccValidation.FromJson("not json"));
    }

    [Fact]
    public void Signature_is_stable_and_sensitive()
    {
        var a = new ReuseContext { ProfileType = "sdr", MeterName = "Meter", PatchSize = "10", SettleMilliseconds = 500 };
        Assert.Matches("^[0-9a-f]{16}$", a.Signature());
        Assert.Equal(a.Signature(), (a with { }).Signature());
        Assert.NotEqual(a.Signature(), (a with { PatchSize = "18" }).Signature());
    }

    [Fact]
    public void Match_uses_each_saved_reading_once()
    {
        var chart = new List<ProfilePatch> { new(1, 1, 1, "W1"), new(1, 1, 1, "W2"), new(0.5, 0.5, 0.5, "G"), new(0.2, 0, 0, "R") };
        var saved = new List<ProfileReading>
        {
            new() { Name = "old white", RCode = 255, GCode = 255, BCode = 255, InputMax = 255, Y = 100 },
            new() { Name = "old grey", RCode = 128, GCode = 128, BCode = 128, InputMax = 255, Y = 20 },
            new() { Name = "hdr", RCode = 51, GCode = 0, BCode = 0, InputMax = 1023, Y = 1 },
        };
        var (reused, pending) = IccMeasurement.Match(chart, saved, 255);
        Assert.Equal(["W1", "G"], reused.Select(r => r.Name));
        Assert.Equal(["W2", "R"], pending.Select(p => p.Name));
    }

    [Fact]
    public void Hdr_clut_charts_trade_optimized_rows_for_neutral_probes_in_whole_groups()
    {
        Assert.Empty(IccMeasurement.HdrNeutralProbes("sdr", "clut"));
        Assert.Empty(IccMeasurement.HdrNeutralProbes("windows-hdr", "matrix"));
        var probes = IccMeasurement.HdrNeutralProbes("windows-hdr", "clut");
        Assert.Equal(66, probes.Count);
        Assert.Equal("ICC Neutral Jacobian 0051 R-", probes[0].Name);
        Assert.Equal(39 / 1023.0, probes[0].R, 12);
        Assert.Equal(51 / 1023.0, probes[0].G, 12);

        var chart = new List<ProfilePatch> { new(0, 0, 0, "ICC Black"), new(1, 1, 1, "ICC White") };
        for (var i = 1; i <= 20; i++) chart.Add(new ProfilePatch(i / 40.0, 0.9, 0.1, "ICC Optimized " + i));
        var injected = IccMeasurement.WithHdrNeutralProbes(chart, "kde-hdr", "clut", chart.Count);
        Assert.Equal(chart.Count, injected.Count);
        // 20 optimized rows leave room for three six-probe groups; the last optimized rows are replaced.
        Assert.Equal(18, injected.Count(p => p.Name.StartsWith("ICC Neutral Jacobian", StringComparison.Ordinal)));
        Assert.Equal(["ICC Optimized 1", "ICC Optimized 2"], injected.Where(p => p.Name.StartsWith("ICC Optimized", StringComparison.Ordinal)).Select(p => p.Name));
        Assert.Equal(chart, IccMeasurement.WithHdrNeutralProbes(chart, "sdr", "clut", chart.Count));
    }

    [Fact]
    public void Series_carries_codes_and_patch_size()
    {
        var patches = IccMeasurement.WithMetadataWhite([new ProfilePatch(1, 1, 1, "ICC White"), new ProfilePatch(0, 0, 0, "ICC Black"), new ProfilePatch(0.5, 0.25, 0, "X")], IccCatalog.Category("windows-hdr"));
        var series = IccMeasurement.ToSeries(patches, IccCatalog.Category("windows-hdr"), "apl_18", 1000, "t");
        Assert.Equal(4, series.Steps.Count);
        Assert.Equal(IccMeasurement.MetadataWhiteName, series.Steps[3].Name);
        Assert.Equal(1023, series.Steps[0].Patch.InputMax);
        Assert.Equal(18, series.Steps[0].Patch.AplPercent);
        Assert.Equal(Tpgc.Core.Patterns.SignalMode.Hdr10, series.Signal);
        Assert.True(series.Steps[0].IsWhiteReference && series.Steps[1].IsBlackReference && !series.Steps[3].IsWhiteReference);
        Assert.Equal(512, series.Steps[2].Patch.R);
        var reading = IccMeasurement.ToReading(series.Steps[2], 1, 2, 3);
        Assert.Equal((512, 256, 0, 1023), (reading.RCode, reading.GCode, reading.BCode, reading.InputMax));
        var sdr = IccMeasurement.ToSeries(patches.Take(3).ToList(), IccCatalog.Category("sdr"), "25", 1000, "t");
        Assert.Equal(25, sdr.Steps[0].Patch.WindowPercent);
        Assert.Null(sdr.Steps[0].Patch.AplPercent);
    }

    [Fact]
    public void Build_time_estimates()
    {
        var model = IccCatalog.Model("clut");
        var (expected, low, high) = BuildTimeEstimate.Estimate(model, "medium", 175, []);
        Assert.Equal(480, expected);
        Assert.True(low < expected && high > expected);
        var learned = BuildTimeEstimate.Estimate(model, "medium", 175, [new(175, 100), new(175, 120), new(175, 110)]);
        Assert.Equal(110, learned.Expected);
        Assert.Contains("remaining", BuildTimeEstimate.Describe(30, learned));
        Assert.Equal("1:01:05", IccMeasurement.FormatDuration(3665));
        Assert.Equal("0:09", IccMeasurement.FormatDuration(9));
    }
}

public class LibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-icclib-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void Names_list_find_and_delete()
    {
        var lib = new IccProfileLibrary(_folder);
        Assert.Empty(lib.List());
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-matrix.icc", IccProfileLibrary.ProfileFileName("Living Room", IccCatalog.Category("sdr"), IccCatalog.Model("clut")));
        Assert.Equal("Bad_name-HDR-MHC2-Curves-matrix.icc", IccProfileLibrary.ProfileFileName("Bad/name", IccCatalog.Category("windows-hdr"), IccCatalog.Model("matrix")));
        Assert.Equal("TPGC_display_profile", IccProfileLibrary.SafeBaseName("///"));
        Assert.False(IccProfileLibrary.IsProfileName("../x.icc"));

        Directory.CreateDirectory(_folder);
        var name = "A-SDR-Curves-matrix.icc";
        File.WriteAllBytes(Path.Combine(_folder, name), IccFileTests.MinimalProfile());
        File.WriteAllBytes(Path.Combine(_folder, "empty.icc"), []);
        Assert.Equal("A-SDR-Curves-matrix_(1).icc", lib.UniqueFileName(name));
        var saved = new SavedMeasurements
        {
            Profile = name,
            ReuseSignature = "0123456789abcdef",
            Readings = [new ProfileReading { Name = "w", RCode = 255, GCode = 255, BCode = 255, Y = 100 }],
            BuildConfig = new IccBuildConfig { Name = "A", Cicp = new Cicp(1, 13, 0, 1) },
        };
        File.WriteAllText(Path.Combine(_folder, name + ".measurements.json"), System.Text.Json.JsonSerializer.Serialize(saved, IccValidation.Json));
        File.WriteAllText(Path.Combine(_folder, "A-SDR-Curves-matrix.ti3"), "x");

        var list = lib.List();
        Assert.Single(list);
        Assert.True(list[0].HasMeasurements);
        Assert.False(list[0].HasValidation);
        Assert.False(list[0].CanConvert);
        var found = lib.FindReusable("0123456789ABCDEF");
        Assert.NotNull(found);
        Assert.Equal(new Cicp(1, 13, 0, 1), found!.BuildConfig!.Cicp);
        Assert.Null(lib.FindReusable("ffffffffffffffff"));

        lib.Delete(name);
        Assert.Single(Directory.GetFiles(_folder));
        Assert.Throws<FileNotFoundException>(() => lib.Delete(name));
    }

    [Fact]
    public void Description_and_unsupported()
    {
        var config = new IccBuildConfig { Name = "Desk", ProfileType = "windows-sdr", TargetTransfer = "gamma22" };
        Assert.Equal("Desk (SDR MHC2, Gamma 2.2)", IccProfileBuilder.Description(config));
        Assert.Equal("Desk", IccProfileBuilder.Description(config with { CalibrationMode = "none" }));
        Assert.Equal(120, IccProfileBuilder.Description(config with { Name = new string('x', 200), ProfileType = "sdr" }).Length);
        Assert.Null(IccProfileBuilder.Unsupported(config));
        Assert.NotNull(IccProfileBuilder.Unsupported(config with { ProfileModel = "lab_clut" }));
        // KDE HDR builds every calibration mode.
        Assert.Null(IccProfileBuilder.Unsupported(config with { ProfileType = "kde-hdr" }));
        Assert.Null(IccProfileBuilder.Unsupported(config with { ProfileType = "kde-hdr", CalibrationMode = "profile" }));
        Assert.Null(IccProfileBuilder.Unsupported(config with { ProfileType = "kde-hdr", CalibrationMode = "none" }));
        Assert.NotNull(IccProfileBuilder.Unsupported(config with { ProfileType = "kde-hdr", CalibrationMode = "auto" }));
        Assert.Equal("4.4", IccCatalog.EffectiveIccVersion("auto", "kde-hdr"));
        Assert.Equal("2.2", IccCatalog.EffectiveIccVersion("auto", "windows-hdr"));
        Assert.Equal(new Cicp(9, 16, 0, 1), Cicp.DefaultFor("windows-hdr"));
        Assert.Equal("1/13/0/1", Cicp.DefaultFor("sdr").ToString());
    }
}
