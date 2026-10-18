using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证设置分页和原有交互；仅使用隔离数据与隐藏控件，不打开页面或播放声音。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SettingsWindowTests(HiddenWpfHost host)
{
    #region 分页与设置交互

    /// <summary>旧设置中的全屏隐藏字段可安全忽略，其他已保存选项继续生效。</summary>
    [Fact]
    public void AppSettings_DeserializeLegacyFullscreenSetting_PreservesOtherSettings()
    {
        AppSettings? settings = JsonSerializer.Deserialize<AppSettings>(
            """{"HideInFullscreen":true,"PetSize":180,"PetX":71,"PetY":91,"IsTopmost":false,"IsMuted":true}""");

        Assert.Equal(new AppSettings { PetSize = 180, PetX = 71, PetY = 91, IsTopmost = false, IsMuted = true }, settings);
    }

    /// <summary>分类和切换不应保存设置、触发预览或打开其他窗口。</summary>
    [Fact]
    public void SettingsWindow_SwitchTabs_SeparatesCategoriesWithoutSideEffects()
    {
        using var context = new SettingsContext();
        host.Run(() =>
        {
            SettingsWindow window = context.CreateWindow();
            try
            {
                TabControl tabs = FindTabs(window);
                TabItem[] pageArray = tabs.Items.Cast<TabItem>().ToArray();
                Assert.Equal(new[] { "桌宠", "提示音", "AI 模型", "语音", "系统", "皮肤", "快捷键" }, pageArray.Select(page => page.Header));
                Assert.Equal(0, tabs.SelectedIndex);
                Assert.Equal(7, pageArray.Select(page => FindViewport(page)).Distinct().Count());
                Assert.NotNull(FindCheck(pageArray[0], "桌宠置顶"));
                Assert.DoesNotContain(Descendants(pageArray[0]).OfType<CheckBox>(),
                    check => AutomationProperties.GetName(check) == "全屏时自动隐藏桌宠");
                Assert.NotNull(FindCheck(pageArray[1], "静音"));
                Assert.IsType<AiSettingsView>(pageArray[2].Content);
                Assert.IsType<SpeechSettingsView>(pageArray[3].Content);
                Assert.IsType<HotkeySettingsView>(pageArray[6].Content);
                Assert.NotNull(FindCheck(pageArray[4], "登录 Windows 后启动团团"));
                AppSettings original = context.Settings;

                foreach (TabItem page in pageArray.Reverse()) tabs.SelectedItem = page;

                Assert.Equal(original, context.Settings);
                Assert.Equal(0, context.SaveCount);
                Assert.Empty(context.AnimationList);
                Assert.Empty(context.SymbolList);
                Assert.Empty(context.SoundList);
                Assert.Equal(0, context.RestoreCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>返回桌宠分页后保留选择，并把选择的标识传给各自预览回调。</summary>
    [Fact]
    public void PreviewSelections_AfterSwitchingTabs_RetainValuesAndInvokeMatchingCallbacks()
    {
        using var context = new SettingsContext();
        host.Run(() =>
        {
            SettingsWindow window = context.CreateWindow();
            try
            {
                TabControl tabs = FindTabs(window);
                TabItem petPage = Assert.IsType<TabItem>(tabs.Items[0]);
                ComboBox[] pickerArray = Descendants(petPage).OfType<ComboBox>().ToArray();
                Assert.Equal(2, pickerArray.Length);
                pickerArray[0].SelectedValue = "happy";
                pickerArray[1].SelectedValue = "heart";
                tabs.SelectedIndex = 1;
                tabs.SelectedIndex = 0;

                foreach (ComboBox picker in pickerArray)
                    Click(FindButton(Assert.IsType<DockPanel>(picker.Parent), "预览"));

                Assert.Equal("happy", pickerArray[0].SelectedValue);
                Assert.Equal("heart", pickerArray[1].SelectedValue);
                Assert.Equal(new[] { "happy" }, context.AnimationList);
                Assert.Equal(new[] { "heart" }, context.SymbolList);
                Assert.Empty(context.SoundList);
                Assert.Equal(0, context.SaveCount);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>AI 和语音入口切换到原位编辑页，并保留未保存的输入。</summary>
    [Fact]
    public void SelectPage_AiAndSpeech_EmbedsEditorsAndRetainsUnsavedValues()
    {
        using var context = new SettingsContext();
        host.Run(() =>
        {
            SettingsWindow window = context.CreateWindow();
            try
            {
                TabControl tabs = FindTabs(window);
                window.SelectPage("ai-settings");
                Assert.Equal(2, tabs.SelectedIndex);
                TabItem aiPage = Assert.IsType<TabItem>(tabs.SelectedItem);
                TextBox model = Assert.Single(Descendants(aiPage).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == "模型名称");
                model.Text = "unsaved-test-model";
                window.SelectPage("speech-settings");
                Assert.Equal(3, tabs.SelectedIndex);
                TabItem speechPage = Assert.IsType<TabItem>(tabs.SelectedItem);
                TextBox rate = Assert.Single(Descendants(speechPage).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == "Windows 语速（-10–10）");
                rate.Text = "-3";
                window.SelectPage("ai-settings");
                Assert.Same(aiPage, tabs.SelectedItem);
                Assert.Equal("unsaved-test-model", model.Text);
                window.SelectPage("speech-settings");
                Assert.Same(speechPage, tabs.SelectedItem);
                Assert.Equal("-3", rate.Text);
                // 普通设置入口保留当前分页，不重建编辑器。
                window.SelectPage("settings");
                Assert.Same(speechPage, tabs.SelectedItem);
                Assert.DoesNotContain(Descendants(aiPage).OfType<Button>(), button => Equals(button.Content, "语音设置"));
                Assert.DoesNotContain(Descendants(speechPage).OfType<Button>(), button => Equals(button.Content, "关闭"));
                window.SelectPage("hotkey-settings");
                Assert.Equal(6, tabs.SelectedIndex);
                Assert.IsType<HotkeySettingsView>(((TabItem)tabs.SelectedItem).Content);
                window.SelectPage("app-update");
                Assert.Equal(4, tabs.SelectedIndex);
                Assert.Single(Descendants((TabItem)tabs.SelectedItem).OfType<AppUpdateView>());
                Assert.NotNull(FindButton((TabItem)tabs.SelectedItem, "检查更新"));
                Assert.Equal(0, context.SaveCount);
                Assert.Empty(context.SoundList);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>一个编辑页的校验反馈不能覆盖另一个编辑页，返回时仍能看到对应问题。</summary>
    [Fact]
    public void EditorValidation_AcrossTabs_RetainsIndependentStatus()
    {
        using var context = new SettingsContext();
        host.Run(() =>
        {
            SettingsWindow window = context.CreateWindow();
            try
            {
                TabControl tabs = FindTabs(window);
                window.SelectPage("ai-settings");
                TabItem ai = Assert.IsType<TabItem>(tabs.SelectedItem);
                Assert.Single(Descendants(ai).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == "超时（秒）").Text = "invalid";
                Click(FindButton(ai, "保存设置"));
                TextBlock status = (TextBlock)typeof(CardWindow).GetProperty("StatusText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
                string aiError = status.Text;
                Assert.Contains("整数", aiError);

                window.SelectPage("speech-settings");
                Assert.Empty(status.Text);
                TabItem speech = Assert.IsType<TabItem>(tabs.SelectedItem);
                Assert.Single(Descendants(speech).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == "Windows 语速（-10–10）").Text = "invalid";
                Click(FindButton(speech, "保存设置"));
                string speechError = status.Text;
                Assert.Contains("语速", speechError);
                Assert.NotEqual(aiError, speechError);

                window.SelectPage("ai-settings");
                Assert.Equal(aiError, status.Text);
                window.SelectPage("speech-settings");
                Assert.Equal(speechError, status.Text);
                Assert.Equal(0, context.SaveCount);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>跨分页修改仍即时保存，并合并最新设置而不是覆盖其他字段。</summary>
    [Fact]
    public void ChangeSettings_AcrossTabs_SavesImmediatelyAndPreservesOtherCurrentValues()
    {
        using var context = new SettingsContext();
        context.Settings = new AppSettings { PetSize = 130, PetX = 71, PetY = 91, HasPlayedWelcome = true };
        host.Run(() =>
        {
            SettingsWindow window = context.CreateWindow();
            try
            {
                TabControl tabs = FindTabs(window);
                TabItem petPage = Assert.IsType<TabItem>(tabs.Items[0]);
                Slider size = Assert.Single(Descendants(petPage).OfType<Slider>());
                size.Value = 180;
                Assert.Equal(180, context.Settings.PetSize);
                Assert.Equal(1, context.SaveCount);

                tabs.SelectedIndex = 1;
                TabItem soundPage = Assert.IsType<TabItem>(tabs.SelectedItem);
                CheckBox mute = FindCheck(soundPage, "静音");
                SetCheck(mute, true);
                Assert.True(context.Settings.IsMuted);
                Assert.Equal(2, context.SaveCount);
                CheckBox quiet = FindCheck(soundPage, "免打扰");
                SetCheck(quiet, true);
                Assert.True(context.Settings.DoNotDisturb);
                Assert.Equal(3, context.SaveCount);

                // 模拟桌宠在设置页打开期间移动；后续音量保存必须读取最新快照。
                context.Settings = context.Settings with { PetY = 222 };
                AppSettings beforeVolume = context.Settings;
                Slider volume = Assert.Single(Descendants(soundPage).OfType<Slider>());
                volume.Value = 0.65;
                Assert.Equal(beforeVolume with { Volume = 0.65 }, context.Settings);
                Assert.Equal(4, context.SaveCount);

                tabs.SelectedIndex = 3;
                tabs.SelectedIndex = 0;
                Assert.Equal(180, size.Value);
                tabs.SelectedIndex = 1;
                Assert.True(mute.IsChecked);
                Assert.True(quiet.IsChecked);
                Assert.Equal(0.65, volume.Value);
                Assert.Equal(4, context.SaveCount);
                Assert.Empty(context.SoundList);
            }
            finally { window.Close(); }
        });
    }

    #endregion

    /// <summary>显式保存快捷键使用专用回调，未改动组合也能重试系统注册。</summary>
    [Fact]
    public void SaveHotkeys_UnchangedDraft_UsesDedicatedSaveCallback()
    {
        using var context = new SettingsContext();
        host.Run(() =>
        {
            int hotkeySaveCount = 0;
            SettingsWindow window = context.CreateWindow(_ => hotkeySaveCount++);
            try
            {
                window.SelectPage("hotkey-settings");
                TabControl tabs = FindTabs(window);
                Click(FindButton((TabItem)tabs.SelectedItem, "保存设置"));
                Assert.Equal(1, hotkeySaveCount);
                Assert.Equal(0, context.SaveCount);
            }
            finally { window.Close(); }
        });
    }
    #region 最小尺寸布局

    /// <summary>逐个选中分页，验证最小窗口内页头可见且滚动区域没有超出正文。</summary>
    [Fact]
    public void SettingsWindow_MinimumSize_KeepsAllTabHeadersAndSelectedViewportWithinBounds()
    {
        using var context = new SettingsContext();
        host.Run(() =>
        {
            SettingsWindow window = context.CreateWindow();
            FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            var frame = new Border
            {
                Width = window.MinWidth, Height = window.MinHeight,
                Child = content, Resources = window.Resources, UseLayoutRounding = true
            };
            frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
            frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
            try
            {
                TabControl tabs = FindTabs(content);
                TabItem[] pageArray = tabs.Items.Cast<TabItem>().ToArray();
                var scrollViewerSet = new HashSet<ScrollViewer>();
                foreach (TabItem page in pageArray)
                {
                    tabs.SelectedItem = page;
                    frame.Measure(new Size(frame.Width, frame.Height));
                    frame.Arrange(new Rect(0, 0, frame.Width, frame.Height));
                    frame.UpdateLayout();

                    Rect tabBounds = new(tabs.RenderSize);
                    Assert.True(tabBounds.Width > 0 && tabBounds.Height > 0);
                    Assert.All(pageArray, header =>
                    {
                        Assert.Equal(Visibility.Visible, header.Visibility);
                        Assert.True(header.ActualWidth > 0 && header.ActualHeight > 0);
                        AssertWithinBounds(header, tabs, tabBounds);
                    });

                    ScrollViewer viewport = FindViewport(page);
                    Assert.True(scrollViewerSet.Add(viewport), "每个分页应拥有独立滚动区域。");
                    Assert.Same(page.Content, tabs.SelectedContent);
                    Assert.True(viewport.ViewportWidth > 0 && viewport.ViewportHeight > 0);
                    Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 0.5, "分页内容不应横向溢出。");
                    AssertWithinBounds(viewport, tabs, tabBounds);
                    ContentPresenter contentHost = Assert.IsType<ContentPresenter>(tabs.Template.FindName("PART_SelectedContentHost", tabs));
                    FrameworkElement contentArea = Assert.IsAssignableFrom<FrameworkElement>(VisualTreeHelper.GetParent(contentHost));
                    Rect hostBounds = contentHost.TransformToAncestor(contentArea).TransformBounds(new Rect(contentHost.RenderSize));
                    Assert.True(Math.Abs(hostBounds.Left) <= 0.5 && Math.Abs(hostBounds.Top) <= 0.5
                        && Math.Abs(hostBounds.Width - contentArea.ActualWidth) <= 0.5
                        && Math.Abs(hostBounds.Height - contentArea.ActualHeight) <= 0.5,
                        "选中页的内容容器应从左上角填满可用区域，不能按内容自然大小居中。");
                    FrameworkElement pageContent = Assert.IsAssignableFrom<FrameworkElement>(page.Content);
                    Rect pageInHost = pageContent.TransformToAncestor(contentHost).TransformBounds(new Rect(pageContent.RenderSize));
                    Assert.True(Math.Abs(pageInHost.Left) <= 0.5 && Math.Abs(pageInHost.Top) <= 0.5
                        && Math.Abs(pageInHost.Width - contentHost.ActualWidth) <= 0.5
                        && Math.Abs(pageInHost.Height - contentHost.ActualHeight) <= 0.5,
                        "每个选中分页应填满内容容器并与顶部对齐。");
                    if (page == pageArray[0])
                    {
                        TextBlock sizeLabel = Assert.Single(Descendants(viewport).OfType<TextBlock>(),
                            label => label.Text.StartsWith("团团的大小 · ", StringComparison.Ordinal));
                        Assert.Equal(FontWeights.Normal, sizeLabel.FontWeight);
                    }
                    double headerBottom = pageArray.Max(header => header.TransformToAncestor(tabs)
                        .TransformBounds(new Rect(header.RenderSize)).Bottom);
                    Rect viewportBounds = viewport.TransformToAncestor(tabs).TransformBounds(new Rect(viewport.RenderSize));
                    Assert.True(viewportBounds.Top >= headerBottom, "页签导航不应与设置内容重叠。");
                }
                Assert.Equal(0, context.SaveCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally
            {
                frame.Child = null;
                window.Content = content;
                window.Close();
            }
        });
    }

    #endregion

    #region 隔离测试辅助

    private static TabControl FindTabs(DependencyObject parent) => Assert.Single(Descendants(parent).OfType<TabControl>());

    private static ScrollViewer FindViewport(TabItem page) => Assert.Single(Descendants(page).OfType<ScrollViewer>());

    private static CheckBox FindCheck(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<CheckBox>(), check => AutomationProperties.GetName(check) == caption);

    private static Button FindButton(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SetCheck(CheckBox check, bool value)
    {
        check.IsChecked = value;
        check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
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

    private static void AssertWithinBounds(FrameworkElement element, FrameworkElement parent, Rect parentBounds)
    {
        Rect bounds = element.TransformToAncestor(parent).TransformBounds(new Rect(element.RenderSize));
        Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5
            && bounds.Right <= parentBounds.Right + 0.5 && bounds.Bottom <= parentBounds.Bottom + 0.5,
            $"{element.GetType().Name} 超出设置分页边界：{bounds} / {parentBounds}。");
    }

    private sealed class SettingsContext : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanSettingsWindowTests");
        private readonly string _directory;
        private readonly DataStore _store;
        private readonly AiClient _client = new();

        internal SettingsContext()
        {
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            _store = new DataStore(_directory);
            _store.Initialize();
        }

        internal AppSettings Settings { get; set; } = new();
        internal int SaveCount { get; private set; }
        internal int RestoreCount { get; private set; }
        internal List<string> AnimationList { get; } = [];
        internal List<string> SymbolList { get; } = [];
        internal List<string> SoundList { get; } = [];

        internal SettingsWindow CreateWindow(Action<AppSettings>? saveHotkeys = null) => new(_store, () => Settings,
            settings => { Settings = settings; SaveCount++; },
            key => { SoundList.Add(key); return Task.FromResult(SoundService.PlaybackCompletedMessage); },
            AnimationList.Add, ["idle", "happy"], _ => RestoreCount++,
            ["ellipsis", "heart"], SymbolList.Add, _client, getWindowsVoices: () => [], saveHotkeys: saveHotkeys);

        public void Dispose()
        {
            _client.Dispose();
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }

    #endregion
}
