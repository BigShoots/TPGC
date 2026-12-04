using Tpgc.Core.Patterns;
using Tpgc.Core.Color;

namespace Tpgc.Tests.Color;

/// <summary>
/// Compares the colour library with values produced by running the specification's Perl modules
/// (<see cref="PerlVectors"/>) and browser JavaScript (<see cref="JsVectors"/>).
/// </summary>
public class ColorSpecTests
{
    internal static void Close(double expected, double? actual, string what, double rel = 1e-11, double abs = 1e-11)
    {
        if (double.IsNaN(expected))
        {
            Assert.True(actual is null || double.IsNaN(actual.Value), $"{what}: expected no value, got {actual}");
            return;
        }
        Assert.True(actual is not null, $"{what}: expected {expected:R}, got no value");
        double tolerance = abs + rel * Math.Abs(expected);
        Assert.True(Math.Abs(expected - actual!.Value) <= tolerance, $"{what}: expected {expected:R}, got {actual.Value:R}");
    }

    private static string Row(double[] r) => "[" + string.Join(", ", r.Select(v => v.ToString("R"))) + "]";

    private static readonly RgbColorSpace[] JsGamuts = [RgbColorSpace.Bt709, RgbColorSpace.Bt2020, RgbColorSpace.P3Dci];
    private static readonly RgbColorSpace[] PerlGamuts = [RgbColorSpace.Bt709, RgbColorSpace.Bt2020, RgbColorSpace.P3D65, RgbColorSpace.P3Dci];
    private static readonly SignalMode[] Modes = [SignalMode.Sdr, SignalMode.Hdr10, SignalMode.Hlg, SignalMode.DolbyVision];
    private static readonly TargetGamma[] Gammas = [TargetGamma.Bt1886, TargetGamma.Gamma22, TargetGamma.Gamma24, TargetGamma.Srgb, TargetGamma.St2084, TargetGamma.Hlg];
    private static readonly TargetCaller[] Callers = [TargetCaller.Autocal1D, TargetCaller.Autocal3D, TargetCaller.Chart];

    // ---- Transfer functions ----

    [Fact]
    public void Pq_matches_perl_and_js()
    {
        foreach (var r in PerlVectors.PqEncode) Close(r[1], TransferFunctions.PqEncode(r[0]), "perl pq encode " + Row(r));
        foreach (var r in JsVectors.PqEncode) Close(r[1], TransferFunctions.PqEncode(r[0]), "js pq encode " + Row(r));
        foreach (var r in PerlVectors.PqDecode)
        {
            Close(r[1], TransferFunctions.PqDecodeNormalized(r[0]), "perl pq decode " + Row(r));
            Close(r[2], TransferFunctions.PqDecode(r[0]), "perl pq nits " + Row(r));
        }
        foreach (var r in JsVectors.PqDecodeNits) Close(r[1], TransferFunctions.PqDecode(r[0]), "js pq nits " + Row(r));
    }

    [Fact]
    public void Srgb_matches_js()
    {
        foreach (var r in JsVectors.SrgbDecode)
        {
            Close(r[1], TransferFunctions.SrgbDecode(r[0]), "srgb decode " + Row(r));
            Close(r[2], TransferFunctions.SrgbDecodeBounded(r[0]), "srgb decode bounded " + Row(r));
        }
        foreach (var r in JsVectors.SrgbEncode)
        {
            Close(r[1], TransferFunctions.SrgbEncode(r[0]), "srgb encode " + Row(r));
            Close(r[2], TransferFunctions.SrgbEncodeBounded(r[0]), "srgb encode bounded " + Row(r));
        }
    }

    [Fact]
    public void Bt1886_matches_perl_and_js()
    {
        foreach (var r in JsVectors.Bt1886)
        {
            Close(r[3], TransferFunctions.Bt1886Decode(r[0], r[1], r[2]), "js chart " + Row(r));
            Close(r[4], TransferFunctions.Bt1886Luminance1D(r[0], r[1], r[2]), "js 1d " + Row(r));
            Close(r[5], TransferFunctions.Bt1886Relative3D(r[0], r[1], r[2]), "js 3d " + Row(r));
        }
        foreach (var r in PerlVectors.Bt1886)
        {
            Close(r[3], TransferFunctions.Bt1886Luminance1D(r[0], r[1], r[2]), "perl 1d " + Row(r));
            Close(r[4], TransferFunctions.Bt1886Relative3D(r[0], r[1], r[2]), "perl 3d " + Row(r));
        }
    }

    [Fact]
    public void Chart_power_and_srgb_targets_match_js()
    {
        foreach (var r in JsVectors.ChartPowerTargets)
        {
            Close(r[3], TransferFunctions.PowerTargetLuminance(r[0], r[1], 2.2, r[2]), "2.2 " + Row(r));
            Close(r[4], TransferFunctions.PowerTargetLuminance(r[0], r[1], 2.4, r[2]), "2.4 " + Row(r));
            Close(r[5], TransferFunctions.SrgbTargetLuminance(r[0], r[1], r[2]), "srgb " + Row(r));
        }
    }

    [Fact]
    public void Hlg_matches_perl_and_js()
    {
        foreach (var r in JsVectors.HlgGamma) Close(r[1], TransferFunctions.HlgSystemGamma(r[0]), "js gamma " + Row(r));
        foreach (var r in PerlVectors.HlgGamma) Close(r[1], TransferFunctions.HlgSystemGamma(r[0]), "perl gamma " + Row(r));
        foreach (var r in JsVectors.HlgOetf)
        {
            Close(r[1], TransferFunctions.HlgOetf(r[0]), "js oetf " + Row(r));
            Close(r[2], TransferFunctions.HlgInverseOetf(r[0]), "js inverse oetf " + Row(r));
        }
        foreach (var r in PerlVectors.HlgOetf)
        {
            Close(r[1], TransferFunctions.HlgOetf(r[0]), "perl oetf " + Row(r));
            Close(r[2], TransferFunctions.HlgInverseOetf(r[0]), "perl inverse oetf " + Row(r));
        }
        foreach (var r in JsVectors.HlgEotf)
        {
            Close(r[3], TransferFunctions.HlgEotf(r[0], r[1], r[2]), "js eotf " + Row(r));
            Close(r[4], TransferFunctions.HlgInverseEotf(r[3], r[1], r[2]), "js inverse eotf " + Row(r));
        }
        foreach (var r in JsVectors.HlgRgb)
        {
            var d = TransferFunctions.HlgRgbEotf(new LinearRgb(r[0], r[1], r[2]), r[3], r[4]);
            Close(r[5], d.R, "js rgb eotf R " + Row(r));
            Close(r[6], d.G, "js rgb eotf G " + Row(r));
            Close(r[7], d.B, "js rgb eotf B " + Row(r));
            var s = TransferFunctions.HlgRgbInverseEotf(new LinearRgb(r[5], r[6], r[7]), r[3], r[4]);
            Close(r[8], s.R, "js rgb inverse R " + Row(r));
            Close(r[9], s.G, "js rgb inverse G " + Row(r));
            Close(r[10], s.B, "js rgb inverse B " + Row(r));
        }
        foreach (var r in PerlVectors.HlgDisplayRgbRelative)
        {
            var d = TransferFunctions.HlgDisplayRgbRelative(new LinearRgb(r[0], r[1], r[2]), r[3], r[4]);
            Close(r[5], d.R, "perl display R " + Row(r));
            Close(r[6], d.G, "perl display G " + Row(r));
            Close(r[7], d.B, "perl display B " + Row(r));
        }
    }

    [Fact]
    public void Bt2390_matches_js()
    {
        foreach (var r in JsVectors.Bt2390) Close(r[3], TransferFunctions.Bt2390ToneMap(r[0], r[1], r[2]), Row(r));
    }

    // ---- CIE conversions and adaptation ----

    [Fact]
    public void Lab_matches_perl_and_js()
    {
        foreach (var r in JsVectors.Lab)
        {
            var xyz = new CieXyz(r[0], r[1], r[2]);
            var white = new CieXyz(r[3], r[4], r[5]);
            var a = xyz.ToLab(white);
            var f = xyz.ToLab(white, LabRatioPolicy.RatioFloor1eMinus9);
            Close(r[6], a.L, "L " + Row(r)); Close(r[7], a.A, "a " + Row(r)); Close(r[8], a.B, "b " + Row(r));
            Close(r[9], f.L, "L floor " + Row(r)); Close(r[10], f.A, "a floor " + Row(r)); Close(r[11], f.B, "b floor " + Row(r));
        }
        var w = new CieXyz(0.95047, 1, 1.08883);
        foreach (var r in PerlVectors.LabAndDe2000)
        {
            var p = new CieXyz(r[0], r[1], r[2]);
            var q = new CieXyz(r[3], r[4], r[5]);
            var a = p.ToLab(w);
            var f = p.ToLab(w, LabRatioPolicy.RatioFloor1eMinus9);
            Close(r[6], a.L, "L " + Row(r)); Close(r[7], a.A, "a " + Row(r)); Close(r[8], a.B, "b " + Row(r));
            Close(r[9], f.L, "L floor " + Row(r)); Close(r[10], f.A, "a floor " + Row(r)); Close(r[11], f.B, "b floor " + Row(r));
            Close(r[12], ColorDifference.DeltaE2000(p, q, w), "dE " + Row(r), 1e-9, 1e-9);
            Close(r[13], ColorDifference.DeltaE2000(p, q, w, LabRatioPolicy.RatioFloor1eMinus9), "dE floor " + Row(r), 1e-9, 1e-9);
        }
    }

    [Fact]
    public void Lightness_matches_js()
    {
        foreach (var r in JsVectors.Lstar)
        {
            Close(r[1], Lightness.FromRatio(r[0]), "ratio " + Row(r));
            Close(r[2], Lightness.FromLuminanceShort(r[0] * 100, 100), "short " + Row(r));
            Close(r[3], Lightness.FromLuminance(r[0] * 100, 100), "full " + Row(r));
        }
    }

    [Fact]
    public void Bradford_matches_perl_and_js()
    {
        foreach (var r in JsVectors.Bradford.Concat(PerlVectors.Bradford))
        {
            var o = ChromaticAdaptation.Adapt(new CieXyz(r[0], r[1], r[2]), new Chromaticity(r[3], r[4]), new Chromaticity(r[5], r[6]));
            Close(r[7], o.X, "X " + Row(r)); Close(r[8], o.Y, "Y " + Row(r)); Close(r[9], o.Z, "Z " + Row(r));
        }
    }

    [Fact]
    public void Gamut_matrices_match_perl()
    {
        foreach (var r in PerlVectors.GamutMatrices)
        {
            var g = PerlGamuts[(int)r[0]];
            double[] derived = RgbColorSpace.DeriveRgbToXyz(g.Red, g.Green, g.Blue, g.White, unitScaleWhenSingular: true)!.Value.ToArray();
            double[] direct = RgbColorSpace.DeriveRgbToXyz(g.Red, g.Green, g.Blue, g.White, directDivision: true, tolerance: 0)!.Value.ToArray();
            double[] tabulated = g.RgbToXyz.ToArray();
            double[] inverse = g.DerivedRgbToXyz.Inverse()!.Value.ToArray();
            for (int i = 0; i < 9; i++)
            {
                Close(r[1 + i], derived[i], $"{g.Key} derived {i}", 1e-13, 1e-15);
                Close(r[10 + i], direct[i], $"{g.Key} direct {i}", 1e-13, 1e-15);
                Close(r[19 + i], tabulated[i], $"{g.Key} tabulated {i}", 0, 0);
                Close(r[28 + i], inverse[i], $"{g.Key} inverse {i}", 1e-12, 1e-14);
                // The tabulated matrices agree with the derived ones to about 2e-4 (BT.709 uses a slightly different D65).
                Close(derived[i], tabulated[i], $"{g.Key} tabulated vs derived {i}", 0, 3e-4);
            }
        }
    }

    [Fact]
    public void Cct_matches_js()
    {
        foreach (var r in JsVectors.Cct) Close(r[2], ColorTemperature.McCamy(r[0], r[1]), Row(r));
    }

    // ---- Colour difference ----

    [Fact]
    public void Lab_differences_match_perl_and_js()
    {
        foreach (var r in JsVectors.LabDifferences)
        {
            var a = new CieLab(r[0], r[1], r[2]);
            var b = new CieLab(r[3], r[4], r[5]);
            Close(r[6], ColorDifference.DeltaE2000(a, b), "dE2000 " + Row(r), 1e-10, 1e-10);
            Close(r[7], ColorDifference.DeltaE76(a, b), "dE76 " + Row(r));
            Close(r[8], ColorDifference.DeltaE94(a, b), "dE94 " + Row(r), 1e-10, 1e-10);
            Close(r[9], ColorDifference.DeltaE94(a, b, 2, 1, 1.5), "dE94 weighted " + Row(r), 1e-10, 1e-10);
            Close(r[10], ColorDifference.DeltaECmc(a, b), "CMC 1:1 " + Row(r), 1e-10, 1e-10);
            Close(r[11], ColorDifference.DeltaECmc(a, b, 2, 1), "CMC 2:1 " + Row(r), 1e-10, 1e-10);
            Close(r[14], ColorDifference.DeltaE2000Jnd(a, b, r[12], r[13]), "JND " + Row(r), 1e-10, 1e-10);
            Close(r[15], ColorDifference.DeltaE2000Jnd(a, b, 0, 0), "JND no luminance " + Row(r), 1e-10, 1e-10);
        }
        foreach (var r in PerlVectors.De2000)
            Close(r[6], ColorDifference.DeltaE2000(new CieLab(r[0], r[1], r[2]), new CieLab(r[3], r[4], r[5])), "perl dE2000 " + Row(r), 1e-10, 1e-10);
        foreach (var r in JsVectors.LightnessThreshold) Close(r[1], ColorDifference.LightnessThreshold(r[0]), "threshold " + Row(r));
    }

    [Fact]
    public void Itp_and_uv_differences_match_perl_and_js()
    {
        foreach (var r in JsVectors.XyzDifferences)
        {
            var a = new CieXyz(r[0], r[1], r[2]);
            var b = new CieXyz(r[3], r[4], r[5]);
            var c = new CieXyz(r[6], r[7], r[8]);
            var itp = ColorDifference.XyzToICtCp(a);
            Close(r[9], itp.I, "I " + Row(r)); Close(r[10], itp.T, "T " + Row(r)); Close(r[11], itp.P, "P " + Row(r));
            Close(r[12], ColorDifference.DeltaEItp(a, b), "ITP " + Row(r), 1e-10, 1e-9);
            Close(r[13], ColorDifference.DeltaEItpChromaOnly(a, b), "ITP chroma " + Row(r), 1e-10, 1e-9);
            Close(r[14], ColorDifference.DeltaEItp(a, c), "ITP near " + Row(r), 1e-8, 1e-9);
            Close(r[15], ColorDifference.DeltaUv(a, b), "uv " + Row(r), 1e-10, 1e-9);
            Close(r[16], ColorDifference.DeltaUv(a, c), "uv near " + Row(r), 1e-8, 1e-9);
        }
        foreach (var r in PerlVectors.Itp)
        {
            var a = new CieXyz(r[0], r[1], r[2]);
            var b = new CieXyz(r[3], r[4], r[5]);
            var itp = ColorDifference.XyzToICtCp(a);
            Close(r[6], itp.I, "perl I " + Row(r)); Close(r[7], itp.T, "perl T " + Row(r)); Close(r[8], itp.P, "perl P " + Row(r));
            Close(r[9], ColorDifference.DeltaEItp(a, b), "perl ITP " + Row(r), 1e-10, 1e-9);
        }
    }

    [Fact]
    public void Luv_differences_match_js()
    {
        foreach (var r in JsVectors.Luv)
        {
            var white = r[0] == 0 ? Illuminants.D65 : Illuminants.Dci;
            var a = new CieXyz(r[1], r[2], r[3]);
            var b = new CieXyz(r[5], r[6], r[7]);
            Close(r[9], ColorDifference.DeltaELuv(a, r[4], b, r[8], white.ToUnitXyz()), "Luv " + Row(r), 1e-10, 1e-9);
            Close(r[10], ColorDifference.DeltaELuvLegacy(a, r[4], b, r[8], white), "Luv legacy " + Row(r), 1e-10, 1e-9);
        }
    }

    // ---- Code values ----

    [Fact]
    public void Signal_codes_match_js()
    {
        CodeStrategy[] strategies =
        [
            CodeStrategy.Standard, CodeStrategy.TwoPointYCbCrHeadroom, CodeStrategy.Autocal26Codes, CodeStrategy.Hdr20Codes,
            CodeStrategy.DvSeries, CodeStrategy.ExtendedSdrCodes, CodeStrategy.LegalSdrDdcCodes, CodeStrategy.PqLuminancePercent,
        ];
        int valid = 0;
        foreach (var r in JsVectors.SignalCodes)
        {
            var policy = SignalCodePolicy.Create(new SignalCodeRequest
            {
                Mode = Modes[(int)r[0]],
                PatternRange = r[1] != 0 ? SignalRange.Limited : SignalRange.Full,
                Strategy = strategies[(int)r[2]],
                MaxBpc = r[3] != 0 ? (int)r[3] : null,
                ColorFormat = (int)r[4],
                Hdr20UseLimited = r[5] != 0,
                Hdr20Full = r[6] != 0,
                DvSeriesCodeBits = r[7] != 0 ? (int)r[7] : null,
                DvSeriesFullRange = r[8] != 0,
                SignalPeakNits = r[9] != 0 ? r[9] : null,
            });
            string what = Row(r);
            if (r[10] == 0)
            {
                Assert.True(policy is null, "expected no policy for " + what);
                continue;
            }
            Assert.True(policy is not null, "expected a policy for " + what);
            valid++;
            Assert.True((int)r[11] == policy!.InputBits, "bits " + what);
            Assert.True((int)r[12] == policy.LegalMin, "legal min " + what);
            Assert.True((int)r[13] == policy.NominalWhiteCode, "nominal white " + what);
            Assert.True((r[14] != 0) == policy.AllowsAboveNominalWhite, "headroom " + what);
            Assert.True(r[15] == policy.MaximumStimulusPercent, "max stimulus " + what);
            int? code = policy.PercentToCode(r[16]);
            Assert.True((int)r[17] == code, $"code {code} for {what}");
            Close(r[18], policy.CodeToFraction(r[17]), "fraction " + what);
            Close(r[19], policy.CodeToFraction(r[17] + 7.5), "fraction above " + what);
        }
        Assert.True(valid > 1000);
    }

    // ---- Calibration targets ----

    private static string Name(TransferPolicy p) => p switch
    {
        TransferPolicy.Srgb => "srgb",
        TransferPolicy.Power22 => "power_2_2",
        TransferPolicy.Power24 => "power_2_4",
        TransferPolicy.Bt1886ChartAb => "bt1886_chart_ab",
        TransferPolicy.Bt1886OneDAb => "bt1886_1d_ab",
        TransferPolicy.Bt1886ThreeDRootBlendRelative => "bt1886_3d_root_blend_relative",
        TransferPolicy.PqAbsolute => "pq_absolute",
        TransferPolicy.PqNormalized => "pq_normalized",
        TransferPolicy.HlgDisplay => "hlg_display",
        _ => "dv_gamma_2_2_tunnel",
    };

    private static string Name(NormalizationPolicy p) => p switch
    {
        NormalizationPolicy.RelativeBlackRemoved => "relative_black_removed",
        NormalizationPolicy.AbsoluteNits => "absolute_nits",
        NormalizationPolicy.WhiteScaled => "white_scaled",
        _ => "absolute_nits_capped_at_white",
    };

    private static string Name(DvTunnelPolicy p) => p switch
    {
        DvTunnelPolicy.None => "none",
        DvTunnelPolicy.Gamma22WhenTargetLabelSt2084 => "gamma_2_2_when_target_label_st2084",
        DvTunnelPolicy.St2084AbsoluteMap => "st2084_absolute_map",
        _ => "gamma_2_2_relative_map",
    };

    private static CalibrationTargetContext Context(int caller, int mode, int gamma, double sdrPeak = 100) =>
        CalibrationTargetContext.Create(new CalibrationTargetRequest
        {
            Caller = Callers[caller], Mode = Modes[mode], Gamma = Gammas[gamma], SdrSignalPeak = sdrPeak,
        })!;

    [Fact]
    public void Context_policies_match_perl_and_js()
    {
        Assert.Equal(72, PerlVectors.ContextPolicies.Length);
        Assert.Equal(72, JsVectors.ContextPolicies.Length);
        for (int i = 0; i < 72; i++)
        {
            string[] perl = PerlVectors.ContextPolicies[i], js = JsVectors.ContextPolicies[i];
            var caller = perl[0] switch { "autocal_1d" => TargetCaller.Autocal1D, "autocal_3d" => TargetCaller.Autocal3D, _ => TargetCaller.Chart };
            var context = CalibrationTargetContext.Create(new CalibrationTargetRequest
            {
                Caller = caller,
                Mode = CalibrationTargetContext.ParseSignalMode(perl[1])!.Value,
                Gamma = CalibrationTargetContext.ParseTargetGamma(perl[2])!.Value,
            })!;
            string what = string.Join("/", perl.Take(3));
            Assert.True(perl[3] == Name(context.Transfer), "transfer " + what);
            Assert.True(perl[4] == Name(context.Normalization), "normalization " + what);
            Assert.True(perl[5] == Name(context.DvTunnel), "tunnel " + what);
            Assert.True(js[3] == perl[3] && js[4] == perl[4] && js[5] == perl[5], "perl and js agree " + what);
        }
        foreach (string[] r in JsVectors.ChartDvPolicies)
        {
            var context = CalibrationTargetContext.Create(new CalibrationTargetRequest
            {
                Caller = TargetCaller.Chart, Mode = SignalMode.DolbyVision, Gamma = TargetGamma.St2084,
                DvMapMode = r[0] switch { "1" => DvMapMode.Absolute, "2" => DvMapMode.Relative, _ => null },
            })!;
            Assert.Equal(r[1], Name(context.DvTunnel));
            Assert.Equal(r[2], context.DvMapMode == DvMapMode.Absolute ? "absolute" : "relative");
            Assert.Equal("standard", r[3]);
            Assert.Equal(DvInterface.Standard, context.DvInterface);
            Assert.Equal(double.Parse(r[4], System.Globalization.CultureInfo.InvariantCulture), context.SignalPeakNits);
            Assert.Equal(double.Parse(r[5], System.Globalization.CultureInfo.InvariantCulture), context.GammaExponent);
        }
    }

    [Fact]
    public void Target_curves_match_perl_and_js()
    {
        foreach (var r in PerlVectors.TargetLinear.Concat(JsVectors.TargetLinear))
            Close(r[4], Context((int)r[0], (int)r[1], (int)r[2]).TargetLinear(r[3]), "linear " + Row(r));
        foreach (var r in PerlVectors.TargetLuminance1D.Concat(JsVectors.TargetLuminance1D))
            Close(r[6], Context(0, (int)r[0], (int)r[1], r[2]).TargetLuminance(r[3], r[4], r[5]), "1d " + Row(r));
        foreach (var r in PerlVectors.TargetRelative3D.Concat(JsVectors.TargetRelative3D))
            Close(r[5], Context(1, (int)r[0], (int)r[1]).TargetRelativeLuminance(r[2], r[3], r[4]), "3d " + Row(r));
        foreach (var r in JsVectors.ChartSdrTargets)
            Close(r[5], Context(2, (int)r[0], (int)r[1]).ChartTargetLuminance(r[2], r[3], r[4]), "chart " + Row(r));
    }

    [Fact]
    public void Chart_dolby_vision_targets_match_js()
    {
        CalibrationTargetContext Dv(DvMapMode map) => CalibrationTargetContext.Create(new CalibrationTargetRequest
        {
            Caller = TargetCaller.Chart, Mode = SignalMode.DolbyVision, Gamma = TargetGamma.St2084, DvMapMode = map,
        })!;
        var absolute = Dv(DvMapMode.Absolute);
        var relative = Dv(DvMapMode.Relative);
        foreach (var r in JsVectors.ChartDvTargets)
        {
            Close(r[2], absolute.ChartTargetLuminance(r[0] / 100, r[1]), "absolute " + Row(r));
            Close(r[3], relative.ChartTargetLuminance(r[0] / 100, r[1]), "relative " + Row(r));
        }
    }

    [Fact]
    public void Saturation_stimulus_matches_perl_and_js()
    {
        foreach (var r in JsVectors.Saturation)
        {
            var s = SaturationStimulus.Solve(new Chromaticity(r[2], r[3]), r[4], JsGamuts[(int)r[0]].XyzToRgb, JsGamuts[(int)r[1]].XyzToRgb);
            Close(r[5], s?.Rgb.R, "js R " + Row(r)); Close(r[6], s?.Rgb.G, "js G " + Row(r));
            Close(r[7], s?.Rgb.B, "js B " + Row(r)); Close(r[8], s?.TargetY, "js Y " + Row(r));
        }
        foreach (var r in PerlVectors.Saturation)
        {
            var target = PerlGamuts[(int)r[0]].DerivedRgbToXyz.Inverse()!.Value;
            var transport = PerlGamuts[(int)r[1]].DerivedRgbToXyz.Inverse()!.Value;
            var s = SaturationStimulus.Solve(new Chromaticity(r[2], r[3]), r[4], target, transport);
            Close(r[5], s?.Rgb.R, "perl R " + Row(r), 1e-10, 1e-12); Close(r[6], s?.Rgb.G, "perl G " + Row(r), 1e-10, 1e-12);
            Close(r[7], s?.Rgb.B, "perl B " + Row(r), 1e-10, 1e-12); Close(r[8], s?.TargetY, "perl Y " + Row(r), 1e-10, 1e-12);
        }
    }

    // ---- RGB balance ----

    [Fact]
    public void Greyscale_balance_matches_js()
    {
        foreach (var r in JsVectors.ShadowGain) Close(r[1], RgbBalance.ShadowGain(r[0]), "gain " + Row(r));
        foreach (var r in JsVectors.BalanceLstar)
        {
            var gamut = JsGamuts[(int)r[0]];
            var reference = r[1] != 0 ? BalanceReference.TargetCurve : BalanceReference.ChromaOnly;
            var measured = new CieXyz(r[2], r[3], r[4]);
            var white = new CieXyz(r[5], r[6], r[7]);
            var plain = RgbBalance.Lstar(measured, white, r[9], r[10], reference, gamut);
            var weighted = RgbBalance.Lstar(measured, white, r[9], r[10], reference, gamut, shadowGain: RgbBalance.ShadowGain(r[8]));
            Assert.True((r[18] != 0) == plain.HasChroma, "chroma flag " + Row(r));
            Close(r[11], plain.R, "R " + Row(r), 1e-9, 1e-9); Close(r[12], plain.G, "G " + Row(r), 1e-9, 1e-9); Close(r[13], plain.B, "B " + Row(r), 1e-9, 1e-9);
            Close(r[14], weighted.R, "weighted R " + Row(r), 1e-9, 1e-8); Close(r[15], weighted.G, "weighted G " + Row(r), 1e-9, 1e-8);
            Close(r[16], weighted.B, "weighted B " + Row(r), 1e-9, 1e-8);
            if (plain.HasChroma) Close(r[17], weighted.Gain, "gain " + Row(r));
        }
        foreach (var r in JsVectors.BalanceUnit)
        {
            var reference = r[1] != 0 ? BalanceReference.TargetCurve : BalanceReference.ChromaOnly;
            var b = RgbBalance.UnitLuminance(new CieXyz(r[2], r[3], r[4]), new CieXyz(r[5], r[6], r[7]), r[8], reference, JsGamuts[(int)r[0]]);
            Assert.True((r[12] != 0) == b.HasChroma, "chroma flag " + Row(r));
            Close(r[9], b.R, "R " + Row(r), 1e-10, 1e-9); Close(r[10], b.G, "G " + Row(r), 1e-10, 1e-9); Close(r[11], b.B, "B " + Row(r), 1e-10, 1e-9);
        }
    }

    [Fact]
    public void Colour_patch_balance_matches_js()
    {
        foreach (var r in JsVectors.BalanceColorPatch)
        {
            CieXyz? black = r[2] != 0 ? new CieXyz(r[12], r[13], r[14]) : null;
            var b = RgbBalance.ColorPatch(new CieXyz(r[3], r[4], r[5]), new CieXyz(r[6], r[7], r[8]), new CieXyz(r[9], r[10], r[11]),
                black, JsGamuts[(int)r[0]], r[1] != 0);
            Assert.True((r[18] != 0) == b.HasChroma, "chroma flag " + Row(r));
            Close(r[15], b.R, "R " + Row(r), 1e-9, 1e-8); Close(r[16], b.G, "G " + Row(r), 1e-9, 1e-8); Close(r[17], b.B, "B " + Row(r), 1e-9, 1e-8);
        }
    }
}
