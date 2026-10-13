using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Pet;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>在隔离目录和隐藏 WPF 控件中验证形象导入、失败回退及即时切换。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class PetAppearanceTests(HiddenWpfHost host)
{
    [Fact]
    public void SaveSettings_Restart_RestoresBothSkinIdsAndExistingSettings()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = catalog.Import(Path.Combine(sourceDirectory, "pet.png"));
            var store = new DataStore(dataDirectory);
            store.Initialize();
            var settings = new AppSettings
            {
                SystemSkinId = "dark", PetAppearanceId = appearance.Id,
                PetSize = 180, PetX = 71, PetY = 91, HasAnimation = false, IsMuted = true, HasPlayedWelcome = true
            };
            store.SetSetting("desktop", settings);

            var reopened = new DataStore(dataDirectory);
            reopened.Initialize();
            AppSettings restored = reopened.GetSetting("desktop", new AppSettings());
            Assert.Equal(settings, restored);
            Assert.Equal("dark", SystemSkin.NormalizeId(restored.SystemSkinId));
            var reopenedCatalog = new PetAppearanceCatalog(dataDirectory);
            Assert.Equal(appearance.Id, reopenedCatalog.Resolve(restored.PetAppearanceId).Id);
        });
    }

    [Fact]
    public void DeserializeSettings_LegacyJson_DefaultsBothSkinsAndPreservesExistingValues()
    {
        const string json = """
            { "PetSize": 180, "PetX": 71, "PetY": 91, "HasAnimation": false, "IsMuted": true, "HasPlayedWelcome": true }
            """;
        AppSettings restored = Assert.IsType<AppSettings>(JsonSerializer.Deserialize<AppSettings>(json));

        Assert.Equal("system", restored.SystemSkinId);
        Assert.Equal("default", restored.PetAppearanceId);
        Assert.Equal(new AppSettings
        {
            PetSize = 180, PetX = 71, PetY = 91, HasAnimation = false, IsMuted = true, HasPlayedWelcome = true
        }, restored);
    }

    [Fact]
    public void LoadBuiltInAppearance_BlueFatFish_RegistersWithoutImportAndLoadsEveryState()
    {
        RunWithAssets((_, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = Assert.Single(catalog.List(), candidate => candidate.Id == PetAppearanceCatalog.BlueFatFishId);
            Assert.Equal("蓝色大肥鱼", appearance.Name);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", "BlueFatFish"), appearance.AssetDirectory);
            Assert.Contains("idle", appearance.States);
            Assert.True(File.Exists(appearance.PreviewPath));
            Assert.False(Directory.Exists(Path.Combine(dataDirectory, "PetAppearances")));
            Assert.Equal(PetAppearanceCatalog.DefaultId, new AppSettings().PetAppearanceId);
            catalog.ValidateAppearance(appearance.Id);

            var image = new Image();
            using var animator = new PetAnimator(image, appearance.AssetDirectory);
            Assert.Equal(appearance.States, animator.States);
            foreach (string state in appearance.States)
            {
                animator.PlayState(state, PetAnimator.DragPriority);
                BitmapImage frame = Assert.IsType<BitmapImage>(image.Source);
                Assert.StartsWith(appearance.AssetDirectory + Path.DirectorySeparatorChar, frame.UriSource.LocalPath);
            }
        });
    }

    [Fact]
    public void ApplySettings_BlueFatFish_UpdatesPetAndCardAndRestoresSelectedAppearance()
    {
        RunWithAssets((_, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = catalog.Resolve(PetAppearanceCatalog.BlueFatFishId);
            Assert.Equal(PetAppearanceCatalog.BlueFatFishId, appearance.Id);
            var store = new DataStore(dataDirectory);
            store.Initialize();
            var originalSettings = new AppSettings { HasAnimation = false, PetSize = 130, SystemSkinId = "dark" };
            AppSettings selectedSettings = originalSettings with { PetAppearanceId = appearance.Id };
            var pet = new PetWindow(originalSettings, () => { }, (_, _) => { }, new ContextMenu(), catalog);
            var card = new NotesWindow(store);
            try
            {
                Image decoration = Assert.Single(Descendants(card).OfType<Image>(), image => image.Name == "CardPetDecoration");
                card.ApplyPetAppearance(catalog.Resolve(PetAppearanceCatalog.DefaultId));
                byte[] defaultPixelArray = ReadPixels(Assert.IsAssignableFrom<BitmapSource>(decoration.Source));

                pet.ApplySettings(selectedSettings);
                card.ApplyPetAppearance(appearance);

                Assert.Equal(appearance.Id, pet.AppearanceId);
                Assert.True(pet.HasCharacterAsset);
                Assert.Equal(appearance.States, pet.AnimationStates);
                Assert.False(defaultPixelArray.SequenceEqual(ReadPixels(Assert.IsAssignableFrom<BitmapSource>(decoration.Source))));
                Assert.Equal(130, pet.Width);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
                store.SetSetting("desktop", selectedSettings);
            }
            finally { pet.Close(); card.Close(); }

            var reopenedStore = new DataStore(dataDirectory);
            reopenedStore.Initialize();
            AppSettings restoredSettings = reopenedStore.GetSetting("desktop", new AppSettings());
            Assert.Equal(selectedSettings, restoredSettings);
            var reopenedCatalog = new PetAppearanceCatalog(dataDirectory);
            var restoredPet = new PetWindow(restoredSettings, () => { }, (_, _) => { }, new ContextMenu(), reopenedCatalog);
            try
            {
                Assert.Equal(PetAppearanceCatalog.BlueFatFishId, restoredPet.AppearanceId);
                Assert.True(restoredPet.HasCharacterAsset);
                restoredPet.ApplySettings(originalSettings);
                Assert.Equal(PetAppearanceCatalog.DefaultId, restoredPet.AppearanceId);
                Assert.True(restoredPet.HasCharacterAsset);
            }
            finally { restoredPet.Close(); }
        });
    }

    [Theory]
    [InlineData("missing-manifest")]
    [InlineData("invalid-manifest")]
    [InlineData("missing-frame")]
    [InlineData("corrupt-frame")]
    [InlineData("outside-frame")]
    public void LoadBuiltInAppearance_InvalidOptionalPack_KeepsDefaultPetAvailable(string fault)
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            File.Copy(Path.Combine(sourceDirectory, "pet.png"), Path.Combine(sourceDirectory, "idle.png"));
            WriteManifest(sourceDirectory, "idle.png", "idle.png");
            string fishDirectory = Directory.CreateDirectory(Path.Combine(sourceDirectory, "BlueFatFish")).FullName;
            switch (fault)
            {
                case "invalid-manifest":
                    File.WriteAllText(Path.Combine(fishDirectory, "manifest.json"), "{}");
                    break;
                case "missing-frame":
                    WriteManifest(fishDirectory, "missing.png", "missing.png");
                    break;
                case "corrupt-frame":
                    WriteManifest(fishDirectory, "idle.png", "idle.png");
                    File.WriteAllText(Path.Combine(fishDirectory, "idle.png"), "broken PNG");
                    break;
                case "outside-frame":
                    WriteManifest(fishDirectory, "../idle.png", "../idle.png");
                    break;
            }

            var catalog = new PetAppearanceCatalog(dataDirectory, sourceDirectory);
            Assert.Equal(PetAppearanceCatalog.DefaultId, Assert.Single(catalog.List()).Id);
            Assert.Equal(PetAppearanceCatalog.DefaultId, catalog.Resolve(PetAppearanceCatalog.BlueFatFishId).Id);
            var pet = new PetWindow(new AppSettings { PetAppearanceId = PetAppearanceCatalog.BlueFatFishId }, () => { }, (_, _) => { }, new ContextMenu(), catalog);
            try
            {
                Assert.Equal(PetAppearanceCatalog.DefaultId, pet.AppearanceId);
                Assert.True(pet.HasCharacterAsset);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
            }
            finally { pet.Close(); }
        });
    }

    [Fact]
    public void Import_StaticPng_CopiesIndependentlyAndRestoresAfterRestart()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            string sourcePath = Path.Combine(sourceDirectory, "pet.png");
            int existingAppearanceCount = catalog.List().Count;
            PetAppearance appearance = catalog.Import(sourcePath);
            Assert.Equal("pet", appearance.Name);
            Assert.Equal(new[] { "idle" }, appearance.States);
            Assert.NotEqual(sourcePath, appearance.PreviewPath);
            File.Delete(sourcePath);

            var reopened = new PetAppearanceCatalog(dataDirectory);
            PetAppearance restored = reopened.Resolve(appearance.Id);
            Assert.Equal(appearance.Id, restored.Id);
            Assert.True(File.Exists(restored.PreviewPath));
            Assert.Equal(existingAppearanceCount + 1, reopened.List().Count);
            Assert.Equal(PetAppearanceCatalog.DefaultId, reopened.Resolve("missing").Id);
            Assert.Equal(PetAppearanceCatalog.DefaultId, reopened.Resolve(null).Id);
        });
    }

    [Fact]
    public void Import_AnimationManifest_CopiesNestedFramesAndPreservesStates()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            Directory.CreateDirectory(Path.Combine(sourceDirectory, "frames"));
            File.Copy(Path.Combine(sourceDirectory, "pet.png"), Path.Combine(sourceDirectory, "frames", "happy.png"));
            WriteManifest(sourceDirectory, "pet.png", "frames/happy.png");
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = catalog.Import(Path.Combine(sourceDirectory, "manifest.json"));
            Assert.Equal("测试伙伴", appearance.Name);
            Assert.Equal(new[] { "idle", "happy" }, appearance.States);
            Assert.True(File.Exists(Path.Combine(appearance.AssetDirectory, "frames", "happy.png")));
            using var animator = new PetAnimator(new Image(), appearance.AssetDirectory);
            Assert.Equal(appearance.States, animator.States);
        });
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("missing.png")]
    [InlineData("pet.xaml")]
    [InlineData("C:/outside.png")]
    public void Import_InvalidManifestFrame_RejectsWithoutRegisteringAppearance(string invalidFrame)
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            WriteManifest(sourceDirectory, "pet.png", invalidFrame);
            var catalog = new PetAppearanceCatalog(dataDirectory);
            string[] existingIdArray = catalog.List().Select(appearance => appearance.Id).ToArray();
            Assert.ThrowsAny<Exception>(() => catalog.Import(Path.Combine(sourceDirectory, "manifest.json")));
            Assert.Equal(existingIdArray, catalog.List().Select(appearance => appearance.Id));
            string importedDirectory = Path.Combine(dataDirectory, "PetAppearances");
            Assert.True(!Directory.Exists(importedDirectory) || !Directory.EnumerateDirectories(importedDirectory).Any());
        });
    }

    [Fact]
    public void Import_CorruptPngAndOversizedHeader_RejectsBeforeApplying()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            string[] existingIdArray = catalog.List().Select(appearance => appearance.Id).ToArray();
            string sourcePath = Path.Combine(sourceDirectory, "pet.png");
            byte[] originalArray = File.ReadAllBytes(sourcePath);
            File.WriteAllText(sourcePath, "broken image");
            Assert.ThrowsAny<IOException>(() => catalog.Import(sourcePath));
            // 改大 IHDR 声明而不分配巨型位图，验证在解码前按尺寸拒绝。
            originalArray[16] = 127;
            File.WriteAllBytes(sourcePath, originalArray);
            Assert.Throws<InvalidDataException>(() => catalog.Import(sourcePath));
            Assert.Equal(existingIdArray, catalog.List().Select(appearance => appearance.Id));
        });
    }

    [Fact]
    public void ValidateAppearance_DeletedFrame_RejectsAndRestartFallsBackToDefault()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            string[] existingIdArray = catalog.List().Select(appearance => appearance.Id).ToArray();
            PetAppearance appearance = catalog.Import(Path.Combine(sourceDirectory, "pet.png"));
            File.Delete(appearance.PreviewPath);
            Assert.ThrowsAny<IOException>(() => catalog.ValidateAppearance(appearance.Id));
            var reopened = new PetAppearanceCatalog(dataDirectory);
            Assert.Equal(existingIdArray, reopened.List().Select(appearance => appearance.Id));
            Assert.Equal(PetAppearanceCatalog.DefaultId, reopened.Resolve(appearance.Id).Id);
            var pet = new PetWindow(new AppSettings { PetAppearanceId = appearance.Id }, () => { }, (_, _) => { }, new ContextMenu(), reopened);
            try
            {
                Assert.Equal(PetAppearanceCatalog.DefaultId, pet.AppearanceId);
                Assert.True(pet.HasCharacterAsset);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
            }
            finally { pet.Close(); }
        });
    }

    [Fact]
    public void ApplySettings_AppearanceChange_UpdatesStatesAndCanRestoreDefault()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = catalog.Import(Path.Combine(sourceDirectory, "pet.png"));
            var settings = new AppSettings { HasAnimation = false, PetSize = 130 };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu(), catalog);
            try
            {
                pet.SetSuspended(true);
                pet.ApplySettings(settings with { PetAppearanceId = appearance.Id });
                Assert.Equal(appearance.Id, pet.AppearanceId);
                Assert.Equal("idle", Assert.Single(pet.AnimationStates));
                Assert.True(pet.HasCharacterAsset);
                Assert.Equal(130, pet.Width);
                pet.ApplySettings(settings);
                Assert.Equal(PetAppearanceCatalog.DefaultId, pet.AppearanceId);
                Assert.Contains("happy", pet.AnimationStates);
                Assert.False(pet.IsVisible);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(pet).Handle);
            }
            finally { pet.Close(); }
        });
    }

    [Fact]
    public void ApplySettings_CorruptSelectedFrame_KeepsPreviousAppearance()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = catalog.Import(Path.Combine(sourceDirectory, "pet.png"));
            File.WriteAllText(appearance.PreviewPath, "broken after catalog load");
            var settings = new AppSettings { HasAnimation = false };
            var pet = new PetWindow(settings, () => { }, (_, _) => { }, new ContextMenu(), catalog);
            try
            {
                pet.ApplySettings(settings with { PetAppearanceId = appearance.Id });
                Assert.Equal(PetAppearanceCatalog.DefaultId, pet.AppearanceId);
                Assert.True(pet.HasCharacterAsset);
                Assert.Contains("happy", pet.AnimationStates);
            }
            finally { pet.Close(); }
        });
    }

    [Fact]
    public void ApplyPetAppearance_NotesDraft_ReplacesDecorationAndPreservesEditor()
    {
        RunWithAssets((sourceDirectory, dataDirectory) =>
        {
            string sourcePath = Path.Combine(sourceDirectory, "wide-pet.png");
            var encoder = new PngBitmapEncoder();
            BitmapSource image = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 255, 0, 255, 255, 255, 0, 255, 255 }, 8);
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (FileStream stream = File.Create(sourcePath)) encoder.Save(stream);
            var catalog = new PetAppearanceCatalog(dataDirectory);
            PetAppearance appearance = catalog.Import(sourcePath);
            var store = new DataStore(dataDirectory);
            store.Initialize();
            var window = new NotesWindow(store);
            try
            {
                Image decoration = Assert.Single(Descendants(window).OfType<Image>(), candidate => candidate.Name == "CardPetDecoration");
                Button newNote = Assert.Single(Descendants(window).OfType<Button>(), button => Equals(button.Content, "＋ 新建"));
                newNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TextBox body = Assert.Single(Descendants(window).OfType<TextBox>(), textBox => AutomationProperties.GetName(textBox) == "备忘正文");
                body.Text = "切换形象时正在编辑的备忘";

                window.ApplyPetAppearance(appearance);
                BitmapSource customImage = Assert.IsAssignableFrom<BitmapSource>(decoration.Source);
                Assert.Equal(customImage.PixelHeight * 2, customImage.PixelWidth);
                window.ApplyPetAppearance(catalog.Resolve(PetAppearanceCatalog.DefaultId));
                BitmapSource defaultImage = Assert.IsAssignableFrom<BitmapSource>(decoration.Source);
                Assert.Equal(defaultImage.PixelHeight, defaultImage.PixelWidth);
                Assert.NotSame(customImage, defaultImage);
                Assert.Same(body, Assert.Single(Descendants(window).OfType<TextBox>(), textBox => AutomationProperties.GetName(textBox) == "备忘正文"));
                Assert.Equal("切换形象时正在编辑的备忘", body.Text);
                Assert.Equal(Visibility.Collapsed, decoration.Visibility);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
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

    private static byte[] ReadPixels(BitmapSource source)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int stride = bitmap.PixelWidth * 4;
        byte[] pixelArray = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixelArray, stride, 0);
        return pixelArray;
    }

    private static void WriteManifest(string directory, string idleFrame, string happyFrame) =>
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new
        {
            version = 1,
            character = "测试伙伴",
            states = new Dictionary<string, object>
            {
                ["idle"] = new { frames = new[] { new { file = idleFrame, durationMs = 4000 } }, loop = false },
                ["happy"] = new { frames = new[] { new { file = happyFrame, durationMs = 200 } }, loop = false, symbol = "star" }
            }
        }));

    private void RunWithAssets(Action<string, string> action)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.Appearance.Tests-").FullName;
        string sourceDirectory = Directory.CreateDirectory(Path.Combine(directory, "source")).FullName;
        string dataDirectory = Path.Combine(directory, "data");
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", "idle.png"), Path.Combine(sourceDirectory, "pet.png"));
            host.Run(() => action(sourceDirectory, dataDirectory));
        }
        finally
        {
            if (Path.GetFileName(directory).StartsWith("Tuantuan.Appearance.Tests-", StringComparison.Ordinal)) Directory.Delete(directory, true);
        }
    }
}
