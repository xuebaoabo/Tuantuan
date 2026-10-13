using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>隔离数据库、模拟 HTTP 与隐藏 WPF 窗口验证；不使用日常数据或真实 AI 额度。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class AiWindowTests(HiddenWpfHost host)
{
    [Fact]
    public async Task ChatWindow_SendAndReopen_RestoresDraftAndCompletedContext()
    {
        using var data = new IsolatedData();
        int calls = 0;
        using var client = new AiClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            calls++;
            using JsonDocument payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            JsonElement messages = payload.RootElement.GetProperty("messages");
            Assert.Equal(calls == 1 ? 2 : 4, messages.GetArrayLength());
            return AiClientTests.EventResponse(AiClientTests.SuccessfulStream);
        }));
        ChatWindow? window = null;
        Task? sending = null;
        host.Run(() =>
        {
            window = new ChatWindow(data.Store, client, () => { });
            Field<TextBox>(window, "_input").Text = "第一个问题";
            sending = window.SendAsync(false);
        });
        await sending!;
        host.Run(() =>
        {
            ChatState state = data.Store.GetSetting("ai.chat.local", new ChatState());
            Assert.True(Assert.Single(state.TurnList).IsComplete);
            Assert.Equal("你好\nworld", state.TurnList[0].AssistantText);
            Field<TextBox>(window!, "_input").Text = "关闭后仍保留的草稿";
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
            window!.Close();
            window = new ChatWindow(data.Store, client, () => { });
            Assert.Equal("关闭后仍保留的草稿", Field<TextBox>(window, "_input").Text);
            sending = window.SendAsync(false);
        });
        await sending!;
        host.Run(() => window!.Close());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ChatWindow_DisconnectedThenRetry_ReplacesOnlyIncompleteTurn()
    {
        using var data = new IsolatedData();
        int calls = 0;
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(
            ++calls == 1 ? "data: {\"choices\":[{\"delta\":{\"content\":\"部分回复\"}}]}\n\n" : AiClientTests.SuccessfulStream))));
        ChatWindow? window = null;
        Task? sending = null;
        host.Run(() =>
        {
            window = new ChatWindow(data.Store, client, () => { });
            Field<TextBox>(window, "_input").Text = "保留问题";
            sending = window.SendAsync(false);
        });
        await sending!;
        host.Run(() =>
        {
            ChatTurn failed = Assert.Single(data.Store.GetSetting("ai.chat.local", new ChatState()).TurnList);
            Assert.False(failed.IsComplete);
            Assert.Equal("部分回复", failed.AssistantText);
            Assert.True(Field<Button>(window!, "_retry").IsEnabled);
            sending = window!.SendAsync(true);
        });
        await sending!;
        host.Run(() =>
        {
            ChatTurn retried = Assert.Single(data.Store.GetSetting("ai.chat.local", new ChatState()).TurnList);
            Assert.Equal("保留问题", retried.UserText);
            Assert.True(retried.IsComplete);
            Assert.Equal("你好\nworld", retried.AssistantText);
            window!.Close();
        });
    }

    [Fact]
    public async Task ChatWindow_CloseDuringRequest_CancelsAndCannotOverwriteRestoredData()
    {
        using var data = new IsolatedData();
        var blocking = new AiClientTests.BlockingStream();
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(blocking))));
        ChatWindow? window = null;
        Task? sending = null;
        host.Run(() =>
        {
            window = new ChatWindow(data.Store, client, () => { });
            Field<TextBox>(window, "_input").Text = "慢请求";
            sending = window.SendAsync(false);
        });
        await blocking.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() =>
        {
            window!.Close();
            Assert.False(Assert.Single(data.Store.GetSetting("ai.chat.local", new ChatState()).TurnList).IsComplete);
            data.Store.SetSetting("ai.chat.local", new ChatState { Draft = "模拟恢复后的内容" });
        });
        await sending!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("模拟恢复后的内容", data.Store.GetSetting("ai.chat.local", new ChatState()).Draft);
    }

    [Fact]
    public async Task ChatWindow_SwitchProvider_RestoresSeparateDraftWithoutSendingOldContext()
    {
        using var data = new IsolatedData();
        int calls = 0;
        using var client = new AiClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            calls++;
            string body = await request.Content!.ReadAsStringAsync(token);
            Assert.DoesNotContain("private-local-history", body);
            Assert.Equal("api.deepseek.com", request.RequestUri!.Host);
            return AiClientTests.EventResponse(AiClientTests.SuccessfulStream);
        }));
        data.Store.SetSetting("ai.chat.local", new ChatState { ConnectionIdentity = AiClientTests.LocalSettings.ConnectionIdentity, Draft = "本地草稿", TurnList = [new ChatTurn { UserText = "private-local-history", AssistantText = "local", IsComplete = true }] });
        data.Store.SetSetting("ai.chat.cloud", new ChatState { Draft = "云端草稿" });
        ChatWindow? window = null;
        Task? sending = null;
        host.Run(() =>
        {
            window = new ChatWindow(data.Store, client, () => { });
            data.Store.SetSetting(AiSettingsWindow.SettingsKey, new AiSettings { Cloud = new AiEndpoint { BaseUrl = "https://api.deepseek.com", Model = "test", ProtectedApiKey = AiSecret.Protect("fake-test-key") } });
            sending = window.SendAsync(false);
        });
        await sending!;
        Assert.Equal(0, calls);
        host.Run(() =>
        {
            Assert.Equal("云端草稿", Field<TextBox>(window!, "_input").Text);
            Assert.Equal("本地草稿", data.Store.GetSetting("ai.chat.local", new ChatState()).Draft);
            sending = window!.SendAsync(false);
        });
        await sending!;
        host.Run(() => window!.Close());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ChatWindow_EndpointChanged_DoesNotForwardExistingHistory()
    {
        using var data = new IsolatedData();
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("不得发送")));
        data.Store.SetSetting("ai.chat.local", new ChatState { ConnectionIdentity = "different-endpoint", TurnList = [new ChatTurn { UserText = "private", AssistantText = "answer", IsComplete = true }] });
        ChatWindow? window = null;
        Task? sending = null;
        host.Run(() =>
        {
            window = new ChatWindow(data.Store, client, () => { });
            Field<TextBox>(window, "_input").Text = "新输入";
            sending = window.SendAsync(false);
        });
        await sending!;
        host.Run(() =>
        {
            ChatState state = data.Store.GetSetting("ai.chat.local", new ChatState());
            Assert.Single(state.TurnList);
            Assert.Equal("新输入", state.Draft);
            Assert.Contains("连接或模型已改变", Field<TextBlock>(window!, "StatusText", isProperty: true).Text);
            window!.Close();
        });
    }

    [Fact]
    public async Task TranslationWindow_TranslateAndSwap_PreservesIndependentDraftAndLanguages()
    {
        using var data = new IsolatedData();
        data.Store.SetSetting("ai.chat.local", new ChatState { Draft = "聊天不会混入翻译" });
        using var client = new AiClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            JsonElement messages = document.RootElement.GetProperty("messages");
            Assert.Equal(2, messages.GetArrayLength());
            Assert.Equal("Hello\nworld", messages[1].GetProperty("content").GetString());
            return AiClientTests.EventResponse(AiClientTests.SuccessfulStream);
        }));
        TranslationWindow? window = null;
        Task? translating = null;
        host.Run(() =>
        {
            window = new TranslationWindow(data.Store, client, () => { });
            Field<TextBox>(window, "_source").Text = "Hello\nworld";
            Field<ComboBox>(window, "_sourceLanguage").SelectedItem = "英语";
            translating = window.TranslateAsync();
        });
        await translating!;
        host.Run(() =>
        {
            Assert.Equal("你好\nworld", Field<TextBox>(window!, "_translation").Text);
            Field<Button>(window!, "_swap").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("你好\nworld", Field<TextBox>(window!, "_source").Text);
            Assert.Equal("英语", Field<ComboBox>(window!, "_targetLanguage").SelectedItem);
            window!.Close();
            window = new TranslationWindow(data.Store, client, () => { });
            Assert.Equal("你好\nworld", Field<TextBox>(window, "_source").Text);
            Assert.Equal("中文", Field<ComboBox>(window, "_sourceLanguage").SelectedItem);
            window.Close();
        });
        Assert.Equal("聊天不会混入翻译", data.Store.GetSetting("ai.chat.local", new ChatState()).Draft);
    }

    [Fact]
    public void AiSettingsWindow_SwitchAndSave_RetainsSeparateProfilesWithoutNetwork()
    {
        using var data = new IsolatedData();
        data.Store.SetSetting(AiSettingsWindow.SettingsKey, new AiSettings());
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => throw new InvalidOperationException("保存不能联网")));
        host.Run(() =>
        {
            var window = new AiSettingsWindow(data.Store, client);
            Field<PasswordBox>(window, "_apiKey").Password = "fake-cloud-secret";
            Field<ComboBox>(window, "_provider").SelectedIndex = 1;
            Field<TextBox>(window, "_model").Text = "installed-model";
            Field<Button>(window, "_save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AiSettings saved = data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings());
            Assert.Equal(AiProvider.Local, saved.Provider);
            Assert.Equal("installed-model", saved.Local.Model);
            Assert.Equal("fake-cloud-secret", AiSecret.Unprotect(saved.Cloud.ProtectedApiKey));
            Assert.Empty(saved.Local.ProtectedApiKey);
            Assert.DoesNotContain("fake-cloud-secret", JsonSerializer.Serialize(saved));
            Field<ComboBox>(window, "_provider").SelectedIndex = 0;
            Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
            Field<Button>(window, "_save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(AiProvider.Cloud, data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()).Provider);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            window.Close();
        });
    }

    [Fact]
    public void AiSettingsWindow_ChangeEndpoint_RequiresExplicitCredentialReplacement()
    {
        using var data = new IsolatedData();
        var original = new AiSettings { Cloud = new AiEndpoint { BaseUrl = "https://api.deepseek.com", Model = "test", ProtectedApiKey = AiSecret.Protect("fake-original-key") } };
        data.Store.SetSetting(AiSettingsWindow.SettingsKey, original);
        using var client = new AiClient();
        host.Run(() =>
        {
            var window = new AiSettingsWindow(data.Store, client);
            Field<TextBox>(window, "_baseUrl").Text = "https://new.example.com/v1";
            Field<Button>(window, "_save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(original, data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()));
            Field<ComboBox>(window, "_provider").SelectedIndex = 1;
            Assert.Equal(0, Field<ComboBox>(window, "_provider").SelectedIndex);
            Field<CheckBox>(window, "_clearKey").IsChecked = true;
            Field<Button>(window, "_save").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AiSettings saved = data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings());
            Assert.Equal("https://new.example.com/v1", saved.Cloud.BaseUrl);
            Assert.Empty(saved.Cloud.ProtectedApiKey);
            window.Close();
        });
    }

    [Fact]
    public void AiState_BackupRestore_PreservesV1DataAndEncryptedSettings()
    {
        using var data = new IsolatedData();
        data.Store.SaveNote(new Note { Title = "离线备忘", Body = "原有内容" });
        data.Store.SetSetting("ai.chat.local", new ChatState { Draft = "聊天草稿" });
        data.Store.SetSetting("ai.translation", new TranslationState { SourceText = "原文" });
        AiSettings settings = AiClientTests.LocalSettings with { Cloud = new AiEndpoint { BaseUrl = "https://api.deepseek.com", Model = "test", ProtectedApiKey = AiSecret.Protect("fake-backup-key") } };
        data.Store.SetSetting(AiSettingsWindow.SettingsKey, settings);
        string backup = Path.Combine(data.Store.DataDirectory, "ai-backup.db");
        data.Store.CreateBackup(backup);
        data.Store.SetSetting("ai.chat.local", new ChatState { Draft = "修改后的草稿" });
        data.Store.RestoreBackup(backup);
        Assert.Equal("聊天草稿", data.Store.GetSetting("ai.chat.local", new ChatState()).Draft);
        Assert.Equal("原文", data.Store.GetSetting("ai.translation", new TranslationState()).SourceText);
        Assert.Equal("fake-backup-key", AiSecret.Unprotect(data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()).Cloud.ProtectedApiKey));
        Assert.Equal("原有内容", Assert.Single(data.Store.LoadNotes()).Body);
    }

    [Fact]
    public async Task AiSettingsWindow_ConnectionSucceeds_ShowsFloatingToastAndRestoresFormSpace()
    {
        using var data = new IsolatedData();
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) =>
            Task.FromResult(AiClientTests.EventResponse(AiClientTests.SuccessfulStream))));
        AiSettingsWindow? window = null;
        Task? testing = null;
        Thickness initialMargin = default;
        try
        {
            host.Run(() =>
            {
                window = new AiSettingsWindow(data.Store, client);
                initialMargin = Field<Grid>(window, "Body", isProperty: true).Margin;
                testing = (Task)typeof(AiSettingsView).GetMethod("TestConnectionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window.Editor, null)!;
            });
            await testing!.WaitAsync(TimeSpan.FromSeconds(5));
            host.Run(() =>
            {
                var toast = (Border)typeof(CardWindow).GetField("_successToast", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                var text = (TextBlock)typeof(CardWindow).GetField("_successText", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                Assert.Equal(Visibility.Visible, toast.Visibility);
                Assert.Contains("连接成功", text.Text);
                Assert.Equal(Visibility.Collapsed, Field<TextBlock>(window!, "StatusText", isProperty: true).Visibility);
                Assert.Equal(initialMargin, Field<Grid>(window!, "Body", isProperty: true).Margin);
                Assert.True(Field<Button>(window!, "_test").IsEnabled);
                Assert.False(Field<Button>(window!, "_stop").IsEnabled);
            });
        }
        finally { host.Run(() => window?.Close()); }
    }

    [Fact]
    public async Task AiSettingsWindow_CloseDuringConnection_CancelsAndClearsEditorKey()
    {
        using var data = new IsolatedData();
        var blocking = new AiClientTests.BlockingStream();
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(blocking))));
        AiSettingsWindow? window = null;
        Task? testing = null;
        CancellationToken requestToken = default;
        try
        {
            host.Run(() =>
            {
                window = new AiSettingsWindow(data.Store, client);
                Field<PasswordBox>(window, "_apiKey").Password = "fake-unsaved-test-key";
                testing = (Task)typeof(AiSettingsView).GetMethod("TestConnectionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window.Editor, null)!;
                requestToken = Field<CancellationTokenSource>(window, "_requestCancellation").Token;
            });
            await blocking.HasStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            host.Run(() =>
            {
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window!).Handle);
                window!.Close();
                Assert.True(requestToken.IsCancellationRequested);
                Assert.Empty(Field<PasswordBox>(window, "_apiKey").Password);
            });
            await testing!.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AiClientTests.LocalSettings, data.Store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()));
            host.Run(() =>
            {
                var toast = (Border)typeof(CardWindow).GetField("_successToast", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                Assert.Equal(Visibility.Collapsed, toast.Visibility);
            });
        }
        finally { host.Run(() => window?.Close()); }
    }

    private static T Field<T>(object instance, string name, bool isProperty = false)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        if (isProperty) return (T)typeof(CardWindow).GetProperty(name, flags)!.GetValue(instance)!;
        if (instance is AiSettingsWindow window) instance = window.Editor;
        return (T)instance.GetType().GetField(name, flags)!.GetValue(instance)!;
    }

    private sealed class IsolatedData : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanAiTests");
        private readonly string _directory;
        internal DataStore Store { get; }
        internal IsolatedData()
        {
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            Store = new DataStore(_directory);
            Store.Initialize();
            Store.SetSetting(AiSettingsWindow.SettingsKey, AiClientTests.LocalSettings);
        }
        public void Dispose()
        {
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }
}
