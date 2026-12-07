using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// The Correction LUT of the Calibration card: every measured patch is passed through a .cube
/// before it is shown, so a solved LUT can be checked (before/after) without loading it into
/// the display. The cube works on the patch's own signal range: Limited codes are mapped to
/// 0..1 between video black and white (then through the cube's DOMAIN), and back. Corrected codes
/// are written at 10-bit or more so an 8-bit series keeps the LUT's precision on a deeper link.
/// A set <see cref="PatchRequest.Background"/> is corrected the same way, into the same code scale.
/// </summary>
public static class PatchCorrection
{
    /// <summary>Fewest code steps a corrected patch is written with.</summary>
    public const int MinimumOutputMax = 1023;

    /// <exception cref="PatternGeneratorException">The LUT cannot be applied to this patch.</exception>
    public static PatchRequest Apply(PatchRequest patch, CubeLut cube)
    {
        ArgumentNullException.ThrowIfNull(patch);
        ArgumentNullException.ThrowIfNull(cube);
        if (patch.Signal == SignalMode.DolbyVision) throw new PatternGeneratorException("A correction LUT cannot be applied to Dolby Vision patches.");
        if (cube.Pq is { } pq && pq != (patch.Signal == SignalMode.Hdr10))
        {
            throw new PatternGeneratorException(pq
                ? "The selected madVR correction LUT is for HDR (PQ) content, but the patch is " + Mode(patch.Signal) + "."
                : "The selected madVR correction LUT is for SDR content, but the patch is " + Mode(patch.Signal) + ".");
        }
        int max = patch.InputMax > 0 ? patch.InputMax : 255;
        var (lo, hi) = Span(max, patch.Range);
        double span = hi - lo;
        if (span <= 0) return patch;
        int outMax = Math.Max(max, MinimumOutputMax);
        var (outLo, outHi) = Span(outMax, patch.Range);
        double F(double code, int c)
        {
            double f = Math.Clamp((code - lo) / span, 0, 1);
            double width = cube.DomainMax[c] - cube.DomainMin[c];
            return width > 0 ? Math.Clamp((f - cube.DomainMin[c]) / width, 0, 1) : f;
        }
        double Code(double f, int c)
        {
            double v = Math.Clamp((outLo + f * (outHi - outLo)) / outMax, 0, 1);
            if (cube.Calibration is { } cal) v = ApplyCalibration(cal, c, v);
            return (int)(v * outMax + 0.5);
        }
        PatchColor Correct(double r, double g, double b)
        {
            var o = CubeFile.Sample(cube, F(r, 0), F(g, 1), F(b, 2));
            return new PatchColor(Code(o[0], 0), Code(o[1], 1), Code(o[2], 2));
        }
        // The background goes through the same cube so the surround stays consistent with the patch.
        var shown = Correct(patch.R, patch.G, patch.B);
        PatchColor? background = patch.Background is { } bg ? Correct(bg.R, bg.G, bg.B) : null;
        return patch with { R = shown.R, G = shown.G, B = shown.B, InputMax = outMax, Background = background };
    }

    private static (double Lo, double Hi) Span(int max, SignalRange range)
    {
        double scale = (max + 1) / 256.0;
        return range == SignalRange.Limited ? (16 * scale, 235 * scale) : (0, max);
    }

    /// <summary>madVR cal1 ramps on a full-range output value in 0..1.</summary>
    private static double ApplyCalibration(ushort[] cal, int c, double v)
    {
        double x = Math.Clamp(v, 0, 1) * 255;
        int lo = Math.Min((int)Math.Floor(x), 255);
        int hi = lo < 255 ? lo + 1 : 255;
        double f = x - lo;
        return (cal[c * 256 + lo] * (1 - f) + cal[c * 256 + hi] * f) / 65535.0;
    }

    private static string Mode(SignalMode mode) => mode switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };
}
