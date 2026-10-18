using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AppUpdateServiceTests : IDisposable
{
    private static readonly byte[] InstallerBytes = Encoding.UTF8.GetBytes("isolated-test-installer-never-executed");
    private readonly string _cacheDirectory = Path.Combine(Path.GetTempPath(), "TuantuanUpdateTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("1.0.0", false)]
    [InlineData("0.0.0", false)]
    [InlineData("0.9.99", false)]
    [InlineData("1.0.1", true)]
    [InlineData("1.10.0", true)]
    [InlineData("65535.65535.65535", true)]
    public async Task CheckForUpdateAsync_ComparedVersions_OnlyOffersNewRelease(string version, bool hasUpdate)
    {
        using var client = CreateClient((_, _) => ManifestResponse(version));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        AppUpdateRelease? release = await service.CheckForUpdateAsync("https://updates.example.test/latest.json");

        Assert.Equal(hasUpdate, release is not null);
        if (release is not null)
        {
            Assert.Equal(version, release.Version);
            Assert.Equal("2026-10-14", release.ReleaseDate);
            Assert.Equal(InstallerBytes.Length, release.Size);
        }
        Assert.False(Directory.Exists(_cacheDirectory));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.0.0.1")]
    [InlineData("v1.0.1")]
    [InlineData("1.0.1-preview")]
    [InlineData("1.0.1+build")]
    [InlineData("1.-1.0")]
    [InlineData("1.+1.0")]
    [InlineData("1.0.2147483648")]
    [InlineData("65536.0.0")]
    [InlineData("1.65536.0")]
    [InlineData("1.0.65536")]
    [InlineData("01.0.1")]
    [InlineData("1.00.1")]
    [InlineData("1.0.01")]
    [InlineData("1.0.١")]
    [InlineData("../2.0.0")]
    public async Task CheckForUpdateAsync_InvalidReleaseVersion_RejectsManifest(string version)
    {
        using var client = CreateClient((_, _) => ManifestResponse(version));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json"));
    }

    [Fact]
    public async Task CheckForUpdateAsync_Utf8BomManifest_AcceptsPowerShellOutput()
    {
        using HttpResponseMessage manifest = ManifestResponse();
        byte[] manifestBytes = await manifest.Content.ReadAsByteArrayAsync();
        byte[] bomManifestBytes = [0xEF, 0xBB, 0xBF, .. manifestBytes];
        using var client = CreateClient((_, _) => InstallerResponse(bomManifestBytes));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        AppUpdateRelease? release = await service.CheckForUpdateAsync("https://updates.example.test/latest.json");

        Assert.NotNull(release);
        Assert.Equal("1.0.1", release.Version);
    }

    [Theory]
    [InlineData("http://localhost:8080/latest.json")]
    [InlineData("http://127.0.0.1/latest.json")]
    [InlineData("http://127.2.3.4/latest.json")]
    [InlineData("http://[::1]/latest.json")]
    [InlineData("http://10.0.0.2/latest.json")]
    [InlineData("http://172.16.0.1/latest.json")]
    [InlineData("http://172.31.255.254/latest.json")]
    [InlineData("http://192.168.1.20/latest.json")]
    [InlineData("https://updates.example.test/latest.json?channel=stable")]
    public void GetManifestUri_SecureOrExplicitPrivateHost_Accepts(string address)
    {
        Assert.True(AppUpdateService.GetManifestUri(address).IsAbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/latest.json")]
    [InlineData("ftp://updates.example.test/latest.json")]
    [InlineData("file:///C:/updates/latest.json")]
    [InlineData("https://user:secret@updates.example.test/latest.json")]
    [InlineData("https://updates.example.test/latest.json#secret")]
    [InlineData("https://updates.example.test/latest.json\n")]
    [InlineData(" https://updates.example.test/latest.json")]
    [InlineData("http://updates.example.test/latest.json")]
    [InlineData("http://my-local-server/latest.json")]
    [InlineData("http://localhost.evil.test/latest.json")]
    [InlineData("http://8.8.8.8/latest.json")]
    [InlineData("http://172.15.255.255/latest.json")]
    [InlineData("http://172.32.0.1/latest.json")]
    [InlineData("http://192.169.0.1/latest.json")]
    [InlineData("http://169.254.1.1/latest.json")]
    public void GetManifestUri_UnsafeAddress_RejectsWithoutExposingAddress(string address)
    {
        AppUpdateException exception = Assert.Throws<AppUpdateException>(() => AppUpdateService.GetManifestUri(address));
        Assert.DoesNotContain("secret", exception.Message);
    }

    [Fact]
    public async Task CheckForUpdateAsync_RedirectedManifest_ResolvesInstallerRelativeToFinalAddress()
    {
        var requestedUrls = new List<string>();
        using var client = CreateClient((request, _) =>
        {
            requestedUrls.Add(request.RequestUri!.AbsoluteUri);
            return requestedUrls.Count == 1
                ? RedirectResponse("https://cdn.example.test/releases/stable/latest.json")
                : ManifestResponse(downloadUrl: "../Tuantuan-1.0.1-Setup.exe");
        });
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        AppUpdateRelease? release = await service.CheckForUpdateAsync("https://updates.example.test/latest.json");

        Assert.NotNull(release);
        Assert.Equal("https://cdn.example.test/releases/Tuantuan-1.0.1-Setup.exe", release.DownloadUri.AbsoluteUri);
        Assert.Equal(2, requestedUrls.Count);
    }

    [Fact]
    public async Task CheckForUpdateAsync_PrivateHttpManifest_AcceptsRelativeInstaller()
    {
        using var client = CreateClient((_, _) => ManifestResponse(downloadUrl: "Tuantuan-1.0.1-Setup.exe"));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        AppUpdateRelease? release = await service.CheckForUpdateAsync("http://192.168.1.20:8080/tuantuan/latest.json");

        Assert.Equal("http://192.168.1.20:8080/tuantuan/Tuantuan-1.0.1-Setup.exe", release!.DownloadUri.AbsoluteUri);
    }

    [Theory]
    [InlineData("http://127.0.0.1/latest.json")]
    [InlineData("http://public.example.test/latest.json")]
    [InlineData("https://name:secret@cdn.example.test/latest.json")]
    public async Task CheckForUpdateAsync_UnsafeRedirect_RejectsBeforeFollowing(string redirectUrl)
    {
        int calls = 0;
        using var client = CreateClient((_, _) =>
        {
            calls++;
            return RedirectResponse(redirectUrl);
        });
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json"));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CheckForUpdateAsync_RedirectLoop_StopsAfterFiveRedirects()
    {
        int calls = 0;
        using var client = CreateClient((_, _) =>
        {
            calls++;
            return RedirectResponse("/latest.json");
        });
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json"));

        Assert.Equal(6, calls);
    }

    [Theory]
    [InlineData("http://127.0.0.1/Setup.exe")]
    [InlineData("https://user:secret@cdn.example.test/Setup.exe")]
    [InlineData("file:///C:/Setup.exe")]
    public async Task CheckForUpdateAsync_UnsafeInstallerAddress_RejectsManifest(string downloadUrl)
    {
        using var client = CreateClient((_, _) => ManifestResponse(downloadUrl: downloadUrl));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckForUpdateAsync_OversizedManifest_RejectsDeclaredAndStreamingContent(bool hasLength)
    {
        byte[] oversizedBytes = new byte[AppUpdateService.MaximumManifestBytes + 1];
        using var client = CreateClient((_, _) => InstallerResponse(oversizedBytes, hasLength));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json"));
    }

    [Theory]
    [InlineData("0", "2026-10-14", "valid")]
    [InlineData("1073741825", "2026-10-14", "valid")]
    [InlineData("35", "14/10/2026", "valid")]
    [InlineData("35", "2026-10-14", "bad-hash")]
    [InlineData("\"35\"", "2026-10-14", "valid")]
    public async Task CheckForUpdateAsync_InvalidIntegrityMetadata_RejectsManifest(string sizeJson, string releaseDate, string hash)
    {
        string sha256 = hash == "valid" ? Convert.ToHexString(SHA256.HashData(InstallerBytes)) : hash;
        string json = $$"""{"version":"1.0.1","releaseDate":"{{releaseDate}}","notes":"test","url":"Setup.exe","sha256":"{{sha256}}","size":{{sizeJson}}} """;
        using var client = CreateClient((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json"));
    }

    [Fact]
    public async Task DownloadUpdateAsync_ValidInstaller_WritesOnlyVerifiedFixedCachePath()
    {
        using var client = CreateClient((_, _) => InstallerResponse(InstallerBytes));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);
        AppUpdateRelease release = CreateRelease() with { DownloadUri = new Uri("https://cdn.example.test/../../untrusted-name.exe?filename=other.exe") };
        var progressValues = new List<double>();

        string installerPath = await service.DownloadUpdateAsync(release, new CallbackProgress(progressValues.Add));
        await service.VerifyInstallerAsync(release, installerPath);

        Assert.Equal(_cacheDirectory, Path.GetDirectoryName(installerPath));
        Assert.StartsWith("Tuantuan-1.0.1-", Path.GetFileName(installerPath));
        Assert.EndsWith("-Setup.exe", installerPath);
        Assert.DoesNotContain("untrusted-name", installerPath);
        Assert.Equal(InstallerBytes, await File.ReadAllBytesAsync(installerPath));
        Assert.Equal(new double[] { 0, 1 }, progressValues);
        Assert.Single(Directory.GetFiles(_cacheDirectory));
    }

    [Theory]
    [InlineData("0.9.0")]
    [InlineData("1.0.0")]
    public async Task DownloadUpdateAsync_NotNewerVersion_RejectsBeforeNetwork(string version)
    {
        int calls = 0;
        using var client = CreateClient((_, _) => { calls++; return InstallerResponse(InstallerBytes); });
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.DownloadUpdateAsync(CreateRelease() with { Version = version }));

        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(_cacheDirectory));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("declared-length")]
    public async Task DownloadUpdateAsync_CorruptOrIncompleteInstaller_LeavesNoExecutableOrPartialFile(string failure)
    {
        AppUpdateRelease release = CreateRelease();
        byte[] payload = InstallerBytes;
        if (failure == "hash") payload = InstallerBytes.Select(value => (byte)(value ^ 1)).ToArray();
        if (failure == "short") payload = InstallerBytes[..^1];
        if (failure == "long") payload = [.. InstallerBytes, 0];
        if (failure == "declared-length") release = release with { Size = release.Size + 1 };
        using var client = CreateClient((_, _) => InstallerResponse(payload, hasLength: failure == "declared-length"));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.DownloadUpdateAsync(release));

        Assert.True(!Directory.Exists(_cacheDirectory) || Directory.GetFiles(_cacheDirectory).Length == 0);
    }

    [Fact]
    public async Task DownloadUpdateAsync_CancelDuringWrite_RemovesPartialAndPreservesCancellation()
    {
        byte[] payload = new byte[100_000];
        using var cancellation = new CancellationTokenSource();
        using var client = CreateClient((_, _) => InstallerResponse(payload));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);
        AppUpdateRelease release = CreateRelease() with { Sha256 = Convert.ToHexString(SHA256.HashData(payload)), Size = payload.Length };
        var progress = new CallbackProgress(value => { if (value > 0) cancellation.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DownloadUpdateAsync(release, progress, cancellation.Token));

        Assert.Empty(Directory.GetFiles(_cacheDirectory));
    }

    [Fact]
    public async Task CheckAndDownloadAsync_AlreadyCancelled_DoNotSendRequests()
    {
        int calls = 0;
        using var client = CreateClient((_, _) => { calls++; return ManifestResponse(); });
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckForUpdateAsync("https://updates.example.test/latest.json", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DownloadUpdateAsync(CreateRelease(), cancellationToken: cancellation.Token));

        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(_cacheDirectory));
    }

    [Fact]
    public async Task VerifyInstallerAsync_CachedFileTamperedAfterDownload_RejectsBeforeInstall()
    {
        using var client = CreateClient((_, _) => InstallerResponse(InstallerBytes));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);
        AppUpdateRelease release = CreateRelease();
        string installerPath = await service.DownloadUpdateAsync(release);
        await File.WriteAllBytesAsync(installerPath, InstallerBytes.Select(value => (byte)(value ^ 1)).ToArray());

        await Assert.ThrowsAsync<AppUpdateException>(() => service.VerifyInstallerAsync(release, installerPath));
    }

    [Fact]
    public async Task VerifyInstallerAsync_DifferentCachedPath_RejectsEvenMatchingContent()
    {
        using var client = CreateClient((_, _) => InstallerResponse(InstallerBytes));
        using var service = new AppUpdateService("1.0.0", client, _cacheDirectory);
        AppUpdateRelease release = CreateRelease();
        string installerPath = await service.DownloadUpdateAsync(release);
        string otherPath = Path.Combine(_cacheDirectory, "other.exe");
        File.Copy(installerPath, otherPath);

        await Assert.ThrowsAsync<AppUpdateException>(() => service.VerifyInstallerAsync(release, otherPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_cacheDirectory)) Directory.Delete(_cacheDirectory, recursive: true);
    }

    private static AppUpdateRelease CreateRelease() => new("1.0.1", "2026-10-14", "更新测试",
        new Uri("https://cdn.example.test/Tuantuan-1.0.1-Setup.exe"), Convert.ToHexString(SHA256.HashData(InstallerBytes)), InstallerBytes.Length);

    private static HttpResponseMessage ManifestResponse(string version = "1.0.1", string downloadUrl = "https://cdn.example.test/Tuantuan-1.0.1-Setup.exe") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            version,
            releaseDate = "2026-10-14",
            notes = "更新测试",
            url = downloadUrl,
            sha256 = Convert.ToHexString(SHA256.HashData(InstallerBytes)),
            size = InstallerBytes.Length
        }))
    };

    private static HttpResponseMessage InstallerResponse(byte[] payload, bool hasLength = true)
    {
        HttpContent content = hasLength ? new ByteArrayContent(payload) : new StreamContent(new NonSeekableReadStream(payload));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage RedirectResponse(string url)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(url, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) => new(new StubHandler(respond));

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request, cancellationToken));
    }

    private sealed class CallbackProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class NonSeekableReadStream(byte[] payload) : MemoryStream(payload)
    {
        public override bool CanSeek => false;
    }
}
