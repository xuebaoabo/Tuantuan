using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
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

/// <summary>通过真实设置控件验收内置蓝色大肥鱼，导出离屏预览，不显示窗口或操作用户桌面。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class BuiltInAppearanceLayoutTests(HiddenWpfHost host)
{
    /// <summary>浅色与深色下应用内置形象时，设置预览、桌宠和卡片同步，主题与原有内容保持不变。</summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void ApplyBlueFatFish_FromSettings_UpdatesPetAndCardWithoutChangingSystemMode(string skinId)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.BlueFatFish.Layout-").FullName;
        string outputDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "blue-fat-fish-previews");
        Directory.CreateDirectory(outputDirectory);
        try
        {
            host.Run(() =>
            {
                SystemSkin.Apply(Application.Current, skinId);
                var store = new DataStore(directory);
                store.Initialize();
                var note = new Note { Title = "离屏样例 · 新伙伴", Body = "蓝色大肥鱼来陪伴，备忘内容保持不变。" };
                store.SaveNote(note);
                var catalog = new PetAppearanceCatalog(directory);
                AppSettings currentSettings = new() { SystemSkinId = skinId, HasAnimation = false };
                var windowList = new List<Window>();
                using var client = new AiClient();
                try
                {
                    var pet = new PetWindow(currentSettings, () => { }, (_, _) => { }, new ContextMenu(), catalog);
                    pet.SetSuspended(true);
                    windowList.Add(pet);
                    var card = new NotesWindow(store);
                    windowList.Add(card);
                    Image decoration = Assert.Single(Descendants(card).OfType<Image>(), image => image.Name == "CardPetDecoration");
                    ImageSource? originalDecoration = decoration.Source;
                    int saveCount = 0;
                    var settings = new SettingsWindow(store, () => currentSettings, saved =>
                    {
                        catalog.ValidateAppearance(saved.PetAppearanceId);
                        currentSettings = saved;
                        pet.ApplySettings(saved);
                        card.ApplyPetAppearance(catalog.Resolve(saved.PetAppearanceId));
                        saveCount++;
                    }, _ => throw new InvalidOperationException("离屏验收不得播放声音。"),
                        _ => throw new InvalidOperationException("离屏验收不得播放动作。"), pet.AnimationStates,
                        _ => throw new InvalidOperationException("离屏验收不得恢复数据。"), pet.EmotionSymbols,
                        _ => throw new InvalidOperationException("离屏验收不得播放符号。"), client,
                        getWindowsVoices: () => [], appearanceCatalog: catalog);
                    windowList.Add(settings);
                    settings.SelectPage("skins");
                    TabControl tabs = Assert.Single(Descendants(settings).OfType<TabControl>());
                    TabItem skinPage = Assert.IsType<TabItem>(tabs.SelectedItem);
                    ComboBox appearancePicker = Assert.Single(Descendants(skinPage).OfType<ComboBox>(),
                        picker => AutomationProperties.GetName(picker) == "团团形象");
                    appearancePicker.SelectedValue = "blue-fat-fish";
                    PetAppearance selected = Assert.IsType<PetAppearance>(appearancePicker.SelectedItem);
                    Assert.Equal("蓝色大肥鱼", selected.Name);
                    Image preview = Assert.Single(Descendants(skinPage).OfType<Image>());
                    BitmapSource previewBitmap = Assert.IsAssignableFrom<BitmapSource>(preview.Source);
                    Assert.True(previewBitmap.PixelWidth > 0 && previewBitmap.PixelHeight > 0);
                    Assert.Equal("default", currentSettings.PetAppearanceId);
                    Assert.Equal(0, saveCount);

                    Button apply = Assert.Single(Descendants(skinPage).OfType<Button>(), button => Equals(button.Content, "应用团团形象"));
                    apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Assert.Equal(1, saveCount);
                    Assert.Equal("blue-fat-fish", currentSettings.PetAppearanceId);
                    Assert.Equal("blue-fat-fish", pet.AppearanceId);
                    Assert.True(pet.HasCharacterAsset);
                    Assert.Equal(skinId, currentSettings.SystemSkinId);
                    Assert.Equal(skinId, SystemSkin.GetSelectedId(Application.Current));
                    Assert.Equal(skinId, SystemSkin.GetEffectiveId(Application.Current));
                    Assert.NotSame(originalDecoration, decoration.Source);
                    Assert.IsAssignableFrom<BitmapSource>(decoration.Source);
                    Assert.Equal(Visibility.Visible, decoration.Visibility);
                    Assert.Equal(note.Body, Assert.Single(store.LoadNotes()).Body);
                    Assert.Contains(Descendants(card).OfType<TextBlock>(), text => text.Text == note.Body);

                    RenderWindowPreview(settings, Path.Combine(outputDirectory, $"settings-{skinId}.png"));
                    RenderWindowPreview(card, Path.Combine(outputDirectory, $"card-{skinId}.png"));
                    if (skinId == "light") RenderWindowPreview(pet, Path.Combine(outputDirectory, "pet.png"));
                    Assert.All(windowList, window =>
                    {
                        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                        Assert.False(window.IsVisible);
                    });
                }
                finally
                {
                    foreach (Window window in windowList) window.Close();
                    SystemSkin.Apply(Application.Current, "light");
                }
            });
        }
        finally
        {
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            Assert.StartsWith(tempRoot, Path.GetFullPath(directory));
            Assert.StartsWith("Tuantuan.BlueFatFish.Layout-", Path.GetFileName(directory));
            Directory.Delete(directory, true);
        }
    }

    #region 离屏渲染辅助

    private static void RenderWindowPreview(Window window, string outputPath)
    {
        Assert.False(window.IsVisible);
        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border
        {
            Width = window.Width, Height = window.Height, Background = window.Background, Child = content,
            Resources = window.Resources, CornerRadius = new CornerRadius(16), UseLayoutRounding = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(frame, TextRenderingMode.ClearType);
        var output = new StackPanel { Width = window.Width, Background = Brushes.White };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏预览 · 非桌面交互证据", FontFamily = window.FontFamily, FontSize = 10,
            Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke,
            Padding = new Thickness(7, 5, 7, 5), TextWrapping = TextWrapping.Wrap
        });
        try
        {
            output.Measure(new Size(window.Width, double.PositiveInfinity));
            output.Arrange(new Rect(new Point(), output.DesiredSize));
            output.UpdateLayout();
            Assert.True(content.ActualWidth > 0 && content.ActualHeight > 0);
            Assert.True(content.ActualWidth <= window.Width && content.ActualHeight <= window.Height);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(outputPath);
            encoder.Save(stream);
        }
        finally
        {
            frame.Child = null;
            window.Content = content;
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
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))
                && File.Exists(Path.Combine(directory.FullName, "src", "Tuantuan", "Tuantuan.csproj"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，蓝色大肥鱼预览未写入其他位置。");
    }

    #endregion
}
