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

/// <summary>使用隔离数据库、隐藏窗口和 HTTP 替身验证语音服务切换及凭据隔离，不访问真实服务。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class SpeechProviderTests(HiddenWpfHost host)
{
    [Fact]
    public void SaveSettings_LegacyJson_PreservesCloudEndpointAndProtectedKey()
    {
        using var data = new IsolatedData();
        string protectedKey = AiSecret.Protect("fake-legacy-speech-key");
        data.Store.SetSetting(SpeechSettings.SettingsKey, new
        {
            BaseUrl = "https://legacy.example.test/v1", Model = "legacy-model", Voice = "legacy-voice",
            ProtectedApiKey = protectedKey, Speed = 1.25, TimeoutSeconds = 90
        });
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                Assert.Equal(SpeechProvider.Windows, Field<ComboBox>(window, "_provider").SelectedValue);
                Save(window);
                SpeechSettings saved = ReadSettings(data.Store);
                Assert.Equal(SpeechProvider.Windows, saved.Provider);
                Assert.Equal("https://legacy.example.test/v1/audio/speech", (saved with { Provider = SpeechProvider.OpenAi }).GetSpeechUri().AbsoluteUri);
                Assert.Equal("legacy-model", saved.Model);
                Assert.Equal("legacy-voice", saved.Voice);
                Assert.Equal(protectedKey, saved.ProtectedApiKey);
                Assert.Empty(saved.AzureProtectedApiKey);
                Assert.False(saved.AutoPlayChatReplies);
                Assert.False(saved.AutoPlayTranslations);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("http://speech.example.test/v1")]
    [InlineData("http://192.168.1.9:8880/v1")]
    [InlineData("http://user:private-secret@localhost:8880/v1")]
    [InlineData("http://127.0.0.1:8880/v1?key=private-secret")]
    [InlineData("http://[::1]:8880/v1#private-secret")]
    [InlineData("file:///C:/speech")]
    public void Validate_LocalProviders_RejectRemoteOrCredentialBearingAddresses(string address)
    {
        foreach (SpeechProvider provider in new[] { SpeechProvider.Kokoro, SpeechProvider.CosyVoice })
        {
            var settings = new SpeechSettings { Provider = provider, KokoroBaseUrl = address, CosyVoiceBaseUrl = address };
            AiException exception = Assert.Throws<AiException>(() => settings.Validate());
            Assert.DoesNotContain("private-secret", exception.Message);
        }
    }

    [Theory]
    [InlineData("http://localhost:8880/v1", "http://localhost:8880/v1/audio/speech")]
    [InlineData("http://127.0.0.1:8880/v1/audio/speech/", "http://127.0.0.1:8880/v1/audio/speech")]
    [InlineData("http://[::1]:8880/v1", "http://[::1]:8880/v1/audio/speech")]
    public async Task GenerateAsync_Kokoro_UsesLocalModelWithoutCloudCredentials(string address, string expectedUri)
    {
        byte[] audioBytes = [0x49, 0x44, 0x33, 0x04, 0x00, 0x00];
        var settings = new SpeechSettings
        {
            Provider = SpeechProvider.Kokoro, KokoroBaseUrl = address, KokoroModel = " kokoro-local ", KokoroVoice = " zf_xiaobei ",
            BaseUrl = "not-a-cloud-address", Model = "wrong-cloud-model", Voice = "wrong-cloud-voice",
            ProtectedApiKey = "unreadable-cloud-ciphertext", AzureProtectedApiKey = "unreadable-azure-ciphertext"
        };
        int requests = 0;
        using var client = new SpeechClient(new AiClientTests.StubHandler(async (request, cancellationToken) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(expectedUri, request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Ocp-Apim-Subscription-Key"));
            string requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.DoesNotContain(settings.ProtectedApiKey, requestBody);
            Assert.DoesNotContain(settings.AzureProtectedApiKey, requestBody);
            using JsonDocument payload = JsonDocument.Parse(requestBody);
            Assert.Equal("kokoro-local", payload.RootElement.GetProperty("model").GetString());
            Assert.Equal("zf_xiaobei", payload.RootElement.GetProperty("voice").GetString());
            Assert.Equal("mp3", payload.RootElement.GetProperty("response_format").GetString());
            Assert.Equal("本机朗读内容", payload.RootElement.GetProperty("input").GetString());
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(audioBytes) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
            return response;
        }));

        Assert.Equal(audioBytes, await client.GenerateAsync(settings, "本机朗读内容"));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void SaveSettings_SwitchAllProviders_RetainsIndependentEndpointsKeysAndGlobalAutoPlay()
    {
        using var data = new IsolatedData();
        string cloudKey = AiSecret.Protect("fake-cloud-key");
        string azureKey = AiSecret.Protect("fake-azure-key");
        data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings
        {
            Provider = SpeechProvider.OpenAi, ProtectedApiKey = cloudKey, AzureProtectedApiKey = azureKey
        });
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                Field<CheckBox>(window, "_autoPlayChatReplies").IsChecked = true;
                Field<CheckBox>(window, "_autoPlayTranslations").IsChecked = true;
                Field<TextBox>(window, "_voice").Text = "cloud-voice";
                SelectProvider(window, SpeechProvider.Azure);
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Field<TextBox>(window, "_voice").Text = "en-US-JennyNeural";
                SelectProvider(window, SpeechProvider.Kokoro);
                Field<TextBox>(window, "_baseUrl").Text = "http://localhost:8890/v1";
                Field<TextBox>(window, "_voice").Text = "af_heart";
                SelectProvider(window, SpeechProvider.CosyVoice);
                Field<TextBox>(window, "_baseUrl").Text = "http://127.0.0.1:50001";
                Field<TextBox>(window, "_voice").Text = "中文男";
                Save(window);

                SpeechSettings saved = ReadSettings(data.Store);
                Assert.Equal(SpeechProvider.CosyVoice, saved.Provider);
                Assert.Equal(cloudKey, saved.ProtectedApiKey);
                Assert.Equal(azureKey, saved.AzureProtectedApiKey);
                Assert.Equal("cloud-voice", saved.Voice);
                Assert.Equal("en-US-JennyNeural", saved.AzureVoice);
                Assert.Equal("af_heart", saved.KokoroVoice);
                Assert.Equal("中文男", saved.CosyVoiceSpeaker);
                Assert.Equal("http://localhost:8890/v1", saved.KokoroBaseUrl);
                Assert.Equal("http://127.0.0.1:50001", saved.CosyVoiceBaseUrl);
                Assert.True(saved.AutoPlayChatReplies);
                Assert.True(saved.AutoPlayTranslations);
            }
            finally { window.Close(); }

            var reopened = new SpeechSettingsWindow(new DataStore(data.Store.DataDirectory));
            try
            {
                Assert.Equal(SpeechProvider.CosyVoice, Field<ComboBox>(reopened, "_provider").SelectedValue);
                Assert.Equal("中文男", Field<TextBox>(reopened, "_voice").Text);
                SelectProvider(reopened, SpeechProvider.Kokoro);
                Assert.Equal("http://localhost:8890/v1", Field<TextBox>(reopened, "_baseUrl").Text);
                Assert.Equal("af_heart", Field<TextBox>(reopened, "_voice").Text);
                SelectProvider(reopened, SpeechProvider.Azure);
                Assert.Equal("en-US-JennyNeural", Field<TextBox>(reopened, "_voice").Text);
                SelectProvider(reopened, SpeechProvider.OpenAi);
                Assert.Equal("cloud-voice", Field<TextBox>(reopened, "_voice").Text);
                Assert.True(Field<CheckBox>(reopened, "_autoPlayChatReplies").IsChecked);
                Assert.True(Field<CheckBox>(reopened, "_autoPlayTranslations").IsChecked);
                Save(reopened);
                Assert.Equal(cloudKey, ReadSettings(data.Store).ProtectedApiKey);
                Assert.Equal(azureKey, ReadSettings(data.Store).AzureProtectedApiKey);
            }
            finally { reopened.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveSettings_AzureRegionChange_RequiresItsOwnKeyReplacementOrRemoval(bool replaceKey)
    {
        using var data = new IsolatedData();
        var original = new SpeechSettings
        {
            Provider = SpeechProvider.Azure, AzureRegion = "eastasia",
            ProtectedApiKey = AiSecret.Protect("fake-retained-cloud-key"), AzureProtectedApiKey = AiSecret.Protect("fake-original-azure-key")
        };
        data.Store.SetSetting(SpeechSettings.SettingsKey, original);
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                Field<TextBox>(window, "_azureRegion").Text = "eastus";
                Save(window);
                Assert.Equal(original, ReadSettings(data.Store));
                Assert.Contains("重新填写密钥", Status(window).Text);
                if (replaceKey) Field<PasswordBox>(window, "_apiKey").Password = "fake-new-azure-key";
                else Field<CheckBox>(window, "_clearKey").IsChecked = true;
                Save(window);
                SpeechSettings saved = ReadSettings(data.Store);
                Assert.Equal("eastus", saved.AzureRegion);
                Assert.Equal(original.ProtectedApiKey, saved.ProtectedApiKey);
                Assert.Equal(replaceKey ? "fake-new-azure-key" : "", AiSecret.Unprotect(saved.AzureProtectedApiKey));
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
                Assert.False(Field<CheckBox>(window, "_clearKey").IsChecked);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SaveSettings_CosyVoiceModeChanges_RetainsReferenceAndUsesModeSampleRateDefaults()
    {
        using var data = new IsolatedData();
        data.Store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { Provider = SpeechProvider.CosyVoice, Speed = 1.25 });
        host.Run(() =>
        {
            var window = new SpeechSettingsWindow(data.Store);
            try
            {
                Assert.Equal(Visibility.Collapsed, Field<StackPanel>(window, "_speedForm").Visibility);
                Assert.Equal(22050, Field<ComboBox>(window, "_sampleRate").SelectedItem);
                Assert.Equal(Visibility.Collapsed, Field<StackPanel>(window, "_referenceForm").Visibility);
                Field<ComboBox>(window, "_cosyVoiceMode").SelectedIndex = (int)CosyVoiceMode.ZeroShot;
                Assert.Equal(24000, Field<ComboBox>(window, "_sampleRate").SelectedItem);
                Assert.Equal(Visibility.Visible, Field<StackPanel>(window, "_referenceForm").Visibility);
                Field<TextBox>(window, "_promptAudio").Text = @"C:\voice-samples\reference.wav";
                Field<TextBox>(window, "_promptText").Text = "参考音频原文。";
                Field<ComboBox>(window, "_cosyVoiceMode").SelectedIndex = (int)CosyVoiceMode.Sft;
                Assert.Equal(22050, Field<ComboBox>(window, "_sampleRate").SelectedItem);
                Field<ComboBox>(window, "_cosyVoiceMode").SelectedIndex = (int)CosyVoiceMode.ZeroShot;
                Field<ComboBox>(window, "_sampleRate").SelectedItem = 48000;
                Save(window);
                SpeechSettings saved = ReadSettings(data.Store);
                Assert.Equal(CosyVoiceMode.ZeroShot, saved.CosyVoiceMode);
                Assert.Equal(48000, saved.CosyVoiceSampleRate);
                Assert.Equal(1.25, saved.Speed);
                Assert.Equal("/inference_zero_shot", saved.GetCosyVoiceUri().AbsolutePath);
            }
            finally { window.Close(); }

            var reopened = new SpeechSettingsWindow(new DataStore(data.Store.DataDirectory));
            try
            {
                Assert.Equal((int)CosyVoiceMode.ZeroShot, Field<ComboBox>(reopened, "_cosyVoiceMode").SelectedIndex);
                Assert.Equal(48000, Field<ComboBox>(reopened, "_sampleRate").SelectedItem);
                Assert.Equal(@"C:\voice-samples\reference.wav", Field<TextBox>(reopened, "_promptAudio").Text);
                Assert.Equal("参考音频原文。", Field<TextBox>(reopened, "_promptText").Text);
                Assert.Equal(Visibility.Visible, Field<StackPanel>(reopened, "_referenceForm").Visibility);
                Assert.Equal(Visibility.Collapsed, Field<StackPanel>(reopened, "_speedForm").Visibility);
            }
            finally { reopened.Close(); }
        });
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

    private sealed class IsolatedData : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanSpeechProviderTests");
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
