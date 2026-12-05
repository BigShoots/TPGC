using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Tests.Patterns;

public class DiagnosticPatternsTests
{
    [Theory]
    [InlineData(DiagnosticPattern.BlackClipping)]
    [InlineData(DiagnosticPattern.WhiteClipping)]
    [InlineData(DiagnosticPattern.ColorBars)]
    [InlineData(DiagnosticPattern.GrayRamp)]
    [InlineData(DiagnosticPattern.Overscan)]
    public void Every_pattern_renders_at_any_size(DiagnosticPattern pattern)
    {
        foreach (var (w, h) in new[] { (1920, 1080), (320, 180) })
        {
            var image = DiagnosticPatterns.Render(pattern, w, h);
            Assert.Equal(w * h * 3, image.Rgb.Length);
        }
        Assert.Equal(1920 * 1080 * 3, DiagnosticPatterns.Render(pattern, 1920, 1080, SignalMode.Hdr10).Rgb.Length);
    }

    [Fact]
    public void Black_clipping_bars_carry_their_level_on_black()
    {
        var image = DiagnosticPatterns.Render(DiagnosticPattern.BlackClipping, 1920, 1080);
        Assert.Equal((0, 0, 0), ((int, int, int))image[5, 5]);
        // Middle of the first and last bar slots, halfway down the panel.
        var panelX = (int)(1920 * 0.06);
        var slot = (1920 - 2 * panelX) / 13.0;
        var y = (int)(1080 * 0.18) + (int)(1080 * 0.48) / 2;
        Assert.Equal(2, image[(int)(panelX + slot / 2), y].R);
        Assert.Equal(25, image[(int)(panelX + slot * 12.5), y].R);
    }

    [Fact]
    public void Color_bars_start_with_75_percent_white_and_end_with_blue()
    {
        var image = DiagnosticPatterns.Render(DiagnosticPattern.ColorBars, 700, 400);
        Assert.Equal((191, 191, 191), ((int, int, int))image[50, 100]);
        Assert.Equal((0, 0, 191), ((int, int, int))image[650, 100]);
    }

    [Fact]
    public void Hdr10_levels_follow_pq()
    {
        var white = DiagnosticPatterns.WhiteClippingPqLevels();
        Assert.Equal(100, white[0].Nits);
        Assert.True(white.Zip(white.Skip(1)).All(p => p.Second.Code > p.First.Code));
        Assert.Equal((int)(TransferFunctions.PqEncode(1000) * 255 + 0.5), DiagnosticPatterns.PeakByte(SignalMode.Hdr10, 1000));
        var black = DiagnosticPatterns.BlackClippingPqLevels();
        Assert.Equal(13, black.Count);
        Assert.Equal(67, black[0].WireCode);
    }

    [Theory]
    [InlineData(DiagnosticPattern.BlackClipping, SignalMode.Sdr)]
    [InlineData(DiagnosticPattern.BlackClipping, SignalMode.Hdr10)]
    [InlineData(DiagnosticPattern.WhiteClipping, SignalMode.Sdr)]
    [InlineData(DiagnosticPattern.WhiteClipping, SignalMode.Hdr10)]
    [InlineData(DiagnosticPattern.ColorBars, SignalMode.Sdr)]
    [InlineData(DiagnosticPattern.GrayRamp, SignalMode.Hdr10)]
    public void Box_versions_fit_a_box_generator(DiagnosticPattern pattern, SignalMode mode)
    {
        var boxes = DiagnosticPatterns.Boxes(pattern, mode)!;
        Assert.InRange(boxes.Count, 1, 10);
        Assert.All(boxes, b =>
        {
            Assert.True(b.Width * 3840 >= 100 && b.Height * 2160 >= 56, $"{b} is too small");
            Assert.True(b.X + b.Width <= 1.0001 && b.Y + b.Height <= 1.0001);
        });
    }

    [Fact]
    public void Overscan_has_no_box_version()
    {
        Assert.Null(DiagnosticPatterns.Boxes(DiagnosticPattern.Overscan));
    }
}
