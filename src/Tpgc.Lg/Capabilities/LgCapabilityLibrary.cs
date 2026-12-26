using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Capabilities;

/// <summary>
/// The reviewed database of what each LG platform, model and firmware can do.
/// The database is a set of JSON profiles; resolving a TV merges every
/// profile that matches it, lowest priority first, over a conservative base.
/// </summary>
/// <remarks>
/// Loading is all-or-nothing: if any file fails validation the library is
/// marked invalid and every TV resolves to the conservative base only.
/// </remarks>
public sealed partial class LgCapabilityLibrary
{
    private const string EmbeddedPrefix = "Tpgc.Lg.Data/tv/";
    private static readonly Lazy<LgCapabilityLibrary> EmbeddedLibrary = new(() => Load(ReadEmbedded));
    private static readonly string[] MatchKeys = { "platform_tokens", "retail_series", "device_classes", "firmware_versions", "year_min", "year_max" };
    private static readonly string[] SupportStates = { "unknown", "unsupported", "inventory", "supported", "verified" };
    private static readonly string[] SchemaTypes =
    {
        "unknown", "string", "integer", "integer_or_string_integer", "number", "enum", "integer_or_enum",
        "integer_array", "numeric_array", "integer_or_array", "enum_or_legacy_map",
    };

    private readonly List<JsonObject> _profiles = new();
    private readonly Dictionary<string, JsonArray> _keySets = new(StringComparer.Ordinal);
    private readonly List<JsonObject> _recipes = new();
    private readonly List<string> _errors = new();
    private readonly ConcurrentDictionary<string, LgCapabilityProfile> _resolved = new(StringComparer.Ordinal);
    private JsonObject _base = BuiltInConservative();
    private string _baseProfileId = "lg/base/builtin-conservative-v1";

    private LgCapabilityLibrary()
    {
    }

    /// <summary>The database shipped inside this assembly.</summary>
    public static LgCapabilityLibrary Embedded => EmbeddedLibrary.Value;

    /// <summary>True when every file passed validation.</summary>
    public bool IsValid => _errors.Count == 0;

    /// <summary>The validation problems found while loading; empty when the library is valid.</summary>
    public IReadOnlyList<string> Errors => _errors;

    /// <summary>The library version from its index, or "invalid" when the index is unreadable.</summary>
    public string Version { get; private set; } = "invalid";

    /// <summary>The source register: an id for every piece of evidence the profiles cite.</summary>
    public JsonObject Sources { get; private set; } = new();

    /// <summary>
    /// Loads a database from a directory. The directory must contain
    /// <c>sources.json</c> and an <c>lg</c> folder with <c>index.json</c>.
    /// </summary>
    public static LgCapabilityLibrary LoadFromDirectory(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        return Load(relative =>
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        });
    }

    /// <summary>
    /// Loads a database through a reader function. The function receives a
    /// path relative to the database root, with forward slashes (for example
    /// <c>lg/index.json</c>), and returns the file text or null when missing.
    /// </summary>
    public static LgCapabilityLibrary Load(Func<string, string?> readText)
    {
        ArgumentNullException.ThrowIfNull(readText);
        var library = new LgCapabilityLibrary();
        library.LoadCore(readText);
        return library;
    }

    private static string? ReadEmbedded(string relative)
    {
        using var stream = typeof(LgCapabilityLibrary).GetTypeInfo().Assembly.GetManifestResourceStream(EmbeddedPrefix + relative);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private JsonObject? ReadJson(Func<string, string?> readText, string relative)
    {
        string? text;
        try
        {
            text = readText(relative);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _errors.Add($"cannot read {relative}: {ex.Message}");
            return null;
        }

        if (text is null)
        {
            _errors.Add($"missing file: {relative}");
            return null;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            _errors.Add($"invalid JSON in {relative}: {ex.Message}");
            return null;
        }

        if (node is not JsonObject obj)
        {
            _errors.Add($"top level must be an object: {relative}");
            return null;
        }

        return obj;
    }

    private void LoadCore(Func<string, string?> readText)
    {
        var sourcesDocument = ReadJson(readText, "sources.json");
        Sources = sourcesDocument?["sources"] as JsonObject is { } map ? (JsonObject)map.DeepClone() : new JsonObject();
        var sourceIds = new HashSet<string>(Sources.Select(p => p.Key), StringComparer.Ordinal);

        var index = ReadJson(readText, "lg/index.json") ?? new JsonObject();
        if (LgJson.Int(index["schema_version"]) != 1)
        {
            _errors.Add("LG index schema_version must be 1");
        }

        foreach (var key in new[] { "base", "profile_files", "recipe_files" })
        {
            if (!index.ContainsKey(key))
            {
                _errors.Add($"LG index missing {key}");
            }
        }

        var basePath = "lg/" + (LgJson.TextIfSet(index, "base") is { Length: > 0 } declared ? declared : "base/conservative.json");
        var baseDocument = ReadJson(readText, basePath);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var baseProfile = baseDocument?["profile"] as JsonObject;
        ValidateProfile(baseDocument?["profile"], basePath, sourceIds, ids);

        var profiles = new List<JsonObject>();
        foreach (var relativeNode in index["profile_files"] as JsonArray ?? new JsonArray())
        {
            var path = "lg/" + LgJson.Text(relativeNode);
            var document = ReadJson(readText, path);
            if (document is null)
            {
                continue;
            }

            if (LgJson.Int(document["schema_version"]) != 1)
            {
                _errors.Add($"schema_version must be 1 in {path}");
            }

            if (document["key_sets"] is JsonObject keySets)
            {
                foreach (var pair in keySets)
                {
                    if (!IsArrayOfStrings(pair.Value))
                    {
                        _errors.Add($"invalid key set {pair.Key} in {path}");
                        continue;
                    }

                    if (_keySets.ContainsKey(pair.Key))
                    {
                        _errors.Add($"duplicate key set {pair.Key}");
                        continue;
                    }

                    _keySets[pair.Key] = (JsonArray)pair.Value!.DeepClone();
                }
            }

            if (document["profiles"] is not JsonArray documentProfiles)
            {
                _errors.Add($"profiles must be an array in {path}");
                continue;
            }

            foreach (var profile in documentProfiles)
            {
                ValidateProfile(profile, path, sourceIds, ids);
                if (profile is JsonObject profileObject)
                {
                    profiles.Add(profileObject);
                }
            }
        }

        ValidatePictureModePatches(profiles);
        var recipeControls = RecipeControls(profiles);
        LoadRecipes(readText, index, sourceIds, recipeControls);

        // A malformed reviewed file never produces a partly merged profile.
        if (_errors.Count == 0)
        {
            _profiles.AddRange(profiles);
        }

        if (baseProfile?["data"] is JsonObject baseData)
        {
            _base = (JsonObject)baseData.DeepClone();
            _baseProfileId = LgJson.TextIfSet(baseProfile, "profile_id") is { Length: > 0 } id ? id : "lg/base/conservative-v1";
        }

        Version = LgJson.TextIfSet(index, "library_version") is { Length: > 0 } version ? version : "invalid";
    }

    private void ValidatePictureModePatches(List<JsonObject> profiles)
    {
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (signal, name, row) in PictureModeRows(profiles))
        {
            if (row is JsonObject rowObject && rowObject.ContainsKey("value"))
            {
                declared.Add(signal + "/" + name);
            }
        }

        foreach (var (signal, name, _) in PictureModeRows(profiles))
        {
            if (!declared.Contains(signal + "/" + name))
            {
                _errors.Add($"picture-mode patch has no complete declaration: {signal}/{name}");
            }
        }
    }

    private static IEnumerable<(string Signal, string Name, JsonNode? Row)> PictureModeRows(List<JsonObject> profiles)
    {
        foreach (var profile in profiles)
        {
            if ((profile["data"] as JsonObject)?["picture_modes"] is not JsonObject signals)
            {
                continue;
            }

            foreach (var signal in signals)
            {
                if (signal.Value is not JsonObject rows)
                {
                    continue;
                }

                foreach (var row in rows)
                {
                    yield return (signal.Key, row.Key, row.Value);
                }
            }
        }
    }

    private static Dictionary<string, JsonObject> RecipeControls(List<JsonObject> profiles)
    {
        var controls = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var profile in profiles.OrderBy(p => LgJson.Int(p["priority"])))
        {
            if (!LgJson.Text(profile, "profile_id").StartsWith("lg/settings/", StringComparison.Ordinal))
            {
                continue;
            }

            if (((profile["data"] as JsonObject)?["settings"] as JsonObject)?["controls"] is not JsonObject profileControls)
            {
                continue;
            }

            foreach (var control in profileControls)
            {
                if (control.Value is JsonObject controlObject && LgJson.TextIfSet(controlObject, "wire_key") is { Length: > 0 } wireKey)
                {
                    controls[wireKey] = controlObject;
                }
            }
        }

        return controls;
    }

    private void LoadRecipes(Func<string, string?> readText, JsonObject index, HashSet<string> sourceIds, Dictionary<string, JsonObject> recipeControls)
    {
        var recipeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relativeNode in index["recipe_files"] as JsonArray ?? new JsonArray())
        {
            var path = "lg/" + LgJson.Text(relativeNode);
            var document = ReadJson(readText, path);
            if (document is null)
            {
                continue;
            }

            if (LgJson.Int(document["schema_version"]) != 1)
            {
                _errors.Add($"schema_version must be 1 in {path}");
            }

            if (document["recipes"] is not JsonArray recipes)
            {
                _errors.Add($"recipes must be an array in {path}");
                continue;
            }

            foreach (var recipeNode in recipes)
            {
                if (recipeNode is not JsonObject recipe
                    || LgJson.TextIfSet(recipe, "recipe_id").Length == 0
                    || LgJson.TextIfSet(recipe, "signal").Length == 0
                    || recipe["settings"] is not JsonArray settings)
                {
                    _errors.Add($"invalid recipe in {path}");
                    continue;
                }

                var id = LgJson.Text(recipe, "recipe_id");
                if (!recipeIds.Add(id))
                {
                    _errors.Add($"duplicate recipe_id {id}");
                }

                var signal = LgSignal.Normalize(LgJson.Text(recipe, "signal"));
                if (signal is not ("sdr" or "hdr10" or "dv"))
                {
                    _errors.Add($"invalid recipe signal for {id}");
                }

                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var settingNode in settings)
                {
                    if (settingNode is not JsonObject setting
                        || setting["wire_key"] is not JsonValue wireKeyValue
                        || wireKeyValue.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)
                        || !WireKeyRegex().IsMatch(LgJson.Text(wireKeyValue))
                        || !setting.ContainsKey("value"))
                    {
                        _errors.Add($"invalid recipe setting for {id}");
                        continue;
                    }

                    var key = LgJson.Text(wireKeyValue);
                    if (!seenKeys.Add(key))
                    {
                        _errors.Add($"duplicate recipe setting {key} for {id}");
                    }

                    if (!recipeControls.TryGetValue(key, out var control))
                    {
                        _errors.Add($"undeclared recipe setting {key} for {id}");
                        continue;
                    }

                    if (control["signals"] is JsonArray signals && !ContainsIgnoreCase(signals, signal))
                    {
                        _errors.Add($"inapplicable recipe setting {key} for {id}");
                    }

                    var normalized = LgSettingValues.Normalize(control, setting["value"]);
                    if (!normalized.IsValid)
                    {
                        _errors.Add($"invalid recipe value {key} for {id}: {normalized.Error}");
                    }
                }

                foreach (var claim in recipe["evidence"] as JsonArray ?? new JsonArray())
                {
                    if (claim is JsonObject claimObject && !sourceIds.Contains(LgJson.TextIfSet(claimObject, "source_id")))
                    {
                        _errors.Add($"unknown source_id {LgJson.Text(claimObject, "source_id")} for {id}");
                    }
                }

                _recipes.Add(recipe);
            }
        }
    }

    private void ValidateProfile(JsonNode? profileNode, string path, HashSet<string> sourceIds, HashSet<string> ids)
    {
        if (profileNode is not JsonObject profile)
        {
            _errors.Add($"profile is not an object in {path}");
            return;
        }

        var id = LgJson.TextIfSet(profile, "profile_id");
        if (id.Length == 0)
        {
            _errors.Add($"profile_id missing in {path}");
        }
        else if (!ids.Add(id))
        {
            _errors.Add($"duplicate profile_id {id}");
        }

        if (profile["priority"] is null || !UnsignedIntegerRegex().IsMatch(LgJson.Text(profile["priority"])) || LgJson.Int(profile["priority"]) > 1000)
        {
            _errors.Add($"invalid priority for {id}");
        }

        if (profile["match"] is not JsonObject)
        {
            _errors.Add($"match must be an object for {id}");
        }

        if (profile["data"] is not JsonObject)
        {
            _errors.Add($"data must be an object for {id}");
        }

        if (profile["evidence"] is not JsonArray { Count: > 0 } evidence)
        {
            _errors.Add($"evidence must be a non-empty array for {id}");
        }
        else
        {
            foreach (var claim in evidence)
            {
                if (claim is not JsonObject claimObject || claimObject["source_id"] is null || claimObject["strength"] is null)
                {
                    _errors.Add($"invalid evidence entry for {id}");
                    continue;
                }

                if (!sourceIds.Contains(LgJson.Text(claimObject, "source_id")))
                {
                    _errors.Add($"unknown source_id {LgJson.Text(claimObject, "source_id")} for {id}");
                }
            }
        }

        var match = profile["match"] as JsonObject ?? new JsonObject();
        foreach (var pair in match)
        {
            if (!MatchKeys.Contains(pair.Key, StringComparer.Ordinal))
            {
                _errors.Add($"unknown match field {pair.Key} for {id}");
            }
        }

        foreach (var key in new[] { "year_min", "year_max" })
        {
            if (match.ContainsKey(key) && (match[key] is not JsonValue || !FourDigitsRegex().IsMatch(LgJson.Text(match[key]))))
            {
                _errors.Add($"invalid {key} for {id}");
            }
        }

        foreach (var key in new[] { "platform_tokens", "retail_series", "device_classes", "firmware_versions" })
        {
            if (match.ContainsKey(key) && !IsArrayOfStrings(match[key]))
            {
                _errors.Add($"{key} must be an array of strings for {id}");
            }
        }

        foreach (var token in match["platform_tokens"] as JsonArray ?? new JsonArray())
        {
            if (!PlatformTokenRegex().IsMatch(LgJson.Text(token)))
            {
                _errors.Add($"invalid platform token {LgJson.Text(token)} for {id}");
            }
        }

        foreach (var deviceClass in match["device_classes"] as JsonArray ?? new JsonArray())
        {
            if (LgJson.Text(deviceClass) != LgCapabilityIdentity.Projector)
            {
                _errors.Add($"invalid device class {LgJson.Text(deviceClass)} for {id}");
            }
        }

        var data = profile["data"] as JsonObject;
        ValidatePictureModes(data?["picture_modes"], id, sourceIds);
        ValidateOperations(data?["operations"], id);
        ValidateSettings(data?["settings"] as JsonObject, id);
    }

    private void ValidatePictureModes(JsonNode? modesNode, string id, HashSet<string> sourceIds)
    {
        if (modesNode is null)
        {
            return;
        }

        if (modesNode is not JsonObject modes)
        {
            _errors.Add($"picture_modes must be an object for {id}");
            return;
        }

        foreach (var signal in modes)
        {
            if (signal.Key is not ("sdr" or "hdr10" or "dv" or "hlg") || signal.Value is not JsonObject rows)
            {
                _errors.Add($"invalid picture-mode signal {signal.Key} for {id}");
                continue;
            }

            foreach (var entry in rows)
            {
                var name = entry.Key;
                if (entry.Value is not JsonObject row)
                {
                    _errors.Add($"invalid picture-mode record {name} for {id}");
                    continue;
                }

                if (row.ContainsKey("value"))
                {
                    foreach (var required in new[] { "label", "settings_key", "settings_value", "aliases", "offered", "selection", "readback", "calibration", "source_ids" })
                    {
                        if (!row.ContainsKey(required))
                        {
                            _errors.Add($"picture-mode record {name} missing {required} in {id}");
                        }
                    }

                    if (LgJson.TextIfSet(row, "value") != name)
                    {
                        _errors.Add($"picture-mode key and value differ for {name} in {id}");
                    }
                }

                foreach (var field in new[] { "value", "label", "settings_key", "settings_value" })
                {
                    if (row.ContainsKey(field) && (row[field] is not JsonValue || LgJson.Text(row[field]).Length == 0))
                    {
                        _errors.Add($"invalid picture-mode {field} for {name} in {id}");
                    }
                }

                if (row.ContainsKey("aliases") && !IsArrayOfStrings(row["aliases"]))
                {
                    _errors.Add($"invalid picture-mode aliases for {name} in {id}");
                }

                if (row.ContainsKey("offered") && !IsBoolean(row["offered"]))
                {
                    _errors.Add($"invalid picture-mode offered flag for {name} in {id}");
                }

                foreach (var operation in new[] { "selection", "readback", "calibration" })
                {
                    if (!row.ContainsKey(operation))
                    {
                        continue;
                    }

                    if (row[operation] is not JsonObject op)
                    {
                        _errors.Add($"invalid picture-mode {operation} for {name} in {id}");
                        continue;
                    }

                    var state = LgJson.TextIfSet(op, "support_state");
                    if (op.ContainsKey("support_state") && !SupportStates.Contains(state, StringComparer.Ordinal))
                    {
                        _errors.Add($"invalid picture-mode {operation} state for {name} in {id}");
                    }

                    foreach (var field in new[] { "bank", "internal_mode" })
                    {
                        if (op.ContainsKey(field) && op[field] is JsonObject or JsonArray)
                        {
                            _errors.Add($"invalid picture-mode {field} for {name} in {id}");
                        }
                    }

                    var bank = LgJson.TextIfSet(op, "bank");
                    var internalMode = LgJson.TextIfSet(op, "internal_mode");
                    if (operation == "calibration" && state is "inventory" or "supported" or "verified" && (bank.Length == 0 || internalMode.Length == 0))
                    {
                        _errors.Add($"calibratable picture mode requires a bank for {name} in {id}");
                    }

                    if (operation == "calibration" && bank.Length != 0 && internalMode.Length != 0
                        && LgCalibrationModeNames.WirePictureMode(internalMode) != bank)
                    {
                        _errors.Add($"inconsistent calibration wire namespace for {name} in {id}");
                    }
                }

                if (row.ContainsKey("source_ids"))
                {
                    if (!IsArrayOfStrings(row["source_ids"]))
                    {
                        _errors.Add($"invalid picture-mode sources for {name} in {id}");
                    }
                    else
                    {
                        foreach (var source in (JsonArray)row["source_ids"]!)
                        {
                            if (!sourceIds.Contains(LgJson.Text(source)))
                            {
                                _errors.Add($"unknown picture-mode source {LgJson.Text(source)} for {name} in {id}");
                            }
                        }
                    }
                }
            }
        }
    }

    private void ValidateOperations(JsonNode? operationsNode, string id)
    {
        if (operationsNode is null)
        {
            return;
        }

        if (operationsNode is not JsonObject operations)
        {
            _errors.Add($"operations must be an object for {id}");
            return;
        }

        foreach (var pair in operations)
        {
            if (pair.Value is not JsonObject operation || !SupportStates.Contains(LgJson.TextIfSet(operation, "support_state"), StringComparer.Ordinal))
            {
                _errors.Add($"invalid operation {pair.Key} for {id}");
            }
        }
    }

    private void ValidateSettings(JsonObject? settings, string id)
    {
        if (settings is null)
        {
            return;
        }

        if (settings.ContainsKey("best_available"))
        {
            if (settings["best_available"] is not JsonObject policy)
            {
                _errors.Add($"best_available must be an object for {id}");
            }
            else
            {
                if (policy.ContainsKey("unverified_write_signals")
                    && (!IsArrayOfStrings(policy["unverified_write_signals"])
                        || ((JsonArray)policy["unverified_write_signals"]!).Any(s => LgJson.Text(s) is not ("sdr" or "hdr10" or "hlg" or "dv"))))
                {
                    _errors.Add($"invalid unverified_write_signals for {id}");
                }

                if (policy.ContainsKey("manual_keys") && !IsArrayOfStrings(policy["manual_keys"]))
                {
                    _errors.Add($"invalid best_available manual_keys for {id}");
                }

                foreach (var flag in new[] { "enabled", "manual_on_unavailable_read" })
                {
                    if (policy.ContainsKey(flag) && !IsBoolean(policy[flag]))
                    {
                        _errors.Add($"invalid best_available {flag} for {id}");
                    }
                }
            }
        }

        foreach (var group in new[] { "controls", "ddc_controls" })
        {
            if (!settings.ContainsKey(group))
            {
                continue;
            }

            if (settings[group] is not JsonObject controls)
            {
                _errors.Add($"{group} must be an object for {id}");
                continue;
            }

            foreach (var pair in controls)
            {
                if (pair.Value is not JsonObject control)
                {
                    _errors.Add($"invalid control {pair.Key} for {id}");
                    continue;
                }

                if (control.ContainsKey("write"))
                {
                    if (control["write"] is not JsonObject write)
                    {
                        _errors.Add($"invalid write contract for {pair.Key} in {id}");
                        continue;
                    }

                    if (write.ContainsKey("allow_unverified_readback") && !IsBoolean(write["allow_unverified_readback"]))
                    {
                        _errors.Add($"invalid allow_unverified_readback for {pair.Key} in {id}");
                    }
                }

                if (control["value_schema"] is null)
                {
                    continue;
                }

                if (control["value_schema"] is not JsonObject schema || !SchemaTypes.Contains(LgJson.TextIfSet(schema, "type"), StringComparer.Ordinal))
                {
                    _errors.Add($"invalid value schema for {pair.Key} in {id}");
                    continue;
                }

                if (LgJson.TryNumber(schema["minimum"], out var minimum) && LgJson.TryNumber(schema["maximum"], out var maximum) && minimum > maximum)
                {
                    _errors.Add($"invalid numeric range for {pair.Key} in {id}");
                }

                if (schema.ContainsKey("known_values") && !IsArrayOfStrings(schema["known_values"]))
                {
                    _errors.Add($"invalid enum values for {pair.Key} in {id}");
                }
            }
        }
    }

    /// <summary>
    /// Resolves a TV to its effective capability profile. The result is
    /// cached per identity; treat it as read-only.
    /// </summary>
    public LgCapabilityProfile Resolve(LgGeneration? generation)
    {
        var identity = LgCapabilityIdentity.From(generation);
        return _resolved.GetOrAdd(StableJson.Encode(identity.ToJson()), _ => Compute(identity));
    }

    /// <summary>
    /// Returns the calibration recipe for a signal ("sdr", "hdr10" or
    /// "dolby_vision"; "hdr" and "dv" are accepted as aliases), or null.
    /// </summary>
    public JsonObject? Recipe(string? signal)
    {
        var wanted = (signal ?? string.Empty).ToLowerInvariant();
        if (wanted is "dv" or "dolbyvision")
        {
            wanted = "dolby_vision";
        }
        else if (wanted == "hdr")
        {
            wanted = "hdr10";
        }

        foreach (var recipe in _recipes)
        {
            if (LgJson.TextIfSet(recipe, "signal") == wanted)
            {
                return (JsonObject)recipe.DeepClone();
            }
        }

        return null;
    }

    private LgCapabilityProfile Compute(LgCapabilityIdentity identity)
    {
        var effective = (JsonObject)_base.DeepClone();
        var applied = new List<string> { _baseProfileId };
        var evidence = new JsonArray();

        var matched = _profiles
            .Where(p => Matches(p, identity))
            .OrderBy(p => LgJson.Int(p["priority"]))
            .ThenBy(p => LgJson.TextIfSet(p, "profile_id"), StringComparer.Ordinal);
        foreach (var profile in matched)
        {
            effective = Merge(effective, profile["data"]) as JsonObject ?? new JsonObject();
            applied.Add(LgJson.Text(profile, "profile_id"));
            foreach (var claim in profile["evidence"] as JsonArray ?? new JsonArray())
            {
                evidence.Add(claim?.DeepClone());
            }
        }

        effective = (JsonObject)ExpandKeySets(effective)!;
        var hasPlatform = applied.Any(a => a.StartsWith("lg/platform/", StringComparison.Ordinal));
        var hasFirmware = applied.Any(a => a.StartsWith("lg/firmware/", StringComparison.Ordinal));
        var hasSeries = applied.Any(a => a.StartsWith("lg/series/", StringComparison.Ordinal));
        var hasModel = applied.Any(a => a.StartsWith("lg/model/", StringComparison.Ordinal));
        var status = hasFirmware ? "exact_firmware" : hasSeries ? "series" : hasPlatform ? "platform" : hasModel ? "retail_model_fallback" : "conservative";

        var warnings = new List<string>();
        var expectedToken = LgJson.TextIfSet(effective["identity"] as JsonObject, "expected_platform_token");
        if (hasPlatform && expectedToken.Length != 0 && expectedToken != identity.PlatformToken)
        {
            warnings.Add($"Retail model suggests {expectedToken}, but the TV reports {identity.PlatformToken}; internal platform wins.");
        }

        if (!IsValid)
        {
            warnings.Add("Capability library failed validation; conservative data only.");
        }

        var recipeIds = new List<string>();
        var recipes = new List<JsonObject>();
        foreach (var recipe in _recipes)
        {
            var applies = recipe["applies_to"] as JsonObject;
            if (applies?["model_year_min"] is not null && identity.ModelYear != 0 && identity.ModelYear < LgJson.Int(applies["model_year_min"]))
            {
                continue;
            }

            if (applies?["model_year_max"] is not null && identity.ModelYear != 0 && identity.ModelYear > LgJson.Int(applies["model_year_max"]))
            {
                continue;
            }

            recipeIds.Add(LgJson.Text(recipe, "recipe_id"));
            recipes.Add((JsonObject)recipe.DeepClone());
        }

        var appliedJson = new JsonArray();
        foreach (var name in applied)
        {
            appliedJson.Add(name);
        }

        var fingerprint = new JsonObject
        {
            ["library_version"] = Version,
            ["identity"] = identity.ToJson(),
            ["applied_profiles"] = appliedJson,
            ["data"] = effective.DeepClone(),
        };
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(StableJson.Encode(fingerprint))));
        var shortIdentity = identity.PlatformToken.Length != 0 ? identity.PlatformToken : identity.RetailSeries.Length != 0 ? identity.RetailSeries : "unknown";

        return new LgCapabilityProfile(this)
        {
            LibraryVersion = Version,
            LibraryValid = IsValid,
            ProfileId = $"lg/effective/{shortIdentity}/{status}/{Version}",
            ProfileHash = hash,
            MatchStatus = status,
            PlatformProfileApplied = hasPlatform,
            Identity = identity,
            AppliedProfiles = applied,
            Warnings = warnings,
            AvailableRecipes = recipeIds,
            Recipes = recipes,
            Evidence = evidence,
            Data = effective,
        };
    }

    private static bool Matches(JsonObject profile, LgCapabilityIdentity identity)
    {
        if (profile["match"] is not JsonObject match)
        {
            return false;
        }

        if (match["platform_tokens"] is JsonArray tokens && !ContainsIgnoreCase(tokens, identity.PlatformToken))
        {
            return false;
        }

        if (match["retail_series"] is JsonArray series && !ContainsIgnoreCase(series, identity.RetailSeries))
        {
            return false;
        }

        if (match["device_classes"] is JsonArray classes && !ContainsIgnoreCase(classes, identity.DeviceClass))
        {
            return false;
        }

        if (match["firmware_versions"] is JsonArray firmware && !ContainsIgnoreCase(firmware, identity.FirmwareVersion))
        {
            return false;
        }

        if (match["year_min"] is not null && identity.ModelYear < LgJson.Int(match["year_min"]))
        {
            return false;
        }

        return match["year_max"] is null || identity.ModelYear <= LgJson.Int(match["year_max"]);
    }

    /// <summary>
    /// Overlays one JSON value on another. Objects merge key by key; anything
    /// else, including an array, replaces the inherited value outright so a
    /// more specific profile can remove an entry.
    /// </summary>
    internal static JsonNode? Merge(JsonNode? baseNode, JsonNode? overlay)
    {
        if (baseNode is not JsonObject baseObject || overlay is not JsonObject overlayObject)
        {
            return overlay?.DeepClone();
        }

        var result = (JsonObject)baseObject.DeepClone();
        foreach (var pair in overlayObject)
        {
            if (result[pair.Key] is JsonObject existing && pair.Value is JsonObject)
            {
                var merged = Merge(existing, pair.Value);
                result[pair.Key] = merged;
            }
            else
            {
                result[pair.Key] = pair.Value?.DeepClone();
            }
        }

        return result;
    }

    private JsonNode? ExpandKeySets(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                var result = new JsonObject();
                foreach (var pair in obj)
                {
                    result[pair.Key] = ExpandKeySets(pair.Value);
                }

                if (result["picture_key_set"] is not null)
                {
                    var name = LgJson.Text(result["picture_key_set"]);
                    result["picture_keys"] = _keySets.TryGetValue(name, out var set) ? set.DeepClone() : new JsonArray();
                }

                return result;
            case JsonArray array:
                var copy = new JsonArray();
                foreach (var item in array)
                {
                    copy.Add(ExpandKeySets(item));
                }

                return copy;
            default:
                return node?.DeepClone();
        }
    }

    internal static bool ContainsIgnoreCase(JsonArray array, string needle)
    {
        foreach (var item in array)
        {
            if (string.Equals(LgJson.TextIfSet(item), needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsArrayOfStrings(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return false;
        }

        foreach (var item in array)
        {
            if (item is not JsonValue value || value.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsBoolean(JsonNode? node)
        => node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False;

    private static JsonObject BuiltInConservative() => new()
    {
        ["runtime"] = new JsonObject
        {
            ["reset_method"] = "ddc_cal_identity",
            ["white_balance_channel"] = "ddc_1d",
            ["picturemode_readable"] = false,
            ["readback_supported"] = false,
            ["hdr_tonemap"] = false,
            ["dv_mode"] = "1d_only",
        },
        ["calibration"] = new JsonObject
        {
            ["session"] = new JsonObject { ["support_state"] = "unknown" },
            ["one_d_lut"] = new JsonObject { ["support_state"] = "unknown", ["points_per_channel"] = 1024, ["channels"] = 3, ["value_minimum"] = 0, ["value_maximum"] = 32767 },
            ["three_d_lut"] = new JsonObject { ["support_state"] = "unknown", ["grid_size"] = null, ["channels"] = 3, ["bit_depth"] = 12, ["value_minimum"] = 0, ["value_maximum"] = 4095, ["axis_order"] = "R fastest, G middle, B slowest" },
            ["dolby_vision_configuration"] = new JsonObject { ["support_state"] = "unknown", ["format_generation"] = null },
        },
        ["settings"] = new JsonObject
        {
            ["public_routes"] = new JsonObject
            {
                ["read"] = new JsonObject { ["support_state"] = "unknown", ["picture_keys"] = new JsonArray() },
                ["write"] = new JsonObject { ["support_state"] = "unknown", ["picture_keys"] = new JsonArray() },
            },
        },
    };

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex UnsignedIntegerRegex();

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex FourDigitsRegex();

    [GeneratedRegex(@"^W\d{2}[A-Z]$")]
    private static partial Regex PlatformTokenRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*$")]
    private static partial Regex WireKeyRegex();
}

/// <summary>Signal-mode names as the capability database spells them.</summary>
public static partial class LgSignal
{
    /// <summary>
    /// Normalizes a signal name: "dolby vision" and "dolbyvision" become
    /// "dv", "hdr" and "pq" become "hdr10", and other names are lower-cased.
    /// </summary>
    public static string Normalize(string? signal)
    {
        var name = SeparatorRegex().Replace((signal ?? string.Empty).ToLowerInvariant(), "_");
        return name switch
        {
            "dolby_vision" or "dolbyvision" => "dv",
            "hdr" or "pq" => "hdr10",
            _ => name,
        };
    }

    /// <summary>The signal a picture-mode name implies when the caller did not say: "dv", "hdr10" or "sdr".</summary>
    public static string ImpliedBy(string? pictureMode)
    {
        var mode = pictureMode ?? string.Empty;
        if (mode.StartsWith("dolby", StringComparison.OrdinalIgnoreCase))
        {
            return "dv";
        }

        return mode.StartsWith("hdr", StringComparison.OrdinalIgnoreCase) ? "hdr10" : "sdr";
    }

    [GeneratedRegex(@"[\s-]+")]
    private static partial Regex SeparatorRegex();
}

/// <summary>Names used on the calibration channel.</summary>
public static class LgCalibrationModeNames
{
    /// <summary>
    /// Converts an internal calibration mode name to the name sent to the TV.
    /// Internally Dolby Vision modes are spelled "dolby_hdr_*"; the TV accepts
    /// only "dolby_*" and rejects the longer spelling.
    /// </summary>
    public static string WirePictureMode(string? calibrationMode)
    {
        if (string.IsNullOrEmpty(calibrationMode))
        {
            return calibrationMode ?? string.Empty;
        }

        return calibrationMode.StartsWith("dolby_hdr_", StringComparison.Ordinal)
            ? "dolby_" + calibrationMode["dolby_hdr_".Length..]
            : calibrationMode;
    }
}
