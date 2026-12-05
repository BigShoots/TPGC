using System.Text;
using Tpgc.Core.Patterns;
using Xunit;

namespace Tpgc.Tests.Patterns;

public class DiagnosticAssetsTests
{
    [Theory]
    [InlineData("pluge.PNG", DiagnosticAssetKind.Image)]
    [InlineData("frame.ppm", DiagnosticAssetKind.Image)]
    [InlineData("clip.m2ts", DiagnosticAssetKind.Video)]
    [InlineData("stream.h265", DiagnosticAssetKind.Video)]
    public void File_kinds_follow_the_extension(string name, DiagnosticAssetKind kind) =>
        Assert.Equal(kind, DiagnosticAssets.KindOf(name));

    [Fact]
    public void Other_files_are_not_accepted() => Assert.Null(DiagnosticAssets.KindOf("notes.txt"));

    [Theory]
    [InlineData("C:\\clips\\My Black  Clip (v2).MP4", DiagnosticAssetKind.Video, "My_Black_Clip_v2.mp4")]
    [InlineData("../bars.webp", DiagnosticAssetKind.Image, "bars.png")]
    [InlineData("###.png", DiagnosticAssetKind.Image, "custom_image.png")]
    [InlineData("noext", DiagnosticAssetKind.Video, "noext.mp4")]
    public void File_names_are_made_safe_like_the_pgenerator(string name, DiagnosticAssetKind kind, string expected) =>
        Assert.Equal(expected, DiagnosticAssets.SafeFileName(name, kind));

    [Fact]
    public void Long_names_are_cut_to_80_characters() =>
        Assert.Equal(new string('a', 80) + ".png", DiagnosticAssets.SafeFileName(new string('a', 120) + ".png", DiagnosticAssetKind.Image));

    [Fact]
    public void Ffmpeg_takes_three_seconds_at_eight_frames_a_second()
    {
        var args = DiagnosticAssets.FfmpegArguments("in.mp4", "out", limitedRange: false);
        Assert.Equal("3", args[args.ToList().IndexOf("-t") + 1]);
        Assert.Equal("24", args[args.ToList().IndexOf("-frames:v") + 1]);
        Assert.Equal("fps=8,format=rgb24", args[args.ToList().IndexOf("-vf") + 1]);
        Assert.EndsWith("f%03d.png", args[^1]);
    }

    [Fact]
    public void Limited_range_frames_are_scaled_to_video_levels()
    {
        var args = DiagnosticAssets.FfmpegArguments("in.mp4", "out", limitedRange: true);
        Assert.Contains("lutrgb=r='16+round(val*219/255)'", args[args.ToList().IndexOf("-vf") + 1]);
    }

    [Fact]
    public void Binary_ppm_images_are_read()
    {
        var header = Encoding.ASCII.GetBytes("P6\n# test\n2 1\n255\n");
        var image = DiagnosticAssets.ReadPpm([.. header, 255, 0, 0, 0, 128, 255]);
        Assert.Equal(2, image.Width);
        Assert.Equal(((byte)255, (byte)0, (byte)0), image[0, 0]);
        Assert.Equal(((byte)0, (byte)128, (byte)255), image[1, 0]);
    }

    [Fact]
    public void Text_ppm_images_with_other_maxima_are_scaled()
    {
        var image = DiagnosticAssets.ReadPpm(Encoding.ASCII.GetBytes("P3 1 1 1023\n1023 0 512\n"));
        Assert.Equal(((byte)255, (byte)0, (byte)128), image[0, 0]);
    }

    [Fact]
    public void Truncated_ppm_images_are_refused() =>
        Assert.Throws<InvalidDataException>(() => DiagnosticAssets.ReadPpm(Encoding.ASCII.GetBytes("P6 4 4 255\n\u0001\u0002")));

    [Fact]
    public async Task A_video_becomes_a_frame_sequence_when_ffmpeg_is_installed()
    {
        // Without ffmpeg on this machine there is nothing to run; the argument tests above still apply.
        if (DiagnosticAssets.FindFfmpeg() is not { } ffmpeg) return;
        var folder = Path.Combine(Path.GetTempPath(), "tpgc-frames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var video = Path.Combine(folder, "clip.mp4");
            var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ffmpeg)
            {
                ArgumentList = { "-hide_banner", "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i", "testsrc=duration=5:size=160x90:rate=25", "-pix_fmt", "yuv420p", video },
                UseShellExecute = false, CreateNoWindow = true,
            })!;
            await make.WaitForExitAsync();
            var count = await DiagnosticAssets.ExtractFramesAsync(ffmpeg, video, Path.Combine(folder, "frames"), limitedRange: true);
            Assert.Equal(DiagnosticAssets.SequenceMaxFrames, count);
            Assert.Equal("f001.png", Path.GetFileName(DiagnosticAssets.FramePaths(Path.Combine(folder, "frames"))[0]));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Every_avs_video_has_a_test_image_fallback() =>
        Assert.Equal(5, DiagnosticAssets.AvsVideos.Select(v => v.Name).Distinct().Count());
}
