using System.Text.Json;
using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

public sealed class ProfileReportTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-iccreport-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void Cumulative_counts_patches_at_or_below_each_error()
    {
        var points = IccProfileReport.Cumulative([0.5, 2, 0.5, 1, double.NaN]);
        Assert.Equal([(0.0, 0.0), (0.5, 50.0), (1.0, 75.0), (2.0, 100.0)], points);
        Assert.Empty(IccProfileReport.Cumulative([]));
    }

    [Fact]
    public void Neutral_response_averages_repeats_and_follows_the_target()
    {
        var display = new SimulatedDisplay { Gammas = [2.2, 2.2, 2.2], BlackNits = 0 };
        var chart = SimulatedDisplay.Chart(greySteps: 11, cube: 3);
        chart.Add(new ProfilePatch(1, 1, 1, "White again"));
        var rows = ProfileData.Normalize(display.Read(chart));
        var summary = ProfileData.Summarize(rows);

        var neutral = IccProfileReport.NeutralResponse(rows, summary, hdr: false, "gamma22");
        // Grey ramp 0..100 % in 10 % steps; the cube's greys fall on the same signals.
        Assert.Equal(11, neutral.Count);
        Assert.Equal(0, neutral[0].SignalPercent);
        Assert.Equal(100, neutral[^1].SignalPercent);
        Assert.All(neutral, p => Assert.InRange(p.Nits, p.TargetNits * 0.97 - 0.05, p.TargetNits * 1.03 + 0.05));

        var gamma = IccProfileReport.AverageGamma(neutral, summary.Black.Y);
        Assert.NotNull(gamma);
        Assert.InRange(gamma!.Value, 2.1, 2.3);
    }

    [Fact]
    public void Live_charts_can_use_white_and_grey_before_all_anchors_are_measured()
    {
        var white = new ProfileReading { RCode = 1023, GCode = 1023, BCode = 1023, InputMax = 1023, X = 100, Y = 120, Z = 130 };
        var grey = white with { RCode = 512, GCode = 512, BCode = 512, X = 40, Y = 50, Z = 60 };
        var rows = new[] { white, grey, grey with { Y = 54 } }.Select(r => ProfileData.ToRow(r)!).ToList();

        Assert.Equal(120, ProfileData.ExactAnchor(rows, 1, 1, 1)!.Y);
        Assert.Null(ProfileData.ExactAnchor(rows, 1, 0, 0));
        var neutral = IccProfileReport.MeasuredNeutral(rows).ToArray();
        Assert.Equal(0.500489, neutral[0].Signal, 6);
        Assert.Equal(52, neutral[0].Nits);
        Assert.Equal((1.0, 120.0), neutral[1]);
    }

    [Fact]
    public void Hdr_target_is_absolute_pq_capped_at_the_measured_white()
    {
        var display = new SimulatedDisplay { Pq = true, BlackNits = 0.01 };
        var rows = ProfileData.Normalize(display.Read(SimulatedDisplay.Chart(greySteps: 9, cube: 3), 1023));
        var summary = ProfileData.Summarize(rows);
        var neutral = IccProfileReport.NeutralResponse(rows, summary, hdr: true, "srgb");
        Assert.Equal(summary.White.Y, neutral[^1].TargetNits, 6);
        // 12.5 % signal: PQ code 128 of 1023 is well below the 200 cd/m2 white.
        Assert.Equal(Tpgc.Core.Color.TransferFunctions.PqDecode(128 / 1023.0), neutral[1].TargetNits, 4);
    }

    [Fact]
    public void Sample_interpolates_a_curve()
    {
        var points = IccProfileReport.Sample([0, 0.5, 1], 5);
        Assert.Equal(5, points.Count);
        Assert.Equal((0.25, 0.25), points[1]);
        Assert.Empty(IccProfileReport.Sample([1], 5));
        Assert.Equal("100, 50.5, 0", IccProfileReport.RgbLabel([100, 50.5, 0]));
        Assert.Null(IccProfileReport.Chromaticity(new ProfileRow("black", 0, 0, 0, 255, 0, 0, 0)));
    }

    [Fact]
    public void Load_reads_validation_readings_and_vcgt()
    {
        Directory.CreateDirectory(_folder);
        var library = new IccProfileLibrary(_folder);
        var name = "Desk-SDR-Curves-matrix.icc";
        var curves = new[] { new[] { 0.0, 0.4, 0.9 }, new[] { 0.0, 0.5, 1.0 }, new[] { 0.0, 0.5, 1.0 } };
        var profile = IccFile.Rebuild(IccFileTests.MinimalProfile(), new Dictionary<string, byte[]?> { ["vcgt"] = IccFile.VcgtTag(curves) });
        File.WriteAllBytes(Path.Combine(_folder, name), profile);
        var display = new SimulatedDisplay();
        var readings = display.Read(SimulatedDisplay.Chart(greySteps: 9, cube: 3));
        var saved = new SavedMeasurements
        {
            Profile = name,
            ProfileType = "sdr",
            Readings = readings,
            BuildConfig = new IccBuildConfig { Name = "Desk", TargetTransfer = "gamma24" },
        };
        File.WriteAllText(Path.Combine(_folder, name + ".measurements.json"), JsonSerializer.Serialize(saved, IccValidation.Json));
        var validation = new IccValidation { AverageDe00 = 0.4, RmsDe00 = 0.5, PeakDe00 = 2, Patches = readings.Count };
        File.WriteAllText(Path.Combine(_folder, name + ".validation.json"), validation.ToJson());

        var report = IccProfileReport.Load(library, library.List().Single());
        Assert.Equal("Excellent", report.Validation!.Grade);
        Assert.False(report.Hdr);
        Assert.Equal("gamma24", report.TargetTransfer);
        Assert.Equal(readings.Count, report.Rows.Count);
        Assert.NotNull(report.Summary);
        Assert.Equal(9, report.Neutral.Count);
        Assert.NotNull(report.Vcgt);
        Assert.Equal(0.4, report.Vcgt![0][1], 3);
    }

    [Fact]
    public void Load_without_side_files_leaves_the_parts_empty()
    {
        Directory.CreateDirectory(_folder);
        var library = new IccProfileLibrary(_folder);
        File.WriteAllBytes(Path.Combine(_folder, "Bare-SDR-Curves-matrix.icc"), IccFileTests.MinimalProfile());
        var report = IccProfileReport.Load(library, library.List().Single());
        Assert.Null(report.Validation);
        Assert.Null(report.Measurements);
        Assert.Null(report.Summary);
        Assert.Empty(report.Neutral);
        Assert.Null(report.Vcgt);
    }
}
