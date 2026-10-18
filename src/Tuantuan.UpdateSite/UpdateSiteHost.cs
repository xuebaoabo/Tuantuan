using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Tuantuan.UpdateSite;

/// <summary>提供更新站页面、版本清单和完整安装包下载，不提供上传或管理接口。</summary>
public static class UpdateSiteHost
{
    #region 常量与静态资源

    private const string NotFoundMessage = "找不到此资源。";
    private const string UnavailableMessage = "暂时无法读取发布资源，请稍后重试。";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, (string FileName, string ContentType)> StaticFileDictionary = new(StringComparer.Ordinal)
    {
        ["/"] = ("index.html", "text/html; charset=utf-8"),
        ["/index.html"] = ("index.html", "text/html; charset=utf-8"),
        ["/site.css"] = ("site.css", "text/css; charset=utf-8"),
        ["/site.js"] = ("site.js", "text/javascript; charset=utf-8"),
        ["/tuantuan.png"] = ("tuantuan.png", "image/png"),
        ["/tuantuan-note.png"] = ("tuantuan-note.png", "image/png")
    };

    #endregion

    #region 宿主配置

    /// <summary>创建可由 Visual Studio、发布目录或集成测试启动的 ASP.NET Core 应用。</summary>
    /// <param name="args">标准宿主参数；UpdateSite:ReleasesPath 相对于内容根目录解析。</param>
    /// <returns>尚未启动的宿主，由调用方负责运行与释放。</returns>
    public static WebApplication BuildApp(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<ReleaseCatalog>();
        WebApplication app = builder.Build();
        var catalog = app.Services.GetRequiredService<ReleaseCatalog>();
        string staticPath = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");

        app.Run(context => ServeRequestAsync(context, catalog, staticPath, app.Logger));
        return app;
    }

    #endregion

    #region 请求与下载

    private static async Task ServeRequestAsync(HttpContext context, ReleaseCatalog catalog, string staticPath, ILogger logger)
    {
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.XFrameOptions = "DENY";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
        context.Response.Headers.CacheControl = "no-store";

        try
        {
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                context.Response.Headers.Allow = "GET, HEAD";
                await SendJsonAsync(context, StatusCodes.Status405MethodNotAllowed, new { error = "仅支持读取和下载安装包。" });
                return;
            }

            string path = context.Request.Path.Value ?? "/";
            if (HasUnsafeRequestPath(context, path))
            {
                await SendJsonAsync(context, StatusCodes.Status404NotFound, new { error = NotFoundMessage });
                return;
            }

            if (StaticFileDictionary.TryGetValue(path, out (string FileName, string ContentType) staticFile))
            {
                await SendFileAsync(context, Path.Combine(staticPath, staticFile.FileName), staticFile.ContentType);
                return;
            }

            if (path is "/api/releases" or "/latest.json")
            {
                IReadOnlyList<ReleaseManifest> releases = await catalog.ReadReleasesAsync(context.RequestAborted);
                if (path == "/api/releases")
                {
                    await SendJsonAsync(context, StatusCodes.Status200OK, new
                    {
                        releases,
                        latestVersion = releases.FirstOrDefault()?.Version,
                        manifestPath = "/latest.json"
                    });
                }
                else if (releases.Count == 0)
                {
                    await SendJsonAsync(context, StatusCodes.Status404NotFound,
                        new { error = "尚无可下载的正式版本，请先在 Visual Studio 中发布完整安装包。" });
                }
                else
                {
                    await SendJsonAsync(context, StatusCodes.Status200OK, releases[0]);
                }

                return;
            }

            string[] pathPartArray = path.Split('/');
            if (pathPartArray.Length == 4 && pathPartArray[0].Length == 0 && pathPartArray[1] == "releases")
            {
                string version = pathPartArray[2];
                string fileName = pathPartArray[3];
                ReleaseManifest? release = await catalog.ReadReleaseAsync(version, context.RequestAborted);
                if (release is not null)
                {
                    if (fileName == ReleaseCatalog.GetInstallerName(version))
                    {
                        await SendFileAsync(context, catalog.GetReleaseFilePath(version, fileName),
                            "application/octet-stream", fileName, release.Size);
                        return;
                    }

                    if (fileName == "SHA256SUMS.txt")
                    {
                        await SendFileAsync(context, catalog.GetReleaseFilePath(version, fileName),
                            "text/plain; charset=utf-8", fileName, maximumSize: ReleaseCatalog.MaximumManifestSize);
                        return;
                    }
                }
            }

            await SendJsonAsync(context, StatusCodes.Status404NotFound, new { error = NotFoundMessage });
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            context.Abort();
        }
        catch (Exception exception)
        {
            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            bool isMissing = exception is FileNotFoundException or DirectoryNotFoundException;
            if (!isMissing)
            {
                logger.LogError(exception, "读取更新站资源失败。");
            }

            await SendJsonAsync(context, isMissing ? StatusCodes.Status404NotFound : StatusCodes.Status500InternalServerError,
                new { error = isMissing ? NotFoundMessage : UnavailableMessage });
        }
    }

    private static async Task SendFileAsync(HttpContext context, string filePath, string contentType,
        string? downloadName = null, long? expectedSize = null, long maximumSize = ReleaseCatalog.MaximumInstallerSize)
    {
        await using FileStream? stream = SafeFileAccess.OpenRead(filePath, maximumSize);
        if (stream is null || (expectedSize.HasValue && stream.Length != expectedSize.Value))
        {
            await SendJsonAsync(context, StatusCodes.Status404NotFound, new { error = "文件不存在或发布尚未完成。" });
            return;
        }

        context.Response.ContentType = contentType;
        context.Response.ContentLength = stream.Length;
        context.Response.Headers.AcceptRanges = "none";
        if (downloadName is not null)
        {
            context.Response.Headers.ContentDisposition = $"attachment; filename=\"{downloadName}\"";
        }

        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
    }

    private static async Task SendJsonAsync(HttpContext context, int statusCode, object value)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength = body.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
        }
    }

    private static bool HasUnsafeRequestPath(HttpContext context, string path)
    {
        string rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? path;
        string rawPath = rawTarget.Split('?', 2)[0];
        string decodedPath = Uri.UnescapeDataString(rawPath);
        return decodedPath.Contains('\\') || decodedPath.Contains('\0') ||
            decodedPath.Split('/').Any(part => part is "." or "..") ||
            path.Contains('\\') || path.Contains('\0');
    }

    #endregion
}
