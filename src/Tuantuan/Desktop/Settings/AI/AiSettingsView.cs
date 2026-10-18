using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Tuantuan.AI;
using Tuantuan.Data;

namespace Tuantuan.Desktop;

/// <summary>可内嵌的云端和本地 AI 编辑器，只在明确点击测试时发送固定测试文本。</summary>
internal sealed class AiSettingsView : SettingsEditor
{
    internal const string SettingsKey = "ai.connection";

    #region 配置与控件

    private readonly DataStore _store;
    private readonly AiClient _client;
    private readonly ComboBox _provider;
    private readonly TextBox _baseUrl;
    private readonly TextBox _model;
    private readonly PasswordBox _apiKey;
    private readonly CheckBox _clearKey;
    private readonly TextBox _timeout;
    private readonly TextBox _maxTokens;
    private readonly TextBox _context;
    private readonly StackPanel _form;
    private readonly Button _save;
    private readonly Button _test;
    private readonly Button _stop;
    private AiSettings _draftSettings;
    private CancellationTokenSource? _requestCancellation;
    private bool _isClosed;
    private bool _isChangingProvider;

    #endregion

    internal AiSettingsView(DataStore store, AiClient client, Action<string, bool> reportStatus, Action<string> showSuccess)
        : base(reportStatus, showSuccess)
    {
        var layout = new AiSettingsLayout();
        Body.Children.Add(layout);
        _provider = layout.Provider;
        _baseUrl = layout.BaseUrl;
        _model = layout.Model;
        _apiKey = layout.ApiKey;
        _clearKey = layout.ClearKey;
        _timeout = layout.Timeout;
        _maxTokens = layout.MaxTokens;
        _context = layout.Context;
        _form = layout.Form;
        _save = layout.SaveButton;
        _test = layout.TestButton;
        _stop = layout.StopButton;
        _provider.ItemsSource = new[] { "云端 API", "本地 AI" };
        _store = store;
        _client = client;
        _draftSettings = store.GetSetting(SettingsKey, new AiSettings());
        _provider.SelectedIndex = (int)_draftSettings.Provider;
        _timeout.Text = _draftSettings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        _maxTokens.Text = _draftSettings.MaxOutputTokens.ToString(CultureInfo.InvariantCulture);
        _context.Text = _draftSettings.ContextCharacters.ToString(CultureInfo.InvariantCulture);
        LoadEndpoint();

        _save.Click += (_, _) => RunAction(SaveSettings, "AI 设置未保存");
        _test.Click += async (_, _) => await TestConnectionAsync();
        _stop.Click += (_, _) => _requestCancellation?.Cancel();

        _provider.SelectionChanged += (_, _) => ChangeProvider();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isClosed)
        {
            _isClosed = true;
            _requestCancellation?.Cancel();
            _apiKey.Clear();
        }
        base.Dispose(disposing);
    }

    #region 配置编辑

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(CreateLabel(label));
        panel.Children.Add(control);
    }

    private void ChangeProvider()
    {
        if (_isChangingProvider) return;
        _isChangingProvider = true;
        try
        {
            AiEndpoint current = ReadEndpoint();
            _draftSettings = _draftSettings.Provider == AiProvider.Cloud
                ? _draftSettings with { Cloud = current } : _draftSettings with { Local = current };
            _draftSettings = _draftSettings with { Provider = (AiProvider)_provider.SelectedIndex };
            LoadEndpoint();
            SetStatus("");
        }
        catch (Exception exception)
        {
            SetStatus(AiClient.DescribeFailure(exception, false), true);
            _provider.SelectedIndex = (int)_draftSettings.Provider;
        }
        finally { _isChangingProvider = false; }
    }

    private void LoadEndpoint()
    {
        _baseUrl.Text = _draftSettings.ActiveEndpoint.BaseUrl;
        _model.Text = _draftSettings.ActiveEndpoint.Model;
        _apiKey.Clear();
        _clearKey.IsChecked = false;
    }

    private AiEndpoint ReadEndpoint()
    {
        AiEndpoint previous = _draftSettings.ActiveEndpoint;
        string protectedKey = previous.ProtectedApiKey;
        if (_clearKey.IsChecked == true) protectedKey = "";
        if (!string.IsNullOrWhiteSpace(_apiKey.Password)) protectedKey = AiSecret.Protect(_apiKey.Password);
        // 更改基础地址时，不把旧地址的凭据悄悄转交给另一个服务。
        else if (_clearKey.IsChecked != true && protectedKey.Length != 0 && !string.Equals(_baseUrl.Text.Trim().TrimEnd('/'), previous.BaseUrl.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            throw new AiException("修改 API 地址后请重新填写密钥，或勾选清除旧密钥。");
        return new AiEndpoint { BaseUrl = _baseUrl.Text.Trim(), Model = _model.Text.Trim(), ProtectedApiKey = protectedKey };
    }

    private AiSettings ReadSettings()
    {
        if (!int.TryParse(_timeout.Text, out int timeout) || !int.TryParse(_maxTokens.Text, out int tokens) || !int.TryParse(_context.Text, out int context))
            throw new AiException("超时、输出上限和上下文预算需要填写整数。");
        AiEndpoint endpoint = ReadEndpoint();
        AiSettings settings = _draftSettings with { TimeoutSeconds = timeout, MaxOutputTokens = tokens, ContextCharacters = context };
        settings = settings.Provider == AiProvider.Cloud ? settings with { Cloud = endpoint } : settings with { Local = endpoint };
        settings.Validate(requireKey: false);
        return settings;
    }

    private void SaveSettings()
    {
        AiSettings settings = ReadSettings();
        _store.SetSetting(SettingsKey, settings);
        _draftSettings = settings;
        _apiKey.Clear();
        _clearKey.IsChecked = false;
        ShowSuccess("AI 设置已保存，下次发送时使用");
    }

    #endregion

    private async Task TestConnectionAsync()
    {
        if (_isClosed || _requestCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _requestCancellation = cancellation;
        _form.IsEnabled = _save.IsEnabled = _test.IsEnabled = false;
        _stop.IsEnabled = true;
        try
        {
            AiSettings settings = ReadSettings() with { MaxOutputTokens = 64 };
            SetStatus("正在发送测试消息…");
            await foreach (string _ in _client.StreamReplyAsync(settings, [new AiMessage("user", "请只回复 OK。")], cancellation.Token)) { }
            if (!_isClosed) ShowSuccess("连接成功，保存后生效");
        }
        catch (Exception exception)
        {
            if (!_isClosed) SetStatus(AiClient.DescribeFailure(exception, cancellation.IsCancellationRequested), true);
        }
        finally
        {
            _requestCancellation = null;
            if (!_isClosed) { _form.IsEnabled = _save.IsEnabled = _test.IsEnabled = true; _stop.IsEnabled = false; }
        }
    }
}
