using System.Reflection;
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
using Xunit;

namespace Tuantuan.Tests;

/// <summary>离屏检查缩小和放大后的编辑区域与操作栏；不创建窗口句柄或请求外部服务。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CardContentResizeTests(HiddenWpfHost host)
{
    [Fact]
    public void ChatWindow_ResizeWithStatus_KeepsHistoryAndActionsVisibleAndGrowsInput()
    {
        RunWithStore(store =>
        {
            const string draft = "调整窗口大小时保留的聊天草稿";
            store.SetSetting("ai.chat.cloud", new ChatState
            {
                Draft = draft,
                TurnList = [new ChatTurn { UserText = "离屏布局样例", AssistantText = "这段回复只用于验证缩放后的聊天区域。", IsComplete = true }]
            });
            using var client = new AiClient();
            var window = new ChatWindow(store, client, () => { });
            try
            {
                SetVisibleStatus(window);
                TextBlock speechStatus = ReadField<TextBlock>(window, "_speechStatus");
                speechStatus.Text = "语音提示仍应可见";
                speechStatus.Visibility = Visibility.Visible;
                TextBox input = FindTextBox(window, "聊天内容");
                ScrollViewer history = ReadField<ScrollViewer>(window, "_history");
                Grid body = ReadBody(window);
                using var layout = new DetachedLayout(window);
                layout.Resize(window.MinWidth, window.MinHeight);
                double minimumInputHeight = input.ActualHeight;
                double minimumHistoryHeight = history.ActualHeight;
                Assert.True(minimumInputHeight >= 44);
                Assert.True(minimumHistoryHeight >= 32);
                AssertWithin(input, body);
                AssertWithin(history, body);
                AssertWithin(speechStatus, body);
                foreach (string caption in new[] { "发送", "停止", "重试", "新会话" }) AssertWithin(FindButton(layout.Content, caption), body);
                Assert.True(Bounds(history, body).Bottom <= Bounds(input, body).Top);
                layout.SavePreview("chat-minimum.png");

                layout.Resize(720, 820);

                Assert.True(input.ActualHeight > minimumInputHeight + 20);
                Assert.True(history.ActualHeight > minimumHistoryHeight + 100);
                AssertWithin(input, body);
                AssertWithin(history, body);
                Assert.Equal(draft, input.Text);
                foreach (string caption in new[] { "发送", "停止", "重试", "新会话" }) AssertWithin(FindButton(layout.Content, caption), body);
                layout.SavePreview("chat-expanded.png");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TranslationWindow_ResizeWithStatus_KeepsBothTextAreasAndActionsUsable()
    {
        RunWithStore(store =>
        {
            store.SetSetting("ai.translation", new TranslationState
            {
                SourceText = "A sample that never leaves this isolated test.", TranslatedText = "只用于隔离测试的译文。",
                SourceLanguage = "西班牙语", TargetLanguage = "英语", Status = "翻译完成"
            });
            using var client = new AiClient();
            var window = new TranslationWindow(store, client, () => { });
            try
            {
                SetVisibleStatus(window);
                TextBlock speechStatus = ReadField<TextBlock>(window, "_speechStatus");
                speechStatus.Text = "语音提示仍应可见";
                speechStatus.Visibility = Visibility.Visible;
                TextBox source = FindTextBox(window, "原文");
                TextBox translation = FindTextBox(window, "译文");
                Grid body = ReadBody(window);
                using var layout = new DetachedLayout(window);
                layout.Resize(window.MinWidth, window.MinHeight);
                double minimumSourceHeight = source.ActualHeight;
                Assert.True(source.ActualHeight >= 32 && translation.ActualHeight >= 32);
                AssertWithin(source, body);
                AssertWithin(translation, body);
                AssertWithin(speechStatus, body);
                foreach (string caption in new[] { "翻译", "停止", "复制译文", "朗读原文", "朗读译文" })
                    AssertWithin(FindButton(layout.Content, caption), body);
                Assert.True(Bounds(source, body).Bottom <= Bounds(translation, body).Top);
                layout.SavePreview("translation-minimum.png");

                layout.Resize(720, 820);

                Assert.True(source.ActualHeight > minimumSourceHeight + 100);
                AssertWithin(source, body);
                AssertWithin(translation, body);
                Assert.Equal("A sample that never leaves this isolated test.", source.Text);
                Assert.Equal("只用于隔离测试的译文。", translation.Text);
                layout.SavePreview("translation-expanded.png");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void NotesWindow_ResizeEditor_KeepsDraftAndSaveButtonVisible()
    {
        RunWithStore(store =>
        {
            var window = new NotesWindow(store);
            try
            {
                FindButton(window, "＋ 新建").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TextBox title = FindTextBox(window, "备忘标题");
                TextBox editor = FindTextBox(window, "备忘正文");
                title.Text = "缩放中的备忘";
                editor.Text = "正文保留在同一个编辑控件中。";
                SetVisibleStatus(window);
                Grid body = ReadBody(window);
                using var layout = new DetachedLayout(window);
                layout.Resize(window.MinWidth, window.MinHeight);
                double minimumEditorHeight = editor.ActualHeight;
                Assert.True(minimumEditorHeight >= 32);
                AssertWithin(title, body);
                AssertWithin(editor, body);
                AssertWithin(FindButton(layout.Content, "保存"), body);
                layout.SavePreview("notes-editor-minimum.png");

                layout.Resize(720, 820);

                Assert.True(editor.ActualHeight > minimumEditorHeight + 100);
                AssertWithin(editor, body);
                AssertWithin(FindButton(layout.Content, "保存"), body);
                Assert.Equal("缩放中的备忘", title.Text);
                Assert.Equal("正文保留在同一个编辑控件中。", editor.Text);
                layout.SavePreview("notes-editor-expanded.png");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SettingsWindow_ResizeAcrossPages_KeepsNavigationAndScrollableContentAvailable()
    {
        RunWithStore(store =>
        {
            using var client = new AiClient();
            var window = new SettingsWindow(store, () => new AppSettings(), _ => { }, _ => Task.FromResult(""), _ => { },
                ["idle", "happy"], _ => { }, ["heart"], _ => { }, client, getWindowsVoices: () => []);
            try
            {
                SetVisibleStatus(window);
                TabControl tabs = Assert.Single(Descendants(window).OfType<TabControl>());
                using var layout = new DetachedLayout(window);
                foreach ((double width, double height, string suffix) in new[] { (window.MinWidth, window.MinHeight, "minimum"), (820d, 820d, "expanded") })
                {
                    layout.Resize(width, height);
                    foreach (TabItem page in tabs.Items)
                    {
                        tabs.SelectedItem = page;
                        layout.Update();
                        foreach (TabItem header in tabs.Items) AssertWithin(header, tabs);
                        ScrollViewer viewport = Assert.Single(Descendants(page).OfType<ScrollViewer>());
                        Assert.True(viewport.ViewportWidth > 0 && viewport.ViewportHeight >= 24);
                        Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 1);
                        AssertWithin(viewport, tabs);
                        if (page.Content is AiSettingsView or SpeechSettingsView)
                            AssertWithin(FindButton(page, "保存设置"), tabs);
                        layout.SavePreview($"settings-{tabs.SelectedIndex}-{suffix}.png");
                    }
                }
            }
            finally { window.Close(); }
        });
    }

    /// <summary>版本记录和更新说明可纵向滚动，长地址与更新按钮在最小窗口仍可完整访问。</summary>
    [Fact]
    public void SettingsWindow_SystemUpdates_WithLongContent_KeepsAddressAndActionsReachable()
    {
        RunWithStore(store =>
        {
            store.SetSetting(AppUpdateView.SettingsKey, new AppUpdateSettings
            {
                ManifestUrl = "http://192.168.1.10:8080/tuantuan/releases/windows-x64/stable/latest.json"
            });
            using var client = new AiClient();
            var window = new SettingsWindow(store, () => new AppSettings(), _ => { }, _ => Task.FromResult(""), _ => { },
                ["idle"], _ => { }, ["heart"], _ => { }, client, getWindowsVoices: () => [], installUpdate: _ => { });
            try
            {
                TabControl tabs = Assert.Single(Descendants(window).OfType<TabControl>());
                tabs.SelectedIndex = 4;
                TabItem systemPage = Assert.IsType<TabItem>(tabs.SelectedItem);
                ScrollViewer viewport = Assert.Single(Descendants(systemPage).OfType<ScrollViewer>());
                Expander releaseNotes = Assert.Single(Descendants(systemPage).OfType<Expander>(), expander => Equals(expander.Header, "版本记录"));
                releaseNotes.IsExpanded = true;
                Expander updateSource = Assert.Single(Descendants(systemPage).OfType<Expander>(), expander => AutomationProperties.GetName(expander) == "更新来源");
                Assert.Equal("高级设置", updateSource.Header);
                Assert.False(updateSource.IsExpanded);
                updateSource.IsExpanded = true;
                AppUpdateView updateView = ReadField<AppUpdateView>(window, "_updateView");
                TextBox address = FindTextBox(systemPage, "更新信息地址");
                TextBlock details = ReadField<TextBlock>(updateView, "_releaseDetails");
                details.Text = "新版本 · 1.0.1\n2026-10-14\n\n改进桌宠设置与窗口布局。\n修复若干问题并完善更新体验。\n更新后保留原有备忘、待办、提醒和应用设置。";
                details.Visibility = Visibility.Visible;
                ReadField<TextBlock>(updateView, "_message").Text = "发现新版本，可下载后安装。现有数据和设置会保留。";
                Button download = FindButton(systemPage, "下载更新");
                Button install = FindButton(systemPage, "安装更新并退出");
                download.Visibility = Visibility.Visible;
                using var layout = new DetachedLayout(window);
                foreach ((double width, double height, string previewName) in new[]
                    {
                        (window.MinWidth, window.MinHeight, "system-updates-minimum.png"),
                        (600d, 640d, "system-updates.png"), (600d, 850d, "system-updates-expanded.png")
                    })
                {
                    layout.Resize(width, height);
                    Assert.True(viewport.ExtentHeight > viewport.ViewportHeight);
                    Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 1);
                    foreach (FrameworkElement control in new FrameworkElement[]
                        { address, FindButton(systemPage, "保存更新地址"), FindButton(systemPage, "检查更新"), download })
                    {
                        control.BringIntoView();
                        layout.Update();
                        AssertWithin(control, viewport);
                        if (control == address && width == window.MinWidth)
                            layout.SavePreview("system-updates-minimum-address.png");
                    }
                    download.Visibility = Visibility.Collapsed;
                    install.Visibility = Visibility.Visible;
                    layout.Update();
                    install.BringIntoView();
                    layout.Update();
                    AssertWithin(install, viewport);
                    install.Visibility = Visibility.Collapsed;
                    download.Visibility = Visibility.Visible;
                    layout.Update();
                    viewport.ScrollToBottom();
                    layout.Update();
                    window.SelectPage("app-update");
                    layout.Update();
                    Assert.Equal(0, viewport.VerticalOffset);
                    layout.SavePreview(previewName);
                }
            }
            finally { window.Close(); }
        });
    }

    private static Grid ReadBody(CardWindow window) =>
        (Grid)typeof(CardWindow).GetProperty("Body", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static T ReadField<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void SetVisibleStatus(CardWindow window) =>
        typeof(CardWindow).GetMethod("SetStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, ["缩小后也要看得见的状态提示", true]);

    private static TextBox FindTextBox(DependencyObject parent, string name) =>
        Assert.Single(Descendants(parent).OfType<TextBox>(), textBox => AutomationProperties.GetName(textBox) == name);

    private static Button FindButton(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement parent) =>
        element.TransformToAncestor(parent).TransformBounds(new Rect(element.RenderSize));

    private static void AssertWithin(FrameworkElement element, FrameworkElement parent)
    {
        Assert.Equal(Visibility.Visible, element.Visibility);
        Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0);
        Rect bounds = Bounds(element, parent);
        Assert.True(bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= parent.ActualWidth + 1 && bounds.Bottom <= parent.ActualHeight + 1,
            $"{element.GetType().Name} 越出内容区：{bounds} / {parent.RenderSize}。");
    }

    private void RunWithStore(Action<DataStore> action)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.ContentResize.Tests-").FullName;
        try
        {
            var store = new DataStore(directory);
            store.Initialize();
            host.Run(() => action(store));
        }
        finally
        {
            if (Path.GetFileName(directory).StartsWith("Tuantuan.ContentResize.Tests-", StringComparison.Ordinal)) Directory.Delete(directory, true);
        }
    }

    private sealed class DetachedLayout : IDisposable
    {
        private readonly Window _window;
        private readonly Border _frame;

        internal DetachedLayout(Window window)
        {
            _window = window;
            Content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            _frame = new Border { Child = Content, Resources = window.Resources, Background = window.Background, UseLayoutRounding = true };
            _frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
            _frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        }

        internal FrameworkElement Content { get; }

        internal void Resize(double width, double height)
        {
            _window.Width = _frame.Width = width;
            _window.Height = _frame.Height = height;
            Update();
        }

        internal void Update()
        {
            _frame.Measure(new Size(_frame.Width, _frame.Height));
            _frame.Arrange(new Rect(0, 0, _frame.Width, _frame.Height));
            _frame.UpdateLayout();
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(_window).Handle);
        }

        internal void SavePreview(string filename)
        {
            string? directory = Environment.GetEnvironmentVariable("TUANTUAN_RESIZE_PREVIEW_DIR");
            if (string.IsNullOrWhiteSpace(directory)) return;
            Directory.CreateDirectory(directory);
            var bitmap = new RenderTargetBitmap((int)_frame.Width, (int)_frame.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(_frame);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(Path.Combine(directory, filename));
            encoder.Save(stream);
        }

        public void Dispose()
        {
            _frame.Child = null;
            _window.Content = Content;
        }
    }
}
