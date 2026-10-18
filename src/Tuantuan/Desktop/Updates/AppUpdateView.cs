using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Tuantuan.Data;

namespace Tuantuan.Desktop;

/// <summary>仅在用户明确操作时检查、下载和验证更新；关闭设置窗口会取消进行中的请求。</summary>
internal sealed class AppUpdateView : SettingsEditor
{
    internal const string SettingsKey = "app.update";

    #region 配置与控件

    private readonly DataStore _store;
    private readonly AppUpdateService _service;
    private readonly bool _ownsService;
    private readonly Action<string>? _installUpdate;
    private readonly TextBox _manifestUrl;
    private readonly TextBlock _message;
    private readonly TextBlock _releaseDetails;
    private readonly ProgressBar _progress;
    private readonly Button _save;
    private readonly Button _check;
    private readonly Button _download;
    private readonly Button _install;
    private readonly Button _cancel;
    private AppUpdateRelease? _availableRelease;
    private string? _installerPath;
    private CancellationTokenSource? _operationCancellation;
    private bool _isClosed;

    #endregion

    internal AppUpdateView(DataStore store, Action<string>? installUpdate, AppUpdateService? service = null)
        : base((_, _) => { }, _ => { })
    {
        var layout = new AppUpdateLayout();
        Body.Children.Add(layout);
        _manifestUrl = layout.ManifestUrl;
        _message = layout.Message;
        _releaseDetails = layout.ReleaseDetails;
        _progress = layout.Progress;
        _save = layout.SaveButton;
        _check = layout.CheckButton;
        _download = layout.DownloadButton;
        _install = layout.InstallButton;
        _cancel = layout.CancelButton;
        _store = store;
        _installUpdate = installUpdate;
        _ownsService = service is null;
        string currentVersion = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        _service = service ?? new AppUpdateService(currentVersion, cacheDirectory: Path.Combine(store.DataDirectory, "updates"));
        _manifestUrl.Text = store.GetSetting(SettingsKey, new AppUpdateSettings()).ManifestUrl;
        _manifestUrl.TextWrapping = TextWrapping.Wrap;
        _manifestUrl.ToolTip = "本机更新网站例如 http://localhost:18765/latest.json。支持 HTTPS；局域网 HTTP 请使用私有 IP。";

        layout.Version.Text = $"当前版本 · {currentVersion}";
        layout.SourceExpander.IsExpanded = string.IsNullOrWhiteSpace(_manifestUrl.Text);
        _save.Click += (_, _) => SaveUpdateSettings();
        _check.Click += async (_, _) => await CheckForUpdateAsync();
        _download.Click += async (_, _) => await DownloadUpdateAsync();
        _install.Click += async (_, _) => await InstallUpdateAsync();
        _cancel.Click += (_, _) => _operationCancellation?.Cancel();
        _manifestUrl.TextChanged += (_, _) =>
        {
            ClearAvailableUpdate();
            ShowUpdateStatus("地址已修改，保存后可在下次继续使用。");
        };
        ShowUpdateStatus(string.IsNullOrWhiteSpace(_manifestUrl.Text) ? "更新检查已停用，可在高级设置中重新设置更新来源。" : "点击“检查更新”获取可用版本。");
        UpdateControls();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isClosed)
        {
            _isClosed = true;
            _operationCancellation?.Cancel();
            if (_ownsService) _service.Dispose();
        }
        base.Dispose(disposing);
    }

    #region 保存、检查与安装

    private void SaveUpdateSettings()
    {
        if (_isClosed || _operationCancellation is not null) return;
        try
        {
            string manifestUrl = _manifestUrl.Text.Trim();
            if (manifestUrl.Length != 0) _ = AppUpdateService.GetManifestUri(manifestUrl);
            _store.SetSetting(SettingsKey, new AppUpdateSettings { ManifestUrl = manifestUrl });
            ShowUpdateStatus(manifestUrl.Length == 0 ? "已停用更新检查。" : "更新地址已保存。");
        }
        catch (Exception exception) { ShowUpdateStatus(AppUpdateService.DescribeFailure(exception, false), true); }
    }

    private Task CheckForUpdateAsync() => RunUpdateOperationAsync(async cancellationToken =>
    {
        ClearAvailableUpdate();
        AppUpdateRelease? release = await _service.CheckForUpdateAsync(_manifestUrl.Text.Trim(), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_isClosed) return;
        _availableRelease = release;
        if (release is null)
        {
            ShowUpdateStatus("当前已是最新版本。");
            return;
        }
        _releaseDetails.Text = $"新版本 · {release.Version}\n{release.ReleaseDate}\n\n{release.Notes}".TrimEnd();
        _releaseDetails.Visibility = Visibility.Visible;
        ShowUpdateStatus("发现新版本，可下载后安装。现有数据和设置会保留。");
    }, "正在检查更新…");

    private Task DownloadUpdateAsync() => RunUpdateOperationAsync(async cancellationToken =>
    {
        AppUpdateRelease release = _availableRelease ?? throw new InvalidOperationException("请先检查更新。");
        var progress = new Progress<double>(value =>
        {
            if (_isClosed || cancellationToken.IsCancellationRequested || _operationCancellation?.Token != cancellationToken) return;
            _progress.IsIndeterminate = false;
            _progress.Value = value * 100;
            ShowUpdateStatus($"正在下载更新… {value:P0}");
        });
        string installerPath = await _service.DownloadUpdateAsync(release, progress, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_isClosed) return;
        _installerPath = installerPath;
        ShowUpdateStatus("下载完成，安装包已验证。点击“安装更新并退出”继续。");
    }, "正在下载更新…");

    private Task InstallUpdateAsync() => RunUpdateOperationAsync(async cancellationToken =>
    {
        AppUpdateRelease release = _availableRelease ?? throw new InvalidOperationException("请先检查更新。");
        string installerPath = _installerPath ?? throw new InvalidOperationException("请先下载更新。");
        if (_installUpdate is null) throw new InvalidOperationException("当前窗口无法启动安装程序。");
        try { await _service.VerifyInstallerAsync(release, installerPath, cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _installerPath = null;
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!_isClosed) _installUpdate(installerPath);
    }, "正在验证安装包…");

    private async Task RunUpdateOperationAsync(Func<CancellationToken, Task> operation, string status)
    {
        if (_isClosed || _operationCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        _progress.IsIndeterminate = true;
        ShowUpdateStatus(status);
        UpdateControls();
        try { await operation(cancellation.Token); }
        catch (Exception exception)
        {
            if (!_isClosed)
                ShowUpdateStatus(AppUpdateService.DescribeFailure(exception, cancellation.IsCancellationRequested), !cancellation.IsCancellationRequested);
        }
        finally
        {
            _operationCancellation = null;
            if (!_isClosed) UpdateControls();
        }
    }

    #endregion

    #region 状态展示

    private void ClearAvailableUpdate()
    {
        _availableRelease = null;
        _installerPath = null;
        _releaseDetails.Text = "";
        _releaseDetails.Visibility = Visibility.Collapsed;
        UpdateControls();
    }

    private void UpdateControls()
    {
        bool isBusy = _operationCancellation is not null;
        _manifestUrl.IsReadOnly = isBusy;
        _save.IsEnabled = !isBusy;
        _check.IsEnabled = !isBusy && !string.IsNullOrWhiteSpace(_manifestUrl.Text);
        _download.IsEnabled = !isBusy;
        _download.Visibility = _availableRelease is not null && _installerPath is null ? Visibility.Visible : Visibility.Collapsed;
        _install.IsEnabled = !isBusy && _installUpdate is not null;
        _install.Visibility = _installerPath is not null ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Visibility = _progress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowUpdateStatus(string message, bool isError = false)
    {
        _message.Text = message;
        _message.SetResourceReference(TextBlock.ForegroundProperty, isError ? "ErrorTextBrush" : "MutedBrush");
    }

    #endregion
}

/// <summary>默认使用安装包内置的更新源，保留用户覆盖地址或显式停用的选择；读取配置不发起请求。</summary>
internal sealed record AppUpdateSettings
{
    public string ManifestUrl { get; init; } = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(metadata => metadata.Key == "TuantuanUpdateManifestUrl")?.Value ?? "";
}
