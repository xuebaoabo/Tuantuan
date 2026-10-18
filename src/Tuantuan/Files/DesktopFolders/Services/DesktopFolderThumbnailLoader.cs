using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace Tuantuan.Files;

/// <summary>仅为当前桌面文件夹页解码已授权的本地图片；不授予权限、不下载在线文件。</summary>
internal static class DesktopFolderThumbnailLoader
{
    private const int MaximumEdge = 384;
    private const long MaximumBytes = 40L * 1024 * 1024;
    private const long MaximumPixels = 100_000_000;
    private static readonly SemaphoreSlim _decodeGate = new(2, 2);

    /// <summary>后台读取并返回冻结的缩略图；不可预览时返回空值，取消请求继续传播。</summary>
    internal static async Task<BitmapSource?> LoadAsync(FileAssistantService service, ManagedFile file, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        if (!IsSupportedImage(file.Extension)) return null;
        await _decodeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run<BitmapSource?>(() =>
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    ManagedFile? current = service.Catalog.FindFile(file.Id, includeContent: false);
                    if (current is not { IsManaged: true, Missing: false } || !service.CanReadContent(current)
                        || !IsSupportedImage(current.Extension)) return null;

                    ImageKey key = ReadImageKey(current);
                    ValidateImageSource(service, key);
                    BitmapSource bitmap = DecodeImage(key, token);
                    ValidateImageSource(service, key);
                    token.ThrowIfCancellationRequested();
                    return bitmap;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                    or NotSupportedException or System.Security.SecurityException or ArgumentException or FileFormatException)
                {
                    token.ThrowIfCancellationRequested();
                    Trace.TraceWarning("Desktop folder thumbnail unavailable for {0}: {1}", file.Id, exception.GetType().Name);
                    return null;
                }
            }, token).ConfigureAwait(false);
        }
        finally { _decodeGate.Release(); }
    }

    private static bool IsSupportedImage(string extension) => extension.ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff";

    private static ImageKey ReadImageKey(ManagedFile file)
    {
        FileOperationService.RejectReparsePoints(file.Path);
        var disk = new FileInfo(file.Path);
        if (!disk.Exists) throw new FileNotFoundException("图片当前不可访问。");
        const FileAttributes onlineOnly = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;
        if ((disk.Attributes & onlineOnly) != 0) throw new IOException("不自动下载仅在线的图片。");
        if (disk.Length > MaximumBytes) throw new IOException("图片超过本地缩略图大小上限。");
        return new ImageKey(file.Id, disk.FullName, disk.Length, disk.LastWriteTimeUtc.Ticks, file.ContentReadGranted);
    }

    private static void ValidateImageSource(FileAssistantService service, ImageKey key)
    {
        ManagedFile? current = service.Catalog.FindFile(key.FileId, includeContent: false);
        if (current is not { IsManaged: true, Missing: false } || !service.CanReadContent(current)
            || !IsSupportedImage(current.Extension))
            throw new UnauthorizedAccessException("图片读取权限已撤销或文件不可用。");
        if (ReadImageKey(current) != key) throw new IOException("图片位置、内容版本或权限已改变。");
    }

    private static BitmapSource DecodeImage(ImageKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(key.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        BitmapFrame frame = decoder.Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > MaximumPixels)
            throw new NotSupportedException("图片像素尺寸超过缩略图上限。");
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.StreamSource = stream;
        if (width >= height) bitmap.DecodePixelWidth = Math.Min(MaximumEdge, width);
        else bitmap.DecodePixelHeight = Math.Min(MaximumEdge, height);
        bitmap.EndInit();
        bitmap.Freeze();
        token.ThrowIfCancellationRequested();
        return bitmap;
    }

    private sealed record ImageKey(string FileId, string Path, long Size, long ModifiedTicks, bool DirectPermission);
}
