using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Tpgc.Meters.Corrections;

namespace Tpgc.Meters.Tests.Corrections;

public class SpectralCorrectionTests
{
    [Fact]
    public void Built_ccss_reads_back_at_one_nanometre_with_norm_and_labels()
    {
        string text = CorrectionTestData.Ccss();
        SpectralCorrection ccss = SpectralCorrection.Parse(text);

        Assert.Equal(401, ccss.Bands);
        Assert.Equal(380, ccss.StartNm);
        Assert.Equal(780, ccss.EndNm);
        Assert.Equal(401, ccss.Wavelengths.Count);
        Assert.Equal(["Red", "Green", "Blue", "White"], ccss.Samples.Select(s => s.Label));
        Assert.Equal(630, ccss.Samples[0].PeakNm);
        Assert.Equal(530, ccss.Samples[1].PeakNm);
        Assert.Equal(455, ccss.Samples[2].PeakNm);
        Assert.Equal(4.0, ccss.Samples[2].PeakValue, 3);
        Assert.Equal(ccss.Samples.Max(s => s.PeakValue), ccss.Norm, 5);
        Assert.Equal("Test panel", ccss.Display);
        Assert.Equal("WRGB OLED", ccss.Technology);
        Assert.Equal("NO", ccss.DisplayTypeRefresh);
        Assert.False(ccss.IsRgbWithoutWhiteEmitter);
        // Every format field is declared so ArgyllCMS accepts the file.
        Assert.Contains("KEYWORD \"SPEC_380\"", text);
        Assert.Contains("KEYWORD \"SPECTRAL_BANDS\"", text);
    }

    [Fact]
    public void Wavelengths_come_from_the_header_when_the_format_has_no_spectral_fields()
    {
        const string text = "CCSS\n\nDISPLAY \"Panel\"\nTECHNOLOGY \"RGB QD-OLED\"\nSPECTRAL_BANDS \"3\"\nSPECTRAL_START_NM \"400\"\nSPECTRAL_END_NM \"600\"\n" +
                            "NUMBER_OF_FIELDS 4\nBEGIN_DATA_FORMAT\nSAMPLE_ID A B C\nEND_DATA_FORMAT\nNUMBER_OF_SETS 1\nBEGIN_DATA\n1 0.1 0.9 0.3\nEND_DATA\n";
        SpectralCorrection ccss = SpectralCorrection.Parse(text);

        Assert.Equal([400.0, 500.0, 600.0], ccss.Wavelengths);
        Assert.Equal(500, ccss.Samples[0].PeakNm);
        Assert.True(ccss.IsRgbWithoutWhiteEmitter);
    }

    [Fact]
    public void Text_without_data_is_rejected()
    {
        Assert.Throws<FormatException>(() => SpectralCorrection.Parse("CCSS\n\nDISPLAY \"x\"\n"));
    }

    [ReferenceCorrectionsFact]
    public void Every_bundled_ccss_parses()
    {
        foreach (string path in Directory.EnumerateFiles(ReferenceCorrections.Directory!, "*.ccss"))
        {
            SpectralCorrection ccss = SpectralCorrection.Load(path);
            Assert.True(ccss.Samples.Count >= 3, path);
            Assert.True(ccss.Wavelengths.Count >= 10, path);
        }
    }

    [Theory]
    [InlineData("LG C2 (WRGB OLED)", null, "LG C2", "WRGB OLED")]
    [InlineData("QD-OLED Samsung S95B", null, "Samsung S95B", "QD-OLED")]
    [InlineData("", "Sony_A95K_-_JETI_1511.csv", "Sony A95K", "")]
    public void Display_and_technology_are_guessed_from_the_name(string profile, string? file, string display, string technology)
    {
        Assert.Equal((display, technology), SpectralCorrection.GuessDisplayAndTechnology(profile, file));
    }
}

public class SpectralCsvTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Table_csv_with_white_becomes_four_sets()
    {
        string? text = SpectralCsv.ToCcss(CorrectionTestData.TableCsv(), "Panel (White LED)", "panel.csv", Now);

        Assert.NotNull(text);
        SpectralCorrection ccss = SpectralCorrection.Parse(text!);
        Assert.Equal(4, ccss.Samples.Count);
        // 5 nm input resampled to 1 nm: a value between two input points is interpolated.
        double expected = (CorrectionTestData.Peak(630, 630, 12, 2) + CorrectionTestData.Peak(635, 630, 12, 2)) / 2;
        Assert.Equal(expected, SpectralCorrection.Interpolate(ccss.Wavelengths, ccss.Samples[0].Values, 632.5), 4);
    }

    [Fact]
    public void Table_csv_without_white_becomes_three_sets()
    {
        SpectralCorrection ccss = SpectralCorrection.Parse(SpectralCsv.ToCcss(CorrectionTestData.TableCsv(withWhite: false), "Panel", null, Now)!);
        Assert.Equal(3, ccss.Samples.Count);
    }

    [Fact]
    public void Raw_rows_are_spread_from_380_to_780()
    {
        string rows = string.Join('\n', Enumerable.Range(0, 3).Select(r =>
            string.Join(',', Enumerable.Range(0, 81).Select(i => (r + 1 + i * 0.01).ToString(CultureInfo.InvariantCulture)))));
        Assert.True(SpectralCsv.TryRead(rows, out double[] nm, out List<double[]> sets));

        Assert.Equal(81, nm.Length);
        Assert.Equal(380, nm[0]);
        Assert.Equal(780, nm[^1]);
        Assert.Equal(3, sets.Count);
    }

    [Fact]
    public void Headerless_table_starting_near_380_is_read()
    {
        string csv = "x,y,z,q\n" + string.Join('\n', Enumerable.Range(0, 20).Select(i => $"{380 + i * 20},1,2,3"));
        Assert.True(SpectralCsv.TryRead(csv, out double[] nm, out List<double[]> sets));
        Assert.Equal(20, nm.Length);
        Assert.Equal(3, sets.Count);
    }

    [Fact]
    public void Unusable_text_gives_null()
    {
        Assert.Null(SpectralCsv.ToCcss("hello,world\n1,2\n", "x", null, Now));
    }

    [Fact]
    public void Export_writes_raw_rows_for_one_nanometre_files_and_a_table_otherwise()
    {
        SpectralCorrection ccss = SpectralCorrection.Parse(CorrectionTestData.Ccss());
        string raw = SpectralCsv.FromCorrection(ccss);
        string[] lines = raw.TrimEnd('\n').Split('\n');
        Assert.Equal(4, lines.Length);
        Assert.Equal(401, lines[0].Split(',').Length);

        const string coarse = "CCSS\n\nSPECTRAL_BANDS \"3\"\nSPECTRAL_START_NM \"400\"\nSPECTRAL_END_NM \"600\"\n" +
                              "BEGIN_DATA_FORMAT\nSAMPLE_ID SPEC_400 SPEC_500 SPEC_600\nEND_DATA_FORMAT\nBEGIN_DATA\n1 0.1 0.25 0.3\n2 1 2 3\n3 4 5 6\nEND_DATA\n";
        string table = SpectralCsv.FromCorrection(SpectralCorrection.Parse(coarse));
        Assert.StartsWith("wavelength,R,G,B\n400,0.1,1,4\n500,0.25,2,5\n", table);

        // The exported CSV imports again.
        Assert.NotNull(SpectralCsv.ToCcss(raw, "Again", null, Now));
    }
}

public class EdrFileTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Written_edr_reads_back_the_same_spectra()
    {
        SpectralCorrection ccss = SpectralCorrection.Parse(CorrectionTestData.Ccss());
        byte[] edr = EdrFile.Write(ccss, "fallback", Now);

        Assert.True(EdrFile.IsArgyllEdr(edr));
        Assert.Equal(600 + 4 * (128 + 28 + 8 * 401), edr.Length);
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(edr.AsSpan(0x164)));
        Assert.Equal(1.0, BinaryPrimitives.ReadDoubleLittleEndian(edr.AsSpan(0x240)));
        Assert.Equal(24u, BinaryPrimitives.ReadUInt32LittleEndian(edr.AsSpan(0x160)));

        EdrFile.Read(edr, out double[] nm, out List<double[]> sets);
        Assert.Equal(401, nm.Length);
        Assert.Equal(4, sets.Count);
        for (int s = 0; s < 4; s++)
        {
            for (int i = 0; i < 401; i += 25)
            {
                Assert.Equal(ccss.Samples[s].Values[i], sets[s][i], 9);
            }
        }

        SpectralCorrection back = SpectralCorrection.Parse(EdrFile.ToCcss(edr, "Back", "back.edr", Now));
        Assert.Equal(4, back.Samples.Count);
    }

    [Fact]
    public void Correction_curve_multiplies_every_set()
    {
        SpectralCorrection ccss = SpectralCorrection.Parse(CorrectionTestData.Ccss());
        byte[] edr = EdrFile.Write(ccss, "x", Now);
        var withCurve = new byte[edr.Length + 92 + 8 * 401];
        edr.CopyTo(withCurve, 0);
        int offset = edr.Length;
        Encoding.ASCII.GetBytes("CORRECTION DATA").CopyTo(withCurve, offset);
        BinaryPrimitives.WriteUInt32LittleEndian(withCurve.AsSpan(offset + 0x50), 401);
        for (int j = 0; j < 401; j++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(withCurve.AsSpan(offset + 92 + 8 * j), 2.0);
        }

        EdrFile.Read(withCurve, out _, out List<double[]> sets);
        Assert.Equal(ccss.Samples[1].Values[150] * 2, sets[1][150], 9);
    }

    [Fact]
    public void Damaged_edr_is_rejected()
    {
        byte[] edr = EdrFile.Write(SpectralCorrection.Parse(CorrectionTestData.Ccss()), "x", Now);
        BinaryPrimitives.WriteUInt32LittleEndian(edr.AsSpan(0x164), 2);
        Assert.Throws<FormatException>(() => EdrFile.Read(edr, out _, out _));
    }

    [Theory]
    [InlineData("LCD White LED IPS", 9)]
    [InlineData("LCD White LED TFT", 11)]
    [InlineData("RGB LED", 12)]
    [InlineData("WRGB OLED", 24)]
    [InlineData("RGB QD-OLED", 15)]
    [InlineData("Projector RGBW Filter Wheel", 20)]
    [InlineData("LCD GB-R Phosphor IPS", 64)]
    [InlineData("", 1)]
    public void Technology_codes_follow_the_text(string technology, int code)
    {
        Assert.Equal(code, EdrFile.TechnologyCode(technology, null, null));
    }
}

public class MatrixCorrectionTests
{
    private static readonly double[,] Sample = { { 1.02, -0.01, 0.003 }, { 0.004, 0.998, -0.002 }, { 0.0, 0.01, 1.05 } };

    [Fact]
    public void Built_ccmx_is_valid_and_reads_back()
    {
        string text = MatrixCorrection.Build("LG G4 \"test\"", "X-Rite i1 DisplayPro, ColorMunki Display", "oled_generic", "User entered 3x3 XYZ correction matrix", Sample, DateTimeOffset.UnixEpoch);

        Assert.Null(MatrixCorrection.Validate(text));
        MatrixCorrection ccmx = MatrixCorrection.Parse(text);
        Assert.Equal("LG G4 test", ccmx.Descriptor.Replace("  ", " "));
        Assert.Equal("LED WOLED", ccmx.Technology);
        Assert.Equal("X-Rite i1 DisplayPro, ColorMunki Display", ccmx.Instrument);
        Assert.Equal(1.02, ccmx.Matrix[0][0]);
        Assert.Equal(-0.002, ccmx.Matrix[1][2]);
        Assert.Contains("DISPLAY_TYPE_REFRESH \"NO\"", text);
        Assert.Equal(Sample, ccmx.ToArray());
    }

    [Theory]
    [InlineData("CCSS\n", "Not a CCMX file")]
    [InlineData("CCMX\n\nCOLOR_REP \"XYZ\"\n", "Invalid CCMX file: missing instrument")]
    [InlineData("CCMX\nINSTRUMENT \"i\"\nCOLOR_REP \"RGB\"\n", "Invalid CCMX file: COLOR_REP must be XYZ")]
    [InlineData("CCMX\nINSTRUMENT \"i\"\nCOLOR_REP \"XYZ\"\nNUMBER_OF_FIELDS 3\nNUMBER_OF_SETS 2\n", "Invalid CCMX file: expected a 3 by 3 matrix")]
    public void Structural_problems_are_named(string text, string message)
    {
        Assert.Equal(message, MatrixCorrection.Validate(text));
    }

    [Fact]
    public void Non_numeric_and_short_rows_are_rejected()
    {
        string good = MatrixCorrection.Build("x", "i", "lcd", "r", Sample, DateTimeOffset.UnixEpoch);
        Assert.Equal("Invalid CCMX file: non-numeric matrix value", MatrixCorrection.Validate(good.Replace("1.02 ", "abc ")));
        Assert.Equal("Invalid CCMX file: each matrix row must contain three numbers", MatrixCorrection.Validate(good.Replace("1.02 ", "")));
    }

    [Fact]
    public void Crlf_files_validate()
    {
        string good = MatrixCorrection.Build("x", "i", "crt", "r", Sample, DateTimeOffset.UnixEpoch).Replace("\n", "\r\n");
        Assert.Null(MatrixCorrection.Validate(good));
        Assert.Contains("DISPLAY_TYPE_REFRESH \"YES\"", good);
    }

    [Fact]
    public void Matrix_json_is_read_in_both_layouts()
    {
        double[,] wrapped = MatrixCorrection.ParseMatrixJson("{\"matrix\":[[1,2,3],[4,5,6],[7,8,\"9.5\"]]}");
        double[,] bare = MatrixCorrection.ParseMatrixJson("[[1,0,0],[0,1,0],[0,0,1]]");

        Assert.Equal(9.5, wrapped[2, 2]);
        Assert.Equal(MatrixCorrection.Identity(), bare);
        Assert.Throws<FormatException>(() => MatrixCorrection.ParseMatrixJson("[[1,2],[3,4]]"));
        Assert.Throws<FormatException>(() => MatrixCorrection.ParseMatrixJson("[[1,2,3],[4,5,6],[7,8,\"x\"]]"));
        Assert.Throws<FormatException>(() => MatrixCorrection.ParseMatrixJson("not json"));
    }
}

public class DisplayTechnologiesTests
{
    [Fact]
    public void Every_technology_has_a_ccxxmake_letter_and_a_matrix_name()
    {
        Assert.Equal(40, DisplayTechnologies.All.Count);
        foreach (DisplayTechnology technology in DisplayTechnologies.All)
        {
            Assert.False(string.IsNullOrEmpty(CorrectionLibrary.CcxxmakeTechnology(technology.Key)), technology.Key);
            Assert.NotEqual(string.Empty, DisplayTechnologies.MatrixTechnologyName(technology.Key));
        }

        Assert.Equal("WOLED", DisplayTechnologies.Find(DisplayTechnologies.DefaultKey)!.Label);
    }

    [Theory]
    [InlineData("X-Rite i1 DisplayPro, ColorMunki Display", null, "X-Rite i1 DisplayPro, ColorMunki Display")]
    [InlineData("i1 Display Plus", null, "X-Rite i1 DisplayPro, ColorMunki Display")]
    [InlineData("Datacolor Spyder X", null, "Datacolor SpyderX")]
    [InlineData("whatever", "085c:0a00", "Datacolor SpyderX")]
    [InlineData("Spyder5", null, "Datacolor Spyder5")]
    [InlineData("Klein \"K10\"", null, "Klein K10")]
    public void Instrument_names_match_argyll(string model, string? usb, string expected)
    {
        Assert.Equal(expected, DisplayTechnologies.ArgyllInstrumentName(model, usb));
    }
}
