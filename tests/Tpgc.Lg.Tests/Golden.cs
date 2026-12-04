using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Tpgc.Lg.Tests;

/// <summary>
/// Reference values recorded from the product this library was ported from.
/// Tests compare the port's output with them byte for byte.
/// </summary>
internal static class Golden
{
    private static readonly Lazy<JsonObject> Lazy = new(() => (JsonObject)JsonNode.Parse(Read("Fixtures/perl-golden.json"))!);

    public static JsonObject Root => Lazy.Value;

    public static JsonArray Array(string name) => (JsonArray)Root[name]!;

    public static JsonObject Object(string name) => (JsonObject)Root[name]!;

    public static IEnumerable<JsonObject> Identities => Array("identities").Select(n => (JsonObject)n!);

    public static JsonObject Calibration(string name)
        => (JsonObject)Array("calibration").Select(n => (JsonObject)n!).Single(n => (string?)n["name"] == name)["payload"]!;

    public static string Read(string logicalName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException("Missing fixture " + logicalName);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static LgGeneration Generation(JsonObject identity)
        => LgGeneration.FromInfo((JsonObject)identity["system"]!, (JsonObject)identity["software"]!, (JsonObject)identity["hello"]!);

    /// <summary>Reads a value recorded as 1/0, true/false or a number as a truth value.</summary>
    public static bool Truthy(JsonNode? node) => Tpgc.Lg.Protocol.LgJson.IsTruthy(node);
}
