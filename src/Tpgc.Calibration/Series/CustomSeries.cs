using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

/// <summary>Whether a custom series is a greyscale or a colour series.</summary>
public enum CustomSeriesCategory
{
    Greyscale,
    Color,
}

/// <summary>
/// One patch of a custom series, with 8-bit and 10-bit codes, optional native 12-bit codes,
/// and optional explicit targets. A blank target is derived from the codes.
/// </summary>
public sealed record CustomSeriesPatch
{
    public string Name { get; init; } = "";
    public int R8 { get; init; }
    public int G8 { get; init; }
    public int B8 { get; init; }
    public int R10 { get; init; }
    public int G10 { get; init; }
    public int B10 { get; init; }
    public int? R12 { get; init; }
    public int? G12 { get; init; }
    public int? B12 { get; init; }

    /// <summary>Target luminance in cd/m2, or null to derive it from the codes.</summary>
    public double? TargetNits { get; init; }

    /// <summary>Target chromaticity, or null (both) to derive it from the codes.</summary>
    public double? TargetX { get; init; }
    public double? TargetY { get; init; }

    public bool IsNeutral => R8 == G8 && G8 == B8 && R10 == G10 && G10 == B10
        && (R12 ?? CustomSeriesCodes.To12(R10)) == (G12 ?? CustomSeriesCodes.To12(G10))
        && (G12 ?? CustomSeriesCodes.To12(G10)) == (B12 ?? CustomSeriesCodes.To12(B10));

    /// <summary>A patch from 8-bit codes; the 10-bit codes follow.</summary>
    public static CustomSeriesPatch From8(string name, double r, double g, double b) =>
        Sanitize(name, 0, [r, g, b], [null, null, null]);

    /// <summary>A patch from 10-bit codes; the 8-bit codes follow.</summary>
    public static CustomSeriesPatch From10(string name, double r, double g, double b) =>
        Sanitize(name, 0, [null, null, null], [r, g, b]);

    /// <summary>
    /// Cleans a patch the way the PGenerator+ store does: the name loses brackets, braces, quotes,
    /// backslashes and commas and is cut to 40 characters (blank becomes "Patch n"); for each channel
    /// the deepest provided code determines the other depths; target luminance accepts 0 to 10000,
    /// and target chromaticity requires both coordinates.
    /// </summary>
    public static CustomSeriesPatch Sanitize(string? name, int index, double?[] codes8, double?[] codes10,
        double? targetNits = null, double? targetX = null, double? targetY = null, double?[]? codes12 = null)
    {
        ArgumentNullException.ThrowIfNull(codes8);
        ArgumentNullException.ThrowIfNull(codes10);
        var c8 = new int[3];
        var c10 = new int[3];
        var c12 = new int?[3];
        for (var i = 0; i < 3; i++)
        {
            var ten = i < codes10.Length ? codes10[i] : null;
            var eight = i < codes8.Length ? codes8[i] : null;
            if (codes12 is not null && i < codes12.Length && codes12[i] is { } native && double.IsFinite(native))
            {
                int code = CustomSeriesCodes.Clamp(native, 4095);
                c12[i] = code;
                c10[i] = CustomSeriesCodes.Clamp(code / 4.0, 1023);
                c8[i] = CustomSeriesCodes.Clamp(code / 16.0, 255);
            }
            else if (ten is { } t && double.IsFinite(t))
            {
                c10[i] = CustomSeriesCodes.Clamp(t, 1023);
                c8[i] = CustomSeriesCodes.To8(c10[i]);
            }
            else
            {
                c8[i] = CustomSeriesCodes.Clamp(eight ?? 0, 255);
                c10[i] = CustomSeriesCodes.To10(c8[i]);
            }
        }
        double? nits = targetNits is { } n && double.IsFinite(n) && n >= 0 ? Math.Min(10000, n) : null;
        double? x = null, y = null;
        if (targetX is { } tx && targetY is { } ty && double.IsFinite(tx) && double.IsFinite(ty) && tx >= 0 && ty > 0 && tx + ty <= 1)
        {
            x = tx;
            y = ty;
        }
        return new CustomSeriesPatch
        {
            Name = CleanPatchName(name, index),
            R8 = c8[0], G8 = c8[1], B8 = c8[2],
            R10 = c10[0], G10 = c10[1], B10 = c10[2],
            R12 = c12[0], G12 = c12[1], B12 = c12[2],
            TargetNits = nits,
            TargetX = x,
            TargetY = y,
        };
    }

    /// <summary>The same patch cleaned again (name rules, code limits, target limits).</summary>
    public CustomSeriesPatch Sanitized(int index) =>
        Sanitize(Name, index, [R8, G8, B8], [R10, G10, B10], TargetNits, TargetX, TargetY, [R12, G12, B12]);

    internal static string CleanPatchName(string? name, int index)
    {
        var clean = Regex.Replace(name ?? "", "[\\[\\]{}\"\\\\,]", "");
        if (clean.Length > 40) clean = clean[..40];
        clean = clean.Trim();
        return clean.Length > 0 ? clean : "Patch " + index.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>A user-defined list of patches, scoped to a signal mode and a code range.</summary>
public sealed record CustomPatchSeries
{
    /// <summary>Series id, from 1001 up, so it never collides with a built-in point count.</summary>
    public int Id { get; init; }

    public string Name { get; init; } = "";

    public CustomSeriesCategory Category { get; init; }

    /// <summary>Signal mode key: "sdr", "hdr" (HDR10 and HLG) or "dv".</summary>
    public string Mode { get; init; } = "sdr";

    /// <summary>Range the codes are written for: "limited", "full", or "" (untagged: any range).</summary>
    public string Range { get; init; } = "";

    public IReadOnlyList<CustomSeriesPatch> Patches { get; init; } = [];

    /// <summary>"Greyscale" or "Color".</summary>
    public string CategoryLabel => Category == CustomSeriesCategory.Color ? "Color" : "Greyscale";

    /// <summary>"Full", "Limited" or "Any".</summary>
    public string RangeLabel => CustomSeriesKeys.RangeLabel(Range);

    /// <summary>Dolby Vision series match either source range independently of the HDMI carrier.</summary>
    public bool Matches(string modeKey, string rangeKey) =>
        Mode == modeKey && (Mode == "dv" || Range.Length == 0 || Range == rangeKey);
}

/// <summary>Conversions between patch code depths.</summary>
public static class CustomSeriesCodes
{
    /// <summary>Rounds like JavaScript's Math.round: halves go up.</summary>
    public static double RoundHalfUp(double value) => Math.Floor(value + 0.5);

    /// <summary>A code rounded and kept within 0..max; anything not a number becomes 0.</summary>
    public static int Clamp(double value, int max)
    {
        if (!double.IsFinite(value)) return 0;
        return (int)Math.Max(0, Math.Min(max, RoundHalfUp(value)));
    }

    /// <summary>8-bit to 10-bit: four times the code, except that 255 maps to 1023 so full scale stays reachable.</summary>
    public static int To10(int code8)
    {
        var code = Clamp(code8, 255);
        return code == 255 ? 1023 : code * 4;
    }

    /// <summary>10-bit to 12-bit, preserving the full-scale endpoint.</summary>
    public static int To12(int code10)
    {
        var code = Clamp(code10, 1023);
        return code == 1023 ? 4095 : code * 4;
    }

    /// <summary>10-bit to 8-bit: a quarter of the code, rounded, at most 255.</summary>
    public static int To8(int code10) => (int)Math.Min(255, RoundHalfUp(Clamp(code10, 1023) / 4.0));
}

/// <summary>Signal mode and range keys of the custom series store.</summary>
public static class CustomSeriesKeys
{
    /// <summary>"hdr" for HDR10 and HLG, "dv" for Dolby Vision, otherwise "sdr".</summary>
    public static string Mode(SignalMode mode) => mode switch
    {
        SignalMode.Hdr10 or SignalMode.Hlg => "hdr",
        SignalMode.DolbyVision => "dv",
        _ => "sdr",
    };

    /// <summary>Normalises a stored mode: hdr10, hlg and hdr are "hdr", dv is "dv", anything else "sdr".</summary>
    public static string Mode(string? mode)
    {
        var m = (mode ?? "").Trim().ToLowerInvariant();
        if (m is "hdr10" or "hlg" or "hdr") return "hdr";
        return m == "dv" ? "dv" : "sdr";
    }

    /// <summary>Normalises a range tag: full/pc/extended are "full", limited/legal/video/tv "limited", else "".</summary>
    public static string Range(string? range)
    {
        var r = (range ?? "").Trim().ToLowerInvariant();
        if (r is "full" or "pc" or "extended") return "full";
        if (r is "limited" or "legal" or "video" or "tv") return "limited";
        return "";
    }

    public static string Range(SignalRange range) => range == SignalRange.Limited ? "limited" : "full";

    public static string RangeLabel(string? range) => Range(range) switch
    {
        "full" => "Full",
        "limited" => "Limited",
        _ => "Any",
    };
}
