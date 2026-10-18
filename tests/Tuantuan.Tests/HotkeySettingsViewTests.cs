using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>快捷键编辑使用内存设置和模拟回调；不注册真实快捷键、不发送键盘输入。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class HotkeySettingsViewTests(HiddenWpfHost host)
{
    [Fact]
    public void SaveSettings_ValidDraft_MergesLatestSettingsAndNormalizesShortcut()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            Field(scenario.View, "备忘简洁视图").Text = "alt+ctrl+n";
            Assert.Equal(0, scenario.SaveCount);
            scenario.Settings = scenario.Settings with { PetX = 123, Volume = 0.7, IsMuted = true };
            AppSettings beforeSave = scenario.Settings;
            Click(scenario.View, "保存设置");
            Assert.Equal(beforeSave with { Hotkeys = beforeSave.Hotkeys with { Notes = "Ctrl+Alt+N" } }, scenario.Settings);
            Assert.Equal("Ctrl+Alt+N", Field(scenario.View, "备忘简洁视图").Text);
            Assert.Equal(1, scenario.SaveCount);
            Assert.Single(scenario.SuccessList);
        });
    }

    [Fact]
    public void ClearShortcut_ExplicitSave_DisablesOnlySelectedAction()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            AppSettings original = scenario.Settings;
            Button clear = Assert.Single(Descendants(scenario.View).OfType<Button>(), button =>
                AutomationProperties.GetName(button) == "清除待办简洁视图快捷键");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("", Field(scenario.View, "待办简洁视图").Text);
            Assert.Equal(original, scenario.Settings);
            Click(scenario.View, "保存设置");
            Assert.Equal(original with { Hotkeys = original.Hotkeys with { Todos = "" } }, scenario.Settings);
            Assert.Equal(1, scenario.SaveCount);
        });
    }

    [Fact]
    public void CancelAndRestoreDefaults_PreserveStoredSettingsUntilExplicitSave()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario(new AppSettings { Hotkeys = new HotkeySettings { Notes = "Ctrl+Alt+N", AiUsage = "" } });
            AppSettings original = scenario.Settings;
            Field(scenario.View, "备忘简洁视图").Text = "Ctrl+Alt+Q";
            Click(scenario.View, "取消更改");
            Assert.Equal("Ctrl+Alt+N", Field(scenario.View, "备忘简洁视图").Text);
            Click(scenario.View, "恢复默认");
            Assert.Equal("Ctrl+Alt+1", Field(scenario.View, "备忘简洁视图").Text);
            Assert.Equal("Ctrl+Alt+4", Field(scenario.View, "显示／隐藏 AI 用量").Text);
            Assert.Equal("Ctrl+Alt+F", Field(scenario.View, "文件快速搜索").Text);
            Assert.Equal("Ctrl+Alt+D", Field(scenario.View, "桌面文件夹").Text);
            Assert.Equal(original, scenario.Settings);
            Assert.Equal(0, scenario.SaveCount);
            Click(scenario.View, "保存设置");
            Assert.Equal(new HotkeySettings(), scenario.Settings.Hotkeys);
            Assert.Equal(1, scenario.SaveCount);
        });
    }

    [Fact]
    public void SaveSettings_DuplicateShortcut_ReportsErrorAndKeepsDraft()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            AppSettings original = scenario.Settings;
            Field(scenario.View, "备忘简洁视图").Text = "Ctrl+Alt+2";
            Click(scenario.View, "保存设置");
            Assert.Equal(original, scenario.Settings);
            Assert.Equal(0, scenario.SaveCount);
            Assert.Empty(scenario.SuccessList);
            Assert.True(scenario.FeedbackList[^1].IsError);
            Assert.Contains("相同快捷键", scenario.FeedbackList[^1].Message);
            Assert.Equal("Ctrl+Alt+2", Field(scenario.View, "备忘简洁视图").Text);
        });
    }

    [Fact]
    public void SaveSettings_SystemConflict_ReportsErrorAndRetainsStoredSettings()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario { SaveFailure = new InvalidOperationException("快捷键已被其他程序占用，请换一个组合。") };
            AppSettings original = scenario.Settings;
            Field(scenario.View, "提醒简洁视图").Text = "Ctrl+Alt+R";
            Click(scenario.View, "保存设置");
            Assert.Equal(original, scenario.Settings);
            Assert.Empty(scenario.SuccessList);
            Assert.True(scenario.FeedbackList[^1].IsError);
            Assert.Contains("已被其他程序占用", scenario.FeedbackList[^1].Message);
            Assert.Equal("Ctrl+Alt+R", Field(scenario.View, "提醒简洁视图").Text);
        });
    }

    [Fact]
    public void FileSearchShortcut_EditAndClear_PreservesOtherActions()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            AppSettings original = scenario.Settings;
            TextBox searchEditor = Field(scenario.View, "文件快速搜索");
            Assert.Equal("Ctrl+Alt+F", searchEditor.Text);
            searchEditor.Text = "alt+ctrl+s";

            Click(scenario.View, "保存设置");

            Assert.Equal(original with { Hotkeys = original.Hotkeys with { FileSearch = "Ctrl+Alt+S" } }, scenario.Settings);
            Assert.Equal("Ctrl+Alt+S", searchEditor.Text);
            Button clear = Assert.Single(Descendants(scenario.View).OfType<Button>(), button =>
                AutomationProperties.GetName(button) == "清除文件快速搜索快捷键");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Ctrl+Alt+S", scenario.Settings.Hotkeys.FileSearch);
            Click(scenario.View, "保存设置");
            Assert.Equal(original with { Hotkeys = original.Hotkeys with { FileSearch = "" } }, scenario.Settings);
            Assert.DoesNotContain(scenario.Settings.Hotkeys.ParseBindings(), binding => binding.Action == "file-search");
        });
    }

    [Fact]
    public void FileSearchShortcut_DuplicatesExistingAction_KeepsStoredSettingsAndDraft()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            AppSettings original = scenario.Settings;
            TextBox searchEditor = Field(scenario.View, "文件快速搜索");
            searchEditor.Text = original.Hotkeys.Todos;

            Click(scenario.View, "保存设置");

            Assert.Equal(original, scenario.Settings);
            Assert.Equal(0, scenario.SaveCount);
            Assert.Equal(original.Hotkeys.Todos, searchEditor.Text);
            Assert.True(scenario.FeedbackList[^1].IsError);
            Assert.Contains("待办和文件快速搜索", scenario.FeedbackList[^1].Message);
        });
    }

    [Fact]
    public void DesktopFoldersShortcut_EditAndClear_PreservesOtherActions()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            AppSettings original = scenario.Settings;
            TextBox foldersEditor = Field(scenario.View, "桌面文件夹");
            Assert.Equal("Ctrl+Alt+D", foldersEditor.Text);
            foldersEditor.Text = "alt+ctrl+g";

            Click(scenario.View, "保存设置");

            Assert.Equal(original with { Hotkeys = original.Hotkeys with { DesktopFolders = "Ctrl+Alt+G" } }, scenario.Settings);
            Assert.Equal("Ctrl+Alt+G", foldersEditor.Text);
            Button clear = Assert.Single(Descendants(scenario.View).OfType<Button>(), button =>
                AutomationProperties.GetName(button) == "清除桌面文件夹快捷键");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Ctrl+Alt+G", scenario.Settings.Hotkeys.DesktopFolders);
            Click(scenario.View, "保存设置");
            Assert.Equal(original with { Hotkeys = original.Hotkeys with { DesktopFolders = "" } }, scenario.Settings);
            Assert.DoesNotContain(scenario.Settings.Hotkeys.ParseBindings(), binding => binding.Action == "desktop-folders");
        });
    }

    [Fact]
    public void DesktopFoldersShortcut_DuplicatesFileSearch_KeepsStoredSettingsAndDraft()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            AppSettings original = scenario.Settings;
            TextBox foldersEditor = Field(scenario.View, "桌面文件夹");
            foldersEditor.Text = "alt+control+f";

            Click(scenario.View, "保存设置");

            Assert.Equal(original, scenario.Settings);
            Assert.Equal(0, scenario.SaveCount);
            Assert.Equal("alt+control+f", foldersEditor.Text);
            Assert.True(scenario.FeedbackList[^1].IsError);
            Assert.Contains("文件快速搜索和桌面文件夹", scenario.FeedbackList[^1].Message);
        });
    }

    [Fact]
    public void CaptureFocus_TransitionsAndDispose_AlwaysRestoresGlobalHotkeys()
    {
        host.Run(() =>
        {
            using var scenario = new Scenario();
            TextBox notes = Field(scenario.View, "备忘简洁视图");
            TextBox todos = Field(scenario.View, "待办简洁视图");
            Assert.Equal(HotkeySettingsView.CaptureTag, notes.Tag);
            Assert.True(notes.IsReadOnly);
            RaiseFocus(notes, Keyboard.GotKeyboardFocusEvent, null, notes);
            RaiseFocus(notes, Keyboard.LostKeyboardFocusEvent, notes, todos);
            RaiseFocus(todos, Keyboard.GotKeyboardFocusEvent, notes, todos);
            Assert.Equal(new[] { true }, scenario.CaptureList);
            RaiseFocus(todos, Keyboard.LostKeyboardFocusEvent, todos, null);
            Assert.Equal(new[] { true, false }, scenario.CaptureList);
            RaiseFocus(notes, Keyboard.GotKeyboardFocusEvent, null, notes);
            scenario.View.Dispose();
            scenario.View.Dispose();
            Assert.Equal(new[] { true, false, true, false }, scenario.CaptureList);
            Assert.Equal(0, scenario.SaveCount);
        });
    }

    [Theory]
    [InlineData("light", 440)]
    [InlineData("dark", 440)]
    [InlineData("light", 220)]
    [InlineData("dark", 220)]
    public void HotkeyPage_ThemesAndNarrowLayout_RendersWithoutHorizontalOverflow(string skinId, int height)
    {
        host.Run(() =>
        {
            SystemSkin.Apply(Application.Current, skinId, systemUsesLightTheme: skinId == "light");
            using var scenario = new Scenario();
            var window = new CardWindow("设置", "", "#F5F4EF");
            SettingsEditor.ApplyTheme(window);
            var frame = new Border
            {
                Width = 312, Height = height, Child = scenario.View, Resources = window.Resources,
                Background = window.Background, UseLayoutRounding = true
            };
            try
            {
                frame.Measure(new Size(frame.Width, frame.Height));
                frame.Arrange(new Rect(0, 0, frame.Width, frame.Height));
                frame.UpdateLayout();
                ScrollViewer viewport = Assert.Single(Descendants(scenario.View).OfType<ScrollViewer>());
                Assert.True(viewport.ViewportHeight > 0 && viewport.ViewportWidth > 0);
                Assert.True(viewport.ExtentWidth <= viewport.ViewportWidth + 0.5);
                foreach (TextBox editor in Descendants(scenario.View).OfType<TextBox>())
                {
                    Assert.True(editor.ActualWidth > 100);
                    Assert.Same(editor.FindResource("InkBrush"), editor.Foreground);
                }
                foreach (Button button in Descendants(scenario.View).OfType<Button>())
                {
                    Rect bounds = button.TransformToAncestor(frame).TransformBounds(new Rect(button.RenderSize));
                    Assert.True(bounds.Left >= -0.5 && bounds.Right <= frame.ActualWidth + 0.5);
                }
                string outputDirectory = Path.Combine(FindWorkspaceRoot(), "artifacts", "hotkey-previews");
                Directory.CreateDirectory(outputDirectory);
                var bitmap = new RenderTargetBitmap((int)frame.Width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(frame);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using FileStream stream = File.Create(Path.Combine(outputDirectory, $"hotkeys-{skinId}-{height}.png"));
                encoder.Save(stream);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.Equal(0, scenario.SaveCount);
            }
            finally
            {
                frame.Child = null;
                window.Close();
                SystemSkin.Apply(Application.Current, "light");
            }
        });
    }

    private static TextBox Field(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<TextBox>(), editor => AutomationProperties.GetName(editor) == caption + "快捷键");

    private static void Click(DependencyObject parent, string caption) =>
        Assert.Single(Descendants(parent).OfType<Button>(), button => Equals(button.Content, caption))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void RaiseFocus(TextBox editor, RoutedEvent routedEvent, IInputElement? oldFocus, IInputElement? newFocus) =>
        editor.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, oldFocus, newFocus) { RoutedEvent = routedEvent });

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
        throw new DirectoryNotFoundException("找不到团团工作区。");
    }

    private sealed class Scenario : IDisposable
    {
        internal Scenario(AppSettings? settings = null)
        {
            Settings = settings ?? new AppSettings();
            View = new HotkeySettingsView(() => Settings, SaveSettings,
                (message, isError) => FeedbackList.Add((message, isError)), SuccessList.Add, CaptureList.Add);
        }

        internal AppSettings Settings { get; set; }
        internal HotkeySettingsView View { get; }
        internal int SaveCount { get; private set; }
        internal Exception? SaveFailure { get; init; }
        internal List<(string Message, bool IsError)> FeedbackList { get; } = [];
        internal List<string> SuccessList { get; } = [];
        internal List<bool> CaptureList { get; } = [];

        private void SaveSettings(AppSettings settings)
        {
            if (SaveFailure is not null) throw SaveFailure;
            Settings = settings;
            SaveCount++;
        }

        public void Dispose() => View.Dispose();
    }
}
