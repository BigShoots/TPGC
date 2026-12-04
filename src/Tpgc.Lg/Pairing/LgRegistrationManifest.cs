using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Pairing;

/// <summary>The identity a client presents when it registers with the TV.</summary>
public enum LgManifestStyle
{
    /// <summary>The signed remote-control identity accepted by webOS releases before 11.</summary>
    LegacySigned,

    /// <summary>The signed test remote identity. webOS 11 and later grant it the calibration writes.</summary>
    TestRemote,

    /// <summary>A minimal identity with no signature, used when a TV rejects the signed one.</summary>
    Unsigned,

    /// <summary>A generic identity with its own application id and no signature block.</summary>
    Generic,
}

/// <summary>The way the TV asks the viewer to approve a new client.</summary>
public enum LgPairingType
{
    /// <summary>The TV shows a prompt and the viewer accepts it with the remote.</summary>
    Prompt,

    /// <summary>The TV shows a PIN that must be typed into the client.</summary>
    Pin,

    /// <summary>The TV may show a prompt or a PIN.</summary>
    Combined,

    /// <summary>The PIN variant used by LG's phone-switching flow.</summary>
    LgSwitchPin,
}

/// <summary>Builds the registration message and its manifest.</summary>
public static partial class LgRegistrationManifest
{
    private const string LegacySignature =
        "eyJhbGdvcml0aG0iOiJSU0EtU0hBMjU2Iiwia2V5SWQiOiJ0ZXN0LXNpZ25pbm" +
        "ctY2VydCIsInNpZ25hdHVyZVZlcnNpb24iOjF9.hrVRgjCwXVvE2OOSpDZ58hR" +
        "+59aFNwYDyjQgKk3auukd7pcegmE2CzPCa0bJ0ZsRAcKkCTJrWo5iDzNhMBWRy" +
        "aMOv5zWSrthlf7G128qvIlpMT0YNY+n/FaOHE73uLrS/g7swl3/qH/BGFG2Hu4" +
        "RlL48eb3lLKqTt2xKHdCs6Cd4RMfJPYnzgvI4BNrFUKsjkcu+WD4OO2A27Pq1n" +
        "50cMchmcaXadJhGrOqH5YmHdOCj5NSHzJYrsW0HPlpuAx/ECMeIZYDh6RMqaFM" +
        "2DXzdKX9NmmyqzJ3o/0lkk/N97gfVRLW5hA29yeAwaCViZNCP8iC9aO0q9fQoj" +
        "oa7NQnAtw==";

    private const string TestRemoteSignature =
        "eyJhbGdvcml0aG0iOiJSU0EtU0hBMjU2Iiwia2V5SWQiOiJ0ZXN0LXNpZ25pbm" +
        "ctY2VydCIsInNpZ25hdHVyZVZlcnNpb24iOjF9.CHgjyv0gsB4sHNSJ2VVHFdk" +
        "4yvc+XdMCxOtQChuXKqFNMVGYb9PmcsiDI98tP4ylQVWZDJfjQgjktez7ccQq9" +
        "DLFmKpiF/RRlPz8RycRAkJkAzlZfwIUrIFC9QCxnigPVKk4BYiTmUf/dyijz9w" +
        "FdmLujMtLsD8K53/tf5tjDIuUbz46OfIsrMr+9YaAlhrQz9HJPL8mWhKIRPX18" +
        "5ObbZTXyr+tp6/XLbas0G/jW8Q5d9d3YaFt9cYVadiS7cDU3uGL4kLZO59L3r9" +
        "CvLtwfd6N11P5DIumA1o8vIx3fM//eX2JNk8UYDJ4huAhK69qh26EGiIJ+iTyn" +
        "VJerrv4Xg==";

    private static readonly string[] FullPermissions =
    {
        "LAUNCH", "LAUNCH_WEBAPP", "APP_TO_APP", "CLOSE", "TEST_OPEN", "TEST_PROTECTED",
        "CONTROL_AUDIO", "CONTROL_DISPLAY", "CONTROL_INPUT_JOYSTICK", "CONTROL_INPUT_MEDIA_RECORDING",
        "CONTROL_INPUT_MEDIA_PLAYBACK", "CONTROL_INPUT_TV", "CONTROL_POWER", "CONTROL_TV_SCREEN",
        "READ_APP_STATUS", "READ_CURRENT_CHANNEL", "READ_INPUT_DEVICE_LIST", "READ_NETWORK_STATE",
        "READ_RUNNING_APPS", "READ_TV_CHANNEL_LIST", "WRITE_NOTIFICATION_TOAST", "READ_POWER_STATE",
        "READ_COUNTRY_INFO", "CONTROL_INPUT_TEXT", "CONTROL_MOUSE_AND_KEYBOARD",
        "READ_INSTALLED_APPS", "READ_SETTINGS", "WRITE_SETTINGS", "WRITE_NOTIFICATION_ALERT",
    };

    private static readonly string[] UnsignedPermissions =
    {
        "LAUNCH", "LAUNCH_WEBAPP", "APP_TO_APP", "CLOSE",
        "CONTROL_AUDIO", "CONTROL_DISPLAY", "CONTROL_INPUT_JOYSTICK", "CONTROL_INPUT_MEDIA_RECORDING",
        "CONTROL_INPUT_MEDIA_PLAYBACK", "CONTROL_INPUT_TV", "CONTROL_POWER", "CONTROL_TV_SCREEN",
        "READ_APP_STATUS", "READ_CURRENT_CHANNEL", "READ_INPUT_DEVICE_LIST", "READ_NETWORK_STATE",
        "READ_RUNNING_APPS", "READ_TV_CHANNEL_LIST", "WRITE_NOTIFICATION_TOAST", "READ_POWER_STATE",
        "READ_COUNTRY_INFO", "CONTROL_INPUT_TEXT", "CONTROL_MOUSE_AND_KEYBOARD",
        "READ_INSTALLED_APPS", "READ_SETTINGS", "WRITE_SETTINGS", "WRITE_NOTIFICATION_ALERT",
    };

    private static readonly string[] TestRemotePermissions =
    {
        "LAUNCH", "LAUNCH_WEBAPP", "TEST_OPEN", "TEST_PROTECTED",
        "CONTROL_AUDIO", "CONTROL_DISPLAY", "CONTROL_INPUT_JOYSTICK", "CONTROL_INPUT_MEDIA_RECORDING",
        "CONTROL_INPUT_MEDIA_PLAYBACK", "CONTROL_INPUT_TV", "CONTROL_POWER", "CONTROL_INPUT_TEXT",
        "CONTROL_MOUSE_AND_KEYBOARD", "READ_APP_STATUS", "READ_CURRENT_CHANNEL", "READ_INPUT_DEVICE_LIST",
        "READ_NETWORK_STATE", "READ_INSTALLED_APPS", "READ_TV_CHANNEL_LIST", "READ_SETTINGS",
        "WRITE_NOTIFICATION_TOAST",
    };

    private static readonly string[] SignedPermissions =
    {
        "TEST_SECURE", "CONTROL_INPUT_TEXT", "CONTROL_MOUSE_AND_KEYBOARD",
        "READ_INSTALLED_APPS", "READ_LGE_SDX", "READ_NOTIFICATIONS", "SEARCH",
        "WRITE_SETTINGS", "WRITE_NOTIFICATION_ALERT", "CONTROL_POWER",
        "READ_CURRENT_CHANNEL", "READ_RUNNING_APPS", "READ_UPDATE_INFO",
        "UPDATE_FROM_REMOTE_APP", "READ_LGE_TV_INPUT_EVENTS", "READ_TV_CURRENT_TIME",
    };

    private static readonly string[] TestRemoteSignedPermissions =
    {
        "TEST_SECURE", "READ_RUNNING_APPS", "READ_LGE_SDX", "READ_LGE_TV_INPUT_EVENTS",
        "READ_NOTIFICATIONS", "SEARCH", "WRITE_SETTINGS", "WRITE_NOTIFICATION_ALERT",
        "READ_UPDATE_INFO", "UPDATE_FROM_REMOTE_APP",
    };

    /// <summary>The id the registration message carries; the TV echoes it in every registration reply.</summary>
    public const string RegisterMessageId = "register_0";

    /// <summary>The first message sent on a new connection. The TV answers with its device facts.</summary>
    public static JsonObject HelloMessage() => new()
    {
        ["id"] = "hello",
        ["type"] = "hello",
        ["payload"] = new JsonObject(),
    };

    /// <summary>
    /// Chooses the identity from the TV's hello payload: the test remote
    /// identity when the reported OS release is 11 or later, otherwise the
    /// legacy signed identity.
    /// </summary>
    public static LgManifestStyle StyleFromHello(JsonObject? helloInfo)
    {
        var release = LgJson.TextIfSet(helloInfo, "deviceOSReleaseVersion");
        var match = LeadingNumberRegex().Match(release);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var major) && major >= 11)
        {
            return LgManifestStyle.TestRemote;
        }

        return LgManifestStyle.LegacySigned;
    }

    /// <summary>The short name of a style as stored in the per-TV memo: "legacy_signed", "test_remote", "unsigned" or "generic".</summary>
    public static string StyleName(LgManifestStyle style) => style switch
    {
        LgManifestStyle.TestRemote => "test_remote",
        LgManifestStyle.Unsigned => "unsigned",
        LgManifestStyle.Generic => "generic",
        _ => "legacy_signed",
    };

    /// <summary>Parses a stored style name. Unknown names give the legacy signed identity.</summary>
    public static LgManifestStyle ParseStyleName(string? name) => (name ?? string.Empty).ToLowerInvariant() switch
    {
        "test_remote" => LgManifestStyle.TestRemote,
        "unsigned" => LgManifestStyle.Unsigned,
        "generic" => LgManifestStyle.Generic,
        _ => LgManifestStyle.LegacySigned,
    };

    /// <summary>Builds the manifest object for an identity.</summary>
    public static JsonObject Build(LgManifestStyle style)
    {
        switch (style)
        {
            case LgManifestStyle.LegacySigned:
                return new JsonObject
                {
                    ["appVersion"] = "1.1",
                    ["manifestVersion"] = 1,
                    ["permissions"] = Strings(FullPermissions),
                    ["signatures"] = new JsonArray(new JsonObject { ["signature"] = LegacySignature, ["signatureVersion"] = 1 }),
                    ["signed"] = new JsonObject
                    {
                        ["appId"] = "com.lge.test",
                        ["created"] = "20140509",
                        ["localizedAppNames"] = new JsonObject
                        {
                            [""] = "LG Remote App",
                            ["ko-KR"] = "리모컨 앱",
                            ["zxx-XX"] = "ЛГ Rэмotэ AПП",
                        },
                        ["localizedVendorNames"] = new JsonObject { [""] = "LG Electronics" },
                        ["permissions"] = Strings(SignedPermissions),
                        ["serial"] = "2f930e2d2cfe083771f68e4fe7bb07",
                        ["vendorId"] = "com.lge",
                    },
                };

            case LgManifestStyle.TestRemote:
                return new JsonObject
                {
                    ["appVersion"] = "1.0",
                    ["manifestVersion"] = 1,
                    ["permissions"] = Strings(TestRemotePermissions),
                    ["signatures"] = new JsonArray(new JsonObject { ["signature"] = TestRemoteSignature, ["signatureVersion"] = 1 }),
                    ["signed"] = new JsonObject
                    {
                        ["appId"] = "com.lge.test",
                        ["created"] = "20130630",
                        ["localizedAppNames"] = new JsonObject
                        {
                            [""] = "Test Remote App",
                            ["ko-KR"] = "Test 리모컨 앱",
                            ["zxx-XX"] = "ЛГ Test Rэмotэ AПП",
                        },
                        ["localizedVendorNames"] = new JsonObject { [""] = "LG Electronics" },
                        ["permissions"] = Strings(TestRemoteSignedPermissions),
                        ["serial"] = "3c6f8f1519ac979d1ce1064329e0f2e7",
                        ["vendorId"] = "com.lge",
                    },
                };

            case LgManifestStyle.Unsigned:
                return new JsonObject
                {
                    ["appVersion"] = "1.0",
                    ["manifestVersion"] = 1,
                    ["permissions"] = Strings(UnsignedPermissions),
                };

            default:
                return new JsonObject
                {
                    ["appVersion"] = "1.0",
                    ["manifestVersion"] = 1,
                    ["signed"] = new JsonObject
                    {
                        ["created"] = "20260829",
                        ["appId"] = "com.pgenerator.remote",
                        ["localizedAppNames"] = new JsonObject { [""] = "PGenerator" },
                        ["localizedVendorNames"] = new JsonObject { [""] = "PGenerator" },
                        ["permissions"] = Strings(SignedPermissions),
                        ["serial"] = "pgenerator-webos-remote",
                    },
                    ["permissions"] = Strings(FullPermissions.Concat(new[] { "READ_UPDATE_INFO" })),
                };
        }
    }

    /// <summary>
    /// Builds the registration message.
    /// </summary>
    /// <param name="clientKey">The stored pairing key, or null or empty for a first pairing.</param>
    /// <param name="pairingType">How the TV should ask for approval.</param>
    /// <param name="forcePairing">Ask the TV to pair again even when the key is known.</param>
    /// <param name="style">The identity to present.</param>
    public static JsonObject RegisterMessage(string? clientKey, LgPairingType pairingType, bool forcePairing, LgManifestStyle style) => new()
    {
        ["type"] = "register",
        ["id"] = RegisterMessageId,
        ["payload"] = new JsonObject
        {
            ["client-key"] = clientKey ?? string.Empty,
            ["forcePairing"] = forcePairing,
            ["manifest"] = Build(style),
            ["pairingType"] = PairingTypeName(pairingType),
        },
    };

    /// <summary>The wire name of a pairing type: "PROMPT", "PIN", "COMBINED" or "LGSWITCH-PIN".</summary>
    public static string PairingTypeName(LgPairingType pairingType) => pairingType switch
    {
        LgPairingType.Pin => "PIN",
        LgPairingType.Combined => "COMBINED",
        LgPairingType.LgSwitchPin => "LGSWITCH-PIN",
        _ => "PROMPT",
    };

    /// <summary>Parses a wire name of a pairing type. Unknown names give the fallback.</summary>
    public static LgPairingType ParsePairingType(string? name, LgPairingType fallback = LgPairingType.Prompt) => (name ?? string.Empty).ToUpperInvariant() switch
    {
        "PROMPT" => LgPairingType.Prompt,
        "PIN" => LgPairingType.Pin,
        "COMBINED" => LgPairingType.Combined,
        "LGSWITCH-PIN" => LgPairingType.LgSwitchPin,
        _ => fallback,
    };

    /// <summary>
    /// True when the hello payload says the TV can pair with a PIN. A prompt
    /// pairing on such a TV produces a key with basic permissions only.
    /// </summary>
    public static bool HelloSupportsPin(JsonObject? helloInfo)
    {
        if (helloInfo?["pairingTypes"] is not JsonArray types)
        {
            return false;
        }

        foreach (var type in types)
        {
            var name = LgJson.Text(type).ToUpperInvariant();
            if (name is "PIN" or "COMBINED" or "LGSWITCH-PIN")
            {
                return true;
            }
        }

        return false;
    }

    private static JsonArray Strings(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }

    [GeneratedRegex(@"^(\d+)")]
    private static partial Regex LeadingNumberRegex();
}
