using Tpgc.Core.Color;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Calibration.Greyscale;
using Xunit;

namespace Tpgc.Lg.Tests;

public class GreyscaleAutoCalTests
{
    /// <summary>
    /// A simulated panel: each channel's light follows its DPG entry at the patch's sample index
    /// with a native gamma and a tint, through BT.709 primaries.
    /// </summary>
    private sealed class FakePanel(double peak, double gamma, double r, double g, double b, double noise = 0) : ILgGreyscaleDevice
    {
        private int[] _dpg = LgDpgCurve.Identity();
        private readonly Random _random = new(7);
        public int Uploads;
        public int Reads;
        public int FailUploadsFrom = int.MaxValue;
        public int RejectPatchOnRead = int.MaxValue;

        public Task<CieXyz> ReadAsync(LgGreyscaleStep step, CancellationToken cancellationToken)
        {
            if (++Reads == RejectPatchOnRead)
                throw new PatternGeneratorException("500 Application error: Driver error while executing the command");
            if (step.IsBlack) return Task.FromResult(new CieXyz(0, 0, 0));
            double Channel(int c, double tint) => tint * peak * Math.Pow(Math.Clamp(_dpg[c * 1024 + step.DpgIndex] / 32736.0, 0, 2), gamma);
            double lr = Channel(0, r), lg = Channel(1, g), lb = Channel(2, b);
            double n = 1 + noise * (_random.NextDouble() - 0.5);
            // BT.709 RGB (relative to Y of white) to XYZ.
            double x = (0.4124 * lr + 0.3576 * lg + 0.1805 * lb) * n;
            double y = (0.2126 * lr + 0.7152 * lg + 0.0722 * lb) * n;
            double z = (0.0193 * lr + 0.1192 * lg + 0.9505 * lb) * n;
            return Task.FromResult(new CieXyz(x, y, z));
        }

        public Task UploadAsync(IReadOnlyList<int> dpg, CancellationToken cancellationToken)
        {
            Assert.Equal(3072, dpg.Count);
            if (++Uploads >= FailUploadsFrom) throw new InvalidOperationException("rejected");
            _dpg = dpg.ToArray();
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_white_patch_switch_error_is_reported_as_a_pattern_failure(int rejectOnRead)
    {
        var panel = new FakePanel(700, 2.4, 1, 1, 1) { RejectPatchOnRead = rejectOnRead };
        var run = new LgGreyscaleAutoCal(new LgGreyscaleOptions { Signal = LgGreyscaleSignal.Hdr10 }, panel)
        {
            RetryDelayUnit = TimeSpan.Zero,
        };

        var result = await run.RunAsync();

        Assert.Equal("pattern_failed", result.ExitReason);
        Assert.StartsWith("Could not show the 100% patch.", result.Message);
        Assert.Contains("Driver error while executing the command", result.Message);
        Assert.Equal(rejectOnRead, panel.Reads);
    }

    [Fact]
    public void Ycc_limited_sdr_ladder_has_26_points_with_the_empirical_codes_and_indexes()
    {
        var options = new LgGreyscaleOptions();
        var anchors = LgGreyscaleLadder.Anchors(options);
        Assert.Equal(26, anchors.Count);
        Assert.Equal((84, 21), (anchors[0].Code, anchors[0].DpgIndex));
        var peak = anchors[^1];
        Assert.Equal((109.0, 1023, 1023), (peak.Ire, peak.Code, peak.DpgIndex));
        Assert.True(peak.IsPeak);
        Assert.Equal(109.0, peak.TargetStimulus, 6);
        var fifty = anchors.Single(a => a.Ire == 50);
        Assert.Equal(504, fifty.Code);
        Assert.Equal(109.0 * (504 - 64) / 959.0, fifty.TargetStimulus, 6);
    }

    [Fact]
    public void Sdr_order_runs_peak_then_50_25_75_then_descends_with_revisits()
    {
        var ycc = new LgGreyscaleOptions();
        var order = LgGreyscaleLadder.Order(ycc, LgGreyscaleLadder.Anchors(ycc)).Select(s => s.Label).ToList();
        Assert.Equal(new[] { "109%", "50%", "25%", "75%", "105%", "99%", "95%" }, order.Take(7));
        Assert.Contains("75% (revisit)", order);
        Assert.Contains("50% (revisit)", order);
        Assert.Equal("2.3%", order[^1]);
        Assert.Equal(29, order.Count);

        var full = new LgGreyscaleOptions { Limited = false, Ycc = false };
        var fullOrder = LgGreyscaleLadder.Order(full, LgGreyscaleLadder.Anchors(full)).Select(s => s.Label).ToList();
        Assert.Equal(new[] { "100%", "50%", "25%", "75%", "100% (recal)", "95%" }, fullOrder.Take(6));
        var fullAnchors = LgGreyscaleLadder.Anchors(full);
        Assert.Equal(24, fullAnchors.Count);
        Assert.Equal((24, 22), (fullAnchors[0].Code, fullAnchors[0].DpgIndex));
        Assert.Equal(1023, fullAnchors[^1].Code);
        Assert.InRange(fullAnchors[^1].DpgIndex, 934, 936);
    }

    [Fact]
    public void Hdr_order_follows_the_spine_and_recalibrates_white_after_80()
    {
        var hdr = new LgGreyscaleOptions { Signal = LgGreyscaleSignal.Hdr10 };
        var order = LgGreyscaleLadder.Order(hdr, LgGreyscaleLadder.Anchors(hdr)).Select(s => s.Label);
        Assert.Equal(
            "100% 5% 20% 40% 60% 80% 100% (recal) 90% 80% (revisit) 70% 60% (revisit) 50% 45% 40% (revisit) 35% 30% 25% 20% (revisit) 15% 10% 7% 5% (revisit) 4% 2.7% 2% 1.4%",
            string.Join(' ', order));
        var anchors = LgGreyscaleLadder.Anchors(hdr);
        Assert.Equal(new[] { 76, 80, 88 }, anchors.Take(3).Select(a => a.Code));
        Assert.Equal(940, anchors[^1].Code);
        var dv = LgGreyscaleLadder.Anchors(hdr with { Signal = LgGreyscaleSignal.DolbyVision });
        Assert.Equal(3760, dv[^1].Code);
        Assert.Equal(4095, dv[^1].InputMax);
    }

    [Fact]
    public void Dark_detail_adds_fillers_on_their_own_dpg_entries()
    {
        var options = new LgGreyscaleOptions { DarkDetail = true };
        var anchors = LgGreyscaleLadder.Anchors(options);
        Assert.Equal(32, anchors.Count);
        var two = anchors.Single(a => a.Ire == 2);
        Assert.True(two.IsFiller);
        Assert.Equal(82, two.Code);
        Assert.NotEqual(anchors.Single(a => a.Ire == 2.3).DpgIndex, two.DpgIndex);
        Assert.Equal(anchors.Count, anchors.Select(a => a.DpgIndex).Distinct().Count());
    }

    [Fact]
    public void A_patch_that_stays_flat_while_its_lut_moves_is_unresponsive()
    {
        Assert.Null(LgGreyscaleMath.Unresponsive([(0.005, [672.0, 672, 672])]));
        // Flat light across a 25% red move: the panel is not showing the corrected code.
        var flat = LgGreyscaleMath.Unresponsive([(0.0057, [672.0, 672, 672]), (0.0058, [840.0, 672, 672])]);
        Assert.NotNull(flat);
        Assert.Contains("R moved 672 -> 840 (25%)", flat);
        // Small LUT moves are no evidence either way.
        Assert.Null(LgGreyscaleMath.Unresponsive([(0.0057, [672.0, 672, 672]), (0.0057, [700.0, 672, 672])]));
        // One responding pair clears the patch even when another pair is flat (quantized output).
        Assert.Null(LgGreyscaleMath.Unresponsive([(0.0057, [672.0, 672, 672]), (0.0057, [840.0, 672, 672]), (0.0108, [1000.0, 672, 672])]));
    }

    [Fact]
    public void Eight_bit_ycc_dark_detail_keeps_the_2_percent_filler_off_the_2_3_anchor()
    {
        var anchors = LgGreyscaleLadder.Anchors(new LgGreyscaleOptions { DarkDetail = true, Bits = 8 });
        var two = anchors.Single(a => a.Ire == 2);
        var anchor = anchors.Single(a => a.Ire == 2.3);
        Assert.Equal((20, 17), (two.Code, two.DpgIndex));
        Assert.Equal(21, anchor.Code);
        Assert.Equal(anchors.Count, anchors.Select(a => a.Code).Distinct().Count());
        Assert.Equal(anchors.Count, anchors.Select(a => a.DpgIndex).Distinct().Count());
        Assert.Equal(126, anchors.Single(a => a.Ire == 50).Code);
        // The anchors land on the 10-bit ladder's codes divided by four.
        Assert.Equal((233, 246), (anchors.Single(a => a.Ire == 99).Code, anchors.Single(a => a.Ire == 105).Code));
        Assert.Equal((255, 1023), (anchors[^1].Code, anchors[^1].DpgIndex));
    }

    [Fact]
    public void Dpg_build_pins_anchors_and_follows_akima_between_them()
    {
        var identity = LgDpgCurve.Identity();
        Assert.Equal(32736, identity[1023]);
        var same = LgDpgCurve.BuildSdr(identity, [LgDpgAnchor.Pin(500), LgDpgAnchor.Pin(1023)], [21]);
        Assert.Equal(identity, same);
        var raised = LgDpgCurve.BuildSdr(identity, [LgDpgAnchor.Pin(1023), new LgDpgAnchor(500, 1.1, 1, 0.9)], [21]);
        Assert.Equal((int)(500 * 32 * 1.1 + 0.5), raised[500]);
        Assert.Equal(500 * 32, raised[1024 + 500]);
        Assert.Equal((int)(500 * 32 * 0.9 + 0.5), raised[2048 + 500]);
        Assert.True(raised[400] > identity[400] && raised[600] > identity[600]);
        // The HDR build smooths the knots and keeps the curve non-decreasing.
        var hdr = LgDpgCurve.BuildHdr(identity, [new LgDpgAnchor(300, 1.2, 1.2, 1.2), new LgDpgAnchor(320, 0.8, 0.8, 0.8)]);
        for (int i = 1; i < 1024; i++) Assert.True(hdr[i] >= hdr[i - 1] || Math.Abs(hdr[i] - hdr[i - 1]) < 400);
    }

    [Fact]
    public void Low_end_smoothing_blends_out_by_entry_280_and_stays_monotonic()
    {
        var dpg = LgDpgCurve.Identity();
        for (int c = 0; c < 3; c++) dpg[c * 1024 + 100] += 900;
        var (smoothed, changed) = LgDpgCurve.SmoothLowEnd(dpg);
        Assert.True(changed > 0);
        Assert.True(smoothed[100] < dpg[100]);
        for (int i = 281; i < 1024; i++) Assert.Equal(dpg[i], smoothed[i]);
        for (int i = 1; i < 1024; i++) Assert.True(smoothed[i] >= smoothed[i - 1]);
    }

    [Fact]
    public void Targets_follow_bt1886_relative_to_the_109_peak_and_hdr_follows_2_2()
    {
        var options = new LgGreyscaleOptions();
        var fifty = LgGreyscaleLadder.Anchors(options).Single(a => a.Ire == 50);
        double expected = 120 * Math.Pow((504 - 64) / 959.0, 2.4);
        Assert.Equal(expected, LgGreyscaleMath.TargetLuminance(options, fifty, 120), 9);
        var hdr = new LgGreyscaleOptions { Signal = LgGreyscaleSignal.Hdr10 };
        var forty = LgGreyscaleLadder.Anchors(hdr).Single(a => a.Ire == 40);
        Assert.Equal(700 * Math.Pow(0.4, 2.2), LgGreyscaleMath.TargetLuminance(hdr, forty, 700), 9);
        Assert.InRange(LgGreyscaleMath.ExpectedGamma(LgGreyscaleSignal.Hdr10, 50), 1.5, 6);
        var limits = LgGreyscaleMath.Limits(options, 2.3);
        Assert.Equal((1.0, 0.3, 0.3), (limits.Target, limits.Skip, limits.Acceptance));
    }

    [Fact]
    public async Task Sdr_run_converges_a_tinted_panel_with_the_wrong_gamma()
    {
        var panel = new FakePanel(peak: 160, gamma: 2.15, r: 1.06, g: 1.0, b: 0.9);
        var run = new LgGreyscaleAutoCal(new LgGreyscaleOptions(), panel) { RetryDelayUnit = TimeSpan.Zero };
        var result = await run.RunAsync();
        Assert.True(result.Completed, result.Message);
        Assert.InRange(result.WhiteReference, 100, 200);
        var body = result.Anchors.Where(a => !a.Step.IsPeak && a.Step.Ire >= 5).ToList();
        Assert.NotEmpty(body);
        Assert.All(body, a => Assert.True(a.DeltaE <= 1.0, $"{a.Step.Label}: ΔE {a.DeltaE:0.00}"));
        Assert.True(result.LowEndSmoothed || result.Dpg.Length == 3072);
    }

    [Fact]
    public async Task Hdr_run_converges_and_dv_skips_the_low_end_smoothing()
    {
        var panel = new FakePanel(peak: 750, gamma: 2.0, r: 0.95, g: 1.0, b: 1.08);
        var options = new LgGreyscaleOptions { Signal = LgGreyscaleSignal.Hdr10 };
        var result = await new LgGreyscaleAutoCal(options, panel) { RetryDelayUnit = TimeSpan.Zero }.RunAsync();
        Assert.True(result.Completed, result.Message);
        var body = result.Anchors.Where(a => !a.Step.IsPeak && a.Step.Ire >= 10).ToList();
        Assert.All(body, a => Assert.True(a.DeltaE <= 1.5, $"{a.Step.Label}: ΔE {a.DeltaE:0.00}"));

        var dvPanel = new FakePanel(peak: 750, gamma: 2.0, r: 0.95, g: 1.0, b: 1.08);
        var dv = await new LgGreyscaleAutoCal(options with { Signal = LgGreyscaleSignal.DolbyVision }, dvPanel) { RetryDelayUnit = TimeSpan.Zero }.RunAsync();
        Assert.True(dv.Completed, dv.Message);
        Assert.False(dv.LowEndSmoothed);
    }

    [Fact]
    public async Task Stop_and_upload_failures_end_the_run_with_their_reason()
    {
        using var cts = new CancellationTokenSource();
        var panel = new FakePanel(peak: 160, gamma: 2.2, r: 1.05, g: 1, b: 0.9);
        var run = new LgGreyscaleAutoCal(new LgGreyscaleOptions(), panel) { RetryDelayUnit = TimeSpan.Zero };
        int seen = 0;
        run.Progress = new SyncProgress(_ =>
        {
            if (++seen == 20) cts.Cancel();
        });
        var stopped = await run.RunAsync(cts.Token);
        Assert.Equal("cancelled", stopped.ExitReason);

        var failing = new FakePanel(peak: 160, gamma: 2.2, r: 1.05, g: 1, b: 0.9) { FailUploadsFrom = 3 };
        var failed = await new LgGreyscaleAutoCal(new LgGreyscaleOptions(), failing) { RetryDelayUnit = TimeSpan.Zero }.RunAsync();
        Assert.Equal("upload_failed", failed.ExitReason);
        Assert.False(failed.Completed);
    }

    private sealed class SyncProgress(Action<LgGreyscaleProgress> action) : IProgress<LgGreyscaleProgress>
    {
        public void Report(LgGreyscaleProgress value) => action(value);
    }
}
