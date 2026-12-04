using System.Text.RegularExpressions;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>
/// Translates between the three spellings of a picture mode: the label a
/// person sees, the value the TV's settings service accepts and reports, and
/// the internal name the calibration channel uses.
/// </summary>
/// <remarks>
/// The settings service and the calibration channel disagree for Dolby
/// Vision. The settings value is <c>dolbyHdr*</c>; the calibration name is
/// <c>dolby_hdr_*</c>, shortened to <c>dolby_*</c> on the wire. The on-screen
/// "Filmmaker" Dolby Vision preset is the dark cinema mode: it is selected
/// with <c>dolbyHdrCinema</c> and calibrated as <c>dolby_hdr_cinema_dark</c>.
/// </remarks>
public static partial class LgPictureModes
{
    private static readonly Dictionary<string, string> SettingsValues = new(StringComparer.Ordinal)
    {
        ["expert1"] = "expert1",
        ["expert2"] = "expert2",
        ["cinema"] = "cinema",
        ["cinemahome"] = "cinema",
        ["filmmaker"] = "filmMaker",
        ["filmmakermode"] = "filmMaker",
        ["filmmak"] = "filmMaker",
        ["filmlmak"] = "filmMaker",
        ["filmlmaker"] = "filmMaker",
        ["filmlmamaker"] = "filmMaker",
        ["filmamaker"] = "filmMaker",
        ["filmamker"] = "filmMaker",
        ["filmMaker"] = "filmMaker",
        ["game"] = "game",
        ["gameoptimizer"] = "game",
        ["standard"] = "normal",
        ["normal"] = "normal",
        ["personalized"] = "personalized",
        ["personalised"] = "personalized",
        ["personalizedpicture"] = "personalized",
        ["personalisedpicture"] = "personalized",
        ["photo"] = "photo",
        ["vivid"] = "vivid",
        ["technicolor"] = "technicolor",
        ["technicolorexpert"] = "technicolor",
        ["isfexpert1"] = "expert1",
        ["isfexpertbright"] = "expert1",
        ["expertbright"] = "expert1",
        ["isfexpert2"] = "expert2",
        ["isfexpertdark"] = "expert2",
        ["expertdark"] = "expert2",
        ["isfdarkroom"] = "expert2",
        ["isfdark"] = "expert2",
        ["darkroom"] = "expert2",
        ["brightroom"] = "expert1",
        ["hdrcinema"] = "hdrCinema",
        ["hdr_cinema"] = "hdrCinema",
        ["hdrcinemahome"] = "hdrCinemaBright",
        ["hdrcinemabright"] = "hdrCinemaBright",
        ["hdr_cinema_home"] = "hdrCinemaBright",
        ["hdr_cinema_bright"] = "hdrCinemaBright",
        ["hdrfilmamker"] = "hdrFilmMaker",
        ["hdrfilmmaker"] = "hdrFilmMaker",
        ["hdr_filmmaker"] = "hdrFilmMaker",
        ["hdr_filmmakermode"] = "hdrFilmMaker",
        ["hdrfilmmakermode"] = "hdrFilmMaker",
        ["hdrgame"] = "hdrGame",
        ["hdr_game"] = "hdrGame",
        ["hdrgameoptimizer"] = "hdrGame",
        ["hdrstandard"] = "hdrStandard",
        ["hdr_standard"] = "hdrStandard",
        ["hdrvivid"] = "hdrVivid",
        ["hdr_vivid"] = "hdrVivid",
        ["hdreco"] = "hdrEco",
        ["hdr_eco"] = "hdrEco",
        ["hdrautopowersave"] = "hdrEco",
        ["hdrtechnicolor"] = "hdrTechnicolor",
        ["hdrtechnicolorexpert"] = "hdrTechnicolor",
        ["hdr_technicolorexpert"] = "hdrTechnicolor",
        ["hdrpersonalized"] = "hdrPersonalized",
        ["hdrpersonalised"] = "hdrPersonalized",
        ["hdr_personalized"] = "hdrPersonalized",
        ["hdr_personalised"] = "hdrPersonalized",
        ["hdrpersonalizedpicture"] = "hdrPersonalized",
        ["hdrpersonalisedpicture"] = "hdrPersonalized",
        ["dolbyvisionpersonalized"] = "dolbyHdrPersonalized",
        ["dolbyvisionpersonalised"] = "dolbyHdrPersonalized",
        ["dolbyhdrpersonalized"] = "dolbyHdrPersonalized",
        ["dolbyhdrpersonalised"] = "dolbyHdrPersonalized",
        ["dolby_hdr_personalized"] = "dolbyHdrPersonalized",
        ["dolbypersonalized"] = "dolbyHdrPersonalized",
        ["dolbypersonalised"] = "dolbyHdrPersonalized",
        ["dolbyvisionpersonalizedpicture"] = "dolbyHdrPersonalized",
        ["dolbyvisionpersonalisedpicture"] = "dolbyHdrPersonalized",
        ["dolbyvisioncinema"] = "dolbyHdrCinema",
        ["dolby_hdr_cinema"] = "dolbyHdrCinema",
        ["dolbyhdrcinema"] = "dolbyHdrCinema",
        ["dolbycinema"] = "dolbyHdrCinema",
        ["dolbyvisioncinemahome"] = "dolbyHdrCinemaBright",
        ["dolbyvisioncinemabright"] = "dolbyHdrCinemaBright",
        ["dolby_hdr_cinema_bright"] = "dolbyHdrCinemaBright",
        ["dolbyhdrcinemabright"] = "dolbyHdrCinemaBright",
        ["dolbyhdrcinemahome"] = "dolbyHdrCinemaBright",
        ["dolbycinemahome"] = "dolbyHdrCinemaBright",
        ["dolbycinemabright"] = "dolbyHdrCinemaBright",
        ["dolbyvisiongame"] = "dolbyHdrGame",
        ["dolby_hdr_game"] = "dolbyHdrGame",
        ["dolbyhdrgame"] = "dolbyHdrGame",
        ["dolbygame"] = "dolbyHdrGame",
        ["dolbygameoptimizer"] = "dolbyHdrGame",
        ["dolbyvisiongameoptimizer"] = "dolbyHdrGame",
        ["dolbyhdrgameoptimizer"] = "dolbyHdrGame",
        ["dolbyvisionvivid"] = "dolbyHdrVivid",
        ["dolby_hdr_vivid"] = "dolbyHdrVivid",
        ["dolbyhdrvivid"] = "dolbyHdrVivid",
        ["dolbyvivid"] = "dolbyHdrVivid",
        ["dolbyvisionfilmmaker"] = "dolbyHdrCinema",
        ["dolby_hdr_filmmaker"] = "dolbyHdrCinema",
        ["dolbyhdrfilmmaker"] = "dolbyHdrCinema",
        ["dolbyfilmmaker"] = "dolbyHdrCinema",
        ["dolbyvisionfilmmakermode"] = "dolbyHdrCinema",
        ["dolbyhdrfilmmakermode"] = "dolbyHdrCinema",
        ["dolbyvisioncinemadark"] = "dolbyHdrCinema",
        ["dolby_hdr_cinema_dark"] = "dolbyHdrCinema",
        ["dolbyhdrcinemadark"] = "dolbyHdrCinema",
        ["dolbycinemadark"] = "dolbyHdrCinema",
        ["dolbyvisionstandard"] = "dolbyHdrStandard",
        ["dolby_hdr_standard"] = "dolbyHdrStandard",
        ["dolbyhdrstandard"] = "dolbyHdrStandard",
        ["dolbystandard"] = "dolbyHdrStandard",
        ["aps"] = "eco",
        ["autopowersave"] = "eco",
        ["eco"] = "eco",
        ["sports"] = "sports",

    };

    private static readonly Dictionary<string, string> CalibrationModes = new(StringComparer.Ordinal)
    {
        ["cinema"] = "cinema",
        ["expert1"] = "expert1",
        ["expert2"] = "expert2",
        ["isfexpert1"] = "expert1",
        ["isfexpert2"] = "expert2",
        ["game"] = "game",
        ["technicolor"] = "technicolorExpert",
        ["technicolorexpert"] = "technicolorExpert",
        ["filmmaker"] = "filmMaker",
        ["filmmakermode"] = "filmMaker",
        ["hdr_cinema"] = "hdr_cinema",
        ["hdr_cinema_home"] = "hdr_cinema_bright",
        ["hdr_cinema_bright"] = "hdr_cinema_bright",
        ["hdr_game"] = "hdr_game",
        ["hdr_technicolorexpert"] = "hdr_technicolorExpert",
        ["hdr_filmmaker"] = "hdr_filmMaker",
        ["hdr_filmmakermode"] = "hdr_filmMaker",
        ["hdrcinema"] = "hdr_cinema",
        ["hdrcinemahome"] = "hdr_cinema_bright",
        ["hdrcinemabright"] = "hdr_cinema_bright",
        ["hdrgame"] = "hdr_game",
        ["hdrtechnicolor"] = "hdr_technicolorExpert",
        ["hdrtechnicolorexpert"] = "hdr_technicolorExpert",
        ["hdrfilmmaker"] = "hdr_filmMaker",
        ["hdrfilmmakermode"] = "hdr_filmMaker",
        ["dolby_hdr_cinema"] = "dolby_hdr_cinema",
        ["dolby_hdr_cinema_bright"] = "dolby_hdr_cinema_bright",
        ["dolby_hdr_cinema_dark"] = "dolby_hdr_cinema_dark",
        ["dolby_hdr_game"] = "dolby_hdr_game",
        ["dolbyhdrcinema"] = "dolby_hdr_cinema_dark",
        ["dolbyhdrcinemabright"] = "dolby_hdr_cinema_bright",
        ["dolbyhdrcinemadark"] = "dolby_hdr_cinema_dark",
        ["dolbyhdrgame"] = "dolby_hdr_game",
        ["dolbyvisioncinema"] = "dolby_hdr_cinema",
        ["dolbyvisioncinemahome"] = "dolby_hdr_cinema_bright",
        ["dolbyvisioncinemabright"] = "dolby_hdr_cinema_bright",
        ["dolbyvisiongame"] = "dolby_hdr_game",
        ["dolbyvisiongameoptimizer"] = "dolby_hdr_game",
        ["dolbyvisionvivid"] = "dolby_hdr_vivid",
        ["dolbyvisionfilmmaker"] = "dolby_hdr_cinema_dark",
        ["dolbyvisionfilmmakermode"] = "dolby_hdr_cinema_dark",
        ["dolbyvisionstandard"] = "dolby_hdr_standard",

    };

    [GeneratedRegex(@"[\s_\-]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"^(sdrdolby|hdrdolby|sdrhdr|dolbyvisionsdr|dolbyvisionhdr|dolbyvision|dolby|dv)([a-z].*)$")]
    private static partial Regex DolbyPrefix();

    [GeneratedRegex(@"^(sdr|hdr|hlg)([a-z].*)$")]
    private static partial Regex SignalPrefix();

    [GeneratedRegex(@"^(?:hdr_?eco|hdr_?personal(?:ized|ised)(?:picture)?|dolby(?:vision|hdr|_hdr)?_?personal(?:ized|ised)(?:picture)?)$")]
    private static partial Regex NotACalibrationTarget();

    [GeneratedRegex(@"^dolby(?:hdr|vision)(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DolbyCamelCase();

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex CamelBoundary();

    [GeneratedRegex(@"^[A-Z](?:8|9|X|1|2)$")]
    private static partial Regex LegacyDolbySeries();

    /// <summary>
    /// Returns the value the TV's settings service accepts for a picture
    /// mode, given any spelling of it. Returns an empty string when the mode
    /// is unknown, is not selectable on this TV, or does not belong to the
    /// given signal type.
    /// </summary>
    /// <param name="label">A label or token, for example "Filmmaker Mode", "hdr_cinema" or "dolbyVisionCinema".</param>
    /// <param name="signalMode">"sdr", "hdr10", "hlg", "dv", or empty to accept any.</param>
    /// <param name="profile">The TV's capability profile, or null to use the conservative default.</param>
    public static string SettingsValue(string? label, string? signalMode = null, LgCapabilityProfile? profile = null)
    {
        label = (label ?? string.Empty).Trim(' ', '\t', '\r', '\n', '\f', '\v');
        if (label.Length == 0)
        {
            return string.Empty;
        }

        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        if (signal is not ("sdr" or "hdr10" or "hlg" or "dv"))
        {
            signal = string.Empty;
        }

        var token = Separators().Replace(label.ToLowerInvariant(), string.Empty);
        if (token.Length == 0)
        {
            return string.Empty;
        }

        var record = (profile ?? DefaultProfile).PictureModeRecord(label, signal);
        if (record is not null)
        {
            if (LgJson.TextIfSet(record["selection"] as System.Text.Json.Nodes.JsonObject, "support_state") == "unsupported")
            {
                return string.Empty;
            }

            return LgJson.Text(record, "settings_value");
        }

        if (SettingsValues.TryGetValue(token, out var direct))
        {
            return Checked(direct, signal);
        }

        var dolby = DolbyPrefix().Match(token);
        if (dolby.Success)
        {
            var stripped = dolby.Groups[2].Value;
            if (SettingsValues.TryGetValue("dolby" + stripped, out var viaDolby))
            {
                return Checked(viaDolby, signal);
            }

            return SettingsValues.TryGetValue(stripped, out var viaPlain) ? Checked(viaPlain, signal) : string.Empty;
        }

        var prefixed = SignalPrefix().Match(token);
        if (prefixed.Success)
        {
            return SettingsValues.TryGetValue(prefixed.Groups[2].Value, out var viaStripped) ? Checked(viaStripped, signal) : string.Empty;
        }

        return string.Empty;
    }

    /// <summary>
    /// Infers the signal type a settings value belongs to from its name:
    /// names starting "dolby" are Dolby Vision ("dv"), names starting "hdr"
    /// are HDR10 or HLG ("hdr10"), anything else is "sdr". Empty for an empty name.
    /// </summary>
    public static string SignalFor(string? settingsValue)
    {
        if (string.IsNullOrEmpty(settingsValue))
        {
            return string.Empty;
        }

        if (settingsValue.StartsWith("dolby", StringComparison.OrdinalIgnoreCase))
        {
            return "dv";
        }

        return settingsValue.StartsWith("hdr", StringComparison.OrdinalIgnoreCase) ? "hdr10" : "sdr";
    }

    /// <summary>
    /// True when a settings value is valid under the given signal type. HLG
    /// shares the HDR10 modes. Empty inputs are treated as compatible.
    /// </summary>
    public static bool SignalCompatible(string? settingsValue, string? signalMode)
    {
        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        if (string.IsNullOrEmpty(settingsValue) || signal.Length == 0)
        {
            return true;
        }

        var required = SignalFor(settingsValue);
        return required == "hdr10" ? signal is "hdr10" or "hlg" : required == signal;
    }

    /// <summary>A few mode names that are valid for a signal type, for use in messages.</summary>
    public static IReadOnlyList<string> SignalExamples(string? signalMode) => (signalMode ?? string.Empty).ToLowerInvariant() switch
    {
        "sdr" => ["cinema", "filmMaker", "game"],
        "hdr10" or "hlg" => ["hdrCinema", "hdrFilmMaker", "hdrGame"],
        "dv" => ["dolbyVisionCinemaBright", "dolbyVisionFilmMaker", "dolbyVisionGame"],
        _ => [],
    };

    /// <summary>
    /// Returns the calibration channel's internal name for a picture mode
    /// (for example <c>hdr_cinema</c> or <c>dolby_hdr_cinema_dark</c>), or an
    /// empty string when the mode is not a calibration target.
    /// </summary>
    /// <param name="pictureMode">A settings value or selection token.</param>
    /// <param name="profile">The TV's capability profile, or null to use the conservative default.</param>
    /// <param name="signalMode">The signal type, used to pick the right catalogue entry.</param>
    public static string CalibrationMode(string? pictureMode, LgCapabilityProfile? profile = null, string? signalMode = null)
    {
        pictureMode ??= string.Empty;
        var record = (profile ?? DefaultProfile).PictureModeRecord(pictureMode, signalMode);
        if (record is not null)
        {
            return LgJson.TextIfSet(record["calibration"] as System.Text.Json.Nodes.JsonObject, "internal_mode");
        }

        var lower = pictureMode.ToLowerInvariant();
        if (NotACalibrationTarget().IsMatch(lower))
        {
            return string.Empty;
        }

        if (CalibrationModes.TryGetValue(lower, out var mapped))
        {
            return mapped;
        }

        var dolby = DolbyCamelCase().Match(pictureMode);
        if (dolby.Success)
        {
            var suffix = CamelBoundary().Replace(dolby.Groups[1].Value, "$1_$2").ToLowerInvariant();
            if (suffix.Length != 0)
            {
                return "dolby_hdr_" + suffix;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The picture mode name sent on the calibration channel: the internal
    /// name with <c>dolby_hdr_</c> shortened to <c>dolby_</c>.
    /// </summary>
    public static string WirePictureMode(string? calibrationMode) => LgCalibrationModeNames.WirePictureMode(calibrationMode);

    /// <summary>
    /// Decides whether two picture-mode tokens name the same mode, comparing
    /// through <see cref="SettingsValue"/> so that a selection and the TV's
    /// readback can differ in spelling. Returns true when either is empty:
    /// nothing to compare is not a disagreement.
    /// </summary>
    public static bool TokensAgree(string? first, string? second, string? signalMode = null, LgCapabilityProfile? profile = null)
    {
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second))
        {
            return true;
        }

        var want = SettingsValue(first, signalMode, profile) is { Length: > 0 } a ? a : first;
        var have = SettingsValue(second, signalMode, profile) is { Length: > 0 } b ? b : second;
        return string.Equals(want.ToLowerInvariant(), have.ToLowerInvariant(), StringComparison.Ordinal);
    }

    /// <summary>
    /// True when selecting a Dolby Vision picture mode on this TV must go
    /// through the internal-service bridge scoped to the active HDMI input
    /// (2018 to 2022 platforms).
    /// </summary>
    public static bool LegacyDolbyVisionRouteRequired(LgGeneration? generation, string? pictureMode, string? signalMode)
    {
        if (generation is null || (signalMode ?? string.Empty).ToLowerInvariant() != "dv" || !(pictureMode ?? string.Empty).StartsWith("dolby", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return generation.PlatformYear is >= 2018 and <= 2022 || LegacyDolbySeries().IsMatch(generation.Series.ToUpperInvariant());
    }

    private static LgCapabilityProfile DefaultProfile => LgCapabilityLibrary.Embedded.Resolve(new LgGeneration());

    private static string Checked(string resolved, string signal)
        => signal.Length != 0 && !SignalCompatible(resolved, signal) ? string.Empty : resolved;
}
