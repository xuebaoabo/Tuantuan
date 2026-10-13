using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Tuantuan.AI;
using Tuantuan.Data;

namespace Tuantuan.Desktop;

/// <summary>同一设置页内编辑各语音服务；仅显式试听时生成语音，保存只写入本机。</summary>
internal sealed class SpeechSettingsView : SettingsEditor
{
    #region 字段与构造

    private readonly DataStore _store;
    private readonly SpeechService? _speech;
    private readonly object _previewItem = new();
    private readonly Func<IReadOnlyList<WindowsSpeechVoice>> _getWindowsVoices;
    private readonly ComboBox _provider = new()
    {
        ItemsSource = new[]
        {
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Windows, "Windows 本地朗读（默认）"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.OpenAi, "云端兼容接口"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Azure, "Azure Speech"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Kokoro, "Kokoro 本地"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.CosyVoice, "CosyVoice 本地"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Doubao, "豆包语音"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.MiniMax, "MiniMax Speech"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Aliyun, "阿里云百炼 Qwen TTS"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Tencent, "腾讯云 TTS"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.ElevenLabs, "ElevenLabs"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.Cartesia, "Cartesia"),
            new KeyValuePair<SpeechProvider, string>(SpeechProvider.SiliconFlow, "硅基流动")
        },
        SelectedValuePath = "Key", DisplayMemberPath = "Value"
    };
    private readonly CheckBox _autoPlayChatReplies = new() { Content = "自动朗读聊天回复", Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _autoPlayTranslations = new() { Content = "自动朗读译文", Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox _baseUrl = CreateTextBox("语音 API 基础地址");
    private readonly TextBox _model = CreateTextBox("语音模型名称");
    private readonly TextBox _voice = CreateTextBox("音色名称");
    private readonly TextBox _speed = CreateTextBox("语速（0.25–4）");
    private readonly TextBox _timeout = CreateTextBox("语音超时（秒）");
    private readonly PasswordBox _apiKey = new() { Padding = new Thickness(8), MinHeight = 32 };
    private readonly CheckBox _clearKey = new() { Content = "清除已保存密钥", Margin = new Thickness(0, 7, 0, 0) };
    private readonly StackPanel _form = new();
    private readonly StackPanel _providerForm = new();
    private readonly ComboBox _windowsVoice = new()
    {
        SelectedValuePath = "Key", HorizontalContentAlignment = HorizontalAlignment.Stretch,
        ItemTemplateSelector = new WindowsVoiceTemplateSelector()
    };
    private readonly TextBox _windowsRate = CreateTextBox("Windows 语速（-10–10）");
    private readonly TextBlock _windowsVoiceStatus = new()
    {
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0), FontSize = 11
    };
    private readonly Button _refreshWindowsVoices;
    private readonly DockPanel _windowsVoiceRow = new();
    private readonly TextBox _azureRegion = CreateTextBox("Azure 区域");
    private readonly ComboBox _cosyVoiceMode = new() { ItemsSource = new[] { "内置音色（SFT）", "参考音频（Zero-shot）" } };
    private readonly TextBox _promptAudio = CreateTextBox("参考 WAV 文件路径");
    private readonly TextBox _promptText = CreateTextBox("参考音频对应文字", true);
    private readonly ComboBox _sampleRate = new() { ItemsSource = new[] { 16000, 22050, 24000, 44100, 48000 } };
    private readonly StackPanel _referenceForm = new();
    private readonly StackPanel _speedForm = new();
    private readonly TextBlock _speedLabel = CreateLabel("语速");
    private readonly TextBox _resourceId = CreateTextBox("语音资源 ID");
    private readonly TextBox _cloudRegion = CreateTextBox("云端区域");
    private readonly TextBox _secretId = CreateTextBox("SecretId");
    private readonly TextBox _cloudLanguage = CreateTextBox("语言");
    private readonly ComboBox _tencentLanguage = new() { ItemsSource = new[] { "中文", "英文" } };
    private readonly Button _save;
    private readonly Button _preview;
    private SpeechSettings _savedSettings;
    private bool _isChangingProvider;
    private bool _isLoadingEndpoint;
    private bool _isPreviewActive;
    private bool _isDisposed;

    internal SpeechSettingsView(
        DataStore store,
        Action<string, bool> reportStatus,
        Action<string> showSuccess,
        SpeechService? speech = null,
        Func<IReadOnlyList<WindowsSpeechVoice>>? getWindowsVoices = null)
        : base(reportStatus, showSuccess)
    {
        _store = store;
        _speech = speech;
        _getWindowsVoices = getWindowsVoices ?? WindowsSpeechClient.GetInstalledVoices;
        _savedSettings = store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
        _provider.SelectedValue = _savedSettings.Provider;
        _autoPlayChatReplies.IsChecked = _savedSettings.AutoPlayChatReplies;
        _autoPlayTranslations.IsChecked = _savedSettings.AutoPlayTranslations;
        _speed.Text = _savedSettings.Speed.ToString(CultureInfo.InvariantCulture);
        _timeout.Text = _savedSettings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        _refreshWindowsVoices = CreateButton("刷新", () =>
            LoadWindowsVoices(_windowsVoice.SelectedValue as string ?? _savedSettings.WindowsVoiceId));
        _refreshWindowsVoices.ToolTip = "刷新系统音色";
        _refreshWindowsVoices.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_refreshWindowsVoices, Dock.Right);
        _windowsVoiceRow.Children.Add(_refreshWindowsVoices);
        _windowsVoiceRow.Children.Add(_windowsVoice);

        var layout = new DockPanel();
        var actions = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        _save = CreateButton("保存设置", () => RunAction(SaveSettings, "语音设置未保存"), true);
        _save.Margin = new Thickness(0);
        DockPanel.SetDock(_save, Dock.Right);
        actions.Children.Add(_save);
        _preview = CreateButton("试听", () => { });
        _preview.Click += async (_, _) => await PreviewSpeechAsync();
        _preview.Visibility = speech is null ? Visibility.Collapsed : Visibility.Visible;
        _preview.ToolTip = "用当前配置朗读一段示例文字，无需先保存。";
        actions.Children.Add(_preview);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        var scroll = new ScrollViewer
        {
            Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        // 固定表单到实际可视宽度，避免较长的音色或标签撑宽整个纵向面板。
        _form.HorizontalAlignment = HorizontalAlignment.Left;
        _form.SetBinding(WidthProperty, new Binding(nameof(ScrollViewer.ViewportWidth)) { Source = scroll });
        layout.Children.Add(scroll);
        Body.Children.Add(layout);

        AddPageHeader(_form, "语音");
        StackPanel serviceSection = CreateSection(_form);
        AddField(serviceSection, "语音服务", _provider);
        _autoPlayChatReplies.SetResourceReference(StyleProperty, "SettingsSwitch");
        _autoPlayTranslations.SetResourceReference(StyleProperty, "SettingsSwitch");
        _autoPlayChatReplies.MinHeight = _autoPlayTranslations.MinHeight = 34;
        _autoPlayChatReplies.Margin = new Thickness(0, 6, 0, 0);
        _autoPlayTranslations.Margin = new Thickness(0);
        serviceSection.Children.Add(_autoPlayChatReplies);
        serviceSection.Children.Add(_autoPlayTranslations);
        _autoPlayChatReplies.ToolTip = "新回复完成后自动朗读。云端模式会将回复发送到所选服务；单次最多 4096 字符。";
        _autoPlayTranslations.ToolTip = "新译文完成后自动朗读，不补播历史译文。云端模式会将译文发送到所选服务。";
        StackPanel voiceSection = CreateSection(_form, "声音设置");
        voiceSection.Children.Add(_providerForm);
        System.Windows.Automation.AutomationProperties.SetName(_apiKey, "语音 API Key");
        _speedForm.Children.Add(_speedLabel);
        _speedForm.Children.Add(_speed);
        voiceSection.Children.Add(_speedForm);
        _timeout.ToolTip = "语音合成总超时，范围 10–600 秒，默认 120 秒。";
        AddField(CreateAdvanced(_form), "超时（秒）", _timeout);
        LoadEndpoint();
        _provider.SelectionChanged += (_, _) =>
        {
            if (_isChangingProvider) return;
            _isChangingProvider = true;
            try
            {
                SpeechSettings current = ReadSettings();
                if (_provider.SelectedValue is not SpeechProvider provider) throw new AiException("请选择语音服务。");
                _savedSettings = current with { Provider = provider };
                LoadEndpoint();
                SetStatus("");
            }
            catch (Exception exception)
            {
                SetStatus(exception is AiException ? exception.Message : "语音服务切换失败，请检查当前配置。", true);
                _provider.SelectedValue = _savedSettings.Provider;
            }
            finally { _isChangingProvider = false; }
        };
        _cosyVoiceMode.SelectionChanged += (_, _) =>
        {
            if (_isLoadingEndpoint) return;
            _sampleRate.SelectedItem = _cosyVoiceMode.SelectedIndex == 0 ? 22050 : 24000;
            _referenceForm.Visibility = _cosyVoiceMode.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        };
        if (_speech is not null) _speech.Changed += UpdateSpeechPreview;
    }

    #endregion

    #region 试听与生命周期

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            _isDisposed = true;
            _apiKey.Clear();
            if (_speech is not null)
            {
                _speech.Changed -= UpdateSpeechPreview;
                _speech.Stop(this);
            }
        }
        base.Dispose(disposing);
    }

    private async Task PreviewSpeechAsync()
    {
        if (_isDisposed || _speech is null) return;
        try
        {
            if (ReferenceEquals(_speech.CurrentOwner, this) && _speech.State != SpeechPlaybackState.Idle)
            {
                _speech.Stop(this);
                return;
            }
            SpeechSettings settings = ReadSettings();
            await _speech.ToggleAsync(this, _previewItem, settings, "你好，我是团团。很高兴陪你度过今天，愿你拥有轻松愉快的一天。");
        }
        catch (Exception exception)
        {
            if (!_isDisposed)
                SetStatus(exception is AiException ? exception.Message : "语音试听未能开始，请检查当前配置后重试。", true);
        }
    }

    private void UpdateSpeechPreview()
    {
        if (_isDisposed || _speech is null) return;
        bool isOwned = ReferenceEquals(_speech.CurrentOwner, this);
        bool isActive = isOwned && _speech.State != SpeechPlaybackState.Idle;
        _preview.Content = isActive ? "停止试听" : "试听";
        if (isOwned)
        {
            if (_speech.IsError) SetStatus(_speech.Status, true);
            else if (isActive) SetStatus(_speech.Status);
            else if (_speech.Status == "语音已停止。") SetStatus("");
            else ShowSuccess("试听结束");
        }
        else if (_isPreviewActive) SetStatus("");
        _isPreviewActive = isActive;
    }

    #endregion

    #region 配置校验与保存

    private static void AddField(Panel panel, string label, Control control)
    {
        TextBlock labelText = CreateLabel(label);
        labelText.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(labelText);
        panel.Children.Add(control);
    }

    private void LoadEndpoint()
    {
        _isLoadingEndpoint = true;
        try
        {
            _providerForm.Children.Clear();
            _referenceForm.Children.Clear();
            _apiKey.Clear();
            _clearKey.IsChecked = false;
            _speedForm.Visibility = _savedSettings.Provider is SpeechProvider.Windows or SpeechProvider.CosyVoice or SpeechProvider.Aliyun
                ? Visibility.Collapsed : Visibility.Visible;
            _speed.ToolTip = _savedSettings.Provider switch
            {
                SpeechProvider.Azure or SpeechProvider.Doubao or SpeechProvider.MiniMax => "1 为正常语速，可填写 0.5–2。",
                SpeechProvider.Tencent => "1 为正常语速，可填写 0.6–2.5。",
                SpeechProvider.ElevenLabs => "可填写 0.7–1.2；v3/v4 等不支持调速的模型请使用 1。",
                SpeechProvider.Cartesia => "1 为正常语速，可填写 0.6–1.5。", _ => "1 为正常语速，可填写 0.25–4。"
            };
            _provider.ToolTip = _savedSettings.Provider switch
            {
                SpeechProvider.Windows => "使用 Windows 已安装的系统音色，免费离线，无需 API Key。",
                SpeechProvider.OpenAi => "兼容 OpenAI audio/speech 的云端语音服务。",
                SpeechProvider.Azure => "使用 Azure Speech 资源的区域、音色和 Key。",
                SpeechProvider.Kokoro => "连接已启动的本机 Kokoro-FastAPI 服务，无需云端 Key。",
                SpeechProvider.CosyVoice => "连接已启动的本机 CosyVoice 官方 FastAPI 服务，无需云端 Key。",
                _ => null
            };
            _apiKey.ToolTip = "留空保留已保存的密钥，首次使用需填写。密钥由当前 Windows 用户加密，语音与聊天密钥分开保存。";
            switch (_savedSettings.Provider)
            {
                case SpeechProvider.Windows:
                    _windowsRate.Text = _savedSettings.WindowsRate.ToString(CultureInfo.InvariantCulture);
                    _windowsRate.ToolTip = "0 为系统正常语速，负数放慢，正数加快。填写 -10 到 10 的整数。";
                    _windowsVoice.SetBinding(ToolTipProperty, new Binding("SelectedItem.Value") { Source = _windowsVoice });
                    TextSearch.SetTextPath(_windowsVoice, "Value");
                    System.Windows.Automation.AutomationProperties.SetName(_windowsVoice, "Windows 系统音色");
                    _providerForm.Children.Add(CreateLabel("系统音色"));
                    _providerForm.Children.Add(_windowsVoiceRow);
                    _providerForm.Children.Add(_windowsVoiceStatus);
                    AddField(_providerForm, "语速", _windowsRate);
                    LoadWindowsVoices(_savedSettings.WindowsVoiceId);
                    break;
                case SpeechProvider.OpenAi:
                    _baseUrl.Text = _savedSettings.BaseUrl;
                    _baseUrl.ToolTip = "HTTPS 地址，服务需兼容 OpenAI audio/speech。";
                    _model.Text = _savedSettings.Model;
                    _voice.Text = _savedSettings.Voice;
                    _voice.ToolTip = "填写该服务支持的音色名称，例如 coral。";
                    AddField(_providerForm, "语音 API 基础地址", _baseUrl);
                    AddField(_providerForm, "语音模型名称", _model);
                    AddField(_providerForm, "音色名称", _voice);
                    AddField(_providerForm, "API Key", _apiKey);
                    _providerForm.Children.Add(_clearKey);
                    break;
                case SpeechProvider.Azure:
                    _azureRegion.Text = _savedSettings.AzureRegion;
                    _azureRegion.ToolTip = "Azure Speech 资源的区域标识，例如 eastasia、southeastasia、eastus；不是资源名称。";
                    _voice.Text = _savedSettings.AzureVoice;
                    _voice.ToolTip = "例如中文 zh-CN-XiaoxiaoNeural；英文 en-US-JennyNeural。";
                    AddField(_providerForm, "Azure 资源区域", _azureRegion);
                    AddField(_providerForm, "Azure 音色", _voice);
                    AddField(_providerForm, "Speech Key", _apiKey);
                    _providerForm.Children.Add(_clearKey);
                    break;
                case SpeechProvider.Kokoro:
                    _baseUrl.Text = _savedSettings.KokoroBaseUrl;
                    _baseUrl.ToolTip = "Kokoro-FastAPI 本机服务，例如 http://127.0.0.1:8880/v1；无需 Key。";
                    _model.Text = _savedSettings.KokoroModel;
                    _voice.Text = _savedSettings.KokoroVoice;
                    _voice.ToolTip = "中文可用 zf_xiaobei、zm_yunxi；英文可用 af_heart。填写服务已安装的音色。";
                    AddField(_providerForm, "Kokoro 本机地址", _baseUrl);
                    AddField(_providerForm, "模型名称", _model);
                    AddField(_providerForm, "音色名称", _voice);
                    break;
                case SpeechProvider.CosyVoice:
                    _baseUrl.Text = _savedSettings.CosyVoiceBaseUrl;
                    _baseUrl.ToolTip = "CosyVoice 官方 FastAPI 本机服务，例如 http://127.0.0.1:50000；无需 Key。";
                    _voice.Text = _savedSettings.CosyVoiceSpeaker;
                    _voice.ToolTip = "内置音色需要 SFT 模型，例如 CosyVoice-300M-SFT 的“中文女”。参考音频模式忽略此项。";
                    _cosyVoiceMode.SelectedIndex = (int)_savedSettings.CosyVoiceMode;
                    _promptAudio.Text = _savedSettings.CosyVoicePromptAudioPath;
                    _promptAudio.ToolTip = "本机 WAV 文件完整路径；仅发送到配置的本机 CosyVoice 服务，最大 10 MiB。";
                    _promptText.Text = _savedSettings.CosyVoicePromptText;
                    _promptText.Height = 64;
                    _promptText.MaxLength = 4096;
                    _sampleRate.SelectedItem = _savedSettings.CosyVoiceSampleRate;
                    _sampleRate.ToolTip = "须与模型原生输出一致：CosyVoice-300M-SFT 为 22050；CosyVoice2/3 通常为 24000。";
                    AddField(_providerForm, "CosyVoice 本机地址", _baseUrl);
                    AddField(_providerForm, "合成方式", _cosyVoiceMode);
                    AddField(_providerForm, "内置音色", _voice);
                    AddField(_referenceForm, "参考 WAV 文件路径", _promptAudio);
                    AddField(_referenceForm, "参考音频对应文字", _promptText);
                    _referenceForm.Visibility = _savedSettings.CosyVoiceMode == CosyVoiceMode.ZeroShot ? Visibility.Visible : Visibility.Collapsed;
                    _providerForm.Children.Add(_referenceForm);
                    AddField(_providerForm, "采样率（Hz）", _sampleRate);
                    break;
                default:
                    LoadCloudEndpoint();
                    break;
            }
        }
        finally { _isLoadingEndpoint = false; }
    }

    private void LoadWindowsVoices(string selectedVoiceId)
    {
        var voiceOptionList = new List<KeyValuePair<string, string>>
        {
            new("", "自动选择（优先中文）")
        };
        string message;
        try
        {
            IReadOnlyList<WindowsSpeechVoice> installedVoices = _getWindowsVoices();
            foreach (WindowsSpeechVoice voice in installedVoices)
            {
                string label = string.IsNullOrWhiteSpace(voice.Language) ? voice.Name : $"{voice.Name}（{voice.Language}）";
                voiceOptionList.Add(new KeyValuePair<string, string>(voice.Id, label));
            }
            message = installedVoices.Count == 0
                ? "未找到可用的系统音色，请安装 Windows 语音包后刷新。"
                : "";
        }
        catch (Exception)
        {
            message = "无法读取 Windows 系统音色，请检查系统语音组件后刷新。已选音色会保留。";
        }
        if (selectedVoiceId.Length > 0 && !voiceOptionList.Any(voice => voice.Key == selectedVoiceId))
        {
            voiceOptionList.Add(new KeyValuePair<string, string>(selectedVoiceId, $"未安装或不可用：{selectedVoiceId}"));
            message += " 已选音色暂不可用，可安装后刷新或重新选择。";
        }
        _windowsVoice.ItemsSource = voiceOptionList;
        _windowsVoice.SelectedValue = selectedVoiceId;
        _windowsVoiceStatus.Text = message;
        _windowsVoiceStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        _refreshWindowsVoices.ToolTip = "安装或移除 Windows 语音包后，刷新本机可用音色。";
    }

    private void LoadCloudEndpoint()
    {
        SpeechProvider provider = _savedSettings.Provider;
        CloudSpeechProfile profile = _savedSettings.GetCloudProfile(provider);
        _model.Text = profile.Model;
        _voice.Text = profile.Voice;
        _resourceId.Text = profile.ResourceId;
        _cloudRegion.Text = profile.Region;
        _secretId.Text = profile.SecretId;
        _cloudLanguage.Text = profile.Language;
        _voice.ToolTip = "填写该服务控制台或官方音色表中的音色标识；不同服务的音色不可混用。";
        string hint = provider switch
        {
            SpeechProvider.Doubao => "使用火山引擎语音控制台新版 API Key；不是豆包 App 会员或方舟文字模型 Key。资源 ID 和音色需匹配已开通的语音服务。",
            SpeechProvider.MiniMax => "使用 MiniMax 开放平台 API Key。模型和音色需在当前账户中可用。",
            SpeechProvider.Aliyun => "使用百炼对应区域的 API Key。长文本会分段合成后连续播放；此接口按模型原速输出。",
            SpeechProvider.Tencent => "使用腾讯云 SecretId / SecretKey 并开通语音合成。长文本会分段合成后连续播放。",
            SpeechProvider.ElevenLabs => "使用 ElevenLabs API Key 和 Voice ID。部分模型不支持调速，使用这些模型时请设为 1。",
            SpeechProvider.Cartesia => "使用 Cartesia API Key 和 Voice ID。语言可留空，按模型自动判断。",
            _ => "使用硅基流动 API Key；填写完整模型名和音色名。云端托管模型按服务商规则计费。"
        };
        _provider.ToolTip = hint;
        _apiKey.ToolTip = hint + "\n留空保留已保存的密钥；首次使用需填写，密钥在本机加密保存。";
        if (provider == SpeechProvider.Doubao)
        {
            _resourceId.ToolTip = "例如 seed-tts-2.0，需匹配已开通的服务和所选音色。";
            AddField(_providerForm, "资源 ID", _resourceId);
        }
        if (provider is SpeechProvider.Aliyun or SpeechProvider.Tencent)
        {
            _cloudRegion.ToolTip = provider == SpeechProvider.Aliyun
                ? "cn-beijing（北京）或 ap-southeast-1（新加坡），必须匹配该区域的 Key。" : "例如 ap-guangzhou。";
            AddField(_providerForm, "服务区域", _cloudRegion);
        }
        if (provider is not (SpeechProvider.Doubao or SpeechProvider.Tencent)) AddField(_providerForm, "模型名称", _model);
        AddField(_providerForm, provider == SpeechProvider.Tencent ? "音色数字 ID" : "音色 / Voice ID", _voice);
        if (provider == SpeechProvider.Tencent)
        {
            _tencentLanguage.SelectedIndex = profile.Language == "2" ? 1 : 0;
            AddField(_providerForm, "语言", _tencentLanguage);
            AddField(_providerForm, "SecretId", _secretId);
        }
        else if (provider is SpeechProvider.Aliyun or SpeechProvider.Cartesia)
        {
            _cloudLanguage.ToolTip = provider == SpeechProvider.Aliyun
                ? "Auto、Chinese、English 等模型支持的语言。" : "可留空；明确指定时填写 zh、en 等模型支持的语言代码。";
            AddField(_providerForm, "语言", _cloudLanguage);
        }
        AddField(_providerForm, provider == SpeechProvider.Tencent ? "SecretKey" : "API Key", _apiKey);
        _providerForm.Children.Add(_clearKey);
    }

    private SpeechSettings ReadSettings()
    {
        double speed = _savedSettings.Speed;
        if (_savedSettings.Provider != SpeechProvider.Windows
            && !double.TryParse(_speed.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out speed))
            throw new AiException("语速需要填写 0.25–4 之间的数字，小数请使用小数点。");
        if (!int.TryParse(_timeout.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeout))
            throw new AiException("超时需要填写 10–600 之间的整数秒数。");

        SpeechSettings settings = _savedSettings with
        {
            Speed = speed, TimeoutSeconds = timeout,
            AutoPlayChatReplies = _autoPlayChatReplies.IsChecked == true,
            AutoPlayTranslations = _autoPlayTranslations.IsChecked == true
        };
        settings = settings.Provider switch
        {
            SpeechProvider.Windows => settings with
            {
                WindowsVoiceId = _windowsVoice.SelectedValue as string ?? settings.WindowsVoiceId,
                WindowsRate = int.TryParse(_windowsRate.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int windowsRate)
                    ? windowsRate : throw new AiException("Windows 语速需要填写 -10–10 之间的整数。")
            },
            SpeechProvider.OpenAi => settings with { BaseUrl = _baseUrl.Text.Trim(), Model = _model.Text.Trim(), Voice = _voice.Text.Trim() },
            SpeechProvider.Azure => settings with { AzureRegion = _azureRegion.Text.Trim(), AzureVoice = _voice.Text.Trim() },
            SpeechProvider.Kokoro => settings with { KokoroBaseUrl = _baseUrl.Text.Trim(), KokoroModel = _model.Text.Trim(), KokoroVoice = _voice.Text.Trim() },
            SpeechProvider.CosyVoice => settings with
            {
                CosyVoiceBaseUrl = _baseUrl.Text.Trim(), CosyVoiceMode = (CosyVoiceMode)_cosyVoiceMode.SelectedIndex,
                CosyVoiceSpeaker = _voice.Text.Trim(), CosyVoicePromptAudioPath = _promptAudio.Text.Trim(),
                CosyVoicePromptText = _promptText.Text, CosyVoiceSampleRate = _sampleRate.SelectedItem is int rate ? rate : 0
            },
            >= SpeechProvider.Doubao and <= SpeechProvider.SiliconFlow => ReadCloudSettings(settings),
            _ => throw new AiException("请选择语音服务。")
        };
        settings.Validate(requireKey: false);
        if (settings.Provider == SpeechProvider.OpenAi)
            settings = settings with { ProtectedApiKey = ReadProtectedKey(_savedSettings.ProtectedApiKey,
                !string.Equals(settings.GetSpeechUri().AbsoluteUri, _savedSettings.GetSpeechUri().AbsoluteUri, StringComparison.Ordinal)) };
        else if (settings.Provider == SpeechProvider.Azure)
            settings = settings with { AzureProtectedApiKey = ReadProtectedKey(_savedSettings.AzureProtectedApiKey,
                !string.Equals(settings.GetAzureSpeechUri().AbsoluteUri, _savedSettings.GetAzureSpeechUri().AbsoluteUri, StringComparison.Ordinal)) };
        return settings;
    }

    private SpeechSettings ReadCloudSettings(SpeechSettings settings)
    {
        SpeechProvider provider = settings.Provider;
        CloudSpeechProfile previous = settings.GetCloudProfile(provider);
        CloudSpeechProfile profile = previous with
        {
            Model = _model.Text.Trim(), Voice = _voice.Text.Trim(), ResourceId = _resourceId.Text.Trim(),
            Region = _cloudRegion.Text.Trim(), SecretId = _secretId.Text.Trim(),
            Language = provider == SpeechProvider.Tencent ? (_tencentLanguage.SelectedIndex + 1).ToString(CultureInfo.InvariantCulture) : _cloudLanguage.Text.Trim()
        };
        if (provider == SpeechProvider.Tencent)
            profile = profile with { ProtectedSecretKey = ReadProtectedKey(previous.ProtectedSecretKey, profile.SecretId != previous.SecretId) };
        else
            profile = profile with { ProtectedApiKey = ReadProtectedKey(previous.ProtectedApiKey,
                provider == SpeechProvider.Aliyun && profile.Region != previous.Region) };
        return settings.WithCloudProfile(provider, profile);
    }

    private string ReadProtectedKey(string previousKey, bool hasChangedEndpoint)
    {
        string protectedKey = _clearKey.IsChecked == true ? "" : previousKey;
        if (!string.IsNullOrWhiteSpace(_apiKey.Password)) protectedKey = AiSecret.Protect(_apiKey.Password);
        else if (protectedKey.Length != 0 && hasChangedEndpoint)
            throw new AiException("更改服务地址、区域或凭据标识后请重新填写密钥，或勾选清除旧密钥。");
        return protectedKey;
    }

    private void SaveSettings()
    {
        SpeechSettings settings = ReadSettings();
        _store.SetSetting(SpeechSettings.SettingsKey, settings);
        _savedSettings = settings;
        _apiKey.Clear();
        _clearKey.IsChecked = false;
        ShowSuccess("语音设置已保存");
    }

    #endregion

    private sealed class WindowsVoiceTemplateSelector : DataTemplateSelector
    {
        private readonly DataTemplate _selectionTemplate = CreateVoiceTemplate(false);
        private readonly DataTemplate _dropDownTemplate = CreateVoiceTemplate(true);

        public override DataTemplate SelectTemplate(object item, DependencyObject container) =>
            container is FrameworkElement { TemplatedParent: ComboBox } ? _selectionTemplate : _dropDownTemplate;

        private static DataTemplate CreateVoiceTemplate(bool isDropDown)
        {
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("Value"));
            text.SetBinding(ToolTipProperty, new Binding("Value"));
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            text.SetValue(TextBlock.TextWrappingProperty, isDropDown ? TextWrapping.Wrap : TextWrapping.NoWrap);
            if (isDropDown) text.SetValue(MaxWidthProperty, 420d);
            var template = new DataTemplate { VisualTree = text };
            template.Seal();
            return template;
        }
    }
}
