using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Profiling;

public static partial class IccFineTune
{
    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,64}$")]
    private static partial Regex SessionPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._()-]{1,80}$")]
    private static partial Regex OutputPattern();

    [GeneratedRegex(@"-FineTuned(?:-\d+)?$")]
    private static partial Regex FineTunedSuffix();

    /// <summary>True for a valid session id: 8 to 64 of A-Z, a-z, 0-9, _ and -.</summary>
    public static bool IsSessionId(string? session) => session is not null && SessionPattern().IsMatch(session);

    /// <summary>True for a valid explicit output stem: 1 to 80 of A-Z, a-z, 0-9, . _ ( ) -, without "..", not ending ".icc".</summary>
    public static bool IsOutputStem(string? stem) =>
        stem is not null && OutputPattern().IsMatch(stem) && !stem.Contains("..", StringComparison.Ordinal)
        && !stem.EndsWith(".icc", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The output stem of a pass: the requested stem when it is valid (a session overwrites it on
    /// every pass), otherwise "&lt;parent stem&gt;-FineTuned" with an existing "-FineTuned" or
    /// "-FineTuned-N" suffix removed first, numbered "-FineTuned-2" to "-FineTuned-99" while a
    /// profile of that name exists in <paramref name="outputDirectory"/>.
    /// </summary>
    public static string OutputStem(string parentPath, string outputDirectory, string? requestedStem = null)
    {
        if (IsOutputStem(requestedStem)) return requestedStem!;
        var stem = Path.GetFileName(parentPath);
        if (stem.EndsWith(".icc", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        stem = FineTunedSuffix().Replace(stem, "");
        var name = stem + "-FineTuned";
        int suffix = 2;
        while (File.Exists(Path.Combine(outputDirectory, name + ".icc")))
        {
            name = stem + "-FineTuned-" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            suffix++;
            if (suffix > 99) break;
        }
        return name;
    }

    private static readonly JsonSerializerOptions StateJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    /// <summary>The private files of a session: state, best measured profile and its sidecar.</summary>
    private static (string State, string Best, string Sidecar) SessionPaths(string outputDirectory, string? session)
    {
        if (!IsSessionId(session)) throw new IccProfileException("Invalid fine-tune session");
        var prefix = Path.Combine(outputDirectory, ".icc-finetune-session-" + session);
        return (prefix + ".json", prefix + ".best-profile", prefix + ".best-sidecar");
    }

    /// <summary>Replaces a file without exposing a partial one.</summary>
    private static void WriteAtomic(string path, byte[] content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temporary = Path.Combine(directory, ".icc-finetune-write-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
                // Best effort only.
            }
            throw;
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best effort only.
        }
    }

    private static JsonObject? ReadJsonObject(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? NumberOf(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        var text = value.GetValueKind() switch
        {
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.String => value.GetValue<string>(),
            _ => null,
        };
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private static T? ObjectOf<T>(JsonNode? node) where T : class =>
        node is JsonObject ? node.Deserialize<T>(StateJson) : null;

    private static JsonNode? NodeOf<T>(T? value) where T : class =>
        value is null ? null : JsonSerializer.SerializeToNode(value, StateJson);

    /// <summary>
    /// Keeps the best profile that was actually measured in a session. The tuner writes each new
    /// candidate over the public output file, so this private checkpoint is the only way to put the
    /// best measured bytes back after a later pass regresses. Returns null without a session.
    /// </summary>
    private static JsonObject? CheckpointSession(FineTuneRequest request, string outputStem, string outputDirectory, byte[] profileData,
        double score, FineTuneBeforeDe beforeDe, string profileName, string mode, FineTuneColorDe? colorDe, double worstDe)
    {
        if (string.IsNullOrEmpty(request.SessionId)) return null;
        var (statePath, bestPath, sidecarPath) = SessionPaths(outputDirectory, request.SessionId);
        if (!IsOutputStem(outputStem)) throw new IccProfileException("Invalid fine-tune output name");
        var state = ReadJsonObject(statePath) ?? [];
        if (state.Count > 0 && (string?)state["output"] != outputStem) throw new IccProfileException("Fine-tune session output changed");
        double? prior = state.ContainsKey("best_score") ? NumberOf(state["best_score"]) : NumberOf(state["best_worst_de"]);
        if (prior is null || score < prior.Value)
        {
            WriteAtomic(bestPath, profileData);
            var parentSidecar = request.ParentPath + ".finetune.json";
            if (File.Exists(parentSidecar)) WriteAtomic(sidecarPath, File.ReadAllBytes(parentSidecar));
            else DeleteQuietly(sidecarPath);
            state = new JsonObject
            {
                ["output"] = outputStem,
                ["best_score"] = Math.Round(score, 3),
                ["best_worst_de"] = Math.Round(worstDe, 3),
                ["best_before_de"] = NodeOf(beforeDe),
                ["best_color_de"] = NodeOf(colorDe),
                ["best_pass"] = request.Pass,
                ["best_profile"] = Path.GetFileName(profileName),
                ["mode"] = mode,
            };
            WriteAtomic(statePath, Encoding.UTF8.GetBytes(state.ToJsonString()));
        }
        return state;
    }

    /// <summary>
    /// Ends a session: writes the best measured checkpoint over "&lt;outputStem&gt;.icc" with a
    /// "&lt;file&gt;.finetune.json" record of the selection, then deletes the private session files.
    /// </summary>
    /// <param name="outputDirectory">The folder the session's passes were written to.</param>
    /// <param name="sessionId">The session id the passes used.</param>
    /// <param name="outputStem">The explicit output stem the passes used.</param>
    public static FineTuneFinalizeResult FinalizeSession(string outputDirectory, string sessionId, string outputStem)
    {
        ArgumentNullException.ThrowIfNull(outputDirectory);
        try
        {
            var (statePath, bestPath, sidecarPath) = SessionPaths(outputDirectory, sessionId);
            if (!File.Exists(statePath) || !File.Exists(bestPath)) throw new IccProfileException("Fine-tune session has no measured checkpoint");
            var state = JsonNode.Parse(File.ReadAllText(statePath)) as JsonObject ?? throw new IccProfileException("Fine-tune session has no measured checkpoint");
            if (!IsOutputStem(outputStem) || outputStem != (string?)state["output"]) throw new IccProfileException("Invalid fine-tune output name");
            var outName = outputStem + ".icc";
            var outPath = Path.Combine(outputDirectory, outName);
            WriteAtomic(outPath, File.ReadAllBytes(bestPath));

            var metadata = ReadJsonObject(sidecarPath) ?? [];
            double? bestScore = state.ContainsKey("best_score") ? NumberOf(state["best_score"]) : NumberOf(state["best_worst_de"]);
            metadata["status"] = "ok";
            metadata["file"] = outName;
            metadata["mode"] = state["mode"]?.DeepClone();
            metadata["worst_de"] = state["best_worst_de"]?.DeepClone();
            metadata["before_de"] = state["best_before_de"]?.DeepClone();
            metadata["color_de"] = state["best_color_de"]?.DeepClone();
            metadata["selection_score"] = bestScore;
            metadata["selection"] = new JsonObject
            {
                ["method"] = "best_measured_global_colour_score",
                ["pass"] = state["best_pass"]?.DeepClone(),
                ["measured_profile"] = state["best_profile"]?.DeepClone(),
            };
            WriteAtomic(outPath + ".finetune.json", Encoding.UTF8.GetBytes(metadata.ToJsonString()));
            foreach (var path in new[] { statePath, bestPath, sidecarPath }) DeleteQuietly(path);
            return new FineTuneFinalizeResult
            {
                File = outName,
                BestPass = NumberOf(state["best_pass"]) is { } pass ? (int)pass : null,
                BestWorstDe = NumberOf(state["best_worst_de"]),
                BestBeforeDe = ObjectOf<FineTuneBeforeDe>(state["best_before_de"]),
                BestColorDe = ObjectOf<FineTuneColorDe>(state["best_color_de"]),
                BestScore = bestScore,
                MeasuredProfile = (string?)state["best_profile"],
            };
        }
        catch (Exception error) when (error is IccProfileException or IOException or UnauthorizedAccessException or JsonException)
        {
            return FineTuneFinalizeResult.Failure(error.Message);
        }
    }
}
