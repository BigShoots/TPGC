using System.Text;
using Tpgc.Meters.Corrections;

namespace Tpgc.Meters.Tests.Corrections;

/// <summary>Runs the real ccxxmake on files TPGC writes, where the tools are installed.</summary>
public sealed class CcxxmakeIntegrationTests : IDisposable
{
    private readonly string _folder = CorrectionTestData.NewFolder();

    public void Dispose() => CorrectionStore.TryDeleteFolder(_folder);

    private static ArgyllToolRunner Tools() => new(new ArgyllLocator(CorrectionTestData.ArgyllFolder()));

    [ArgyllFact]
    public async Task Ccmx_from_two_readings_recovers_the_matrix()
    {
        // The colorimeter reads XYZ through a known distortion; the matrix must undo it.
        double[,] distortion = { { 0.95, 0.03, 0.0 }, { 0.02, 1.04, 0.01 }, { 0.0, -0.02, 0.9 } };
        double[][] reference =
        [
            [41.24, 21.26, 1.93],
            [35.76, 71.52, 11.92],
            [18.05, 7.22, 95.05],
            [95.05, 100.0, 108.9],
        ];
        PatchReading[] referenceReadings = reference.Select(v => new PatchReading(v[0], v[1], v[2])).ToArray();
        PatchReading[] targetReadings = reference.Select(v => new PatchReading(
            distortion[0, 0] * v[0] + distortion[0, 1] * v[1] + distortion[0, 2] * v[2],
            distortion[1, 0] * v[0] + distortion[1, 1] * v[1] + distortion[1, 2] * v[2],
            distortion[2, 0] * v[0] + distortion[2, 1] * v[1] + distortion[2, 2] * v[2])).ToArray();

        var creator = new CorrectionCreator(Tools());
        string text = await creator.CreateCcmxAsync("Test TV", "oled_generic",
            new CreationInstrument("X-Rite i1 Pro 2", true), referenceReadings,
            new CreationInstrument("X-Rite i1 DisplayPro, ColorMunki Display", false, "l"), targetReadings);

        MatrixCorrection ccmx = MatrixCorrection.Parse(text);
        Assert.Equal("X-Rite i1 Pro 2", ccmx.Reference);
        Assert.Equal("X-Rite i1 DisplayPro, ColorMunki Display", ccmx.Instrument);
        // Applying the matrix to the colorimeter's white gives the reference white.
        PatchReading white = targetReadings[3];
        double y = ccmx.Matrix[1][0] * white.X + ccmx.Matrix[1][1] * white.Y + ccmx.Matrix[1][2] * white.Z;
        Assert.Equal(100.0, y, 0);
        double x = ccmx.Matrix[0][0] * white.X + ccmx.Matrix[0][1] * white.Y + ccmx.Matrix[0][2] * white.Z;
        Assert.Equal(95.05, x, 0);
    }

    [ArgyllFact]
    public async Task Ccss_from_spectral_readings_has_one_set_per_patch()
    {
        (double[] nm, List<double[]> sets) = CorrectionTestData.Rgbw(10);
        PatchReading[] readings = sets.Select((s, i) => new PatchReading(1, 1, 1, new MeasuredSpectrum(380, 780, s))).ToArray();

        string text = await new CorrectionCreator(Tools()).CreateCcssAsync("Measured panel", "oled_generic", new CreationInstrument("X-Rite i1 Pro 2", true), readings);

        SpectralCorrection ccss = SpectralCorrection.Parse(text);
        Assert.Equal(4, ccss.Samples.Count);
        Assert.Equal(nm.Length, ccss.Bands);
        Assert.Equal(630, ccss.Samples[0].PeakNm);
        Assert.Equal("Measured panel", ccss.Display);
        Assert.Equal("X-Rite i1 Pro 2", ccss.Reference);
        Assert.Equal("NO", ccss.DisplayTypeRefresh);
    }

    [ArgyllFact]
    public async Task Ti3_import_converts_through_ccxxmake()
    {
        (double[] _, List<double[]> sets) = CorrectionTestData.Rgbw(10);
        PatchReading[] readings = sets.Select(s => new PatchReading(1, 1, 1, new MeasuredSpectrum(380, 780, s))).ToArray();
        string ti3 = new CorrectionCreator(Tools()).WriteTi3(readings, new CreationInstrument("X-Rite i1 Pro 2", true), includeSpectrum: true, refresh: false);
        var store = new CorrectionStore(_folder, Tools());

        ImportResult result = await store.ImportAsync(Encoding.UTF8.GetBytes(ti3), "panel.ti3", "From ti3", "lcd_wled");

        Assert.Equal("TI3 converted to CCSS", result.Message);
        Assert.Equal(4, SpectralCorrection.Load(store.PathOf(result.FileName)).Samples.Count);
    }
}
