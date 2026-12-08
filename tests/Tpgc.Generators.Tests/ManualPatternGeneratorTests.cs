using Tpgc.Core.Patterns;
using Tpgc.Generators.Manual;
using Xunit;

namespace Tpgc.Generators.Tests;

public class ManualPatternGeneratorTests
{
    private sealed class ScriptedPrompt(params bool[] answers) : IManualPatchPrompt
    {
        private int _next;
        public List<ManualPatch> Asked { get; } = [];

        public Task<bool> AskAsync(ManualPatch patch, CancellationToken cancellationToken)
        {
            Asked.Add(patch);
            return Task.FromResult(_next < answers.Length ? answers[_next++] : true);
        }
    }

    private static PatchRequest Grey(double code, int max = 255, SignalRange range = SignalRange.Full) =>
        new() { R = code, G = code, B = code, InputMax = max, Range = range };

    [Fact]
    public async Task Each_patch_is_asked_for_and_the_show_waits_for_the_answer()
    {
        var prompt = new ScriptedPrompt();
        await using var generator = new ManualPatternGenerator(prompt);
        await generator.ConnectAsync();
        await generator.ShowPatchAsync(Grey(191));
        await generator.ShowPatchAsync(Grey(255));
        Assert.Equal(["Grey 74.9%", "White"], prompt.Asked.Select(p => p.Title));
    }

    [Fact]
    public async Task The_patch_already_on_screen_is_not_asked_for_again()
    {
        var prompt = new ScriptedPrompt();
        await using var generator = new ManualPatternGenerator(prompt);
        await generator.ConnectAsync();
        await generator.ShowPatchAsync(Grey(128));
        await generator.ShowPatchAsync(Grey(128) with { Name = "again" });
        Assert.Single(prompt.Asked);

        // After a clear, or with another layout, it is asked for again.
        await generator.ClearAsync();
        await generator.ShowPatchAsync(Grey(128));
        await generator.ShowPatchAsync(Grey(128) with { WindowPercent = 100 });
        Assert.Equal(3, prompt.Asked.Count);
    }

    [Fact]
    public async Task Stopping_at_the_request_cancels_the_run()
    {
        var prompt = new ScriptedPrompt(false);
        await using var generator = new ManualPatternGenerator(prompt);
        await generator.ConnectAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generator.ShowPatchAsync(Grey(64)));

        // The patch was never confirmed, so the same one is asked for again.
        await generator.ShowPatchAsync(Grey(64));
        Assert.Equal(2, prompt.Asked.Count);
    }

    [Fact]
    public async Task A_patch_before_start_is_refused()
    {
        await using var generator = new ManualPatternGenerator(new ScriptedPrompt());
        await Assert.ThrowsAsync<PatternGeneratorException>(() => generator.ShowPatchAsync(Grey(64)));
    }

    [Fact]
    public void Full_range_codes_also_give_the_8_bit_video_levels()
    {
        var patch = ManualPatchText.Describe(Grey(255 * 0.5));
        Assert.Equal("R 127.5  G 127.5  B 127.5  (8-bit, full range 0–255)", patch.Codes);
        Assert.Equal("8-bit video levels: 126, 126, 126", patch.VideoLevels);
        Assert.Equal("10% window on black", patch.Layout);
        Assert.Equal("SDR", patch.Signal);
    }

    [Fact]
    public void Eight_bit_video_range_codes_need_no_second_line()
    {
        var patch = ManualPatchText.Describe(Grey(126, range: SignalRange.Limited));
        Assert.Equal("Grey 50.2%", patch.Title);
        Assert.Equal("R 126  G 126  B 126  (8-bit, video range 16–235)", patch.Codes);
        Assert.Equal("", patch.VideoLevels);
    }

    [Fact]
    public void Ten_bit_hdr_patches_name_the_signal_and_the_video_levels()
    {
        var patch = ManualPatchText.Describe(new PatchRequest
        {
            R = 940, G = 64, B = 64, InputMax = 1023, Range = SignalRange.Limited, Signal = SignalMode.Hdr10, WindowPercent = 100,
        });
        Assert.Equal("Red 100%", patch.Title);
        Assert.Equal("R 940  G 64  B 64  (10-bit, video range 64–940)", patch.Codes);
        Assert.Equal("8-bit video levels: 235, 16, 16", patch.VideoLevels);
        Assert.Equal("Full field", patch.Layout);
        Assert.Equal("HDR10 (PQ)", patch.Signal);
    }

    [Theory]
    [InlineData(255, 255, 0, "Yellow 100%")]
    [InlineData(0, 191.25, 191.25, "Cyan 75%")]
    [InlineData(255, 0, 255, "Magenta 100%")]
    [InlineData(0, 0, 0, "Black")]
    [InlineData(200, 100, 50, "Colour R 78.4% G 39.2% B 19.6%")]
    public void Titles_name_greys_primaries_and_secondaries(double r, double g, double b, string title) =>
        Assert.Equal(title, ManualPatchText.Describe(new PatchRequest { R = r, G = g, B = b }).Title);

    [Fact]
    public void The_patch_name_is_kept_beside_the_title()
    {
        var patch = ManualPatchText.Describe(Grey(255) with { Name = "Peak white" });
        Assert.Equal("White (Peak white)", patch.Title);
    }

    [Fact]
    public void Surrounds_are_described()
    {
        Assert.Equal("10% window at 18% average picture level",
            ManualPatchText.Describe(Grey(128) with { AplPercent = 18 }).Layout);
        Assert.Equal("10% window on a 50.2% grey background",
            ManualPatchText.Describe(Grey(255) with { Background = new PatchColor(128, 128, 128) }).Layout);
    }
}
