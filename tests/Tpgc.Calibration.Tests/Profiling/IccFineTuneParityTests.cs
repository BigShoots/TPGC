using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

/// <summary>
/// Reference numbers from the PGenerator+ icc_finetune.py worker, run on the same synthetic
/// profiles and readings these tests build. The tuned profiles were also byte-identical.
/// </summary>
public sealed class IccFineTuneParityTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-finetune-parity-" + Guid.NewGuid().ToString("N")[..8]);

    public IccFineTuneParityTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static readonly FineTunePanel Hdr = new() { Pq = true, WhiteNits = 600, BlackNits = 0.02 };

    private FineTuneResult Run(string name, byte[] profile, List<FineTuneReading> readings, List<FineTuneColorReading> colors)
    {
        var parent = Path.Combine(_folder, name + ".icc");
        File.WriteAllBytes(parent, profile);
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings, ColorReadings = colors }, _folder);
        Assert.Equal("ok", result.Status);
        return result;
    }

    private static void Level(FineTuneResult result, double pct, double target, double measured, double de, double[] gains, double before, double predicted, bool rolloff)
    {
        var level = result.Levels.Single(l => l.Pct == pct);
        Assert.Equal(target, level.TargetNits, 0.0015);
        Assert.Equal(measured, level.MeasuredNits, 0.0015);
        Assert.Equal(de, level.DeItp, 0.0015);
        for (int i = 0; i < 3; i++) Assert.Equal(gains[i], level.Gains[i], 0.00015);
        Assert.Equal(before, level.BeforeErrPct, 0.015);
        Assert.Equal(predicted, level.PredictedErrPct, 0.015);
        Assert.Equal(rolloff, level.Rolloff);
    }

    private static void Summary(FineTuneResult result, double worst, double score, double maxPct, double meanPct)
    {
        Assert.Equal(worst, result.WorstDe, 0.0015);
        Assert.Equal(score, result.SelectionScore, 0.0015);
        Assert.Equal(maxPct, result.MaxCorrectionPct!.Value, 0.015);
        Assert.Equal(meanPct, result.MeanCorrectionPct!.Value, 0.015);
        Assert.Equal(20, result.ReadsUsed);
    }

    [Fact]
    public void Sdr_clut_matches_the_python_worker()
    {
        var panel = new FineTunePanel();
        var drift = new FineTunePanel { ChannelGains = [1.0, 0.94, 0.97] };
        var profile = FineTuneFixture.SdrClutProfile(panel);
        var result = Run("sdrclut", profile, FineTuneFixture.ReadClut(profile, drift, c => FineTuneFixture.SdrTarget(panel, c)), FineTuneFixture.Colors(panel, 120));
        Summary(result, 14.883, 9.271, 50.0, 8.67);
        Assert.Equal(new FineTuneBeforeDe { InrangeMean = 7.677, InrangeMax = 14.883 }, result.BeforeDe);
        Assert.Equal(new FineTuneColorDe { Mean = 0.433, Max = 0.682, Patches = 8 }, result.ColorDe);
        Level(result, 25.0, 5.744, 4.45, 14.883, [1.3484, 1.3069, 1.0356], -22.53, -13.61, false);
        Level(result, 50.0, 26.212, 23.381, 8.788, [1.2039, 1.108, 1.0326], -10.8, -5.68, false);
        Level(result, 100.0, 119.4, 101.439, 13.224, [1.2339, 1.1753, 1.0506], -15.04, -8.53, false);
        var colour = result.ColorLevels[0];
        Assert.Equal(("Colour 1", 11.078, 11.219, 0.302), (colour.Name, colour.TargetNits, colour.MeasuredNits, colour.De2000));
        Assert.Equal(0.9841, colour.Gains[0], 0.00015);
    }

    [Fact]
    public void Hdr_clut_matches_the_python_worker()
    {
        var drift = new FineTunePanel { Pq = true, WhiteNits = 600, BlackNits = 0.02, ChannelGains = [0.95, 1.0, 0.92] };
        var profile = FineTuneFixture.HdrClutProfile(Hdr);
        var result = Run("hdrclut", profile, FineTuneFixture.ReadClut(profile, drift, c => FineTuneFixture.HdrTarget(Hdr, c)), FineTuneFixture.Colors(Hdr, 1000, 0.8));
        Summary(result, 35.292, 23.873, 50.0, 14.37);
        Assert.Equal(new FineTuneBeforeDe { InrangeMean = 20.498, InrangeMax = 35.292, RolloffMean = 7.727, RolloffMax = 8.059 }, result.BeforeDe);
        Assert.Equal(new FineTuneColorDe { Mean = 0.732, Max = 1.165, Patches = 8 }, result.ColorDe);
        Level(result, 25.0, 5.172, 2.92, 31.098, [2.0, 1.7499, 1.2119], -43.55, -25.09, false);
        Level(result, 50.0, 92.698, 77.576, 24.829, [1.907, 1.0838, 1.1027], -16.31, -1.06, false);
        Level(result, 100.0, 597.0, 515.37, 8.059, [1.0, 0.842, 0.8387], -13.67, -18.27, true);
    }

    [Fact]
    public void Mhc2_hdr_matches_the_python_worker()
    {
        var drift = new FineTunePanel { Pq = true, WhiteNits = 600, BlackNits = 0.02, ChannelGains = [1.0, 0.95, 0.9] };
        var profile = FineTuneFixture.Profile(Hdr, "Sim MHC2", new Dictionary<string, byte[]?>
        {
            ["MHC2"] = IccFile.Mhc2Tag(0.02, 600, FineTuneFixture.IdentityMatrix, FineTuneFixture.IdentityCurves(256)),
            ["vcgt"] = IccFile.VcgtTag(FineTuneFixture.IdentityCurves(256)),
        });
        var result = Run("mhc2hdr", profile, FineTuneFixture.ReadMhc2Hdr(profile, drift), FineTuneFixture.Colors(Hdr, 1000, 0.8));
        Summary(result, 5.439, 4.402, 5.55, 2.99);
        Assert.Equal(new FineTuneBeforeDe { InrangeMean = 4.073, InrangeMax = 5.439, RolloffMean = 4.263, RolloffMax = 4.263 }, result.BeforeDe);
        Level(result, 25.0, 5.172, 4.969, 3.457, [0.9963, 1.0485, 1.1064], -3.92, -1.5, false);
        Level(result, 50.0, 92.698, 88.733, 5.051, [0.9998, 1.0524, 1.1109], -4.28, -1.68, false);
        // The exact maximum-code sample is corrected raise-only.
        Level(result, 100.0, 597.0, 574.214, 4.263, [1.0, 1.0526, 1.1111], -3.82, -1.19, true);
        Assert.Equal(0.33, result.ColorLevels[0].PredictedDe2000!.Value, 0.0015);
        double[][] matrix =
        [
            [0.9879905, 0.0069797, 0.0040722],
            [-0.0043477, 0.9993684, 0.0043743],
            [-0.0010335, -0.0088746, 1.0090508],
        ];
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) Assert.Equal(matrix[row][column], result.Mhc2MatrixCorrection![row][column], 2e-7);
    }

    [Fact]
    public void Mhc2_sdr_matches_the_python_worker()
    {
        var panel = new FineTunePanel { WhiteNits = 160 };
        var drift = new FineTunePanel { WhiteNits = 160, ChannelGains = [0.96, 1.0, 1.0] };
        var profile = FineTuneFixture.Profile(panel, "Sim MHC2 (SDR MHC2, Gamma 2.2)", new Dictionary<string, byte[]?>
        {
            ["MHC2"] = IccFile.Mhc2Tag(0.05, 160, FineTuneFixture.IdentityMatrix, FineTuneFixture.IdentityCurves(256)),
            ["vcgt"] = IccFile.VcgtTag(FineTuneFixture.IdentityCurves(256)),
        });
        var readings = FineTuneFixture.LadderCodes().Select(code =>
        {
            double c = code / 1023.0;
            var xyz = drift.Measure(c, c, c);
            return new FineTuneReading { RCode = code, GCode = code, BCode = code, X = xyz[0], Y = xyz[1], Z = xyz[2] };
        }).ToList();
        var result = Run("mhc2sdr", profile, readings, []);
        Summary(result, 1.986, 1.73, 2.08, 1.89);
        Level(result, 25.0, 7.643, 7.578, 1.455, [1.0414, 1.0, 1.0], -0.84, -0.16, false);
        Level(result, 50.0, 34.936, 34.639, 1.775, [1.0416, 1.0, 1.0], -0.85, -0.16, false);
        Level(result, 100.0, 159.2, 158.64, 1.905, [1.0365, 0.995, 0.995], -0.35, 0.09, false);
        Assert.Null(result.ColorDe);
    }

    [Fact]
    public void Target_mismatch_message_matches_the_python_worker()
    {
        var panel = new FineTunePanel();
        var parent = Path.Combine(_folder, "mismatch.icc");
        File.WriteAllBytes(parent, FineTuneFixture.SdrClutProfile(panel));
        var readings = FineTuneFixture.Synthetic(c => 0.05 + 119.95 * Tpgc.Core.Color.TransferFunctions.SrgbDecode(c));
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings }, _folder);
        Assert.Equal(
            "The measured grey ladder tracks its target to within 2% above 35% drive but is 55% off below 25%. That is a target mismatch, not a display error, and correcting it would crush the shadows. This profile is being evaluated as gamma22 (transfer resolved from: default). The readings fit srgb far better (0% worst error against 144%). Rebuild the profile or pass target_transfer.",
            result.Message);
    }
}
