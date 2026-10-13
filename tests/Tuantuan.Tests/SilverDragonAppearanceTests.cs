using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证银龙内置资源与显式形象切换，始终使用隔离数据及隐藏窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SilverDragonAppearanceTests(HiddenWpfHost host)
{
    [Fact]
    public void PlayClickExpression_RealSilverDragonInstance_SelectsAllSeventeenCandidatesAndPlaysWithoutRepeating()
    {
        RunWithDirectory(directory =>
        {
            var catalog = new PetAppearanceCatalog(directory);
            PetAppearance appearance = catalog.Resolve(PetAppearanceCatalog.SilverDragonId);
            Assert.Equal(PetAppearanceCatalog.SilverDragonId, appearance.Id);
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(appearance.AssetDirectory, "manifest.json")));
            Dictionary<string, PetAnimator.PetAnimation> animationDictionary = JsonSerializer.Deserialize<Dictionary<string, PetAnimator.PetAnimation>>(
                manifest.RootElement.GetProperty("states").GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            string[] expectedCandidateArray =
            [
                "blink", "happy", "confused", "surprised", "angry", "sad", "thinking", "drowsy", "shy", "talking",
                "sit", "lying", "stretch", "wave", "turn", "walk", "jump"
            ];
            var pet = new PetWindow(new AppSettings { PetAppearanceId = appearance.Id, HasAnimation = false },
                () => { }, (_, _) => { }, new ContextMenu(), catalog);
            try
            {
                Assert.All(expectedCandidateArray, state => Assert.Contains(state, pet.AnimationStates));
                PetAnimator animator = ReadPrivateField<PetAnimator>(pet, "_animator");
                Image character = ReadPrivateField<Image>(pet, "_character");
                // 只让已有动画器刷新隐藏 Image；不改变窗口可见性、不建立 HWND 或发送输入。
                animator.SetActivity(true, false);
                string? previousState = null;
                void ClickAndAssert(string expectedState, int candidateIndex)
                {
                    var random = new FixedClickRandom(candidateIndex, previousState is null ? 17 : 16);
                    pet.PlayClickExpression(random);

                    Assert.Equal(1, random.Calls);
                    Assert.Equal(expectedState, ReadPrivateField<string>(pet, "_lastClickExpression"));
                    Assert.Equal(expectedState, ReadPrivateField<string>(animator, "_state"));
                    Assert.Equal(PetAnimator.PreviewPriority, ReadPrivateField<int>(animator, "_priority"));
                    Assert.Equal(TimeSpan.FromSeconds(2), ReadPrivateField<TimeSpan>(animator, "_stateDuration"));
                    Assert.NotEqual(previousState, expectedState);
                    BitmapImage bitmap = Assert.IsType<BitmapImage>(character.Source);
                    Assert.Equal(Path.GetFullPath(Path.Combine(appearance.AssetDirectory, animationDictionary[expectedState].Frames[0].File)),
                        bitmap.UriSource.LocalPath);
                    previousState = expectedState;
                }

                // 首次有17个候选，此后必须排除刚播放的一个；遗漏形象ID会在第一次的候选数量断言失败。
                for (int index = 0; index < expectedCandidateArray.Length; index++)
                    ClickAndAssert(expectedCandidateArray[index], index == 0 ? 0 : index - 1);
                ClickAndAssert("blink", 0);
                ClickAndAssert("happy", 0);
                ClickAndAssert("blink", 0);

                Assert.False(pet.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
            }
            finally { pet.Close(); }
        });
    }

    [Fact]
    public void Manifest_IdleLoopAndFunctionalStates_UsesVariedPosesAndRealBlinkWithinBoundedCycle()
    {
        string assetDirectory = Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", "SilverDragon");
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(assetDirectory, "manifest.json")));
        Dictionary<string, PetAnimator.PetAnimation> animationDictionary = JsonSerializer.Deserialize<Dictionary<string, PetAnimator.PetAnimation>>(
            manifest.RootElement.GetProperty("states").GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        foreach (string requiredState in new[]
        {
            "idle", "blink", "happy", "thinking", "reminder", "hold-note", "hold-book", "hold-list", "error", "sleep",
            "shy", "talking", "sit", "lying", "stretch", "wave", "turn", "walk", "jump", "angry", "sad"
        })
            Assert.Contains(requiredState, animationDictionary.Keys);

        PetAnimator.PetAnimation idle = animationDictionary["idle"];
        Assert.True(idle.Loop);
        int cycleMilliseconds = idle.Frames.Sum(frame => frame.DurationMs);
        Assert.InRange(cycleMilliseconds, 45000, 120000);
        Assert.All(idle.Frames, frame => Assert.InRange(frame.DurationMs, 80, 10000));
        Assert.Contains(idle.Frames, frame => frame.File == "blink.png");
        string[] idlePoseFileArray = idle.Frames.Select(frame => frame.File)
            .Where(file => file is not ("idle.png" or "blink.png")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.True(idlePoseFileArray.Length >= 2, "待机循环应展示至少两种额外姿态，不只重复站立和眨眼。");
        var poseHashSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (string frameFile in idlePoseFileArray.Append("idle.png").Append("blink.png"))
        {
            using FileStream frameStream = File.OpenRead(Path.Combine(assetDirectory, frameFile));
            poseHashSet.Add(Convert.ToHexString(SHA256.HashData(frameStream)));
        }
        Assert.True(poseHashSet.Count >= 4, "待机与眨眼以外应使用真实不同的姿态图片。");
        Assert.Equal(0, PetAnimator.SelectFrame(idle, TimeSpan.FromMilliseconds(cycleMilliseconds)).Index);

        PetAnimator.PetAnimation blink = animationDictionary["blink"];
        Assert.False(blink.Loop);
        Assert.Equal("blink.png", blink.Frames[PetAnimator.SelectFrame(blink, TimeSpan.FromMilliseconds(80)).Index].File);
        Assert.Equal("idle.png", blink.Frames[PetAnimator.SelectFrame(blink, TimeSpan.FromMilliseconds(220)).Index].File);
        using FileStream idleStream = File.OpenRead(Path.Combine(assetDirectory, "idle.png"));
        using FileStream blinkStream = File.OpenRead(Path.Combine(assetDirectory, "blink.png"));
        byte[] idleHash = SHA256.HashData(idleStream);
        byte[] blinkHash = SHA256.HashData(blinkStream);
        Assert.False(idleHash.AsSpan().SequenceEqual(blinkHash), "眨眼应使用独立生成的闭眼帧，而非复制待机图片。");
    }

    [Fact]
    public void LoadBuiltInAppearance_SilverDragon_RegistersAfterExistingPetsAndLoadsDeclaredFrames()
    {
        RunWithDirectory(directory =>
        {
            var catalog = new PetAppearanceCatalog(directory);
            Assert.Equal(new[] { PetAppearanceCatalog.DefaultId, PetAppearanceCatalog.BlueFatFishId, PetAppearanceCatalog.SilverDragonId },
                catalog.List().Take(3).Select(appearance => appearance.Id));
            PetAppearance silverDragon = catalog.Resolve(PetAppearanceCatalog.SilverDragonId);
            Assert.Equal(PetAppearanceCatalog.SilverDragonId, silverDragon.Id);
            Assert.Equal("银龙", silverDragon.Name);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", "SilverDragon"), silverDragon.AssetDirectory);
            Assert.Equal(PetAppearanceCatalog.DefaultId, new AppSettings().PetAppearanceId);
            Assert.False(Directory.Exists(Path.Combine(directory, "PetAppearances")));
            catalog.ValidateAppearance(silverDragon.Id);

            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(silverDragon.AssetDirectory, "manifest.json")));
            Dictionary<string, PetAnimator.PetAnimation> animationDictionary = JsonSerializer.Deserialize<Dictionary<string, PetAnimator.PetAnimation>>(
                manifest.RootElement.GetProperty("states").GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            Assert.Contains("idle", animationDictionary.Keys);
            Assert.Equal(animationDictionary.Keys, silverDragon.States);
            Assert.Equal(Path.Combine(silverDragon.AssetDirectory, animationDictionary["idle"].Frames[0].File), silverDragon.PreviewPath);
            var image = new Image();
            using var animator = new PetAnimator(image, silverDragon.AssetDirectory);
            animator.SetActivity(true, false);
            foreach ((string state, PetAnimator.PetAnimation animation) in animationDictionary)
            {
                Assert.NotEmpty(animation.Frames);
                Assert.All(animation.Frames, frame => Assert.InRange(frame.DurationMs, 80, 10000));
                animator.PlayState(state, PetAnimator.DragPriority);
                BitmapImage bitmap = Assert.IsType<BitmapImage>(image.Source);
                Assert.Equal(Path.GetFullPath(Path.Combine(silverDragon.AssetDirectory, animation.Frames[0].File)), bitmap.UriSource.LocalPath);
                foreach (string frameFile in animation.Frames.Select(frame => frame.File).Distinct(StringComparer.OrdinalIgnoreCase))
                    Assert.True(File.Exists(Path.Combine(silverDragon.AssetDirectory, frameFile)), $"银龙状态 {state} 缺少声明帧。");
            }

            using FileStream previewStream = File.OpenRead(silverDragon.PreviewPath);
            var decoder = new PngBitmapDecoder(previewStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var preview = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
            int stride = checked(preview.PixelWidth * 4);
            byte[] pixelArray = new byte[checked(stride * preview.PixelHeight)];
            preview.CopyPixels(pixelArray, stride, 0);
            bool hasTransparentPixel = false;
            bool hasVisiblePixel = false;
            for (int index = 3; index < pixelArray.Length; index += 4)
            {
                hasTransparentPixel |= pixelArray[index] == 0;
                hasVisiblePixel |= pixelArray[index] > 0;
            }
            Assert.True(hasTransparentPixel, "银龙预览应包含真正透明的背景。");
            Assert.True(hasVisiblePixel, "银龙预览不能是全透明图片。");
        });
    }

    [Theory]
    [InlineData(PetAppearanceCatalog.DefaultId)]
    [InlineData(PetAppearanceCatalog.BlueFatFishId)]
    public void ApplySettings_SilverDragon_RequiresExplicitSelectionAndPreservesSavedContent(string originalAppearanceId)
    {
        RunWithDirectory(directory =>
        {
            var store = new DataStore(directory);
            store.Initialize();
            var note = new Note { Title = "保留备忘", Body = "切换到银龙后仍保留的正文。" };
            store.SaveNote(note);
            var originalSettings = new AppSettings
            {
                PetAppearanceId = originalAppearanceId, SystemSkinId = "dark", HasAnimation = false,
                PetSize = 130, PetX = 71, PetY = 91
            };
            store.SetSetting("desktop", originalSettings);
            var catalog = new PetAppearanceCatalog(directory);
            PetAppearance silverDragon = catalog.Resolve(PetAppearanceCatalog.SilverDragonId);
            Assert.Equal(PetAppearanceCatalog.SilverDragonId, silverDragon.Id);
            Assert.Equal(originalSettings, store.GetSetting("desktop", new AppSettings()));
            var pet = new PetWindow(originalSettings, () => { }, (_, _) => { }, new ContextMenu(), catalog);
            var card = new NotesWindow(store);
            try
            {
                Assert.Equal(originalAppearanceId, pet.AppearanceId);
                Image decoration = Assert.Single(Descendants(card).OfType<Image>(), image => image.Name == "CardPetDecoration");
                ImageSource? originalDecoration = decoration.Source;
                AppSettings selectedSettings = originalSettings with { PetAppearanceId = silverDragon.Id };

                pet.ApplySettings(selectedSettings);
                card.ApplyPetAppearance(silverDragon);

                Assert.Equal(PetAppearanceCatalog.SilverDragonId, pet.AppearanceId);
                Assert.Contains("单击随机动作与表情", Assert.IsType<string>(pet.ToolTip));
                Assert.True(pet.HasCharacterAsset);
                Assert.Equal(silverDragon.States, pet.AnimationStates);
                Assert.Equal(130, pet.Width);
                Assert.NotSame(originalDecoration, decoration.Source);
                Assert.IsAssignableFrom<BitmapSource>(decoration.Source);
                Assert.Equal(originalSettings, store.GetSetting("desktop", new AppSettings()));
                Assert.Equal(note.Body, Assert.Single(store.LoadNotes()).Body);
                Assert.All(new Window[] { pet, card }, window =>
                {
                    Assert.False(window.IsVisible);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                });

                store.SetSetting("desktop", selectedSettings);
                var reopened = new DataStore(directory);
                reopened.Initialize();
                Assert.Equal(selectedSettings, reopened.GetSetting("desktop", new AppSettings()));
                Assert.Equal(silverDragon.Id, new PetAppearanceCatalog(directory).Resolve(selectedSettings.PetAppearanceId).Id);
                pet.ApplySettings(originalSettings);
                Assert.Equal(originalAppearanceId, pet.AppearanceId);
                Assert.Contains("单击随机表情", Assert.IsType<string>(pet.ToolTip));
            }
            finally { pet.Close(); card.Close(); }
        });
    }

    [Fact]
    public void SettingsWindow_NewSilverDragonActions_ShowsChineseLabelsAndPreviewsSelectedState()
    {
        RunWithDirectory(directory =>
        {
            var store = new DataStore(directory);
            store.Initialize();
            var catalog = new PetAppearanceCatalog(directory);
            var settings = new AppSettings { PetAppearanceId = PetAppearanceCatalog.SilverDragonId };
            var playedStateList = new List<string>();
            int saveCount = 0;
            using var client = new AiClient();
            var window = new SettingsWindow(store, () => settings, _ => saveCount++,
                _ => throw new InvalidOperationException("动作预览测试不得播放声音。"), playedStateList.Add,
                ["shy", "stretch", "wave", "walk"], _ => throw new InvalidOperationException("动作预览测试不得恢复备份。"),
                [], _ => throw new InvalidOperationException("动作预览测试不得播放符号。"), client,
                getWindowsVoices: () => [], appearanceCatalog: catalog);
            try
            {
                ComboBox actions = Assert.Single(Descendants(window).OfType<ComboBox>(),
                    picker => picker.Items.OfType<KeyValuePair<string, string>>().Any(item => item.Key == "shy"));
                DockPanel previewRow = Assert.IsType<DockPanel>(actions.Parent);
                Button preview = Assert.Single(previewRow.Children.OfType<Button>(), button => Equals(button.Content, "预览"));
                foreach ((string key, string label) in new[]
                {
                    ("shy", "害羞"), ("stretch", "伸个懒腰"), ("wave", "挥手招呼"), ("walk", "轻步走动")
                })
                {
                    KeyValuePair<string, string> entry = Assert.Single(actions.Items.OfType<KeyValuePair<string, string>>(), item => item.Key == key);
                    Assert.Equal(label, entry.Value);
                    actions.SelectedValue = key;
                    preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Assert.Equal(new[] { "shy", "stretch", "wave", "walk" }, playedStateList);
                Assert.Equal(0, saveCount);
                Assert.False(window.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("missing-manifest")]
    [InlineData("invalid-manifest")]
    [InlineData("missing-frame")]
    [InlineData("corrupt-frame")]
    [InlineData("outside-frame")]
    public void LoadBuiltInAppearance_UnavailableSilverDragon_FallsBackWithoutAffectingDefault(string fault)
    {
        RunWithDirectory(directory =>
        {
            string assetDirectory = Directory.CreateDirectory(Path.Combine(directory, "isolated-assets")).FullName;
            WriteTinyPng(Path.Combine(assetDirectory, "idle.png"));
            WriteManifest(assetDirectory, "idle.png");
            string silverDirectory = Directory.CreateDirectory(Path.Combine(assetDirectory, "SilverDragon")).FullName;
            switch (fault)
            {
                case "invalid-manifest":
                    File.WriteAllText(Path.Combine(silverDirectory, "manifest.json"), "{}");
                    break;
                case "missing-frame":
                    WriteManifest(silverDirectory, "missing.png");
                    break;
                case "corrupt-frame":
                    WriteManifest(silverDirectory, "idle.png");
                    File.WriteAllText(Path.Combine(silverDirectory, "idle.png"), "invalid PNG");
                    break;
                case "outside-frame":
                    WriteManifest(silverDirectory, "../idle.png");
                    break;
            }
            var catalog = new PetAppearanceCatalog(directory, assetDirectory);
            Assert.Equal(PetAppearanceCatalog.DefaultId, Assert.Single(catalog.List()).Id);
            Assert.Equal(PetAppearanceCatalog.DefaultId, catalog.Resolve(PetAppearanceCatalog.SilverDragonId).Id);
            var pet = new PetWindow(new AppSettings { PetAppearanceId = PetAppearanceCatalog.SilverDragonId },
                () => { }, (_, _) => { }, new ContextMenu(), catalog);
            try
            {
                Assert.Equal(PetAppearanceCatalog.DefaultId, pet.AppearanceId);
                Assert.True(pet.HasCharacterAsset);
                Assert.False(pet.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
            }
            finally { pet.Close(); }
        });
    }

    private static void WriteManifest(string directory, string frameFile) =>
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new
        {
            version = 1,
            character = "隔离测试",
            states = new Dictionary<string, object>
            {
                ["idle"] = new { frames = new[] { new { file = frameFile, durationMs = 4000 } }, loop = false }
            }
        }));

    private static void WriteTinyPng(string path)
    {
        byte[] pixelArray = [0, 0, 0, 0, 100, 100, 100, 255, 100, 100, 100, 255, 0, 0, 0, 0];
        BitmapSource bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, pixelArray, 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }

    private void RunWithDirectory(Action<string> action)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.SilverDragon.Tests-").FullName;
        try { host.Run(() => action(directory)); }
        finally
        {
            string fullPath = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(fullPath).StartsWith("Tuantuan.SilverDragon.Tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("隔离目录不在预期临时目录内，未执行清理。");
            Directory.Delete(fullPath, true);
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

    private static T ReadPrivateField<T>(object instance, string name) =>
        Assert.IsType<T>(instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance));

    private sealed class FixedClickRandom(int index, int expectedCandidateCount) : Random
    {
        internal int Calls { get; private set; }

        public override int Next(int maxValue)
        {
            Assert.Equal(expectedCandidateCount, maxValue);
            Assert.InRange(index, 0, maxValue - 1);
            Calls++;
            return index;
        }
    }
}
