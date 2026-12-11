using Tpgc.Core.Patterns;
using Tpgc.Lg.Patterns;
using Xunit;

namespace Tpgc.Lg.Tests;

public sealed class LgPictureModeClipsTests
{
    [Theory]
    [InlineData(SignalMode.Sdr, null, "1 SDR (BT.709).mp4")]
    [InlineData(SignalMode.Hdr10, null, "2 HDR10 (1000 nits).mp4")]
    [InlineData(SignalMode.Hdr10, 600.0, "2 HDR10 (1000 nits).mp4")]
    [InlineData(SignalMode.Hdr10, 1500.0, "2 HDR10 (1000 nits).mp4")]
    [InlineData(SignalMode.Hdr10, 2500.0, "3 HDR10 (4000 nits).mp4")]
    [InlineData(SignalMode.Hdr10, 10000.0, "3 HDR10 (4000 nits).mp4")]
    [InlineData(SignalMode.Hlg, null, "4 HLG.mp4")]
    [InlineData(SignalMode.DolbyVision, null, "5 Dolby Vision (profile 5).mp4")]
    public void Each_signal_mode_has_its_clip(SignalMode signal, double? peak, string expected)
    {
        var clip = LgPictureModeClips.For(signal, peak);
        Assert.Equal(expected, clip.FileName);
        Assert.Equal(signal, clip.Signal);
    }

    [Fact]
    public void Only_dolby_vision_offers_the_other_profile()
    {
        var dv = LgPictureModeClips.For(SignalMode.DolbyVision);
        Assert.Equal(["6 Dolby Vision (profile 8.1).mp4"], LgPictureModeClips.Alternatives(dv).Select(c => c.FileName));
        Assert.Empty(LgPictureModeClips.Alternatives(LgPictureModeClips.For(SignalMode.Hdr10)));
    }

    [Fact]
    public async Task Copying_puts_every_clip_in_one_folder_on_the_stick_and_skips_copies_already_there()
    {
        var root = Path.Combine(Path.GetTempPath(), "tpgc-clips-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "ModeClips");
        var stick = Path.Combine(root, "stick");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(stick);
        try
        {
            foreach (var clip in LgPictureModeClips.All)
                await File.WriteAllTextAsync(Path.Combine(source, clip.FileName), clip.Label);

            var copied = new List<string>();
            var target = await LgPictureModeClips.CopyAsync(source, stick, new SyncProgress(copied.Add));
            Assert.Equal(Path.Combine(stick, LgPictureModeClips.UsbFolderName), target);
            Assert.Equal(LgPictureModeClips.All.Count, copied.Count);
            Assert.Empty(LgPictureModeClips.Missing(target));
            Assert.Empty(Directory.GetFiles(target, "*.part"));

            copied.Clear();
            await LgPictureModeClips.CopyAsync(source, stick, new SyncProgress(copied.Add));
            Assert.Empty(copied);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Copying_refuses_an_installation_without_the_clips()
    {
        var root = Path.Combine(Path.GetTempPath(), "tpgc-clips-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => LgPictureModeClips.CopyAsync(root, root));
            Assert.False(Directory.Exists(Path.Combine(root, LgPictureModeClips.UsbFolderName)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
