using System.Globalization;
using System.Text.Json.Nodes;

namespace Tpgc.Lg.Calibration.Greyscale;

/// <summary>How a greyscale step relates to the TV's 22-point white balance.</summary>
public enum LgWhiteBalanceTargetKind
{
    /// <summary>The step is one of the 22 points: its R, G, B (and Brightness) can be changed.</summary>
    Adjustable,

    /// <summary>The step is black: shown, never written.</summary>
    ReadOnly,

    /// <summary>The step has no white-balance point.</summary>
    Unsupported,
}

/// <summary>The white-balance point a greyscale step maps to.</summary>
/// <param name="Kind">Whether the point can be changed.</param>
/// <param name="Index">Index of the point in its tables (22 menu points, or the 1D LUT slots), or -1.</param>
/// <param name="Percent">The step level in percent.</param>
/// <param name="DdcLayout">
/// The 1D LUT slot layout when the point is written as a 1D LUT upload in calibration mode (the
/// LG 26-point and HDR ladders, and sets that take white balance only that way); null for the
/// TV's 22-point white-balance menu.
/// </param>
public sealed record LgWhiteBalanceTarget(LgWhiteBalanceTargetKind Kind, int Index, double Percent, LgDdcLayout? DdcLayout = null)
{
    /// <summary>The level as the TV's menu names it, for example "7.5%".</summary>
    public string Label => LgWhiteBalancePoints.FormatPercent(Percent) + "%";

    public bool IsAdjustable => Kind == LgWhiteBalanceTargetKind.Adjustable;

    /// <summary>True when the point is a 1D LUT slot rather than a 22-point menu entry.</summary>
    public bool IsDdc => DdcLayout is not null;
}

/// <summary>
/// The TV's 22-point white balance (whiteBalanceRed/Green/Blue and the per-point Brightness,
/// adjustingLuminance): which greyscale step drives which point, and the picture-settings write
/// that changes one channel of one point by whole menu units.
/// </summary>
public static class LgWhiteBalancePoints
{
    /// <summary>The 22 point levels in percent, in table order.</summary>
    public static readonly IReadOnlyList<double> Levels =
        [2.5, 5, 7.5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100];

    /// <summary>One press of ▲ or ▼ moves the value this many menu units.</summary>
    public const int MenuStep = 1;

    /// <summary>The picture settings read for the controls.</summary>
    public static readonly IReadOnlyList<string> PictureKeys =
        ["pictureMode", "whiteBalanceMethod", "whiteBalanceIre", "whiteBalanceRed", "whiteBalanceGreen", "whiteBalanceBlue", "adjustingLuminance"];

    /// <summary>The setting key of a channel: r, g, b or lum (Brightness).</summary>
    public static string SettingKey(string channel) => channel.ToLowerInvariant() switch
    {
        "r" => "whiteBalanceRed",
        "g" => "whiteBalanceGreen",
        "b" => "whiteBalanceBlue",
        "l" or "lum" or "brightness" => "adjustingLuminance",
        _ => "",
    };

    /// <summary>The operator's name for a channel.</summary>
    public static string ChannelLabel(string channel) => SettingKey(channel) switch
    {
        "adjustingLuminance" => "Brightness",
        "" => "LG value",
        _ => channel.ToUpperInvariant(),
    };

    /// <summary>The point a greyscale step at this level drives.</summary>
    public static LgWhiteBalanceTarget Target(double percent)
    {
        for (int i = 0; i < Levels.Count; i++)
            if (Math.Abs(Levels[i] - percent) < 0.001)
                return new LgWhiteBalanceTarget(LgWhiteBalanceTargetKind.Adjustable, i, Levels[i]);
        return Math.Abs(percent) < 0.001
            ? new LgWhiteBalanceTarget(LgWhiteBalanceTargetKind.ReadOnly, -1, 0)
            : new LgWhiteBalanceTarget(LgWhiteBalanceTargetKind.Unsupported, -1, percent);
    }

    /// <summary>
    /// The point a greyscale step drives: with a 1D LUT layout, the slot of that layout at the
    /// step's level (100 % shares the 99 % slot in SDR); without one, the 22-point menu entry.
    /// </summary>
    public static LgWhiteBalanceTarget Target(double percent, LgDdcLayout? ddcLayout)
    {
        if (ddcLayout is not { } layout) return Target(percent);
        var slot = LgDdcWhiteBalance.SlotFor(layout, percent);
        if (slot >= 0)
            return new LgWhiteBalanceTarget(LgWhiteBalanceTargetKind.Adjustable, slot, percent, layout);
        return Math.Abs(percent) < 0.001
            ? new LgWhiteBalanceTarget(LgWhiteBalanceTargetKind.ReadOnly, -1, 0, layout)
            : new LgWhiteBalanceTarget(LgWhiteBalanceTargetKind.Unsupported, -1, percent, layout);
    }

    /// <summary>A value as a whole menu unit inside the menu's ±50 range.</summary>
    public static int MenuValue(double value) =>
        double.IsFinite(value) ? (int)Math.Round(Math.Clamp(value, -50, 50), MidpointRounding.AwayFromZero) : 0;

    /// <summary>A menu value with its sign, as the TV shows it.</summary>
    public static string Format(int value) => value > 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A level without trailing zeros: 2.5, 5, 100.</summary>
    public static string FormatPercent(double percent) => percent.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>True when the TV returned the table for this key.</summary>
    public static bool Supports(JsonObject? picture, string key) => picture?[key] is JsonArray;

    /// <summary>The value of one point of a table, or null when the TV did not return it.</summary>
    public static int? Read(JsonObject? picture, string key, int index)
    {
        if (picture?[key] is not JsonArray table || index < 0 || index >= table.Count) return null;
        return Number(table[index]) is { } v ? MenuValue(v) : null;
    }

    /// <summary>
    /// The settings to send to change one channel of a point to <paramref name="value"/>: the
    /// method and level of the point and all four tables, the changed one with the new value.
    /// Null when the TV's table for the channel does not reach the point.
    /// </summary>
    public static JsonObject? BuildWrite(JsonObject picture, LgWhiteBalanceTarget target, string channel, int value)
    {
        var key = SettingKey(channel);
        if (!target.IsAdjustable || key.Length == 0) return null;
        if (picture[key] is not JsonArray source || target.Index >= source.Count) return null;
        var settings = new JsonObject
        {
            ["whiteBalanceMethod"] = "22",
            ["whiteBalanceIre"] = FormatPercent(target.Percent),
        };
        foreach (var name in new[] { "whiteBalanceRed", "whiteBalanceGreen", "whiteBalanceBlue", "adjustingLuminance" })
        {
            if (picture[name] is not JsonArray table) continue;
            var copy = new JsonArray(table.Select(entry => (JsonNode?)JsonValue.Create(MenuValue(Number(entry) ?? 0))).ToArray());
            if (name == key) copy[target.Index] = JsonValue.Create(MenuValue(value));
            settings[name] = copy;
        }
        return settings;
    }

    /// <summary>The picture after an accepted write: the old picture with the written settings.</summary>
    public static JsonObject Merge(JsonObject picture, JsonObject settings)
    {
        var merged = (JsonObject)picture.DeepClone();
        foreach (var pair in settings) merged[pair.Key] = pair.Value?.DeepClone();
        return merged;
    }

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<double>(out var d)) return d;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return null;
    }
}
