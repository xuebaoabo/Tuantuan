using System.Reflection;
using System.Windows;
using System.Windows.Automation;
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

/// <summary>验证两类皮肤的独立应用、失败反馈和动作刷新；仅使用隔离数据与隐藏控件。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SkinSettingsTests(HiddenWpfHost host)
{
    #region 皮肤选择与应用

    /// <summary>皮肤入口定位到独立页面，候选选择和切页不修改已应用设置。</summary>
    [Fact]
    public void SelectPage_SkinsAndCandidateChanges_PreservesAppliedSettings()
    {
        using var context = new SkinSettingsContext();
        host.Run(() =>
        {
            PetAppearance imported = context.ImportStaticAppearance();
            SettingsWindow window = context.CreateWindow();
            try
            {
                window.SelectPage("skins");
                TabControl tabs = FindTabs(window);
                Assert.Equal(5, tabs.SelectedIndex);
                Assert.Equal("皮肤", Assert.IsType<TabItem>(tabs.SelectedItem).Header);
                ComboBox skinPicker = FindPicker(window, "系统皮肤");
                ComboBox appearancePicker = FindPicker(window, "团团形象");
                Assert.Equal("system", skinPicker.SelectedValue);
                Assert.Equal("default", appearancePicker.SelectedValue);
                AppSettings original = context.Settings;

                skinPicker.SelectedValue = "dark";
                appearancePicker.SelectedValue = imported.Id;
                tabs.SelectedIndex = 0;
                window.SelectPage("skins");

                Assert.Equal("dark", skinPicker.SelectedValue);
                Assert.Equal(imported.Id, appearancePicker.SelectedValue);
                Assert.Equal(original, context.Settings);
                Assert.Equal(0, context.SaveAttempts);
                Assert.Empty(context.AnimationList);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>分别应用两类皮肤时，只改变自己的字段并合并窗口打开后的最新配置。</summary>
    [Fact]
    public void ApplySkins_IndependentSelections_PreservesOtherCurrentSettings()
    {
        using var context = new SkinSettingsContext();
        context.Settings = new AppSettings { PetSize = 160, PetX = 37, PetY = 59, IsMuted = true };
        host.Run(() =>
        {
            PetAppearance imported = context.ImportStaticAppearance();
            SettingsWindow window = context.CreateWindow();
            try
            {
                window.SelectPage("skins");
                FindPicker(window, "系统皮肤").SelectedValue = "light";
                FindPicker(window, "团团形象").SelectedValue = imported.Id;
                context.Settings = context.Settings with { PetY = 247, Volume = 0.75 };
                AppSettings beforeSystemSkin = context.Settings;

                ClickButton(window, "应用系统皮肤");

                Assert.Equal(beforeSystemSkin with { SystemSkinId = "light" }, context.Settings);
                Assert.Equal(1, context.SaveCount);
                context.Settings = context.Settings with { HasAnimation = false, PetX = 81 };
                AppSettings beforeAppearance = context.Settings;

                ClickButton(window, "应用团团形象");

                Assert.Equal(beforeAppearance with { PetAppearanceId = imported.Id }, context.Settings);
                Assert.Equal(2, context.SaveCount);
                FindPicker(window, "系统皮肤").SelectedValue = "system";
                ClickButton(window, "应用系统皮肤");
                Assert.Equal("system", context.Settings.SystemSkinId);
                Assert.Equal(imported.Id, context.Settings.PetAppearanceId);
                Assert.Equal(3, context.SaveCount);
                Assert.Empty(context.AnimationList);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>任一类皮肤保存失败后保留已应用设置，并在切页返回时继续呈现错误。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplySkin_SaveFails_PreservesAppliedSettingsAndVisibleFeedback(bool isPetAppearance)
    {
        using var context = new SkinSettingsContext();
        host.Run(() =>
        {
            PetAppearance imported = context.ImportStaticAppearance();
            SettingsWindow window = context.CreateWindow();
            try
            {
                window.SelectPage("skins");
                FindPicker(window, "系统皮肤").SelectedValue = "dark";
                FindPicker(window, "团团形象").SelectedValue = imported.Id;
                AppSettings original = context.Settings;
                context.RejectSaves = true;

                ClickButton(window, isPetAppearance ? "应用团团形象" : "应用系统皮肤");

                Assert.Equal(original, context.Settings);
                Assert.Equal(1, context.SaveAttempts);
                Assert.Equal(0, context.SaveCount);
                TextBlock status = FindStatus(window);
                Assert.Equal(Visibility.Visible, status.Visibility);
                Assert.Contains("测试保存失败", status.Text);
                string feedback = status.Text;
                FindTabs(window).SelectedIndex = 0;
                window.SelectPage("skins");
                Assert.Equal(feedback, status.Text);
                Assert.Equal(Visibility.Visible, status.Visibility);
                Assert.Empty(context.AnimationList);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>静态形象应用后只提供自己的待机动作，恢复团团时重新载入默认动作。</summary>
    [Fact]
    public void ApplyAppearance_StaticPng_RefreshesAvailableActionsAfterSaving()
    {
        using var context = new SkinSettingsContext();
        host.Run(() =>
        {
            PetAppearance imported = context.ImportStaticAppearance();
            SettingsWindow window = context.CreateWindow();
            try
            {
                TabControl tabs = FindTabs(window);
                TabItem petPage = Assert.IsType<TabItem>(tabs.Items[0]);
                ComboBox actions = Descendants(petPage).OfType<ComboBox>().First();
                Assert.Equal(new[] { "idle", "happy" }, ReadActionKeys(actions));
                actions.SelectedValue = "happy";
                window.SelectPage("skins");
                ComboBox appearancePicker = FindPicker(window, "团团形象");
                appearancePicker.SelectedValue = imported.Id;
                Assert.Equal(new[] { "idle", "happy" }, ReadActionKeys(actions));

                ClickButton(window, "应用团团形象");

                Assert.Equal(imported.Id, context.Settings.PetAppearanceId);
                Assert.Equal(new[] { "idle" }, ReadActionKeys(actions));
                Assert.Equal("idle", actions.SelectedValue);
                tabs.SelectedIndex = 0;
                ClickButton(Assert.IsType<DockPanel>(actions.Parent), "预览");
                Assert.Equal(new[] { "idle" }, context.AnimationList);
                window.SelectPage("skins");
                appearancePicker.SelectedValue = "default";
                ClickButton(window, "应用团团形象");
                Assert.Equal(context.Catalog.Resolve("default").States, ReadActionKeys(actions));
                Assert.Equal("default", context.Settings.PetAppearanceId);
                Assert.Equal(2, context.SaveCount);
            }
            finally { window.Close(); }
        });
    }

    #endregion

    #region 离屏布局与主题预览

    /// <summary>已有窗口立即切换深色，新窗口继承深色，恢复浅色后各卡片找回原配色。</summary>
    [Fact]
    public void ApplySystemSkin_ExistingAndNewWindows_FollowsDarkModeAndRestoresLightColors()
    {
        using var context = new SkinSettingsContext();
        host.Run(() =>
        {
            SystemSkin.Apply(Application.Current, "light");
            SettingsWindow settings = context.CreateWindow();
            var card = new CardWindow("备忘", "", "#EBF8F6");
            try
            {
                Color originalSettingsAccent = ReadAccent(settings);
                Color originalCardAccent = ReadAccent(card);
                Brush originalSettingsBackground = settings.Background;
                Brush originalCardBackground = card.Background;

                SystemSkin.Apply(Application.Current, "dark");

                Assert.Equal("dark", SystemSkin.GetSelectedId(Application.Current));
                Assert.Equal("dark", SystemSkin.GetEffectiveId(Application.Current));
                Assert.NotEqual(originalSettingsAccent, ReadAccent(settings));
                Assert.NotEqual(originalCardAccent, ReadAccent(card));
                Assert.NotSame(originalSettingsBackground, settings.Background);
                Assert.NotSame(originalCardBackground, card.Background);
                Assert.Same(settings.FindResource("WindowBackgroundBrush"), settings.Background);
                Assert.Same(card.FindResource("WindowBackgroundBrush"), card.Background);
                var newCard = new CardWindow("待办", "", "#EDF8EF");
                SettingsWindow newSettings = context.CreateWindow();
                try
                {
                    Assert.Equal(ReadAccent(card), ReadAccent(newCard));
                    Assert.Equal(ReadAccent(settings), ReadAccent(newSettings));
                    Assert.Equal(ReadBackgroundColors(card), ReadBackgroundColors(newCard));
                    Assert.Equal(ReadBackgroundColors(settings), ReadBackgroundColors(newSettings));
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(newCard).Handle);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(newSettings).Handle);
                }
                finally { newCard.Close(); newSettings.Close(); }

                SystemSkin.Apply(Application.Current, "light");

                Assert.Equal(originalSettingsAccent, ReadAccent(settings));
                Assert.Equal(originalCardAccent, ReadAccent(card));
                Assert.Same(originalSettingsBackground, settings.Background);
                Assert.Same(originalCardBackground, card.Background);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(card).Handle);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(settings).Handle);
            }
            finally
            {
                settings.Close();
                card.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    private static Color ReadAccent(Window window) => Assert.IsType<SolidColorBrush>(window.FindResource("AccentBrush")).Color;

    private static Color[] ReadBackgroundColors(Window window) => window.Background switch
    {
        SolidColorBrush brush => [brush.Color],
        GradientBrush brush => brush.GradientStops.Select(stop => stop.Color).ToArray(),
        _ => throw new InvalidOperationException("主题背景应为纯色或渐变画刷。")
    };

    /// <summary>浅色、深色及两种系统偏好在最小窗口内保持可操作，并输出不创建窗口句柄的预览。</summary>
    [Theory]
    [InlineData("light", true)]
    [InlineData("dark", false)]
    [InlineData("system", true)]
    [InlineData("system", false)]
    public void SkinPage_DisplayModes_KeepsControlsAccessibleAtMinimumSize(string skinId, bool systemUsesLightTheme)
    {
        using var context = new SkinSettingsContext();
        context.Settings = new AppSettings { SystemSkinId = skinId };
        string outputDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "skin-previews");
        Directory.CreateDirectory(outputDirectory);
        host.Run(() =>
        {
            SystemSkin.Apply(Application.Current, skinId, systemUsesLightTheme);
            SettingsWindow? window = null;
            try
            {
                window = context.CreateWindow();
                window.SelectPage("skins");
                string previewName = skinId == "system" ? $"skins-system-{(systemUsesLightTheme ? "light" : "dark")}" : $"skins-{skinId}";
                RenderWindowPreview(window, outputDirectory, previewName, isMinimumSize: false);
                RenderWindowPreview(window, outputDirectory, previewName, isMinimumSize: true);
                Assert.Equal(0, context.SaveAttempts);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
            }
            finally
            {
                window?.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    /// <summary>以离线样例覆盖深色下的列表、正文、已完成状态和输入区域，并导出真实控件预览。</summary>
    [Fact]
    public void DarkSkin_ContentPages_UsesReadableThemeColorsAndRendersOffscreenPreviews()
    {
        using var context = new SkinSettingsContext();
        string outputDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "skin-previews");
        Directory.CreateDirectory(outputDirectory);
        host.Run(() =>
        {
            SystemSkin.Apply(Application.Current, "dark");
            using var speech = new SpeechService(
                (_, _, _) => throw new InvalidOperationException("离屏预览不得合成语音。"),
                () => throw new InvalidOperationException("离屏预览不得播放语音。"));
            var windowList = new List<(Window Window, string PreviewName)>();
            try
            {
                DataStore store = context.Store;
                store.SaveNote(new Note { Title = "离屏样例 · 夜间备忘", Body = "柔和的文字与深色面板，适合安静记录。", IsPinned = true });
                store.SaveNote(new Note { Title = "离屏样例 · 明日安排", Body = "整理资料，准备周末的短途旅行。" });
                store.SaveTodo(new TodoItem { Title = "离屏样例 · 整理工作资料", DueDate = new DateOnly(2036, 1, 2), Priority = 1 });
                store.SaveTodo(new TodoItem { Title = "离屏样例 · 已完成阅读", IsCompleted = true });
                store.SaveReminder(new Reminder { Title = "离屏样例 · 休息一下", DueUtc = new DateTimeOffset(2036, 1, 2, 9, 0, 0, TimeSpan.Zero) });
                store.SaveReminder(new Reminder { Title = "离屏样例 · 暂停的计划", DueUtc = new DateTimeOffset(2036, 1, 3, 9, 0, 0, TimeSpan.Zero), IsEnabled = false });
                store.SetSetting("ai.chat.cloud", new ChatState
                {
                    Draft = "离屏样例 · 继续输入问题",
                    TurnList = [new ChatTurn { UserText = "离屏样例 · 今天可以做些什么？", AssistantText = "先完成最重要的一件小事，再给自己留一点休息时间。", IsComplete = true }]
                });
                store.SetSetting("ai.translation", new TranslationState
                {
                    SourceText = "A quiet evening with a small companion.",
                    TranslatedText = "与小伙伴度过一个安静的夜晚。", Status = "翻译完成"
                });
                var notes = new NotesWindow(store);
                windowList.Add((notes, "dark-notes"));
                var todos = new TodosWindow(store);
                windowList.Add((todos, "dark-todos"));
                var reminders = new RemindersWindow(store);
                windowList.Add((reminders, "dark-reminders"));
                var chat = new ChatWindow(store, context.Client, () => { }, speech);
                windowList.Add((chat, "dark-chat"));
                var translation = new TranslationWindow(store, context.Client, () => { }, speech);
                windowList.Add((translation, "dark-translation"));
                foreach ((Window window, string previewName) in windowList)
                {
                    RenderWindowPreview(window, outputDirectory, previewName, isMinimumSize: false);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                    Assert.False(window.IsVisible);
                }

                AssertTextBrush(notes, "离屏样例 · 夜间备忘", "InkBrush");
                AssertTextBrush(notes, "柔和的文字与深色面板，适合安静记录。", "SecondaryInkBrush");
                AssertTextBrush(todos, "离屏样例 · 整理工作资料", "InkBrush");
                AssertTextBrush(todos, "离屏样例 · 已完成阅读", "CompletedTextBrush");
                AssertTextBrush(reminders, "离屏样例 · 休息一下", "InkBrush");
                foreach (Window window in new Window[] { chat, translation })
                    Assert.All(Descendants(window).OfType<TextBox>().Where(editor => !string.IsNullOrEmpty(editor.Text)),
                        editor => Assert.Same(window.FindResource("InkBrush"), editor.Foreground));
            }
            finally
            {
                foreach ((Window window, _) in windowList) window.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    private static void AssertTextBrush(Window window, string text, string resourceKey)
    {
        TextBlock label = Assert.Single(Descendants(window).OfType<TextBlock>(), candidate => candidate.Text == text);
        Assert.Same(window.FindResource(resourceKey), label.Foreground);
    }

    private static void RenderWindowPreview(Window window, string outputDirectory, string previewName, bool isMinimumSize)
    {
        double width = isMinimumSize ? window.MinWidth : window.Width;
        double height = isMinimumSize ? window.MinHeight : window.Height;
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        window.Content = null;
        var frame = new Border
        {
            Width = width, Height = height, Background = window.Background, Child = content,
            Resources = window.Resources, UseLayoutRounding = true, SnapsToDevicePixels = true,
            CornerRadius = new CornerRadius(16)
        };
        frame.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, window.FontSize);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(frame, TextRenderingMode.ClearType);
        var output = new StackPanel { Width = width, Background = Brushes.White };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏渲染 · 皮肤预览 · 非桌面交互证据", FontFamily = window.FontFamily,
            FontSize = 10, Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke,
            Padding = new Thickness(7, 5, 7, 5), TextWrapping = TextWrapping.Wrap
        });
        try
        {
            output.Measure(new Size(width, double.PositiveInfinity));
            output.Arrange(new Rect(new Point(), output.DesiredSize));
            output.UpdateLayout();
            if (window is SettingsWindow)
            {
                TabControl tabs = FindTabs(content);
                TabItem[] pageArray = tabs.Items.Cast<TabItem>().ToArray();
                Assert.Equal(7, pageArray.Length);
                var tabsBounds = new Rect(tabs.RenderSize);
                Rect[] headerBoundsArray = pageArray.Select(page => page.TransformToAncestor(tabs)
                    .TransformBounds(new Rect(page.RenderSize))).ToArray();
                Assert.All(pageArray, page => Assert.Equal(Visibility.Visible, page.Visibility));
                Assert.All(headerBoundsArray, bounds =>
                {
                    Assert.True(bounds.Width > 0 && bounds.Height > 0);
                    Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5
                        && bounds.Right <= tabsBounds.Right + 0.5 && bounds.Bottom <= tabsBounds.Bottom + 0.5,
                        $"页签超出最小窗口可用范围：{bounds} / {tabsBounds}。");
                });
                for (int index = 0; index < headerBoundsArray.Length; index++)
                {
                    for (int otherIndex = index + 1; otherIndex < headerBoundsArray.Length; otherIndex++)
                    {
                        Rect overlap = Rect.Intersect(headerBoundsArray[index], headerBoundsArray[otherIndex]);
                        Assert.True(overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5,
                            $"皮肤页签不能遮住其他分类：{index}={headerBoundsArray[index]}，{otherIndex}={headerBoundsArray[otherIndex]}，交集={overlap}。");
                    }
                }

                TabItem skinPage = Assert.IsType<TabItem>(tabs.SelectedItem);
                ScrollViewer viewport = Assert.Single(Descendants(skinPage).OfType<ScrollViewer>());
                Assert.True(viewport.ViewportWidth > 0 && viewport.ViewportHeight > 0);
                Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 0.5, "皮肤内容不能横向溢出。");
                Rect viewportBounds = viewport.TransformToAncestor(tabs).TransformBounds(new Rect(viewport.RenderSize));
                Assert.True(viewportBounds.Top >= headerBoundsArray.Max(bounds => bounds.Bottom) - 0.5);
                Assert.True(viewportBounds.Bottom <= tabsBounds.Bottom + 0.5);
                foreach (string caption in new[] { "应用系统皮肤", "应用团团形象" })
                {
                    Button button = Assert.Single(Descendants(skinPage).OfType<Button>(), control => Equals(control.Content, caption));
                    Rect buttonInViewport = button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
                    viewport.ScrollToVerticalOffset(viewport.VerticalOffset + buttonInViewport.Top);
                    output.UpdateLayout();
                    buttonInViewport = button.TransformToAncestor(viewport).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0);
                    Assert.True(buttonInViewport.Top >= -0.5 && buttonInViewport.Bottom <= viewport.ActualHeight + 0.5,
                        $"{caption} 未能完整滚动到可用区域。");
                }
                viewport.ScrollToTop();
                output.UpdateLayout();
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(output);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string fileName = $"{previewName}{(isMinimumSize ? "-minimum" : "")}.png";
            using FileStream stream = File.Create(Path.Combine(outputDirectory, fileName));
            encoder.Save(stream);
        }
        finally
        {
            frame.Child = null;
            window.Content = content;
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
        throw new DirectoryNotFoundException("未找到项目工作目录，皮肤预览未写入其他位置。");
    }

    #endregion

    #region 隔离测试辅助

    private static TabControl FindTabs(DependencyObject parent) => Assert.Single(Descendants(parent).OfType<TabControl>());

    private static ComboBox FindPicker(DependencyObject parent, string name) =>
        Assert.Single(Descendants(parent).OfType<ComboBox>(), picker => AutomationProperties.GetName(picker) == name);

    private static TextBlock FindStatus(SettingsWindow window) =>
        (TextBlock)typeof(CardWindow).GetProperty("StatusText", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;

    private static string[] ReadActionKeys(ComboBox actions) =>
        actions.Items.Cast<KeyValuePair<string, string>>().Select(action => action.Key).ToArray();

    private static void ClickButton(DependencyObject parent, string caption)
    {
        Button button = Assert.Single(Descendants(parent).OfType<Button>(), control => Equals(control.Content, caption));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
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

    private sealed class SkinSettingsContext : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanSkinSettingsTests");
        private readonly string _directory;
        private readonly DataStore _store;
        private readonly AiClient _client = new();

        internal SkinSettingsContext()
        {
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            _store = new DataStore(_directory);
            _store.Initialize();
            Catalog = new PetAppearanceCatalog(_directory);
        }

        internal AppSettings Settings { get; set; } = new();
        internal PetAppearanceCatalog Catalog { get; }
        internal DataStore Store => _store;
        internal AiClient Client => _client;
        internal bool RejectSaves { get; set; }
        internal int SaveAttempts { get; private set; }
        internal int SaveCount { get; private set; }
        internal List<string> AnimationList { get; } = [];

        internal SettingsWindow CreateWindow() => new(_store, () => Settings, SaveSettings,
            _ => Task.FromResult(SoundService.PlaybackCompletedMessage), AnimationList.Add,
            ["idle", "happy"], _ => { }, ["ellipsis", "heart"], _ => { }, _client,
            getWindowsVoices: () => [], appearanceCatalog: Catalog);

        internal PetAppearance ImportStaticAppearance()
        {
            string imagePath = Path.Combine(_directory, "测试猫咪.png");
            var encoder = new PngBitmapEncoder();
            BitmapSource image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 50, 130, 220, 255 }, 4);
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (FileStream stream = File.Create(imagePath)) encoder.Save(stream);
            return Catalog.Import(imagePath);
        }

        private void SaveSettings(AppSettings settings)
        {
            SaveAttempts++;
            if (RejectSaves) throw new IOException("测试保存失败");
            Settings = settings;
            SaveCount++;
        }

        public void Dispose()
        {
            _client.Dispose();
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }

    #endregion
}
