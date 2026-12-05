using System.Text.Json.Nodes;
using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

public sealed class IccFineTuneSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-finetune-session-" + Guid.NewGuid().ToString("N")[..8]);

    public IccFineTuneSessionTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static readonly FineTunePanel Panel = new();

    private static double Target(double code) => FineTuneFixture.SdrTarget(Panel, code);

    /// <summary>Grey reads off target by a luminance factor, with a slight green cast.</summary>
    private static List<FineTuneReading> Off(double factor) =>
        FineTuneFixture.Synthetic(c => Target(c) * factor, 0.3100, 0.3340);

    [Fact]
    public void Output_stem_versions_new_names_and_keeps_an_explicit_one()
    {
        var parent = Path.Combine(_folder, "Living_Room-SDR-XYZ-cLUT.icc");
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned", IccFineTune.OutputStem(parent, _folder));
        File.WriteAllBytes(Path.Combine(_folder, "Living_Room-SDR-XYZ-cLUT-FineTuned.icc"), [1]);
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned-2", IccFineTune.OutputStem(parent, _folder));
        File.WriteAllBytes(Path.Combine(_folder, "Living_Room-SDR-XYZ-cLUT-FineTuned-2.icc"), [1]);
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned-3", IccFineTune.OutputStem(parent, _folder));
        // Tuning a tuned profile does not stack suffixes.
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned-3", IccFineTune.OutputStem(Path.Combine(_folder, "Living_Room-SDR-XYZ-cLUT-FineTuned-2.ICC"), _folder));
        // A valid explicit stem is used as it is, even when the file exists.
        Assert.Equal("Session-Out", IccFineTune.OutputStem(parent, _folder, "Session-Out"));
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned-3", IccFineTune.OutputStem(parent, _folder, "bad..name"));
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned-3", IccFineTune.OutputStem(parent, _folder, "has.icc"));
        Assert.Equal("Living_Room-SDR-XYZ-cLUT-FineTuned-3", IccFineTune.OutputStem(parent, _folder, "has space"));
        Assert.False(IccFineTune.IsOutputStem(new string('a', 81)));
        Assert.True(IccFineTune.IsSessionId("abcd-123_X"));
        Assert.False(IccFineTune.IsSessionId("short"));
    }

    [Fact]
    public void A_run_writes_numbered_profiles_and_overwrites_an_explicit_stem()
    {
        var parent = Path.Combine(_folder, "Desk.icc");
        File.WriteAllBytes(parent, FineTuneFixture.SdrClutProfile(Panel));
        var first = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.9) }, _folder);
        var second = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.9) }, _folder);
        Assert.Equal("Desk-FineTuned.icc", first.File);
        Assert.Equal("Desk-FineTuned-2.icc", second.File);
        Assert.Equal("Desk.icc", first.Parent);
        var explicitA = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.9), OutputStem = "Desk-Session" }, _folder);
        var explicitB = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.8), OutputStem = "Desk-Session" }, _folder);
        Assert.Equal("Desk-Session.icc", explicitA.File);
        Assert.Equal("Desk-Session.icc", explicitB.File);
        Assert.Single(Directory.GetFiles(_folder, "Desk-Session*.icc"));
        Assert.True(File.Exists(Path.Combine(_folder, "Desk-Session.icc.finetune.json")));
    }

    [Fact]
    public void Converged_ladder_leaves_the_profile_untouched()
    {
        var parent = Path.Combine(_folder, "Done.icc");
        File.WriteAllBytes(parent, FineTuneFixture.SdrClutProfile(Panel));
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.99), TargetDe = 25 }, _folder);
        Assert.Equal("ok", result.Status);
        Assert.True(result.Converged);
        Assert.Equal("Done.icc", result.File);
        Assert.Null(result.OutputPath);
        Assert.Null(result.SelfCheck);
        Assert.Null(result.MaxCorrectionPct);
        Assert.Equal(20, result.Levels.Count);
        Assert.Single(Directory.GetFiles(_folder));

        // Colour patches above their tolerance keep the session going.
        var colors = FineTuneFixture.Colors(Panel, Panel.WhiteNits);
        var withColour = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.99), ColorReadings = colors, TargetDe = 25, TargetColorDe = 0.01 }, _folder);
        Assert.False(withColour.Converged);
        Assert.NotNull(withColour.ColorDe);
    }

    [Fact]
    public void Session_keeps_the_best_measured_pass_and_finalize_promotes_it()
    {
        const string session = "session-0001";
        var original = FineTuneFixture.SdrClutProfile(Panel);
        var parent = Path.Combine(_folder, "Desk.icc");
        File.WriteAllBytes(parent, original);
        File.WriteAllText(parent + ".finetune.json", "{\"note\":\"parent record\"}");

        // Pass 1 measured the original profile, 4% low.
        var pass1 = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.96), SessionId = session, OutputStem = "Desk-Auto", Pass = 1 }, _folder);
        Assert.Equal("ok", pass1.Status);
        Assert.Equal(1, pass1.SessionBestPass);
        Assert.True(pass1.Kept);
        Assert.Equal(pass1.SelectionScore, pass1.SessionBestScore);
        var candidate1 = File.ReadAllBytes(pass1.OutputPath!);

        // Pass 2 measured the candidate and was worse: the checkpoint stays on pass 1.
        var pass2 = IccFineTune.Run(new FineTuneRequest { ParentPath = pass1.OutputPath!, Readings = Off(0.85), SessionId = session, OutputStem = "Desk-Auto", Pass = 2 }, _folder);
        Assert.Equal("ok", pass2.Status);
        Assert.True(pass2.SelectionScore > pass1.SelectionScore);
        Assert.Equal(1, pass2.SessionBestPass);
        Assert.False(pass2.Kept);
        Assert.Equal(pass1.SelectionScore, pass2.SessionBestScore);

        // A different output stem cannot join the session.
        var other = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.96), SessionId = session, OutputStem = "Other", Pass = 3 }, _folder);
        Assert.Equal("Fine-tune session output changed", other.Message);
        Assert.Equal("Invalid fine-tune session", IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.96), SessionId = "bad id!", OutputStem = "Desk-Auto" }, _folder).Message);

        var finalized = IccFineTune.FinalizeSession(_folder, session, "Desk-Auto");
        Assert.Equal("ok", finalized.Status);
        Assert.Equal("Desk-Auto.icc", finalized.File);
        Assert.Equal(1, finalized.BestPass);
        Assert.Equal("Desk.icc", finalized.MeasuredProfile);
        Assert.Equal(pass1.SelectionScore, finalized.BestScore);
        Assert.Equal(pass1.WorstDe, finalized.BestWorstDe);
        Assert.Equal(pass1.BeforeDe, finalized.BestBeforeDe);
        // The kept bytes are the profile that was measured in pass 1, not the later candidate.
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(_folder, "Desk-Auto.icc")));
        Assert.NotEqual(candidate1, File.ReadAllBytes(Path.Combine(_folder, "Desk-Auto.icc")));
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, "Desk-Auto.icc.finetune.json")))!.AsObject();
        Assert.Equal("parent record", (string?)record["note"]);
        Assert.Equal("ok", (string?)record["status"]);
        Assert.Equal("b2a-sdr", (string?)record["mode"]);
        Assert.Equal("best_measured_global_colour_score", (string?)record["selection"]!["method"]);
        Assert.Equal(1, (int)record["selection"]!["pass"]!);
        Assert.Empty(Directory.GetFiles(_folder, ".icc-finetune-*"));

        Assert.Equal("Fine-tune session has no measured checkpoint", IccFineTune.FinalizeSession(_folder, session, "Desk-Auto").Message);
    }

    [Fact]
    public void A_better_later_pass_replaces_the_checkpoint()
    {
        const string session = "session-0002";
        var parent = Path.Combine(_folder, "Desk.icc");
        File.WriteAllBytes(parent, FineTuneFixture.SdrClutProfile(Panel));
        var pass1 = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = Off(0.9), SessionId = session, OutputStem = "Desk-Auto", Pass = 1 }, _folder);
        var measured2 = File.ReadAllBytes(pass1.OutputPath!);
        var pass2 = IccFineTune.Run(new FineTuneRequest { ParentPath = pass1.OutputPath!, Readings = Off(0.97), SessionId = session, OutputStem = "Desk-Auto", Pass = 2 }, _folder);
        Assert.Equal(2, pass2.SessionBestPass);
        Assert.True(pass2.Kept);
        Assert.True(pass2.SelectionScore < pass1.SelectionScore);

        // Pass 3 converges; finalize promotes the bytes measured in pass 2.
        var pass3 = IccFineTune.Run(new FineTuneRequest { ParentPath = pass2.OutputPath!, Readings = Off(0.995), SessionId = session, OutputStem = "Desk-Auto", Pass = 3, TargetDe = 25 }, _folder);
        Assert.True(pass3.Converged);
        Assert.Equal(3, pass3.SessionBestPass);
        var finalized = IccFineTune.FinalizeSession(_folder, session, "Desk-Auto");
        Assert.Equal(3, finalized.BestPass);
        Assert.Equal("Desk-Auto.icc", finalized.MeasuredProfile);
        Assert.NotEqual(measured2, File.ReadAllBytes(Path.Combine(_folder, "Desk-Auto.icc")));
    }
}

public class IccFineTuneMathTests
{
    [Fact]
    public void Isotonic_pools_local_reversals()
    {
        Assert.Equal([0.1, 0.25, 0.25, 0.5], IccFineTuneMath.IsotonicValues([0.1, 0.3, 0.2, 0.5]));
        Assert.Equal([0.0, 1.0], IccFineTuneMath.IsotonicValues([-0.2, 1.4]));
        var samples = IccFineTuneMath.IsotonicChannelSamples([(0.0, 0.0), (0.25, 0.2), (0.25, 0.3), (0.5, 0.6), (0.75, 0.5), (1.0, 2.0)])!;
        Assert.Equal(5, samples.Count);
        Assert.Equal(1.0, samples[^1].Response);
        Assert.Null(IccFineTuneMath.IsotonicChannelSamples([(0.0, 0.0), (1.0, 1.0)]));
    }

    [Fact]
    public void Table_inversion_and_sampling()
    {
        double[] table = [0, 0.25, 0.25, 1];
        Assert.Equal(1 / 3.0, IccFineTuneMath.InvertValues(table, 0.25), 12);
        Assert.Equal(0.5, IccFineTuneMath.SampleUniform([0, 1], 0.5));
        Assert.Equal(1.0, IccFineTuneMath.SampleUniform([0, 1], 3));
        (double, double)[] pairs = [(0, 0), (0.5, 0.5), (0.6, 0.5), (1, 1)];
        Assert.Equal(0.5, IccFineTuneMath.InvertPairs(pairs, 0.5));
        Assert.Equal(0.8, IccFineTuneMath.InvertPairs(pairs, 0.75), 12);
        Assert.Equal(0.75, IccFineTuneMath.SamplePairs(pairs, 0.8), 12);
        Assert.Equal(2.0, IccFineTuneMath.Median([3, 1, 2]));
        Assert.Equal(2.5, IccFineTuneMath.Median([4, 1, 2, 3]));
    }

    [Fact]
    public void Tail_and_endpoint_positions()
    {
        Assert.Equal(3, IccFineTuneMath.StableTailStart([0.1, 0.2, 0.5, 0.9, 0.9, 0.9, 0.9]));
        Assert.Equal(5, IccFineTuneMath.StableTailStart([0.1, 0.2, 0.5, 0.8, 0.9]));
        Assert.Equal(253, IccFineTuneMath.Mhc2EndpointStart(256));
        Assert.Equal(4062, IccFineTuneMath.Mhc2EndpointStart(4096));
    }

    [Fact]
    public void Pq_keeps_the_fine_tune_boundary_behaviour()
    {
        Assert.Equal(7.3095590257839665e-07, IccFineTuneMath.NitsToPq(0), 1e-18);
        Assert.Equal(1.0, IccFineTuneMath.NitsToPq(20000), 12);
        Assert.Equal(100.0, IccFineTuneMath.PqToNits(IccFineTuneMath.NitsToPq(100)), 9);
        Assert.Equal(10000.0, IccFineTuneMath.PqToNits(1.0), 6);
        Assert.Equal(0.0, IccFineTuneMath.Smoothstep(-1));
        Assert.Equal(0.5, IccFineTuneMath.Smoothstep(0.5));
    }

    [Fact]
    public void Description_marker_names_the_transfer()
    {
        Assert.Equal("gamma24", IccFineTune.TransferFromDescription("Den (SDR, Gamma 2.4)"));
        Assert.Equal("srgb", IccFineTune.TransferFromDescription("Den (SDR MHC2, sRGB)  "));
        Assert.Equal("bt1886", IccFineTune.TransferFromDescription("Den (SDR, BT.1886)"));
        Assert.Equal("", IccFineTune.TransferFromDescription("Den (HDR)"));
    }

    [Fact]
    public void Capability_follows_the_tag_table()
    {
        var bare = IccFileTests.MinimalProfile();
        Assert.Equal(new FineTuneCapability(false, "sdr", false, false, false), IccFineTune.Inspect(bare));
        var curves = FineTuneFixture.IdentityCurves(16);
        var targ = IccFile.TextTag("CTI3\n");
        var clut = IccFile.Rebuild(bare, new Dictionary<string, byte[]?> { ["targ"] = targ, ["B2A0"] = [.. "mft2"u8, 0, 0, 0, 0], ["cicp"] = IccFile.CicpTag(new Cicp(9, 16, 0, 1)) });
        Assert.Equal(new FineTuneCapability(true, "hdr10", true, true, false), IccFineTune.Inspect(clut));
        // An SDR CICP (ICC v4.4 SDR build) is measured in SDR.
        var sdrCicp = IccFile.Rebuild(clut, new Dictionary<string, byte[]?> { ["cicp"] = IccFile.CicpTag(new Cicp(1, 13, 0, 1)) });
        Assert.Equal("sdr", IccFineTune.Inspect(sdrCicp).TuneMode);
        var mhc2Hdr = IccFile.Rebuild(bare, new Dictionary<string, byte[]?> { ["targ"] = targ, ["MHC2"] = IccFile.Mhc2Tag(0, 600, FineTuneFixture.IdentityMatrix, curves) });
        Assert.Equal(new FineTuneCapability(true, "hdr10", true, false, true), IccFineTune.Inspect(mhc2Hdr));
        var mhc2Sdr = IccFile.Rebuild(bare, new Dictionary<string, byte[]?> { ["MHC2"] = IccFile.Mhc2Tag(0, 160, FineTuneFixture.IdentityMatrix, curves) });
        Assert.Equal(new FineTuneCapability(false, "sdr", false, false, true), IccFineTune.Inspect(mhc2Sdr));
        Assert.False(IccFineTune.Inspect(new byte[10]).Tunable);

        // Only an HDR cLUT profile without MHC2 is measured through the patch window's own cLUT.
        Assert.True(IccFineTune.Inspect(clut).MeasuresThroughOwnClut);
        Assert.False(IccFineTune.Inspect(sdrCicp).MeasuresThroughOwnClut);
        Assert.False(IccFineTune.Inspect(mhc2Hdr).MeasuresThroughOwnClut);
    }
}
