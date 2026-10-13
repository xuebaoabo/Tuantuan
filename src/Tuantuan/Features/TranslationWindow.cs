using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;

namespace Tuantuan.Features;

/// <summary>通过按钮或发送快捷键翻译原文，语言、输入及部分译文持久化并与聊天隔离。</summary>
internal sealed partial class TranslationWindow : CardWindow
{
    private const string StateKey = "ai.translation";
    private readonly DataStore _store;
    private readonly AiClient _client;
    private readonly SpeechService _speech;
    private readonly bool _ownsSpeech;
    private readonly Button _speechSettings;
    private readonly Button _speakSource;
    private readonly Button _speakTranslation;
    private readonly TextBlock _speechStatus = new()
    {
        Visibility = Visibility.Collapsed, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 4, 0, 0)
    };
    private readonly TranslationState _state;
    private readonly ComboBox _sourceLanguage = new() { ItemsSource = TranslationState.SourceLanguages, MinWidth = 88 };
    private readonly ComboBox _targetLanguage = new() { ItemsSource = TranslationState.TargetLanguages, MinWidth = 88 };
    private readonly TextBox _source = CreateTextBox("原文", true);
    private readonly TextBox _translation = CreateTextBox("译文", true);
    private readonly TextBlock _connection = new() { FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _translate;
    private readonly Button _stop;
    private readonly Button _swap;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private CancellationTokenSource? _requestCancellation;
    private bool _isClosed;
    private bool _isComposingText;
    private DateTime _lastCheckpointUtc;
    private bool _isSpeechSettingsRefreshQueued;
    private bool _autoPlayTranslations;
    private SpeechProvider _speechProvider = SpeechProvider.Windows;
    private object? _automaticSpeechItem;

    internal TranslationWindow(DataStore store, AiClient client, Action openSettings,
        SpeechService? speech = null, Action? openSpeechSettings = null) : base("翻译", "", "#F1EDFC", 390, 560)
    {
        MinHeight = 380;
        _store = store;
        _client = client;
        _speech = speech ?? new SpeechService();
        _ownsSpeech = speech is null;
        _state = store.GetSetting(StateKey, new TranslationState());
        SetEditorPresentation(true);
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        Button settings = CreateButton("AI 设置", openSettings);
        DockPanel.SetDock(settings, Dock.Right);
        toolbar.Children.Add(settings);
        _speechSettings = CreateButton("语音设置", () => RunAction(() =>
        {
            if (openSpeechSettings is not null) openSpeechSettings();
            else if (Application.Current is App app) app.OpenFeature("speech-settings");
        }, "语音设置未能打开"));
        DockPanel.SetDock(_speechSettings, Dock.Right);
        toolbar.Children.Add(_speechSettings);
        UpdateConnectionLabel();
        toolbar.Children.Add(_connection);
        Body.Children.Add(toolbar);
        var languages = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        _sourceLanguage.SelectedItem = TranslationState.SourceLanguages.Contains(_state.SourceLanguage) ? _state.SourceLanguage : "自动检测";
        _targetLanguage.SelectedItem = TranslationState.TargetLanguages.Contains(_state.TargetLanguage) ? _state.TargetLanguage : "中文";
        System.Windows.Automation.AutomationProperties.SetName(_sourceLanguage, "原文语言");
        System.Windows.Automation.AutomationProperties.SetName(_targetLanguage, "译文语言");
        languages.Children.Add(_sourceLanguage);
        _swap = CreateButton("⇄", SwapLanguages);
        _swap.ToolTip = "交换语言；使用完整译文作为新的原文。自动检测时先选择明确的原文语言。";
        _swap.Margin = new Thickness(6, 0, 6, 0);
        languages.Children.Add(_swap);
        languages.Children.Add(_targetLanguage);
        _speakSource = CreateButton("朗读原文", () => { });
        _speakSource.Click += async (_, _) => await ToggleSpeechAsync(false);
        _speakSource.ToolTip = "将原文发送到所选语音服务；选中文本时只朗读所选部分，单次最多 4096 字符。再次点击可停止。";
        languages.Children.Add(_speakSource);
        Grid.SetRow(languages, 1);
        Body.Children.Add(languages);
        _source.Text = _state.SourceText;
        _source.MaxLength = ChatState.MaximumInputCharacters;
        _source.ToolTip = "Enter 翻译；Shift+Enter 换行；Ctrl+Enter 也可翻译。原文将发送到当前选择的 AI 服务。";
        Grid.SetRow(_source, 2);
        Body.Children.Add(_source);
        var resultHeading = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        _speakTranslation = CreateButton("朗读译文", () => { });
        _speakTranslation.Click += async (_, _) => await ToggleSpeechAsync(true);
        _speakTranslation.ToolTip = "将完整译文发送到所选语音服务；选中文本时只朗读所选部分，单次最多 4096 字符。再次点击可停止。";
        DockPanel.SetDock(_speakTranslation, Dock.Right);
        resultHeading.Children.Add(_speakTranslation);
        resultHeading.Children.Add(CreateLabel("译文"));
        Grid.SetRow(resultHeading, 3);
        Body.Children.Add(resultHeading);
        _translation.IsReadOnly = true;
        _translation.Text = _state.TranslatedText;
        Grid.SetRow(_translation, 4);
        Body.Children.Add(_translation);
        var actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
        _translate = CreateButton("翻译", () => { }, true);
        _translate.Click += async (_, _) => await TranslateAsync();
        _stop = CreateButton("停止", () => _requestCancellation?.Cancel());
        Button copy = CreateButton("复制译文", () => RunAction(() => { if (!string.IsNullOrEmpty(_translation.Text)) Clipboard.SetText(_translation.Text); }, "复制失败"));
        foreach (Button button in new[] { _translate, _stop, copy }) actions.Children.Add(button);
        var footer = new StackPanel();
        footer.Children.Add(actions);
        footer.Children.Add(_speechStatus);
        Grid.SetRow(footer, 5);
        Body.Children.Add(footer);
        _source.TextChanged += (_, _) => MarkDraftChanged();
        TextCompositionManager.AddPreviewTextInputStartHandler(_source, (_, _) => _isComposingText = true);
        TextCompositionManager.AddPreviewTextInputHandler(_source, (_, _) => _isComposingText = false);
        _source.LostKeyboardFocus += (_, _) => _isComposingText = false;
        _source.PreviewKeyDown += async (_, e) =>
        {
            // 输入法处理的键保持 ImeProcessed，不取 ImeProcessedKey 来触发翻译。
            if (e.Key == Key.Enter && !_isComposingText && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control)
            {
                e.Handled = true;
                if (!e.IsRepeat) await TranslateAsync();
            }
        };
        _sourceLanguage.SelectionChanged += (_, _) => MarkDraftChanged();
        _targetLanguage.SelectionChanged += (_, _) => MarkDraftChanged();
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); TrySaveDraft(); };
        _renderTimer.Tick += (_, _) =>
        {
            if (_translation.Text == _state.TranslatedText) return;
            _translation.Text = _state.TranslatedText;
            SetStatus("正在翻译…");
            if (DateTime.UtcNow - _lastCheckpointUtc >= TimeSpan.FromSeconds(2))
            {
                _lastCheckpointUtc = DateTime.UtcNow;
                TrySaveDraft();
            }
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _saveTimer.Stop();
            _renderTimer.Stop();
            _requestCancellation?.Cancel();
            _store.Changed -= QueueSpeechSettingsRefresh;
            _speech.Changed -= UpdateSpeechControls;
            _speech.Stop(this);
            if (_ownsSpeech) _speech.Dispose();
        };
        Activated += (_, _) =>
        {
            if (_requestCancellation is not null) return;
            try { UpdateConnectionLabel(); }
            catch (Exception) { SetStatus("读取 AI 设置失败，请检查数据目录。", true); }
        };
        if (_state.Status.Length > 0 && _state.Status != "翻译完成") SetStatus(_state.Status);
        _speech.Changed += UpdateSpeechControls;
        _store.Changed += QueueSpeechSettingsRefresh;
        SetBusy(false);
        try { RefreshSpeechSettings(); }
        catch (Exception) { ShowSpeechSettingsFailure(); }
    }

    internal async Task TranslateAsync()
    {
        if (_requestCancellation is not null || _isClosed) return;
        using var cancellation = new CancellationTokenSource();
        bool isComplete = false;
        try
        {
            SaveDraft();
            AiSettings settings = UpdateConnectionLabel();
            settings.Validate();
            IReadOnlyList<AiMessage> messages = _state.BuildMessages(settings.ContextCharacters);
            _speech.Stop(this);
            _requestCancellation = cancellation;
            SetBusy(true);
            _state.TranslatedText = "";
            _state.Status = "译文未完成";
            _translation.Clear();
            SaveDraft();
            SetStatus("等待翻译…");
            _renderTimer.Start();
            _lastCheckpointUtc = DateTime.UtcNow;
            await foreach (string delta in _client.StreamReplyAsync(settings, messages, cancellation.Token))
            {
                if (_isClosed || cancellation.IsCancellationRequested) break;
                _state.TranslatedText += delta;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            _state.Status = "翻译完成";
            isComplete = true;
            if (!_isClosed) SetStatus("");
        }
        catch (Exception exception)
        {
            _state.Status = AiClient.DescribeFailure(exception, cancellation.IsCancellationRequested);
            if (!_isClosed) SetStatus(_state.Status, exception is not OperationCanceledException || !cancellation.IsCancellationRequested);
        }
        finally
        {
            _requestCancellation = null;
            if (!_isClosed)
            {
                _renderTimer.Stop();
                _translation.Text = _state.TranslatedText;
                SetBusy(false);
                TrySaveDraft();
            }
        }
        if (isComplete && !cancellation.IsCancellationRequested) await PlayTranslationAutomaticallyAsync();
    }

    private AiSettings UpdateConnectionLabel()
    {
        AiSettings settings = _store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings());
        _connection.Text = settings.DisplayName;
        _connection.ToolTip = settings.ActiveEndpoint.BaseUrl;
        return settings;
    }

    private void SetBusy(bool isBusy)
    {
        _translate.IsEnabled = _swap.IsEnabled = _source.IsEnabled = _sourceLanguage.IsEnabled = _targetLanguage.IsEnabled = !isBusy;
        _stop.IsEnabled = isBusy;
        UpdateSpeechControls();
    }

    internal async Task ToggleSpeechAsync(bool isTranslation)
    {
        if (_isClosed || _requestCancellation is not null) return;
        if (isTranslation && _state.Status != "翻译完成") return;
        _automaticSpeechItem = null;
        TextBox source = isTranslation ? _translation : _source;
        try
        {
            if (ReferenceEquals(_speech.CurrentOwner, this) && ReferenceEquals(_speech.CurrentItem, source)
                && _speech.State != SpeechPlaybackState.Idle)
            {
                _speech.Stop(this);
                return;
            }
            SpeechSettings settings = _store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
            string text = string.IsNullOrWhiteSpace(source.SelectedText) ? source.Text : source.SelectedText;
            await _speech.ToggleAsync(this, source, settings, text);
        }
        catch (Exception)
        {
            if (!_isClosed) ShowSpeechSettingsFailure();
        }
    }

    private async Task PlayTranslationAutomaticallyAsync()
    {
        if (_isClosed || _requestCancellation is not null || _state.Status != "翻译完成"
            || string.IsNullOrWhiteSpace(_state.TranslatedText)) return;
        try
        {
            SpeechSettings settings = RefreshSpeechSettings();
            if (!settings.AutoPlayTranslations) return;
            _automaticSpeechItem = _translation;
            await _speech.ToggleAsync(this, _translation, settings, _state.TranslatedText);
        }
        catch (Exception)
        {
            if (!_isClosed) ShowSpeechSettingsFailure();
        }
    }

    private SpeechSettings RefreshSpeechSettings()
    {
        SpeechSettings settings = _store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
        _autoPlayTranslations = settings.AutoPlayTranslations;
        _speechProvider = settings.Provider;
        if (!_autoPlayTranslations && _automaticSpeechItem is not null
            && ReferenceEquals(_speech.CurrentOwner, this) && ReferenceEquals(_speech.CurrentItem, _automaticSpeechItem))
            _speech.Stop(this);
        UpdateSpeechControls();
        return settings;
    }

    private void QueueSpeechSettingsRefresh()
    {
        if (_isClosed || _isSpeechSettingsRefreshQueued) return;
        _isSpeechSettingsRefreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _isSpeechSettingsRefreshQueued = false;
            if (_isClosed) return;
            try { RefreshSpeechSettings(); }
            catch (Exception) { ShowSpeechSettingsFailure(); }
        });
    }

    private void ShowSpeechSettingsFailure()
    {
        _speechStatus.Text = "读取语音设置失败，请检查数据目录后重试。";
        _speechStatus.ToolTip = _speechStatus.Text;
        _speechStatus.SetResourceReference(TextBlock.ForegroundProperty, "SpeechErrorBrush");
        _speechStatus.Visibility = Visibility.Visible;
    }

    private void UpdateSpeechControls()
    {
        if (_isClosed) return;
        bool isOwner = ReferenceEquals(_speech.CurrentOwner, this);
        _speakSource.IsEnabled = _requestCancellation is null && !string.IsNullOrWhiteSpace(_source.Text);
        _speakTranslation.IsEnabled = _requestCancellation is null && _state.Status == "翻译完成"
            && !string.IsNullOrWhiteSpace(_translation.Text);
        foreach ((Button button, TextBox text, string label) in new[]
        {
            (_speakSource, _source, "朗读原文"), (_speakTranslation, _translation, "朗读译文")
        })
        {
            button.Content = isOwner && ReferenceEquals(_speech.CurrentItem, text) ? _speech.State switch
            {
                SpeechPlaybackState.Generating => "取消语音", SpeechPlaybackState.Playing => "停止播放", _ => label
            } : label;
        }
        string voiceKind = _speechProvider == SpeechProvider.Windows ? "Windows 本地朗读" : "AI 语音";
        _speechSettings.ToolTip = _autoPlayTranslations ? $"自动朗读已开启 · {voiceKind}" : $"自动朗读已关闭 · {voiceKind}";
        bool showSpeechStatus = isOwner && (_speech.State != SpeechPlaybackState.Idle || _speech.IsError);
        _speechStatus.Text = showSpeechStatus ? _speech.Status : "";
        _speechStatus.ToolTip = _speechStatus.Text;
        _speechStatus.SetResourceReference(TextBlock.ForegroundProperty, isOwner && _speech.IsError ? "SpeechErrorBrush" : "MutedBrush");
        _speechStatus.Visibility = showSpeechStatus ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MarkDraftChanged()
    {
        _speech.Stop(this);
        if (_state.TranslatedText.Length > 0) { _state.Status = "原文或语言已改变，按回车或点击翻译以更新译文"; SetStatus(_state.Status); }
        UpdateSpeechControls();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SwapLanguages()
    {
        if (_sourceLanguage.SelectedItem is not string source || source == "自动检测")
        {
            SetStatus("请先选择明确的原文语言，再交换方向。");
            return;
        }
        bool useTranslation = _state.Status == "翻译完成" && _state.TranslatedText.Length > 0;
        if (useTranslation && _state.TranslatedText.Length > ChatState.MaximumInputCharacters)
        {
            SetStatus("译文过长，请复制后分段翻译。");
            return;
        }
        _sourceLanguage.SelectedItem = _targetLanguage.SelectedItem;
        _targetLanguage.SelectedItem = source;
        if (useTranslation) _source.Text = _state.TranslatedText;
        MarkDraftChanged();
    }

    private void SaveDraft()
    {
        _state.SourceText = _source.Text;
        _state.SourceLanguage = _sourceLanguage.SelectedItem as string ?? "自动检测";
        _state.TargetLanguage = _targetLanguage.SelectedItem as string ?? "中文";
        _store.SetSetting(StateKey, _state);
    }

    private bool TrySaveDraft()
    {
        try { SaveDraft(); return true; }
        catch (Exception) { SetStatus("翻译草稿尚未保存，请检查数据目录或磁盘后重试；请勿强制退出。", true); return false; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _requestCancellation?.Cancel();
        _saveTimer.Stop();
        if (!TrySaveDraft()) e.Cancel = true;
        base.OnClosing(e);
    }
}
