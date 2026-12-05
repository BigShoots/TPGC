using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>
/// What a TV's own replies say about which generation it belongs to. It is
/// derived from three replies: the hello payload, the system information and
/// the software information.
/// </summary>
public sealed partial record LgGeneration
{
    /// <summary>The retail model name, for example "OLED65C2PUA", or an empty string.</summary>
    public string ModelName { get; init; } = string.Empty;

    /// <summary>The internal platform name, for example "HE_DTV_W22O_AFABATAA", or an empty string.</summary>
    public string PlatformModel { get; init; } = string.Empty;

    /// <summary>The product name, for example "webOSTV 7.0", or an empty string.</summary>
    public string ProductName { get; init; } = string.Empty;

    /// <summary>The firmware version, or an empty string.</summary>
    public string SoftwareVersion { get; init; } = string.Empty;

    /// <summary>The device's unique id from the hello payload, or an empty string.</summary>
    public string DeviceUuid { get; init; } = string.Empty;

    /// <summary>The device id from the software information (a network hardware address), or an empty string.</summary>
    public string DeviceId { get; init; } = string.Empty;

    /// <summary>The OS release reported in the hello payload, or an empty string.</summary>
    public string WebOsRelease { get; init; } = string.Empty;

    /// <summary>The model year read from the internal platform name, or zero when unknown.</summary>
    public int PlatformYear { get; init; }

    /// <summary>The retail series, for example "C2" or "GX", or an empty string.</summary>
    public string Series { get; init; } = string.Empty;

    /// <summary>The major webOS version, or zero when unknown.</summary>
    public int WebOsMajor { get; init; }

    /// <summary>
    /// True for generations where white balance can only be changed by
    /// uploading a 1D table in calibration mode (2021 and earlier, and any TV
    /// that cannot be classified).
    /// </summary>
    public bool DdcOnlyWhiteBalance { get; init; }

    /// <summary>True for generations that do not report their picture mode back on any route.</summary>
    public bool PictureModeReadForbidden { get; init; }

    /// <summary>
    /// Older sets (2021 and earlier, webOS 6 or older, the B1/C1/G1/Z1 series, or any TV that only
    /// takes white balance through a 1D upload) keep the 3D LUT nodes next to the grey axis at
    /// identity, so a 3D LUT AutoCal does not fight the greyscale curve there.
    /// </summary>
    public bool LegacyNeutralGuard =>
        DdcOnlyWhiteBalance
        || PictureModeReadForbidden
        || PlatformYear is > 0 and <= 2021
        || WebOsMajor is > 0 and <= 6
        || System.Text.RegularExpressions.Regex.IsMatch(Series.ToUpperInvariant(), "^[BCGZ]1$");

    /// <summary>A short bucket name such as "lg2022plus_oled", "lg2021_oled" or "lg_unknown".</summary>
    public string GenerationId { get; init; } = "lg_unknown";

    /// <summary>Which fact classified the TV: "platform_year", "series", "webos_major" or "fallback".</summary>
    public string ClassificationSource { get; init; } = "fallback";

    /// <summary>
    /// True for webOS 26 (2026 models): OS release 11 or later in the hello
    /// payload, a 2026 internal platform, or a matching product name.
    /// </summary>
    public bool IsWebOs26
    {
        get
        {
            if (PlatformYear >= 2026)
            {
                return true;
            }

            var release = LeadingNumberRegex().Match(WebOsRelease);
            if (release.Success && int.TryParse(release.Groups[1].Value, out var releaseMajor) && releaseMajor >= 11)
            {
                return true;
            }

            var product = WebOsTvRegex().Match(ProductName);
            if (product.Success && int.TryParse(product.Groups[1].Value, out var major))
            {
                return (major >= 11 && major < 20) || (major >= 26 && major < 100);
            }

            return false;
        }
    }

    /// <summary>
    /// Classifies a TV from its replies. Any of the three objects may be null
    /// or empty; a TV that reveals nothing is classified conservatively.
    /// </summary>
    public static LgGeneration FromInfo(JsonObject? systemInfo, JsonObject? softwareInfo, JsonObject? helloInfo)
    {
        var model = LgIdentity.ModelName(systemInfo, softwareInfo, helloInfo);
        var modelLower = model.ToLowerInvariant();
        var platform = LgJson.TextIfSet(softwareInfo, "model_name");
        var product = LgJson.TextIfSet(softwareInfo, "product_name");
        var release = LgJson.TextIfSet(helloInfo, "deviceOSReleaseVersion");

        var platformYear = 0;
        var platformMatch = PlatformYearRegex().Match(platform);
        if (platformMatch.Success)
        {
            platformYear = 2000 + int.Parse(platformMatch.Groups[1].Value);
        }

        var series = string.Empty;
        var seriesMatch = SeriesRegex().Match(modelLower);
        if (seriesMatch.Success)
        {
            var family = seriesMatch.Groups[1].Value;
            var token = seriesMatch.Groups[2].Value;

            // European names append a numeric region code to the generation
            // digit (G3 + 6LA, G5 + 4LW); keep only the generation digit there.
            if (TwoDigitsRegex().IsMatch(token) && EuropeanSuffixRegex().IsMatch(modelLower))
            {
                token = token[..1];
            }

            series = (family + token).ToUpperInvariant();
        }

        var webOsMajor = 0;
        var productMatch = WebOsTvRegex().Match(product);
        if (productMatch.Success)
        {
            _ = int.TryParse(productMatch.Groups[1].Value, out webOsMajor);
        }

        if (webOsMajor == 0)
        {
            var releaseMatch = LeadingNumberRegex().Match(release);
            if (releaseMatch.Success)
            {
                _ = int.TryParse(releaseMatch.Groups[1].Value, out webOsMajor);
            }
        }

        var seriesYear = 0;
        var seriesYearMatch = SeriesYearRegex().Match(series);
        if (seriesYearMatch.Success)
        {
            seriesYear = seriesYearMatch.Groups[1].Value switch
            {
                "6" => 2016,
                "7" => 2017,
                "8" => 2018,
                "9" => 2019,
                "X" => 2020,
                "1" => 2021,
                "2" => 2022,
                "3" => 2023,
                "4" => 2024,
                "5" => 2025,
                _ => 0,
            };
        }

        var ddcOnly = (platformYear != 0 && platformYear <= 2021)
            || (seriesYear != 0 && seriesYear <= 2021)
            || (webOsMajor != 0 && webOsMajor <= 6)
            || (platformYear == 0 && series.Length == 0 && webOsMajor == 0);

        var source = "fallback";
        if (platformYear != 0)
        {
            source = "platform_year";
        }
        else if (series.Length != 0)
        {
            source = "series";
        }
        else if (webOsMajor != 0)
        {
            source = "webos_major";
        }

        var generationId = "lg_unknown";
        if (platformYear >= 2022 || seriesYear >= 2022)
        {
            generationId = "lg2022plus_oled";
        }
        else if (platformYear == 2021 || seriesYear == 2021)
        {
            generationId = "lg2021_oled";
        }
        else if ((platformYear >= 2016 && platformYear <= 2020) || (seriesYear >= 2016 && seriesYear <= 2020))
        {
            generationId = "lg" + (platformYear != 0 ? platformYear : seriesYear) + "_oled";
        }
        else if (webOsMajor != 0 && webOsMajor <= 6)
        {
            generationId = "lg_pre2022_oled";
        }

        return new LgGeneration
        {
            ModelName = model,
            PlatformModel = platform,
            ProductName = product,
            SoftwareVersion = LgIdentity.SoftwareVersion(softwareInfo),
            DeviceUuid = LgJson.TextIfSet(helloInfo, "deviceUUID"),
            DeviceId = LgJson.TextIfSet(softwareInfo, "device_id"),
            WebOsRelease = release,
            PlatformYear = platformYear,
            Series = series,
            WebOsMajor = webOsMajor,
            DdcOnlyWhiteBalance = ddcOnly,
            PictureModeReadForbidden = ddcOnly,
            GenerationId = generationId,
            ClassificationSource = source,
        };
    }

    [GeneratedRegex(@"W(\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformYearRegex();

    [GeneratedRegex(@"oled\d*([a-z])(\d+|x)")]
    private static partial Regex SeriesRegex();

    [GeneratedRegex(@"^\d{2}$")]
    private static partial Regex TwoDigitsRegex();

    [GeneratedRegex(@"oled\d*[a-z]\d{2}[a-z]{2}(?:[._-]|$)")]
    private static partial Regex EuropeanSuffixRegex();

    [GeneratedRegex(@"webostv\s+(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex WebOsTvRegex();

    [GeneratedRegex(@"^(\d+)")]
    private static partial Regex LeadingNumberRegex();

    [GeneratedRegex(@"^[A-Z](6|7|8|9|X|1|2|3|4|5)$")]
    private static partial Regex SeriesYearRegex();
}

/// <summary>Reads a TV's name, model and firmware version out of its replies.</summary>
public static class LgIdentity
{
    /// <summary>The retail model name from the first reply that has one, or an empty string.</summary>
    public static string ModelName(JsonObject? systemInfo, JsonObject? softwareInfo, JsonObject? helloInfo)
    {
        var name = LgJson.TextIfSet(systemInfo, "modelName");
        if (name.Length != 0)
        {
            return name;
        }

        name = LgJson.TextIfSet(softwareInfo, "model_name");
        return name.Length != 0 ? name : LgJson.TextIfSet(helloInfo, "modelName");
    }

    /// <summary>The friendly device name, falling back to the model name.</summary>
    public static string Name(JsonObject? systemInfo, JsonObject? softwareInfo, JsonObject? helloInfo)
    {
        var name = LgJson.TextIfSet(systemInfo, "deviceName");
        if (name.Length != 0)
        {
            return name;
        }

        name = LgJson.TextIfSet(helloInfo, "deviceName");
        if (name.Length != 0)
        {
            return name;
        }

        name = LgJson.TextIfSet(softwareInfo, "device_name");
        return name.Length != 0 ? name : ModelName(systemInfo, softwareInfo, helloInfo);
    }

    /// <summary>The firmware version, assembled from major and minor parts when the TV reports them separately.</summary>
    public static string SoftwareVersion(JsonObject? softwareInfo)
    {
        var version = LgJson.TextIfSet(softwareInfo, "software_version");
        if (version.Length != 0)
        {
            return version;
        }

        version = LgJson.TextIfSet(softwareInfo, "version");
        if (version.Length != 0)
        {
            return version;
        }

        if (softwareInfo?["major_ver"] is not null && softwareInfo["minor_ver"] is not null)
        {
            return LgJson.Text(softwareInfo["major_ver"]) + "." + LgJson.Text(softwareInfo["minor_ver"]);
        }

        return string.Empty;
    }

    /// <summary>
    /// The pair of identifiers a stored pairing key is filed under: the
    /// device's unique id and its hardware address, both lower-cased.
    /// </summary>
    public static (string Uuid, string Mac) DeviceIdentity(JsonObject? helloInfo, JsonObject? softwareInfo)
        => (LgJson.TextIfSet(helloInfo, "deviceUUID").ToLowerInvariant(), LgJson.TextIfSet(softwareInfo, "device_id").ToLowerInvariant());
}
