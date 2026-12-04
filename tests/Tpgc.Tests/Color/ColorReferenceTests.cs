using Tpgc.Core.Patterns;
using Tpgc.Core.Color;

namespace Tpgc.Tests.Color;

/// <summary>Checks against published reference values and basic identities.</summary>
public class ColorReferenceTests
{
    // Pairs from the CIEDE2000 test data of Sharma, Wu and Dalal (2005).
    public static TheoryData<double, double, double, double, double, double, double> SharmaPairs => new()
    {
        { 50.0000, 2.6772, -79.7751, 50.0000, 0.0000, -82.7485, 2.0425 },
        { 50.0000, 3.1571, -77.2803, 50.0000, 0.0000, -82.7485, 2.8615 },
        { 50.0000, 2.8361, -74.0200, 50.0000, 0.0000, -82.7485, 3.4412 },
        { 50.0000, -1.3802, -84.2814, 50.0000, 0.0000, -82.7485, 1.0000 },
        { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0009, 7.1792 },
        { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0010, 7.1792 },
        { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0011, 7.2195 },
        { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0012, 7.2195 },
        { 50.0000, 2.5000, 0.0000, 73.0000, 25.0000, -18.0000, 27.1492 },
        { 50.0000, 2.5000, 0.0000, 61.0000, -5.0000, 29.0000, 22.8977 },
        { 60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644 },
        { 2.0776, 0.0795, -1.1350, 0.9033, -0.0636, -0.5514, 0.9082 },
    };

    [Theory]
    [MemberData(nameof(SharmaPairs))]
    public void DeltaE2000_matches_published_pairs(double l1, double a1, double b1, double l2, double a2, double b2, double expected)
    {
        var p = new CieLab(l1, a1, b1);
        var q = new CieLab(l2, a2, b2);
        Assert.Equal(expected, ColorDifference.DeltaE2000(p, q), 4);
        Assert.Equal(expected, ColorDifference.DeltaE2000(q, p), 4);
    }

    [Fact]
    public void Pq_reference_points()
    {
        Assert.Equal(0.508078, TransferFunctions.PqEncode(100), 6);
        Assert.Equal(0.751827, TransferFunctions.PqEncode(1000), 6);
        Assert.Equal(1.0, TransferFunctions.PqEncode(10000), 12);
        Assert.Equal(0.0, TransferFunctions.PqEncode(0));
        foreach (double nits in new[] { 0.01, 1, 48, 100, 600, 4000, 10000 })
            Assert.Equal(nits, TransferFunctions.PqDecode(TransferFunctions.PqEncode(nits)), 8);
    }

    [Fact]
    public void Pq_code_helpers()
    {
        Assert.Equal(new CodeRange(10, SignalRange.Limited, 64, 940, 1023), CodeRange.For(10, SignalRange.Limited));
        Assert.Equal(new CodeRange(12, SignalRange.Limited, 256, 3760, 4095), CodeRange.For(12, SignalRange.Limited));
        Assert.Equal(new CodeRange(8, SignalRange.Full, 0, 255, 255), CodeRange.For(8, SignalRange.Full));
        Assert.Equal(520, CodeValues.NitsToPqCode(100, 10, SignalRange.Full));
        Assert.Equal(509, CodeValues.NitsToPqCode(100, 10, SignalRange.Limited));
        Assert.Equal(940, CodeValues.NitsToPqCode(10000, 10, SignalRange.Limited));
        Assert.Equal(10000, CodeValues.PqCodeToNits(3760, 12, SignalRange.Limited), 9);
        Assert.Equal(0, CodeValues.PqCodeToNits(64, 10, SignalRange.Limited));
        Assert.InRange(CodeValues.PqCodeToNits(520, 10, SignalRange.Full), 99, 101);
        Assert.Throws<ArgumentOutOfRangeException>(() => CodeRange.For(9, SignalRange.Full));
    }

    [Fact]
    public void Transfer_round_trips()
    {
        foreach (double v in new[] { 0.0, 0.01, 0.05, 0.2, 0.5, 0.9, 1.0 })
        {
            Assert.Equal(v, TransferFunctions.SrgbEncode(TransferFunctions.SrgbDecode(v)), 12);
            Assert.Equal(v, TransferFunctions.GammaEncode(TransferFunctions.GammaDecode(v, 2.2), 2.2), 12);
            Assert.Equal(v, TransferFunctions.Bt1886Encode(TransferFunctions.Bt1886Decode(v, 120, 0.05), 120, 0.05), 12);
            Assert.Equal(v, TransferFunctions.HlgOetf(TransferFunctions.HlgInverseOetf(v)), 7);
            Assert.Equal(v, TransferFunctions.HlgInverseEotf(TransferFunctions.HlgEotf(v, 0.01, 1000), 0.01, 1000), 7);
        }
        Assert.Equal(0.05, TransferFunctions.Bt1886Decode(0, 120, 0.05), 12);
        Assert.Equal(120, TransferFunctions.Bt1886Decode(1, 120, 0.05), 10);
        Assert.Equal(100 * Math.Pow(0.5, 2.4), TransferFunctions.Bt1886Decode(0.5, 100, 0), 12);
        Assert.Equal(0.5, TransferFunctions.HlgOetf(1.0 / 12.0), 12);
        Assert.Equal(1.0, TransferFunctions.HlgOetf(1.0), 6);
        Assert.Equal(1.2, TransferFunctions.HlgSystemGamma(1000), 12);
        Assert.Equal(1000, TransferFunctions.HlgEotf(1, 0, 1000), 3);
        // A neutral triplet lands on the greyscale curve.
        var grey = TransferFunctions.HlgRgbEotf(new LinearRgb(0.6, 0.6, 0.6), 0.02, 800);
        Assert.Equal(TransferFunctions.HlgEotf(0.6, 0.02, 800), 0.2627 * grey.R + 0.6780 * grey.G + 0.0593 * grey.B, 9);
    }

    [Fact]
    public void Cie_conversions_round_trip()
    {
        var white = Illuminants.D65.ToUnitXyz();
        Assert.Equal(0.3127 / 0.3290, white.X, 14);
        Assert.Equal((1 - 0.3127 - 0.3290) / 0.3290, white.Z, 14);
        var lab = white.ToLab(white);
        Assert.Equal(100, lab.L, 10);
        Assert.Equal(0, lab.A, 10);
        Assert.Equal(0, lab.B, 10);

        var xyz = new CieXyz(0.31, 0.42, 0.17);
        var back = xyz.ToLab(white).ToXyz(white);
        Assert.Equal(xyz.X, back.X, 12); Assert.Equal(xyz.Y, back.Y, 12); Assert.Equal(xyz.Z, back.Z, 12);
        var lch = xyz.ToLab(white).ToLch();
        var lab2 = lch.ToLab();
        Assert.Equal(xyz.ToLab(white).A, lab2.A, 12); Assert.Equal(xyz.ToLab(white).B, lab2.B, 12);
        Assert.InRange(lch.H, 0, 360);

        var xyY = xyz.ToXyY();
        var fromXyY = xyY.ToXyz();
        Assert.Equal(xyz.X, fromXyY.X, 12); Assert.Equal(xyz.Z, fromXyY.Z, 12);
        Assert.Equal(default, new CieXyz(0, 0, 0).ToChromaticity());

        // u'v' of D65 is (0.1978, 0.4683).
        var uv = white.ToUv();
        Assert.Equal(0.1978, uv.U, 4); Assert.Equal(0.4683, uv.V, 4);
        var viaXy = Illuminants.D65.ToUv();
        Assert.Equal(uv.U, viaXy.U, 12); Assert.Equal(uv.V, viaXy.V, 12);
        var xy = uv.ToChromaticity();
        Assert.Equal(0.3127, xy.X, 12); Assert.Equal(0.3290, xy.Y, 12);

        Assert.Equal(Illuminants.D65FallbackXyz, new Chromaticity(0.7, 0.4).ToUnitXyzOrD65());
        Assert.Throws<ArgumentException>(() => xyz.ToLab(new CieXyz(1, 0, 1)));
    }

    [Fact]
    public void Colour_spaces_have_expected_matrices()
    {
        // Luminance coefficients of BT.709 and BT.2020.
        var m709 = RgbColorSpace.Bt709.DerivedRgbToXyz;
        Assert.Equal(0.2126, m709.M10, 4); Assert.Equal(0.7152, m709.M11, 4); Assert.Equal(0.0722, m709.M12, 4);
        var m2020 = RgbColorSpace.Bt2020.DerivedRgbToXyz;
        Assert.Equal(0.2627, m2020.M10, 4); Assert.Equal(0.6780, m2020.M11, 4); Assert.Equal(0.0593, m2020.M12, 4);

        foreach (var space in RgbColorSpace.Standard)
        {
            // White maps to the white point and primaries to their chromaticities.
            var derived = space.WithDerivedMatrices();
            var w = derived.ToXyz(new LinearRgb(1, 1, 1));
            Assert.Equal(space.WhiteXyz.X, w.X, 12); Assert.Equal(1, w.Y, 12); Assert.Equal(space.WhiteXyz.Z, w.Z, 12);
            var red = derived.ToXyz(new LinearRgb(1, 0, 0)).ToChromaticity();
            Assert.Equal(space.Red.X, red.X, 12); Assert.Equal(space.Red.Y, red.Y, 12);
            // The tabulated matrices invert each other to their printed precision.
            var product = space.RgbToXyz * space.XyzToRgb;
            double[] p = product.ToArray(), id = Matrix3.Identity.ToArray();
            for (int i = 0; i < 9; i++) Assert.Equal(id[i], p[i], 5);
            var rgb = space.FromXyz(space.ToXyz(new LinearRgb(0.2, 0.5, 0.7)));
            Assert.Equal(0.2, rgb.R, 6); Assert.Equal(0.5, rgb.G, 6); Assert.Equal(0.7, rgb.B, 6);
            Assert.Same(space, RgbColorSpace.FromKey(space.Key.ToUpperInvariant()));
        }
        Assert.Same(RgbColorSpace.P3D65, RgbColorSpace.DisplayP3);
        Assert.Same(RgbColorSpace.Bt709, RgbColorSpace.Srgb);
        Assert.Null(RgbColorSpace.FromKey("nope"));
        Assert.True(RgbColorSpace.Bt2020.IsD65);
        Assert.False(RgbColorSpace.P3Dci.IsD65);
        // Collinear primaries.
        var line = new Chromaticity(0.3, 0.3);
        Assert.Null(RgbColorSpace.DeriveRgbToXyz(line, line, line, Illuminants.D65));
        Assert.NotNull(RgbColorSpace.DeriveRgbToXyz(line, line, line, Illuminants.D65, unitScaleWhenSingular: true));
        Assert.Null(new Matrix3(1, 2, 3, 2, 4, 6, 0, 0, 1).Inverse());
    }

    [Fact]
    public void Bradford_maps_white_to_white()
    {
        var d65 = Illuminants.D65.ToUnitXyz();
        var d50 = Illuminants.D50.ToUnitXyz();
        var adapted = ChromaticAdaptation.Adapt(d65, Illuminants.D65, Illuminants.D50);
        Assert.Equal(d50.X, adapted.X, 5); Assert.Equal(d50.Y, adapted.Y, 5); Assert.Equal(d50.Z, adapted.Z, 5);
        var m = ChromaticAdaptation.AdaptationMatrix(d65, d50)!.Value;
        var v = m.Transform(0.3, 0.4, 0.2);
        var direct = ChromaticAdaptation.Adapt(new CieXyz(0.3, 0.4, 0.2), Illuminants.D65, Illuminants.D50);
        Assert.Equal(direct.X, v.A, 12); Assert.Equal(direct.Y, v.B, 12); Assert.Equal(direct.Z, v.C, 12);
        Assert.Equal(d65, ChromaticAdaptation.Adapt(d65, Illuminants.D65, Illuminants.D65));
        Assert.Null(ChromaticAdaptation.AdaptationMatrix(default, d50));
    }

    [Fact]
    public void Cct_of_standard_whites()
    {
        Assert.InRange(ColorTemperature.McCamy(Illuminants.D65)!.Value, 6495, 6515);
        Assert.InRange(ColorTemperature.McCamy(Illuminants.D50)!.Value, 4990, 5010);
        Assert.Equal(6505, ColorTemperature.McCamyRounded(Illuminants.D65.ToXyz(100)));
        Assert.Equal(0, ColorTemperature.McCamyRounded(default));
        Assert.Null(ColorTemperature.McCamy(0.3, 0));
        Assert.Null(ColorTemperature.McCamy(double.NaN, 0.3));
    }

    [Fact]
    public void Differences_are_zero_for_identical_colours()
    {
        var xyz = new CieXyz(40, 50, 30);
        var lab = new CieLab(52, 13, -20);
        Assert.Equal(0, ColorDifference.DeltaEItp(xyz, xyz));
        Assert.Equal(0, ColorDifference.DeltaUv(xyz, xyz));
        Assert.Equal(0, ColorDifference.DeltaE76(lab, lab));
        Assert.Equal(0, ColorDifference.DeltaE94(lab, lab));
        Assert.Equal(0, ColorDifference.DeltaE2000(lab, lab));
        Assert.Equal(0, ColorDifference.DeltaECmc(lab, lab));
        // One ITP unit per 1/720 of the PQ signal on a neutral.
        double y1 = TransferFunctions.PqDecode(0.5), y2 = TransferFunctions.PqDecode(0.5 + 1.0 / 720);
        var w = Illuminants.D65.ToUnitXyz();
        Assert.Equal(1.0, ColorDifference.DeltaEItp(w.Scale(y1), w.Scale(y2)), 3);
        Assert.Equal(0.0, ColorDifference.DeltaEItpChromaOnly(w.Scale(y1), w.Scale(y2)), 3);
    }

    [Fact]
    public void Expected_xyz_follows_the_target_curve()
    {
        CalibrationTargetContext Chart(SignalMode mode, TargetGamma gamma, double? peak = null) =>
            CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, Mode = mode, Gamma = gamma, SignalPeakNits = peak })!;

        // SDR neutral: white point at the greyscale target.
        var sdr = Chart(SignalMode.Sdr, TargetGamma.Bt1886);
        var grey = sdr.ExpectedXyz(new LinearRgb(0.5, 0.5, 0.5), RgbColorSpace.Bt709, 120, 0.05)!.Value;
        Assert.Equal(TransferFunctions.Bt1886Decode(0.5, 120, 0.05), grey.Y, 12);
        Assert.Equal(0.3127, grey.ToChromaticity().X, 10);
        Assert.Equal(0.3290, grey.ToChromaticity().Y, 10);

        // SDR primary at full drive sits on the gamut corner at its share of white.
        var power = Chart(SignalMode.Sdr, TargetGamma.Gamma22);
        var red = power.ExpectedXyz(new LinearRgb(1, 0, 0), RgbColorSpace.Bt709, 100, 0.05)!.Value;
        Assert.Equal(21.26729, red.Y, 4);
        Assert.Equal(0.64, red.ToChromaticity().X, 4);
        Assert.Equal(0.33, red.ToChromaticity().Y, 4);
        var mix = power.ExpectedXyz(new LinearRgb(0.5, 0.25, 0.75), RgbColorSpace.Bt709, 100)!.Value;
        var manual = RgbColorSpace.Bt709.ToXyz(new LinearRgb(100 * Math.Pow(0.5, 2.2), 100 * Math.Pow(0.25, 2.2), 100 * Math.Pow(0.75, 2.2)));
        Assert.Equal(manual.X, mix.X, 10); Assert.Equal(manual.Y, mix.Y, 10); Assert.Equal(manual.Z, mix.Z, 10);

        // BT.1886 bends each channel into black, so an idle channel carries the black level.
        var lifted = sdr.ExpectedXyz(new LinearRgb(1, 0, 0), RgbColorSpace.Bt709, 100, 0.1)!.Value;
        var manualLift = RgbColorSpace.Bt709.ToXyz(new LinearRgb(100, 0.1, 0.1));
        Assert.Equal(manualLift.Y, lifted.Y, 9);

        // PQ: absolute per channel in the container, limited to the target white.
        var pq = Chart(SignalMode.Hdr10, TargetGamma.St2084);
        var green = pq.ExpectedXyz(new LinearRgb(0, TransferFunctions.PqEncode(200), 0), RgbColorSpace.Bt2020, 1000)!.Value;
        Assert.Equal(200 * 0.6779980715, green.Y, 6);
        Assert.Equal(0.170, green.ToChromaticity().X, 4);
        var clipped = pq.ExpectedXyz(new LinearRgb(1, 1, 1), RgbColorSpace.Bt2020, 650)!.Value;
        Assert.Equal(650, clipped.Y, 9);
        Assert.Equal(0.02, pq.ChartTargetLuminance(0, 650, 0.02)!.Value, 12);
        // With a mastering peak above the target the roll-off stays below the hard clip.
        double rolled = pq.ChartTargetLuminance(TransferFunctions.PqEncode(600), 650, 0, 1000)!.Value;
        Assert.InRange(rolled, 400, 599.999);
        Assert.Equal(TransferFunctions.Bt2390ToneMap(600, 1000, 650), rolled, 12);

        // HLG: OOTF on the triplet in BT.2020, peak scaled to the target white.
        var hlg = Chart(SignalMode.Hlg, TargetGamma.Hlg, 1000);
        var hlgColour = hlg.ExpectedXyz(new LinearRgb(0.7, 0.3, 0.2), RgbColorSpace.Bt2020, 500)!.Value;
        var display = TransferFunctions.HlgRgbEotf(new LinearRgb(0.7, 0.3, 0.2), 0, 1000);
        var manualHlg = RgbColorSpace.Bt2020.ToXyz(new LinearRgb(display.R / 2, display.G / 2, display.B / 2));
        Assert.Equal(manualHlg.X, hlgColour.X, 9); Assert.Equal(manualHlg.Y, hlgColour.Y, 9); Assert.Equal(manualHlg.Z, hlgColour.Z, 9);
        Assert.Equal(TransferFunctions.HlgEotf(0.5, 0, 1000), hlg.ChartTargetLuminance(0.5, 1000)!.Value, 9);

        // Other callers have no chart target.
        var oneD = CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Autocal1D })!;
        Assert.Null(oneD.ExpectedXyz(new LinearRgb(1, 1, 1), RgbColorSpace.Bt709, 100));
        Assert.Null(oneD.ChartTargetLuminance(0.5, 100));
        Assert.Null(oneD.TargetRelativeLuminance(0.5, 100, 0));
        Assert.Null(sdr.TargetLuminance(50, 100));
    }

    [Fact]
    public void Context_rejects_out_of_range_input()
    {
        Assert.Null(CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, SdrSignalPeak = 0.5 }));
        Assert.Null(CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, SignalPeakNits = 20000 }));
        Assert.Null(CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, WhiteNits = -1 }));
        Assert.Null(CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, DvMapMode = DvMapMode.Absolute }));
        Assert.Null(CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, DvInterface = DvInterface.LowLatency }));
        Assert.Equal(SignalMode.Hdr10, CalibrationTargetContext.ParseSignalMode("HDR"));
        Assert.Equal(TargetGamma.St2084, CalibrationTargetContext.ParseTargetGamma("pq"));
        Assert.Equal(TargetGamma.Bt1886, CalibrationTargetContext.ParseTargetGamma("1886"));
        Assert.Null(CalibrationTargetContext.ParseTargetGamma("2.6"));
        Assert.Null(CalibrationTargetContext.ParseSignalMode("3d"));
        var chart = CalibrationTargetContext.Create(new CalibrationTargetRequest { Caller = TargetCaller.Chart, Mode = SignalMode.Hdr10, TargetGamut = "P3D65" })!;
        Assert.Equal(1000, chart.SignalPeakNits);
        Assert.Equal("p3d65", chart.TargetGamut);
    }

    [Fact]
    public void Balance_is_neutral_on_target()
    {
        var gamut = RgbColorSpace.Bt709;
        var white = gamut.WhiteXyz.Scale(100);
        var patch = gamut.WhiteXyz.Scale(18);
        foreach (var reference in new[] { BalanceReference.ChromaOnly, BalanceReference.TargetCurve })
        {
            var b = RgbBalance.Lstar(patch, white, 18, 100, reference, gamut, shadowGain: RgbBalance.ShadowGain(40));
            Assert.Equal(100, b.R, 9); Assert.Equal(100, b.G, 9); Assert.Equal(100, b.B, 9);
            var u = RgbBalance.UnitLuminance(patch, white, 18, reference, gamut);
            Assert.InRange(u.R, 99.9, 100.1); Assert.InRange(u.G, 99.9, 100.1); Assert.InRange(u.B, 99.9, 100.1);
        }
        // Too bright by 10 %: invisible chroma-only, all channels high against the curve.
        var bright = patch.Scale(1.1);
        var chroma = RgbBalance.Lstar(bright, white, 18, 100, BalanceReference.ChromaOnly, gamut);
        Assert.Equal(100, chroma.R, 9);
        var curve = RgbBalance.Lstar(bright, white, 18, 100, BalanceReference.TargetCurve, gamut);
        Assert.True(curve.R > 100 && curve.G > 100 && curve.B > 100);
        Assert.False(RgbBalance.Lstar(default, white, 18, 100, BalanceReference.ChromaOnly, gamut).HasChroma);
        Assert.False(RgbBalance.UnitLuminance(patch, default, 18, BalanceReference.ChromaOnly, gamut).HasChroma);

        var redTarget = gamut.ToXyz(new LinearRgb(60, 0, 0));
        var onTarget = RgbBalance.ColorPatch(redTarget, redTarget, white, null, gamut, includeLuminance: true);
        Assert.Equal(100, onTarget.R, 9); Assert.Equal(100, onTarget.G, 9); Assert.Equal(100, onTarget.B, 9);
        Assert.False(RgbBalance.ColorPatch(redTarget, default, white, null, gamut, true).HasChroma);
        Assert.Equal(20, RgbBalance.ShadowGain(0));
        Assert.Equal(1, RgbBalance.ShadowGain(100));
    }
}
