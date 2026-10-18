using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离数据库和隐藏 WPF 控件验证语音配置；不显示窗口，不访问语音服务。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SpeechSettingsWindowTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void SaveSettings_AutoPlayChoices_PersistIndependentlyAfterReopening(bool autoPlayChatReplies, bool autoPlayTranslations)
    {
        using var data = new IsolatedData();
        data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings
        {
            AutoPlayChatReplies = !autoPlayChatReplies, AutoPlayTranslations = !autoPlayTranslations
        });
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Assert.Equal(!autoPlayChatReplies, Field<CheckBox>(window, "_autoPlayChatReplies").IsChecked);
                Assert.Equal(!autoPlayTranslations, Field<CheckBox>(window, "_autoPlayTranslations").IsChecked);
                Field<CheckBox>(window, "_autoPlayChatReplies").IsChecked = autoPlayChatReplies;
                Field<CheckBox>(window, "_autoPlayTranslations").IsChecked = autoPlayTranslations;
                Save(window);
                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal(autoPlayChatReplies, saved.AutoPlayChatReplies);
                Assert.Equal(autoPlayTranslations, saved.AutoPlayTranslations);
                Assert.Empty(saved.ProtectedApiKey);
            }
            finally { window.Close(); }

            var reopened = CreateWindow(new DataStore(data.Store.DataDirectory));
            try
            {
                Assert.Equal(autoPlayChatReplies, Field<CheckBox>(reopened, "_autoPlayChatReplies").IsChecked);
                Assert.Equal(autoPlayTranslations, Field<CheckBox>(reopened, "_autoPlayTranslations").IsChecked);
            }
            finally { reopened.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpeechSettingsWindow_NewOrLegacySettings_DefaultsAutoPlayToOff(bool hasLegacySettings)
    {
        using var data = new IsolatedData();
        if (hasLegacySettings)
        {
            data.Store.SetSetting(SpeechSettings.SettingsKey, new
            {
                BaseUrl = "https://legacy-speech.example.com/v1", Model = "legacy-model", Voice = "legacy-voice",
                ProtectedApiKey = "", Speed = 1.25, TimeoutSeconds = 90
            });
        }
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Assert.False(Field<CheckBox>(window, "_autoPlayChatReplies").IsChecked);
                Assert.False(Field<CheckBox>(window, "_autoPlayTranslations").IsChecked);
                Assert.Equal(SpeechProvider.Windows, Field<ComboBox>(window, "_provider").SelectedValue);
                Save(window);
                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings
                {
                    AutoPlayChatReplies = true, AutoPlayTranslations = true
                });
                Assert.False(saved.AutoPlayChatReplies);
                Assert.False(saved.AutoPlayTranslations);
                if (hasLegacySettings)
                {
                    Assert.Equal("legacy-model", saved.Model);
                    Assert.Equal("legacy-voice", saved.Voice);
                }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveSettings_IndependentSpeechKey_ProtectsSecretAndPreservesChatSettings()
    {
        using var data = new IsolatedData();
        var chatSettings = new AiSettings
        {
            Cloud = new AiEndpoint { BaseUrl = "https://chat.example.com/v1", Model = "chat-model", ProtectedApiKey = AiSecret.Protect("fake-chat-secret") }
        };
        data.Store.SetSetting(AiSettingsWindow.SettingsKey, chatSettings);
        data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { Provider = SpeechProvider.OpenAi });
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Field<TextBox>(window, "_baseUrl").Text = " https://speech.example.com/v1 ";
                Field<TextBox>(window, "_model").Text = " speech-model ";
                Field<TextBox>(window, "_voice").Text = " voice-a ";
                Field<TextBox>(window, "_speed").Text = "1.25";
                Field<TextBox>(window, "_timeout").Text = "90";
                Field<PasswordBox>(window, "_apiKey").Password = "fake-speech-secret";
                Save(window);

                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal("https://speech.example.com/v1", saved.BaseUrl);
                Assert.Equal("speech-model", saved.Model);
                Assert.Equal("voice-a", saved.Voice);
                Assert.Equal(1.25, saved.Speed);
                Assert.Equal(90, saved.TimeoutSeconds);
                Assert.Equal("fake-speech-secret", AiSecret.Unprotect(saved.ProtectedApiKey));
                Assert.DoesNotContain("fake-speech-secret", JsonSerializer.Serialize(saved));
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Assert.Equal(chatSettings, data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()));
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveSettings_BlankKey_PreservesSavedKeyUntilExplicitlyCleared()
    {
        using var data = new IsolatedData();
        SpeechSettings original = new() { Provider = SpeechProvider.OpenAi, ProtectedApiKey = AiSecret.Protect("fake-retained-secret") };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Field<TextBox>(window, "_baseUrl").Text = original.BaseUrl + "/";
                Field<TextBox>(window, "_voice").Text = "voice-b";
                Save(window);
                SpeechSettings retained = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal(original.ProtectedApiKey, retained.ProtectedApiKey);
                Assert.Equal("voice-b", retained.Voice);
                Field<CheckBox>(window, "_clearKey").IsChecked = true;
                Save(window);
                Assert.Empty(data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()).ProtectedApiKey);
                Assert.False(Field<CheckBox>(window, "_clearKey").IsChecked);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("https://other.example.com/v1", false)]
    [InlineData("https://speech.example.com/V1", true)]
    public void SaveSettings_ChangedEndpoint_RequiresExplicitCredentialReplacement(string address, bool replaceKey)
    {
        using var data = new IsolatedData();
        SpeechSettings original = new()
        {
            Provider = SpeechProvider.OpenAi, BaseUrl = "https://speech.example.com/v1", ProtectedApiKey = AiSecret.Protect("fake-original-secret")
        };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Field<TextBox>(window, "_baseUrl").Text = address;
                Save(window);
                Assert.Equal(original, data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
                Assert.Contains("重新填写密钥", Status(window).Text);
                if (replaceKey) Field<PasswordBox>(window, "_apiKey").Password = "fake-replacement-secret";
                else Field<CheckBox>(window, "_clearKey").IsChecked = true;
                Save(window);
                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal(address, saved.BaseUrl);
                Assert.Equal(replaceKey ? "fake-replacement-secret" : "", AiSecret.Unprotect(saved.ProtectedApiKey));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("_speed", "NaN")]
    [InlineData("_speed", "Infinity")]
    [InlineData("_speed", "0.24")]
    [InlineData("_speed", "4.01")]
    [InlineData("_speed", "1,25")]
    [InlineData("_timeout", "9")]
    [InlineData("_timeout", "601")]
    [InlineData("_timeout", "12.5")]
    [InlineData("_model", " ")]
    [InlineData("_voice", " ")]
    [InlineData("_baseUrl", "http://speech.example.com/v1")]
    public void SaveSettings_InvalidField_ReportsFailureWithoutChangingStoredSettings(string fieldName, string value)
    {
        using var data = new IsolatedData();
        var original = new SpeechSettings { Provider = SpeechProvider.OpenAi };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Field<TextBox>(window, fieldName).Text = value;
                Save(window);
                Assert.Equal(original, data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
                Assert.Equal(Visibility.Visible, Status(window).Visibility);
                Assert.Contains("语音设置未保存", Status(window).Text);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Close_UnsavedFields_DiscardsChangesAndClearsPassword()
    {
        using var data = new IsolatedData();
        var original = new SpeechSettings { Provider = SpeechProvider.OpenAi };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            Field<TextBox>(window, "_model").Text = "unsaved-model";
            PasswordBox password = Field<PasswordBox>(window, "_apiKey");
            password.Password = "fake-unsaved-secret";
            window.Close();
            Assert.Empty(password.Password);
            Assert.Equal(original, data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
        });
    }

    [Theory]
    [InlineData(420, 660, false)]
    [InlineData(320, 400, false)]
    [InlineData(420, 660, true)]
    [InlineData(320, 400, true)]
    public void SpeechSettingsWindow_HiddenLayout_KeepsActionsOutsideScrollableForm(double width, double height, bool hasLongVoiceName)
    {
        using var data = new IsolatedData();
        string longVoiceName = "Windows Chinese Voice " + new string('声', 160);
        WindowsSpeechVoice[] voiceArray = hasLongVoiceName ? [new("voice-long", longVoiceName, "zh-CN")] : [];
        if (hasLongVoiceName)
            data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { WindowsVoiceId = "voice-long" });
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store, () => voiceArray);
            window.Width = width;
            window.Height = height;
            FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            Border? frame = null;
            try
            {
                // 保存成功显示顶部浮层，正文和底部操作仍保持原布局。
                Save(window);
                window.Content = null;
                // 脱离 Window 后仍保留其 DPI 取整设置，避免父视口与控件使用不同的像素边界。
                frame = new Border
                {
                    Width = width, Height = height, Child = content, Resources = window.Resources,
                    UseLayoutRounding = window.UseLayoutRounding, SnapsToDevicePixels = window.SnapsToDevicePixels
                };
                frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
                frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
                frame.Measure(new Size(width, height));
                frame.Arrange(new Rect(0, 0, width, height));
                frame.UpdateLayout();

                Grid body = Assert.IsType<Grid>(window.Editor.Content);
                SpeechSettingsLayout editorView = Assert.IsType<SpeechSettingsLayout>(Assert.Single(body.Children.Cast<UIElement>()));
                DockPanel layout = Assert.IsType<DockPanel>(editorView.Content);
                ScrollViewer scroll = Assert.Single(layout.Children.OfType<ScrollViewer>());
                ScrollContentPresenter viewport = Assert.IsType<ScrollContentPresenter>(scroll.Template.FindName("PART_ScrollContentPresenter", scroll));
                Rect viewportBounds = viewport.TransformToAncestor(scroll).TransformBounds(new Rect(viewport.RenderSize));
                DockPanel actions = Assert.Single(layout.Children.OfType<DockPanel>());
                Rect scrollBounds = scroll.TransformToAncestor(layout).TransformBounds(new Rect(scroll.RenderSize));
                Rect actionBounds = actions.TransformToAncestor(layout).TransformBounds(new Rect(actions.RenderSize));
                Assert.True(scroll.ViewportHeight > 0);
                Assert.True(scrollBounds.Bottom <= actionBounds.Top + 0.1);
                Assert.True(actionBounds.Bottom <= layout.ActualHeight + 0.1);
                Assert.All(actions.Children.OfType<Button>().Where(button => button.Visibility == Visibility.Visible),
                    button => Assert.True(button.ActualWidth > 0 && button.ActualHeight > 0));
                Assert.True(Field<TextBox>(window, "_baseUrl").ActualWidth <= viewportBounds.Width + 0.1);
                Assert.True(Field<StackPanel>(window, "_form").ActualWidth <= viewportBounds.Width + 0.1);
                foreach (string fieldName in new[] { "_provider", "_windowsVoice" })
                {
                    ComboBox selector = Field<ComboBox>(window, fieldName);
                    Rect selectorBounds = selector.TransformToAncestor(scroll).TransformBounds(new Rect(selector.RenderSize));
                    Assert.True(selector.ActualWidth > 0);
                    Assert.True(selectorBounds.Left >= viewportBounds.Left - 0.1 && selectorBounds.Right <= viewportBounds.Right + 0.1,
                        $"{fieldName}: bounds={selectorBounds}; viewportBounds={viewportBounds}; viewportWidth={scroll.ViewportWidth}");
                }
                foreach (string fieldName in new[] { "_autoPlayChatReplies", "_autoPlayTranslations" })
                {
                    CheckBox checkBox = Field<CheckBox>(window, fieldName);
                    Rect checkBoxBounds = checkBox.TransformToAncestor(scroll).TransformBounds(new Rect(checkBox.RenderSize));
                    Assert.True(checkBox.ActualWidth > 0 && checkBox.ActualHeight > 0);
                    Assert.True(checkBoxBounds.Top >= viewportBounds.Top - 0.1 && checkBoxBounds.Bottom <= viewportBounds.Bottom + 0.1);
                    Assert.True(checkBoxBounds.Left >= viewportBounds.Left - 0.1 && checkBoxBounds.Right <= viewportBounds.Right + 0.1);
                }
                if (hasLongVoiceName)
                {
                    ComboBox voice = Field<ComboBox>(window, "_windowsVoice");
                    Assert.Equal($"{longVoiceName}（zh-CN）", voice.ToolTip);
                    ContentPresenter selection = Assert.IsType<ContentPresenter>(voice.Template.FindName("SelectionContent", voice));
                    TextBlock selectedLabel = Assert.IsType<TextBlock>(voice.ItemTemplateSelector.SelectTemplate(voice.SelectedItem, selection).LoadContent());
                    Assert.Equal(TextTrimming.CharacterEllipsis, selectedLabel.TextTrimming);
                    Assert.Equal(TextWrapping.NoWrap, selectedLabel.TextWrapping);
                    TextBlock optionLabel = Assert.IsType<TextBlock>(voice.ItemTemplateSelector.SelectTemplate(voice.SelectedItem, new ComboBoxItem()).LoadContent());
                    Assert.Equal(TextWrapping.Wrap, optionLabel.TextWrapping);
                }
                if (height == 400) Assert.True(scroll.ScrollableHeight > 0);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.False(window.IsVisible);
            }
            finally
            {
                if (frame is not null) frame.Child = null;
                window.Content = content;
                window.Close();
            }
        });
    }

    [Fact]
    public void SpeechSettingsWindow_NewSettings_SelectsWindowsFirstWithoutCloudCredentials()
    {
        using var data = new IsolatedData();
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                ComboBox provider = Field<ComboBox>(window, "_provider");
                Assert.Equal(SpeechProvider.Windows, provider.SelectedValue);
                Assert.Equal(0, provider.SelectedIndex);
                Assert.Equal(12, provider.Items.Count);
                Assert.Equal(SpeechProvider.Windows, Assert.IsType<KeyValuePair<SpeechProvider, string>>(provider.Items[0]).Key);
                StackPanel form = Field<StackPanel>(window, "_providerForm");
                Assert.DoesNotContain(Field<PasswordBox>(window, "_apiKey"), form.Children.Cast<UIElement>());
                Assert.DoesNotContain(Field<TextBox>(window, "_baseUrl"), form.Children.Cast<UIElement>());
                Assert.DoesNotContain(Field<TextBox>(window, "_model"), form.Children.Cast<UIElement>());
                Assert.Equal(Visibility.Collapsed, Field<StackPanel>(window, "_speedForm").Visibility);
                Assert.Equal("", Field<ComboBox>(window, "_windowsVoice").SelectedValue);
                Save(window);
                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal(SpeechProvider.Windows, saved.Provider);
                Assert.Empty(saved.ProtectedApiKey);
                Assert.Contains("已保存", Success(window).Text);
                Assert.Equal(Visibility.Collapsed, Status(window).Visibility);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveSettings_WindowsVoiceAndRate_PersistAfterReopening()
    {
        using var data = new IsolatedData();
        WindowsSpeechVoice[] voiceArray = [new("voice-zh", "中文音色", "zh-CN"), new("voice-en", "English voice", "en-US")];
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store, () => voiceArray);
            try
            {
                Field<ComboBox>(window, "_windowsVoice").SelectedValue = "voice-zh";
                Field<TextBox>(window, "_windowsRate").Text = "-3";
                Save(window);
                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal("voice-zh", saved.WindowsVoiceId);
                Assert.Equal(-3, saved.WindowsRate);
            }
            finally { window.Close(); }

            var reopened = new SpeechSettingsWindow(new DataStore(data.Store.DataDirectory), () => voiceArray);
            try
            {
                Assert.Equal("voice-zh", Field<ComboBox>(reopened, "_windowsVoice").SelectedValue);
                Assert.Equal("-3", Field<TextBox>(reopened, "_windowsRate").Text);
            }
            finally { reopened.Close(); }
        });
    }

    [Fact]
    public void SaveSettings_SwitchFromSavedDoubaoToWindows_PreservesCloudProfileAndRestoresSelection()
    {
        using var data = new IsolatedData();
        SpeechSettings original = new SpeechSettings { Provider = SpeechProvider.Doubao }
            .WithCloudProfile(SpeechProvider.Doubao, new SpeechSettings().GetCloudProfile(SpeechProvider.Doubao) with
            {
                ProtectedApiKey = AiSecret.Protect("fake-doubao-secret")
            });
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                ComboBox provider = Field<ComboBox>(window, "_provider");
                Assert.Equal(SpeechProvider.Doubao, provider.SelectedValue);
                Assert.Equal(5, provider.SelectedIndex);
                provider.SelectedValue = SpeechProvider.Windows;
                Field<TextBox>(window, "_windowsRate").Text = "2";
                Save(window);
                SpeechSettings saved = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal(SpeechProvider.Windows, saved.Provider);
                Assert.Equal(2, saved.WindowsRate);
                Assert.Equal(original.GetCloudProfile(SpeechProvider.Doubao), saved.GetCloudProfile(SpeechProvider.Doubao));
                provider.SelectedValue = SpeechProvider.Doubao;
                Assert.Equal(original.GetCloudProfile(SpeechProvider.Doubao).Voice, Field<TextBox>(window, "_voice").Text);
                Save(window);
                SpeechSettings restored = data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
                Assert.Equal(SpeechProvider.Doubao, restored.Provider);
                Assert.Equal(original.GetCloudProfile(SpeechProvider.Doubao), restored.GetCloudProfile(SpeechProvider.Doubao));
                Assert.Equal(2, restored.WindowsRate);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void RefreshWindowsVoices_MissingSavedVoice_PreservesIdUntilUserChangesIt()
    {
        using var data = new IsolatedData();
        data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { WindowsVoiceId = "missing-voice" });
        WindowsSpeechVoice[] voiceArray = [];
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store, () => voiceArray);
            try
            {
                ComboBox voice = Field<ComboBox>(window, "_windowsVoice");
                Assert.Equal("missing-voice", voice.SelectedValue);
                Assert.Contains("未安装", Assert.IsType<KeyValuePair<string, string>>(voice.SelectedItem).Value);
                Save(window);
                Assert.Equal("missing-voice", data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()).WindowsVoiceId);

                voiceArray = [new("missing-voice", "新安装的中文音色", "zh-CN")];
                Field<Button>(window, "_refreshWindowsVoices").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("missing-voice", voice.SelectedValue);
                Assert.Contains("新安装的中文音色", Assert.IsType<KeyValuePair<string, string>>(voice.SelectedItem).Value);
                Assert.DoesNotContain("未安装", Assert.IsType<KeyValuePair<string, string>>(voice.SelectedItem).Value);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SpeechSettingsWindow_VoiceEnumerationFails_ReportsSafeMessageAndKeepsSelection()
    {
        using var data = new IsolatedData();
        data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { WindowsVoiceId = "retained-voice" });
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store, () => throw new InvalidOperationException("private failure detail"));
            try
            {
                string message = Field<TextBlock>(window, "_windowsVoiceStatus").Text;
                Assert.Contains("无法读取", message);
                Assert.DoesNotContain("private failure detail", message);
                Assert.Equal("retained-voice", Field<ComboBox>(window, "_windowsVoice").SelectedValue);
                Save(window);
                Assert.Equal("retained-voice", data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()).WindowsVoiceId);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("-11")]
    [InlineData("11")]
    [InlineData("1.5")]
    [InlineData("normal")]
    public void SaveSettings_InvalidWindowsRate_ReportsFailureWithoutChangingStoredSettings(string rate)
    {
        using var data = new IsolatedData();
        var original = new SpeechSettings();
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = CreateWindow(data.Store);
            try
            {
                Field<TextBox>(window, "_windowsRate").Text = rate;
                Save(window);
                Assert.Equal(original, data.Store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings()));
                Assert.Contains("语音设置未保存", Status(window).Text);
            }
            finally { window.Close(); }
        });
    }

    private static SpeechSettingsWindow CreateWindow(DataStore store) => new(store, () => Array.Empty<WindowsSpeechVoice>());

    private static void Save(SpeechSettingsWindow window) => Field<Button>(window, "_save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Field<T>(object instance, string name)
    {
        if (instance is SpeechSettingsWindow window) instance = window.Editor;
        return (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    }

    private static TextBlock Status(CardWindow window) =>
        (TextBlock)typeof(CardWindow).GetProperty("StatusText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static TextBlock Success(CardWindow window) =>
        (TextBlock)typeof(CardWindow).GetField("_successText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private sealed class IsolatedData : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanSpeechSettingsTests");
        private readonly string _directory;
        internal DataStore Store { get; }

        internal IsolatedData()
        {
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            Store = new DataStore(_directory);
            Store.Initialize();
        }

        public void Dispose()
        {
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }
}
