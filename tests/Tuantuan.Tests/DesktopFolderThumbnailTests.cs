using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅使用隔离图片和数据库验证桌面缩略图；不创建窗口或访问用户文件。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopFolderThumbnailTests(HiddenWpfHost host)
{
    [Fact]
    public async Task LoadAsync_WithoutReadPermission_ReturnsNoBitmap()
    {
        using var context = new ThumbnailContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: false);

        BitmapSource? bitmap = await DesktopFolderThumbnailLoader.LoadAsync(context.Service, file, CancellationToken.None);

        Assert.Null(bitmap);
        Assert.False(context.Service.Catalog.FindFile(file.Id)!.ContentReadGranted);
    }

    [Fact]
    public async Task LoadAsync_AlreadyCancelled_PropagatesCancellation()
    {
        using var context = new ThumbnailContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: true);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DesktopFolderThumbnailLoader.LoadAsync(context.Service, file, cancellation.Token));
    }

    [Fact]
    public async Task LoadAsync_AuthorizedTallImage_ReturnsFrozenProportionalThumbnailAndReleasesFile()
    {
        using var context = new ThumbnailContext();
        ManagedFile file = CreateImage(context, 80, 1600, grantPermission: true);

        BitmapSource? bitmap = await DesktopFolderThumbnailLoader.LoadAsync(context.Service, file, CancellationToken.None);

        Assert.NotNull(bitmap);
        Assert.True(bitmap.IsFrozen);
        Assert.Equal(384, bitmap.PixelHeight);
        Assert.InRange(bitmap.PixelWidth, 19, 20);
        using FileStream exclusive = File.Open(file.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    [Fact]
    public async Task LoadAsync_ForgottenFileWithStaleMetadata_ReturnsNoBitmapAndKeepsOriginal()
    {
        using var context = new ThumbnailContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: true);
        context.Service.Catalog.ForgetFile(file.Id);

        BitmapSource? bitmap = await DesktopFolderThumbnailLoader.LoadAsync(context.Service, file, CancellationToken.None);

        Assert.Null(bitmap);
        Assert.True(File.Exists(file.Path));
    }

    [Fact]
    public async Task LoadAsync_ReadPermissionRevokedAfterRowCreation_ReturnsNoBitmap()
    {
        using var context = new ThumbnailContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: true);
        context.Service.Catalog.SetContentReadGranted(file.Id, false);

        Assert.Null(await DesktopFolderThumbnailLoader.LoadAsync(context.Service, file, CancellationToken.None));
    }

    [Fact]
    public async Task LoadAsync_CorruptPng_ReturnsNoBitmap()
    {
        using var context = new ThumbnailContext();
        ManagedFile file = CreateImage(context, 30, 40, grantPermission: true);
        File.WriteAllText(file.Path, "这是隔离测试中的损坏图片。");

        Assert.Null(await DesktopFolderThumbnailLoader.LoadAsync(context.Service, file, CancellationToken.None));
    }

    private ManagedFile CreateImage(ThumbnailContext context, int width, int height, bool grantPermission)
    {
        string path = Path.Combine(context.Directory, "隔离缩略图.png");
        host.Run(() =>
        {
            int stride = width * 4;
            byte[] pixelArray = new byte[stride * height];
            for (int index = 0; index < pixelArray.Length; index += 4)
            {
                pixelArray[index] = 70;
                pixelArray[index + 1] = 120;
                pixelArray[index + 2] = 220;
                pixelArray[index + 3] = 255;
            }
            BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixelArray, stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(path);
            encoder.Save(stream);
        });
        ManagedFile file = context.Service.Catalog.RegisterFile(path);
        if (grantPermission) context.Service.Catalog.SetContentReadGranted(file.Id, true);
        return context.Service.Catalog.FindFile(file.Id, includeContent: false)!;
    }

    private sealed class ThumbnailContext : IDisposable
    {
        internal string Directory { get; } = Path.Combine(Path.GetTempPath(), "TuantuanDesktopThumbnailTests", Guid.NewGuid().ToString("N"));
        internal FileAssistantService Service { get; }

        internal ThumbnailContext()
        {
            System.IO.Directory.CreateDirectory(Directory);
            var store = new DataStore(Path.Combine(Directory, "state"));
            store.Initialize();
            Service = new FileAssistantService(store);
        }

        public void Dispose()
        {
            Service.Dispose();
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
