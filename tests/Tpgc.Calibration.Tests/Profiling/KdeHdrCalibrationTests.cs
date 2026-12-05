using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

/// <summary>The KDE HDR calibration curves, without ArgyllCMS.</summary>
public sealed class KdeHdrCalibrationTests
{
    private static List<Mhc2Row> Rows(SimulatedDisplay display) =>
        ProfileData.Normalize(display.Read(SimulatedDisplay.Chart(33, 5), 1023), 0, 1023).Select(Mhc2Row.From).ToList();

    [Fact]
    public void A_pq_tracking_panel_gets_a_white_point_trim()
    {
        var rows = Rows(new SimulatedDisplay { Pq = true, PqTracking = true, WhiteNits = 1000 });
        var summary = WindowsHdrMhc2.Summarize(rows);
        var (mhc2, calibration, degenerate) = IccProfileBuilder.KdeHdrCalibration(summary, rows);
        Assert.False(degenerate);
        Assert.Equal(3, calibration.Length);
        Assert.All(calibration, curve => Assert.Equal(WindowsHdrMhc2.VcgtEntries, curve.Length));
        Assert.InRange(WindowsHdrMhc2.TrimDeviation(calibration), 0.001, 0.08);
        // The panel's white is cool: blue is trimmed below red at mid grey, and the peak is held below full drive.
        Assert.True(calibration[2][512] < calibration[0][512]);
        Assert.True(calibration[2][^1] < 1.0);
        Assert.Equal(WindowsHdrMhc2.VcgtFromMhc2(mhc2.Matrix, mhc2.Luts, WindowsHdrMhc2.WireMatrix(hdr: true)), calibration);
        Assert.InRange(mhc2.CalibratedPeak, 0.75 * summary.White.Xyz[1], summary.White.Xyz[1]);
    }

    [Fact]
    public void A_response_that_inverts_into_a_re_encoding_falls_back_to_identity()
    {
        // This panel reaches its white only at the top of the PQ range, so the inverse is no trim.
        var rows = Rows(new SimulatedDisplay { Pq = true, WhiteNits = 1000 });
        var summary = WindowsHdrMhc2.Summarize(rows);
        var (mhc2, calibration, degenerate) = IccProfileBuilder.KdeHdrCalibration(summary, rows);
        Assert.True(degenerate);
        Assert.InRange(WindowsHdrMhc2.TrimDeviation(calibration), 0, 0.001);
        Assert.All(mhc2.Luts, lut => Assert.Equal(WindowsHdrMhc2.HdrLutEntries, lut.Length));
        Assert.All(mhc2.Luts, lut => Assert.Equal(0.5, lut[lut.Length / 2], 3));

        // A composed build keeps those identity curves rather than refining them.
        var composed = IccProfileBuilder.KdeHdrComposedCalibration([], rows, summary, mhc2, calibration, degenerate);
        Assert.Equal(calibration, composed);
    }
}
