using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// The Correction LUT of the Calibration card: every measured patch is passed through a .cube
/// before it is shown, so a solved LUT can be checked (before/after) without loading it into
/// the display. The cube works on the patch's own signal range: Limited codes are mapped to
/// 0..1 between video black and white, and back.
/// </summary>
public static class PatchCorrection
{
    public static PatchRequest Apply(PatchRequest patch, CubeLut cube)
    {
        ArgumentNullException.ThrowIfNull(patch);
        ArgumentNullException.ThrowIfNull(cube);
        int max = patch.InputMax > 0 ? patch.InputMax : 255;
        double scale = (max + 1) / 256.0;
        double lo = patch.Range == SignalRange.Limited ? 16 * scale : 0;
        double hi = patch.Range == SignalRange.Limited ? 235 * scale : max;
        double span = hi - lo;
        if (span <= 0) return patch;
        double F(double code) => Math.Clamp((code - lo) / span, 0, 1);
        var o = CubeFile.Sample(cube, F(patch.R), F(patch.G), F(patch.B));
        double Code(double f) => Math.Round(lo + Math.Clamp(f, 0, 1) * span, 3);
        return patch with { R = Code(o[0]), G = Code(o[1]), B = Code(o[2]) };
    }
}
