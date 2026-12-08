using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tpgc.Core.Updates;

/// <summary>Something went wrong while checking for, downloading or verifying an update.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One file attached to a release.</summary>
public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

/// <summary>A published release of TPGC on GitHub.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Name, string Notes, string PageUrl, IReadOnlyList<ReleaseAsset> Assets);

/// <summary>The operating systems a release can carry an installer for.</summary>
public enum UpdatePlatform
{
    Windows,
    Linux,
    MacOS,
    Other,
}

/// <summary>What a check found: the newest release, whether it is newer, and the file to install from.</summary>
public sealed record UpdateCheckResult(Version Current, ReleaseInfo Latest, bool IsNewer, ReleaseAsset? Package)
{
    /// <summary>A newer release exists and this computer can install it from TPGC.</summary>
    public bool CanInstall => IsNewer && Package is not null;
}

/// <summary>
/// Checks GitHub for the latest TPGC release, picks the installer for this computer, and
/// downloads it, refusing any file whose SHA-256 does not match the release's SHA256SUMS.
/// Nothing about the user or this computer is sent: only a generic User-Agent.
/// </summary>
public sealed class UpdateChecker
{
    public const string Repository = "BigShoots/TPGC";
    public const string ReleasesPage = "https://github.com/" + Repository + "/releases";
    public const string ChecksumsName = "SHA256SUMS";
    private const string LatestUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";

    private readonly HttpClient _http;

    public UpdateChecker(HttpClient http)
    {
        _http = http;
    }

    /// <summary>An HTTP client set up the way GitHub expects (a User-Agent is required).</summary>
    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TPGC-Updater", "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    }

    public static UpdatePlatform CurrentPlatform =>
        OperatingSystem.IsWindows() ? UpdatePlatform.Windows
        : OperatingSystem.IsLinux() ? UpdatePlatform.Linux
        : OperatingSystem.IsMacOS() ? UpdatePlatform.MacOS
        : UpdatePlatform.Other;

    /// <summary>Asks GitHub for the latest release and compares it with <paramref name="current"/>.</summary>
    public async Task<UpdateCheckResult> CheckAsync(Version current, UpdatePlatform platform, CancellationToken cancellationToken = default)
    {
        string json;
        try
        {
            using var response = await _http.GetAsync(LatestUrl, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                throw new UpdateException("No TPGC release has been published yet.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase} when asked for the latest release. Try again later.");
            json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            throw new UpdateException("Couldn't reach GitHub to check for updates. Check the internet connection.", error);
        }
        catch (TaskCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("GitHub did not answer in time. Try again later.", error);
        }
        ReleaseInfo? parsed;
        try
        {
            parsed = ParseRelease(json);
        }
        catch (JsonException error)
        {
            throw new UpdateException("GitHub's answer about the latest release could not be read.", error);
        }
        var latest = parsed ?? throw new UpdateException("The latest release on GitHub has no usable version number.");
        var newer = Normalize(latest.Version) > Normalize(current);
        return new UpdateCheckResult(current, latest, newer, PickPackage(latest, platform));
    }

    /// <summary>The release in a GitHub "release" JSON object; null for drafts, prereleases or an unreadable tag.</summary>
    public static ReleaseInfo? ParseRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
        var tag = Text(root, "tag_name");
        if (TryParseVersion(tag) is not { } version) return null;
        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in list.EnumerateArray())
            {
                var name = Text(asset, "name");
                var url = Text(asset, "browser_download_url");
                if (name.Length == 0 || url.Length == 0) continue;
                var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                assets.Add(new ReleaseAsset(name, url, size));
            }
        }
        var page = Text(root, "html_url");
        return new ReleaseInfo(version, tag, Text(root, "name") is { Length: > 0 } n ? n : tag, Text(root, "body"),
            page.Length > 0 ? page : ReleasesPage, assets);
    }

    /// <summary>"v1.2.3", "1.2", "1.2.3-beta" give 1.2.3, 1.2.0, 1.2.3; anything else null.</summary>
    public static Version? TryParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '.')) end++;
        text = text[..end].TrimEnd('.');
        if (!text.Contains('.')) text += ".0";
        return Version.TryParse(text, out var version) ? Normalize(version) : null;
    }

    /// <summary>Missing build and revision parts count as zero, so 1.2 equals 1.2.0.0.</summary>
    public static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    /// <summary>The installer for <paramref name="platform"/>: the Windows setup or the Linux archive. Null on macOS for now.</summary>
    public static ReleaseAsset? PickPackage(ReleaseInfo release, UpdatePlatform platform)
    {
        var architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        string[] names = platform switch
        {
            UpdatePlatform.Windows => [$"Setup-{architecture}.exe"],
            UpdatePlatform.Linux => [$"linux-{architecture}.tar.gz"],
            _ => [],
        };
        foreach (var suffix in names)
        {
            var match = release.Assets.FirstOrDefault(a =>
                a.Name.StartsWith("TPGC-", StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith("-" + suffix, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return null;
    }

    /// <summary>The file name to SHA-256 (lower-case hex) pairs of a SHA256SUMS file ("hash  name" or "hash *name").</summary>
    public static IReadOnlyDictionary<string, string> ParseChecksums(string text)
    {
        var sums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 66 || line.StartsWith('#')) continue;
            var hash = line[..64];
            if (!hash.All(Uri.IsHexDigit) || !char.IsWhiteSpace(line[64])) continue;
            var name = line[65..].Trim().TrimStart('*');
            if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            if (name.Length > 0) sums[name] = hash.ToLowerInvariant();
        }
        return sums;
    }

    /// <summary>The SHA-256 of a file as lower-case hex.</summary>
    public static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// Downloads <paramref name="package"/> into <paramref name="folder"/> and checks it against the
    /// release's SHA256SUMS. Returns the file's path; a file that fails the check is deleted.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseInfo release, ReleaseAsset package, string folder,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var sumsAsset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, ChecksumsName, StringComparison.OrdinalIgnoreCase))
            ?? throw new UpdateException($"Release {release.Tag} has no {ChecksumsName} file, so the download can't be checked. Nothing was installed.");
        string sumsText;
        try
        {
            sumsText = await _http.GetStringAsync(sumsAsset.DownloadUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            throw new UpdateException("Couldn't download the release's checksum file. Check the internet connection.", error);
        }
        if (!ParseChecksums(sumsText).TryGetValue(package.Name, out var expected))
            throw new UpdateException($"{ChecksumsName} has no entry for {package.Name}, so it can't be checked. Nothing was installed.");

        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Path.GetFileName(package.Name));
        try
        {
            using var response = await _http.GetAsync(package.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase} for {package.Name}.");
            var total = response.Content.Headers.ContentLength ?? (package.Size > 0 ? package.Size : (long?)null);
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var target = File.Create(path))
            {
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    done += read;
                    if (total is > 0) progress?.Report(Math.Min(1.0, done / (double)total.Value));
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            TryDelete(path);
            throw new UpdateException($"The download of {package.Name} failed: {error.Message}", error);
        }
        catch
        {
            TryDelete(path);
            throw;
        }

        var actual = await HashFileAsync(path, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(path);
            throw new UpdateException($"The downloaded {package.Name} does not match its published checksum, so it was deleted and nothing was installed.");
        }
        progress?.Report(1.0);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception) { }
    }

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>A version as people write it: 0.1.0.</summary>
    public static string Display(Version version) =>
        Normalize(version).Revision > 0 ? Normalize(version).ToString(4) : Normalize(version).ToString(3);
}
