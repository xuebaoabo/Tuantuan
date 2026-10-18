using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>用隔离图片与真实后台门闩验证授权、线程边界和图片版本缓存。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FilesImagePreviewTests(HiddenWpfHost host)
{
    [Fact]
    public async Task RequestImagePreview_WithoutContentPermission_DoesNotQueueOrCreateBitmap()
    {
        using var context = new ImageContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: false);
        FilesWindow? window = null;
        Task<FileImagePreviewResult>? preview = null;
        try
        {
            host.Run(() =>
            {
                window = new FilesWindow(context.Service);
                preview = window.RequestImagePreviewAsync(file);
                Assert.True(preview.IsCompleted);
            });
            FileImagePreviewResult result = await preview!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(result.Bitmap);
            Assert.Contains("尚未获准", result.Error);
            Assert.DoesNotContain(context.Service.Tasks, task => task.Name == "生成本地图片预览");
        }
        finally { host.Run(() => window?.Close()); }
    }

    [Fact]
    public async Task RequestImagePreview_SameVersion_ReusesInflightAndFrozenCache_AndDecodesOffUiThread()
    {
        using var context = new ImageContext();
        ManagedFile file = CreateImage(context, 20, 4000, grantPermission: true);
        var gateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> blocker = context.Service.RunBackgroundAsync("测试后台门闩", async (_, token) =>
        {
            gateEntered.TrySetResult();
            await gateReleased.Task.WaitAsync(token);
            return 1;
        });
        await gateEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        FilesWindow? window = null;
        Task<FileImagePreviewResult>? preview = null;
        int uiThreadId = 0;
        try
        {
            host.Run(() =>
            {
                uiThreadId = Environment.CurrentManagedThreadId;
                window = new FilesWindow(context.Service);
                preview = window.RequestImagePreviewAsync(file);
                Assert.Same(preview, window.RequestImagePreviewAsync(file));
                Assert.False(preview.IsCompleted);
            });
            gateReleased.TrySetResult();
            await blocker.WaitAsync(TimeSpan.FromSeconds(10));
            FileImagePreviewResult result = await preview!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(result.Bitmap);
            Assert.True(result.Bitmap.IsFrozen);
            Assert.NotEqual(uiThreadId, result.DecodeThreadId);
            Assert.InRange(result.Bitmap.PixelWidth, 1, 600);
            Assert.Equal(600, result.Bitmap.PixelHeight);
            Assert.True(result.Bitmap.PixelWidth < 10, "超长纵图须保持比例，不能只限制宽度或强制成正方形。");
            Task<FileImagePreviewResult>? cached = null;
            host.Run(() => cached = window!.RequestImagePreviewAsync(file));
            FileImagePreviewResult cachedResult = await cached!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(result.Bitmap, cachedResult.Bitmap);
            Assert.Single(context.Service.Tasks, task => task.Name == "生成本地图片预览");
        }
        finally
        {
            gateReleased.TrySetResult();
            host.Run(() => window?.Close());
        }
    }

    [Fact]
    public async Task RequestImagePreview_ExternalFileChangeOrRevokedPermission_DoesNotReuseStaleBitmap()
    {
        using var context = new ImageContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: true);
        FilesWindow? window = null;
        Task<FileImagePreviewResult>? preview = null;
        try
        {
            host.Run(() => { window = new FilesWindow(context.Service); preview = window.RequestImagePreviewAsync(file); });
            FileImagePreviewResult original = await preview!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(original.Bitmap);
            host.Run(() => WritePng(file.Path, 60, 90, 190));
            File.SetLastWriteTimeUtc(file.Path, file.ModifiedUtc.UtcDateTime.AddSeconds(2));
            // 故意传旧元数据，仍应核对磁盘当前版本，不能依赖目录监控已完成。
            host.Run(() => preview = window!.RequestImagePreviewAsync(file));
            FileImagePreviewResult changed = await preview!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(changed.Bitmap);
            Assert.NotSame(original.Bitmap, changed.Bitmap);
            Assert.Equal(60, changed.Bitmap.PixelWidth);
            Assert.Equal(90, changed.Bitmap.PixelHeight);
            context.Service.Catalog.SetContentReadGranted(file.Id, false);
            int previousTasks = context.Service.Tasks.Count(task => task.Name == "生成本地图片预览");
            host.Run(() => preview = window!.RequestImagePreviewAsync(file));
            FileImagePreviewResult denied = await preview!.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(denied.Bitmap);
            Assert.Contains("尚未获准", denied.Error);
            Assert.Equal(previousTasks, context.Service.Tasks.Count(task => task.Name == "生成本地图片预览"));
        }
        finally { host.Run(() => window?.Close()); }
    }

    private ManagedFile CreateImage(ImageContext context, int width, int height, bool grantPermission)
    {
        string path = Path.Combine(context.Directory, "隔离图片.png");
        host.Run(() => WritePng(path, width, height, 70));
        ManagedFile file = context.Service.Catalog.RegisterFile(path);
        if (grantPermission) context.Service.Catalog.SetContentReadGranted(file.Id, true);
        return context.Service.Catalog.FindFile(file.Id, includeContent: false)!;
    }

    private static void WritePng(string path, int width, int height, byte blue)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = blue; pixels[index + 1] = 120; pixels[index + 2] = 220; pixels[index + 3] = 255;
        }
        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream output = File.Create(path); encoder.Save(output);
    }

    private sealed class ImageContext : IDisposable
    {
        internal string Directory { get; } = Path.Combine(Path.GetTempPath(), "TuantuanImageTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }

        internal ImageContext()
        {
            System.IO.Directory.CreateDirectory(Directory);
            var store = new DataStore(Path.Combine(Directory, "state")); store.Initialize();
            Service = new FileAssistantService(store);
        }

        public void Dispose()
        {
            Service.Dispose();
            Assert.True(SpinWait.SpinUntil(() => Service.Tasks.All(task => task.IsFinished), TimeSpan.FromSeconds(10)), "图片后台作业未及时结束。");
            System.IO.Directory.Delete(Directory, true);
        }
    }
}
