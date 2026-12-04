using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Pairing;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg.Tests;

public class GoldenTests
{
    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Pack(ushort[] values) => LgCalibrationData.UInt16(values).Bytes;

    private static void AssertJson(JsonNode? expected, JsonNode? actual, string what)
        => Assert.True(LgJson.ContentEquals(expected, actual), $"{what}: first difference at {FirstDifference(expected, actual, "$")}");

    private static string FirstDifference(JsonNode? expected, JsonNode? actual, string path)
    {
        if (expected is JsonObject eo && actual is JsonObject ao)
        {
            foreach (var key in eo.Select(p => p.Key).Union(ao.Select(p => p.Key)).Order(StringComparer.Ordinal))
            {
                if (!eo.ContainsKey(key) || !ao.ContainsKey(key))
                {
                    return $"{path}.{key} (present only in {(eo.ContainsKey(key) ? "expected" : "actual")})";
                }

                if (!LgJson.ContentEquals(eo[key], ao[key]))
                {
                    return FirstDifference(eo[key], ao[key], path + "." + key);
                }
            }
        }

        if (expected is JsonArray ea && actual is JsonArray aa && ea.Count == aa.Count)
        {
            for (var i = 0; i < ea.Count; i++)
            {
                if (!LgJson.ContentEquals(ea[i], aa[i]))
                {
                    return FirstDifference(ea[i], aa[i], $"{path}[{i}]");
                }
            }
        }

        return $"{path}: expected {Short(expected)}, actual {Short(actual)}";
    }

    private static string Short(JsonNode? node)
    {
        var text = node?.ToJsonString() ?? "null";
        return text.Length > 300 ? text[..300] + "..." : text;
    }

    [Theory]
    [InlineData("legacy_signed", LgManifestStyle.LegacySigned)]
    [InlineData("test_remote", LgManifestStyle.TestRemote)]
    [InlineData("unsigned", LgManifestStyle.Unsigned)]
    [InlineData("generic", LgManifestStyle.Generic)]
    public void Manifest_matches_reference(string name, LgManifestStyle style)
    {
        AssertJson(Golden.Object("manifests")[name], LgRegistrationManifest.Build(style), name);
        Assert.Equal(style, LgRegistrationManifest.ParseStyleName(name));
    }

    [Fact]
    public void Manifest_style_is_chosen_from_hello_release()
    {
        foreach (var row in Golden.Array("manifest_style_from_hello"))
        {
            var expected = (string)row!["style"]! == "test_remote" ? LgManifestStyle.TestRemote : LgManifestStyle.LegacySigned;
            Assert.Equal(expected, LgRegistrationManifest.StyleFromHello(new JsonObject { ["deviceOSReleaseVersion"] = (string)row["release"]! }));
        }
    }

    [Fact]
    public void Register_message_matches_reference()
    {
        foreach (var row in Golden.Array("register"))
        {
            var args = (JsonArray)row!["args"]!;
            var message = LgRegistrationManifest.RegisterMessage(
                (string)args[0]!,
                LgRegistrationManifest.ParsePairingType((string)args[1]!),
                Golden.Truthy(args[2]),
                LgRegistrationManifest.ParseStyleName((string)args[3]!));
            AssertJson(row["message"], message, args.ToJsonString());
        }
    }

    [Fact]
    public void Hello_message_has_the_expected_shape()
    {
        var hello = LgRegistrationManifest.HelloMessage();
        Assert.Equal("hello", (string)hello["type"]!);
        Assert.Equal("hello", (string)hello["id"]!);
        Assert.IsType<JsonObject>(hello["payload"]);
    }

    [Fact]
    public void Response_classification_matches_reference()
    {
        foreach (var row in Golden.Array("responses"))
        {
            var json = (string)row!["json"]!;
            var message = new LgMessage(LgJson.ParseObject(json)!);
            var failure = LgResponses.Failure(message);
            Assert.True(Golden.Truthy(row["failed"]) == failure.Failed, json);
            Assert.Equal((string?)row["message"] ?? string.Empty, failure.Message);
            var unacknowledged = LgResponses.FailureOrUnacknowledged(message);
            Assert.True(Golden.Truthy(row["unack_failed"]) == unacknowledged.Failed, json);
            Assert.Equal((string?)row["unack_message"] ?? string.Empty, unacknowledged.Message);
            Assert.True(Golden.Truthy(row["start_confirmed"]) == LgResponses.IsCalibrationStartConfirmed(message), json);
            Assert.True(Golden.Truthy(row["start_rejected"]) == LgResponses.IsCalibrationStartExplicitRejection(message), json);
            Assert.True(Golden.Truthy(row["permission_denial"]) == LgResponses.IsPermissionDenial(message), json);
            Assert.True(Golden.Truthy(row["driver_rejection"]) == LgResponses.IsExpectedDriverRejection(message, failure.Message), json);
            Assert.True(Golden.Truthy(row["unsupported_key"]) == LgResponses.IsUnsupportedKeyMessage(failure.Message), json);
        }
    }

    [Fact]
    public void Picture_mode_labels_map_to_settings_values_like_the_reference()
    {
        foreach (var identity in Golden.Identities)
        {
            var profile = LgCapabilityLibrary.Embedded.Resolve(Golden.Generation(identity));
            foreach (var (signalKey, table) in (JsonObject)identity["labels"]!)
            {
                var signal = signalKey == "_" ? string.Empty : signalKey;
                foreach (var (label, expected) in (JsonObject)table!)
                {
                    Assert.True((string?)expected == LgPictureModes.SettingsValue(label, signal, profile), $"{identity["name"]} signal '{signal}' label '{label}': expected '{expected}', got '{LgPictureModes.SettingsValue(label, signal, profile)}'");
                }
            }
        }
    }

    [Fact]
    public void Picture_modes_map_to_calibration_names_like_the_reference()
    {
        foreach (var identity in Golden.Identities)
        {
            var profile = LgCapabilityLibrary.Embedded.Resolve(Golden.Generation(identity));
            foreach (var (signalKey, table) in (JsonObject)identity["calmodes"]!)
            {
                var signal = signalKey == "_" ? string.Empty : signalKey;
                foreach (var (label, expected) in (JsonObject)table!)
                {
                    Assert.True((string?)expected == LgPictureModes.CalibrationMode(label, profile, signal), $"{identity["name"]} signal '{signal}' mode '{label}': expected '{expected}', got '{LgPictureModes.CalibrationMode(label, profile, signal)}'");
                }
            }
        }
    }

    [Fact]
    public void Picture_mode_helpers_match_reference()
    {
        foreach (var row in Golden.Array("tokens_agree"))
        {
            Assert.True(Golden.Truthy(row!["agree"]) == LgPictureModes.TokensAgree((string)row["a"]!, (string)row["b"]!, (string)row["s"]!), row.ToJsonString());
        }

        foreach (var row in Golden.Array("signal_for"))
        {
            Assert.Equal((string)row!["signal"]!, LgPictureModes.SignalFor((string)row["name"]!));
        }

        foreach (var row in Golden.Array("wire_pic_mode"))
        {
            Assert.Equal((string)row!["wire"]!, LgPictureModes.WirePictureMode((string)row["mode"]!));
        }

        foreach (var row in Golden.Array("ddc_token"))
        {
            Assert.Equal((string)row!["token"]!, LgManifestMemo.Token((string)row["value"]!));
        }
    }

    [Fact]
    public void Settings_payload_candidates_match_reference()
    {
        foreach (var row in Golden.Array("readback_payloads"))
        {
            var args = (JsonArray)row!["args"]!;
            var payloads = LgTvClient.ReadbackPayloads(["contrast", "brightness"], (string)args[0]!, (string)args[1]!, (string)args[2]!);
            AssertJson(row["payloads"], new JsonArray(payloads.Select(p => (JsonNode?)p).ToArray()), args.ToJsonString());
        }

        foreach (var row in Golden.Array("apply_payloads"))
        {
            var args = (JsonArray)row!["args"]!;
            var candidates = LgTvClient.ApplyPayloads(new JsonObject { ["contrast"] = 85 }, (string)args[0]!, (string)args[1]!, (string)args[2]!);
            var actual = new JsonArray(candidates.Select(c => (JsonNode?)new JsonObject { ["path"] = c.Path, ["luna"] = c.ViaBridge ? 1 : 0, ["payload"] = c.Payload }).ToArray());
            AssertJson(row["payloads"], actual, args.ToJsonString());
        }
    }

    [Fact]
    public void Bridge_alert_matches_reference()
    {
        var luna = Golden.Array("luna");
        AssertJson(luna[0]!["payload"], LgSession.BuildLunaAlert("com.webos.service.oledepl/setTemporalPeakLuminanceControl", new JsonObject { ["enable"] = false }), "luna alert");
        Assert.Equal((string)luna[1]!["payload"]!["alertId"]!, LgSession.CloseAlertId("com.webos.service.apiadapter.pub-1234-5"));
        Assert.Equal("plain-id", LgSession.CloseAlertId("plain-id"));

        var palm = Golden.Array("luna_palm");
        AssertJson(palm[0]!["payload"], LgSession.BuildLunaAlert("com.webos.settingsservice/setSystemSettings", new JsonObject { ["category"] = "picture", ["settings"] = new JsonObject { ["pictureMode"] = "expert1" } }, "palm"), "palm alert");
    }

    [Fact]
    public void Calibration_payloads_match_reference_bytes()
    {
        var dpg = Enumerable.Range(0, 3072).Select(i => (double)((i * 37 + 11) % 32768)).ToArray();
        var zero = LgCalibrationData.UInt16([0.0]);
        var cases = new (string Name, JsonObject Payload)[]
        {
            ("cal_start_plain", LgCalibrationPayloads.Write("CAL_START", null, 1, "dolby_hdr_cinema_dark")),
            ("cal_start_no_mode", LgCalibrationPayloads.Write("CAL_START", null, 1, "")),
            ("cal_start_hdr", LgCalibrationPayloads.Write("CAL_START", LgCalibrationData.HdrSessionBlock(), 1, "hdr_cinema")),
            ("cal_start_sdr", LgCalibrationPayloads.Write("CAL_START", LgCalibrationData.ZeroSessionBlock(), 1, "expert1")),
            ("degamma_off", LgCalibrationPayloads.Write("1D_2_2_EN", zero, 1, "cinema")),
            ("regamma_off", LgCalibrationPayloads.Write("1D_0_45_EN", zero, 1, "cinema")),
            ("ui_backlight", LgCalibrationPayloads.Write("BACKLIGHT_UI_DATA", LgCalibrationData.UInt16([80.0]), 1, "cinema")),
            ("dpg", LgCalibrationPayloads.Write("1D_DPG_DATA", LgCalibrationData.UInt16(dpg), 1, "hdr_filmMaker")),
            ("dpg_unity", LgCalibrationPayloads.Write("1D_DPG_DATA", LgCalibrationData.UInt16(LgLuts.Unity1d()), 1, "cinema")),
            ("bt2020_matrix", LgCalibrationPayloads.Write("BT2020_3BY3_GAMUT_DATA", LgCalibrationData.IdentityMatrix(), 1, "hdr_cinema")),
            ("bt709_matrix_opt0", LgCalibrationPayloads.Write("BT709_3BY3_GAMUT_DATA", LgCalibrationData.IdentityMatrix(), 0, "cinema")),
            ("float_values", LgCalibrationPayloads.Write("BT709_3BY3_GAMUT_DATA", LgCalibrationData.Float([0.0044, -0.0453, 1.0410, 0.1, 1.0 / 3, 1.5, -2, 100000.25, 1e-10]), 1, "cinema")),
            ("tonemap", LgCalibrationPayloads.Write("1D_TONEMAP_PARAM", LgCalibrationData.UInt16(LgCalibrationSession.ToneMapParameters(725)), 1, "")),
            ("uint16_edge_array", LgCalibrationPayloads.Write("1D_2_2_EN", LgCalibrationData.UInt16([-1, 65541, 1.9, 4095, 65535, 0]), 1, "cinema")),
            ("uint16_edge_typed", LgCalibrationPayloads.Write("1D_2_2_EN", LgCalibrationData.UInt16([-1, 65541, 1.9, 4095, 65535, 0, -1.9]), 1, "cinema")),
            ("typed_data_opt", LgCalibrationPayloads.Write("X", LgCalibrationData.UInt16([1.0, 2.0], dataOpt: 3), 1, "cinema")),
            ("dolby_cfg", LgCalibrationPayloads.Write("DOLBY_CFG_DATA", LgCalibrationData.Text((string)Golden.Object("dv")["descriptor"]!), null, "dolby_hdr_cinema_dark")),
        };
        foreach (var (name, payload) in cases)
        {
            AssertJson(Golden.Calibration(name), payload, name);
        }
    }

    [Theory]
    [InlineData("lut3d_unity_33", "BT2020_3D_LUT_DATA", 33, "hdr_cinema")]
    [InlineData("lut3d_unity_17", "BT709_3D_LUT_DATA", 17, "cinema")]
    public void Lut3d_payload_matches_reference_digest(string name, string command, int size, string mode)
    {
        var expected = Golden.Calibration(name);
        var payload = LgCalibrationPayloads.Write(command, LgCalibrationData.UInt16(LgLuts.Unity3d(size)), 1, mode);
        var data = (string)payload["data"]!;
        Assert.Equal((int)expected["data_length"]!, data.Length);
        Assert.Equal((string)expected["data_sha256"]!, Sha256(Encoding.ASCII.GetBytes(data)));
        foreach (var key in new[] { "command", "dataCount", "dataOpt", "dataType", "picMode", "profileNo", "programID" })
        {
            AssertJson(expected[key], payload[key], name + "." + key);
        }
    }

    [Fact]
    public void Unity_luts_match_reference()
    {
        var unity = Golden.Object("unity");
        Assert.Equal((string)unity["lut1d_sha256"]!, Sha256(Pack(LgLuts.Unity1d())));
        Assert.Equal((string)unity["lut3d_33_sha256"]!, Sha256(Pack(LgLuts.Unity3d(33))));
        Assert.Equal((string)unity["lut3d_17_sha256"]!, Sha256(Pack(LgLuts.Unity3d(17))));
        Assert.Equal(((JsonArray)unity["lut3d_17_head"]!).Select(n => (ushort)(int)n!).ToArray(), LgLuts.Unity3d(17).Take(60).ToArray());
    }

    [Theory]
    [InlineData("dv")]
    [InlineData("dv2")]
    public void Dolby_vision_descriptor_matches_reference(string name)
    {
        var golden = Golden.Object(name);
        var m = (JsonObject)golden["measurements"]!;
        var measurements = new LgDolbyVisionMeasurements
        {
            WhiteLuminance = (double)m["white_luminance"]!,
            BlackLuminance = (double)m["black_luminance"]!,
            RedX = (double)m["red_x"]!,
            RedY = (double)m["red_y"]!,
            GreenX = (double)m["green_x"]!,
            GreenY = (double)m["green_y"]!,
            BlueX = (double)m["blue_x"]!,
            BlueY = (double)m["blue_y"]!,
            ModelInfo = (string)m["model_info"]!,
        };
        Assert.Equal((string)golden["descriptor"]!, LgDolbyVisionConfig.Descriptor(measurements));
        if (golden["matrix"] is JsonArray rows)
        {
            var matrix = LgDolbyVisionConfig.LmsToRgbMatrix(measurements.RedX, measurements.RedY, measurements.GreenX, measurements.GreenY, measurements.BlueX, measurements.BlueY, 0.3127, 0.3290);
            for (var r = 0; r < 3; r++)
            {
                for (var c = 0; c < 3; c++)
                {
                    Assert.Equal((double)rows[r]![c]!, matrix[r, c], 12);
                }
            }
        }
    }

    [Fact]
    public void Generation_is_classified_like_the_reference()
    {
        foreach (var identity in Golden.Identities)
        {
            var name = (string)identity["name"]!;
            var expected = (JsonObject)identity["generation"]!;
            var g = Golden.Generation(identity);
            Assert.Equal((string)expected["model_name"]!, g.ModelName);
            Assert.Equal((string)expected["platform_model"]!, g.PlatformModel);
            Assert.Equal((string)expected["product_name"]!, g.ProductName);
            Assert.Equal((string)expected["software_version"]!, g.SoftwareVersion);
            Assert.Equal((string)expected["device_uuid"]!, g.DeviceUuid);
            Assert.Equal((string)expected["device_id"]!, g.DeviceId);
            Assert.Equal(LgJson.Text(expected["webos_release"]), g.WebOsRelease);
            Assert.Equal(LgJson.Int(expected["platform_year"]), g.PlatformYear);
            Assert.Equal((string)expected["series"]!, g.Series);
            Assert.Equal(LgJson.Int(expected["webos_major"]), g.WebOsMajor);
            Assert.True(Golden.Truthy(expected["ddc_only_white_balance"]) == g.DdcOnlyWhiteBalance, name);
            Assert.True(Golden.Truthy(expected["picture_mode_read_forbidden"]) == g.PictureModeReadForbidden, name);
            Assert.Equal((string)expected["generation_id"]!, g.GenerationId);
            Assert.Equal((string)expected["classification_source"]!, g.ClassificationSource);
            Assert.True(Golden.Truthy(identity["is_webos26"]) == g.IsWebOs26, name);
            Assert.True(Golden.Truthy(identity["legacy_dv"]) == LgPictureModes.LegacyDolbyVisionRouteRequired(g, "dolbyHdrCinema", "dv"), name);
        }
    }

    [Fact]
    public void Capabilities_resolve_like_the_reference()
    {
        var library = LgCapabilityLibrary.Embedded;
        Assert.True(library.IsValid, string.Join("; ", library.Errors));
        foreach (var identity in Golden.Identities)
        {
            var name = (string)identity["name"]!;
            var g = Golden.Generation(identity);
            var profile = library.Resolve(g);
            var resolved = (JsonObject)identity["resolved"]!;
            Assert.Equal((string)resolved["capability_profile_id"]!, profile.ProfileId);
            Assert.Equal((string)resolved["match_status"]!, profile.MatchStatus);
            Assert.True(Golden.Truthy(resolved["platform_profile_applied"]) == profile.PlatformProfileApplied, name);
            Assert.True(Golden.Truthy(resolved["library_valid"]) == profile.LibraryValid, name);
            AssertJson(resolved["identity"], profile.Identity.ToJson(), name + " identity");
            Assert.Equal(((JsonArray)resolved["applied_profiles"]!).Select(n => (string)n!), profile.AppliedProfiles);
            Assert.Equal(((JsonArray)resolved["warnings"]!).Select(n => (string)n!), profile.Warnings);
            Assert.Equal(((JsonArray)resolved["available_recipes"]!).Select(n => (string)n!), profile.AvailableRecipes);
            var expectedData = (JsonObject)JsonNode.Parse(Golden.Read($"Fixtures/capabilities-{name}.json"))!;
            if (expectedData["operations"] is JsonObject { Count: 0 } && !profile.Data.ContainsKey("operations"))
            {
                // The recording tool created an empty "operations" object as a
                // side effect of looking one up; the database itself has none.
                expectedData.Remove("operations");
            }

            AssertJson(expectedData, profile.Data, name + " effective data");
            Assert.Equal((string)JsonNode.Parse(Golden.Read("Fixtures/capability-hashes.json"))![name]!, profile.ProfileHash);

            var expected = (JsonObject)identity["profile"]!;
            Assert.Equal((string)expected["reset_method"]!, profile.ResetMethod);
            Assert.Equal((string)expected["white_balance_channel"]!, profile.WhiteBalanceChannel);
            Assert.Equal((string)expected["dv_mode"]!, profile.DolbyVisionMode);
            Assert.True(Golden.Truthy(expected["hdr_tonemap"]) == profile.HdrToneMap, name);
            Assert.True(Golden.Truthy(expected["picturemode_readable"]) == profile.PictureModeReadable(g), name);
            Assert.True(Golden.Truthy(expected["readback_supported"]) == profile.ReadbackSupported(g), name);
            Assert.Equal(LgJson.Int(expected["lut_bit_depth"]), profile.LutBitDepth);
            Assert.Equal(expected["dv_config_generation"] is null ? null : LgJson.Int(expected["dv_config_generation"]), profile.DolbyVisionConfigGeneration);
            Assert.Equal(LgJson.Int(identity["lut_size"]), profile.LutGrid is 17 or 33 ? profile.LutGrid : 0);
            foreach (var (feature, allowed) in (JsonObject)identity["allows"]!)
            {
                Assert.True(Golden.Truthy(allowed) == profile.Allows(feature), $"{name} allows {feature}");
            }

            Assert.Equal((string)identity["policy"]!, profile.CalibrationPolicy(g));
            Assert.Equal(LgJson.Int(identity["apply_all"]), (int)profile.ApplyAllInputsSupport());
            Assert.Equal(LgJson.Int(identity["panel_protection"]), (int)profile.PanelProtectionSupport());

            foreach (var row in (JsonArray)identity["contracts"]!)
            {
                var contract = profile.CalibrationModeContract((string)row!["picture_mode"]!, (string)row["signal_mode"]!);
                var what = $"{name} {row["picture_mode"]}/{row["signal_mode"]}";
                Assert.True(Golden.Truthy(row["allowed"]) == contract.Allowed, what);
                Assert.Equal(LgJson.Text(row["alternatives"]), contract.Alternatives);
                Assert.Equal(LgJson.Text(row["signal"]), contract.SignalMode);
                Assert.Equal(((JsonArray)row["allowed_modes"]!).Select(n => (string)n!), contract.AllowedModes.Order(StringComparer.Ordinal));
            }
        }
    }

    [Fact]
    public void Capability_hash_is_stable_and_distinguishes_profiles()
    {
        var library = LgCapabilityLibrary.Embedded;
        var identities = Golden.Identities.ToArray();
        var c2 = library.Resolve(Golden.Generation(identities.Single(i => (string)i["name"]! == "c2")));
        var again = library.Resolve(Golden.Generation(identities.Single(i => (string)i["name"]! == "c2")));
        var g5 = library.Resolve(Golden.Generation(identities.Single(i => (string)i["name"]! == "g5")));
        Assert.Equal(c2.ProfileHash, again.ProfileHash);
        Assert.NotEqual(c2.ProfileHash, g5.ProfileHash);
    }

    [Theory]
    [InlineData(712.3456, "712.3456")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(1e-5, "1e-05")]
    [InlineData(123456789012345678.0, "1.23456789012346e+17")]
    [InlineData(0.1, "0.1")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(100.0, "100")]
    [InlineData(0.0, "0")]
    public void General_number_format_follows_fifteen_significant_digits(double value, string expected)
        => Assert.Equal(expected, StableJson.FormatGeneral15(value));

    [Fact]
    public void Stable_json_sorts_keys_and_is_compact()
        => Assert.Equal("{\"a\":[1,2.5,\"x\"],\"b\":{\"c\":null,\"d\":true}}", StableJson.Encode(JsonNode.Parse("{ \"b\": { \"d\": true, \"c\": null }, \"a\": [1, 2.5, \"x\"] }")));
}
