using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Capabilities;

/// <summary>The facts about a TV that the capability database matches on.</summary>
public sealed partial record LgCapabilityIdentity
{
    /// <summary>The internal platform name as the TV reports it.</summary>
    public string PlatformModel { get; init; } = string.Empty;

    /// <summary>The platform token inside that name, for example "W22O", or an empty string.</summary>
    public string PlatformToken { get; init; } = string.Empty;

    /// <summary>The retail series in upper case, for example "C2", or an empty string.</summary>
    public string RetailSeries { get; init; } = string.Empty;

    /// <summary>The firmware version without a leading "v".</summary>
    public string FirmwareVersion { get; init; } = string.Empty;

    /// <summary>The model year, or zero when it cannot be determined.</summary>
    public int ModelYear { get; init; }

    /// <summary>The device's unique id, or an empty string.</summary>
    public string DeviceId { get; init; } = string.Empty;

    /// <summary>The device class of LG's webOS projectors.</summary>
    public const string Projector = "projector";

    /// <summary>"projector" for LG's webOS projectors, or an empty string for a TV.</summary>
    public string DeviceClass { get; init; } = string.Empty;

    /// <summary>
    /// Projectors report a projector platform (HE_PJT_W20Z_...) or a projector model name
    /// (HU810PW, AU810PB). TVs use neither form.
    /// </summary>
    public static string DeviceClassOf(string? platform, string? model) =>
        ProjectorPlatformRegex().IsMatch(platform ?? string.Empty)
        || ProjectorTokenRegex().IsMatch(PlatformTokenOf(platform))
        || ProjectorModelRegex().IsMatch(model ?? string.Empty)
            ? Projector
            : string.Empty;

    /// <summary>Extracts the platform token ("W" + two digits + a letter) from an internal platform name.</summary>
    public static string PlatformTokenOf(string? value)
    {
        var text = value ?? string.Empty;
        var delimited = DelimitedTokenRegex().Match(text);
        if (delimited.Success)
        {
            return "W" + delimited.Groups[1].Value.ToUpperInvariant();
        }

        var bare = BareTokenRegex().Match(text);
        return bare.Success ? bare.Groups[1].Value.ToUpperInvariant() : string.Empty;
    }

    /// <summary>Builds the identity from what the TV reported about itself.</summary>
    public static LgCapabilityIdentity From(LgGeneration? generation)
    {
        generation ??= new LgGeneration();
        var token = PlatformTokenOf(generation.PlatformModel);
        var series = generation.Series.ToUpperInvariant();
        if (series.Length == 0)
        {
            var retail = RetailSeriesRegex().Match(generation.ModelName);
            if (retail.Success)
            {
                series = retail.Groups[1].Value.ToUpperInvariant();
            }
        }

        var firmware = generation.SoftwareVersion;
        if (firmware.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            firmware = firmware[1..];
        }

        var year = generation.PlatformYear;
        if (year == 0)
        {
            var tokenYear = TokenYearRegex().Match(token);
            if (tokenYear.Success)
            {
                year = 2000 + int.Parse(tokenYear.Groups[1].Value);
            }
        }

        if (year == 0)
        {
            // The capability catalog starts at 2020. Keep older retail-only
            // sets on the legacy fallback when no platform token is available.
            int retailYear = LgGeneration.RetailYear(series, generation.WebOsMajor);
            if (retailYear >= 2020) year = retailYear;
        }

        return new LgCapabilityIdentity
        {
            PlatformModel = generation.PlatformModel,
            PlatformToken = token,
            RetailSeries = series,
            FirmwareVersion = firmware,
            ModelYear = year,
            DeviceId = generation.DeviceUuid.Length != 0 ? generation.DeviceUuid : generation.DeviceId,
            DeviceClass = DeviceClassOf(generation.PlatformModel, generation.ModelName),
        };
    }

    /// <summary>The identity as the JSON object that goes into the profile fingerprint.</summary>
    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["platform_model"] = PlatformModel,
            ["platform_token"] = PlatformToken,
            ["retail_series"] = RetailSeries,
            ["firmware_version"] = FirmwareVersion,
            ["model_year"] = ModelYear,
            ["device_id"] = DeviceId,
        };
        if (DeviceClass.Length != 0)
        {
            json["device_class"] = DeviceClass;
        }

        return json;
    }

    [GeneratedRegex(@"(?:^|_)PJT(?:_|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectorPlatformRegex();

    [GeneratedRegex(@"^W\d{2}Z$")]
    private static partial Regex ProjectorTokenRegex();

    [GeneratedRegex(@"^(?:HU|AU|HF|PF|PH|PL|BU|BF|FU|GRU)\d{2,3}[A-Z]", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectorModelRegex();

    [GeneratedRegex(@"(?:^|_)W(\d{2}[A-Za-z])(?:_|$)")]
    private static partial Regex DelimitedTokenRegex();

    [GeneratedRegex(@"\b(W\d{2}[A-Za-z])\b")]
    private static partial Regex BareTokenRegex();

    [GeneratedRegex(@"^OLED\d{2,3}([A-Z][X1-6])(?:[A-Z0-9]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex RetailSeriesRegex();

    [GeneratedRegex(@"^W(\d{2})[A-Z]$")]
    private static partial Regex TokenYearRegex();


}

/// <summary>Whether the database says an operation is available on a TV.</summary>
public enum LgSupport
{
    /// <summary>The TV could not be classified, or the database has no reviewed entry.</summary>
    Unknown = -1,

    /// <summary>The database says the TV does not offer the operation.</summary>
    Unsupported = 0,

    /// <summary>The database lists the operation for this TV.</summary>
    Supported = 1,
}

/// <summary>The verdict on whether a picture mode may be calibrated on a TV.</summary>
public sealed record LgCalibrationModeContract
{
    /// <summary>True when the database holds a reviewed calibration bank for the mode.</summary>
    public bool Allowed { get; init; }

    /// <summary>The signal family the mode was looked up in: "sdr", "hdr10", "hlg" or "dv".</summary>
    public string SignalMode { get; init; } = string.Empty;

    /// <summary>The picture mode that was asked about.</summary>
    public string PictureMode { get; init; } = string.Empty;

    /// <summary>Every name that selects a calibratable mode in this signal family.</summary>
    public IReadOnlyList<string> AllowedModes { get; init; } = Array.Empty<string>();

    /// <summary>The labels of the calibratable modes the TV's menu offers, as text for an operator message.</summary>
    public string Alternatives { get; init; } = string.Empty;

    /// <summary>The catalogue record for the mode, or null when the name is unknown or ambiguous.</summary>
    public JsonObject? Mode { get; init; }

    /// <summary>A message for the operator explaining the verdict.</summary>
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// The effective capabilities of one TV: the merged database data plus the
/// record of which profiles produced it.
/// </summary>
public sealed partial class LgCapabilityProfile
{
    private readonly LgCapabilityLibrary _library;

    internal LgCapabilityProfile(LgCapabilityLibrary library)
    {
        _library = library;
    }

    /// <summary>The version of the database that produced this profile.</summary>
    public string LibraryVersion { get; init; } = string.Empty;

    /// <summary>False when the database failed validation and only conservative data applies.</summary>
    public bool LibraryValid { get; init; }

    /// <summary>A readable id such as "lg/effective/W22O/platform/2026.09.18.1".</summary>
    public string ProfileId { get; init; } = string.Empty;

    /// <summary>A SHA-256 fingerprint of the identity, the applied profiles and the merged data.</summary>
    public string ProfileHash { get; init; } = string.Empty;

    /// <summary>How specific the match was: "exact_firmware", "series", "platform", "retail_model_fallback" or "conservative".</summary>
    public string MatchStatus { get; init; } = "conservative";

    /// <summary>True when a profile for the TV's internal platform was applied. Binary payload geometry is only trusted then.</summary>
    public bool PlatformProfileApplied { get; init; }

    /// <summary>The identity that was matched.</summary>
    public LgCapabilityIdentity Identity { get; init; } = new();

    /// <summary>The ids of the applied profiles, in the order they were merged.</summary>
    public IReadOnlyList<string> AppliedProfiles { get; init; } = Array.Empty<string>();

    /// <summary>Warnings raised while resolving, for example a retail name that disagrees with the internal platform.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>The ids of the calibration recipes that apply to this TV.</summary>
    public IReadOnlyList<string> AvailableRecipes { get; init; } = Array.Empty<string>();

    /// <summary>The calibration recipes that apply to this TV.</summary>
    public IReadOnlyList<JsonObject> Recipes { get; init; } = Array.Empty<JsonObject>();

    /// <summary>The evidence entries of every applied profile.</summary>
    public JsonArray Evidence { get; init; } = new();

    /// <summary>The merged capability data. Treat it as read-only.</summary>
    public JsonObject Data { get; init; } = new();

    /// <summary>
    /// The calibration recipe for a signal ("sdr", "hdr10" or "dolby_vision"; "dv" and "hdr"
    /// are accepted), or null. Its settings list the reference preparation values.
    /// </summary>
    public JsonObject? Recipe(string? signal) => _library.Recipe(signal);

    private JsonObject Runtime => Data["runtime"] as JsonObject ?? new JsonObject();

    private JsonObject Calibration => Data["calibration"] as JsonObject ?? new JsonObject();

    /// <summary>How calibration data is reset on this TV, for example "ddc_cal_identity".</summary>
    public string ResetMethod => LgJson.TextIfSet(Runtime, "reset_method") is { Length: > 0 } value ? value : "ddc_cal_identity";

    /// <summary>The channel white balance is written through, for example "ddc_1d".</summary>
    public string WhiteBalanceChannel => LgJson.TextIfSet(Runtime, "white_balance_channel") is { Length: > 0 } value ? value : "ddc_1d";

    /// <summary>The Dolby Vision calibration style, for example "1d_only".</summary>
    public string DolbyVisionMode => LgJson.TextIfSet(Runtime, "dv_mode") is { Length: > 0 } value ? value : "1d_only";

    /// <summary>True when the database lists HDR tone-map upload for this TV.</summary>
    public bool HdrToneMap => LgJson.IsTruthy(Runtime["hdr_tonemap"]);

    /// <summary>The format generation of the Dolby Vision configuration file the TV accepts (for example 2019), or null.</summary>
    public int? DolbyVisionConfigGeneration
        => (Calibration["dolby_vision_configuration"] as JsonObject)?["format_generation"] is { } node && LgJson.TryNumber(node, out var number) ? (int)number : null;

    /// <summary>
    /// The 3D table grid size (17 or 33), or zero when no reviewed platform
    /// profile applies. A retail name alone is never enough to choose a
    /// binary payload geometry.
    /// </summary>
    public int LutGrid
    {
        get
        {
            var grid = LgJson.Int((Calibration["three_d_lut"] as JsonObject)?["grid_size"]);
            return PlatformProfileApplied && grid is 17 or 33 ? grid : 0;
        }
    }

    /// <summary>
    /// The number range the TV takes its LUTs in. Without a reviewed platform profile it is the
    /// application's own range, so nothing is converted.
    /// </summary>
    public LgLutRange LutRange
    {
        get
        {
            if (!PlatformProfileApplied) return LgLutRange.Standard;
            var one = LgJson.Int((Calibration["one_d_lut"] as JsonObject)?["value_maximum"]);
            var three = LgJson.Int((Calibration["three_d_lut"] as JsonObject)?["value_maximum"]);
            return new LgLutRange(one > 0 ? one : 32767, three > 0 ? three : 4095);
        }
    }

    /// <summary>
    /// True when the TV reads the codes of its own SDR patterns from 0, with 944 for 100 % white,
    /// instead of as video levels from 64 to 940. HDR10 patterns are full range on every set.
    /// </summary>
    public bool OwnSdrPatternsFromZero => LgJson.TextIfSet(Runtime, "own_pattern_sdr_range") == "full";

    /// <summary>
    /// True when the grid size is inferred and has not been seen on this kind of device. The
    /// size the device itself returns must then be compared before a table is written.
    /// </summary>
    public bool LutGridAssumed => LgJson.IsTruthy((Calibration["three_d_lut"] as JsonObject)?["size_assumed"]);

    /// <summary>True for LG's webOS projectors.</summary>
    public bool IsProjector => Identity.DeviceClass == LgCapabilityIdentity.Projector;

    /// <summary>The bit depth of 3D table values (12 unless the database says otherwise).</summary>
    public int LutBitDepth => LgJson.Int((Calibration["three_d_lut"] as JsonObject)?["bit_depth"]) is var depth and not 0 ? depth : 12;

    /// <summary>True when the TV reports its picture mode back, given both the database and the generation rules.</summary>
    public bool PictureModeReadable(LgGeneration generation)
        => !generation.PictureModeReadForbidden && LgJson.IsTruthy(Runtime["picturemode_readable"]);

    /// <summary>True when uploaded tables can be read back and compared, given both the database and the generation rules.</summary>
    public bool ReadbackSupported(LgGeneration generation)
        => LgJson.IsTruthy(Runtime["readback_supported"]) && !generation.DdcOnlyWhiteBalance;

    /// <summary>
    /// True when a reviewed platform profile permits a calibration feature.
    /// Features are "session", "one_d_lut", "three_d_lut", "hdr_tonemap" and
    /// "dolby_vision_configuration".
    /// </summary>
    public bool Allows(string feature)
    {
        if (!LibraryValid || !PlatformProfileApplied)
        {
            return false;
        }

        if (feature == "hdr_tonemap")
        {
            return HdrToneMap;
        }

        var contract = Calibration[feature] as JsonObject;
        if (LgJson.TextIfSet(contract, "support_state") is not ("inventory" or "supported" or "verified"))
        {
            return false;
        }

        return feature != "dolby_vision_configuration" || LgJson.Int(contract?["format_generation"]) == 2019;
    }

    /// <summary>
    /// The name of a firmware policy that withholds calibration from
    /// third-party clients, or an empty string. Taken from the database, or
    /// for a TV without an entry from the webOS 26 release markers.
    /// </summary>
    public string CalibrationPolicy(LgGeneration generation)
    {
        var policy = (Calibration["session"] as JsonObject)?["known_policy"];
        if (policy is JsonValue && LgJson.TextIfSet(policy) is { Length: > 0 } name)
        {
            return name;
        }

        return generation.IsWebOs26 ? "webos26-third-party-calibration-denied" : string.Empty;
    }

    /// <summary>
    /// The database entry for a named operation such as "apply_all_inputs" or
    /// "panel_protection". An operation the database does not list has the
    /// support state "unknown"; an invalid database gives "unsupported".
    /// </summary>
    public JsonObject OperationContract(string name)
    {
        var contract = (Data["operations"] as JsonObject)?[name] is JsonObject found
            ? (JsonObject)found.DeepClone()
            : new JsonObject { ["support_state"] = "unknown" };
        if (!LibraryValid)
        {
            contract["support_state"] = "unsupported";
        }

        contract["capability_profile_id"] = ProfileId;
        contract["capability_profile_hash"] = ProfileHash;
        return contract;
    }

    /// <summary>Whether "apply picture settings to all inputs" exists on this TV.</summary>
    public LgSupport ApplyAllInputsSupport()
    {
        var state = LgJson.TextIfSet(OperationContract("apply_all_inputs"), "support_state");
        if (state is "inventory" or "supported" or "verified")
        {
            return LgSupport.Supported;
        }

        return state == "unsupported" ? LgSupport.Unsupported : LgSupport.Unknown;
    }

    /// <summary>Whether the panel-protection switches may be sent to this TV.</summary>
    public LgSupport PanelProtectionSupport()
    {
        var state = LgJson.TextIfSet(OperationContract("panel_protection"), "support_state");
        if (state == "unsupported")
        {
            return LgSupport.Unsupported;
        }

        if (state is not ("inventory" or "supported" or "verified"))
        {
            return LgSupport.Unknown;
        }

        return PlatformProfileApplied ? LgSupport.Supported : LgSupport.Unknown;
    }

    /// <summary>
    /// The picture-mode catalogue: for each signal family, the modes the TV
    /// has, with their menu labels, settings values, aliases and calibration
    /// banks. Empty when the database is invalid.
    /// </summary>
    public JsonObject PictureModeCatalogue()
        => LibraryValid && Data["picture_modes"] is JsonObject modes ? modes : new JsonObject();

    /// <summary>
    /// Finds the catalogue record for a picture mode by any of its names.
    /// Returns null when the name is unknown or matches more than one mode.
    /// </summary>
    /// <param name="pictureMode">A settings value, a menu alias or a calibration name.</param>
    /// <param name="signalMode">The signal family, or null or empty to infer it from the name.</param>
    public JsonObject? PictureModeRecord(string? pictureMode, string? signalMode)
    {
        var mode = pictureMode ?? string.Empty;
        var signal = LgSignal.Normalize(string.IsNullOrEmpty(signalMode) ? LgSignal.ImpliedBy(mode) : signalMode);
        return FindRecord(PictureModeCatalogue()[signal] as JsonObject, mode);
    }

    /// <summary>Decides whether a picture mode has a reviewed calibration bank on this TV.</summary>
    public LgCalibrationModeContract CalibrationModeContract(string? pictureMode, string? signalMode)
    {
        var mode = pictureMode ?? string.Empty;
        var signal = LgSignal.Normalize(string.IsNullOrEmpty(signalMode) ? LgSignal.ImpliedBy(mode) : signalMode);
        var rows = PictureModeCatalogue()[signal] as JsonObject ?? new JsonObject();
        var eligible = rows
            .Select(p => p.Value as JsonObject)
            .Where(r => r is not null
                && LgJson.TextIfSet(r["calibration"] as JsonObject, "support_state") is "inventory" or "supported" or "verified"
                && LgJson.TextIfSet(r!["calibration"] as JsonObject, "bank").Length != 0)
            .Select(r => r!)
            .ToList();
        var record = FindRecord(rows, mode);
        var allowed = record is not null && eligible.Any(r => LgJson.Text(r, "value") == LgJson.Text(record, "value"));
        var labels = eligible
            .Where(r => LgJson.IsTruthy(r["offered"]))
            .Select(r => LgJson.Text(r, "label"))
            .OrderBy(l => l, StringComparer.Ordinal)
            .ToList();
        var alternatives = labels.Count != 0 ? string.Join(", ", labels) : "a reviewed SDR, HDR10 or Dolby Vision calibration mode";
        return new LgCalibrationModeContract
        {
            Allowed = allowed,
            SignalMode = signal,
            PictureMode = mode,
            AllowedModes = eligible.SelectMany(Aliases).ToList(),
            Alternatives = alternatives,
            Mode = record is null ? null : (JsonObject)record.DeepClone(),
            Message = allowed
                ? "This mode is eligible for AutoCal; TV and settings support are checked before calibration."
                : $"No reviewed AutoCal calibration bank is available for this picture mode. Choose {alternatives}, or turn AutoCal off and enable readings. The selected picture mode has not been changed.",
        };
    }

    /// <summary>
    /// Decides whether a failed readback means "this TV cannot be read back"
    /// rather than a transport or permission problem.
    /// </summary>
    public static bool IsReadbackUnavailableReason(string? reason)
    {
        if (reason is null || TransportProblemRegex().IsMatch(reason))
        {
            return false;
        }

        return UnavailableRegex().IsMatch(reason);
    }

    private static JsonObject? FindRecord(JsonObject? rows, string mode)
    {
        if (rows is null)
        {
            return null;
        }

        var records = rows.Select(p => p.Value as JsonObject).Where(r => r is not null).Select(r => r!).ToList();
        var matches = records.Where(r => Aliases(r).Any(a => a == mode)).ToList();
        if (matches.Count == 0)
        {
            var token = ModeToken(mode);
            matches = records.Where(r => Aliases(r).Any(a => ModeToken(a) == token)).ToList();
        }

        // A hidden legacy name can share a selector with a real menu row; prefer
        // the row the menu offers. Two offered matches stay ambiguous.
        if (matches.Count > 1)
        {
            matches = matches.Where(r => LgJson.IsTruthy(r["offered"])).ToList();
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    private static IEnumerable<string> Aliases(JsonObject row)
    {
        var calibration = row["calibration"] as JsonObject;
        var names = new List<string> { LgJson.Text(row, "value"), LgJson.Text(row, "settings_value") };
        foreach (var alias in row["aliases"] as JsonArray ?? new JsonArray())
        {
            names.Add(LgJson.Text(alias));
        }

        names.Add(LgJson.Text(calibration, "bank"));
        names.Add(LgJson.Text(calibration, "internal_mode"));
        return names.Where(n => n.Length != 0);
    }

    internal static string ModeToken(string? value) => ModeSeparatorRegex().Replace((value ?? string.Empty).ToLowerInvariant(), string.Empty);

    [GeneratedRegex(@"[\s_-]+")]
    private static partial Regex ModeSeparatorRegex();

    [GeneratedRegex(@"(?:\btimeout\b|\btimed out\b|socket|disconnect|permission|unauthori|authentication|\b40[13]\b|service unavailable|connection closed)", RegexOptions.IgnoreCase)]
    private static partial Regex TransportProblemRegex();

    [GeneratedRegex(@"(?:not allowed|not support|doesn'?t support|unsupported|no value|no matched|(?:readback|settings?|controls?)\s+(?:is |are )?unavailable)", RegexOptions.IgnoreCase)]
    private static partial Regex UnavailableRegex();
}
