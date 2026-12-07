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
        // Written at 10-bit: the same levels, more steps.
        Assert.Equal(1023, shown.InputMax);
        Assert.Equal(Math.Round(180 / 255.0 * 1023), shown.R, 0);
        Assert.Equal(Math.Round(100 / 255.0 * 1023), shown.G, 0);
        Assert.Equal(Math.Round(40 / 255.0 * 1023), shown.B, 0);
        Assert.Equal("p", shown.Name);
    }

    [Fact]
    public void An_8_bit_patch_keeps_the_lut_precision_on_a_10_bit_code()
    {
        var cube = CubeFile.Parse(CubeText(9, (r, g, b) => (r / 2, g / 2, b / 2)));
        var shown = PatchCorrection.Apply(new PatchRequest { Name = "w", R = 255, G = 255, B = 255, InputMax = 255, Range = SignalRange.Full }, cube);
        // Half of white is 511.5 ten-bit steps (rounded up), not 127.5 eight-bit steps.
        Assert.Equal(512, shown.R, 0);
        Assert.Equal(1023, shown.InputMax);
    }

    [Fact]
    public void The_background_goes_through_the_same_cube_into_the_same_code_scale()
    {
        var cube = CubeFile.Parse(CubeText(9, (r, g, b) => (r / 2, g / 2, b / 2)));
        var patch = new PatchRequest { Name = "p", R = 255, G = 255, B = 255, InputMax = 255, Background = new PatchColor(255, 0, 255) };
        var shown = PatchCorrection.Apply(patch, cube);
        Assert.Equal(1023, shown.InputMax);
        Assert.Equal(512, shown.R, 0);
        Assert.Equal(new PatchColor(512, 0, 512), shown.Background);
    }

    [Fact]
    public void A_patch_without_a_background_stays_without_one()
    {
        var cube = CubeFile.Parse(CubeText(3, (r, g, b) => (r, g, b)));
        Assert.Null(PatchCorrection.Apply(new PatchRequest { R = 10, G = 10, B = 10 }, cube).Background);
    }

    [Fact]
    public void A_cube_domain_maps_the_signal_before_the_lookup()
    {
        // Identity values over a 0..2 domain: signal 1.0 lands on the middle node (value 0.5).
        var cube = CubeFile.Parse("DOMAIN_MIN 0 0 0\nDOMAIN_MAX 2 2 2\n" + CubeText(3, (r, g, b) => (r, g, b)));
        Assert.True(cube.Ok, string.Join("; ", cube.Errors));
        var shown = PatchCorrection.Apply(new PatchRequest { Name = "w", R = 1023, G = 1023, B = 1023, InputMax = 1023, Range = SignalRange.Full }, cube);
        Assert.Equal(512, shown.R, 0);
    }

    [Fact]
    public void Dolby_vision_patches_are_refused()
    {
        var cube = CubeFile.Parse(CubeText(3, (r, g, b) => (r, g, b)));
        Assert.Throws<PatternGeneratorException>(() => PatchCorrection.Apply(new PatchRequest { Name = "dv", R = 1, G = 1, B = 1, InputMax = 4095, Signal = SignalMode.DolbyVision }, cube));
    }

    /// <summary>A 2-point madVR .3dlut with every node at <paramref name="raw"/>, its parameters, and optional cal1 ramps.</summary>
    private static byte[] Madvr(string parameters, ushort raw, ushort[]? cal = null)
    {
        var text = System.Text.Encoding.ASCII.GetBytes(parameters + "\0");
        int lutOffset = 96 + text.Length, lutBytes = 8 * 6;
        var file = new byte[lutOffset + lutBytes + (cal is null ? 0 : 16 + 1536)];
        void U32(int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), v);
        System.Text.Encoding.ASCII.GetBytes("3DLT").CopyTo(file, 0);
        U32(4, 1);
        U32(48, 1); U32(52, 1); U32(56, 1);
        U32(64, 16);
        U32(72, 96); U32(76, (uint)text.Length);
        U32(80, (uint)lutOffset); U32(88, (uint)lutBytes); U32(92, (uint)lutBytes);
        text.CopyTo(file, 96);
        for (int i = 0; i < 24; i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(lutOffset + i * 2), raw);
        if (cal is not null)
        {
            int at = lutOffset + lutBytes;
            System.Text.Encoding.ASCII.GetBytes("cal1").CopyTo(file, at);
            U32(at + 8, 256); U32(at + 12, 2);
            for (int i = 0; i < 768; i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 16 + i * 2), cal[i]);
        }
        return file;
    }

    [Fact]
    public void A_full_range_madvr_output_is_read_as_full_range()
    {
        // Every node at half of 0..65535: full-range output reads as signal 0.5, not (128 - 16) / 219.
        var full = CubeFile.From3dlut(Madvr("Input_Range 0 255\r\nOutput_Range 0 255\r\n", 32768), 3);
        Assert.Equal(0.5, full.At(1, 1, 1)[0], 3);
        var video = CubeFile.From3dlut(Madvr("", 128 * 256), 3);
        Assert.Equal((128 - 16) / 219.0, video.At(1, 1, 1)[0], 6);
        Assert.False(full.Pq);
        Assert.Null(full.Calibration);
    }

    [Fact]
    public void Madvr_calibration_ramps_apply_to_every_output()
    {
        var halve = Enumerable.Range(0, 768).Select(i => (ushort)(i % 256 * 257 / 2)).ToArray();
        var cube = CubeFile.From3dlut(Madvr("Input_Range 0 255\r\nOutput_Range 0 255\r\n", 65535, halve), 3);
        Assert.NotNull(cube.Calibration);
        var shown = PatchCorrection.Apply(new PatchRequest { Name = "w", R = 255, G = 255, B = 255, InputMax = 255, Range = SignalRange.Full }, cube);
        Assert.InRange(shown.R, 510, 512);
    }

    [Fact]
    public void A_pq_madvr_lut_refuses_sdr_patches_and_an_sdr_lut_refuses_hdr10()
    {
        var pq = CubeFile.From3dlut(Madvr("Input_Transfer_Function PQ\r\n", 32768), 3);
        Assert.True(pq.Pq);
        var sdrPatch = new PatchRequest { Name = "p", R = 100, G = 100, B = 100, InputMax = 255 };
        var hdrPatch = new PatchRequest { Name = "p", R = 500, G = 500, B = 500, InputMax = 1023, Range = SignalRange.Limited, Signal = SignalMode.Hdr10 };
        Assert.Contains("HDR (PQ)", Assert.Throws<PatternGeneratorException>(() => PatchCorrection.Apply(sdrPatch, pq)).Message);
        PatchCorrection.Apply(hdrPatch, pq);
        var sdr = CubeFile.From3dlut(Madvr("", 32768), 3);
        Assert.Contains("SDR content", Assert.Throws<PatternGeneratorException>(() => PatchCorrection.Apply(hdrPatch, sdr)).Message);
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
