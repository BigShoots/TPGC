using System.Buffers.Binary;
using System.Text;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Series;

namespace Tpgc.Calibration.Tests.Lut;

public class CubeFileTests
{
    // An identity cube of size n with red pushed up by `lift` on every node (clamped).
    private static string Cube(int n, double lift = 0, string title = "Test")
    {
        var sb = new StringBuilder($"# comment\nTITLE \"{title}\"\nLUT_3D_SIZE {n}\n");
        for (int b = 0; b < n; b++)
        for (int g = 0; g < n; g++)
        for (int r = 0; r < n; r++)
            sb.Append(FormattableString.Invariant($"{Math.Min(1, r / (n - 1.0) + lift):F6} {g / (n - 1.0):F6} {b / (n - 1.0):F6}\n"));
        return sb.ToString();
    }

    [Fact]
    public void Parse_ReadsHeaderNeutralAxisAndMonotonic()
    {
        var cube = CubeFile.Parse(Cube(3));
        Assert.True(cube.Ok);
        Assert.Equal("Test", cube.Title);
        Assert.Equal(3, cube.Size);
        Assert.Equal(27, cube.Nodes);
        Assert.Equal(3, cube.Neutral.Count);
        Assert.Equal([0.5, 0.5, 0.5], cube.Neutral[1]);
        Assert.True(cube.Monotonic);
        Assert.Equal(0, cube.ValueMin);
        Assert.Equal(1, cube.ValueMax);
        Assert.Equal([1.0, 0, 0], cube.At(2, 0, 0));
    }

    [Fact]
    public void Parse_ReportsProblems()
    {
        Assert.Contains("Missing or invalid LUT_3D_SIZE", CubeFile.Parse("0 0 0\n").Errors);
        var shortCube = CubeFile.Parse("LUT_3D_SIZE 2\n0 0 0\n");
        Assert.False(shortCube.Ok);
        Assert.Contains("Node count 1 != 2^3 (8)", shortCube.Errors);
        Assert.Contains("1D LUTs are not supported", CubeFile.Parse("LUT_1D_SIZE 4\n").Errors);
        var outside = CubeFile.Parse(Cube(2).Replace("1.000000 1.000000 1.000000", "1.500000 1.000000 1.000000"));
        Assert.Contains(outside.Errors, e => e.StartsWith("Values outside DOMAIN range"));
        var nonMonotonic = CubeFile.Parse(Cube(3).Replace("0.500000 0.500000 0.500000", "0.000000 0.500000 0.500000").Replace("1.000000 1.000000 1.000000", "0.000000 1.000000 1.000000"));
        Assert.True(nonMonotonic.Ok);
        Assert.True(nonMonotonic.Monotonic); // red stays flat at 0: within tolerance
        var falling = CubeFile.Parse(Cube(3).Replace("1.000000 1.000000 1.000000", "0.400000 1.000000 1.000000"));
        Assert.False(falling.Monotonic);
    }

    [Fact]
    public void ToCubeText_WritesRedFastestFromRedSlowestValues()
    {
        int n = 2;
        var values = new ushort[n * n * n * 3];
        // Red-slowest node (r=1, g=0, b=0) is index 4; give it pure red output.
        values[4 * 3] = 4095;
        var text = CubeFile.ToCubeText(values, n, "T");
        var lines = text.Split('\n');
        Assert.Equal("TITLE \"T\"", lines[0]);
        Assert.Equal("LUT_3D_SIZE 2", lines[1]);
        Assert.Equal("DOMAIN_MIN 0.0 0.0 0.0", lines[2]);
        Assert.Equal("DOMAIN_MAX 1.0 1.0 1.0", lines[3]);
        Assert.Equal("0.000000000 0.000000000 0.000000000", lines[4]);
        Assert.Equal("1.000000000 0.000000000 0.000000000", lines[5]);
    }

    [Fact]
    public void To3dl_WritesShaperAndBlueFastest12BitNodes()
    {
        var text = CubeFile.To3dl(CubeFile.Parse(Cube(3)));
        var lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal("0 511 1023", lines[0]);
        Assert.Equal(28, lines.Length);
        Assert.Equal("0 0 0", lines[1]);
        Assert.Equal("0 0 2048", lines[2]); // blue fastest: (r0,g0,b1)
        Assert.Equal("2048 0 0", lines[1 + 9]); // red slowest: (r1,g0,b0)
        Assert.Equal("4095 4095 4095", lines[27]);
    }

    [Fact]
    public void ToMadVr3dlut_WritesHeaderParametersLatticeAndTrailer()
    {
        var bytes = CubeFile.ToMadVr3dlut(CubeFile.Parse(Cube(2)), "bt2020", hdr: true, resolution: 4);
        int lutBytes = 4 * 4 * 4 * 6;
        Assert.Equal(16384 + lutBytes + 1552, bytes.Length);
        Assert.Equal("3DLT", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(16384, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(80)));
        Assert.Equal(lutBytes, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(88)));
        var parameters = Encoding.Latin1.GetString(bytes, 512, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(76)));
        Assert.Equal("Input_Transfer_Function PQ\r\nOutput_Transfer_Function PQ\r\nInput_Primaries 0.70800 0.29200 0.17000 0.79700 0.13100 0.04600 0.31273 0.32902\r\nInput_Range 16 235\r\nOutput_Range 16 235\0", parameters);
        // Node code 0 is below video black: clamps to black, written as 16 << 8.
        Assert.Equal(4096, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(16384)));
        Assert.Equal("cal1", Encoding.ASCII.GetString(bytes, 16384 + lutBytes, 4));
        Assert.Equal(255 * 257, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(16384 + lutBytes + 16 + 255 * 2)));
    }

    [Fact]
    public void Validate3dlut_AcceptsOwnOutputAndRejectsJunk()
    {
        var full = CubeFile.ToMadVr3dlut(CubeFile.Parse(Cube(2)));
        Assert.Null(CubeFile.Validate3dlut(full));
        Assert.Equal("Not a madVR .3dlut (3DLT v1) file", CubeFile.Validate3dlut(new byte[200]));
        Assert.Equal("The .3dlut is truncated or has an inconsistent header", CubeFile.Validate3dlut(full.AsSpan(0, 20000)));
    }

    [Fact]
    public void ToLgPayload_ResamplesRedFastest()
    {
        var payload = CubeFile.ToLgPayload(CubeFile.Parse(Cube(3, lift: 0.1)), 17);
        Assert.Equal(17 * 17 * 17 * 3, payload.Length);
        Assert.Equal((ushort)(int)(0.1 * 4095 + 0.5), payload[0]);
        Assert.Equal(4095, payload[16 * 3]); // r = 16 (red fastest)
        Assert.Equal(4095, payload[(16 * 17 * 17) * 3 + 2]); // b = 16
    }

    [Fact]
    public void Library_ImportsListsAndDeletes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tpgc-lutlib-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new LutLibrary(dir);
            var name = library.ImportCube("My LUT (v2).cube", Cube(2));
            Assert.Matches(@"^imported_My_LUT_v2__\d+\.cube$", name);
            Assert.Throws<InvalidDataException>(() => library.ImportCube("x.cube", "LUT_3D_SIZE 2\n0 0 0\n"));
            Assert.Throws<InvalidDataException>(() => library.ImportMadVr("x.3dlut", new byte[300]));
            var madvr = library.ImportMadVr("film.3dlut", CubeFile.ToMadVr3dlut(CubeFile.Parse(Cube(2))));
            var list = library.List();
            Assert.Equal(2, list.Count);
            Assert.Contains(list, e => e.IsMadVr && e.Name == madvr);
            Assert.Single(library.List(includeMadVr: false));
            Assert.Null(library.PathOf("../evil.cube"));
            Assert.Equal(1, library.Delete(madvr));
            Assert.Equal(1, library.Delete(name));
            Assert.Empty(library.List());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("20261204_sdr_hybrid_active_bt709_bt1886.cube", "bt709", false)]
    [InlineData("20261204_hdr10_matrix_active_bt2020_st2084.cube", "bt2020", true)]
    [InlineData("20261204_lg_hdr10_matrix_active_p3d65_st2084.cube", "p3d65", true)]
    [InlineData("icc_mydv_profile_sdr_17000.cube", "bt709", false)]
    [InlineData("icc_x_hdr10_17000.cube", "bt2020", true)]
    public void MadVrParams_FollowTheName(string name, string gamut, bool hdr)
    {
        Assert.Equal((gamut, hdr), LutLibrary.MadVrParamsFromName(name));
    }

    [Fact]
    public void ProfilingSeries_CountsMatchTheWebUi()
    {
        Assert.Equal(5, ProfilingSeries.Matrix.PatchCount);
        Assert.Equal(45, ProfilingSeries.Skeleton.PatchCount);
        Assert.Equal(63, ProfilingSeries.Hybrid3.PatchCount);
        Assert.Equal(161, ProfilingSeries.Hybrid5.PatchCount);
        Assert.Equal(765, ProfilingSeries.Hybrid9.PatchCount);
        var signal = new SeriesOptions();
        foreach (var s in new[] { ProfilingSeries.Matrix, ProfilingSeries.Skeleton, ProfilingSeries.Hybrid3, ProfilingSeries.Hybrid5, ProfilingSeries.BuiltInCubes[1] })
        {
            var series = s.Build(signal);
            Assert.Equal(s.PatchCount, series.Steps.Count);
            Assert.Equal(series.Steps.Count, series.Steps.Select(x => x.Name).Distinct().Count());
            Assert.All(series.Steps, x => Assert.True(LutSolveRequest.TryParseTriplet(x.Name, out _, out _, out _)));
        }
        var hybrid = ProfilingSeries.Hybrid3.Build(signal);
        Assert.Equal("0/0/0", hybrid.Steps[0].Name);
        Assert.Equal("5/5/5", hybrid.Steps[1].Name);
        Assert.Equal(255, hybrid.Steps.First(x => x.Name == "100/0/0").Patch.R);
        var custom = new CustomLatticeSeries { Id = 1001, Name = "Mine", Size = 4, GreyPoints = 5 };
        Assert.Equal(64 + 5, ProfilingSeries.LatticeCount(custom));
        // The grey ramp is not measured for a profile: the solve reads only R/G/B nodes.
        var built = ProfilingSeries.FromCustom(custom).Build(signal);
        Assert.Equal(64, built.Steps.Count);
        Assert.Equal(64, ProfilingSeries.FromCustom(custom).PatchCount);
        Assert.All(built.Steps, x => Assert.True(LutSolveRequest.TryParseTriplet(x.Name, out _, out _, out _)));
        Assert.Equal("Lattice 9³", CustomSeriesStore.CleanName(" [\"] ", 9));
    }
}
