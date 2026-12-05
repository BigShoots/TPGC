using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

public class Mhc2ActivePathTests
{
    private static (int R, int G, int B) Codes(ProfilePatch p) => p.Codes(Mhc2ActivePath.InputMax);

    [Fact]
    public void The_active_set_matches_the_display_profiler_layout()
    {
        var steps = Mhc2ActivePath.ActiveSteps();
        // 2+2 sentinels, 32 greys, 27 axis, 6 neutral and 54 shadow Jacobians, plus a flush before every dark row.
        int flushes = steps.Count(s => s.Name.StartsWith("ICC MHC2 Flush ", StringComparison.Ordinal));
        Assert.Equal(4 + 32 + 27 + 6 + 54 + flushes, steps.Count);
        Assert.Equal("ICC MHC2 Flush 1", steps[0].Name);
        Assert.Equal("ICC MHC2 Active Sentinel Pre 102", steps[1].Name);
        Assert.Equal("ICC MHC2 Active Sentinel Post 153", steps[^1].Name);
        // Every dark row (largest code <= 160) has a flush right before it.
        for (int i = 0; i < steps.Count; i++)
        {
            var (r, g, b) = Codes(steps[i]);
            if (Math.Max(r, Math.Max(g, b)) <= 160 && !steps[i].Name.Contains("Flush")) Assert.StartsWith("ICC MHC2 Flush ", steps[i - 1].Name);
        }
        Assert.Contains(steps, s => s.Name == "ICC Neutral Jacobian 0767 B-" && Codes(s) == (767, 767, 755));
        Assert.Contains(steps, s => s.Name == "ICC MHC2 Shadow Jacobian 665 G+" && Codes(s) == (665, 669, 665));
        Assert.Contains(steps, s => s.Name == "ICC MHC2 Active Axis R 1023" && Codes(s) == (1023, 0, 0));
        Assert.All(steps, s => Assert.True(Mhc2ActivePath.IsMhc2ReadingName(s.Name)));
    }

    [Fact]
    public void The_base_peak_sweep_brackets_the_shoulder_centre()
    {
        var peaks = Mhc2ActivePath.BasePeakCandidateSteps();
        Assert.Equal(14, peaks.Count);
        Assert.Equal((768, 776, 816), Codes(peaks[0]));
        Assert.Equal((752, 776, 816), Codes(peaks[1]));
        Assert.Equal((760, 768, 824), Codes(peaks[^1]));
        Assert.Equal(Mhc2ActivePath.ActiveSteps().Count + 14, Mhc2ActivePath.BaseTailSteps().Count);
    }

    [Fact]
    public void Curve_feedback_names_follow_the_variant()
    {
        var baseSteps = Mhc2ActivePath.CurveFeedbackSteps(Mhc2ActivePath.MhcCurveLabel, "", includePeak: true);
        Assert.Contains(baseSteps, s => s.Name == "ICC MHC2 Curve Feedback Base 102");
        Assert.Equal("ICC MHC2 Final Feedback Base", baseSteps[^1].Name);
        var red = Mhc2ActivePath.CurveFeedbackSteps(Mhc2ActivePath.ClutCurveLabel, "R", includePeak: true);
        Assert.Contains(red, s => s.Name == "ICC cLUT Curve Feedback R+ 716");
        Assert.Equal("ICC MHC2 Final Feedback R+", red[^1].Name);
        var minus = Mhc2ActivePath.CurveFeedbackSteps(Mhc2ActivePath.MhcCurveLabel, "G-", includePeak: false);
        Assert.Contains(minus, s => s.Name == "ICC MHC2 Curve Feedback G- 563");
        Assert.DoesNotContain(minus, s => s.Name.StartsWith("ICC MHC2 Final", StringComparison.Ordinal));
        Assert.Equal(2, minus.Count(s => s.Name.Contains("Flush")));
    }

    private static ProfileReading Read(string name, int r, int g, int b, double x, double y, double z) =>
        new() { Name = name, RCode = r, GCode = g, BCode = b, InputMax = 1023, X = x, Y = y, Z = z };

    [Fact]
    public void Peak_refines_move_towards_d65()
    {
        // A reddish centre: more red lowers x, so the refine should cut red.
        var readings = new List<ProfileReading>
        {
            Read("ICC MHC2 Peak Candidate", 768, 776, 816, 100, 100, 100),
            Read("ICC MHC2 Peak Candidate R-", 764, 776, 816, 98, 99, 100),
            Read("ICC MHC2 Peak Candidate R+", 772, 776, 816, 102, 101, 100),
            Read("ICC MHC2 Peak Candidate G-", 768, 772, 816, 99.5, 98, 99.8),
            Read("ICC MHC2 Peak Candidate G+", 768, 780, 816, 100.5, 102, 100.2),
            Read("ICC MHC2 Peak Candidate B-", 768, 776, 812, 99.8, 99.9, 97),
            Read("ICC MHC2 Peak Candidate B+", 768, 776, 820, 100.2, 100.1, 103),
        };
        var refine = Mhc2ActivePath.PeakRefineSteps(readings);
        Assert.Equal(7, refine.Count);
        var (r, g, b) = Codes(refine[0]);
        Assert.True(b > 816, "blue should rise towards D65");
        Assert.Equal((r - 1, g, b), Codes(refine[1]));
    }

    [Fact]
    public void Missing_candidates_are_refused() =>
        Assert.Throws<IccProfileException>(() => Mhc2ActivePath.PeakRefineSteps([Read("ICC MHC2 Peak Candidate", 1, 1, 1, 1, 1, 1)]));

    [Fact]
    public void Sentinel_drift_beyond_15_percent_is_refused()
    {
        var ok = new List<ProfileReading>
        {
            Read("ICC MHC2 Active Sentinel Pre 102", 102, 102, 102, 1, 1.0, 1),
            Read("ICC MHC2 Active Sentinel Post 102", 102, 102, 102, 1, 1.1, 1),
            Read("ICC MHC2 Active Sentinel Pre 153", 153, 153, 153, 1, 3.0, 1),
            Read("ICC MHC2 Active Sentinel Post 153", 153, 153, 153, 1, 3.2, 1),
        };
        Mhc2ActivePath.VerifySentinelDrift(ok);
        ok[3] = ok[3] with { Y = 4 };
        var error = Assert.Throws<IccProfileException>(() => Mhc2ActivePath.VerifySentinelDrift(ok));
        Assert.Contains("code 153 moved from Y 3.0000 to 4.0000", error.Message);
    }

    [Fact]
    public void Feedback_completeness_checks_both_labels()
    {
        var rows = new List<ProfileReading>();
        foreach (var label in new[] { Mhc2ActivePath.MhcCurveLabel, Mhc2ActivePath.ClutCurveLabel })
            foreach (var variant in new[] { "Base", "R+", "G+", "B+" })
                foreach (var code in Mhc2ActivePath.FeedbackCodes(label))
                    rows.Add(Read($"{label} {variant} {code}", code, code, code, 1, 1, 1));
        foreach (var v in new[] { "Base", "R+", "G+", "B+" }) rows.Add(Read("ICC MHC2 Final Feedback " + v, 1023, 1023, 1023, 1, 1, 1));
        Assert.True(Mhc2ActivePath.HasPositiveCurveFeedback(rows));
        Assert.False(Mhc2ActivePath.HasCompleteCurveFeedback(rows));
        // A chart reading splits by name: active-path rows go to the MHC2 fit, the rest to the profile.
        var split = Mhc2ActivePath.Split([Read("ICC MHC2 Active Grey 0512", 512, 512, 512, 1, 1, 1), Read("ICC Neutral Jacobian 0767 B-", 767, 767, 755, 1, 1, 1), Read("ICC Optimized 1", 1, 1, 1, 1, 1, 1)]);
        Assert.Single(split.Profile);
        Assert.Equal(2, split.Mhc2.Count);
        Assert.Empty(Mhc2ActivePath.ActivePathReadings(rows));
    }
}
