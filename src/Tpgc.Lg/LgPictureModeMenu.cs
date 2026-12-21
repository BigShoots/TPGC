using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>One picture mode offered to the operator.</summary>
/// <param name="Value">The mode's menu value, for example "hdrFilmMaker" or "dolbyVisionFilmMaker".</param>
/// <param name="Label">The label, for example "HDR Filmmaker".</param>
public sealed record LgPictureModeOption(string Value, string Label)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// The picture modes a TV offers for a signal, labelled as the TV's menu
/// names them. The list depends on the TV generation: 2018 and 2019 sets
/// have the Technicolor family, 2020 and 2021 sets lack Personalised Picture
/// and HDR Auto Power Save, and later sets follow the capability catalogue.
/// </summary>
public static partial class LgPictureModeMenu
{
    /// <summary>Choose a menu family without treating an unreported TV mode as a verified signal.</summary>
    public static string MenuSignal(string? reportedMode, string? calibrationSignal)
    {
        var detected = LgPictureModes.SignalFor(reportedMode);
        if (detected.Length > 0) return detected;
        return LgSignal.Normalize(calibrationSignal) switch
        {
            "dv" => "dv",
            "hdr10" => "hdr10",
            "hlg" => "hlg",
            _ => "sdr",
        };
    }

    private static readonly Dictionary<string, LgPictureModeOption[]> Current = new(StringComparer.Ordinal)
    {
        ["sdr"] =
        [
            new("expert1", "SDR Expert Bright"), new("expert2", "SDR Expert Dark"), new("cinema", "SDR Cinema"),
            new("filmMaker", "SDR Filmmaker"), new("game", "SDR Game Optimizer"), new("normal", "SDR Standard"),
            new("eco", "SDR Auto Power Save"), new("sports", "SDR Sports"), new("vivid", "SDR Vivid"),
            new("personalized", "SDR Personalised Picture"),
        ],
        ["hdr10"] =
        [
            new("hdrCinema", "HDR Cinema"), new("hdrCinemaBright", "HDR Cinema Home"), new("hdrFilmMaker", "HDR Filmmaker"),
            new("hdrGame", "HDR Game Optimizer"), new("hdrStandard", "HDR Standard"), new("hdrEco", "HDR Auto Power Save"),
            new("hdrVivid", "HDR Vivid"), new("hdrPersonalized", "HDR Personalised Picture"),
        ],
        ["hlg"] =
        [
            new("hdrCinema", "HLG Cinema"), new("hdrCinemaBright", "HLG Cinema Home"), new("hdrFilmMaker", "HLG Filmmaker"),
            new("hdrGame", "HLG Game Optimizer"), new("hdrStandard", "HLG Standard"), new("hdrEco", "HLG Auto Power Save"),
            new("hdrVivid", "HLG Vivid"), new("hdrPersonalized", "HLG Personalised Picture"),
        ],
        ["dv"] =
        [
            new("dolbyVisionCinemaBright", "DV Cinema Home"), new("dolbyVisionFilmMaker", "DV Filmmaker"),
            new("dolbyVisionGame", "DV Game Optimizer"), new("dolbyVisionVivid", "DV Vivid"),
            new("dolbyVisionStandard", "DV Standard"), new("dolbyVisionPersonalized", "DV Personalised Picture"),
        ],
    };

    private static readonly Dictionary<string, LgPictureModeOption[]> Pre2022 = new(StringComparer.Ordinal)
    {
        ["sdr"] = Current["sdr"][..9],
        ["hdr10"] =
        [
            new("hdrCinema", "HDR Cinema"), new("hdrCinemaBright", "HDR Cinema Home"), new("hdrFilmMaker", "HDR Filmmaker"),
            new("hdrGame", "HDR Game Optimizer"), new("hdrStandard", "HDR Standard"), new("hdrVivid", "HDR Vivid"),
        ],
        ["hlg"] =
        [
            new("hdrCinema", "HLG Cinema"), new("hdrCinemaBright", "HLG Cinema Home"), new("hdrFilmMaker", "HLG Filmmaker"),
            new("hdrGame", "HLG Game Optimizer"), new("hdrStandard", "HLG Standard"), new("hdrVivid", "HLG Vivid"),
        ],
        ["dv"] =
        [
            new("dolbyVisionFilmMaker", "DV Cinema"), new("dolbyVisionCinemaBright", "DV Cinema Home"),
            new("dolbyVisionGame", "DV Game Optimizer"), new("dolbyVisionStandard", "DV Standard"), new("dolbyVisionVivid", "DV Vivid"),
        ],
    };

    private static readonly Dictionary<string, LgPictureModeOption[]> Legacy2018 = new(StringComparer.Ordinal)
    {
        ["sdr"] =
        [
            new("expert1", "SDR Expert Bright"), new("expert2", "SDR Expert Dark"), new("cinema", "SDR Cinema"),
            new("technicolor", "SDR Technicolor Expert"), new("game", "SDR Game"), new("normal", "SDR Standard"),
            new("eco", "SDR Auto Power Save"), new("sports", "SDR Sports"), new("vivid", "SDR Vivid"),
        ],
        ["hdr10"] =
        [
            new("hdrCinema", "HDR Cinema"), new("hdrCinemaBright", "HDR Cinema Home"), new("hdrTechnicolor", "HDR Technicolor Expert"),
            new("hdrGame", "HDR Game"), new("hdrStandard", "HDR Standard"), new("hdrVivid", "HDR Vivid"),
        ],
        ["hlg"] =
        [
            new("hdrCinema", "HLG Cinema"), new("hdrCinemaBright", "HLG Cinema Home"), new("hdrTechnicolor", "HLG Technicolor Expert"),
            new("hdrGame", "HLG Game"), new("hdrStandard", "HLG Standard"), new("hdrVivid", "HLG Vivid"),
        ],
        ["dv"] =
        [
            new("dolbyVisionFilmMaker", "DV Cinema"), new("dolbyVisionCinemaBright", "DV Cinema Home"),
            new("dolbyVisionGame", "DV Game"), new("dolbyVisionStandard", "DV Standard"), new("dolbyVisionVivid", "DV Vivid"),
        ],
    };

    [GeneratedRegex(@"OLED\d*(?:A|B|C|E|G|R|W|Z)(?:8|9|X|1)(?!\d)")]
    private static partial Regex Pre2022Model();

    [GeneratedRegex(@"OLED\d*(?:A|B|C|E|G|R|W|Z)(?:8|9)")]
    private static partial Regex Legacy2018Model();

    /// <summary>
    /// The modes to offer for a signal. Precedence: the 2018/2019 table for
    /// those models; then the capability catalogue's offered rows; then the
    /// 2020/2021 table for those models; then the current-generation table.
    /// The current mode is added first when it belongs to the signal but is
    /// not in the list.
    /// </summary>
    /// <param name="modelName">The TV's retail model name.</param>
    /// <param name="profile">The TV's capability profile, or null.</param>
    /// <param name="signalMode">"sdr", "hdr10", "hlg" or "dv".</param>
    /// <param name="current">The mode the TV is in, in any spelling, or empty.</param>
    public static IReadOnlyList<LgPictureModeOption> Options(string? modelName, LgCapabilityProfile? profile, string? signalMode, string? current = null)
    {
        var signal = LgSignal.Normalize(signalMode);
        if (signal is not ("sdr" or "hdr10" or "hlg" or "dv"))
        {
            signal = "sdr";
        }

        var model = (modelName ?? string.Empty).ToUpperInvariant();
        List<LgPictureModeOption> options;
        if (Legacy2018Model().IsMatch(model))
        {
            options = [.. Legacy2018[signal]];
        }
        else if (profile?.PictureModeCatalogue()[signal] is JsonObject rows && rows.Count != 0)
        {
            options = rows.Select(p => p.Value as JsonObject)
                .Where(r => r is not null && LgJson.IsTruthy(r["offered"]))
                .Select(r => new LgPictureModeOption(LgJson.Text(r, "value"), LgJson.Text(r, "label")))
                .ToList();
        }
        else if (Pre2022Model().IsMatch(model))
        {
            options = [.. Pre2022[signal]];
        }
        else
        {
            options = [.. Current[signal]];
        }

        var canonical = Canonical(current, signal, profile);
        if (canonical.Length != 0 && LgPictureModes.SignalCompatible(LgPictureModes.SettingsValue(canonical, signal, profile) is { Length: > 0 } sv ? sv : canonical, signal)
            && !options.Any(o => o.Value == canonical))
        {
            options.Insert(0, new LgPictureModeOption(canonical, Label(canonical, signal, profile)));
        }

        return options;
    }

    /// <summary>
    /// Maps any spelling of a mode (for example the TV's readback
    /// "dolbyHdrCinema") to the menu value used in the option list
    /// ("dolbyVisionFilmMaker"). Returns the input when nothing matches.
    /// </summary>
    public static string Canonical(string? mode, string? signalMode, LgCapabilityProfile? profile)
    {
        var raw = (mode ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        var all = Current.Values.Concat(Pre2022.Values).Concat(Legacy2018.Values).SelectMany(o => o);
        if (all.Any(o => o.Value == raw))
        {
            return raw;
        }

        var record = profile?.PictureModeRecord(raw, signalMode);
        if (record is not null && LgJson.TextIfSet(record, "value") is { Length: > 0 } value)
        {
            return value;
        }

        return raw;
    }

    /// <summary>The label for a mode, from the lists or the catalogue, else a readable form of its name.</summary>
    public static string Label(string? mode, string? signalMode, LgCapabilityProfile? profile)
    {
        var value = Canonical(mode, signalMode, profile);
        if (value.Length == 0)
        {
            return string.Empty;
        }

        var signal = LgSignal.Normalize(string.IsNullOrEmpty(signalMode) ? LgSignal.ImpliedBy(value) : signalMode);
        var record = profile?.PictureModeRecord(value, signal);
        if (record is not null && LgJson.TextIfSet(record, "label") is { Length: > 0 } label)
        {
            return label;
        }

        foreach (var table in new[] { Current, Pre2022, Legacy2018 })
        {
            if (table.TryGetValue(signal, out var list) && list.FirstOrDefault(o => o.Value == value) is { } found)
            {
                return found.Label;
            }
        }

        var text = value.StartsWith("hdr_", StringComparison.Ordinal) ? "HDR " + value[4..] : value;
        text = CamelBoundary().Replace(text.Replace('_', ' '), "$1 $2");
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    [GeneratedRegex(@"([a-z])([A-Z])")]
    private static partial Regex CamelBoundary();
}
