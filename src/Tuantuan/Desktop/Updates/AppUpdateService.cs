using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tuantuan.Desktop;

/// <summary>已校验的发布信息；大小单位为字节，版本为三段不超过 65535、无前导零的非负整数。</summary>
internal sealed record AppUpdateRelease(string Version, string ReleaseDate, string Notes, Uri DownloadUri, string Sha256, long Size);

/// <summary>可直接展示给用户的更新协议或安装包校验错误。</summary>
internal sealed class AppUpdateException(string message) : Exception(message);

/// <summary>检查更新并下载到当前用户缓存；不启动安装器，也不修改用户数据。</summary>
internal sealed class AppUpdateService : IDisposable
{
    #region 协议与资源

    internal const int MaximumManifestBytes = 64 * 1024;
    internal const long MaximumInstallerBytes = 1024L * 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);
    private readonly Version _currentVersion;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;
    private readonly string _cacheDirectory;

    /// <summary>注入的客户端由调用方释放，并须禁用自动重定向；默认客户端逐跳验证地址。</summary>
    internal AppUpdateService(string currentVersion, HttpClient? httpClient = null, string? cacheDirectory = null)
    {
        _currentVersion = ParseReleaseVersion(currentVersion);
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _cacheDirectory = Path.GetFullPath(cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tuantuan", "updates"));
    }

    public void Dispose()
    {
        if (_ownsClient) _httpClient.Dispose();
    }

    #endregion

    #region 检查、下载与安装前复验

    /// <summary>读取有界发布清单；同版或旧版返回 null，取消和超时保留取消异常。</summary>
    internal async Task<AppUpdateRelease?> CheckForUpdateAsync(string manifestUrl, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Uri manifestUri = GetManifestUri(manifestUrl);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        (HttpResponseMessage response, Uri finalUri) = await SendGetAsync(manifestUri, timeout.Token).ConfigureAwait(false);
        using (response)
        {
            byte[] manifestBytes = await ReadManifestBytesAsync(response.Content, timeout.Token).ConfigureAwait(false);
            AppUpdateRelease release = ParseManifest(manifestBytes, finalUri);
            return ParseReleaseVersion(release.Version) > _currentVersion ? release : null;
        }
    }

    /// <summary>仅下载新版本；校验长度与 SHA-256 后才将临时文件改名为安装包。进度范围为 0–1。</summary>
    internal async Task<string> DownloadUpdateAsync(
        AppUpdateRelease release, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateNewRelease(release);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeout);
        (HttpResponseMessage response, _) = await SendGetAsync(release.DownloadUri, timeout.Token).ConfigureAwait(false);
        using (response)
        {
            long? expectedLength = response.Content.Headers.ContentLength;
            if (expectedLength.HasValue && expectedLength != release.Size)
                throw new AppUpdateException("安装包长度与发布清单不符，已停止下载。");
            Directory.CreateDirectory(_cacheDirectory);
            string installerPath = GetInstallerPath(release);
            string partialPath = Path.Combine(_cacheDirectory, $"{Guid.NewGuid():N}.part");
            try
            {
                using (var output = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                using (Stream input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
                using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    long receivedBytes = 0;
                    var buffer = new byte[81920];
                    progress?.Report(0);
                    while (true)
                    {
                        int count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (count == 0) break;
                        receivedBytes += count;
                        if (receivedBytes > release.Size || receivedBytes > MaximumInstallerBytes)
                            throw new AppUpdateException("安装包超过发布清单大小，已停止下载。");
                        hash.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                        progress?.Report((double)receivedBytes / release.Size);
                    }
                    if (receivedBytes != release.Size)
                        throw new AppUpdateException("安装包未完整下载，请重试。");
                    EnsureMatchingHash(hash.GetHashAndReset(), release.Sha256);
                    await output.FlushAsync(timeout.Token).ConfigureAwait(false);
                }
                timeout.Token.ThrowIfCancellationRequested();
                File.Move(partialPath, installerPath, overwrite: true);
                return installerPath;
            }
            finally
            {
                // 失败或取消不留下可执行文件；清理故障不覆盖原始下载错误。
                try { File.Delete(partialPath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Debug.WriteLine("Tuantuan update temporary file could not be removed.");
                }
            }
        }
    }

    /// <summary>安装按钮调用前复验新版本、缓存路径、长度和 SHA-256；文件被替换或改动时禁止启动。</summary>
    internal async Task VerifyInstallerAsync(AppUpdateRelease release, string installerPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateNewRelease(release);
        if (!string.Equals(Path.GetFullPath(installerPath), GetInstallerPath(release), StringComparison.OrdinalIgnoreCase))
            throw new AppUpdateException("安装包不在本次更新的缓存位置，请重新下载。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeout);
        using var installer = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        if (installer.Length != release.Size)
            throw new AppUpdateException("安装包长度发生变化，请重新下载。");
        byte[] hash = await SHA256.HashDataAsync(installer, timeout.Token).ConfigureAwait(false);
        timeout.Token.ThrowIfCancellationRequested();
        EnsureMatchingHash(hash, release.Sha256);
    }

    /// <summary>HTTPS 可用于发布站点；HTTP 仅接受本机或私有 IPv4 地址，不接受凭据、片段和控制字符。</summary>
    internal static Uri GetManifestUri(string manifestUrl)
    {
        if (string.IsNullOrWhiteSpace(manifestUrl) || manifestUrl.Any(char.IsControl)
            || !string.Equals(manifestUrl, manifestUrl.Trim(), StringComparison.Ordinal)
            || !Uri.TryCreate(manifestUrl, UriKind.Absolute, out Uri? uri))
            throw new AppUpdateException("请填写有效的更新清单地址。");
        ValidateUpdateUri(uri);
        return uri;
    }

    /// <summary>隐藏服务原文与可能包含令牌的 URL，仅显示可操作的更新错误。</summary>
    internal static string DescribeFailure(Exception exception, bool isCancelled) => exception switch
    {
        OperationCanceledException when isCancelled => "更新操作已取消。",
        OperationCanceledException => "更新请求超时，请检查网络后重试。",
        AppUpdateException => exception.Message,
        HttpRequestException => "无法连接更新站点，请检查网络和更新地址。",
        IOException or UnauthorizedAccessException => "无法读写安装包缓存，请检查磁盘空间和文件权限后重试。",
        _ => "更新操作失败，请稍后重试。"
    };

    #endregion

    #region 有界 HTTP 与重定向

    private async Task<(HttpResponseMessage Response, Uri FinalUri)> SendGetAsync(Uri uri, CancellationToken cancellationToken)
    {
        Uri currentUri = uri;
        for (int redirectCount = 0; ; redirectCount++)
        {
            ValidateUpdateUri(currentUri);
            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.UserAgent.ParseAdd("Tuantuan-Updater/1.0");
            HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            try
            {
                // 注入客户端也不得把验证后的请求自动转到另一个地址。
                if (response.RequestMessage?.RequestUri is Uri responseUri && responseUri != currentUri)
                    throw new AppUpdateException("更新连接出现未经验证的重定向，已停止请求。");
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect
                    or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (redirectCount >= MaximumRedirects || response.Headers.Location is not Uri location)
                        throw new AppUpdateException("更新站点重定向次数过多或缺少目标地址。");
                    Uri redirectedUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    ValidateUpdateUri(redirectedUri);
                    EnsureNoDowngrade(currentUri, redirectedUri);
                    currentUri = redirectedUri;
                    response.Dispose();
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new AppUpdateException($"更新站点返回 HTTP {(int)response.StatusCode}，请检查发布地址后重试。");
                return (response, currentUri);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }

    private static async Task<byte[]> ReadManifestBytesAsync(HttpContent content, CancellationToken cancellationToken)
    {
        long? expectedLength = content.Headers.ContentLength;
        if (expectedLength == 0 || expectedLength > MaximumManifestBytes)
            throw new AppUpdateException("更新清单为空或超过 64 KB 限制。");
        using Stream input = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0) break;
            if (output.Length + count > MaximumManifestBytes)
                throw new AppUpdateException("更新清单超过 64 KB 限制。");
            output.Write(buffer, 0, count);
        }
        if (output.Length == 0 || expectedLength.HasValue && expectedLength != output.Length)
            throw new AppUpdateException("更新清单未完整接收，请重试。");
        return output.ToArray();
    }

    private static void ValidateUpdateUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)
            || string.IsNullOrEmpty(uri.Host) || uri.OriginalString.Any(char.IsControl))
            throw new AppUpdateException("更新地址不能包含账户凭据、片段或控制字符。");
        if (uri.Scheme == Uri.UriSchemeHttps) return;
        if (uri.Scheme == Uri.UriSchemeHttp && IsLocalHttpHost(uri)) return;
        throw new AppUpdateException("更新地址须使用 HTTPS；本机或局域网可使用 localhost 或私有 IP 的 HTTP 地址。");
    }

    private static bool IsLocalHttpHost(Uri uri)
    {
        if (string.Equals(uri.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(uri.IdnHost, out IPAddress? address)) return false;
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] addressBytes = address.GetAddressBytes();
        return addressBytes[0] == 10
            || addressBytes[0] == 172 && addressBytes[1] is >= 16 and <= 31
            || addressBytes[0] == 192 && addressBytes[1] == 168;
    }

    private static void EnsureNoDowngrade(Uri source, Uri destination)
    {
        if (source.Scheme == Uri.UriSchemeHttps && destination.Scheme != Uri.UriSchemeHttps)
            throw new AppUpdateException("更新站点不能从 HTTPS 降级到 HTTP，已停止请求。");
    }

    #endregion

    #region 发布清单与安装包校验

    private static AppUpdateRelease ParseManifest(byte[] manifestBytes, Uri manifestUri)
    {
        try
        {
            // Windows PowerShell 5.1 的 UTF-8 输出可含 BOM；有界接收仍包含这三个字节。
            ReadOnlyMemory<byte> jsonBytes = manifestBytes;
            if (manifestBytes.Length >= 3 && manifestBytes[0] == 0xEF && manifestBytes[1] == 0xBB && manifestBytes[2] == 0xBF)
                jsonBytes = manifestBytes.AsMemory(3);
            using JsonDocument document = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { MaxDepth = 16 });
            JsonElement root = document.RootElement;
            string version = ReadManifestString(root, "version");
            string releaseDate = ReadManifestString(root, "releaseDate");
            string notes = ReadManifestString(root, "notes");
            string downloadUrl = ReadManifestString(root, "url");
            string sha256 = ReadManifestString(root, "sha256");
            if (!root.TryGetProperty("size", out JsonElement sizeElement) || !sizeElement.TryGetInt64(out long size)
                || string.IsNullOrWhiteSpace(downloadUrl) || downloadUrl.Any(char.IsControl)
                || !string.Equals(downloadUrl, downloadUrl.Trim(), StringComparison.Ordinal)
                || !Uri.TryCreate(manifestUri, downloadUrl, out Uri? downloadUri))
                throw new AppUpdateException("更新清单缺少有效的安装包地址或大小。");
            var release = new AppUpdateRelease(version, releaseDate, notes, downloadUri, sha256, size);
            ValidateRelease(release);
            EnsureNoDowngrade(manifestUri, downloadUri);
            return release;
        }
        catch (JsonException)
        {
            throw new AppUpdateException("更新清单不是有效的 JSON 文件。");
        }
        catch (InvalidOperationException)
        {
            throw new AppUpdateException("更新清单字段类型不正确。");
        }
    }

    private static string ReadManifestString(JsonElement root, string propertyName)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(propertyName, out JsonElement value)
            || value.ValueKind != JsonValueKind.String || value.GetString() is not string text)
            throw new AppUpdateException("更新清单缺少有效的版本、发布日期、说明、安装包地址或 SHA-256。");
        return text;
    }

    private static void ValidateRelease(AppUpdateRelease release)
    {
        ParseReleaseVersion(release.Version);
        if (!DateOnly.TryParseExact(release.ReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new AppUpdateException("更新清单的发布日期格式须为 yyyy-MM-dd。");
        if (release.Notes is null || release.Notes.Length > 32 * 1024)
            throw new AppUpdateException("更新说明为空或过长。");
        if (release.Sha256 is null || release.Sha256.Length != 64 || release.Sha256.Any(character => !Uri.IsHexDigit(character)))
            throw new AppUpdateException("更新清单的 SHA-256 校验值无效。");
        if (release.Size is <= 0 or > MaximumInstallerBytes)
            throw new AppUpdateException("更新清单的安装包大小须在 1 字节至 1 GB 之间。");
        if (release.DownloadUri is null) throw new AppUpdateException("更新清单缺少安装包地址。");
        ValidateUpdateUri(release.DownloadUri);
    }

    private void ValidateNewRelease(AppUpdateRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        ValidateRelease(release);
        if (ParseReleaseVersion(release.Version) <= _currentVersion)
            throw new AppUpdateException("只能安装比当前版本更新的正式版本。");
    }

    private static Version ParseReleaseVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) throw new AppUpdateException("版本号须为三段非负整数，例如 1.0.0。");
        string[] versionParts = version.Split('.');
        if (versionParts.Length != 3 || versionParts.Any(part => part.Length == 0 || part.Length > 1 && part[0] == '0'
                || part.Any(character => character is < '0' or > '9'))
            || !Version.TryParse(version, out Version? parsedVersion)
            || parsedVersion.Major > ushort.MaxValue || parsedVersion.Minor > ushort.MaxValue || parsedVersion.Build > ushort.MaxValue)
            throw new AppUpdateException("版本号须为三段不超过 65535、无前导零的非负整数，例如 1.0.0。");
        return parsedVersion;
    }

    private string GetInstallerPath(AppUpdateRelease release) => Path.Combine(_cacheDirectory,
        $"Tuantuan-{ParseReleaseVersion(release.Version).ToString(3)}-{release.Sha256[..16].ToLowerInvariant()}-Setup.exe");

    private static void EnsureMatchingHash(byte[] actualHash, string expectedHash)
    {
        if (!CryptographicOperations.FixedTimeEquals(actualHash, Convert.FromHexString(expectedHash)))
            throw new AppUpdateException("安装包 SHA-256 校验失败，请重新下载，勿运行此文件。");
    }

    #endregion
}
