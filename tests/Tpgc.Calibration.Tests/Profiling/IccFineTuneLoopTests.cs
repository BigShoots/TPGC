using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

public class IccFineTuneLoopTests
{
    private sealed class Host : IFineTuneHost
    {
        public List<string> Log { get; } = [];
        public double PeakNits { get; set; } = 1000;
        public double MidGreyNits { get; set; } = 92;
        public double CanaryNits { get; set; } = 430;
        public Queue<double> CanaryByPass { get; } = new();
        public bool FailColours { get; set; }
        public Func<int, bool>? CancelBeforeGrey { get; set; }
        public CancellationTokenSource? Cancel { get; set; }
        public Func<int, Exception?>? InstallFault { get; set; }
        private int _greyCalls;
        private int _installs;

        public int ColorPatchCount => 30;

        public Task InstallAsync(string profilePath, CancellationToken cancellationToken)
        {
            Log.Add("install " + Path.GetFileName(profilePath));
            if (InstallFault?.Invoke(++_installs) is { } fault) throw fault;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<FineTuneReading>> ReadGreyAsync(IReadOnlyList<FineTunePatch> patches, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            _greyCalls++;
            if (CancelBeforeGrey?.Invoke(_greyCalls) == true) Cancel!.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            Log.Add("grey " + string.Join(",", patches.Select(p => p.Percent)));
            var canary = patches.Count == 3 && CanaryByPass.Count > 0 ? CanaryByPass.Dequeue() : CanaryNits;
            IReadOnlyList<FineTuneReading> list = patches.Select((p, i) =>
            {
                progress?.Report(i + 1);
                double y = p.Percent switch
                {
                    100 => PeakNits,
                    50 => MidGreyNits,
                    66 => canary,
                    _ => p.Percent * 4,
                };
                return new FineTuneReading { Name = p.Name, RCode = p.Code, GCode = p.Code, BCode = p.Code, X = y * 0.95, Y = y, Z = y * 1.09 };
            }).ToList();
            return Task.FromResult(list);
        }

        public Task<IReadOnlyList<FineTuneColorReading>> ReadColorsAsync(IProgress<int>? progress, CancellationToken cancellationToken)
        {
            Log.Add("colours");
            if (FailColours) throw new InvalidOperationException("meter lost");
            IReadOnlyList<FineTuneColorReading> list = [new FineTuneColorReading { Name = "Red", TargetX = 0.64, TargetY = 0.33, TargetYn = 0.2, X = 1, Y = 1, Z = 1 }];
            return Task.FromResult(list);
        }
    }

    private sealed class Observer : IFineTuneObserver
    {
        public List<string> Events { get; } = [];
        public void Pass(int pass) => Events.Add("pass " + pass);
        public void Step(string key, FineTuneStepState state, string? detail = null) => Events.Add($"{key}:{state}:{detail}");
        public void Note(string text) => Events.Add("note " + text);
        public void Error(string message) => Events.Add("error " + message);
    }

    /// <summary>A fake engine giving each pass the worst grey dE of the list (and colour mean when given).</summary>
    private static Func<FineTuneRequest, CancellationToken, Task<FineTuneResult>> Engine(List<FineTuneRequest> seen, params (double Worst, double? Colour, bool Converged)[] passes) =>
        (request, _) =>
        {
            seen.Add(request);
            var (worst, colour, converged) = passes[request.Pass - 1];
            return Task.FromResult(new FineTuneResult
            {
                Status = "ok",
                Pass = request.Pass,
                WorstDe = worst,
                SelectionScore = worst,
                Converged = converged,
                ColorDe = colour is { } c ? new FineTuneColorDe { Mean = c, Max = c * 2, Patches = 24 } : null,
                File = request.OutputStem + ".icc",
            });
        };

    private static FineTuneFinalizeResult Keep(int pass, List<string> log) { log.Add("finalize"); return new FineTuneFinalizeResult { Status = "ok", File = "Panel-FineTuned.icc", BestPass = pass }; }

    [Fact]
    public async Task A_session_runs_passes_until_it_stalls_then_keeps_and_reapplies_the_best()
    {
        var host = new Host();
        var observer = new Observer();
        var seen = new List<FineTuneRequest>();
        var log = new List<string>();
        var loop = new IccFineTuneLoop(host, observer, "out", tune: Engine(seen, (3, 4, false), (2, 3, false), (1.98, 2.95, false)), finalize: (_, _) => Keep(3, log));

        var result = await loop.RunAsync(Path.Combine("dir", "Panel.icc"), new FineTuneLoopOptions { SessionId = "session-0001" }, CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal("Panel-FineTuned.icc", result.File);
        Assert.Equal([1, 2, 3], result.Passes.Select(p => p.Pass));
        Assert.True(result.Passes[2].Selected);
        // Pass 1 tunes the parent, later passes the session output; damping 0.5 then 0.35.
        Assert.Equal(["Panel.icc", "Panel-FineTuned.icc", "Panel-FineTuned.icc"], seen.Select(r => Path.GetFileName(r.ParentPath)));
        Assert.Equal([0.5, 0.35, 0.35], seen.Select(r => r.Damping));
        Assert.All(seen, r => Assert.Equal("Panel-FineTuned", r.OutputStem));
        Assert.All(seen, r => Assert.Equal("session-0001", r.SessionId));
        Assert.All(seen, r => Assert.Equal(27, r.Readings.Count));
        Assert.All(seen[0].Readings, r => Assert.Equal(1000, r.MaxLuma));
        Assert.Equal("install Panel-FineTuned.icc", host.Log[^1]);
        Assert.Contains("evaluate:Done:No meaningful improvement over the last pass — stopping and keeping the best pass", observer.Events);
        Assert.Equal(["finalize"], log);
    }

    [Fact]
    public async Task Peak_and_grey_probes_are_read_once_before_the_rest_of_the_hdr_ladder()
    {
        var host = new Host();
        var loop = new IccFineTuneLoop(host, new Observer(), "out", tune: Engine([], (0.5, null, true)), finalize: (_, _) => Keep(1, []));
        await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);
        Assert.Equal("grey 100,50,66", host.Log[1]);
        Assert.StartsWith("grey 0,5,10", host.Log[2]);
        Assert.DoesNotContain(",66,", host.Log[2]);
        Assert.DoesNotContain(",50,", host.Log[2]);
        Assert.DoesNotContain(",100", host.Log[2]);
    }

    [Fact]
    public async Task A_large_mismatch_to_the_peak_adjusted_target_stops_before_the_rest_of_the_ladder()
    {
        var host = new Host { CanaryNits = 250 };
        var observer = new Observer();
        var loop = new IccFineTuneLoop(host, observer, "out", tune: Engine([], (1, null, false)), finalize: (_, _) => throw new InvalidOperationException("no session"));

        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("66% grey check read 250", result.Error);
        Assert.Contains("with the measured 1000 cd/m² peak", result.Error);
        Assert.DoesNotContain(host.Log, e => e.StartsWith("grey 0"));
        Assert.Contains(observer.Events, e => e.StartsWith("error The 66% grey check"));
    }

    [Theory]
    [InlineData(92, true)]
    [InlineData(55, false)]
    public async Task A_287_nit_display_uses_rolloff_instead_of_requiring_429_nits(double midGreyNits, bool expected)
    {
        var host = new Host { PeakNits = 287, MidGreyNits = midGreyNits, CanaryNits = 274 };
        var seen = new List<FineTuneRequest>();
        var loop = new IccFineTuneLoop(host, new Observer(), "out",
            tune: Engine(seen, (0.5, null, true)), finalize: (_, _) => Keep(1, []));

        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);

        Assert.Equal(expected, result.Ok);
        if (expected) Assert.Single(seen);
        else Assert.Contains("50% grey check read 55", result.Error);
    }

    [Fact]
    public async Task A_degraded_canary_in_a_later_pass_restores_the_best_checkpoint()
    {
        var host = new Host();
        host.CanaryByPass.Enqueue(430);
        host.CanaryByPass.Enqueue(370);
        var log = new List<string>();
        var loop = new IccFineTuneLoop(host, new Observer(), "out", tune: Engine([], (3, null, false), (2, null, false)), finalize: (_, _) => Keep(1, log));

        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("degraded between passes (66% grey fell from 430 to 370", result.Error);
        Assert.Equal(["finalize"], log);
        Assert.Equal(1, result.Selection?.BestPass);
    }

    [Fact]
    public async Task A_regression_measures_the_recovery_candidate_before_deciding()
    {
        var seen = new List<FineTuneRequest>();
        var loop = new IccFineTuneLoop(new Host(), new Observer(), "out",
            tune: Engine(seen, (2, null, false), (2.5, null, false), (1.5, null, false), (1.49, null, false)), finalize: (_, _) => Keep(3, []));
        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(4, seen.Count);
    }

    [Fact]
    public async Task Sdr_profiles_read_the_whole_ladder_at_once_without_a_canary()
    {
        var host = new Host { CanaryNits = 10 };
        var seen = new List<FineTuneRequest>();
        var loop = new IccFineTuneLoop(host, new Observer(), "out", tune: Engine(seen, (0.4, null, true)), finalize: (_, _) => Keep(1, []));
        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions { Hdr = false, TuneColor = false }, CancellationToken.None);
        Assert.True(result.Ok);
        Assert.StartsWith("grey 66,0,5", host.Log[1]);
        Assert.DoesNotContain("colours", host.Log);
        Assert.All(seen[0].Readings, r => Assert.Null(r.MaxLuma));
    }

    [Fact]
    public async Task A_failed_colour_read_continues_with_grey_only()
    {
        var host = new Host { FailColours = true };
        var seen = new List<FineTuneRequest>();
        var observer = new Observer();
        var loop = new IccFineTuneLoop(host, observer, "out", tune: Engine(seen, (0.5, null, true)), finalize: (_, _) => Keep(1, []));
        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Empty(seen[0].ColorReadings);
        Assert.Contains("color:Done:No colour readings — continuing with grey corrections only", observer.Events);
    }

    [Fact]
    public async Task Cancelling_after_a_measured_pass_restores_the_checkpoint()
    {
        using var cts = new CancellationTokenSource();
        var host = new Host { Cancel = cts, CancelBeforeGrey = call => call == 3 };
        var log = new List<string>();
        var loop = new IccFineTuneLoop(host, new Observer(), "out", tune: Engine([], (3, null, false), (2, null, false)), finalize: (_, _) => Keep(1, log));
        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), cts.Token);
        Assert.True(result.Cancelled);
        Assert.Equal("Fine-tune cancelled", result.Error);
        Assert.Equal(["finalize"], log);
    }

    [Fact]
    public async Task A_refused_profile_file_after_a_measured_pass_restores_the_checkpoint()
    {
        var host = new Host { InstallFault = n => n == 2 ? new UnauthorizedAccessException("access denied") : null };
        var log = new List<string>();
        var loop = new IccFineTuneLoop(host, new Observer(), "out", tune: Engine([], (3, null, false), (2, null, false)), finalize: (_, _) => Keep(1, log));
        var result = await loop.RunAsync("Panel.icc", new FineTuneLoopOptions(), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Equal("access denied", result.Error);
        Assert.Equal(["finalize"], log);
    }

    [Theory]
    [InlineData("Panel.icc", "Panel-FineTuned")]
    [InlineData("Panel-FineTuned-3.icc", "Panel-FineTuned")]
    [InlineData("My Panel (HDR).icc", "My_Panel_(HDR)-FineTuned")]
    public void Session_stems_are_stable_and_valid(string parent, string stem)
    {
        Assert.Equal(stem, IccFineTuneLoop.SessionStem(parent));
        Assert.True(IccFineTune.IsOutputStem(IccFineTuneLoop.SessionStem(parent)));
    }

    [Fact]
    public void The_ladder_uses_10_bit_codes_with_the_canary_first()
    {
        var ladder = IccFineTuneLoop.Ladder();
        Assert.Equal(27, ladder.Count);
        Assert.Equal((66.0, 675), (ladder[0].Percent, ladder[0].Code));
        Assert.Equal(1023, ladder[^1].Code);
        Assert.True(IccFineTune.IsSessionId(IccFineTuneLoop.NewSessionId()));
    }
}
