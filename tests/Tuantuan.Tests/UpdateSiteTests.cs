using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Tuantuan.UpdateSite;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隔离发布目录和真实 HTTP 服务验证更新站与客户端的下载契约。</summary>
public sealed class UpdateSiteTests
{
    #region 发布发现与下载

    /// <summary>版本按数值倒序排列，新安装包无需重启网站即可被发现。</summary>
    [Fact]
    public async Task ListReleases_NewVersionAppears_SortsNumericallyWithoutRestartAsync()
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync();
        await fixture.PublishAsync("1.0.9");
        await fixture.PublishAsync("1.0.10");
        await fixture.PublishAsync("1.0.2");

        using HttpResponseMessage response = await fixture.Client.GetAsync("api/releases");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using JsonDocument catalog = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "1.0.10", "1.0.9", "1.0.2" }, ReadVersions(catalog));
        Assert.Equal("1.0.10", catalog.RootElement.GetProperty("latestVersion").GetString());
        Assert.Equal("/latest.json", catalog.RootElement.GetProperty("manifestPath").GetString());

        await fixture.PublishAsync("2.0.0");
        using JsonDocument updated = await fixture.ReadJsonAsync("api/releases");
        using JsonDocument manifest = await fixture.ReadJsonAsync("latest.json");
        Assert.Equal("2.0.0", updated.RootElement.GetProperty("latestVersion").GetString());
        Assert.Equal("2.0.0", manifest.RootElement.GetProperty("version").GetString());
    }

    /// <summary>清单提供完整安装包地址、散列和大小，HEAD 与 GET 保持相同长度。</summary>
    [Fact]
    public async Task DownloadInstaller_ValidRelease_MatchesManifestAndSupportsHeadAsync()
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync();
        ReleaseSample release = await fixture.PublishAsync("1.2.3");

        using HttpResponseMessage latest = await fixture.Client.GetAsync("latest.json");
        Assert.Equal(HttpStatusCode.OK, latest.StatusCode);
        Assert.True(latest.Headers.CacheControl?.NoStore);
        using JsonDocument manifest = JsonDocument.Parse(await latest.Content.ReadAsStringAsync());
        string? downloadPath = manifest.RootElement.GetProperty("url").GetString();
        Assert.Equal("/releases/1.2.3/Tuantuan-1.2.3-Setup.exe", downloadPath);
        Assert.Equal(release.Installer.Length, manifest.RootElement.GetProperty("size").GetInt64());
        Assert.Equal(release.Sha256, manifest.RootElement.GetProperty("sha256").GetString());

        using HttpResponseMessage download = await fixture.Client.GetAsync(downloadPath);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(release.Installer, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal(release.Installer.Length, download.Content.Headers.ContentLength);
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("Tuantuan-1.2.3-Setup.exe", download.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, downloadPath);
        using HttpResponseMessage head = await fixture.Client.SendAsync(headRequest);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal(download.Content.Headers.ContentLength, head.Content.Headers.ContentLength);

        using HttpResponseMessage checksum = await fixture.Client.GetAsync("releases/1.2.3/SHA256SUMS.txt");
        Assert.Equal(HttpStatusCode.OK, checksum.StatusCode);
        Assert.Contains(release.Sha256, await checksum.Content.ReadAsStringAsync());
    }

    /// <summary>无正式版本时清单返回 404，目录接口仍提供明确的空集合。</summary>
    [Fact]
    public async Task GetLatestManifest_EmptyReleaseDirectory_ReturnsNotFoundAsync()
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync();
        using JsonDocument catalog = await fixture.ReadJsonAsync("api/releases");
        Assert.Empty(ReadVersions(catalog));
        Assert.Equal(JsonValueKind.Null, catalog.RootElement.GetProperty("latestVersion").ValueKind);
        Assert.Equal("/latest.json", catalog.RootElement.GetProperty("manifestPath").GetString());

        using HttpResponseMessage missing = await fixture.Client.GetAsync("latest.json");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
        Assert.Contains("尚无", error.RootElement.GetProperty("error").GetString());

        using var headRequest = new HttpRequestMessage(HttpMethod.Head, "latest.json");
        using HttpResponseMessage head = await fixture.Client.SendAsync(headRequest);
        Assert.Equal(HttpStatusCode.NotFound, head.StatusCode);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        Assert.Equal(missing.Content.Headers.ContentLength, head.Content.Headers.ContentLength);
    }

    /// <summary>发布目录既支持相对于内容根目录的配置，也支持外部绝对路径配置。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfigureReleasesPath_RelativeOrAbsolute_UsesConfiguredDirectoryAsync(bool useAbsolutePath)
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync(useAbsolutePath);
        await fixture.PublishAsync("4.5.6");
        using JsonDocument manifest = await fixture.ReadJsonAsync("latest.json");
        Assert.Equal("4.5.6", manifest.RootElement.GetProperty("version").GetString());
    }

    #endregion

    #region 发布资源边界

    /// <summary>未完成、无效和临时版本均不会进入目录或成为可下载资源。</summary>
    [Fact]
    public async Task ListReleases_InvalidOrIncompleteManifest_OmitsReleaseAndDownloadAsync()
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync();
        await fixture.PublishAsync("1.0.1");
        await fixture.PublishAsync("1.0.2", manifest => manifest["size"] = 9999);
        await fixture.PublishAsync("1.0.3", manifest => manifest["version"] = "1.0.4");
        await fixture.PublishAsync("1.0.4", manifest => manifest["url"] = "../private.exe");
        await fixture.PublishAsync("1.0.5", manifest => manifest["sha256"] = "invalid");
        await fixture.PublishAsync("1.0.6", manifest => manifest["releaseDate"] = "2026-02-31");
        ReleaseSample missing = await fixture.PublishAsync("1.0.7");
        File.Delete(Path.Combine(missing.DirectoryPath, "Tuantuan-1.0.7-Setup.exe"));
        await fixture.PublishAsync("1.0.8-preview");
        await fixture.PublishAsync("01.0.9");
        await fixture.PublishAsync("65536.0.0");
        await fixture.PublishAsync("1.0.10", manifest => manifest.Remove("notes"));
        ReleaseSample malformed = await fixture.PublishAsync("1.0.11");
        await File.WriteAllTextAsync(Path.Combine(malformed.DirectoryPath, "latest.json"), "{unfinished");
        await fixture.PublishAsync("9.0.0", releaseRoot: Path.Combine(fixture.ReleasesPath, "release-staging"));

        using JsonDocument catalog = await fixture.ReadJsonAsync("api/releases");
        Assert.Equal(new[] { "1.0.1" }, ReadVersions(catalog));
        foreach (string version in new[] { "1.0.2", "1.0.3", "1.0.4", "1.0.5", "1.0.6", "1.0.7", "1.0.10", "1.0.11" })
        {
            using HttpResponseMessage denied = await fixture.Client.GetAsync($"releases/{version}/Tuantuan-{version}-Setup.exe");
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        }
    }

    /// <summary>只公开指定网页素材、安装包与校验文件，不公开仓库文件和任意路径。</summary>
    [Fact]
    public async Task ServeFiles_UnlistedOrTraversalPath_RejectsWithoutExposingDataAsync()
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync();
        ReleaseSample release = await fixture.PublishAsync("1.0.1");
        await File.WriteAllTextAsync(Path.Combine(release.DirectoryPath, "release-manifest.json"), "private source paths");
        await File.WriteAllTextAsync(Path.Combine(fixture.DirectoryPath, "private.txt"), "private user data");
        string[] deniedPathArray =
        [
            "/server.mjs", "/appsettings.json", "/package.json", "/private.txt", "/private.png", "/.git/config",
            "/releases/1.0.1/release-manifest.json", "/releases/1.0.1/latest.json", "/releases/1.0.1/Other.exe",
            "/releases/../private.txt", "/releases/%2e%2e/private.txt", "/releases/1.0.1/%2e%2e%2fprivate.txt",
            "/releases/1.0.1/%2e%2e%5cprivate.txt", "/%2e%2e/index.html", "/%252e%252e/private.txt", "/%00", "/%zz"
        ];
        foreach (string path in deniedPathArray)
        {
            // 禁止 HttpClient 先规范化点路径，否则测试到的不是原始攻击请求。
            var requestUri = new Uri(fixture.Client.BaseAddress + path.TrimStart('/'),
                new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            using HttpResponseMessage denied = await fixture.Client.GetAsync(requestUri);
            Assert.True(denied.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, path);
            string body = await denied.Content.ReadAsStringAsync();
            Assert.DoesNotContain(fixture.DirectoryPath, body);
            Assert.DoesNotContain("private user data", body);
        }

        using HttpResponseMessage home = await fixture.Client.GetAsync("");
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Equal("nosniff", Assert.Single(home.Headers.GetValues("X-Content-Type-Options")));
        string contentPolicy = Assert.Single(home.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", contentPolicy);
        Assert.Contains("style-src 'self'", contentPolicy);
        foreach (string path in new[] { "site.css", "site.js", "tuantuan.png", "tuantuan-note.png" })
        {
            using HttpResponseMessage asset = await fixture.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
            if (path.EndsWith(".png", StringComparison.Ordinal))
            {
                Assert.Equal("image/png", asset.Content.Headers.ContentType?.MediaType);
                Assert.Equal(Convert.FromHexString("89504e470d0a1a0a"), await asset.Content.ReadAsByteArrayAsync());
            }
        }

        using HttpResponseMessage post = await fixture.Client.PostAsync("api/releases", null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        Assert.Equal(new[] { "GET", "HEAD" }, post.Content.Headers.Allow);
    }

    /// <summary>拒绝发布目录中的链接，避免下载接口越过配置目录暴露其他文件。</summary>
    [Fact]
    public async Task ListReleases_LinkedVersionDirectory_DoesNotExposeExternalReleaseAsync()
    {
        await using SiteFixture fixture = await SiteFixture.StartAsync();
        ReleaseSample release = await fixture.PublishAsync("9.0.0", releaseRoot: Path.Combine(fixture.DirectoryPath, "outside"));
        string linkPath = Path.Combine(fixture.ReleasesPath, "9.0.0");
        await CreateDirectoryLinkAsync(linkPath, release.DirectoryPath);
        try
        {
            using JsonDocument catalog = await fixture.ReadJsonAsync("api/releases");
            Assert.Empty(ReadVersions(catalog));
            using HttpResponseMessage download = await fixture.Client.GetAsync("releases/9.0.0/Tuantuan-9.0.0-Setup.exe");
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
        }
        finally
        {
            fixture.VerifyOwnedPath(linkPath);
            Directory.Delete(linkPath);
        }
    }

    #endregion

    #region 隔离测试资源

    private static string?[] ReadVersions(JsonDocument catalog) => catalog.RootElement.GetProperty("releases")
        .EnumerateArray()
        .Select(release => release.GetProperty("version").GetString())
        .ToArray();

    private static async Task CreateDirectoryLinkAsync(string linkPath, string targetPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }

        // Windows 目录联接无需管理员权限；所有路径均来自此用例的临时目录。
        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[] { "/c", "mklink", "/J", linkPath, targetPath })
        {
            startInfo.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法创建测试目录联接。");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
        Assert.True(process.ExitCode == 0, await output + await error);
    }

    private sealed record ReleaseSample(string DirectoryPath, byte[] Installer, string Sha256);

    private sealed class SiteFixture : IAsyncDisposable
    {
        private const string TemporaryPrefix = "Tuantuan-update-site-test-";
        private readonly WebApplication _application;

        private SiteFixture(string directoryPath, WebApplication application, HttpClient client)
        {
            DirectoryPath = directoryPath;
            _application = application;
            Client = client;
        }

        public string DirectoryPath { get; }
        public string ReleasesPath => Path.Combine(DirectoryPath, "packages");
        public HttpClient Client { get; }

        public static async Task<SiteFixture> StartAsync(bool useAbsolutePath = false)
        {
            string directoryPath = Directory.CreateTempSubdirectory(TemporaryPrefix).FullName;
            string webRoot = Path.Combine(directoryPath, "wwwroot");
            Directory.CreateDirectory(webRoot);
            Directory.CreateDirectory(Path.Combine(directoryPath, "packages"));
            await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><title>团团更新</title>");
            await File.WriteAllTextAsync(Path.Combine(webRoot, "site.js"), "console.log('ready');");
            await File.WriteAllTextAsync(Path.Combine(webRoot, "site.css"), "body { color: black; }");
            await File.WriteAllTextAsync(Path.Combine(webRoot, "private.png"), "not a public asset");
            foreach (string name in new[] { "tuantuan.png", "tuantuan-note.png" })
            {
                await File.WriteAllBytesAsync(Path.Combine(webRoot, name), Convert.FromHexString("89504e470d0a1a0a"));
            }

            WebApplication application = UpdateSiteHost.BuildApp(
            [
                "--contentRoot", directoryPath,
                "--UpdateSite:ReleasesPath", useAbsolutePath ? Path.Combine(directoryPath, "packages") : "packages",
                "--urls", "http://127.0.0.1:0",
                "--Logging:LogLevel:Default", "None"
            ]);
            try
            {
                await application.StartAsync();
                var client = new HttpClient { BaseAddress = new Uri(Assert.Single(application.Urls)), Timeout = TimeSpan.FromSeconds(10) };
                return new SiteFixture(directoryPath, application, client);
            }
            catch
            {
                await application.DisposeAsync();
                VerifyTemporaryRoot(directoryPath);
                Directory.Delete(directoryPath, true);
                throw;
            }
        }

        public async Task<ReleaseSample> PublishAsync(
            string version,
            Action<Dictionary<string, object>>? changeManifest = null,
            string? releaseRoot = null)
        {
            string directoryPath = Path.Combine(releaseRoot ?? ReleasesPath, version);
            VerifyOwnedPath(directoryPath);
            Directory.CreateDirectory(directoryPath);
            byte[] installer = Encoding.UTF8.GetBytes($"Complete Tuantuan installer {version}");
            string sha256 = Convert.ToHexStringLower(SHA256.HashData(installer));
            string installerName = $"Tuantuan-{version}-Setup.exe";
            var manifest = new Dictionary<string, object>
            {
                ["version"] = version,
                ["releaseDate"] = "2026-10-14",
                ["notes"] = "- 本次版本的更新说明。",
                ["url"] = installerName,
                ["sha256"] = sha256,
                ["size"] = installer.Length
            };
            changeManifest?.Invoke(manifest);
            await File.WriteAllBytesAsync(Path.Combine(directoryPath, installerName), installer);
            await File.WriteAllTextAsync(Path.Combine(directoryPath, "latest.json"), JsonSerializer.Serialize(manifest));
            await File.WriteAllTextAsync(Path.Combine(directoryPath, "SHA256SUMS.txt"), $"{sha256}  {installerName}\n");
            return new ReleaseSample(directoryPath, installer, sha256);
        }

        public async Task<JsonDocument> ReadJsonAsync(string path)
        {
            using HttpResponseMessage response = await Client.GetAsync(path);
            response.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        }

        public void VerifyOwnedPath(string path)
        {
            string expectedPrefix = Path.GetFullPath(DirectoryPath) + Path.DirectorySeparatorChar;
            Assert.StartsWith(expectedPrefix, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            try
            {
                await _application.StopAsync();
            }
            finally
            {
                await _application.DisposeAsync();
                VerifyTemporaryRoot(DirectoryPath);
                Directory.Delete(DirectoryPath, true);
            }
        }

        private static void VerifyTemporaryRoot(string directoryPath)
        {
            string resolvedPath = Path.GetFullPath(directoryPath);
            string temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            Assert.Equal(temporaryRoot, Path.GetDirectoryName(resolvedPath), StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith(TemporaryPrefix, Path.GetFileName(resolvedPath), StringComparison.Ordinal);
        }
    }

    #endregion
}
