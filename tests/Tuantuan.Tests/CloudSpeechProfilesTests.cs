using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隐藏窗口和隔离数据验证云端语音配置、凭据边界及实际路由，不访问真实服务。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CloudSpeechProfilesTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData(4, "豆包语音")]
    [InlineData(5, "MiniMax Speech")]
    [InlineData(6, "阿里云百炼 Qwen TTS")]
    [InlineData(7, "腾讯云 TTS")]
    [InlineData(8, "ElevenLabs")]
    [InlineData(9, "Cartesia")]
    [InlineData(10, "硅基流动")]
    public void SaveSettings_NewProviderDefaults_AllowsSavingBeforeKeyRegistration(int providerIndex, string displayName)
    {
        using var data = new IsolatedData();
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                SelectProvider(window, (SpeechProvider)providerIndex);
                Assert.Equal(displayName, Assert.IsType<KeyValuePair<SpeechProvider, string>>(Field<ComboBox>(window, "_provider").SelectedItem).Value);
                Save(window);
                SpeechSettings saved = ReadSettings(data.Store);
                Assert.Equal((SpeechProvider)providerIndex, saved.Provider);
                CloudSpeechProfile profile = saved.GetCloudProfile(saved.Provider);
                Assert.Empty(profile.ProtectedApiKey);
                Assert.Empty(profile.ProtectedSecretKey);
                Assert.Equal(new SpeechSettings().GetCloudProfile(saved.Provider), profile);
                Assert.Contains("已保存", Success(window).Text);
                Assert.Equal(Visibility.Collapsed, Status(window).Visibility);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveSettings_SwitchAndReopenAllProviders_PreservesIndependentSecretsAndLegacyProfiles()
    {
        using var data = new IsolatedData();
        var original = new SpeechSettings
        {
            BaseUrl = "https://legacy.example.test/v1", Model = "legacy-model", Voice = "legacy-voice",
            ProtectedApiKey = AiSecret.Protect("private-legacy-key"),
            AzureRegion = "eastasia", AzureVoice = "en-US-JennyNeural", AzureProtectedApiKey = AiSecret.Protect("private-azure-key"),
            KokoroBaseUrl = "http://localhost:8890/v1", KokoroVoice = "af_heart",
            CosyVoiceBaseUrl = "http://127.0.0.1:50001", CosyVoiceSpeaker = "中文男",
            CosyVoicePromptText = "参考文字", CosyVoicePromptAudioPath = @"C:\samples\reference.wav",
            AutoPlayChatReplies = false, AutoPlayTranslations = true
        };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                Field<CheckBox>(window, "_autoPlayChatReplies").IsChecked = true;
                Field<CheckBox>(window, "_autoPlayTranslations").IsChecked = false;
                for (int providerIndex = 4; providerIndex <= 10; providerIndex++)
                {
                    SelectProvider(window, (SpeechProvider)providerIndex);
                    Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                    Field<PasswordBox>(window, "_apiKey").Password = $"private-provider-{providerIndex}-key";
                    if (providerIndex == (int)SpeechProvider.Tencent)
                    {
                        Field<TextBox>(window, "_secretId").Text = "test-tencent-secret-id";
                        Field<ComboBox>(window, "_tencentLanguage").SelectedIndex = 1;
                    }
                }
                Save(window);
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Assert.Contains("已保存", Success(window).Text);
            }
            finally { window.Close(); }

            SpeechSettings saved = ReadSettings(data.Store);
            Assert.Equal(SpeechProvider.SiliconFlow, saved.Provider);
            Assert.True(saved.AutoPlayChatReplies);
            Assert.False(saved.AutoPlayTranslations);
            for (int providerIndex = 4; providerIndex <= 10; providerIndex++)
            {
                SpeechProvider provider = (SpeechProvider)providerIndex;
                CloudSpeechProfile profile = saved.GetCloudProfile(provider);
                string secret = provider == SpeechProvider.Tencent ? profile.ProtectedSecretKey : profile.ProtectedApiKey;
                Assert.Equal($"private-provider-{providerIndex}-key", AiSecret.Unprotect(secret));
                Assert.DoesNotContain("private", secret);
                if (provider == SpeechProvider.Tencent)
                {
                    Assert.Empty(profile.ProtectedApiKey);
                    Assert.Equal("test-tencent-secret-id", profile.SecretId);
                    Assert.Equal("2", profile.Language);
                }
                else Assert.Empty(profile.ProtectedSecretKey);
            }
            Assert.DoesNotContain("private", JsonSerializer.Serialize(saved));
            // 归一化本次有意改动后比较整份设置，覆盖旧云端及两种本地模式的保留行为。
            Assert.Equal(original, saved with
            {
                Provider = original.Provider, Doubao = original.Doubao, MiniMax = original.MiniMax,
                Aliyun = original.Aliyun, Tencent = original.Tencent, ElevenLabs = original.ElevenLabs,
                Cartesia = original.Cartesia, SiliconFlow = original.SiliconFlow,
                AutoPlayChatReplies = original.AutoPlayChatReplies, AutoPlayTranslations = original.AutoPlayTranslations
            });

            var reopened = new SpeechSettingsWindow(new DataStore(data.Store.DataDirectory));
            try
            {
                Assert.True(Field<CheckBox>(reopened, "_autoPlayChatReplies").IsChecked);
                Assert.False(Field<CheckBox>(reopened, "_autoPlayTranslations").IsChecked);
                for (int providerIndex = 0; providerIndex <= 10; providerIndex++)
                {
                    SelectProvider(reopened, (SpeechProvider)providerIndex);
                    Assert.Empty(Field<PasswordBox>(reopened, "_apiKey").Password);
                    if (providerIndex == (int)SpeechProvider.Tencent)
                    {
                        Assert.Equal("test-tencent-secret-id", Field<TextBox>(reopened, "_secretId").Text);
                        Assert.Equal(1, Field<ComboBox>(reopened, "_tencentLanguage").SelectedIndex);
                    }
                }
                Save(reopened);
                Assert.Equal(saved, ReadSettings(data.Store));
            }
            finally { reopened.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveSettings_AliyunRegionChange_RequiresKeyReplacementOrRemoval(bool replaceKey)
    {
        using var data = new IsolatedData();
        SpeechSettings original = new() { Provider = SpeechProvider.Aliyun };
        original = original with
        {
            Aliyun = original.Aliyun with { ProtectedApiKey = AiSecret.Protect("private-original-aliyun-key") },
            Doubao = original.Doubao with { ProtectedApiKey = AiSecret.Protect("private-retained-doubao-key") }
        };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                Field<TextBox>(window, "_cloudRegion").Text = "ap-southeast-1";
                Save(window);
                Assert.Equal(original, ReadSettings(data.Store));
                Assert.Contains("重新填写密钥", Status(window).Text);
                Assert.DoesNotContain("private", Status(window).Text);
                if (replaceKey) Field<PasswordBox>(window, "_apiKey").Password = "private-new-aliyun-key";
                else Field<CheckBox>(window, "_clearKey").IsChecked = true;
                Save(window);
                SpeechSettings saved = ReadSettings(data.Store);
                Assert.Equal("ap-southeast-1", saved.Aliyun.Region);
                Assert.Equal(replaceKey ? "private-new-aliyun-key" : "", AiSecret.Unprotect(saved.Aliyun.ProtectedApiKey));
                Assert.Equal(original.Doubao, saved.Doubao);
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Assert.False(Field<CheckBox>(window, "_clearKey").IsChecked);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task GenerateAsync_SiliconFlowRoute_UsesItsOwnFixedHostModelVoiceAndKey()
    {
        byte[] audioBytes = [0x49, 0x44, 0x33, 0x04, 0x00, 0x00];
        SpeechSettings settings = new()
        {
            Provider = SpeechProvider.SiliconFlow, BaseUrl = "not-a-valid-other-provider-host",
            Model = "wrong-other-provider-model", Voice = "wrong-other-provider-voice",
            ProtectedApiKey = AiSecret.Protect("private-other-provider-key"),
            AzureProtectedApiKey = "unreadable-other-provider-key"
        };
        settings = settings with { SiliconFlow = settings.SiliconFlow with { ProtectedApiKey = AiSecret.Protect("test-siliconflow-key") } };
        int calls = 0;
        using var handler = new AiClientTests.StubHandler(async (request, token) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.siliconflow.cn/v1/audio/speech", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("test-siliconflow-key", request.Headers.Authorization.Parameter);
            Assert.DoesNotContain("private", request.Headers.ToString());
            string json = await request.Content!.ReadAsStringAsync(token);
            Assert.DoesNotContain("private", json);
            Assert.DoesNotContain("unreadable", json);
            using JsonDocument payload = JsonDocument.Parse(json);
            Assert.Equal("FunAudioLLM/CosyVoice2-0.5B", payload.RootElement.GetProperty("model").GetString());
            Assert.Equal("FunAudioLLM/CosyVoice2-0.5B:alex", payload.RootElement.GetProperty("voice").GetString());
            Assert.Equal("硅基流动朗读测试", payload.RootElement.GetProperty("input").GetString());
            Assert.Equal("mp3", payload.RootElement.GetProperty("response_format").GetString());
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(audioBytes) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
            return response;
        });
        using var client = new SpeechClient(handler);
        Assert.Equal(audioBytes, await client.GenerateAsync(settings, "硅基流动朗读测试"));
        Assert.Equal(1, calls);
    }

    private static void SelectProvider(SpeechSettingsWindow window, SpeechProvider provider)
    {
        Field<ComboBox>(window, "_provider").SelectedValue = provider;
        Assert.Equal(provider, Field<ComboBox>(window, "_provider").SelectedValue);
    }

    private static SpeechSettings ReadSettings(DataStore store) => store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());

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
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanCloudSpeechProfilesTests");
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
