using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tuantuan.AI;
using Tuantuan.Desktop;
using Tuantuan.HomeLink;

namespace Tuantuan.Features;

internal sealed partial class ChatWindow
{
    /// <summary>家园使用同一聊天窗口状态和发送流程；不会创建第二份会话或绕过事项去重。</summary>
    internal HomeReply ReadHomeChat(int page)
    {
        if (_requestCancellation is null) RefreshConnection(_store.GetSetting(AiSettingsWindow.SettingsKey, new AiSettings()));
        int start = Math.Max(0, _state.TurnList.Count - 6 - Math.Max(0, page) * 6);
        int count = Math.Min(6, Math.Max(0, _state.TurnList.Count - Math.Max(0, page) * 6 - start));
        var itemList = new List<HomeItem>();
        for (int index = start; index < start + count; index++)
        {
            ChatTurn turn = _state.TurnList[index];
            itemList.Add(new HomeItem { Id = index.ToString(CultureInfo.InvariantCulture), Role = "user", Text = turn.UserText });
            itemList.Add(new HomeItem { Id = index.ToString(CultureInfo.InvariantCulture), Role = "assistant", Text = turn.AssistantText,
                Status = turn.Status, Flag = turn.IsComplete });
        }
        return new HomeReply { Ok = true, Busy = _requestCancellation != null, Draft = _input.Text,
            ViewVersion = HomeChatVersion(), Message = StatusText.Text, Items = itemList.ToArray(), Total = _state.TurnList.Count,
            ConnectionName = _connection.Text, SpeechState = _speech.State.ToString(), SpeechStatus = _speech.Status };
    }

    internal async Task<HomeReply> SendFromHomeAsync(HomeRequest request)
    {
        EnsureHomeChatVersion(request.ExpectedVersion);
        if (_requestCancellation != null) throw new InvalidOperationException("聊天正在生成，请先停止或等待完成。");
        if (request.Operation == "chat.new")
        {
            if (!request.Flag) throw new InvalidOperationException("新会话需要明确确认。");
            ResetChatState();
            return ReadHomeChat(0);
        }
        ChatTurn? previousTurn = _state.TurnList.LastOrDefault();
        if (request.Operation == "chat.send") _input.Text = request.Text;
        await SendAsync(request.Operation == "chat.retry");
        HomeReply reply = ReadHomeChat(0);
        ChatTurn? latest = _state.TurnList.LastOrDefault();
        bool hasStarted = latest != null && !ReferenceEquals(previousTurn, latest);
        bool retriedActions = request.Operation == "chat.retry" && latest?.ActionList.Count > 0;
        reply.Ok = (hasStarted || retriedActions) && latest?.IsComplete == true;
        if (!reply.Ok) reply.Code = "AiIncomplete";
        return reply;
    }

    internal void CancelHomeChat() => _requestCancellation?.Cancel();

    internal async Task SpeakHomeChatAsync(int index)
    {
        if (index < 0 || index >= _state.TurnList.Count) throw new ArgumentException("聊天消息已不存在。");
        await ToggleReplySpeechAsync(_state.TurnList[index]);
    }

    private string HomeChatVersion() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(_state) + "\n" + _input.Text + "\n" + _provider)));

    private void EnsureHomeChatVersion(string expected)
    {
        if (!string.Equals(expected, HomeChatVersion(), StringComparison.Ordinal))
            throw new InvalidOperationException("聊天内容或草稿已在另一界面改变，请刷新后再操作。");
    }
}
