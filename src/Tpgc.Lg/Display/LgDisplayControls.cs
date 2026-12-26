using System.Globalization;
using System.Text.Json.Nodes;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Display;

/// <summary>How a display control is edited.</summary>
public enum LgDisplayControlKind
{
    /// <summary>A slider with a number box.</summary>
    Number,

    /// <summary>A drop-down list.</summary>
    Select,
}

/// <summary>One entry of the fixed list of picture controls the display-control grid starts from.</summary>
/// <param name="Key">The setting key.</param>
/// <param name="Label">The label shown to the operator.</param>
/// <param name="Kind">The fallback editor when the database has no schema.</param>
/// <param name="Minimum">The fallback minimum for a number.</param>
/// <param name="Maximum">The fallback maximum for a number.</param>
/// <param name="Options">The fallback options for a list.</param>
/// <param name="IsPanelLight">True for the merged panel-light cell.</param>
public sealed record LgDisplayControlItem(string Key, string Label, LgDisplayControlKind Kind, int Minimum = 0, int Maximum = 100, IReadOnlyList<string>? Options = null, bool IsPanelLight = false);

/// <summary>
/// Which of the three panel-light settings (backlight, OLED light, OLED pixel
/// brightness) the TV reports and accepts. The grid shows them as one cell.
/// </summary>
/// <param name="WireKey">The setting key the merged cell reads and writes, or empty when none reports a value.</param>
/// <param name="Label">The label of the merged cell.</param>
/// <param name="Readable">True when one of the settings reported a number.</param>
/// <param name="Writable">True when one of the reporting settings may be written.</param>
public sealed record LgPanelLightBinding(string WireKey, string Label, bool Readable, bool Writable);

/// <summary>One cell of the display-control grid, ready to show.</summary>
public sealed record LgDisplayControlCell
{
    /// <summary>The setting key the cell reads and writes.</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>The label shown to the operator.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>The editor to use.</summary>
    public LgDisplayControlKind Kind { get; init; }

    /// <summary>The slider minimum.</summary>
    public int Minimum { get; init; }

    /// <summary>The slider maximum.</summary>
    public int Maximum { get; init; } = 100;

    /// <summary>The list options, with an unknown current value first.</summary>
    public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();

    /// <summary>The value the TV reported, or null.</summary>
    public JsonNode? Value { get; init; }

    /// <summary>The value as text, or "--" when the TV reported none.</summary>
    public string DisplayValue { get; init; } = "--";

    /// <summary>The value as a number for the slider, clamped into range.</summary>
    public int NumberValue { get; init; }

    /// <summary>True when the cell may be used.</summary>
    public bool Supported { get; init; }

    /// <summary>Why the cell is unavailable, or a note about it; empty when there is nothing to say.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>True for the merged panel-light cell.</summary>
    public bool IsPanelLight { get; init; }
}

/// <summary>
/// Builds the display-control grid: the fixed list of picture controls,
/// filtered and retyped per TV from the capability database.
/// </summary>
public static class LgDisplayControls
{
    private static readonly string[] PanelLightKeys = ["backlight", "oledLight", "oledPixelBrightness"];

    /// <summary>The 32 controls the grid starts from, in display order.</summary>
    public static IReadOnlyList<LgDisplayControlItem> Items { get; } =
    [
        new("brightness", "Brightness", LgDisplayControlKind.Number),
        new("contrast", "Contrast", LgDisplayControlKind.Number),
        new("blackLevel", "Black Level / Range", LgDisplayControlKind.Select, Options: ["auto", "low", "high", "limited", "full"]),
        new("blackLevelAdjust", "Black Level Adjust", LgDisplayControlKind.Number),
        new("backlight", "Backlight", LgDisplayControlKind.Number),
        new("oledLight", "OLED Light", LgDisplayControlKind.Number),
        new("oledPixelBrightness", "OLED Pixel Brightness", LgDisplayControlKind.Number),
        new("peakBrightness", "Peak Brightness", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("color", "Colour", LgDisplayControlKind.Number),
        new("colorDepth", "Colour Depth", LgDisplayControlKind.Number),
        new("tint", "Tint", LgDisplayControlKind.Number, -50, 50),
        new("sharpness", "Sharpness", LgDisplayControlKind.Number, 0, 50),
        new("hSharpness", "H Sharpness", LgDisplayControlKind.Number, 0, 50),
        new("vSharpness", "V Sharpness", LgDisplayControlKind.Number, 0, 50),
        new("gamma", "Gamma", LgDisplayControlKind.Select, Options: ["low", "medium", "high1", "high2"]),
        new("colorTemperature", "Colour Temperature", LgDisplayControlKind.Number, -50, 50),
        new("colorGamut", "Colour Gamut", LgDisplayControlKind.Select, Options: ["auto", "native", "extended", "wide"]),
        new("energySaving", "Energy Saving", LgDisplayControlKind.Select, Options: ["off", "minimum", "medium", "maximum", "auto", "screenOff"]),
        new("dynamicContrast", "Dynamic Contrast", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("hdrDynamicToneMapping", "HDR Dynamic Tone Mapping", LgDisplayControlKind.Select, Options: ["off", "on", "hGiG"]),
        new("dynamicColor", "Dynamic Colour", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("localDimming", "Local Dimming", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("noiseReduction", "Noise Reduction", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high", "auto"]),
        new("mpegNoiseReduction", "MPEG Noise Reduction", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high", "auto"]),
        new("smoothGradation", "Smooth Gradation", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("superResolution", "Super Resolution", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("realCinema", "Real Cinema", LgDisplayControlKind.Select, Options: ["off", "on"]),
        new("eyeComfortMode", "Eye Comfort Mode", LgDisplayControlKind.Select, Options: ["off", "on"]),
        new("blackFrameInsertion", "Black Frame Insertion", LgDisplayControlKind.Select, Options: ["off", "low", "medium", "high"]),
        new("truMotionMode", "TruMotion Mode", LgDisplayControlKind.Select, Options: ["off", "cinematicMovement", "natural", "smooth", "user"]),
        new("deJudder", "De-Judder", LgDisplayControlKind.Number, 0, 10),
        new("deBlur", "De-Blur", LgDisplayControlKind.Number, 0, 10),
    ];

    /// <summary>The keys of <see cref="Items"/>, in order.</summary>
    public static IReadOnlyList<string> Keys { get; } = Items.Select(i => i.Key).ToArray();

    /// <summary>
    /// Decides which panel-light setting the merged cell uses: the first of
    /// backlight, OLED light and OLED pixel brightness that reported a number
    /// and may be written, else the first that reported a number.
    /// </summary>
    /// <param name="modelName">The TV's model name; OLED sets label the cell "OLED Pixel Brightness".</param>
    /// <param name="generationId">The generation bucket, for example "lg2022plus_oled".</param>
    /// <param name="values">The values the TV reported.</param>
    /// <param name="contracts">The setting contracts for the context.</param>
    public static LgPanelLightBinding PanelLight(string? modelName, string? generationId, JsonObject values, IReadOnlyDictionary<string, LgSettingContract> contracts)
    {
        var readable = PanelLightKeys.Where(k => values[k] is JsonValue v && double.TryParse(LgJson.Text(v), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= 0).ToList();
        var writable = readable.Where(k => !contracts.TryGetValue(k, out var c) || !c.WriteBlocked).ToList();
        var key = writable.FirstOrDefault() ?? readable.FirstOrDefault() ?? string.Empty;
        var oled = (modelName ?? string.Empty).Contains("OLED", StringComparison.OrdinalIgnoreCase)
            || (generationId ?? string.Empty).EndsWith("_oled", StringComparison.Ordinal);
        var projector = LgCapabilityIdentity.DeviceClassOf(null, modelName).Length != 0;
        return new LgPanelLightBinding(key, projector ? "Laser brightness" : oled ? "OLED Pixel Brightness" : "Panel brightness", key.Length != 0, writable.Count != 0);
    }

    /// <summary>
    /// The controls the grid offers: hidden controls are dropped and, when a
    /// panel-light binding is given, the three panel-light settings collapse
    /// into one cell on the bound key.
    /// </summary>
    public static IReadOnlyList<LgDisplayControlItem> VisibleItems(IReadOnlyDictionary<string, LgSettingContract> contracts, LgPanelLightBinding? panelLight)
    {
        bool Shown(LgDisplayControlItem item) => !(contracts.TryGetValue(item.Key, out var c) && c.Hidden);
        if (panelLight is null)
        {
            return Items.Where(Shown).ToList();
        }

        var list = new List<LgDisplayControlItem>();
        foreach (var item in Items)
        {
            if (item.Key == "backlight")
            {
                list.Add(item with { Key = panelLight.WireKey.Length != 0 ? panelLight.WireKey : "backlight", Label = panelLight.Label.Length != 0 ? panelLight.Label : "Panel brightness", IsPanelLight = true });
            }
            else if (!PanelLightKeys.Contains(item.Key))
            {
                list.Add(item);
            }
        }

        return list.Where(Shown).ToList();
    }

    /// <summary>
    /// The value to show for a key. Black level can be reported as a map
    /// per colour system; its "unknown" member is the one in use.
    /// </summary>
    public static JsonNode? CurrentValue(string key, JsonObject values)
    {
        var value = values[key];
        if (key == "blackLevel" && value is JsonObject map)
        {
            if (map.TryGetPropertyValue("unknown", out var active)) return active;
            // Some sets omit the active system. Only infer it when every system agrees.
            var first = map.FirstOrDefault().Value;
            return first is JsonValue && map.All(pair => JsonNode.DeepEquals(first, pair.Value))
                ? first : null;
        }

        return value;
    }

    /// <summary>
    /// Builds the grid cells.
    /// </summary>
    /// <param name="values">The values the TV reported.</param>
    /// <param name="contracts">The setting contracts for the context.</param>
    /// <param name="panelLight">The panel-light binding, or null to show the three settings separately.</param>
    /// <param name="unsupportedKeys">Keys the TV refused to report, with its reasons.</param>
    /// <param name="loaded">False before the first read: no reasons are shown then.</param>
    public static IReadOnlyList<LgDisplayControlCell> Build(JsonObject values, IReadOnlyDictionary<string, LgSettingContract> contracts, LgPanelLightBinding? panelLight, IReadOnlyDictionary<string, string>? unsupportedKeys = null, bool loaded = true)
    {
        var cells = new List<LgDisplayControlCell>();
        foreach (var item in VisibleItems(contracts, panelLight))
        {
            contracts.TryGetValue(item.Key, out var contract);
            var value = CurrentValue(item.Key, values);
            var (kind, minimum, maximum, options) = Effective(item, contract, value);
            var (supported, reason) = SupportState(item.Key, values, contract, unsupportedKeys);
            var isPanel = item.IsPanelLight;
            if (supported && isPanel)
            {
                reason = $"TV API: {item.Key}. Readback is required for changes.";
            }
            else if (!loaded)
            {
                reason = string.Empty;
            }

            var text = value is null ? string.Empty : LgJson.Text(value);
            var number = minimum;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                number = (int)Math.Clamp(Math.Round(parsed), minimum, maximum);
            }

            var shownOptions = options;
            if (kind == LgDisplayControlKind.Select && text.Length != 0 && !options.Contains(text, StringComparer.Ordinal))
            {
                shownOptions = [text, .. options];
            }

            cells.Add(new LgDisplayControlCell
            {
                Key = item.Key,
                Label = item.Label,
                Kind = kind,
                Minimum = minimum,
                Maximum = maximum,
                Options = shownOptions,
                Value = value?.DeepClone(),
                DisplayValue = supported ? text : "--",
                NumberValue = number,
                Supported = supported,
                Reason = reason,
                IsPanelLight = isPanel,
            });
        }

        return cells;
    }

    /// <summary>
    /// Whether a control can be used and, if not, why. A reported value always
    /// makes it usable unless the database forbids writing it.
    /// </summary>
    public static (bool Supported, string Reason) SupportState(string key, JsonObject values, LgSettingContract? contract, IReadOnlyDictionary<string, string>? unsupportedKeys = null)
    {
        if (contract?.WriteDecision == "blocked")
        {
            return (false, "The resolved TV and firmware profile marks this control as read-only or unsupported.");
        }

        if (contract?.WriteDecision == "not_applicable")
        {
            return (false, "This control does not apply to the current signal mode.");
        }

        if (values[key] is not null)
        {
            return (true, string.Empty);
        }

        var reason = unsupportedKeys is not null && unsupportedKeys.ContainsKey(key)
            ? "This TV did not report a value for this control."
            : "No value reported for this control.";
        var partner = key switch
        {
            "oledLight" or "oledPixelBrightness" => "backlight",
            "backlight" => "oledLight",
            _ => string.Empty,
        };
        if (partner.Length != 0 && values[partner] is not null)
        {
            reason += " Panel brightness is available as " + Items.First(i => i.Key == partner).Label + ".";
        }

        return (false, reason);
    }

    /// <summary>
    /// Converts what the operator chose into the value to send: numbers are
    /// clamped to the cell's range and sent as integers.
    /// </summary>
    public static JsonNode ValueToSend(LgDisplayControlCell cell, string chosen)
    {
        if (cell.Kind == LgDisplayControlKind.Number && double.TryParse(chosen, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return JsonValue.Create((long)Math.Clamp(Math.Round(number), cell.Minimum, cell.Maximum));
        }

        return JsonValue.Create(chosen)!;
    }

    private static (LgDisplayControlKind Kind, int Minimum, int Maximum, IReadOnlyList<string> Options) Effective(LgDisplayControlItem item, LgSettingContract? contract, JsonNode? value)
    {
        var kind = item.Kind;
        var minimum = item.Minimum;
        var maximum = item.Maximum;
        IReadOnlyList<string> options = item.Options ?? Array.Empty<string>();
        if (contract is null)
        {
            return (kind, minimum, maximum, options);
        }

        var schema = contract.ValueSchema;
        var type = contract.SchemaType;
        var numericValue = value is JsonValue && double.TryParse(LgJson.Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        if (type is "integer" or "integer_or_string_integer" || (type == "integer_or_enum" && (numericValue || (item.Key == "colorTemperature" && value is null))))
        {
            kind = LgDisplayControlKind.Number;
            if (LgJson.TryNumber(schema["minimum"], out var min))
            {
                minimum = (int)min;
            }

            if (LgJson.TryNumber(schema["maximum"], out var max))
            {
                maximum = (int)max;
            }
        }
        else if (type is "enum" or "enum_or_legacy_map" or "integer_or_enum")
        {
            kind = LgDisplayControlKind.Select;
            if (schema["known_values"] is JsonArray known && known.Count != 0)
            {
                options = known.Select(LgJson.Text).ToList();
            }
        }

        return (kind, minimum, maximum, options);
    }
}
