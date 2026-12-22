using Tpgc.Core.Color;

namespace Tpgc.Calibration.Profiling;

/// <summary>Per-build target for the static MHC2 solvers. Wire primaries and ICC PCS remain standard.</summary>
internal sealed class ProfileWhite : IDisposable
{
    private static readonly AsyncLocal<ProfileWhite?> Scope = new();
    private readonly ProfileWhite? _parent = Scope.Value;
    private readonly Chromaticity _xy;
    private readonly double[] _unit;

    public ProfileWhite(Chromaticity? white)
    {
        if (white is { IsValid: false }) throw new IccProfileException("Invalid target white point.");
        _xy = white ?? Illuminants.D65;
        var xyz = _xy.ToUnitXyz();
        _unit = [xyz.X, 1, xyz.Z];
        Scope.Value = this;
    }

    public void Dispose() => Scope.Value = _parent;
    public static Chromaticity XY => Scope.Value?._xy ?? Illuminants.D65;
    private static readonly double[] Standard = [.3127 / .329, 1, (1 - .3127 - .329) / .329];
    public static double[] Unit => Scope.Value?._unit ?? Standard;

    public static Matrix3 Adaptation(bool hdr)
    {
        if (XY == Illuminants.D65) return Matrix3.Identity;
        var space = hdr ? RgbColorSpace.Bt2020 : RgbColorSpace.Bt709;
        var target = RgbColorSpace.Create(space.Key, space.Label, space.Red, space.Green, space.Blue, XY);
        return target.DerivedRgbToXyz * space.DerivedRgbToXyz.Inverse()!.Value;
    }

    public static double[][] Rows(bool hdr)
    {
        var m = Adaptation(hdr);
        return [[m.M00,m.M01,m.M02], [m.M10,m.M11,m.M12], [m.M20,m.M21,m.M22]];
    }
}
