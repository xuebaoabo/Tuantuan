using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private const int ImageCacheCapacity = 32;
    private const int ImageMaximumEdge = 600;
    private const long ImageMaximumBytes = 40L * 1024 * 1024;
    private const long ImageMaximumPixels = 100_000_000;
    private readonly CancellationTokenSource _imageCancellation = new();
    private readonly Dictionary<FileImageKey, FileImagePreviewResult> _imageCache = [];
    private readonly LinkedList<FileImageKey> _imageCacheOrder = [];
    private readonly Dictionary<FileImageKey, FileImagePreviewResult> _imageFailures = [];
    private readonly Dictionary<FileImageKey, Task<FileImagePreviewResult>> _imageInflight = [];
    private readonly HashSet<ImagePreviewView> _imageViews = [];
    private bool _imageRefreshQueued;

    private UIElement? CreateImagePreview(ManagedFile file, double height) => IsSupportedImage(file)
        ? new ImagePreviewView(this, file, height) : null;

    private static bool IsSupportedImage(ManagedFile file) => file.Extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff";

    /// <summary>立即返回共享的图片预览任务；仅读取元数据，不在 UI 线程解码，未授权不会排队。</summary>
    internal Task<FileImagePreviewResult> RequestImagePreviewAsync(ManagedFile file)
    {
        Dispatcher.VerifyAccess();
        if (_isClosed) return Task.FromResult(new FileImagePreviewResult(null, "窗口已关闭。"));
        FileImageKey key;
        try
        {
            ManagedFile? current = _service.Catalog.FindFile(file.Id, includeContent: false);
            if (current is null || !current.IsManaged || current.Missing)
                return Task.FromResult(new FileImagePreviewResult(null, "图片已失联或取消收纳；请先重新定位。"));
            if (!_service.CanReadContent(current))
                return Task.FromResult(new FileImagePreviewResult(null, "尚未获准读取图片，或路径受目录链接策略保护。可从“打开只读预览”检查授权。"));
            if (!IsSupportedImage(current)) return Task.FromResult(new FileImagePreviewResult(null, "此图片格式不支持本地预览，可打开原文件。"));
            key = ReadImageKey(current);
        }
        catch (Exception exception) when (IsImageReadException(exception))
        { return Task.FromResult(new FileImagePreviewResult(null, "图片预览不可用：" + exception.Message)); }
        if (_imageCache.TryGetValue(key, out FileImagePreviewResult? cached))
        {
            _imageCacheOrder.Remove(key); _imageCacheOrder.AddLast(key);
            return Task.FromResult(cached);
        }
        if (_imageFailures.TryGetValue(key, out FileImagePreviewResult? failure)) return Task.FromResult(failure);
        if (_imageInflight.TryGetValue(key, out Task<FileImagePreviewResult>? pending)) return pending;
        if (_imageInflight.Count >= ImageCacheCapacity) return Task.FromResult(new FileImagePreviewResult(null, "等待可用的后台预览位置…", IsWaiting: true));
        Task<FileImagePreviewResult> request = DecodeAndCacheImageAsync(key, _imageCancellation.Token);
        _imageInflight.Add(key, request);
        return request;
    }

    private async Task<FileImagePreviewResult> DecodeAndCacheImageAsync(FileImageKey key, CancellationToken cancellationToken)
    {
        // 在任何同步失败或完成之前，让调用方先登记唯一在途任务。
        await Task.Yield();
        try
        {
            FileImagePreviewResult result = await _service.RunBackgroundAsync("生成本地图片预览", async (task, token) =>
            {
                await task.WaitIfPausedAsync(token).ConfigureAwait(false);
                try
                {
                    ValidateImageSource(key);
                    BitmapSource bitmap = DecodeImage(key, token);
                    ValidateImageSource(key);
                    task.Report(1, 1);
                    return new FileImagePreviewResult(bitmap, "", Environment.CurrentManagedThreadId);
                }
                catch (Exception exception) when (IsImageReadException(exception))
                { return new FileImagePreviewResult(null, "图片预览失败：" + exception.Message, Environment.CurrentManagedThreadId); }
            }, cancellationToken);
            if (_isClosed || cancellationToken.IsCancellationRequested) return new FileImagePreviewResult(null, "图片预览已取消。");
            if (result.Bitmap is not null)
            {
                ValidateImageSource(key);
                foreach (FileImageKey previous in _imageCache.Keys.Where(previous => previous.FileId == key.FileId && previous != key).ToArray())
                { _imageCache.Remove(previous); _imageCacheOrder.Remove(previous); }
                _imageCache[key] = result; _imageCacheOrder.Remove(key); _imageCacheOrder.AddLast(key);
                while (_imageCacheOrder.Count > ImageCacheCapacity)
                {
                    FileImageKey oldest = _imageCacheOrder.First!.Value;
                    _imageCacheOrder.RemoveFirst(); _imageCache.Remove(oldest);
                }
            }
            else
            {
                if (_imageFailures.Count >= ImageCacheCapacity * 2) _imageFailures.Remove(_imageFailures.Keys.First());
                _imageFailures[key] = result;
            }
            return result;
        }
        catch (OperationCanceledException) { return new FileImagePreviewResult(null, "图片预览已取消。"); }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceWarning("Image preview unavailable: {0}", exception.GetType().Name);
            return new FileImagePreviewResult(null, "图片预览失败：" + exception.Message);
        }
        finally
        {
            _imageInflight.Remove(key);
            QueueVisibleImageRefresh();
        }
    }

    private static FileImageKey ReadImageKey(ManagedFile file)
    {
        FileOperationService.RejectReparsePoints(file.Path);
        var disk = new FileInfo(file.Path);
        if (!disk.Exists) throw new FileNotFoundException("文件当前不可访问。");
        const FileAttributes onlineOnly = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;
        if ((disk.Attributes & onlineOnly) != 0) throw new IOException("这是仅在线的文件，预览不会自动下载它。");
        if (disk.Length > ImageMaximumBytes) throw new IOException("图片超过 40 MiB 的本地预览上限，请使用原文件查看器。");
        return new FileImageKey(file.Id, disk.FullName, disk.Length, disk.LastWriteTimeUtc.Ticks, file.ContentReadGranted);
    }

    private void ValidateImageSource(FileImageKey key)
    {
        ManagedFile? current = _service.Catalog.FindFile(key.FileId, includeContent: false);
        if (current is null || !current.IsManaged || current.Missing || !_service.CanReadContent(current))
            throw new UnauthorizedAccessException("图片读取权限已撤销或文件不可用。");
        if (ReadImageKey(current) != key) throw new IOException("图片位置、内容版本或权限已改变，请重新预览。");
    }

    private static BitmapSource DecodeImage(FileImageKey key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(key.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        BitmapFrame frame = decoder.Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > ImageMaximumPixels)
            throw new NotSupportedException("图片像素尺寸超过预览上限，请使用原文件查看器。");
        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = 0;
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.StreamSource = stream;
        if (width >= height) bitmap.DecodePixelWidth = Math.Min(ImageMaximumEdge, width);
        else bitmap.DecodePixelHeight = Math.Min(ImageMaximumEdge, height);
        bitmap.EndInit(); bitmap.Freeze();
        cancellationToken.ThrowIfCancellationRequested();
        return bitmap;
    }

    private static bool IsImageReadException(Exception exception) => exception is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException or ArgumentException;

    private void QueueVisibleImageRefresh()
    {
        if (_isClosed || _imageRefreshQueued) return;
        _imageRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _imageRefreshQueued = false;
            if (_isClosed) return;
            foreach (ImagePreviewView view in _imageViews.ToArray()) view.RefreshPreview();
        });
    }

    private void StopImagePreviews()
    {
        _imageCancellation.Cancel();
        foreach (ImagePreviewView view in _imageViews.ToArray()) view.DetachPreview();
        _imageViews.Clear(); _imageCache.Clear(); _imageCacheOrder.Clear(); _imageFailures.Clear();
        _imageCancellation.Dispose();
    }

    private sealed record FileImageKey(string FileId, string Path, long Size, long ModifiedTicks, bool DirectPermission);

    private sealed class ImagePreviewView : Grid
    {
        private readonly FilesWindow _owner;
        private readonly ManagedFile _file;
        private readonly Image _image = new() { Stretch = Stretch.Uniform };
        private readonly TextBlock _fallback = FileUi.Text("等待本地图片预览…", 12, FileUi.Muted);
        private ScrollViewer? _viewport;
        private Task<FileImagePreviewResult>? _observedRequest;
        private bool _isAttached;
        private bool _isResolved;

        internal ImagePreviewView(FilesWindow owner, ManagedFile file, double height)
        {
            _owner = owner; _file = file; Height = height; Margin = new Thickness(0, 5, 0, 8);
            _fallback.VerticalAlignment = VerticalAlignment.Center;
            Children.Add(_image); Children.Add(_fallback);
            Loaded += (_, _) =>
            {
                if (_isAttached) return;
                _isAttached = true; _owner._imageViews.Add(this);
                _viewport = FindAncestor<ScrollViewer>(VisualTreeHelper.GetParent(this));
                if (_viewport is not null) _viewport.ScrollChanged += OnViewportChanged;
                RefreshPreview();
            };
            Unloaded += (_, _) => DetachPreview();
            SizeChanged += (_, _) => RefreshPreview();
            IsVisibleChanged += (_, _) => RefreshPreview();
        }

        private void OnViewportChanged(object sender, ScrollChangedEventArgs e) => RefreshPreview();

        internal void DetachPreview()
        {
            if (_viewport is not null) _viewport.ScrollChanged -= OnViewportChanged;
            _viewport = null; _isAttached = false; _image.Source = null; _observedRequest = null; _isResolved = false;
            _owner._imageViews.Remove(this);
        }

        internal void RefreshPreview()
        {
            if (!_isAttached || _owner._isClosed) return;
            if (!IsWithinViewport())
            {
                _image.Source = null; _observedRequest = null; _isResolved = false;
                _fallback.Text = "滚动到此处加载图片预览"; _fallback.Visibility = Visibility.Visible; return;
            }
            if (_isResolved) return;
            Task<FileImagePreviewResult> request = _owner.RequestImagePreviewAsync(_file);
            if (ReferenceEquals(request, _observedRequest)) return;
            _observedRequest = request;
            _ = ApplyPreviewAsync(request);
        }

        private async Task ApplyPreviewAsync(Task<FileImagePreviewResult> request)
        {
            FileImagePreviewResult result = await request;
            if (!_isAttached || _owner._isClosed || !ReferenceEquals(request, _observedRequest) || !IsWithinViewport()) return;
            _image.Source = result.Bitmap;
            _isResolved = !result.IsWaiting;
            _fallback.Text = result.Error; _fallback.ToolTip = result.Error;
            _fallback.Visibility = result.Bitmap is null ? Visibility.Visible : Visibility.Collapsed;
            if (result.IsWaiting) _observedRequest = null;
        }

        private bool IsWithinViewport()
        {
            if (!IsVisible || ActualWidth <= 0 || ActualHeight <= 0) return false;
            if (_viewport is null) return true;
            Rect bounds = TransformToAncestor(_viewport).TransformBounds(new Rect(0, 0, ActualWidth, ActualHeight));
            return bounds.IntersectsWith(new Rect(0, 0, _viewport.ActualWidth, _viewport.ActualHeight));
        }
    }
}

/// <summary>已冻结的本地预览位图或明确失败原因；线程编号用于隔离验证解码边界。</summary>
internal sealed record FileImagePreviewResult(BitmapSource? Bitmap, string Error, int DecodeThreadId = 0, bool IsWaiting = false);
