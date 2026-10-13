using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Desktop;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>银龙原始 PNG 与真实桌宠控件的离屏预览；不显示窗口，不裁切或改写素材像素。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SilverDragonVisualTests(HiddenWpfHost host)
{
    [Fact]
    public void ManifestPoses_LoadAllTransparentPngs_AndRenderPagedOverviewAndKeyframeStrips()
    {
        WithCatalog(catalog =>
        {
            PetAppearance appearance = catalog.Resolve(PetAppearanceCatalog.SilverDragonId);
            Assert.Equal(PetAppearanceCatalog.SilverDragonId, appearance.Id);
            Assert.Equal("银龙", appearance.Name);
            PreviewManifest manifest = ReadPreviewManifest(appearance.AssetDirectory);
            Assert.Equal(appearance.States, manifest.States.Select(state => state.Name));
            string[] framePathArray = Directory.GetFiles(appearance.AssetDirectory, "*.png")
                .Concat(manifest.States.SelectMany(state => state.Frames).Select(frame => ResolveFramePath(appearance.AssetDirectory, frame.File)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Assert.NotEmpty(framePathArray);
            var sourceDictionary = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in framePathArray)
            {
                BitmapSource source = ReadNativePng(path);
                Assert.Equal(manifest.Width, source.PixelWidth);
                Assert.Equal(manifest.Height, source.PixelHeight);
                AssertTransparentContent(source, path);
                sourceDictionary.Add(path, source);
            }
            PreviewState idle = Assert.Single(manifest.States, state => state.Name == "idle");
            PreviewState[][] pages = manifest.States.Chunk(12).ToArray();
            for (int pageIndex = 0; pageIndex < pages.Length; pageIndex++)
            {
                var tiles = new List<(BitmapSource Source, string Caption, string Detail)>();
                foreach (PreviewState state in pages[pageIndex])
                {
                    PreviewFrame representative = SelectRepresentativeFrame(state, idle.Frames[0].File);
                    BitmapSource source = sourceDictionary[ResolveFramePath(appearance.AssetDirectory, representative.File)];
                    tiles.Add((source, state.Label, state.Name + " · " + representative.File));
                }
                string filename = pageIndex == 0 ? "contact-sheet.png" : $"contact-sheet-{pageIndex + 1:00}.png";
                RenderPoseGrid(tiles, 4, 160, $"银龙 · 动作总览 {pageIndex + 1}/{pages.Length}",
                    $"离屏样例 · {manifest.States.Length} 个清单动作 · 各动作代表帧", filename);
            }

            PreviewState[] motionStateArray = manifest.States.Where(state => state.Name is not "idle" and not "blink"
                && state.Frames.Select(frame => frame.File).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()).ToArray();
            Assert.NotEmpty(motionStateArray);
            foreach (PreviewState state in motionStateArray)
            {
                var tiles = state.Frames.Select((frame, index) =>
                    (Source: sourceDictionary[ResolveFramePath(appearance.AssetDirectory, frame.File)],
                        Caption: $"{index + 1:00} · {frame.DurationMs} ms", Detail: frame.File)).ToArray();
                string safeName = string.Concat(state.Name.Select(character => char.IsLetterOrDigit(character) || character == '-' ? character : '_'));
                RenderPoseGrid(tiles, Math.Min(4, tiles.Length), 180, $"银龙 · {state.Label} · 关键帧",
                    "静态离屏样例 · 按清单顺序从左到右、从上到下，保留重复帧", $"motion-{safeName}.png");
            }
        });
    }

    [Theory]
    [InlineData("jump", "jump-air.png")]
    [InlineData("sit", "sit.png")]
    public void RepresentativeFrame_UsesActionPoseInsteadOfLongerIdleOrCrouchTransition(string stateName, string expectedFile)
    {
        var state = new PreviewState(stateName, stateName,
        [
            new("idle.png", 10000), new("crouch.png", 1200), new(expectedFile, 140),
            new("crouch.png", 1200), new("idle.png", 10000)
        ]);
        Assert.Equal(expectedFile, SelectRepresentativeFrame(state, "idle.png").File);
    }
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void PetWindow_SilverDragonAt140And200Dip_PreservesThemeAndFitsWholeAsset(string skinId)
    {
        WithCatalog(catalog =>
        {
            PetAppearance appearance = catalog.Resolve(PetAppearanceCatalog.SilverDragonId);
            PreviewManifest manifest = ReadPreviewManifest(appearance.AssetDirectory);
            PreviewState idle = Assert.Single(manifest.States, state => state.Name == "idle");
            Application application = Application.Current;
            string previousSelected = SystemSkin.GetSelectedId(application);
            string previousEffective = SystemSkin.GetEffectiveId(application);
            SystemSkin.Apply(application, skinId);
            var windowList = new List<PetWindow>();
            var detachedContentList = new List<(PetWindow Window, Border Frame, FrameworkElement Content, Image Character)>();
            try
            {
                bool isDark = skinId == SystemSkin.DarkId;
                var columns = new Grid();
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
                int index = 0;
                foreach (double size in new[] { 140.0, 200.0 })
                {
                    var settings = new AppSettings
                    {
                        PetAppearanceId = PetAppearanceCatalog.SilverDragonId, SystemSkinId = skinId,
                        PetSize = size, HasAnimation = false
                    };
                    var pet = new PetWindow(settings,
                        () => throw new InvalidOperationException("离屏预览不得打开轮盘。"),
                        (_, _) => throw new InvalidOperationException("离屏预览不得保存桌面位置。"),
                        new ContextMenu(), catalog);
                    pet.SetSuspended(true);
                    windowList.Add(pet);
                    Assert.Equal(PetAppearanceCatalog.SilverDragonId, pet.AppearanceId);
                    Assert.True(pet.HasCharacterAsset);
                    Assert.Equal(size, pet.Width);
                    Assert.Equal(size, pet.Height);
                    FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(pet.Content);
                    Image character = Assert.Single(Descendants(content).OfType<Image>(), image => image.Source is BitmapImage);
                    BitmapImage source = Assert.IsType<BitmapImage>(character.Source);
                    Assert.Equal(ResolveFramePath(appearance.AssetDirectory, idle.Frames[0].File),
                        Path.GetFullPath(source.UriSource.LocalPath), ignoreCase: true);
                    Assert.Equal((double)manifest.Width / manifest.Height, (double)source.PixelWidth / source.PixelHeight, 3);
                    Assert.True(source.PixelWidth > 0);
                    Assert.Equal(Int32Rect.Empty, source.SourceRect);
                    Assert.Equal(Stretch.Uniform, character.Stretch);
                    Assert.Null(character.Clip);
                    pet.Content = null;
                    var petFrame = new Border
                    {
                        Width = size, Height = size, Child = content, Background = Brushes.Transparent,
                        Resources = pet.Resources, HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center, UseLayoutRounding = true, SnapsToDevicePixels = true
                    };
                    detachedContentList.Add((pet, petFrame, content, character));
                    var cell = new Grid { Height = 250 };
                    cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
                    cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(216) });
                    cell.Children.Add(CreateCaption($"{size:0} DIP", 12, isDark, new Thickness(0)));
                    Grid.SetRow(petFrame, 1);
                    cell.Children.Add(petFrame);
                    Grid.SetColumn(cell, index++);
                    columns.Children.Add(cell);
                }
                var body = new StackPanel();
                body.Children.Add(CreateCaption($"银龙 · {(isDark ? "深色" : "浅色")}桌面背景", 18, isDark, new Thickness(0, 0, 0, 6)));
                body.Children.Add(CreateCaption("离屏样例 · 实际 PetWindow 内容，保留原图比例", 11, isDark, new Thickness(0, 0, 0, 12)));
                body.Children.Add(columns);
                body.Children.Add(CreateCaption("仅验证控件布局与资源加载，非桌面交互证据", 10, isDark, new Thickness(0, 10, 0, 0)));
                RenderPreview(CreatePreviewFrame(body, isDark), $"pet-{skinId}.png");
                foreach ((PetWindow pet, Border frame, FrameworkElement content, Image character) in detachedContentList)
                {
                    Assert.Equal(pet.Width, frame.ActualWidth);
                    Assert.Equal(pet.Height, frame.ActualHeight);
                    Rect contentBounds = character.TransformToAncestor(frame).TransformBounds(new Rect(character.RenderSize));
                    Assert.True(new Rect(frame.RenderSize).Contains(contentBounds), "桌宠窗口必须容纳完整角色图像。");
                    Assert.True(character.ActualWidth > 0 && character.ActualHeight > 0);
                    Assert.Equal(pet.Width, content.ActualWidth);
                    Assert.Equal(pet.Height, content.ActualHeight);
                }
                Assert.Equal(skinId, SystemSkin.GetSelectedId(application));
                Assert.Equal(skinId, SystemSkin.GetEffectiveId(application));
                Assert.All(windowList, pet =>
                {
                    Assert.False(pet.IsVisible);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
                });
            }
            finally
            {
                foreach (var (pet, frame, content, _) in detachedContentList)
                {
                    frame.Child = null;
                    pet.Content = content;
                }
                foreach (PetWindow pet in windowList) pet.Close();
                SystemSkin.Apply(application, previousSelected, previousEffective == SystemSkin.LightId);
            }
        });
    }

    private static PreviewManifest ReadPreviewManifest(string assetDirectory)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(assetDirectory, "manifest.json")));
        JsonElement canvas = document.RootElement.GetProperty("canvas");
        int width = canvas.GetProperty("width").GetInt32();
        int height = canvas.GetProperty("height").GetInt32();
        Assert.InRange(width, 1, 4096);
        Assert.InRange(height, 1, 4096);
        var stateList = new List<PreviewState>();
        foreach (JsonProperty state in document.RootElement.GetProperty("states").EnumerateObject())
        {
            string label = state.Value.TryGetProperty("label", out JsonElement caption) ? caption.GetString() ?? state.Name : state.Name;
            PreviewFrame[] frames = state.Value.GetProperty("frames").EnumerateArray().Select(frame =>
                new PreviewFrame(frame.GetProperty("file").GetString() ?? "", frame.GetProperty("durationMs").GetInt32())).ToArray();
            Assert.NotEmpty(frames);
            Assert.All(frames, frame =>
            {
                Assert.False(string.IsNullOrWhiteSpace(frame.File));
                Assert.True(frame.DurationMs > 0);
            });
            stateList.Add(new PreviewState(state.Name, label, frames));
        }
        Assert.NotEmpty(stateList);
        return new PreviewManifest(width, height, stateList.ToArray());
    }

    private static PreviewFrame SelectRepresentativeFrame(PreviewState state, string idleFile)
    {
        PreviewFrame[] namedFrames = state.Frames.Where(frame =>
        {
            string stem = Path.GetFileNameWithoutExtension(frame.File);
            return stem.Equals(state.Name, StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith(state.Name + "-", StringComparison.OrdinalIgnoreCase);
        }).ToArray();
        if (namedFrames.Length > 0) return namedFrames.OrderByDescending(frame => frame.DurationMs).First();
        PreviewFrame[] activeFrames = state.Frames.Where(frame => !frame.File.Equals(idleFile, StringComparison.OrdinalIgnoreCase)).ToArray();
        return (activeFrames.Length > 0 ? activeFrames : state.Frames).OrderByDescending(frame => frame.DurationMs).First();
    }

    private static string ResolveFramePath(string assetDirectory, string file)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetDirectory)) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(assetDirectory, file));
        Assert.True(path.StartsWith(root, StringComparison.OrdinalIgnoreCase), "帧必须位于该形象的资源目录内。");
        Assert.Equal(".png", Path.GetExtension(path), ignoreCase: true);
        return path;
    }

    private static void RenderPoseGrid(IReadOnlyList<(BitmapSource Source, string Caption, string Detail)> tiles,
        int columns, double imageSize, string title, string subtitle, string filename)
    {
        int rows = (int)Math.Ceiling((double)tiles.Count / columns);
        var poses = new UniformGrid
        {
            Columns = columns, Rows = rows, Width = columns * (imageSize + 32), Height = rows * (imageSize + 72)
        };
        var imageList = new List<Image>();
        foreach ((BitmapSource source, string caption, string detail) in tiles)
        {
            var image = new Image
            {
                Source = source, Width = imageSize, Height = imageSize, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            imageList.Add(image);
            var panel = new StackPanel();
            panel.Children.Add(image);
            panel.Children.Add(new TextBlock
            {
                Text = caption, ToolTip = caption, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 11, Height = 18,
                Margin = new Thickness(0, 4, 0, 0), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromRgb(59, 71, 86))
            });
            panel.Children.Add(new TextBlock
            {
                Text = detail, ToolTip = detail, FontFamily = new FontFamily("Segoe UI"), FontSize = 9, Height = 16,
                Margin = new Thickness(0, 2, 0, 0), TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromRgb(96, 108, 124))
            });
            poses.Children.Add(new Border
            {
                Margin = new Thickness(5), Padding = new Thickness(8), CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromRgb(236, 242, 249)), Child = panel
            });
        }
        var body = new StackPanel();
        body.Children.Add(CreateCaption(title, 19, false, new Thickness(5, 0, 5, 5)));
        body.Children.Add(CreateCaption(subtitle, 11, false, new Thickness(5, 0, 5, 12)));
        body.Children.Add(poses);
        body.Children.Add(CreateCaption("通过 WPF 完整显示原始素材 · 非桌面交互或连续动画验收证据", 10, false, new Thickness(5, 12, 5, 0)));
        RenderPreview(CreatePreviewFrame(body, false), filename);
        foreach (Image image in imageList)
        {
            Border tile = Assert.IsType<Border>(Assert.IsType<StackPanel>(image.Parent).Parent);
            Rect bounds = image.TransformToAncestor(tile).TransformBounds(new Rect(image.RenderSize));
            Assert.True(new Rect(tile.RenderSize).Contains(bounds), "完整素材应位于姿态预览区域内。");
            Assert.Equal(Stretch.Uniform, image.Stretch);
            Assert.Null(image.Clip);
            Assert.InRange(image.ActualWidth, imageSize - 0.5, imageSize + 0.5);
            Assert.InRange(image.ActualHeight, imageSize - 0.5, imageSize + 0.5);
        }
    }

    private static BitmapSource ReadNativePng(string path)
    {
        using FileStream stream = File.OpenRead(path);
        BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.IsType<PngBitmapDecoder>(decoder);
        BitmapFrame frame = Assert.Single(decoder.Frames);
        frame.Freeze();
        return frame;
    }

    private static void AssertTransparentContent(BitmapSource bitmap, string assetPath)
    {
        Assert.Contains(bitmap.Format, new[] { PixelFormats.Bgra32, PixelFormats.Pbgra32 });
        int stride = checked(bitmap.PixelWidth * 4);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        bool hasTransparent = false;
        bool hasVisible = false;
        for (int offset = 3; offset < pixels.Length; offset += 4)
        {
            hasTransparent |= pixels[offset] == 0;
            hasVisible |= pixels[offset] > 0;
            if (hasTransparent && hasVisible) break;
        }
        Assert.True(hasTransparent && hasVisible, $"{assetPath}：素材必须同时包含全透明背景与可见角色。");
        // 原始 8 位 alpha 的角点允许至多 1/255 量化残留；不接受更高的不透明背景。
        foreach ((string corner, int offset) in new[]
        {
            ("左上", 3), ("右上", (bitmap.PixelWidth - 1) * 4 + 3),
            ("左下", (bitmap.PixelHeight - 1) * stride + 3), ("右下", pixels.Length - 1)
        })
        {
            byte alpha = pixels[offset];
            Assert.True(alpha <= 1, $"{assetPath}：{corner}角 alpha={alpha}，只允许 0 或 1 的透明量化残留。");
        }
    }

    private static TextBlock CreateCaption(string text, double fontSize, bool isDark, Thickness margin) => new()
    {
        Text = text, FontSize = fontSize, FontFamily = new FontFamily("Microsoft YaHei UI"), Margin = margin,
        Foreground = new SolidColorBrush(isDark ? Color.FromRgb(218, 226, 238) : Color.FromRgb(58, 73, 91))
    };

    private static Border CreatePreviewFrame(FrameworkElement body, bool isDark) => new()
    {
        Padding = new Thickness(16), Child = body, UseLayoutRounding = true, SnapsToDevicePixels = true,
        Background = new SolidColorBrush(isDark ? Color.FromRgb(30, 36, 47) : Color.FromRgb(245, 248, 252))
    };

    private static void RenderPreview(FrameworkElement output, string filename)
    {
        output.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        output.Arrange(new Rect(output.DesiredSize));
        output.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string directory = Path.Combine(FindWorkspaceRoot(), "artifacts", "silver-dragon-previews");
        Directory.CreateDirectory(directory);
        using FileStream stream = File.Create(Path.Combine(directory, filename));
        encoder.Save(stream);
    }

    private void WithCatalog(Action<PetAppearanceCatalog> verify)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.SilverDragon.Visual-").FullName;
        try { host.Run(() => verify(new PetAppearanceCatalog(directory))); }
        finally
        {
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, Path.GetFullPath(directory));
            Assert.StartsWith("Tuantuan.SilverDragon.Visual-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到工作目录，银龙预览未写入其他位置。");
    }

    private sealed record PreviewFrame(string File, int DurationMs);
    private sealed record PreviewState(string Name, string Label, PreviewFrame[] Frames);
    private sealed record PreviewManifest(int Width, int Height, PreviewState[] States);
}
