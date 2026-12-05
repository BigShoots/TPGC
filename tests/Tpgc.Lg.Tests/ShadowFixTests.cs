using Tpgc.Lg.Calibration.Greyscale;
using Xunit;

namespace Tpgc.Lg.Tests;

public class ShadowFixTests
{
    /// <summary>
    /// A panel whose shadow greys sample the DPG at their own zones and come out lifted, and whose
    /// mid-tones sample where a 2.2 curve would put them, a few percent hot.
    /// </summary>
    private sealed class FakeShadowPanel(double peak, double shadowLift, double midLift, int[] zones) : ILgShadowFixDevice
    {
        private static readonly int[] Base = LgDpgCurve.Identity();
        private int[] _dpg = LgDpgCurve.Identity();
        public int Binds;
        public int Reads;
        public bool FailBinds;

        public Task<(bool Bound, string Message)> BindAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken)
        {
            Binds++;
            if (FailBinds) return Task.FromResult((false, "no response"));
            _dpg = dpg.ToArray();
            return Task.FromResult((true, "ok"));
        }

        private double Ratio(int index)
        {
            index = Math.Clamp(index, 1, 1023);
            double now = (_dpg[index] + _dpg[1024 + index] + _dpg[2048 + index]) / 3.0;
            double was = (Base[index] + Base[1024 + index] + Base[2048 + index]) / 3.0;
            return was > 0 ? Math.Max(0, now / was) : 1;
        }

        public Task<double?> ReadAsync(LgShadowStep step, CancellationToken cancellationToken)
        {
            Reads++;
            double target = LgShadowFix.Target(step, peak);
            int a = Array.IndexOf(LgShadowFix.AnchorIres, step.Ire);
            double y = a >= 0 && step.Ire <= 30
                ? target * shadowLift * Math.Pow(Ratio(zones[a]), 2.4)
                : target * midLift * Math.Pow(Ratio((int)Math.Round(LgShadowFix.TrimIndex(target, peak))), 2.2);
            return Task.FromResult<double?>(y);
        }
    }

    private static LgShadowFixOptions Options(double peak = 700) => new()
    {
        BaseDpg = LgDpgCurve.Identity(),
        Peak = peak,
        Settle = TimeSpan.Zero,
    };

    [Fact]
    public void Codes_targets_and_priors_follow_the_worker()
    {
        Assert.Equal([108, 152, 195, 239, 283, 327], LgShadowFix.AnchorIres.Select(i => LgShadowFix.Code(i, 1023, true)));
        Assert.Equal([26, 51, 55, 84, 105, 126], LgShadowFix.PriorIndices());
        var t5 = LgShadowFix.Target(LgShadowFix.Step(5, 1023, true, ""), 10000);
        var t30 = LgShadowFix.Target(LgShadowFix.Step(30, 1023, true, ""), 10000);
        Assert.InRange(t5, 0.059, 0.062);
        Assert.InRange(t30, 10.0, 10.15);
        // Clipped at the calibrated peak.
        Assert.Equal(400, LgShadowFix.Target(LgShadowFix.Step(80, 1023, true, ""), 400), 6);
        Assert.Equal(490, LgShadowFix.Ceiling(700, 1000), 6);
        Assert.Equal(700, LgShadowFix.Ceiling(700, 600), 6);
    }

    [Fact]
    public void Shelf_and_profile_keep_the_grey_balance_and_stay_monotone()
    {
        var b = LgDpgCurve.Identity();
        Assert.Null(LgShadowFix.PrefixShelf(b, 10));
        var shelf = LgShadowFix.MonotoneClamp(LgShadowFix.PrefixShelf(b, 60)!);
        Assert.Equal(0, shelf[0]);
        Assert.True(shelf[30] < b[30]);
        Assert.Equal(b[61], shelf[61]);
        var profile = LgShadowFix.MonotoneClamp(LgShadowFix.ApplyProfile(b, [(26, 40), (51, 30), (126, 10)]));
        for (int ch = 0; ch < 3; ch++)
            for (int k = 1; k < 1024; k++)
                Assert.True(profile[ch * 1024 + k] >= profile[ch * 1024 + k - 1]);
        // All three channels move by the same amount on a neutral curve; nothing moves past the ramp-out.
        Assert.Equal(profile[40], profile[1024 + 40]);
        Assert.Equal(b[126 + 52], profile[126 + 52]);
        Assert.Equal(b[26] - 40, profile[26]);
    }

    [Fact]
    public async Task Lifted_shadows_are_pulled_onto_the_target()
    {
        var panel = new FakeShadowPanel(700, 1.25, 1.0, [30, 46, 60, 80, 100, 130]);
        var progress = new List<LgShadowFixProgress>();
        var fix = new LgShadowFix(Options(), panel) { Progress = new SyncProgress<LgShadowFixProgress>(progress.Add) };
        var result = await fix.RunAsync(CancellationToken.None);
        Assert.Contains(result.Status, new[] { "converged", "best_effort" });
        Assert.True(result.Changed);
        Assert.True(result.BestWorst < result.BaselineWorst);
        Assert.True(result.BestWorst <= 0.08, $"worst {result.BestWorst}");
        Assert.Contains(progress, p => p.Stage == "probe");
        Assert.Contains(progress, p => p.Stage == "correct");
        Assert.NotEmpty(result.ZoneProbe);
        Assert.EndsWith(".", result.Summary);
        Assert.Equal(LgShadowFix.MonotoneClamp(result.Corrected), result.Corrected);
    }

    [Fact]
    public async Task A_seed_from_a_converged_run_does_not_slow_the_next_run()
    {
        int[] zones = [30, 46, 60, 80, 100, 130];
        var first = await new LgShadowFix(Options(), new FakeShadowPanel(700, 1.25, 1.0, zones)).RunAsync(CancellationToken.None);
        Assert.True(first.MCounts > 0);
        var seededPanel = new FakeShadowPanel(700, 1.25, 1.0, zones);
        var seeded = await new LgShadowFix(Options() with { SeedCounts = first.MCounts }, seededPanel).RunAsync(CancellationToken.None);
        Assert.Contains(seeded.Status, new[] { "converged", "best_effort" });
        Assert.True(seeded.Passes <= first.Passes, $"seeded {seeded.Passes} passes, unseeded {first.Passes}");
        Assert.True(seeded.BestWorst <= 0.08, $"worst {seeded.BestWorst}");
    }

    [Fact]
    public async Task On_target_shadows_self_gate_and_hot_midtones_are_trimmed()
    {
        var panel = new FakeShadowPanel(700, 1.0, 1.04, [30, 46, 60, 80, 100, 130]);
        var result = await new LgShadowFix(Options(), panel).RunAsync(CancellationToken.None);
        Assert.Equal("self_gated", result.Status);
        Assert.NotNull(result.Trim);
        Assert.Contains(result.Trim!.Status, new[] { "converged", "best_effort" });
        Assert.True(result.Trim.WorstAfter < result.Trim.WorstBefore);
        Assert.Contains("Shadows were already on target", result.Summary);
        Assert.Contains("Mid-tones trimmed", result.Summary);
    }

    [Fact]
    public async Task A_failed_bind_leaves_the_curve_alone()
    {
        var panel = new FakeShadowPanel(700, 1.3, 1.0, [30, 46, 60, 80, 100, 130]) { FailBinds = true };
        var result = await new LgShadowFix(Options(), panel).RunAsync(CancellationToken.None);
        Assert.Equal("skipped", result.Status);
        Assert.False(result.Changed);
        Assert.Equal(LgDpgCurve.Identity(), result.Corrected);
    }

    [Fact]
    public async Task Cancel_throws()
    {
        var panel = new FakeShadowPanel(700, 1.3, 1.0, [30, 46, 60, 80, 100, 130]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LgShadowFix(Options(), panel).RunAsync(cts.Token));
    }

    [Fact]
    public void Trim_warp_moves_the_sampled_index_without_folding()
    {
        var b = LgDpgCurve.Identity();
        var warped = LgShadowFix.TrimWarp(b, [(400, 410), (500, 505)]);
        Assert.Equal(410 * 32, warped[400]);
        Assert.Equal(505 * 32, warped[500]);
        Assert.Equal(b[100], warped[100]);
        Assert.Equal(b[1023], warped[1023]);
        Assert.Equal(1044.3, LgShadowFix.TrimNextIndex(1000, 1000, 50, 50, 55), 1);
        Assert.Equal(1060, LgShadowFix.TrimNextIndex(1000, 1000, 50, 50, 10000), 6);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
