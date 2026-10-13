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
    private readonly ComboBox _provider = new() { ItemsSource = new[] { "云端 API", "本地 AI" } };
    private readonly TextBox _baseUrl = CreateTextBox("API 基础地址");
    private readonly TextBox _model = CreateTextBox("模型名称");
    private readonly PasswordBox _apiKey = new() { Padding = new Thickness(10, 7, 10, 7), MinHeight = 36 };
    private readonly CheckBox _clearKey = new() { Content = "清除已保存的密钥", ToolTip = "仅清除当前提供方的密钥。", Margin = new Thickness(0, 9, 0, 0) };
    private readonly TextBox _timeout = CreateTextBox("超时（秒）");
    private readonly TextBox _maxTokens = CreateTextBox("输出上限（token）");
    private readonly TextBox _context = CreateTextBox("上下文预算（字符）");
    private readonly StackPanel _form = new();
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
        _store = store;
        _client = client;
        _draftSettings = store.GetSetting(SettingsKey, new AiSettings());
        _provider.SelectedIndex = (int)_draftSettings.Provider;
        _timeout.Text = _draftSettings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        _maxTokens.Text = _draftSettings.MaxOutputTokens.ToString(CultureInfo.InvariantCulture);
        _context.Text = _draftSettings.ContextCharacters.ToString(CultureInfo.InvariantCulture);
        LoadEndpoint();

        var layout = new DockPanel();
        var actions = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        _save = CreateButton("保存设置", () => RunAction(SaveSettings, "AI 设置未保存"), true);
        _save.Margin = new Thickness(0);
        DockPanel.SetDock(_save, Dock.Right);
        _test = CreateButton("测试连接", () => { });
        _test.ToolTip = "发送一条固定测试消息；云端按服务商规则计费。测试使用当前表单，需另点保存才能应用。";
        _test.Click += async (_, _) => await TestConnectionAsync();
        _stop = CreateButton("停止", () => _requestCancellation?.Cancel());
        _stop.IsEnabled = false;
        actions.Children.Add(_save);
        actions.Children.Add(_test);
        actions.Children.Add(_stop);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);

        var scroll = new ScrollViewer
        {
            Content = _form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _form.HorizontalAlignment = HorizontalAlignment.Left;
        _form.SetBinding(WidthProperty, new Binding(nameof(ScrollViewer.ViewportWidth)) { Source = scroll });
        layout.Children.Add(scroll);
        Body.Children.Add(layout);

        AddPageHeader(_form, "AI 模型");
        StackPanel connection = CreateSection(_form);
        AddField(connection, "使用方式", _provider);
        AddField(connection, "API 基础地址", _baseUrl);
        _baseUrl.ToolTip = "DeepSeek：https://api.deepseek.com；Ollama：http://127.0.0.1:11434/v1；其他服务须兼容 Chat Completions。";

        var credentials = new Grid();
        credentials.ColumnDefinitions.Add(new ColumnDefinition());
        credentials.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        credentials.ColumnDefinitions.Add(new ColumnDefinition());
        var modelField = new StackPanel();
        var keyField = new StackPanel();
        AddField(modelField, "模型名称", _model);
        AddField(keyField, "API Key", _apiKey);
        Grid.SetColumn(keyField, 2);
        credentials.Children.Add(modelField);
        credentials.Children.Add(keyField);
        connection.Children.Add(credentials);
        System.Windows.Automation.AutomationProperties.SetName(_apiKey, "API Key");
        _apiKey.ToolTip = "留空保留已保存的密钥；云端首次使用需填写，本地服务通常无需密钥。密钥由当前 Windows 用户加密保存，换电脑或用户后需重新输入。";
        connection.Children.Add(_clearKey);

        StackPanel advanced = CreateAdvanced(_form);
        AddField(advanced, "超时（秒）", _timeout);
        AddField(advanced, "输出上限（token）", _maxTokens);
        AddField(advanced, "上下文预算（字符）", _context);
        _context.ToolTip = "按字符保留最近完整轮次，并非精确 token 计数。较小预算可减少发送的历史内容。";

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
