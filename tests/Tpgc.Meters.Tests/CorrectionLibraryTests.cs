using Tpgc.Core.Meters;

namespace Tpgc.Meters.Tests;

/// <summary>Locates the correction files of the reference product, when they are reachable.</summary>
internal static class ReferenceCorrections
{
    public const string EnvironmentVariable = "TPGC_REFERENCE_CCSS_DIR";

    public static string? Directory { get; } = Find();

    private static string? Find()
    {
        string[] candidates =
        [
            Environment.GetEnvironmentVariable(EnvironmentVariable) ?? string.Empty,
            @"z:\Projects\PGenerator_reference\PGenerator_plus\usr\share\PGenerator\ccss",
            @"\\homebase\homestorage\Projects\PGenerator_reference\PGenerator_plus\usr\share\PGenerator\ccss",
            "/mnt/homestorage/Projects/PGenerator_reference/PGenerator_plus/usr/share/PGenerator/ccss",
        ];
        foreach (string candidate in candidates)
        {
            try
            {
                if (candidate.Length > 0 && System.IO.Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (IOException)
            {
            }
        }

        return null;
    }
}

/// <summary>A test that is skipped when the reference correction files cannot be reached.</summary>
public sealed class ReferenceCorrectionsFactAttribute : FactAttribute
{
    public ReferenceCorrectionsFactAttribute()
    {
        if (ReferenceCorrections.Directory is null)
        {
            Skip = "The reference correction files are not available on this machine.";
        }
    }
}

public class CorrectionLibraryReferenceTests
{
    private static CorrectionLibrary Library => new(ReferenceCorrections.Directory!);

    [ReferenceCorrectionsFact]
    public void Every_reference_file_is_indexed_with_its_header()
    {
        IReadOnlyList<CorrectionFile> files = Library.List();

        Assert.True(files.Count >= 200, $"only {files.Count} files were found");
        Assert.All(files, f =>
        {
            Assert.Equal(CorrectionSource.Bundled, f.Source);
            Assert.Equal(CorrectionFormat.Ccss, f.Format);
            Assert.StartsWith("ccss_", f.Token);
            Assert.False(string.IsNullOrWhiteSpace(f.DisplayName));
            Assert.Contains(f.DisplayTypeFlag, new[] { "l", "c" });
            Assert.False(string.IsNullOrWhiteSpace(f.Display + f.Technology + f.Descriptor), f.FileName);
        });
        Assert.Equal(files.Select(f => f.FileName), files.Select(f => f.FileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
    }

    [ReferenceCorrectionsFact]
    public void Header_fields_are_read()
    {
        IReadOnlyList<CorrectionFile> files = Library.List();

        CorrectionFile crt = files.Single(f => f.FileName == "CRT.ccss");
        Assert.Equal("CCSS for CRT", crt.Descriptor);
        Assert.Equal("Argyll ccxxmake", crt.Originator);
        Assert.Equal("Hitachi CM2112MET, Diamond View 1772ie", crt.Display);
        Assert.Equal("CRT", crt.Technology);
        Assert.False(crt.Refresh);
        Assert.Equal("l", crt.DisplayTypeFlag);
        Assert.Equal("ccss_CRT.ccss", crt.Token);

        CorrectionFile oled = files.Single(f => f.FileName == "WRGB_OLED_LG.ccss");
        Assert.Equal("OLED RGBW (LG OLED)", oled.Descriptor);
        Assert.Equal("LG B7(2017)", oled.Display);
        Assert.Equal("WRGB OLED", oled.Technology);
        Assert.Equal("JETI specbos", oled.Reference);
        Assert.Equal("OLED RGBW (LG OLED)", oled.DisplayName);

        CorrectionFile plasma = files.Single(f => f.FileName == "PlasmaFamily_20Jul12.ccss");
        Assert.True(plasma.Refresh);
        Assert.Equal("c", plasma.DisplayTypeFlag);
        Assert.Equal("CS1000", plasma.Reference);

        Assert.Single(files, f => f.Refresh == true);
    }

    [ReferenceCorrectionsFact]
    public void Technology_keys_resolve_to_their_default_file()
    {
        CorrectionLibrary library = Library;
        string root = ReferenceCorrections.Directory!;

        Assert.Equal(("l", null), library.ResolveDisplayType("lcd"));
        Assert.Equal(("c", null), library.ResolveDisplayType("oled"));
        Assert.Equal(("c", null), library.ResolveDisplayType("REFRESH"));
        Assert.Equal(("l", null), library.ResolveDisplayType("projector"));
        Assert.Equal(("l", null), library.ResolveDisplayType("p"));
        Assert.Equal(("l", null), library.ResolveDisplayType("no_such_technology"));
        Assert.Equal(("l", null), library.ResolveDisplayType(null));

        Assert.Equal(("l", Path.Combine(root, "WLEDFamily_07Feb11.ccss")), library.ResolveDisplayType("lcd_wled_ips"));
        Assert.Equal(("c", Path.Combine(root, "PlasmaFamily_20Jul12.ccss")), library.ResolveDisplayType("plasma"));
        Assert.Equal(("l", Path.Combine(root, "ProjectorFamily_07Feb11.ccss")), library.ResolveDisplayType("projector_ccss"));

        // The file's own refresh field wins over the technology's base type.
        Assert.Equal(("l", Path.Combine(root, "WRGB_OLED_LG.ccss")), library.ResolveDisplayType("oled_generic"));
        Assert.Equal(("l", Path.Combine(root, "QD-OLED_Generic.ccss")), library.ResolveDisplayType("qdoled"));
        Assert.Equal(("l", Path.Combine(root, "CRT.ccss")), library.ResolveDisplayType("crt"));

        foreach (string key in CorrectionLibrary.TechnologyKeys)
        {
            (string flag, string? file) = library.ResolveDisplayType(key);
            Assert.Contains(flag, new[] { "l", "c" });
            if (file is not null)
            {
                Assert.True(File.Exists(file), $"{key} points at a missing file: {file}");
            }
        }
    }

    [ReferenceCorrectionsFact]
    public void File_tokens_and_overrides_resolve_by_base_name_only()
    {
        CorrectionLibrary library = Library;
        string root = ReferenceCorrections.Directory!;
        string plasma = Path.Combine(root, "PlasmaFamily_20Jul12.ccss");
        const string bracketed = "AEQ_Kroma_LM8009_(W-LED_IPS)_-_Colorimetry_Research_CR-250_4nm.ccss";

        Assert.Equal(("c", plasma), library.ResolveDisplayType("ccss_PlasmaFamily_20Jul12.ccss"));
        Assert.Equal(("l", Path.Combine(root, bracketed)), library.ResolveDisplayType("ccss_" + bracketed));
        Assert.Equal(("l", null), library.ResolveDisplayType("ccss_missing.ccss"));
        Assert.Equal(("c", plasma), library.ResolveDisplayType(@"custom_..\..\somewhere\PlasmaFamily_20Jul12.ccss"));

        Assert.Equal(plasma, library.ResolveOverride("ccss_PlasmaFamily_20Jul12.ccss"));
        Assert.Equal(plasma, library.ResolveOverride("  PlasmaFamily_20Jul12.ccss "));
        Assert.Equal(plasma, library.ResolveOverride("custom_../../etc/PlasmaFamily_20Jul12.ccss"));
        Assert.Null(library.ResolveOverride("ccss_missing.ccss"));
        Assert.Null(library.ResolveOverride("PlasmaFamily_20Jul12.txt"));
        Assert.Null(library.ResolveOverride("   "));
        Assert.Null(library.ResolveOverride(null));
    }

    [ReferenceCorrectionsFact]
    public void Selection_follows_the_instrument()
    {
        CorrectionLibrary library = Library;
        string root = ReferenceCorrections.Directory!;
        string plasma = Path.Combine(root, "PlasmaFamily_20Jul12.ccss");
        string wled = Path.Combine(root, "WLEDFamily_07Feb11.ccss");

        // Colorimeter: technology default, standard observer, refresh override kept.
        Assert.Equal(
            new CorrectionSelection("l", wled, null, 60),
            library.Select("lcd_wled", null, MeterKind.Colorimeter, "0765:5020", "1964_10", 60));

        // A picked correction replaces the default and sets the display type from its own header.
        Assert.Equal(
            new CorrectionSelection("c", plasma, null, null),
            library.Select("lcd_wled", "ccss_PlasmaFamily_20Jul12.ccss", MeterKind.Colorimeter));

        // A pick that does not exist leaves the default in place; "none" removes it.
        Assert.Equal(new CorrectionSelection("l", wled, null, null), library.Select("lcd_wled", "ccss_missing.ccss"));
        Assert.Equal(new CorrectionSelection("l", null, null, null), library.Select("lcd_wled", "NONE"));
        Assert.Equal(new CorrectionSelection("c", null, null, null), library.Select("oled", "none"));
        Assert.Equal(new CorrectionSelection("l", null, null, null), library.Select(null));

        // Spectrometer: no correction and no display type, but the observer is honoured.
        Assert.Equal(
            new CorrectionSelection(null, null, "1964_10", null),
            library.Select("lcd_wled", "ccss_PlasmaFamily_20Jul12.ccss", MeterKind.Spectrometer, "0971:2000", "1964_10"));
        Assert.Null(library.Select("lcd", null, MeterKind.Spectrometer, null, "1931_2").Observer);
        Assert.Null(library.Select("lcd", null, MeterKind.Spectrometer, null, "made_up").Observer);

        // SpyderX: its own display calibration, no spectral samples, no refresh override.
        Assert.Equal(
            new CorrectionSelection("e", null, null, null),
            library.Select("lcd_wled_ips", null, MeterKind.Colorimeter, "085c:0a00", "2015_2", 120));
        Assert.Equal("b", library.Select("lcd_rgbled", null, MeterKind.Colorimeter, "085C:0A00").DisplayType);
        Assert.Equal("i", library.Select("lcd_gbled_tft", null, MeterKind.Colorimeter, "085c:0a00").DisplayType);
        Assert.Equal("l", library.Select("plasma", null, MeterKind.Colorimeter, "085c:0a00").DisplayType);

        MeterSettings settings = library.Select("plasma", null, MeterKind.Colorimeter, null, null, 59.94).ToMeterSettings(IntegrationMode.Aa);
        Assert.Equal("c", settings.DisplayType);
        Assert.Equal(plasma, settings.CorrectionFile);
        Assert.Equal(59.94, settings.RefreshRate);
        Assert.Equal(IntegrationMode.Aa, settings.Integration);
        Assert.Equal(
            ["-e", "-y", "c", "-X", plasma, "-c", "1", "-x", "-Y", "aa", "-Y", "R:59.94"],
            SpotreadCommandLine.BuildArguments(new SpotreadOptions(), settings, 1, false));
    }
}

public class CorrectionLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tpgc-ccss-" + Guid.NewGuid().ToString("N"));
    private readonly string _bundled;
    private readonly string _user;

    public CorrectionLibraryTests()
    {
        _bundled = Path.Combine(_root, "bundled");
        _user = Path.Combine(_root, "user");
        Directory.CreateDirectory(_bundled);
        Directory.CreateDirectory(_user);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Ccss(string extraHeader) =>
        "CCSS   \n\nDESCRIPTOR \"Sample\"\nORIGINATOR \"Test\"\nCREATED \"today\"\n" + extraHeader +
        "KEYWORD \"SPECTRAL_BANDS\"\nSPECTRAL_BANDS \"3\"\n\nNUMBER_OF_FIELDS 4\nBEGIN_DATA_FORMAT\nSAMPLE_ID SPEC_380 SPEC_555 SPEC_730\nEND_DATA_FORMAT\n\n" +
        "NUMBER_OF_SETS 1\nBEGIN_DATA\n1 0.1 0.2 0.3\nEND_DATA\n";

    [Fact]
    public void User_files_are_listed_after_bundled_ones_with_their_own_token()
    {
        File.WriteAllText(Path.Combine(_bundled, "b.ccss"), Ccss("KEYWORD \"TECHNOLOGY\"\nTECHNOLOGY \"LCD\"\n"));
        File.WriteAllText(Path.Combine(_bundled, "A.ccss"), Ccss("KEYWORD \"TECHNOLOGY\"\nTECHNOLOGY \"Plasma\"\n"));
        File.WriteAllText(Path.Combine(_bundled, "notes.txt"), "not a correction");
        File.WriteAllText(
            Path.Combine(_user, "My Panel (v2).ccmx"),
            "CCMX   \n\nDESCRIPTOR \"My matrix\"\nKEYWORD \"INSTRUMENT\"\nINSTRUMENT \"X-Rite i1 DisplayPro\"\nKEYWORD \"DISPLAY\"\nDISPLAY \"My Panel\"\n" +
            "KEYWORD \"TECHNOLOGY\"\nTECHNOLOGY \"OLED\"\nKEYWORD \"REFERENCE\"\nREFERENCE \"i1 Pro 2\"\nNUMBER_OF_FIELDS 3\nBEGIN_DATA_FORMAT\nXYZ_X XYZ_Y XYZ_Z\nEND_DATA_FORMAT\n");
        Directory.CreateDirectory(Path.Combine(_bundled, "custom"));
        File.WriteAllText(Path.Combine(_bundled, "custom", "legacy.ccss"), Ccss(string.Empty));

        var library = new CorrectionLibrary(_bundled, _user);
        IReadOnlyList<CorrectionFile> files = library.List();

        Assert.Equal(["A.ccss", "b.ccss", "My Panel (v2).ccmx", "legacy.ccss"], files.Select(f => f.FileName));
        Assert.Equal("c", files[0].DisplayTypeFlag);
        Assert.Null(files[0].Refresh);
        Assert.Equal("l", files[1].DisplayTypeFlag);

        CorrectionFile matrix = files[2];
        Assert.Equal(CorrectionFormat.Ccmx, matrix.Format);
        Assert.Equal(CorrectionSource.User, matrix.Source);
        Assert.Equal("custom_My Panel (v2).ccmx", matrix.Token);
        Assert.Equal("X-Rite i1 DisplayPro", matrix.Instrument);
        Assert.Equal("i1 Pro 2", matrix.Reference);
        Assert.Equal("OLED", matrix.Technology);
        Assert.Equal("l", matrix.DisplayTypeFlag);

        Assert.Equal(matrix.Path, library.ResolveOverride(matrix.Token));
        Assert.Equal(("l", matrix.Path), library.ResolveDisplayType(matrix.Token));
        Assert.Equal(Path.Combine(_bundled, "custom", "legacy.ccss"), library.ResolveOverride("custom_legacy.ccss"));
    }

    [Fact]
    public void Matrix_keeps_the_technology_display_type_and_survives_on_a_SpyderX()
    {
        string matrix = Path.Combine(_user, "spyder.ccmx");
        File.WriteAllText(matrix, "CCMX\nDESCRIPTOR \"m\"\nTECHNOLOGY \"Plasma\"\n");
        File.WriteAllText(Path.Combine(_user, "samples.ccss"), Ccss("KEYWORD \"DISPLAY_TYPE_REFRESH\"\nDISPLAY_TYPE_REFRESH \"YES\"\n"));
        var library = new CorrectionLibrary(_bundled, _user);

        Assert.Equal(new CorrectionSelection("c", matrix, null, 60), library.Select("oled", "custom_spyder.ccmx", MeterKind.Colorimeter, null, null, 60));
        Assert.Equal(new CorrectionSelection("e", matrix, null, null), library.Select("lcd_wled", "custom_spyder.ccmx", MeterKind.Colorimeter, "085c:0a00", null, 60));
        Assert.Equal(new CorrectionSelection("l", null, null, null), library.Select("lcd", "custom_samples.ccss", MeterKind.Colorimeter, "085c:0a00"));
        Assert.Equal(new CorrectionSelection("c", Path.Combine(_user, "samples.ccss"), null, null), library.Select("lcd", "custom_samples.ccss", null));
    }

    [Fact]
    public void Missing_default_file_is_still_named_but_not_passed_to_spotread()
    {
        var library = new CorrectionLibrary(_bundled, _user);

        (string flag, string? file) = library.ResolveDisplayType("plasma");

        Assert.Equal("c", flag);
        Assert.Equal(Path.Combine(_bundled, "PlasmaFamily_20Jul12.ccss"), file);
        Assert.Equal(
            ["-e", "-y", "c", "-c", "1", "-x"],
            SpotreadCommandLine.BuildArguments(new SpotreadOptions(), library.Select("plasma").ToMeterSettings(), 1, false));
        Assert.Empty(library.List());
    }

    [Theory]
    [InlineData("DISPLAY_TYPE_REFRESH \"YES\"\nTECHNOLOGY \"LCD\"\n", "c")]
    [InlineData("DISPLAY_TYPE_REFRESH \"NO\"\nTECHNOLOGY \"Plasma\"\n", "l")]
    [InlineData("KEYWORD \"DISPLAY_TYPE_REFRESH\"\nTECHNOLOGY \"WRGB OLED\"\n", "c")]
    [InlineData("DISPLAY \"Sony BVM crt monitor\"\n", "c")]
    [InlineData("DISPLAY \"Generic\"\nTECHNOLOGY \"Projector\"\n", "l")]
    [InlineData("", "l")]
    public void Display_type_comes_from_the_refresh_field_then_the_technology(string header, string expected)
    {
        Assert.Equal(expected, CorrectionLibrary.DisplayTypeFlagForHeader(header));
    }

    [Fact]
    public void Display_type_for_a_file_handles_missing_and_matrix_files()
    {
        Assert.Equal("l", CorrectionLibrary.DisplayTypeFlagForFile(null));
        Assert.Equal("l", CorrectionLibrary.DisplayTypeFlagForFile(Path.Combine(_root, "nothing.ccss")));
        string matrix = Path.Combine(_user, "m.ccmx");
        File.WriteAllText(matrix, "CCMX\nDISPLAY_TYPE_REFRESH \"YES\"\n");
        Assert.Equal("l", CorrectionLibrary.DisplayTypeFlagForFile(matrix));
    }

    [Fact]
    public void Undeclared_keywords_are_added_to_a_user_file_when_it_is_used()
    {
        string path = Path.Combine(_user, "import.ccss");
        string raw =
            "CCSS\n\nDESCRIPTOR \"Imported\"\nDISPLAY \"Panel\"\nTECHNOLOGY \"OLED\"\nREFERENCE \"Spectro\"\n" +
            "NUMBER_OF_FIELDS 3\nBEGIN_DATA_FORMAT\nSAMPLE_ID SPEC_380 SPEC_730\nEND_DATA_FORMAT\nNUMBER_OF_SETS 1\nBEGIN_DATA\n1 0.1 0.2\nEND_DATA\n";
        File.WriteAllText(path, raw);
        var library = new CorrectionLibrary(_bundled, _user);

        Assert.Equal(path, library.ResolveOverride("custom_import.ccss"));

        string repaired = File.ReadAllText(path);
        Assert.Equal(
            "CCSS\n\nDESCRIPTOR \"Imported\"\nKEYWORD \"DISPLAY\"\nDISPLAY \"Panel\"\nKEYWORD \"TECHNOLOGY\"\nTECHNOLOGY \"OLED\"\nKEYWORD \"REFERENCE\"\nREFERENCE \"Spectro\"\n" +
            "KEYWORD \"SAMPLE_ID\"\nKEYWORD \"SPEC_380\"\nKEYWORD \"SPEC_730\"\nNUMBER_OF_FIELDS 3\nBEGIN_DATA_FORMAT\nSAMPLE_ID SPEC_380 SPEC_730\nEND_DATA_FORMAT\nNUMBER_OF_SETS 1\nBEGIN_DATA\n1 0.1 0.2\nEND_DATA\n",
            repaired);
        Assert.Equal(repaired, CorrectionLibrary.NormalizeKeywords(repaired));
        Assert.Equal("no data format", CorrectionLibrary.NormalizeKeywords("no data format"));
    }

    [Fact]
    public void Lookup_tables_cover_the_display_technologies()
    {
        Assert.Contains("lcd_pfsphosphor_ips", CorrectionLibrary.TechnologyKeys);
        Assert.Equal("w", CorrectionLibrary.CcxxmakeTechnology("oled_generic"));
        Assert.Equal("e", CorrectionLibrary.CcxxmakeTechnology("LCD_WLED"));
        Assert.Null(CorrectionLibrary.CcxxmakeTechnology("nothing"));
        Assert.All(CorrectionLibrary.TechnologyKeys, key => Assert.NotNull(CorrectionLibrary.CcxxmakeTechnology(key)));

        Assert.Equal("c", CorrectionLibrary.CcmxBaseDisplayType("plasma"));
        Assert.Equal("p", CorrectionLibrary.CcmxBaseDisplayType("projector_rgb"));
        Assert.Equal("l", CorrectionLibrary.CcmxBaseDisplayType("oled"));

        Assert.Equal("e", CorrectionLibrary.SpyderXDisplayType("lcd_wled"));
        Assert.Equal("l", CorrectionLibrary.SpyderXDisplayType("lcd_wledish"));
        Assert.Equal("l", CorrectionLibrary.SpyderXDisplayType(null));
    }
}
