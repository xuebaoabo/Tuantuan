using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;

namespace Tuantuan.Features;

/// <summary>独立聊天卡片；云端和本地分别保存当前会话，关闭时取消请求并保留不完整回复。</summary>
internal sealed partial class ChatWindow : CardWindow
{
    private readonly DataStore _store;
    private readonly AiClient _client;
    private readonly SpeechService _speech;
    private readonly bool _ownsSpeech;
    private readonly Button _speechSettings;
    private readonly Dictionary<ChatTurn, Button> _speechButtonDictionaryByTurn = new();
    private readonly TextBlock _speechStatus = new()
    {
        Visibility = Visibility.Collapsed, FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 0, 0, 4)
    };
    private readonly StackPanel _messagePanel = new();
    private readonly ScrollViewer _history;
    private readonly TextBox _input = CreateTextBox("聊天内容", true);
    private readonly TextBlock _connection = new() { FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _send;
    private readonly Button _retry;
    private readonly Button _stop;
    private readonly Button _newChat;
    private readonly Button _earlier;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private ChatState _state;
    private AiProvider _provider;
    private CancellationTokenSource? _requestCancellation;
    private TextBox? _replyView;
    private bool _isClosed;
    private bool _isLoading;
    private bool _isComposingText;
    private int _visibleTurns = 20;
    private DateTime _lastCheckpointUtc;
    private bool _isSavingChat;
    private bool _isActionRefreshQueued;
    private bool _isSpeechSettingsRefreshQueued;
    private bool _autoPlayChatReplies;
    private SpeechProvider _speechProvider = SpeechProvider.Windows;
    private object? _automaticSpeechItem;

    internal ChatWindow(DataStore store, AiClient client, Action openSettings,
        SpeechService? speech = null, Action? openSpeechSettings = null) : base("聊天", "", "#ECF7FF", 390, 560)
    {
        MinHeight = 340;
        _store = store;
        _client = client;
        _speech = speech ?? new SpeechService();
        _ownsSpeech = speech is null;
        AiSettings settings = store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings());
        _provider = settings.Provider;
        _state = store.GetSetting(StateKey, new ChatState());
        SetEditorPresentation(true);
        Body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 32 });
        Body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 140, MaxHeight = 240 });
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var settingsButton = CreateButton("AI 设置", openSettings);
        DockPanel.SetDock(settingsButton, Dock.Right);
        toolbar.Children.Add(settingsButton);
        _speechSettings = CreateButton("语音设置", () => RunAction(() =>
        {
            if (openSpeechSettings is not null) openSpeechSettings();
            else if (Application.Current is App app) app.OpenFeature("speech-settings");
        }, "语音设置未能打开"));
        DockPanel.SetDock(_speechSettings, Dock.Right);
        toolbar.Children.Add(_speechSettings);
        _connection.Text = settings.DisplayName;
        _connection.ToolTip = settings.ActiveEndpoint.BaseUrl;
        toolbar.Children.Add(_connection);
        Body.Children.Add(toolbar);
        _history = new ScrollViewer { Content = _messagePanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(_history, 1);
        Body.Children.Add(_history);
        var composer = new Grid();
        composer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        composer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        composer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        composer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        composer.Children.Add(_speechStatus);
        TextBlock inputLabel = CreateLabel("聊天内容");
        Grid.SetRow(inputLabel, 1);
        composer.Children.Add(inputLabel);
        _input.MinHeight = 44;
        _input.MaxLength = ChatState.MaximumInputCharacters;
        _input.Text = _state.Draft;
        _input.ToolTip = "Enter 发送；Shift+Enter 换行；Ctrl+Enter 也可发送。云端模式会发送当前问题和预算内的完整会话轮次。";
        Grid.SetRow(_input, 2);
        composer.Children.Add(_input);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _send = CreateButton("发送", () => { }, true);
        _send.Click += async (_, _) => await SendAsync(false);
        _retry = CreateButton("重试", () => { });
        _retry.Click += async (_, _) => await SendAsync(true);
        _stop = CreateButton("停止", () => _requestCancellation?.Cancel());
        _newChat = CreateButton("新会话", StartNewChat);
        _newChat.ToolTip = "清除当前提供方的这段会话；另一提供方的内容保留。";
        foreach (Button button in new[] { _send, _stop, _retry, _newChat }) actions.Children.Add(button);
        Grid.SetRow(actions, 3);
        composer.Children.Add(actions);
        Grid.SetRow(composer, 2);
        Body.Children.Add(composer);
        _earlier = CreateButton("显示更早的消息", () => { _visibleTurns += 20; RenderHistory(); });
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); TrySaveDraft(); };
        _renderTimer.Tick += (_, _) => UpdateReplyView();
        _input.TextChanged += (_, _) =>
        {
            if (_isLoading) return;
            _state.Draft = _input.Text;
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(_input, (_, _) => _isComposingText = true);
        TextCompositionManager.AddPreviewTextInputHandler(_input, (_, _) => _isComposingText = false);
        _input.LostKeyboardFocus += (_, _) => _isComposingText = false;
        _input.PreviewKeyDown += async (_, e) =>
        {
            // 输入法处理的键保持 ImeProcessed，不取 ImeProcessedKey 来触发发送。
            if (e.Key == Key.Enter && !_isComposingText && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control)
            {
                e.Handled = true;
                if (!e.IsRepeat) await SendAsync(false);
            }
        };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _saveTimer.Stop();
            _renderTimer.Stop();
            _requestCancellation?.Cancel();
            _store.Changed -= QueueActionRefresh;
            _store.Changed -= QueueSpeechSettingsRefresh;
            _speech.Changed -= UpdateSpeechControls;
            _speech.Stop(this);
            if (_ownsSpeech) _speech.Dispose();
        };
        Activated += (_, _) =>
        {
            if (_requestCancellation is not null) return;
            try
            {
                RefreshConnection(_store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()));
                if (RefreshActionReceipts()) { SaveDraft(); RenderHistory(); }
            }
            catch (Exception) { SetStatus("读取 AI 设置或聊天草稿失败，原内容仍保留。", true); }
        };
        _speech.Changed += UpdateSpeechControls;
        RenderHistory();
        SetBusy(false);
        _store.Changed += QueueActionRefresh;
        _store.Changed += QueueSpeechSettingsRefresh;
        try { RefreshSpeechSettings(); }
        catch (Exception) { ShowSpeechSettingsFailure(); }
        try { if (RefreshActionReceipts()) { SaveDraft(); RenderHistory(); } }
        catch (Exception) { SetStatus("事项状态暂时无法刷新，请到对应工具查看。", true); }
    }

    private string StateKey => _provider == AiProvider.Cloud ? "ai.chat.cloud" : "ai.chat.local";

    #region 发送与取消

    internal async Task SendAsync(bool isRetry)
    {
        if (_requestCancellation is not null || _isClosed) return;
        // 完整收到的创建动作使用原标识重试，不重新请求模型，防止已提交的事项被重复添加。
        if (isRetry && _state.TurnList.LastOrDefault() is { ActionList.Count: > 0 } previous)
        {
            _speech.Stop(this);
            CreateActions(previous);
            RenderHistory();
            SetBusy(false);
            await PlayReplyAutomaticallyAsync(previous);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        ChatTurn? turn = null;
        try
        {
            AiSettings settings = _store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings());
            if (RefreshConnection(settings))
            {
                SetStatus("已切换提供方并恢复其草稿；请确认内容后发送。");
                return;
            }
            settings.Validate();
            string identity = settings.ConnectionIdentity;
            if (_state.TurnList.Count > 0 && _state.ConnectionIdentity != identity)
                throw new AiException("连接或模型已改变，请先新建会话，防止旧上下文发送到新服务。");
            string input = isRetry ? _state.TurnList.LastOrDefault()?.UserText ?? "" : _input.Text.Trim();
            if (_state.TurnList.Count >= ChatState.MaximumTurns && !isRetry)
                throw new AiException("当前会话已达 100 轮，请复制需要的内容后新建会话。");
            if (isRetry && (_state.TurnList.Count == 0 || _state.TurnList[^1].IsComplete)) return;
            RefreshActionReceipts();
            IReadOnlyList<AiMessage> messages = _state.BuildMessages(input, settings.ContextCharacters);
            _speech.Stop(this);
            _connection.Text = settings.DisplayName;
            _connection.ToolTip = settings.ActiveEndpoint.BaseUrl;
            _state.ConnectionIdentity = identity;
            turn = new ChatTurn { UserText = input };
            if (isRetry) _state.TurnList[^1] = turn;
            else { _state.TurnList.Add(turn); _input.Clear(); }
            _requestCancellation = cancellation;
            SetBusy(true);
            SaveDraft(); // 未成功保存输入时不向外发送。
            RenderHistory();
            SetStatus("等待模型回复…");
            _renderTimer.Start();
            _lastCheckpointUtc = DateTime.UtcNow;
            IReadOnlyList<AiActionProposal> proposals = [];
            await foreach (string delta in _client.StreamChatReplyAsync(settings, messages, received => proposals = received, cancellation.Token))
            {
                if (_isClosed || cancellation.IsCancellationRequested) break;
                turn.AssistantText += delta;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            turn.ActionList.AddRange(proposals);
            turn.IsComplete = true;
            turn.Status = "已完成";
            if (proposals.Count > 0)
            {
                turn.AssistantText = "正在添加事项…";
                CreateActions(turn, cancellation.Token);
            }
            else if (!_isClosed) SetStatus("");
        }
        catch (Exception exception)
        {
            string failure = AiClient.DescribeFailure(exception, cancellation.IsCancellationRequested);
            if (turn is not null) turn.Status = "未完成 · " + failure;
            if (!_isClosed) SetStatus(failure, exception is not OperationCanceledException || !cancellation.IsCancellationRequested);
        }
        finally
        {
            _requestCancellation = null;
            if (!_isClosed)
            {
                _renderTimer.Stop();
                RenderHistory();
                SetBusy(false);
                TrySaveDraft();
            }
        }
        if (turn is { IsComplete: true } && !cancellation.IsCancellationRequested)
            await PlayReplyAutomaticallyAsync(turn);
    }

    private void SetBusy(bool isBusy)
    {
        _send.IsEnabled = _newChat.IsEnabled = _input.IsEnabled = !isBusy;
        ChatTurn? latest = _state.TurnList.LastOrDefault();
        bool hasPendingActions = latest?.ActionList.Any(action => action.Status == AiActionStatus.Pending) == true;
        _retry.IsEnabled = !isBusy && latest is not null && (!latest.IsComplete || hasPendingActions);
        _retry.Content = hasPendingActions ? "重试添加" : "重试";
        _stop.IsEnabled = isBusy;
    }

    #endregion

    #region 会话显示与草稿

    private void RenderHistory()
    {
        _speechButtonDictionaryByTurn.Clear();
        _messagePanel.Children.Clear();
        _replyView = null;
        if (_state.TurnList.Count > _visibleTurns) _messagePanel.Children.Add(_earlier);
        if (_state.TurnList.Count == 0)
            _messagePanel.Children.Add(BindBrush(new TextBlock { Text = "今天想聊些什么？", Margin = new Thickness(4, 16, 4, 8),  }, TextBlock.ForegroundProperty, "MutedBrush"));
        foreach (ChatTurn turn in _state.TurnList.TakeLast(_visibleTurns))
        {
            AddMessage("我", turn.UserText, false);
            TextBox reply = AddMessage(turn.IsComplete ? "团团" : "团团 · 未完成", turn.AssistantText, true, turn);
            if (ReferenceEquals(turn, _state.TurnList[^1])) _replyView = reply;
            foreach (AiActionProposal proposal in turn.ActionList) _messagePanel.Children.Add(CreateActionCard(proposal));
        }
        _history.ScrollToEnd();
        UpdateSpeechControls();
        SetBusy(_requestCancellation is not null);
    }

    private TextBox AddMessage(string author, string content, bool canCopy, ChatTurn? turn = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var heading = new DockPanel();
        TextBox text = CreateTextBox(author, true);
        if (canCopy)
        {
            Button copy = CreateButton("复制", () => RunAction(() => { if (!string.IsNullOrEmpty(content)) Clipboard.SetText(content); }, "复制失败"));
            copy.IsEnabled = content.Length > 0;
            DockPanel.SetDock(copy, Dock.Right);
            heading.Children.Add(copy);
            if (turn is not null)
            {
                Button speak = CreateButton("朗读", () => { });
                speak.ToolTip = "将这条回复发送到所选语音服务。选中文本时只朗读所选部分；单次最多 4096 字符。再次点击可停止。";
                speak.Click += async (_, _) => await ToggleReplySpeechAsync(turn, text.SelectedText);
                DockPanel.SetDock(speak, Dock.Right);
                heading.Children.Add(speak);
                _speechButtonDictionaryByTurn.Add(turn, speak);
            }
        }
        heading.Children.Add(BindBrush(new TextBlock { Text = author, FontSize = 10, VerticalAlignment = VerticalAlignment.Center }, TextBlock.ForegroundProperty, "MutedBrush"));
        panel.Children.Add(heading);
        text.Text = content;
        text.IsReadOnly = true;
        text.BorderThickness = new Thickness(0);
        if (canCopy) text.SetResourceReference(BackgroundProperty, "ChatMessageBrush");
        else text.SetResourceReference(BackgroundProperty, "ChatUserMessageBrush");
        text.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        panel.Children.Add(text);
        _messagePanel.Children.Add(panel);
        return text;
    }

    internal async Task ToggleReplySpeechAsync(ChatTurn turn, string? selectedText = null)
    {
        if (_isClosed || !turn.IsComplete || !_state.TurnList.Contains(turn)) return;
        _automaticSpeechItem = null;
        try
        {
            if (ReferenceEquals(_speech.CurrentOwner, this) && ReferenceEquals(_speech.CurrentItem, turn)
                && _speech.State != SpeechPlaybackState.Idle)
            {
                _speech.Stop(this);
                return;
            }
            SpeechSettings settings = _store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
            string text = string.IsNullOrWhiteSpace(selectedText) ? turn.AssistantText : selectedText;
            await _speech.ToggleAsync(this, turn, settings, text);
        }
        catch (Exception)
        {
            if (!_isClosed) ShowSpeechSettingsFailure();
        }
    }

    private async Task PlayReplyAutomaticallyAsync(ChatTurn turn)
    {
        if (_isClosed || !turn.IsComplete || _requestCancellation is not null
            || !ReferenceEquals(_state.TurnList.LastOrDefault(), turn) || string.IsNullOrWhiteSpace(turn.AssistantText)) return;
        try
        {
            SpeechSettings settings = RefreshSpeechSettings();
            if (!settings.AutoPlayChatReplies) return;
            _automaticSpeechItem = turn;
            await _speech.ToggleAsync(this, turn, settings, turn.AssistantText);
        }
        catch (Exception)
        {
            if (!_isClosed) ShowSpeechSettingsFailure();
        }
    }

    private SpeechSettings RefreshSpeechSettings()
    {
        SpeechSettings settings = _store.GetSetting(SpeechSettings.SettingsKey, new SpeechSettings());
        _autoPlayChatReplies = settings.AutoPlayChatReplies;
        _speechProvider = settings.Provider;
        if (!_autoPlayChatReplies && _automaticSpeechItem is not null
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
        foreach ((ChatTurn turn, Button button) in _speechButtonDictionaryByTurn)
        {
            button.IsEnabled = turn.IsComplete && !string.IsNullOrWhiteSpace(turn.AssistantText);
            button.Content = isOwner && ReferenceEquals(_speech.CurrentItem, turn) ? _speech.State switch
            {
                SpeechPlaybackState.Generating => "取消语音", SpeechPlaybackState.Playing => "停止播放", _ => "朗读"
            } : "朗读";
        }
        string voiceKind = _speechProvider == SpeechProvider.Windows ? "Windows 本地朗读" : "AI 语音";
        _speechSettings.ToolTip = _autoPlayChatReplies ? $"自动朗读已开启 · {voiceKind}" : $"自动朗读已关闭 · {voiceKind}";
        bool showSpeechStatus = isOwner && (_speech.State != SpeechPlaybackState.Idle || _speech.IsError);
        _speechStatus.Text = showSpeechStatus ? _speech.Status : "";
        _speechStatus.ToolTip = _speechStatus.Text;
        _speechStatus.SetResourceReference(TextBlock.ForegroundProperty, isOwner && _speech.IsError ? "SpeechErrorBrush" : "MutedBrush");
        _speechStatus.Visibility = showSpeechStatus ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateReplyView()
    {
        if (_replyView is null || _state.TurnList.Count == 0) return;
        string text = _state.TurnList[^1].AssistantText;
        if (_replyView.Text == text) return;
        bool wasAtBottom = _history.ScrollableHeight - _history.VerticalOffset < 24;
        _replyView.Text = text;
        SetStatus("正在生成…");
        if (wasAtBottom) _history.ScrollToEnd();
        if (DateTime.UtcNow - _lastCheckpointUtc >= TimeSpan.FromSeconds(2))
        {
            _lastCheckpointUtc = DateTime.UtcNow;
            TrySaveDraft();
        }
    }

    private bool RefreshConnection(AiSettings settings)
    {
        bool hasSwitched = settings.Provider != _provider;
        if (hasSwitched)
        {
            _speech.Stop(this);
            SaveDraft();
            string nextKey = settings.Provider == AiProvider.Cloud ? "ai.chat.cloud" : "ai.chat.local";
            ChatState next = _store.GetSetting(nextKey, new ChatState());
            _provider = settings.Provider;
            _state = next;
            _isLoading = true;
            _input.Text = _state.Draft;
            _isLoading = false;
            _visibleTurns = 20;
            RenderHistory();
            SetBusy(false);
        }
        _connection.Text = settings.DisplayName;
        _connection.ToolTip = settings.ActiveEndpoint.BaseUrl;
        return hasSwitched;
    }

    private void StartNewChat()
    {
        if (_requestCancellation is not null) return;
        if ((_state.TurnList.Count > 0 || !string.IsNullOrWhiteSpace(_input.Text)) &&
            !CompanionDialog.Confirm(this, "新会话", "清除当前提供方的会话和草稿，开始新的聊天？已添加的事项会保留；聊天内容需要保留请先复制。", "新会话", "保留")) return;
        RunAction(ResetChatState, "新会话未保存");
    }

    private void ResetChatState()
    {
        _speech.Stop(this);
        var next = new ChatState();
        _store.SetSetting(StateKey, next);
        _state = next;
        _input.Clear();
        _visibleTurns = 20;
        RenderHistory();
        SetBusy(false);
        SetStatus("");
    }

    private void SaveDraft()
    {
        _state.Draft = _input.Text;
        _isSavingChat = true;
        try { _store.SetSetting(StateKey, _state); }
        finally { _isSavingChat = false; }
    }

    private bool TrySaveDraft()
    {
        try { SaveDraft(); return true; }
        catch (Exception) { SetStatus("聊天尚未保存，请检查数据目录或磁盘后重试；请勿强制退出。", true); return false; }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _requestCancellation?.Cancel();
        _saveTimer.Stop();
        if (!TrySaveDraft()) e.Cancel = true;
        base.OnClosing(e);
    }

    #endregion

    #region 直接添加事项与结果

    private FrameworkElement CreateActionCard(AiActionProposal proposal)
    {
        var panel = new StackPanel { Margin = new Thickness(10) };
        string kind = DescribeActionKind(proposal.Kind);
        string status = proposal.Status switch
        {
            AiActionStatus.Created => "已添加",
            AiActionStatus.Cancelled => "已取消",
            _ => "未添加"
        };
        panel.Children.Add(new TextBlock { Text = $"{kind} · {status}", FontWeight = FontWeights.SemiBold, FontSize = 12 });
        panel.Children.Add(new TextBlock { Text = proposal.Title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) });
        string details = proposal.Body;
        if (proposal.Kind == AiActionKind.Todo && proposal.DueDate.HasValue) details = $"到期：{proposal.DueDate:yyyy-MM-dd}\n{details}";
        if (proposal.Kind == AiActionKind.Reminder)
            details = $"日期：{proposal.ReminderDate?.ToString("yyyy-MM-dd") ?? "待补充"}  时间：{proposal.ReminderTime?.ToString("HH:mm:ss") ?? "待补充"}";
        if (proposal.Status == AiActionStatus.Created) details = proposal.RecordStatus;
        else if (proposal.RecordStatus.Length > 0) details = proposal.RecordStatus + "\n" + details;
        if (details.Length > 0) panel.Children.Add(new TextBlock
        {
            Text = details, TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = details, FontSize = 11, Margin = new Thickness(0, 0, 0, 5)
        });
        var actionCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 12), Child = panel
        };
        actionCard.SetResourceReference(Border.BackgroundProperty, "ChatReasoningBrush");
        actionCard.SetResourceReference(Border.BorderBrushProperty, "AccentLineBrush");
        return actionCard;
    }

    /// <summary>持久化动作标识后直接添加有效事项；重试仅处理原动作，已提交记录由收据恢复。</summary>
    internal void CreateActions(ChatTurn turn, CancellationToken cancellationToken = default)
    {
        if (_isClosed) return;
        if (!_state.TurnList.Contains(turn)) throw new InvalidOperationException("此事项不属于当前会话。");
        if (turn.ActionList.Count == 0) return;
        try { SaveDraft(); }
        catch (Exception)
        {
            for (int index = 0; index < turn.ActionList.Count; index++)
                if (turn.ActionList[index].Status == AiActionStatus.Pending)
                    turn.ActionList[index] = turn.ActionList[index] with { RecordStatus = "聊天记录尚未保存，本次未继续添加；请检查数据目录后重试。" };
            UpdateActionSummary(turn);
            SetStatus("聊天记录尚未保存，本次未继续添加；请检查数据目录后重试。", true);
            return;
        }

        for (int index = 0; index < turn.ActionList.Count; index++)
        {
            if (_isClosed || cancellationToken.IsCancellationRequested) break;
            AiActionProposal proposal = turn.ActionList[index];
            if (proposal.Status != AiActionStatus.Pending) continue;
            try { turn.ActionList[index] = CreateAction(proposal); }
            catch (Exception exception)
            {
                string failure = exception switch
                {
                    ArgumentException => exception.Message.Split('\n')[0].TrimEnd('\r'),
                    AiException => exception.Message,
                    _ => "保存失败，请检查数据目录后重试添加。"
                };
                turn.ActionList[index] = proposal with { RecordStatus = failure };
            }
        }
        UpdateActionSummary(turn);
        if (_isClosed) return;
        if (TrySaveDraft())
        {
            bool hasPendingActions = turn.ActionList.Any(action => action.Status == AiActionStatus.Pending);
            SetStatus(hasPendingActions ? turn.Status : "", hasPendingActions);
        }
    }

    private AiActionProposal CreateAction(AiActionProposal proposal)
    {
        AiActionReceipt? receipt = _store.GetAiActionReceipt(proposal.Id);
        if (receipt is null)
        {
            try { receipt = _store.CreateAiAction(proposal); }
            catch
            {
                // Changed 订阅发生异常时，事务也可能已经提交；只依据持久化收据判断。
                receipt = _store.GetAiActionReceipt(proposal.Id);
                if (receipt is null) throw;
            }
        }
        string recordStatus;
        try { recordStatus = _store.GetAiActionRecordStatus(receipt); }
        catch (Exception) { recordStatus = "已添加；暂时无法读取最新状态。"; }
        return proposal with { Kind = receipt.Kind, Status = AiActionStatus.Created, RecordId = receipt.RecordId, RecordStatus = recordStatus };
    }

    private static void UpdateActionSummary(ChatTurn turn)
    {
        int createdCount = turn.ActionList.Count(action => action.Status == AiActionStatus.Created);
        int pendingCount = turn.ActionList.Count(action => action.Status == AiActionStatus.Pending);
        if (pendingCount == 0)
            turn.AssistantText = createdCount > 0 ? $"已添加 {createdCount} 条事项。" : "没有添加事项。";
        else if (createdCount > 0)
            turn.AssistantText = $"已添加 {createdCount} 条事项，另有 {pendingCount} 条未添加，原因见下方。";
        else
            turn.AssistantText = "事项未添加，原因见下方；可在聊天中补充信息，或重试添加。";
        turn.Status = (createdCount, pendingCount) switch
        {
            (_, 0) => "已完成", (0, _) => "事项未添加", _ => "部分事项未添加"
        };
    }

    private bool RefreshActionReceipts()
    {
        bool hasChanges = false;
        foreach (ChatTurn turn in _state.TurnList)
        {
            for (int index = 0; index < turn.ActionList.Count; index++)
            {
                AiActionProposal proposal = turn.ActionList[index];
                AiActionReceipt? receipt = _store.GetAiActionReceipt(proposal.Id);
                if (receipt is null) continue;
                AiActionProposal updated = proposal with
                {
                    Kind = receipt.Kind, Status = AiActionStatus.Created, RecordId = receipt.RecordId,
                    RecordStatus = _store.GetAiActionRecordStatus(receipt)
                };
                if (updated == proposal) continue;
                turn.ActionList[index] = updated;
                hasChanges = true;
            }
            if (turn.ActionList.Count > 0)
            {
                string previousText = turn.AssistantText;
                string previousStatus = turn.Status;
                UpdateActionSummary(turn);
                hasChanges |= previousText != turn.AssistantText || previousStatus != turn.Status;
            }
        }
        return hasChanges;
    }

    private void QueueActionRefresh()
    {
        if (_isSavingChat || _isClosed || _isActionRefreshQueued) return;
        _isActionRefreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _isActionRefreshQueued = false;
            if (_isClosed || _requestCancellation is not null) return;
            try { if (RefreshActionReceipts()) { SaveDraft(); RenderHistory(); } }
            catch (Exception) { SetStatus("事项状态暂时无法刷新，请到对应工具查看。", true); }
        });
    }

    private static string DescribeActionKind(AiActionKind kind) => kind switch
    {
        AiActionKind.Note => "备忘", AiActionKind.Todo => "待办", AiActionKind.Reminder => "提醒",
        _ => throw new InvalidOperationException("不支持的事项类型。")
    };

    #endregion
}
