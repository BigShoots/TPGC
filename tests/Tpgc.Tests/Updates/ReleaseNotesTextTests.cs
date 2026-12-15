using Tpgc.Core.Updates;

namespace Tpgc.Tests.Updates;

public class ReleaseNotesTextTests
{
    [Fact]
    public void Headings_links_emphasis_and_bullets_become_plain_text()
    {
        var markdown = "### Overview\r\n\r\nPatch size is **new**. See the [macOS test build](https://example.test/tag/v1) and `Help > Check for Updates`.\r\n\r\n\r\n\r\n- First item\r\n* Second item\r\n  - Nested";

        var plain = ReleaseNotesText.ToPlain(markdown);

        Assert.Equal("Overview\n\nPatch size is new. See the macOS test build and Help > Check for Updates.\n\n• First item\n• Second item\n  • Nested", plain);
    }

    [Fact]
    public void Code_blocks_keep_their_lines_and_lose_the_fences()
    {
        Assert.Equal("Run:\ndotnet build **x**", ReleaseNotesText.ToPlain("Run:\n```\ndotnet build **x**\n```"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void Empty_notes_give_an_empty_string(string? markdown) => Assert.Equal("", ReleaseNotesText.ToPlain(markdown));

    [Fact]
    public void A_bare_address_link_shows_the_address_once()
    {
        Assert.Equal("https://example.test/a", ReleaseNotesText.ToPlain("[https://example.test/a](https://example.test/a)"));
    }
}
