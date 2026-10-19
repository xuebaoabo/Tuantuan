using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>使用隐藏 WPF 控件、隔离数据和假 HTTP 响应；不会联网或启动安装程序。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class AppUpdateViewTests(HiddenWpfHost host)
{
    /// <summary>打开更新设置和保存地址均不得自动发起请求。</summary>
    [Fact]
    public void SaveUpdateSettings_WithoutChecking_PersistsAddressWithoutNetwork()
    {
        int requestCount = 0;
        using var scenario = new UpdateScenario(host, (_, _) =>
        {
            requestCount++;
            throw new InvalidOperationException("此场景不应联网。");
        });
        host.Run(() =>
        {
            Assert.Equal(!string.IsNullOrWhiteSpace(new AppUpdateSettings().ManifestUrl), Field<Button>(scenario.Editor, "_check").IsEnabled);
            Assert.Equal(new AppUpdateSettings().ManifestUrl, Field<TextBox>(scenario.Editor, "_manifestUrl").Text);
            Field<TextBox>(scenario.Editor, "_manifestUrl").Text = "http://192.168.1.10/tuantuan/latest.json";
            Assert.True(Field<Button>(scenario.Editor, "_check").IsEnabled);
            Click(Field<Button>(scenario.Editor, "_save"));
            Assert.Equal("http://192.168.1.10/tuantuan/latest.json", scenario.Store.GetSetting(AppUpdateView.SettingsKey, new AppUpdateSettings()).ManifestUrl);
            Assert.Equal(0, requestCount);
            Assert.Empty(scenario.InstallPathList);
            Assert.Equal(Visibility.Collapsed, Field<Button>(scenario.Editor, "_download").Visibility);
            Field<TextBox>(scenario.Editor, "_manifestUrl").Text = "";
            Click(Field<Button>(scenario.Editor, "_save"));
            Assert.Empty(scenario.Store.GetSetting(AppUpdateView.SettingsKey, new AppUpdateSettings()).ManifestUrl);
            Assert.False(Field<Button>(scenario.Editor, "_check").IsEnabled);
        });
    }

    /// <summary>配置更新来源后，首次请求仍必须由用户点击检查触发。</summary>
    [Fact]
    public async Task CheckForUpdateAsync_ConfiguredSource_UsesSourceAfterExplicitCheck()
    {
        var requestUriList = new List<Uri>();
        using var scenario = new UpdateScenario(host, (request, _) =>
        {
            requestUriList.Add(request.RequestUri!);
            return Task.FromResult(CreateManifestResponse([1, 2, 3]));
        }, new AppUpdateSettings { ManifestUrl = "https://updates.example.test/latest.json" });
        const string packagedManifestUrl = "https://updates.example.test/latest.json";
        host.Run(() =>
        {
            Assert.Equal(packagedManifestUrl, Field<TextBox>(scenario.Editor, "_manifestUrl").Text);
            Assert.True(Field<Button>(scenario.Editor, "_check").IsEnabled);
            Assert.Empty(requestUriList);
        });

        await scenario.InvokeOperation("CheckForUpdateAsync").WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new Uri(packagedManifestUrl!), Assert.Single(requestUriList));
        host.Run(() => Assert.Equal(Visibility.Visible, Field<Button>(scenario.Editor, "_download").Visibility));
        Assert.Empty(scenario.InstallPathList);
    }

    [Fact]
    public void AppUpdateView_EmptySource_ShowsManualUpgradeWithoutAdvancedSettingsOrNetwork()
    {
        int requestCount = 0;
        using var scenario = new UpdateScenario(host, (_, _) =>
        {
            requestCount++;
            throw new InvalidOperationException("此场景不应联网。");
        }, new AppUpdateSettings { ManifestUrl = "" });
        host.Run(() =>
        {
            Grid body = Assert.IsType<Grid>(scenario.Editor.Content);
            AppUpdateLayout layout = Assert.IsType<AppUpdateLayout>(body.Children[0]);
            Assert.False(layout.SourceExpander.IsExpanded);
            Assert.False(Field<Button>(scenario.Editor, "_check").IsEnabled);
            Assert.Contains("新版安装包", Field<TextBlock>(scenario.Editor, "_message").Text);
            Assert.DoesNotContain("localhost", Field<TextBox>(scenario.Editor, "_manifestUrl").ToolTip.ToString());
            Assert.Equal(0, requestCount);
        });
    }

    /// <summary>已保存的自定义地址或空地址停用选择不应被安装包默认来源覆盖。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("http://localhost:19999/latest.json")]
    public void AppUpdateView_SavedSource_PreservesExplicitSelectionWithoutNetwork(string manifestUrl)
    {
        int requestCount = 0;
        using var scenario = new UpdateScenario(host, (_, _) =>
        {
            requestCount++;
            throw new InvalidOperationException("此场景不应联网。");
        }, new AppUpdateSettings { ManifestUrl = manifestUrl });
        host.Run(() =>
        {
            Assert.Equal(manifestUrl, Field<TextBox>(scenario.Editor, "_manifestUrl").Text);
            Assert.Equal(manifestUrl.Length != 0, Field<Button>(scenario.Editor, "_check").IsEnabled);
            Assert.Equal(0, requestCount);
            Assert.Empty(scenario.InstallPathList);
        });
    }

    /// <summary>取消或关闭时丢弃晚到的更新结果，不恢复已关闭窗口的控件。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckForUpdateAsync_CancelOrClose_IgnoresLateResponse(bool close)
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken requestToken = default;
        using var scenario = new UpdateScenario(host, (_, token) =>
        {
            requestToken = token;
            return response.Task;
        });
        host.Run(() => Field<TextBox>(scenario.Editor, "_manifestUrl").Text = "http://localhost/latest.json");
        Task pending = scenario.InvokeOperation("CheckForUpdateAsync");
        string statusBeforeClose = "";
        host.Run(() =>
        {
            Assert.False(Field<Button>(scenario.Editor, "_check").IsEnabled);
            Assert.True(Field<TextBox>(scenario.Editor, "_manifestUrl").IsReadOnly);
            statusBeforeClose = Field<TextBlock>(scenario.Editor, "_message").Text;
            if (close) scenario.Editor.Dispose();
            else Click(Field<Button>(scenario.Editor, "_cancel"));
        });
        Assert.True(requestToken.IsCancellationRequested);
        response.SetResult(CreateManifestResponse([1, 2, 3]));
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() =>
        {
            Assert.Equal(Visibility.Collapsed, Field<Button>(scenario.Editor, "_download").Visibility);
            Assert.Empty(scenario.InstallPathList);
            if (close) Assert.Equal(statusBeforeClose, Field<TextBlock>(scenario.Editor, "_message").Text);
            else
            {
                Assert.True(Field<Button>(scenario.Editor, "_check").IsEnabled);
                Assert.Contains("取消", Field<TextBlock>(scenario.Editor, "_message").Text);
            }
        });
    }

    /// <summary>下载后等待显式安装；安装前重新验证，文件被篡改时不得调用安装回调。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallUpdateAsync_AfterDownload_RequiresExplicitActionAndValidPackage(bool tamper)
    {
        byte[] installerBytes = [1, 2, 3, 4];
        using var scenario = new UpdateScenario(host, (request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith(".json", StringComparison.Ordinal)
                ? CreateManifestResponse(installerBytes)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(installerBytes) }));
        host.Run(() => Field<TextBox>(scenario.Editor, "_manifestUrl").Text = "http://localhost/latest.json");
        await scenario.InvokeOperation("CheckForUpdateAsync").WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() => Assert.Equal(Visibility.Visible, Field<Button>(scenario.Editor, "_download").Visibility));
        await scenario.InvokeOperation("DownloadUpdateAsync").WaitAsync(TimeSpan.FromSeconds(5));
        string installerPath = "";
        host.Run(() =>
        {
            Assert.Empty(scenario.InstallPathList);
            Assert.Equal(Visibility.Visible, Field<Button>(scenario.Editor, "_install").Visibility);
            installerPath = Field<string>(scenario.Editor, "_installerPath");
        });
        if (tamper) await File.WriteAllBytesAsync(installerPath, [4, 3, 2, 1]);
        await scenario.InvokeOperation("InstallUpdateAsync").WaitAsync(TimeSpan.FromSeconds(5));
        host.Run(() =>
        {
            if (tamper)
            {
                Assert.Empty(scenario.InstallPathList);
                Assert.Contains("SHA-256", Field<TextBlock>(scenario.Editor, "_message").Text);
                Assert.Equal(Visibility.Visible, Field<Button>(scenario.Editor, "_download").Visibility);
                Assert.Equal(Visibility.Collapsed, Field<Button>(scenario.Editor, "_install").Visibility);
            }
            else Assert.Equal(installerPath, Assert.Single(scenario.InstallPathList));
        });
    }

    private static HttpResponseMessage CreateManifestResponse(byte[] installerBytes) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            version = "1.0.1", releaseDate = "2026-10-14", notes = "修复与改进", url = "Tuantuan-1.0.1-Setup.exe",
            sha256 = Convert.ToHexString(SHA256.HashData(installerBytes)), size = installerBytes.Length
        }))
    };

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class UpdateScenario : IDisposable
    {
        private readonly HiddenWpfHost _host;
        private readonly string _root = Path.Combine(Path.GetTempPath(), "TuantuanAppUpdateViewTests");
        private readonly string _directory;
        private readonly HttpClient _client;
        private readonly AppUpdateService _service;

        internal UpdateScenario(HiddenWpfHost host, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond,
            AppUpdateSettings? savedSettings = null)
        {
            _host = host;
            _directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            Store = new DataStore(Path.Combine(_directory, "data"));
            Store.Initialize();
            if (savedSettings is not null) Store.SetSetting(AppUpdateView.SettingsKey, savedSettings);
            _client = new HttpClient(new UpdateHandler(respond));
            _service = new AppUpdateService("1.0.0", _client, Path.Combine(_directory, "updates"));
            host.Run(() => Editor = new AppUpdateView(Store, InstallPathList.Add, _service));
        }

        internal DataStore Store { get; }
        internal AppUpdateView Editor { get; private set; } = null!;
        internal List<string> InstallPathList { get; } = [];

        internal Task InvokeOperation(string methodName)
        {
            Task? operation = null;
            _host.Run(() => operation = (Task)typeof(AppUpdateView)
                .GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Editor, null)!);
            return operation!;
        }

        public void Dispose()
        {
            _host.Run(Editor.Dispose);
            _service.Dispose();
            _client.Dispose();
            Assert.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, Path.GetFullPath(_directory));
            Directory.Delete(_directory, true);
        }
    }

    private sealed class UpdateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request, cancellationToken);
    }
}
