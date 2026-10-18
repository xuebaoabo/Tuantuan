using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tuantuan.HomeLink;

namespace Tuantuan.Features;

internal sealed partial class TranslationWindow
{
    /// <summary>家园读取原翻译草稿及生成状态；源文本、译文与原窗口一致。</summary>
    internal HomeReply ReadHomeTranslation() => new()
    {
        Ok = true, Busy = _requestCancellation != null, Draft = _source.Text, Text = _translation.Text,
        Language = _sourceLanguage.SelectedItem as string ?? "自动检测", TargetLanguage = _targetLanguage.SelectedItem as string ?? "中文",
        ViewVersion = HomeTranslationVersion(), Message = StatusText.Text, ConnectionName = _connection.Text,
        SpeechState = _speech.State.ToString(), SpeechStatus = _speech.Status
    };

    internal async Task<HomeReply> TranslateFromHomeAsync(HomeRequest request)
    {
        if (_requestCancellation != null) throw new InvalidOperationException("翻译正在进行，请先停止或等待完成。");
        if (request.ExpectedVersion != HomeTranslationVersion())
            throw new InvalidOperationException("翻译草稿已在另一界面改变，请刷新后再操作。");
        if (!AI.TranslationState.SourceLanguages.Contains(request.Language) || !AI.TranslationState.TargetLanguages.Contains(request.TargetLanguage))
            throw new ArgumentException("翻译语言无效。");
        _sourceLanguage.SelectedItem = request.Language;
        _targetLanguage.SelectedItem = request.TargetLanguage;
        _source.Text = request.Text;
        await TranslateAsync();
        HomeReply reply = ReadHomeTranslation();
        reply.Ok = _state.Status == "翻译完成";
        if (!reply.Ok) reply.Code = "AiIncomplete";
        return reply;
    }

    internal void CancelHomeTranslation() => _requestCancellation?.Cancel();

    private string HomeTranslationVersion() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new { Source = _source.Text, Translation = _translation.Text,
            From = _sourceLanguage.SelectedItem, To = _targetLanguage.SelectedItem, _state.Status }))));
}
