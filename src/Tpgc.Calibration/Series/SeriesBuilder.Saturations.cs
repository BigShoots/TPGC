using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    /// <summary>
    /// The linear level of white at the drive of the chroma patches of a saturation series: relative
    /// to full white, or in HDR10 (and PQ-coded Dolby Vision) as a fraction of 10000 cd/m2. A white
    /// reading scaled by it stands for white at the signal level of the saturation patches.
    /// </summary>
    public static double SaturationWhiteLevel(SeriesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var c = new BuildContext(options);
        return options.Saturations == SaturationSet.ConstantLuminance ? ConstantLevel(c.Mode) : SweepLevel(c, ResolveChromaRange(c));
    }

    // The sweep runs below peak so that partly saturated patches do not clip: 75 % signal, or
    // 50 % in the PQ and Dolby Vision modes. The level is the code nearest that, read back.
    private static double SweepLevel(BuildContext c, ChromaRange range)
    {
        var mode = c.Mode;
        double request = (mode is SignalMode.Hdr10 or SignalMode.DolbyVision ? 50 : 75) / 100.0;
        double levelCode = Round(range.Min + (c.DvRelative ? c.LinearToSignal(request) : request) * range.Span);
        double levelSignal = range.Span > 0 ? (levelCode - range.Min) / range.Span : 0;
        return c.PqCoded ? TransferFunctions.PqDecodeNormalized(levelSignal)
            : mode == SignalMode.Hlg ? TransferFunctions.HlgInverseOetf(levelSignal)
            : c.SignalToLinear(levelSignal);
    }

    // The constant-luminance sequence is authored against unit white: 94.37844 cd/m2 in HDR10,
    // half scale in Dolby Vision.
    private static double ConstantLevel(SignalMode mode) => mode == SignalMode.Hdr10 ? HcfrPqReferenceNits / 10000
        : mode == SignalMode.DolbyVision ? 0.5 : 1;

    private static List<Draft> BuildSaturations(BuildContext c)
    {
        var range = ResolveChromaRange(c);
        var gamuts = new GamutSetup(c);
        var mode = c.Mode;
        bool constant = c.Options.Saturations == SaturationSet.ConstantLuminance;
        var white = gamuts.TargetWhite;
        var solve = gamuts.Solve.XyzToRgb;
        var axis = gamuts.Target.RgbToXyz;

        double ToCode(double signal) => Round(range.Min + signal * range.Span);

        double levelLinear = SweepLevel(c, range);
        double constantLevel = ConstantLevel(mode);

        double EncodeSweep(double linear)
        {
            linear = Clamp01(linear);
            if (c.PqCoded) return ToCode(TransferFunctions.PqEncode(linear * 10000));
            if (mode == SignalMode.DolbyVision) return ToCode(Math.Pow(linear, 1 / 2.2));
            if (mode == SignalMode.Hlg) return ToCode(TransferFunctions.HlgOetf(linear));
            return ToCode(c.LinearToSignal(linear));
        }

        // Constant-luminance patches are encoded with a fixed 2.22 power in SDR, whatever the
        // target curve, and quantised to the 219 steps of 8-bit legal video.
        double EncodeConstant(double linear)
        {
            linear = Clamp01(linear);
            double signal = mode switch
            {
                SignalMode.Hdr10 => TransferFunctions.PqEncode(linear * 10000),
                SignalMode.Hlg => TransferFunctions.HlgOetf(linear),
                SignalMode.DolbyVision => Math.Pow(linear, 1 / 2.2),
                _ => Math.Pow(linear, 1 / 2.22),
            };
            return ToCode(Round(Clamp01(signal) * 219) / 219);
        }

        // Targets outside SDR are relative to display white, or to the signal peak when unknown.
        double whiteReference = c.WhiteNits > 0 ? c.WhiteNits : c.MaxLuminance;

        var steps = new List<Draft> { WhiteStep(range, white, SeriesStepKind.Reference) };
        double[] levels = constant ? [0, 25, 50, 75, 100] : [25, 50, 75, 100];
        foreach (var corner in ColorCheckerPatches.GamutCorners)
        {
            var mix = axis.Transform(corner.R, corner.G, corner.B);
            double sum = mix.A + mix.B + mix.C;
            double px = sum > 0 ? mix.A / sum : white.X;
            double py = sum > 0 ? mix.B / sum : white.Y;
            foreach (double saturation in levels)
            {
                double f = saturation / 100;
                double tx = white.X + f * (px - white.X);
                double ty = white.Y + f * (py - white.Y);
                double r = range.Min, g = range.Min, b = range.Min;
                double relative = 0;
                if (ty > 0)
                {
                    double rl = 0, gl = 0, bl = 0;
                    if (constant)
                    {
                        // Luminance stays at that of the full primary while the chromaticity moves
                        // out from white, so every hue has its own neutral at 0 %.
                        var rgb = solve.Transform(tx / ty, 1, (1 - tx - ty) / ty);
                        rl = rgb.A * mix.B;
                        gl = rgb.B * mix.B;
                        bl = rgb.C * mix.B;
                        relative = mode == SignalMode.Hdr10 && whiteReference > 0
                            ? HcfrPqReferenceNits / whiteReference * mix.B
                            : constantLevel * mix.B;
                    }
                    else if (SaturationStimulus.Solve(new Chromaticity(tx, ty), levelLinear, gamuts.Target.XyzToRgb, solve)
                        is { } solved)
                    {
                        rl = solved.Rgb.R;
                        gl = solved.Rgb.G;
                        bl = solved.Rgb.B;
                        relative = solved.TargetY * (mode == SignalMode.Sdr || c.DvRelative ? 1
                            : whiteReference > 0 ? 10000 / whiteReference : 1);
                    }
                    double scale = constant ? constantLevel : 1;
                    rl = Math.Max(0, rl) * scale;
                    gl = Math.Max(0, gl) * scale;
                    bl = Math.Max(0, bl) * scale;
                    r = constant ? EncodeConstant(rl) : EncodeSweep(rl);
                    g = constant ? EncodeConstant(gl) : EncodeSweep(gl);
                    b = constant ? EncodeConstant(bl) : EncodeSweep(bl);
                }
                steps.Add(new Draft
                {
                    Name = corner.Name + " " + Number(saturation) + "%",
                    R = r,
                    G = g,
                    B = b,
                    InputMax = range.InputMax,
                    Range = range.Range,
                    Kind = SeriesStepKind.Saturation,
                    Saturation = saturation,
                    Target = new Chromaticity(tx, ty),
                    RelativeLuminance = Math.Max(0, relative),
                });
            }
        }
        return steps;
    }
}
