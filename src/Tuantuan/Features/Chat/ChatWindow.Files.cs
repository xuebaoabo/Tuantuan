using System.Windows;
using System.Windows.Controls;
using Tuantuan.AI;

namespace Tuantuan.Features;

internal sealed partial class ChatWindow
{
    private readonly ChatFileCommands? _fileCommands;

    private async Task<bool> TrySendFileCommandAsync(bool isRetry)
    {
        if (_fileCommands is null) return false;
        if (isRetry && _state.TurnList.LastOrDefault()?.IsLocalFileCommand != true) return false;
        string input = isRetry ? _state.TurnList.LastOrDefault()?.UserText ?? "" : _input.Text.Trim();
        if (ChatFileCommands.IsConfirmationText(input) && !_fileCommands.HasPending
            && _state.TurnList.LastOrDefault()?.IsLocalFileCommand != true) return false;
        // 先识别再保存；识别本身不能执行 I/O、修改索引或打开界面。
        if (!ChatFileCommands.IsFileCommand(input)) { _fileCommands.CancelPending(); return false; }
        if (_state.TurnList.Count >= ChatState.MaximumTurns && !isRetry)
        { SetStatus("当前会话已达 100 轮，请先新建会话。", true); return true; }
        if (isRetry)
        { SetStatus("文件操作不会自动重试，请重新发送命令；涉及磁盘变更会重新预览。"); return true; }

        using var cancellation = new CancellationTokenSource();
        var turn = new ChatTurn { UserText = input, IsLocalFileCommand = true };
        _state.TurnList.Add(turn);
        _input.Clear();
        _requestCancellation = cancellation;
        _speech.Stop(this);
        SetBusy(true);
        try
        {
            SaveDraft();
            RenderHistory();
            SetStatus("正在处理本地文件命令…");
            ChatFileReply reply = await _fileCommands.TryExecuteAsync(input, cancellation.Token)
                ?? new ChatFileReply { Message = "文件命令参数不完整。\n" + ChatFileCommands.Help };
            turn.FileReply = reply;
            turn.AssistantText = reply.Message;
            turn.IsComplete = true;
            turn.Status = reply.PendingId.Length > 0 ? "等待确认" : "本地命令已完成";
            if (!_isClosed) SetStatus("");
        }
        catch (Exception exception)
        {
            _fileCommands.CancelPending();
            string failure = exception is OperationCanceledException ? "已停止后续操作；已完成的收纳或文件动作保留，请查看文件管理历史。"
                : exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException ? exception.Message
                : "文件命令未完成，请检查文件管理历史后重试。";
            turn.AssistantText = failure;
            turn.Status = "本地命令未完成";
            if (!_isClosed) SetStatus(failure, true);
        }
        finally
        {
            _requestCancellation = null;
            if (!_isClosed) { RenderHistory(); SetBusy(false); TrySaveDraft(); }
        }
        return true;
    }

    private void AddFileCommandCard(ChatTurn turn)
    {
        ChatFileReply reply = turn.FileReply!;
        var view = new ChatFileResultView();
        view.Results.ItemsSource = reply.Files;
        view.Results.Visibility = reply.Files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool canConfirm = reply.PendingId.Length > 0 && _fileCommands?.CanConfirm(reply.PendingId) == true
            && ReferenceEquals(turn, _state.TurnList.LastOrDefault()) && _requestCancellation is null;
        view.ConfirmationPanel.Visibility = reply.PendingId.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        view.ConfirmButton.IsEnabled = view.CancelButton.IsEnabled = canConfirm;
        view.ConfirmationStatus.Text = canConfirm ? "只需在聊天里确认一次" : "此预览已结束或失效；需要操作时请重新发送命令";
        view.OpenFileRequested += fileId => RunAction(() => _fileCommands?.OpenResult(fileId, locate: false), "文件未能打开");
        view.LocateFileRequested += fileId => RunAction(() => _fileCommands?.OpenResult(fileId, locate: true), "文件未能定位");
        view.ConfirmButton.Click += async (_, _) =>
        {
            if (_requestCancellation is not null || _isClosed || _fileCommands?.CanConfirm(reply.PendingId) != true
                || !ReferenceEquals(turn, _state.TurnList.LastOrDefault())) return;
            _input.Text = "确认执行";
            await SendAsync(false);
        };
        view.CancelButton.Click += async (_, _) =>
        {
            if (_requestCancellation is not null || _isClosed || !ReferenceEquals(turn, _state.TurnList.LastOrDefault())) return;
            _input.Text = "取消操作";
            await SendAsync(false);
        };
        if (reply.Files.Count > 0 || reply.PendingId.Length > 0) _messagePanel.Children.Add(view);
    }
}
