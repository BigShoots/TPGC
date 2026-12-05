using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

public class Mhc2ClosedLoopTests
{
    private sealed class FakeHost : IMhc2ClosedLoopHost
    {
        public List<string> Log { get; } = [];
        public List<string> Deleted { get; } = [];
        public List<(string Stage, int Mhc2)> Builds { get; } = [];
        public List<(string Stage, string? Contract)> Contracts { get; } = [];
        public string Contract { get; set; } = Mhc2ClosedLoop.FeedbackContract;
        public int DropFromMeasure { get; set; } = -1;
        private int _measures;

        public Task<Mhc2StageBuild> BuildAsync(string stage, IReadOnlyList<ProfileReading> mhc2Readings, string? feedbackContract, CancellationToken token)
        {
            Builds.Add((stage, mhc2Readings.Count));
            Contracts.Add((stage, feedbackContract));
            Log.Add("build " + stage);
            return Task.FromResult(stage switch
            {
                "mhc2-seed" => new Mhc2StageBuild("seed.icc"),
                "mhc2-provisional" => new Mhc2StageBuild("probe.icc", PeakCodes: [768, 776, 816]),
                "mhc2-feedback-provisional" => new Mhc2StageBuild("fb-base.icc",
                    FeedbackProfiles: Mhc2ClosedLoop.FeedbackKeys.ToDictionary(k => k, k => k == "base" ? "fb-base.icc" : "fb-" + k + ".icc"),
                    FeedbackContract: Contract),
                _ => new Mhc2StageBuild("Panel-ClosedLoop.icc"),
            });
        }

        public Task InstallAsync(string file, bool clut, CancellationToken token)
        {
            Log.Add($"install {file}{(clut ? " clut" : "")}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ProfileReading>> MeasureAsync(IReadOnlyList<ProfilePatch> patches, string label, CancellationToken token)
        {
            Log.Add($"measure {label} {patches.Count}");
            var readings = patches.Select(p =>
            {
                var (r, g, b) = p.Codes(1023);
                // A neutral, slightly blue shoulder so the refine has a direction.
                double y = (r + g + b) / 30.0;
                return new ProfileReading { Name = p.Name, RCode = r, GCode = g, BCode = b, InputMax = 1023, X = y * 0.95 + r / 1000.0, Y = y, Z = y * 1.09 + b / 1000.0 };
            }).ToList();
            if (_measures++ == DropFromMeasure) readings.RemoveAt(readings.Count - 1);
            return Task.FromResult<IReadOnlyList<ProfileReading>>(readings);
        }

        public Task DeleteAsync(string file)
        {
            Deleted.Add(file);
            return Task.CompletedTask;
        }

        public void Status(string message) => Log.Add("status " + message);
    }

    private static List<ProfileReading> SavedActivePath() =>
        Mhc2ActivePath.ActiveSteps().Select(p =>
        {
            var (r, g, b) = p.Codes(1023);
            return new ProfileReading { Name = p.Name, RCode = r, GCode = g, BCode = b, InputMax = 1023, X = 1, Y = 1, Z = 1 };
        }).ToList();

    [Fact]
    public async Task The_stages_run_in_the_pgenerator_order()
    {
        var host = new FakeHost();
        var saved = SavedActivePath();
        var result = await Mhc2ClosedLoop.RunAsync(host, saved, CancellationToken.None);

        Assert.Equal("Panel-ClosedLoop.icc", result.FileName);
        Assert.Equal(["mhc2-seed", "mhc2-provisional", "mhc2-feedback-provisional", "mhc2-final"], host.Builds.Select(b => b.Stage));
        Assert.Equal(0, host.Builds[0].Mhc2);
        Assert.Equal(saved.Count, host.Builds[1].Mhc2);
        Assert.Equal(saved.Count + 14, host.Builds[2].Mhc2);
        Assert.Equal(result.Mhc2Readings.Count, host.Builds[3].Mhc2);
        // Only the final build carries the provenance the feedback-provisional build returned.
        Assert.Equal([null, null, null, Mhc2ClosedLoop.FeedbackContract], host.Contracts.Select(c => c.Contract));

        var installs = host.Log.Where(l => l.StartsWith("install ", StringComparison.Ordinal)).ToList();
        Assert.Equal(
        [
            "install seed.icc",
            "install fb-base.icc", "install fb-R.icc", "install fb-G.icc", "install fb-B.icc",
            "install fb-R_minus.icc", "install fb-G_minus.icc", "install fb-B_minus.icc",
            "install fb-base.icc clut", "install fb-clut_R.icc clut", "install fb-clut_G.icc clut", "install fb-clut_B.icc clut",
            "install fb-clut_R_minus.icc clut", "install fb-clut_G_minus.icc clut", "install fb-clut_B_minus.icc clut",
        ], installs);
        Assert.True(Mhc2ActivePath.HasCompleteCurveFeedback(result.Mhc2Readings));
        // The seed, probe and feedback profiles are removed; the final profile is kept.
        Assert.Contains("seed.icc", host.Deleted);
        Assert.Contains("probe.icc", host.Deleted);
        Assert.Contains("fb-clut_B_minus.icc", host.Deleted);
        Assert.DoesNotContain("Panel-ClosedLoop.icc", host.Deleted);
        Assert.Equal(host.Deleted.Count, host.Deleted.Distinct().Count());
    }

    [Fact]
    public async Task Earlier_closed_loop_rows_are_not_reused()
    {
        var host = new FakeHost();
        var saved = SavedActivePath();
        saved.Add(new ProfileReading { Name = "ICC MHC2 Peak Candidate", RCode = 768, GCode = 776, BCode = 816, InputMax = 1023, X = 1, Y = 1, Z = 1 });
        await Mhc2ClosedLoop.RunAsync(host, saved, CancellationToken.None);
        Assert.Equal(saved.Count - 1, host.Builds[1].Mhc2);
    }

    [Fact]
    public async Task Cancelling_removes_the_intermediate_profiles()
    {
        var host = new FakeHost();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Mhc2ClosedLoop.RunAsync(new CancelAfterSeed(host, cts.Token), SavedActivePath(), cts.Token));
        Assert.Equal(["seed.icc"], host.Deleted);
    }

    private sealed class CancelAfterSeed(FakeHost inner, CancellationToken token) : IMhc2ClosedLoopHost
    {
        public async Task<Mhc2StageBuild> BuildAsync(string stage, IReadOnlyList<ProfileReading> mhc2Readings, string? feedbackContract, CancellationToken t)
        {
            var built = await inner.BuildAsync(stage, mhc2Readings, feedbackContract, t);
            if (stage != "mhc2-seed") token.ThrowIfCancellationRequested();
            return built;
        }

        public Task InstallAsync(string file, bool clut, CancellationToken t) => inner.InstallAsync(file, clut, t);

        public Task<IReadOnlyList<ProfileReading>> MeasureAsync(IReadOnlyList<ProfilePatch> patches, string label, CancellationToken t) => inner.MeasureAsync(patches, label, t);

        public Task DeleteAsync(string file) => inner.DeleteAsync(file);

        public void Status(string message) => inner.Status(message);
    }

    [Fact]
    public async Task A_wrong_contract_stops_the_refine_and_cleans_up()
    {
        var host = new FakeHost { Contract = "old" };
        var error = await Assert.ThrowsAsync<IccProfileException>(() => Mhc2ClosedLoop.RunAsync(host, SavedActivePath(), CancellationToken.None));
        Assert.Contains("provenance", error.Message);
        Assert.Equal(["seed.icc", "probe.icc", "fb-base.icc"], host.Deleted);
    }

    [Fact]
    public async Task An_incomplete_stage_is_refused()
    {
        var host = new FakeHost { DropFromMeasure = 1 };
        var error = await Assert.ThrowsAsync<IccProfileException>(() => Mhc2ClosedLoop.RunAsync(host, SavedActivePath(), CancellationToken.None));
        Assert.Equal("The Windows MHC2 peak refinement is incomplete.", error.Message);
        Assert.DoesNotContain(host.Builds, b => b.Stage == "mhc2-feedback-provisional");
    }

    [Theory]
    [InlineData("Panel.icc", "Panel-ClosedLoop")]
    [InlineData("Panel-ClosedLoop.icc", "Panel-ClosedLoop")]
    [InlineData("Panel-ClosedLoop-2.icc", "Panel-ClosedLoop")]
    public void The_output_name_drops_an_earlier_suffix(string parent, string expected) =>
        Assert.Equal(expected, Mhc2ClosedLoop.OutputName(parent));

    private static async Task<(int Reads, int Waits)> SettleAsync(params double[] reads)
    {
        int index = 0, waits = 0;
        var elapsed = TimeSpan.Zero;
        await Mhc2ClosedLoop.VerifyTransformSettledAsync(
            _ => Task.FromResult(reads[Math.Min(index++, reads.Length - 1)]),
            (delay, _) => { waits++; elapsed += delay; return Task.CompletedTask; },
            () => elapsed,
            CancellationToken.None);
        return (index, waits);
    }

    [Fact]
    public async Task Three_agreeing_sentinel_reads_settle_the_transform()
    {
        var (reads, waits) = await SettleAsync(100, 101, 102.5);
        Assert.Equal(3, reads);
        Assert.Equal(2, waits);
    }

    [Fact]
    public async Task A_moving_sentinel_restarts_the_count()
    {
        // 100 -> 190 is the near-2x lag; the count starts again from the new level.
        var (reads, _) = await SettleAsync(100, 190, 191, 192);
        Assert.Equal(4, reads);
    }

    [Fact]
    public async Task A_sentinel_that_never_settles_stops_the_run()
    {
        var values = Enumerable.Range(0, 40).Select(i => i % 2 == 0 ? 100.0 : 150.0).ToArray();
        var error = await Assert.ThrowsAsync<IccProfileException>(() => SettleAsync(values));
        Assert.Contains("did not settle", error.Message);
    }

    [Fact]
    public async Task A_dark_sentinel_read_stops_the_run() =>
        await Assert.ThrowsAsync<IccProfileException>(() => SettleAsync(0));

    [Fact]
    public void Only_a_complete_closed_loop_run_rebuilds_as_the_final_stage()
    {
        var patches = new List<ProfilePatch>();
        foreach (var label in new[] { Mhc2ActivePath.MhcCurveLabel, Mhc2ActivePath.ClutCurveLabel })
            foreach (var variant in new[] { "", "R", "G", "B", "R-", "G-", "B-" })
                patches.AddRange(Mhc2ActivePath.CurveFeedbackSteps(label, variant, label == Mhc2ActivePath.MhcCurveLabel && !variant.EndsWith('-')));
        var rows = SavedActivePath().Concat(patches.Select(p =>
        {
            var (r, g, b) = p.Codes(1023);
            return new ProfileReading { Name = p.Name, RCode = r, GCode = g, BCode = b, InputMax = 1023, X = 1, Y = 1, Z = 1 };
        })).ToList();
        var config = new IccBuildConfig { ProfileType = "windows-hdr", ProfileModel = "clut", CalibrationMode = "profile" };
        var saved = new SavedMeasurements { BuildConfig = config with { Mhc2FeedbackContract = Mhc2ClosedLoop.FeedbackContract }, Mhc2Readings = rows };

        Assert.True(Mhc2ClosedLoop.CanRebuildFinal(config, saved));
        Assert.False(Mhc2ClosedLoop.CanRebuildFinal(config, saved with { BuildConfig = config }));
        Assert.False(Mhc2ClosedLoop.CanRebuildFinal(config, saved with { Mhc2Readings = rows.Where(r => !r.Name.Contains(" B- ", StringComparison.Ordinal)).ToList() }));
        Assert.False(Mhc2ClosedLoop.CanRebuildFinal(config with { CalibrationMode = "none" }, saved));
        Assert.False(Mhc2ClosedLoop.CanRebuildFinal(config with { ProfileType = "hdr" }, saved));
    }

    [Fact]
    public void Saved_measurements_need_anchors_and_active_path_rows()
    {
        var anchors = new List<ProfileReading>();
        int i = 0;
        foreach (var (r, g, b) in new[] { (0, 0, 0), (1023, 1023, 1023), (1023, 0, 0), (0, 1023, 0), (0, 0, 1023) })
            anchors.Add(new ProfileReading { Name = "ICC " + i++, RCode = r, GCode = g, BCode = b, InputMax = 1023, X = 1 + r / 100.0, Y = 1 + (0.2 * r + 0.7 * g + 0.1 * b) / 100.0, Z = 1 + b / 100.0 });
        for (int k = 1; k <= 12; k++) anchors.Add(new ProfileReading { Name = "ICC g" + k, RCode = k * 70, GCode = k * 70, BCode = k * 70, InputMax = 1023, X = k, Y = k, Z = k });
        Assert.Equal("", Mhc2ClosedLoop.MeasurementProblem(anchors, SavedActivePath(), 1023));
        Assert.NotEqual("", Mhc2ClosedLoop.MeasurementProblem(anchors, SavedActivePath().Take(20).ToList(), 1023));
        Assert.NotEqual("", Mhc2ClosedLoop.MeasurementProblem(anchors.Skip(1).ToList(), SavedActivePath(), 1023));
    }
}
