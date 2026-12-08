using System.Net;
using System.Security.Cryptography;
using System.Text;
using Tpgc.Core.Updates;

namespace Tpgc.Tests.Updates;

/// <summary>The GitHub release check: versions, the installer for each system, and the checksum guard.</summary>
public class UpdateCheckerTests
{
    private const string Base = "https://github.com/BigShoots/TPGC/releases/download/v0.2.0/";

    /// <summary>Answers each URL from a table; anything else is 404. Records what was asked.</summary>
    private sealed class FakeHandler(Dictionary<string, (HttpStatusCode Status, byte[] Body)> answers) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = answers.TryGetValue(request.RequestUri!.ToString(), out var answer)
                ? new HttpResponseMessage(answer.Status) { Content = new ByteArrayContent(answer.Body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") };
            return Task.FromResult(response);
        }
    }

    private static string ReleaseJson(string tag, bool draft = false, bool prerelease = false, params string[] assets) =>
        $$"""
        {"tag_name":"{{tag}}","name":"TPGC {{tag}}","body":"Fixes.","html_url":"https://github.com/BigShoots/TPGC/releases/tag/{{tag}}",
         "draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},
         "assets":[{{string.Join(",", assets.Select(a => $"{{\"name\":\"{a}\",\"browser_download_url\":\"{Base}{a}\",\"size\":5}}"))}}]}
        """;

    private static (UpdateChecker Checker, FakeHandler Handler) NewChecker(Dictionary<string, (HttpStatusCode, byte[])> answers)
    {
        var handler = new FakeHandler(answers);
        var http = new HttpClient(handler);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TPGC-Updater/1");
        return (new UpdateChecker(http), handler);
    }

    private const string LatestUrl = "https://api.github.com/repos/BigShoots/TPGC/releases/latest";

    [Theory]
    [InlineData("v0.2.0", "0.2.0.0")]
    [InlineData("0.2", "0.2.0.0")]
    [InlineData("V1.10.3", "1.10.3.0")]
    [InlineData("v1.2.3-beta.1", "1.2.3.0")]
    public void Tags_parse_to_versions(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), UpdateChecker.TryParseVersion(tag));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v")]
    public void Tags_without_a_version_are_rejected(string tag) => Assert.Null(UpdateChecker.TryParseVersion(tag));

    [Fact]
    public void Versions_compare_numerically_and_missing_parts_are_zero()
    {
        Assert.True(UpdateChecker.Normalize(new Version(0, 10, 0)) > UpdateChecker.Normalize(new Version(0, 9, 9)));
        Assert.Equal(UpdateChecker.Normalize(new Version(1, 2)), UpdateChecker.Normalize(new Version(1, 2, 0, 0)));
        Assert.Equal("0.1.0", UpdateChecker.Display(new Version(0, 1, 0, 0)));
    }

    [Fact]
    public void Drafts_and_prereleases_are_ignored()
    {
        Assert.Null(UpdateChecker.ParseRelease(ReleaseJson("v0.3.0", draft: true)));
        Assert.Null(UpdateChecker.ParseRelease(ReleaseJson("v0.3.0", prerelease: true)));
        Assert.NotNull(UpdateChecker.ParseRelease(ReleaseJson("v0.3.0")));
    }

    [Fact]
    public void The_installer_for_each_system_is_picked()
    {
        var release = UpdateChecker.ParseRelease(ReleaseJson("v0.2.0", false, false,
            "TPGC-0.2.0-Setup-x64.exe", "TPGC-0.2.0-linux-x64.tar.gz", "SHA256SUMS"))!;
        if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        Assert.Equal("TPGC-0.2.0-Setup-x64.exe", UpdateChecker.PickPackage(release, UpdatePlatform.Windows)!.Name);
        Assert.Equal("TPGC-0.2.0-linux-x64.tar.gz", UpdateChecker.PickPackage(release, UpdatePlatform.Linux)!.Name);
        Assert.Null(UpdateChecker.PickPackage(release, UpdatePlatform.MacOS));
        var windowsOnly = UpdateChecker.ParseRelease(ReleaseJson("v0.2.0", false, false, "TPGC-0.2.0-Setup-x64.exe"))!;
        Assert.Null(UpdateChecker.PickPackage(windowsOnly, UpdatePlatform.Linux));
    }

    [Fact]
    public void Checksum_files_are_read_in_both_formats()
    {
        var a = new string('a', 64);
        var b = new string('B', 64);
        var sums = UpdateChecker.ParseChecksums($"{a}  TPGC-0.2.0-Setup-x64.exe\r\n{b} *./TPGC-0.2.0-linux-x64.tar.gz\n# comment\nnot a line\n");
        Assert.Equal(a, sums["TPGC-0.2.0-Setup-x64.exe"]);
        Assert.Equal(new string('b', 64), sums["TPGC-0.2.0-linux-x64.tar.gz"]);
        Assert.Equal(2, sums.Count);
    }

    [Fact]
    public async Task A_newer_release_is_reported_with_its_installer_and_a_generic_user_agent()
    {
        var (checker, handler) = NewChecker(new()
        {
            [LatestUrl] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(ReleaseJson("v0.2.0", false, false, "TPGC-0.2.0-Setup-x64.exe", "SHA256SUMS"))),
        });
        var result = await checker.CheckAsync(new Version(0, 1, 0, 0), UpdatePlatform.Windows);
        Assert.True(result.IsNewer);
        Assert.Equal("Fixes.", result.Latest.Notes);
        Assert.Equal(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64, result.CanInstall);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("TPGC-Updater/1", request.Headers.UserAgent.ToString());

        var same = await checker.CheckAsync(new Version(0, 2, 0), UpdatePlatform.Windows);
        Assert.False(same.IsNewer);
        Assert.False(same.CanInstall);
    }

    [Fact]
    public async Task A_failed_check_says_so_in_plain_words()
    {
        var (checker, _) = NewChecker(new() { [LatestUrl] = (HttpStatusCode.InternalServerError, []) });
        var error = await Assert.ThrowsAsync<UpdateException>(() => checker.CheckAsync(new Version(0, 1, 0), UpdatePlatform.Windows));
        Assert.Contains("GitHub answered 500", error.Message);
        var (none, _) = NewChecker(new());
        Assert.Contains("No TPGC release", (await Assert.ThrowsAsync<UpdateException>(() => none.CheckAsync(new Version(0, 1, 0), UpdatePlatform.Windows))).Message);
        var (garbled, _) = NewChecker(new() { [LatestUrl] = (HttpStatusCode.OK, "{not json"u8.ToArray()) });
        await Assert.ThrowsAsync<UpdateException>(() => garbled.CheckAsync(new Version(0, 1, 0), UpdatePlatform.Windows));
    }

    private static async Task<(string Folder, Func<string, Task<string>> Download)> DownloadSetupAsync(byte[] package, string sums)
    {
        var name = "TPGC-0.2.0-Setup-x64.exe";
        var release = UpdateChecker.ParseRelease(ReleaseJson("v0.2.0", false, false, name, "SHA256SUMS"))!;
        var (checker, _) = NewChecker(new()
        {
            [Base + name] = (HttpStatusCode.OK, package),
            [Base + "SHA256SUMS"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(sums)),
        });
        var folder = Path.Combine(Path.GetTempPath(), "tpgc-update-test-" + Guid.NewGuid().ToString("N"));
        await Task.CompletedTask;
        return (folder, f => checker.DownloadAsync(release, release.Assets[0], f));
    }

    [Fact]
    public async Task A_download_that_matches_its_checksum_is_kept()
    {
        var package = Encoding.UTF8.GetBytes("installer bytes");
        var hash = Convert.ToHexStringLower(SHA256.HashData(package));
        var (folder, download) = await DownloadSetupAsync(package, $"{hash}  TPGC-0.2.0-Setup-x64.exe\n");
        try
        {
            var path = await download(folder);
            Assert.Equal(package, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task A_download_that_does_not_match_is_deleted_and_refused()
    {
        var (folder, download) = await DownloadSetupAsync("tampered"u8.ToArray(), $"{new string('0', 64)}  TPGC-0.2.0-Setup-x64.exe\n");
        try
        {
            var error = await Assert.ThrowsAsync<UpdateException>(() => download(folder));
            Assert.Contains("does not match", error.Message);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task A_package_missing_from_the_checksums_is_refused_before_downloading()
    {
        var (folder, download) = await DownloadSetupAsync("bytes"u8.ToArray(), $"{new string('1', 64)}  something-else.exe\n");
        var error = await Assert.ThrowsAsync<UpdateException>(() => download(folder));
        Assert.Contains("no entry", error.Message);
        Assert.False(Directory.Exists(folder));
    }
}
