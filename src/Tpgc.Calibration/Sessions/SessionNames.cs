using System.Globalization;
using System.Text;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Sessions;

/// <summary>Names of calibration sessions: the default a new session gets and the cleaning of a typed one.</summary>
public static class SessionNames
{
    /// <summary>Longest session name kept.</summary>
    public const int MaxLength = 80;

    /// <summary>The output mode as a session name shows it.</summary>
    public static string ModeLabel(SignalMode signal) => signal switch
    {
        SignalMode.Hdr10 => "HDR10",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };

    /// <summary>
    /// "2026-12-07 HDR10 OLED65C2": the local date, the output mode and the display when it is
    /// known (an empty display is left out).
    /// </summary>
    public static string Default(DateTime local, SignalMode signal, string? display)
    {
        var parts = new[] { local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ModeLabel(signal), Clean(display) };
        var name = string.Join(' ', parts.Where(p => p.Length > 0));
        return name.Length > MaxLength ? name[..MaxLength].TrimEnd() : name;
    }

    /// <summary>A typed name with control characters and runs of white space made single spaces, trimmed and cut to <see cref="MaxLength"/>.</summary>
    public static string Clean(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var space = char.IsControl(c) || char.IsWhiteSpace(c);
            if (space && (text.Length == 0 || text[^1] == ' ')) continue;
            text.Append(space ? ' ' : c);
        }
        var cleaned = text.ToString().Trim();
        return cleaned.Length > MaxLength ? cleaned[..MaxLength].TrimEnd() : cleaned;
    }
}
