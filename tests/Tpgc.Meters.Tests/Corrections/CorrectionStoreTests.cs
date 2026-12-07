using System.Text;
using Tpgc.Core.Meters;
using Tpgc.Meters.Corrections;

namespace Tpgc.Meters.Tests.Corrections;

public sealed class CorrectionStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private readonly string _folder = CorrectionTestData.NewFolder();

    public void Dispose() => CorrectionStore.TryDeleteFolder(_folder);

    private CorrectionStore Store(IArgyllToolRunner? tools = null) => new(Path.Combine(_folder, "corrections"), tools, () => Now);

    [Theory]
    [InlineData("LG G4 WRGB OLED", CorrectionFormat.Ccss, "LG_G4_WRGB_OLED.ccss")]
    [InlineData("Panel.ccss", CorrectionFormat.Ccss, "Panel.ccss")]
    [InlineData("a/b\\c:d*?", CorrectionFormat.Ccmx, "abcd.ccmx")]
    [InlineData("", CorrectionFormat.Ccmx, "custom_ccmx.ccmx")]
    public void Safe_file_names(string name, CorrectionFormat format, string expected)
    {
        Assert.Equal(expected, CorrectionStore.SafeFileName(name, format));
    }

    [Fact]
    public void Long_names_are_cut_to_sixty_characters()
    {
        Assert.Equal(60 + ".ccss".Length, CorrectionStore.SafeFileName(new string('x', 100), CorrectionFormat.Ccss).Length);
    }

    [Fact]
    public void Kinds_are_detected()
    {
        Assert.Equal(ImportKind.Ccss, CorrectionStore.Detect(Encoding.UTF8.GetBytes(CorrectionTestData.Ccss()), "a.txt"));
        Assert.Equal(ImportKind.Ccmx, CorrectionStore.Detect(Encoding.UTF8.GetBytes("CCMX\n\n"), "a.txt"));
        Assert.Equal(ImportKind.Ccmx, CorrectionStore.Detect(Encoding.UTF8.GetBytes("whatever"), "a.ccmx"));
        Assert.Equal(ImportKind.Ti3, CorrectionStore.Detect(Encoding.UTF8.GetBytes("CTI3\nTARGET_INSTRUMENT \"i1 Pro\"\nSPECTRAL_BANDS \"36\"\nBEGIN_DATA_FORMAT\n"), "a.ti3"));
        Assert.Equal(ImportKind.Edr, CorrectionStore.Detect([1, 0, 2, 3], "a.bin"));
        Assert.Equal(ImportKind.Edr, CorrectionStore.Detect(Encoding.UTF8.GetBytes("text"), "a.EDR"));
        Assert.Equal(ImportKind.Csv, CorrectionStore.Detect(Encoding.UTF8.GetBytes("nm,r,g,b"), "a.csv"));
    }

    [Fact]
    public async Task Ccss_import_is_saved_under_the_profile_name()
    {
        CorrectionStore store = Store();
        ImportResult result = await store.ImportAsync(Encoding.UTF8.GetBytes(CorrectionTestData.Ccss()), "x.ccss", "My panel", null);

        Assert.Equal("My_panel.ccss", result.FileName);
        Assert.Equal(CorrectionFormat.Ccss, result.Format);
        Assert.Equal("CCSS profile saved", result.Message);
        Assert.True(store.Exists("My_panel.ccss"));
    }

    [Fact]
    public async Task Same_name_is_refused_unless_overwrite_is_asked()
    {
        CorrectionStore store = Store();
        byte[] content = Encoding.UTF8.GetBytes(CorrectionTestData.Ccss());
        await store.ImportAsync(content, "x.ccss", "Panel", null);

        var error = await Assert.ThrowsAsync<CorrectionImportException>(() => store.ImportAsync(content, "x.ccss", "Panel", null));
        Assert.Equal("A custom CCSS with that name already exists", error.Message);
        await store.ImportAsync(content, "x.ccss", "Panel", null, overwrite: true);
    }

    [Fact]
    public async Task Invalid_ccmx_and_size_and_name_are_refused()
    {
        CorrectionStore store = Store();
        var badMatrix = await Assert.ThrowsAsync<CorrectionImportException>(() => store.ImportAsync(Encoding.UTF8.GetBytes("CCMX\n\nCOLOR_REP \"XYZ\"\n"), "a.ccmx", "A", null));
        Assert.Equal("Invalid CCMX file: missing instrument", badMatrix.Message);
        var tooSmall = await Assert.ThrowsAsync<CorrectionImportException>(() => store.ImportAsync([1, 2], "a.ccss", "A", null));
        Assert.Equal("Invalid file size", tooSmall.Message);
        await Assert.ThrowsAsync<CorrectionImportException>(() => store.ImportAsync(Encoding.UTF8.GetBytes(CorrectionTestData.Ccss()), "a.ccss", " ", null));
    }

    [Fact]
    public async Task Csv_and_edr_imports_are_converted()
    {
        CorrectionStore store = Store();
        ImportResult csv = await store.ImportAsync(Encoding.UTF8.GetBytes(CorrectionTestData.TableCsv()), "a.csv", "From CSV", null);
        Assert.Equal("CSV converted to CCSS", csv.Message);
        Assert.Equal(4, SpectralCorrection.Load(store.PathOf(csv.FileName)).Samples.Count);

        byte[] edr = EdrFile.Write(SpectralCorrection.Parse(CorrectionTestData.Ccss()), "x", Now);
        ImportResult fromEdr = await store.ImportAsync(edr, "a.edr", "From EDR", null);
        Assert.Equal("EDR converted to CCSS", fromEdr.Message);
        Assert.Equal(4, SpectralCorrection.Load(store.PathOf(fromEdr.FileName)).Samples.Count);
    }

    [Fact]
    public async Task Packed_edr_goes_through_oeminst()
    {
        var tools = new FakeToolRunner((tool, args, dir) =>
        {
            File.WriteAllText(Path.Combine(dir, "Converted.ccss"), CorrectionTestData.Ccss());
            return new ToolResult(0, "done");
        }, "oeminst");
        CorrectionStore store = Store(tools);
        byte[] packed = [(byte)'M', (byte)'Z', 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];

        ImportResult result = await store.ImportAsync(packed, "setup.exe", "Packed", null);

        Assert.Equal("EDR converted to CCSS", result.Message);
        Assert.Equal("oeminst", tools.Calls[0].Tool);
        Assert.Equal(["-c", "input.edr"], tools.Calls[0].Arguments);
        await Assert.ThrowsAsync<CorrectionImportException>(() => Store().ImportAsync(packed, "setup.exe", "No tools", null));
    }

    [Fact]
    public async Task Ti3_import_runs_ccxxmake_with_the_technology_letter()
    {
        var tools = new FakeToolRunner((tool, args, dir) =>
        {
            File.WriteAllText(Path.Combine(dir, args[^1]), CorrectionTestData.Ccss());
            return new ToolResult(0, "");
        }, "ccxxmake");
        CorrectionStore store = Store(tools);
        byte[] ti3 = Encoding.UTF8.GetBytes("CTI3\nTARGET_INSTRUMENT \"i1 Pro\"\nSPECTRAL_BANDS \"36\"\nBEGIN_DATA_FORMAT\nSAMPLE_ID\nEND_DATA_FORMAT\n");

        await Assert.ThrowsAsync<CorrectionImportException>(() => store.ImportAsync(ti3, "a.ti3", "Ti3", null));
        ImportResult result = await store.ImportAsync(ti3, "a.ti3", "Ti3", "lcd_wled_ips");

        Assert.Equal("TI3 converted to CCSS", result.Message);
        Assert.Equal(["-S", "-t", "8", "-I", "Ti3", "-f", "input.ti3", "output.ccss"], tools.Calls[^1].Arguments);
        Assert.StartsWith("CTI3", tools.Calls[^1].Files["input.ti3"]);
    }

    [Fact]
    public async Task Failed_conversion_reports_the_tool_output()
    {
        var tools = new FakeToolRunner((_, _, _) => new ToolResult(1, "ccxxmake: Error -\n  bad file"), "ccxxmake");
        byte[] ti3 = Encoding.UTF8.GetBytes("CTI3\nTARGET_INSTRUMENT \"i1 Pro\"\nSPECTRAL_BANDS \"36\"\nBEGIN_DATA_FORMAT\n");
        var error = await Assert.ThrowsAsync<CorrectionImportException>(() => Store(tools).ImportAsync(ti3, "a.ti3", "Ti3", "lcd"));
        Assert.Equal("ccxxmake: Error - bad file", error.Message);
    }

    [Fact]
    public async Task Rename_moves_the_file_and_updates_the_descriptor()
    {
        CorrectionStore store = Store();
        ImportResult imported = await store.ImportAsync(Encoding.UTF8.GetBytes(CorrectionTestData.Ccss()), "a.ccss", "Old name", null);

        string renamed = store.Rename(imported.FileName, "New name");

        Assert.Equal("New_name.ccss", renamed);
        Assert.False(store.Exists("Old_name.ccss"));
        Assert.Equal("New name", SpectralCorrection.Load(store.PathOf(renamed)).Descriptor);
        Assert.Equal("new_NAME.ccss", store.Rename(renamed, "new NAME"));
        Assert.True(store.Exists("new_NAME.ccss"));
    }

    [Fact]
    public async Task Rename_onto_another_file_is_refused()
    {
        CorrectionStore store = Store();
        byte[] content = Encoding.UTF8.GetBytes(CorrectionTestData.Ccss());
        await store.ImportAsync(content, "a.ccss", "One", null);
        await store.ImportAsync(content, "a.ccss", "Two", null);
        Assert.Throws<CorrectionImportException>(() => store.Rename("One.ccss", "Two"));
    }

    [Fact]
    public async Task Delete_removes_only_names_inside_the_folder()
    {
        CorrectionStore store = Store();
        await store.ImportAsync(Encoding.UTF8.GetBytes(CorrectionTestData.Ccss()), "a.ccss", "Gone", null);

        Assert.True(store.Delete("Gone.ccss"));
        Assert.False(store.Delete("Gone.ccss"));
        Assert.Throws<CorrectionImportException>(() => store.Delete("..\\..\\x.ccss".Replace("\\", "/") + "/../y.txt"));
    }

    [Fact]
    public async Task Imported_files_are_listed_by_the_library_as_user_files()
    {
        CorrectionStore store = Store();
        await store.ImportAsync(Encoding.UTF8.GetBytes(CorrectionTestData.Ccss()), "a.ccss", "Listed", null);
        var library = new CorrectionLibrary(Path.Combine(_folder, "no-bundled"), store.Directory);

        CorrectionFile file = Assert.Single(library.List());
        Assert.Equal(CorrectionSource.User, file.Source);
        Assert.Equal("custom_Listed.ccss", file.Token);
        Assert.Equal(store.PathOf("Listed.ccss"), library.ResolveDisplayType(file.Token).CorrectionFile);
    }
}

public sealed class CorrectionCreatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    private static MeasuredSpectrum Spectrum(double scale) =>
        new(380, 730, Enumerable.Range(0, 36).Select(i => scale * (1 + i % 5)).ToArray());

    private static IReadOnlyList<PatchReading> SpectralReadings() =>
        CorrectionCreator.Patches.Select((p, i) => new PatchReading(10 + i, 20 + i, 30 + i, Spectrum(i + 1))).ToArray();

    [Fact]
    public void Ti3_carries_the_keywords_ccxxmake_needs()
    {
        var creator = new CorrectionCreator(new FakeToolRunner((_, _, _) => new ToolResult(0, "")), () => Now);
        string ti3 = creator.WriteTi3(SpectralReadings(), new CreationInstrument("X-Rite i1 Pro", true), includeSpectrum: true, refresh: false);

        Assert.StartsWith("CTI3", ti3);
        Assert.Contains("TARGET_INSTRUMENT \"X-Rite i1 Pro\"", ti3);
        Assert.Contains("INSTRUMENT_TYPE_SPECTRAL \"YES\"", ti3);
        Assert.Contains("DISPLAY_TYPE_REFRESH \"NO\"", ti3);
        Assert.Contains("SPECTRAL_BANDS \"36\"", ti3);
        Assert.Contains("NUMBER_OF_FIELDS 43", ti3);
        Assert.Contains("SAMPLE_ID RGB_R RGB_G RGB_B XYZ_X XYZ_Y XYZ_Z SPEC_380 SPEC_390", ti3);
        Assert.Contains("SPEC_730\n", ti3);
        Assert.Contains("\n4 100.000000 100.000000 100.000000 13.000000 23.000000 33.000000 ", ti3);
    }

    [Fact]
    public void Colorimeter_ti3_records_its_base_display_type()
    {
        var creator = new CorrectionCreator(new FakeToolRunner((_, _, _) => new ToolResult(0, "")), () => Now);
        IReadOnlyList<PatchReading> readings = CorrectionCreator.Patches.Select(_ => new PatchReading(1, 2, 3)).ToArray();
        string ti3 = creator.WriteTi3(readings, new CreationInstrument("X-Rite i1 DisplayPro, ColorMunki Display", false, "c"), includeSpectrum: false, refresh: true);

        Assert.Contains("INSTRUMENT_TYPE_SPECTRAL \"NO\"", ti3);
        Assert.Contains("DISPLAY_TYPE_BASE_ID \"2\"", ti3);
        Assert.Contains("DISPLAY_TYPE_REFRESH \"YES\"", ti3);
        Assert.DoesNotContain("SPEC_", ti3);
    }

    [Fact]
    public async Task Ccmx_is_built_by_ccxxmake_from_two_files()
    {
        var tools = new FakeToolRunner((_, args, dir) =>
        {
            File.WriteAllText(Path.Combine(dir, args[^1]), "CCMX\n");
            return new ToolResult(0, "");
        }, "ccxxmake");
        var creator = new CorrectionCreator(tools, () => Now);
        IReadOnlyList<PatchReading> readings = CorrectionCreator.Patches.Select(_ => new PatchReading(1, 2, 3)).ToArray();

        string text = await creator.CreateCcmxAsync("My TV", "oled_generic",
            new CreationInstrument("X-Rite i1 Pro", true), readings,
            new CreationInstrument("X-Rite i1 DisplayPro, ColorMunki Display", false), readings);

        Assert.Equal("CCMX\nKEYWORD \"REFERENCE\"\nREFERENCE \"X-Rite i1 Pro\"\n", text);
        Assert.Equal(["-t", "w", "-I", "My TV", "-E", "My TV", "-f", "reference.ti3,target.ti3", "output.ccmx"], tools.Calls[0].Arguments);
        Assert.Contains("INSTRUMENT_TYPE_SPECTRAL \"YES\"", tools.Calls[0].Files["reference.ti3"]);
        Assert.Contains("INSTRUMENT_TYPE_SPECTRAL \"NO\"", tools.Calls[0].Files["target.ti3"]);
    }

    [Fact]
    public async Task Ccss_needs_spectra_and_a_technology()
    {
        var tools = new FakeToolRunner((_, _, _) => new ToolResult(0, ""), "ccxxmake");
        var creator = new CorrectionCreator(tools, () => Now);
        IReadOnlyList<PatchReading> noSpectra = CorrectionCreator.Patches.Select(_ => new PatchReading(1, 2, 3)).ToArray();

        await Assert.ThrowsAsync<CorrectionImportException>(() => creator.CreateCcssAsync("x", "oled_generic", new CreationInstrument("i1 Pro", true), noSpectra));
        await Assert.ThrowsAsync<CorrectionImportException>(() => creator.CreateCcssAsync("x", "", new CreationInstrument("i1 Pro", true), SpectralReadings()));
        // ccxxmake ran but wrote nothing.
        await Assert.ThrowsAsync<CorrectionImportException>(() => creator.CreateCcssAsync("x", "oled_generic", new CreationInstrument("i1 Pro", true), SpectralReadings()));
        Assert.Equal(["-S", "-t", "w", "-I", "x", "-E", "x", "-f", "reference.ti3", "output.ccss"], tools.Calls[0].Arguments);
    }

    [Fact]
    public async Task Measuring_shows_each_patch_before_reading_it()
    {
        var shown = new List<string>();
        var reader = new ScriptedReader(() => new PatchReading(shown.Count, 0, 0));
        var progress = new List<string>();

        IReadOnlyList<PatchReading> readings = await CorrectionCreator.MeasureAsync(
            reader,
            (patch, _) => { shown.Add(patch.Name); return Task.CompletedTask; },
            new SyncProgress(progress.Add),
            CancellationToken.None);

        Assert.Equal(["Red", "Green", "Blue", "White"], shown);
        Assert.Equal([1.0, 2, 3, 4], readings.Select(r => r.X));
        Assert.Equal("Measuring red (1 of 4)", progress[0]);
    }

    [Fact]
    public void Spotread_spectrum_is_parsed()
    {
        const string output = " Result is XYZ: 1 2 3\nSpectrum from 380.000 to 730.000 nm in 3 steps\n0.1, 0.25, 3e-2\nPeak value 0.25 at 555\n";
        MeasuredSpectrum? spectrum = CorrectionCreator.ParseSpotreadSpectrum(output);

        Assert.NotNull(spectrum);
        Assert.Equal(380, spectrum!.StartNm);
        Assert.Equal(730, spectrum.EndNm);
        Assert.Equal([0.1, 0.25, 0.03], spectrum.Values);
        Assert.Null(CorrectionCreator.ParseSpotreadSpectrum("Spectrum from 380.000 to 730.000 nm in 4 steps\n1, 2\n"));
        Assert.Null(CorrectionCreator.ParseSpotreadSpectrum("nothing"));
    }

    [Theory]
    [InlineData("X-Rite i1 Pro 2", null, true, true)]
    [InlineData("anything", "0971:2000", true, true)]
    [InlineData("ColorMunki Photo", null, true, true)]
    [InlineData("i1 Display Pro", null, true, false)]
    [InlineData("Klein K10", null, true, false)]
    [InlineData("X-Rite i1 Pro 2", null, false, false)]
    public void High_resolution_support(string model, string? usb, bool spectrometer, bool expected)
    {
        Assert.Equal(expected, CorrectionCreator.SupportsHighResolution(model, usb, spectrometer));
    }

    private sealed class ScriptedReader(Func<PatchReading> next) : IPatchReader
    {
        public Task<PatchReading> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(next());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}

public sealed class SpotreadPatchReaderTests
{
    [Fact]
    public async Task Spectrometer_is_started_with_spectrum_output_and_each_reading_carries_it()
    {
        const string reading = "\nSpectrum from 380.000 to 730.000 nm in 3 steps\n1.5, 2.5, 0.5\nPeak value 2.5 at 555.0 nm\n" +
                               "\n Result is XYZ: 95.047000 100.000000 108.883000, Yxy: 100.000000 0.312727 0.329023\n";
        FakeProcessHost host = FakeProcessHost.Replaying(reading + Transcript.Prompt);
        var options = new SpotreadOptions
        {
            Locator = new ArgyllLocator(Path.Combine(Path.GetTempPath(), "tpgc-no-argyll")),
            Port = 2,
            Kind = MeterKind.Spectrometer,
            Model = "Test Spectrometer",
            CalibrationRegistry = new StartupCalibrationRegistry(),
            StartupTimeout = TimeSpan.FromSeconds(5),
            ReadTimeout = TimeSpan.FromSeconds(5),
            QuitGrace = TimeSpan.FromMilliseconds(300),
            KillGrace = TimeSpan.FromMilliseconds(200),
            PostExitDelay = TimeSpan.Zero,
        };

        // An instrument already checked this session is still calibrated again for a correction.
        options.CalibrationRegistry.MarkChecked("Test Spectrometer");
        await using SpotreadPatchReader reader = await SpotreadPatchReader.OpenAsync(options, "l", highResolution: true, host).WaitAsync(TimeSpan.FromSeconds(20));
        PatchReading result = await reader.ReadAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.DoesNotContain("-N", reader.Arguments);
        Assert.Contains("-s", reader.Arguments);
        Assert.Contains("-H", reader.Arguments);
        Assert.Equal(100, result.Y, 6);
        Assert.Equal([1.5, 2.5, 0.5], result.Spectrum!.Values);
    }
}
