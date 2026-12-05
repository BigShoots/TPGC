using Tpgc.Calibration.Lut;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Calibration.Tests.Lut;

public class PatchCorrectionTests
{
    private static string CubeText(int n, Func<double, double, double, (double, double, double)> f)
    {
        var sb = new System.Text.StringBuilder($"LUT_3D_SIZE {n}\n");
        for (int b = 0; b < n; b++)
        for (int g = 0; g < n; g++)
        for (int r = 0; r < n; r++)
        {
            var (o1, o2, o3) = f(r / (n - 1.0), g / (n - 1.0), b / (n - 1.0));
            sb.Append(System.FormattableString.Invariant($"{o1:F6} {o2:F6} {o3:F6}\n"));
        }
        return sb.ToString();
    }

    [Fact]
    public void Identity_cube_leaves_the_patch_alone()
    {
        var cube = CubeFile.Parse(CubeText(17, (r, g, b) => (r, g, b)));
        Assert.True(cube.Ok);
        var patch = new PatchRequest { Name = "p", R = 180, G = 100, B = 40, InputMax = 255, Range = SignalRange.Full };
        var shown = PatchCorrection.Apply(patch, cube);
        Assert.Equal(180, shown.R, 2);
        Assert.Equal(100, shown.G, 2);
        Assert.Equal(40, shown.B, 2);
        Assert.Equal("p", shown.Name);
    }

    [Fact]
    public void Limited_codes_map_between_video_black_and_white()
    {
        // Halve every channel: video white 940 (10-bit limited) lands half way to black 64.
        var cube = CubeFile.Parse(CubeText(9, (r, g, b) => (r / 2, g / 2, b / 2)));
        var patch = new PatchRequest { Name = "w", R = 940, G = 940, B = 64, InputMax = 1023, Range = SignalRange.Limited };
        var shown = PatchCorrection.Apply(patch, cube);
        Assert.Equal(502, shown.R, 1);
        Assert.Equal(64, shown.B, 1);
        // Codes below black clamp to black.
        Assert.Equal(64, PatchCorrection.Apply(patch with { R = 10 }, cube).R, 1);
    }

    [Fact]
    public void A_madvr_3dlut_reads_back_as_the_cube_it_was_made_from()
    {
        var source = CubeFile.Parse(CubeText(9, (r, g, b) => (r * 0.9, g, Math.Min(1, b * 1.05))));
        var bytes = CubeFile.ToMadVr3dlut(source);
        var back = CubeFile.From3dlut(bytes, 9);
        Assert.True(back.Ok);
        foreach (var (r, g, b) in new[] { (0, 0, 0), (8, 8, 8), (4, 2, 6), (8, 0, 3) })
            for (int c = 0; c < 3; c++)
                Assert.Equal(source.At(r, g, b)[c], back.At(r, g, b)[c], 2);
        Assert.Throws<InvalidDataException>(() => CubeFile.From3dlut(new byte[100]));
    }
}
