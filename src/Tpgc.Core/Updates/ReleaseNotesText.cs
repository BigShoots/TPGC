using System.Text.RegularExpressions;

namespace Tpgc.Core.Updates;

/// <summary>
/// Turns the Markdown of a release description into plain text for a text box: headings lose
/// their marks, links show their text, emphasis marks go and list items get a bullet.
/// </summary>
public static partial class ReleaseNotesText
{
    public static string ToPlain(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>(lines.Length);
        bool inCode = false;
        foreach (var raw in lines)
        {
            if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                output.Add(raw);
                continue;
            }
            var line = Heading().Replace(raw, "");
            line = Bullet().Replace(line, "$1• ");
            line = Image().Replace(line, "$1");
            line = Link().Replace(line, m => m.Groups[1].Value == m.Groups[2].Value ? m.Groups[2].Value : m.Groups[1].Value);
            line = Bold().Replace(line, "$2");
            line = Code().Replace(line, "$1");
            output.Add(line.TrimEnd());
        }
        return BlankRuns().Replace(string.Join("\n", output), "\n\n").Trim();
    }

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(\s*)[-*+]\s+")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex Image();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)[^)]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"(\*\*|__)(.+?)\1")]
    private static partial Regex Bold();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex Code();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankRuns();
}
