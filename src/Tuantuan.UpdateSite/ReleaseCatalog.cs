using System.Globalization;
using System.Text.Json;

namespace Tuantuan.UpdateSite;

/// <summary>只读取清单与完整安装包均已就绪的发布目录，不缓存发布结果。</summary>
internal sealed class ReleaseCatalog
{
    #region 常量与字段

    internal const long MaximumInstallerSize = 1024L * 1024 * 1024;
    internal const int MaximumManifestSize = 64 * 1024;
    private const int MaximumNotesLength = 32768;

    private readonly string _releasesPath;
    private readonly ILogger<ReleaseCatalog> _logger;

    #endregion

    #region 构造函数

    public ReleaseCatalog(IConfiguration configuration, IHostEnvironment environment, ILogger<ReleaseCatalog> logger)
    {
        string configuredPath = configuration["UpdateSite:ReleasesPath"] ?? "releases";
        _releasesPath = Path.GetFullPath(configuredPath, environment.ContentRootPath);
        _logger = logger;
    }

    #endregion

    #region 发布读取

    /// <summary>按数值版本降序返回完整版本；发布目录不存在时返回空集合。</summary>
    public async Task<IReadOnlyList<ReleaseManifest>> ReadReleasesAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_releasesPath))
        {
            return [];
        }

        if (!SafeFileAccess.HasNoReparsePoints(_releasesPath))
        {
            throw new IOException("发布目录不能使用符号链接或重解析点。");
        }

        var releaseList = new List<ReleaseManifest>();
        foreach (string directoryPath in Directory.EnumerateDirectories(_releasesPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReleaseManifest? release = await ReadReleaseAsync(Path.GetFileName(directoryPath), cancellationToken);
            if (release is not null)
            {
                releaseList.Add(release);
            }
        }

        return releaseList.OrderByDescending(release => Version.Parse(release.Version)).ToArray();
    }

    /// <summary>返回指定完整版本；非法、未完成或暂时不可读的版本返回 null。</summary>
    public async Task<ReleaseManifest?> ReadReleaseAsync(string version, CancellationToken cancellationToken)
    {
        if (!IsReleaseVersion(version))
        {
            return null;
        }

        try
        {
            string manifestPath = GetReleaseFilePath(version, "latest.json");
            await using FileStream? manifestStream = SafeFileAccess.OpenRead(manifestPath, MaximumManifestSize);
            if (manifestStream is null)
            {
                return null;
            }

            // 限制实际读取的字节数，避免发布过程中的文件增长绕过长度检查。
            byte[] manifestBytes = new byte[checked((int)manifestStream.Length)];
            await manifestStream.ReadExactlyAsync(manifestBytes, cancellationToken);
            using JsonDocument document = JsonDocument.Parse(manifestBytes);
            ReleaseManifest? release = ParseManifest(document.RootElement, version);
            if (release is null)
            {
                return null;
            }

            string installerPath = GetReleaseFilePath(version, GetInstallerName(version));
            await using FileStream? installerStream = SafeFileAccess.OpenRead(installerPath, MaximumInstallerSize);
            return installerStream?.Length == release.Size ? release : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // 正在复制或尚未完成的发布不会出现在客户端更新列表中。
            _logger.LogDebug(exception, "忽略尚未就绪的发布版本。Version={Version}", version);
            return null;
        }
    }

    internal string GetReleaseFilePath(string version, string fileName) => Path.Combine(_releasesPath, version, fileName);

    internal static string GetInstallerName(string version) => $"Tuantuan-{version}-Setup.exe";

    #endregion

    #region 清单校验

    private static bool IsReleaseVersion(string version)
    {
        string[] componentArray = version.Split('.');
        return componentArray.Length == 3 && componentArray.All(component =>
            component.Length is > 0 and <= 5 &&
            (component.Length == 1 || component[0] != '0') &&
            component.All(char.IsAsciiDigit) &&
            ushort.TryParse(component, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }

    private static ReleaseManifest? ParseManifest(JsonElement manifest, string version)
    {
        if (manifest.ValueKind != JsonValueKind.Object ||
            !TryReadString(manifest, "version", out string manifestVersion) || manifestVersion != version ||
            !TryReadString(manifest, "url", out string installerName) || installerName != GetInstallerName(version) ||
            !TryReadString(manifest, "releaseDate", out string releaseDate) ||
            !DateOnly.TryParseExact(releaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            !TryReadString(manifest, "notes", out string notes) || notes.Length > MaximumNotesLength ||
            !TryReadString(manifest, "sha256", out string sha256) ||
            sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit) ||
            !manifest.TryGetProperty("size", out JsonElement sizeProperty) ||
            sizeProperty.ValueKind != JsonValueKind.Number || !sizeProperty.TryGetInt64(out long size) ||
            size <= 0 || size > MaximumInstallerSize)
        {
            return null;
        }

        return new ReleaseManifest(version, releaseDate, notes,
            $"/releases/{version}/{installerName}", sha256.ToLowerInvariant(), size);
    }

    private static bool TryReadString(JsonElement manifest, string propertyName, out string value)
    {
        value = string.Empty;
        if (!manifest.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString() ?? string.Empty;
        return true;
    }

    #endregion
}

/// <summary>与现有网站和团团客户端共用的更新清单；URL 始终指向本站的安装包白名单。</summary>
internal sealed record ReleaseManifest(string Version, string ReleaseDate, string Notes, string Url, string Sha256, long Size);
