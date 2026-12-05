using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Tpgc.Calibration.Lut;

namespace Tpgc.Calibration.Tests.Lut;

// Each fixture holds synthetic display readings, the request the WebUI sends for them, and the
// .cube that the PGenerator+ solver (meter_lg_3d_autocal.pl in solve_only mode) wrote for that
// request. The port must give the same cube node for node.
public class LutSolverTests
{
    private static string FixtureDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "Fixtures");

    public static TheoryData<string> Cases => new()
    {
        "matrix_sdr_bt1886",
        "lattice5_sdr_22",
        "hybrid3_sdr_bt1886_wrgb",
        "matrix_hdr10_pq",
        "lattice3_srgb_nogrey",
        "skeleton_sdr_24",
    };

    private static (LutSolveRequest Request, JsonObject Fixture) Load(string name)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureDir(), name + ".json")))!.AsObject();
        var req = fixture["request"]!.AsObject();
        var readings = fixture["readings"]!.AsArray()
            .Select(r => new LutReading((string)r!["name"]!, (double)r["X"]!, (double)r["Y"]!, (double)r["Z"]!)).ToList();
        bool? Flag(string key) => req[key] is { } v ? (int)v != 0 : null;
        var request = new LutSolveRequest
        {
            Readings = readings,
            SignalMode = (string)req["signal_mode"]!,
            TargetGamut = (string?)req["target_gamut"],
            TargetGamma = (string?)req["target_gamma"],
            DisplayType = (string?)req["display_type"] ?? "",
            Method = (string)req["method"]!,
            CubeSize = (int)req["solve_cube_size"]!,
            IncludeGreyscale = Flag("include_greyscale"),
            MidSatMatrixBlend = Flag("lg_autocal_3dlut_mid_sat_blend"),
            MatrixOnly = Flag("solve_matrix_only") ?? false,
        };
        return (request, fixture);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Solve_MatchesPiCubeNodeForNode(string name)
    {
        var (request, fixture) = Load(name);
        var result = LutSolver.Solve(request);
        var expected = CubeFile.Parse(File.ReadAllText(Path.Combine(FixtureDir(), name + ".cube")));
        var actual = CubeFile.Parse(CubeFile.ToCubeText(result.CubeValues, result.CubeSize, "t"));
        Assert.True(expected.Ok);
        Assert.Equal(expected.Size, actual.Size);
        int worst = 0, differing = 0;
        for (int i = 0; i < expected.Values.Length; i++)
        {
            for (int c = 0; c < 3; c++)
            {
                int a = (int)Math.Round(actual.Values[i][c] * 4095), e = (int)Math.Round(expected.Values[i][c] * 4095);
                int d = Math.Abs(a - e);
                if (d > 0) differing++;
                worst = Math.Max(worst, d);
            }
        }
        // Equal up to the last bit of a power function: at most one 12-bit code on rare nodes.
        Assert.True(worst <= 1, $"worst difference {worst} codes");
        Assert.True(differing <= expected.Values.Length * 3 / 1000, $"{differing} values differ");

        var state = fixture["state"]!.AsObject();
        var report = state["solve_report"]!.AsObject();
        Assert.Equal((string)report["mode"]!, result.Report.Mode);
        if (report["nodes_used"] is { } used) Assert.Equal((int)used, result.Report.NodesUsed);
        if (report["residual_skip_reason"] is { } reason) Assert.Equal((string)reason!, result.Report.ResidualSkipReason);
        if (report["residual_signal_rms"] is { } rms) Assert.Equal((double)rms, result.Report.ResidualSignalRms, 9);
        if (report["residual_applied_rms"] is { } applied) Assert.Equal((double)applied, result.Report.ResidualAppliedRms, 9);
        if (report["channels_capped"] is { } capped) Assert.Equal((int)capped, result.Report.ChannelsCapped);
        if (report["forward_nonadd_rms"] is { } fmRms) Assert.Equal((double)fmRms, result.Report.ForwardNonAdditiveRms, 9);
        if (report["forward_ramp_levels"] is { } levels) Assert.Equal((int)levels, result.Report.ForwardRampLevels);
        Assert.Equal((string)state["target_gamut"]!, result.TargetGamut);
        Assert.Equal((string)state["target_gamma"]!, result.SolveGamma);
        Assert.Equal((bool)state["neutral_axis_identity"]!, result.NeutralAxisIdentity);
        Assert.Equal((int)state["lattice_nodes"]!, result.ProfileNodes);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Export_NamesAndTitlesLikeThePi(string name)
    {
        var (request, fixture) = Load(name);
        var result = LutSolver.Solve(request);
        var dir = Path.Combine(Path.GetTempPath(), "tpgc-lut-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new LutLibrary(dir);
            var export = library.Export(result, now: new DateTime(2026, 12, 4, 19, 41, 20));
            var expectedName = (string)fixture["cube_file"]!;
            // Same name after the time stamp.
            Assert.Equal(expectedName[15..], export.CubeName[15..]);
            var expectedTitle = File.ReadLines(Path.Combine(FixtureDir(), name + ".cube")).First();
            Assert.Equal(expectedTitle, File.ReadLines(export.CubePath).First());
            Assert.True(File.Exists(export.MetadataPath));
            Assert.Single(library.List());
            Assert.Equal(2, library.Delete(export.CubeName));
            Assert.Empty(library.List());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Solve_RefusesMissingCornersAndUnusableReadings()
    {
        var partial = new LutSolveRequest { Readings = [new LutReading("100/100/100", 95, 100, 108), new LutReading("100/0/0", 41, 21, 2)] };
        var error = Assert.Throws<LutSolveException>(() => LutSolver.Solve(partial));
        Assert.Contains("missing the 100% green corner", error.Message);

        var bad = new LutSolveRequest { Readings = [new LutReading("50/0/0", double.NaN, 1, 1)] };
        error = Assert.Throws<LutSolveException>(() => LutSolver.Solve(bad));
        Assert.StartsWith("1 lattice readings are not usable (50/0/0)", error.Message);
    }

    [Fact]
    public void Solve_IdealDisplayGivesNearIdentity()
    {
        // A display that is exactly BT.709 with a pure 2.4 power: the cube should barely move anything.
        var m = LutMath.GamutRgbToXyz("bt709");
        var readings = new List<LutReading>();
        foreach (var r in new[] { 0, 50, 100 })
        foreach (var g in new[] { 0, 50, 100 })
        foreach (var b in new[] { 0, 50, 100 })
        {
            var lin = new[] { Math.Pow(r / 100.0, 2.4), Math.Pow(g / 100.0, 2.4), Math.Pow(b / 100.0, 2.4) };
            var xyz = LutMath.Multiply(m, lin);
            readings.Add(new LutReading($"{r}/{g}/{b}", xyz[0] * 100, xyz[1] * 100, xyz[2] * 100));
        }
        var result = LutSolver.Solve(new LutSolveRequest { Readings = readings, Method = "lattice", TargetGamma = "2.4", CubeSize = 17 });
        int size = result.CubeSize;
        for (int r = 0; r < size; r++)
        for (int g = 0; g < size; g++)
        for (int b = 0; b < size; b++)
        {
            int i = ((r * size + g) * size + b) * 3;
            Assert.InRange(result.CubeValues[i] - 4095.0 * r / (size - 1), -3, 3);
            Assert.InRange(result.CubeValues[i + 1] - 4095.0 * g / (size - 1), -3, 3);
            Assert.InRange(result.CubeValues[i + 2] - 4095.0 * b / (size - 1), -3, 3);
        }
    }

    [Fact]
    public void LgPayload_IsRedFastestAndMatchesTheCube()
    {
        var (request, _) = Load("lattice5_sdr_22");
        var result = LutSolver.Solve(request with { CubeSize = 17 });
        var payload = LutSolver.GenerateLgPayload(result, 17);
        Assert.Equal(17 * 17 * 17 * 3, payload.Length);
        // Node (r=16, g=0, b=0): red-fastest index 16; red-slowest cube index 16*17*17.
        Assert.Equal(result.CubeValues[(16 * 17 * 17) * 3], payload[16 * 3]);
        Assert.Equal(result.CubeValues[16 * 3 + 2], payload[(16 * 17 * 17) * 3 + 2]);
    }
}
