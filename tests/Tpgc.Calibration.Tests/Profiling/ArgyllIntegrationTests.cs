using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

/// <summary>
/// End-to-end builds with the real ArgyllCMS tools against a simulated display. The tests return
/// early on machines without the tools.
/// </summary>
public sealed class ArgyllIntegrationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-icc-it-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private IccProfileBuilder? Builder()
    {
        var tools = SimulatedDisplay.ArgyllFolder();
        if (tools is null) return null;
        return new IccProfileBuilder(new ProcessArgyllRunner(tools), new IccProfileLibrary(Path.Combine(_folder, "icc-profiles")));
    }

    private static async Task<IccBuildResult> Build(IccProfileBuilder builder, IccBuildConfig config, SimulatedDisplay display)
    {
        var category = config.Category;
        var preRead = display.Read(await builder.GeneratePatchesAsync(PatchSetSettings.PreRead), category.InputMax);
        var chart = await builder.GeneratePreconditionedPatchesAsync(preRead, config);
        Assert.InRange(chart.Count, config.PatchSettings.PatchCount - 2, config.PatchSettings.PatchCount + 2);
        var readings = display.Read(IccMeasurement.WithMetadataWhite(chart, category), category.InputMax);
        return await builder.BuildAsync(config, readings);
    }

    private static IccBuildConfig Config(string type, string model, string calibration, string preset = "small") => new()
    {
        Name = "Integration " + type,
        ProfileType = type,
        ProfileModel = model,
        ProfileQuality = "low",
        Quality = preset,
        CalibrationMode = calibration,
        TargetTransfer = "gamma22",
        B2aGrid = 17,
        PatchSettings = PatchSetSettings.Preset(model == "matrix" ? "matrix" : "clut", preset)!,
        MeterName = "Simulated meter",
    };

    [Fact]
    public async Task Sdr_vcgt_matrix_profile_carries_its_curves_and_converts_to_a_cube()
    {
        if (Builder() is not { } builder) return;
        var result = await Build(builder, Config("sdr", "matrix", "vcgt"), new SimulatedDisplay());

        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        var vcgt = IccFile.ReadVcgt(tags.GetValueOrDefault("vcgt"));
        Assert.NotNull(vcgt);
        Assert.Equal(3, vcgt!.Length);
        Assert.False(tags.ContainsKey("MHC2"));
        Assert.Contains("(SDR, Gamma 2.2)", IccFile.ReadText(tags.GetValueOrDefault("desc")) ?? "");
        // Where the calibration lives; no Windows association outside the MHC2 categories.
        Assert.Equal("vcgt", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
        Assert.False(tags.ContainsKey("pGAs"));
        Assert.True(result.Validation.AverageDe00 < 3, $"avg {result.Validation.AverageDe00}");
        Assert.NotEqual("", result.Validation.Rating);
        Assert.True(File.Exists(result.Path + ".validation.json"));
        Assert.NotNull(builder.Library.ReadValidation(result.FileName));
        Assert.Equal(result.FileName, builder.Library.ReadMeasurements(result.FileName)!.Profile);

        var entry = Assert.Single(builder.Library.List());
        Assert.True(entry.HasVcgt && entry.HasMatrix && entry.CanConvert);

        var cube = IccCubeConverter.ConvertToLibrary(result.Path, Path.Combine(_folder, "luts"), 17);
        var lines = File.ReadAllLines(cube.Path);
        Assert.Contains("LUT_3D_SIZE 17", lines);
        Assert.Equal(17 * 17 * 17, lines.Count(l => l.Length > 0 && char.IsDigit(l[0])));
        Assert.Equal("matrix", cube.Method);
        Assert.Equal("sdr", cube.SignalMode);
        Assert.True(File.Exists(Path.ChangeExtension(cube.Path, ".json")));
    }

    [Fact]
    public async Task Sdr_profile_mode_incorporates_the_calibration()
    {
        if (Builder() is not { } builder) return;
        var result = await Build(builder, Config("sdr", "matrix", "profile"), new SimulatedDisplay());
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        Assert.False(tags.ContainsKey("vcgt"));
        Assert.NotNull(result.Calibration);
        Assert.True(result.Validation.AverageDe00 < 3, $"avg {result.Validation.AverageDe00}");
    }

    [Fact]
    public async Task Windows_sdr_profile_has_an_mhc2_correction()
    {
        if (Builder() is not { } builder) return;
        var result = await Build(builder, Config("windows-sdr", "matrix", "vcgt"), new SimulatedDisplay());
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        var mhc2 = IccFile.ReadMhc2(tags.GetValueOrDefault("MHC2"));
        Assert.NotNull(mhc2);
        Assert.Equal(DisplayCalibration.Mhc2SdrEntries, mhc2!.Value.Curves[0].Length);
        Assert.InRange(mhc2.Value.Peak, 150, 250);
        Assert.NotNull(IccFile.ReadXyz(tags.GetValueOrDefault("lumi")));
        Assert.NotNull(result.Validation.Mhc2);
        Assert.Equal("passed", result.Validation.Mhc2!.Status);
        // The matrix undoes the measured primaries up to a uniform white-point scale.
        Assert.InRange(result.Validation.Mhc2.MatrixScale!.Value, 0.5, 1.002);
        Assert.InRange(result.Validation.Mhc2.MatrixRoundTripMaxError, 0, 0.002);
        Assert.Equal("windows-sdr", IccFile.ReadText(tags.GetValueOrDefault("pGAs")));
        Assert.Equal("vcgt", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
    }

    [Fact]
    public async Task An_uncalibrated_windows_sdr_profile_carries_an_identity_mhc2()
    {
        if (Builder() is not { } builder) return;
        var result = await Build(builder, Config("windows-sdr", "matrix", "none"), new SimulatedDisplay());
        Assert.Equal("passed", result.Validation.Mhc2!.Status);
        Assert.Equal("none", result.Validation.Mhc2.Calibration);
        Assert.Equal("identity", result.Validation.Mhc2.Curves);
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        Assert.Equal("none", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
    }

    [Fact]
    public async Task Clut_profile_converts_through_its_btoa_table()
    {
        if (Builder() is not { } builder) return;
        var config = Config("sdr", "clut", "none") with
        {
            PatchSettings = new PatchSetSettings { PatchCount = 120, WhitePatches = 2, BlackPatches = 2, GreySteps = 17, SingleChannelSteps = 9, AutoPrecondition = true },
            Quality = "custom",
        };
        var result = await Build(builder, config, new SimulatedDisplay());
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        Assert.True(tags.ContainsKey("A2B0") && tags.ContainsKey("B2A0"));
        Assert.Null(result.Calibration);
        var cube = IccCubeConverter.ConvertToLibrary(result.Path, Path.Combine(_folder, "luts"), 17);
        Assert.Equal("clut", cube.Method);
        // White stays near full drive and black near zero.
        var nodes = File.ReadAllLines(cube.Path).Where(l => l.Length > 0 && char.IsDigit(l[0])).ToList();
        var black = nodes[0].Split(' ').Select(double.Parse).ToArray();
        var white = nodes[^1].Split(' ').Select(double.Parse).ToArray();
        Assert.All(black, v => Assert.InRange(v, 0, 0.05));
        Assert.All(white, v => Assert.InRange(v, 0.8, 1));
    }

    [Fact]
    public async Task Kde_hdr_profile_is_icc_v44_with_cicp()
    {
        if (Builder() is not { } builder) return;
        var tools = SimulatedDisplay.ArgyllFolder()!;
        var help = await new ProcessArgyllRunner(tools).RunAsync("colprof", ["-?"], WorkFolder(), TimeSpan.FromSeconds(30), default);
        if (!help.Output.Contains("ICC v4.4", StringComparison.Ordinal)) return;
        var result = await Build(builder, Config("kde-hdr", "matrix", "none"), new SimulatedDisplay { Pq = true, WhiteNits = 1000 });
        var bytes = File.ReadAllBytes(result.Path);
        Assert.Equal(4, bytes[8]);
        var tags = IccFile.TagMap(bytes);
        Assert.True(tags.ContainsKey("cicp"));
        Assert.Equal("hdr10", IccFile.SignalMode(tags));
    }

    /// <summary>True when the ArgyllCMS build writes ICC v4.4 profiles, which KDE HDR needs.</summary>
    private async Task<bool> HasIcc44()
    {
        var help = await new ProcessArgyllRunner(SimulatedDisplay.ArgyllFolder()!).RunAsync("colprof", ["-?"], WorkFolder(), TimeSpan.FromSeconds(30), default);
        return help.Output.Contains("ICC v4.4", StringComparison.Ordinal);
    }

    /// <summary>A KDE HDR build with a dense grey ramp and primary ramps, as calibrated HDR builds need.</summary>
    private static IccBuildConfig KdeConfig(string model, string calibration) => Config("kde-hdr", model, calibration) with
    {
        PatchSettings = new PatchSetSettings { PatchCount = 160, WhitePatches = 2, BlackPatches = 2, GreySteps = 33, SingleChannelSteps = 17, AutoPrecondition = true },
        Quality = "custom",
        B2aGrid = 33,
    };

    private static readonly SimulatedDisplay HdrDisplay = new() { Pq = true, PqTracking = true, WhiteNits = 1000 };

    /// <summary>The input-shaper entry count of a profile's mft2 B2A0 table.</summary>
    private static int B2aInputEntries(Dictionary<string, byte[]> tags)
    {
        var b2a = tags["B2A0"];
        Assert.Equal("mft2", System.Text.Encoding.ASCII.GetString(b2a, 0, 4));
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(b2a.AsSpan(48));
    }

    [Fact]
    public async Task Kde_hdr_matrix_vcgt_profile_carries_its_pq_curves()
    {
        if (Builder() is not { } builder || !await HasIcc44()) return;
        var result = await Build(builder, KdeConfig("matrix", "vcgt"), HdrDisplay);
        var bytes = File.ReadAllBytes(result.Path);
        Assert.Equal(4, bytes[8]);
        var tags = IccFile.TagMap(bytes);
        var vcgt = IccFile.ReadVcgt(tags.GetValueOrDefault("vcgt"));
        Assert.NotNull(vcgt);
        Assert.Equal(3, vcgt!.Length);
        // A trim of the wire signal, not a re-encoding.
        Assert.InRange(WindowsHdrMhc2.TrimDeviation(vcgt), 0, 0.08);
        Assert.False(tags.ContainsKey("MHC2"));
        Assert.False(tags.ContainsKey("pGAs"));
        Assert.True(tags.ContainsKey("cicp"));
        Assert.Equal("vcgt", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
        Assert.NotNull(result.Calibration);
        Assert.Equal("", result.Note);
        Assert.Equal("vcgt", result.Validation.CalibrationMode);
        Assert.True(result.Validation.AverageDe00 < 3, $"avg {result.Validation.AverageDe00}");
    }

    [Fact]
    public async Task Kde_hdr_clut_vcgt_profile_has_a_pq_shaped_btoa()
    {
        if (Builder() is not { } builder || !await HasIcc44()) return;
        var result = await Build(builder, KdeConfig("clut", "vcgt"), HdrDisplay);
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        Assert.NotNull(IccFile.ReadVcgt(tags.GetValueOrDefault("vcgt")));
        Assert.False(tags.ContainsKey("MHC2"));
        // The PQ reshaping gives the B2A table 32767-entry PQ input shapers and at least the selected cube.
        Assert.Equal(32767, B2aInputEntries(tags));
        Assert.True(tags["B2A0"][10] >= 33);
        Assert.Equal("vcgt", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
        Assert.Equal(33, result.Validation.B2aGrid);
        Assert.True(result.Validation.AverageDe00 < 5, $"avg {result.Validation.AverageDe00}");
    }

    [Fact]
    public async Task Kde_hdr_clut_profile_mode_composes_the_calibration_into_the_btoa()
    {
        if (Builder() is not { } builder || !await HasIcc44()) return;
        var result = await Build(builder, KdeConfig("clut", "profile"), HdrDisplay);
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        Assert.False(tags.ContainsKey("vcgt"));
        Assert.False(tags.ContainsKey("MHC2"));
        Assert.True(tags.ContainsKey("cicp") && tags.ContainsKey("A2B0"));
        Assert.Equal(32767, B2aInputEntries(tags));
        Assert.Equal("profile", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
        // The composed curves are a real trim, not the identity fallback.
        Assert.Equal("", result.Note);
        Assert.NotNull(result.Calibration);
        Assert.InRange(WindowsHdrMhc2.TrimDeviation(result.Calibration!), 0.001, 0.08);
        Assert.Equal("profile", result.Validation.CalibrationMode);
        Assert.True(result.Validation.AverageDe00 < 5, $"avg {result.Validation.AverageDe00}");
    }

    [Fact]
    public async Task Kde_hdr_matrix_profile_mode_incorporates_the_calibration()
    {
        if (Builder() is not { } builder || !await HasIcc44()) return;
        var config = KdeConfig("matrix", "profile");
        var chart = await builder.GeneratePreconditionedPatchesAsync(HdrDisplay.Read(await builder.GeneratePatchesAsync(PatchSetSettings.PreRead), 1023), config);
        var readings = HdrDisplay.Read(chart, 1023);
        var result = await builder.BuildAsync(config, readings);
        var raw = await builder.BuildAsync(config with { CalibrationMode = "none", Name = "Integration raw" }, readings);
        var bytes = File.ReadAllBytes(result.Path);
        // applycal ran on a v2 header; the v4.4 header and CICP come back.
        Assert.Equal(4, bytes[8]);
        var tags = IccFile.TagMap(bytes);
        Assert.False(tags.ContainsKey("vcgt"));
        Assert.False(tags.ContainsKey("MHC2"));
        Assert.True(tags.ContainsKey("cicp"));
        Assert.Equal("profile", IccFile.ReadText(tags.GetValueOrDefault("pGCm")));
        Assert.NotNull(result.Calibration);
        // applycal folded the white-point and PQ trim into the tone curves, so against the raw
        // characterization the profile now departs from the uncalibrated fit by the calibration.
        var rawTags = IccFile.TagMap(File.ReadAllBytes(raw.Path));
        Assert.False(tags["bTRC"].AsSpan().SequenceEqual(rawTags["bTRC"]));
        Assert.True(result.Validation.AverageDe00 > raw.Validation.AverageDe00, $"avg {result.Validation.AverageDe00} vs raw {raw.Validation.AverageDe00}");
    }

    [Fact]
    public async Task A_kde_hdr_ramp_that_jumps_presentation_state_is_refused()
    {
        if (Builder() is not { } builder) return;
        var config = Config("kde-hdr", "matrix", "none") with
        {
            PatchSettings = new PatchSetSettings { PatchCount = 120, WhitePatches = 2, BlackPatches = 2, GreySteps = 33, SingleChannelSteps = 9, AutoPrecondition = false },
            Quality = "custom",
        };
        var display = new SimulatedDisplay { Pq = true, WhiteNits = 1000 };
        var chart = await builder.GeneratePreconditionedPatchesAsync(display.Read(await builder.GeneratePatchesAsync(PatchSetSettings.PreRead), 1023), config);
        // Neutral patches from 50% up read 100 cd/m2 brighter: the display changed state mid-run.
        var readings = display.Read(IccMeasurement.WithMetadataWhite(chart, config.Category), 1023)
            .Select(r => r.RCode == r.GCode && r.GCode == r.BCode && r.RCode >= 0.5 * 1023 && r.Y > 0
                ? r with { X = r.X * (r.Y + 100) / r.Y, Y = r.Y + 100, Z = r.Z * (r.Y + 100) / r.Y }
                : r)
            .ToList();
        var error = await Assert.ThrowsAsync<IccProfileException>(() => builder.BuildAsync(config, readings));
        Assert.Contains("presentation response", error.Message);
    }

    [Fact]
    public async Task Windows_hdr_profile_takes_its_peak_from_the_metadata_white()
    {
        if (Builder() is not { } builder) return;
        var result = await Build(builder, Config("windows-hdr", "matrix", "none"), new SimulatedDisplay { Pq = true, WhiteNits = 1000 });
        var tags = IccFile.TagMap(File.ReadAllBytes(result.Path));
        var mhc2 = IccFile.ReadMhc2(tags.GetValueOrDefault("MHC2"));
        Assert.NotNull(mhc2);
        Assert.Equal(DisplayCalibration.Mhc2HdrEntries, mhc2!.Value.Curves[0].Length);
        Assert.True(mhc2.Value.Peak > 250, $"peak {mhc2.Value.Peak}");
        Assert.Equal("hdr10", IccFile.SignalMode(tags));
    }

    private string WorkFolder()
    {
        Directory.CreateDirectory(_folder);
        return _folder;
    }
}
