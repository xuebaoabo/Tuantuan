using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Tuantuan.AI;

internal sealed record AiMessage(string Role, string Content);

/// <summary>按需调用 Chat Completions 兼容接口；整个应用同时只允许一个生成请求，不自动重试或切换提供方。</summary>
internal sealed class AiClient : IDisposable
{
    private const int MaximumEventCharacters = 256 * 1024;
    internal const int MaximumOutputCharacters = 64000;
    private readonly HttpClient _httpClient;
    private int _isGenerating;

    internal AiClient(HttpMessageHandler? handler = null)
    {
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>每次实际请求结束后通知一次服务报告的累计用量；未报告有效用量时为 null。回调可能发生在后台线程。</summary>
    internal event Action<AiSettings, AiTokenUsage?>? UsageReceived;

    /// <summary>流式输出正文。调用方保留部分文本并处理取消；借用枚举期间本实例必须存活。</summary>
    internal IAsyncEnumerable<string> StreamReplyAsync(AiSettings settings, IReadOnlyList<AiMessage> messages,
        CancellationToken cancellationToken = default) => StreamCoreAsync(settings, messages, null, cancellationToken);

    /// <summary>聊天可返回受限创建候选；仅完整响应结束后交付候选，回调不得更新 UI 或直接写业务数据。</summary>
    internal IAsyncEnumerable<string> StreamChatReplyAsync(AiSettings settings, IReadOnlyList<AiMessage> messages,
        Action<IReadOnlyList<AiActionProposal>> receiveProposals, CancellationToken cancellationToken = default) =>
        StreamCoreAsync(settings, messages, receiveProposals, cancellationToken);

    private async IAsyncEnumerable<string> StreamCoreAsync(AiSettings settings, IReadOnlyList<AiMessage> messages,
        Action<IReadOnlyList<AiActionProposal>>? receiveProposals, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        settings.Validate();
        if (Interlocked.CompareExchange(ref _isGenerating, 1, 0) != 0)
            throw new AiException("另一个 AI 请求正在进行，请先停止或等待它结束。");
        AiTokenUsage? reportedUsage = null;
        bool hasAttemptedRequest = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
            using HttpRequestMessage request = CreateRequest(settings, messages, receiveProposals is not null);
            hasAttemptedRequest = true;
            using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            EnsureSuccess(response.StatusCode, receiveProposals is not null);
            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                throw new AiException("服务未返回流式响应，请检查地址是否支持 Chat Completions 流式接口。");
            using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            var eventData = new StringBuilder();
            int outputCharacters = 0;
            string? completionReason = null;
            var toolCallDictionaryByIndex = new SortedDictionary<int, ToolCallBuffer>();
            await foreach (string line in ReadLinesAsync(reader, timeout.Token).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (line.Length == 0)
                {
                    if (eventData.Length == 0) continue;
                    string payload = eventData.ToString().Trim();
                    eventData.Clear();
                    if (payload == "[DONE]")
                    {
                        if (completionReason is null) throw new AiException("响应提前结束，已收到的内容未完成。");
                        cancellationToken.ThrowIfCancellationRequested();
                        if (toolCallDictionaryByIndex.Count > 0)
                        {
                            if (completionReason != "tool_calls" || receiveProposals is null)
                                throw new AiException("事项候选未完整生成，没有创建任何记录，请重试。");
                            var proposalList = new List<AiActionProposal>();
                            var toolIdSet = new HashSet<string>(StringComparer.Ordinal);
                            foreach (ToolCallBuffer call in toolCallDictionaryByIndex.Values)
                            {
                                if (string.IsNullOrWhiteSpace(call.Id) || !toolIdSet.Add(call.Id))
                                    throw new AiException("事项候选标识无效，没有创建任何记录。");
                                proposalList.Add(AiActionProtocol.ParseToolCall(call.Name.ToString(), call.Arguments.ToString()));
                            }
                            receiveProposals(proposalList);
                        }
                        else if (completionReason == "tool_calls" || outputCharacters == 0)
                            throw new AiException("模型没有返回有效正文或事项候选，请检查模型设置后重试。");
                        yield break;
                    }
                    (string content, string? finishReason, AiTokenUsage? usage) = ParseEvent(payload, toolCallDictionaryByIndex, receiveProposals is not null, completionReason is not null);
                    // 流中的 usage 是当前请求的累计值；重复块和最终块只能替换，不能累加。
                    if (usage is not null) reportedUsage = usage;
                    if (completionReason is not null && (content.Length != 0 || finishReason is not null))
                        throw new AiException("响应结束后仍包含正文或结束标记，服务协议不兼容。");
                    if (finishReason is "stop" or "tool_calls") completionReason = finishReason;
                    outputCharacters += content.Length;
                    if (outputCharacters > MaximumOutputCharacters) throw new AiException("回复超过安全长度，已停止；请缩小问题范围。");
                    if (content.Length != 0) yield return content;
                    if (finishReason is not (null or "stop" or "tool_calls"))
                        throw new AiException(finishReason == "length" ? "达到输出上限，回复未完成；可增加输出上限后重试。" : "生成被服务终止，已收到的内容未完成。");
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    eventData.AppendLine(line[5..].TrimStart(' '));
                    if (eventData.Length > MaximumEventCharacters) throw new AiException("服务返回的数据块过大，已停止接收。");
                }
            }
            // 必须收到 finish_reason 和终止标记，断开的网络不能被报告成成功。
            throw new AiException("连接在回复完成前断开，已收到的内容未完成，可以重试。");
        }
        finally
        {
            Interlocked.Exchange(ref _isGenerating, 0);
            if (hasAttemptedRequest) NotifyUsageReceived(settings, reportedUsage);
        }
    }

    internal static string DescribeFailure(Exception exception, bool isCancelled) => exception switch
    {
        OperationCanceledException when isCancelled => "已停止 · 已收到的内容未完成",
        OperationCanceledException => "请求超时 · 已收到的内容未完成，可重试或增加超时",
        AiException => exception.Message,
        HttpRequestException or IOException => "连接失败或中断，请检查网络、API 地址及本地服务。已收到的内容未完成。",
        JsonException or DecoderFallbackException => "服务返回了无法解析的内容，请检查接口兼容性。已收到的内容未完成。",
        _ => "AI 请求失败，内容已保留，请重试或检查设置。"
    };

    public void Dispose() => _httpClient.Dispose();

    private void NotifyUsageReceived(AiSettings settings, AiTokenUsage? usage)
    {
        Action<AiSettings, AiTokenUsage?>? handlers = UsageReceived;
        if (handlers is null) return;
        foreach (Action<AiSettings, AiTokenUsage?> handler in handlers.GetInvocationList())
        {
            try { handler(settings, usage); }
            catch (Exception)
            {
                // 用量面板属于旁路观察者，不能覆盖请求自身的错误或取消结果。
                Debug.WriteLine("AI usage observer failed; the original request outcome is preserved.");
            }
        }
    }

    #region 请求与流式协议

    private static HttpRequestMessage CreateRequest(AiSettings settings, IReadOnlyList<AiMessage> messages, bool allowActions)
    {
        Uri endpoint = settings.GetCompletionUri();
        var payload = new Dictionary<string, object>
        {
            ["model"] = settings.ActiveEndpoint.Model.Trim(),
            ["messages"] = messages.Select(message => new { role = message.Role, content = message.Content }).ToArray(),
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true },
            ["max_tokens"] = settings.MaxOutputTokens
        };
        if (allowActions)
        {
            payload["tools"] = AiActionProtocol.Tools;
            payload["tool_choice"] = "auto";
        }
        // 日常聊天与翻译仅需要正文；这个扩展字段只发送给 DeepSeek 官方服务。
        if (settings.Provider == AiProvider.Cloud && endpoint.Host.Equals("api.deepseek.com", StringComparison.OrdinalIgnoreCase))
            payload["thinking"] = new { type = "disabled" };
        string key = AiSecret.Unprotect(settings.ActiveEndpoint.ProtectedApiKey);
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(key)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return request;
    }

    private static void EnsureSuccess(HttpStatusCode status, bool hasTools)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new AiException(status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "API Key 无效或没有访问权限，请检查 AI 设置。",
            HttpStatusCode.PaymentRequired => "云端账户余额不足，请前往服务商账户检查。",
            HttpStatusCode.NotFound => "API 地址或模型不存在，请检查基础地址和模型名称。",
            HttpStatusCode.TooManyRequests => "请求过于频繁或额度受限，请稍后重试。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity when hasTools => "服务拒绝了聊天工具请求。请使用支持 tools 的模型，并检查上下文和输出上限。",
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "服务拒绝了请求，请检查模型、上下文和输出上限。",
            _ when (int)status is >= 300 and < 400 => "API 地址发生重定向，请直接填写服务商提供的最终地址。",
            _ when (int)status >= 500 => "AI 服务暂时不可用，请稍后重试。",
            _ => $"AI 服务返回 HTTP {(int)status}，请检查配置后重试。"
        });
    }

    private static (string Content, string? FinishReason, AiTokenUsage? Usage) ParseEvent(string payload,
        SortedDictionary<int, ToolCallBuffer> toolCallDictionaryByIndex, bool allowActions, bool hasCompleted)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
            throw new AiException("服务在生成过程中返回错误，已收到的内容未完成。");
        if (!root.TryGetProperty("choices", out JsonElement choices) || choices.ValueKind != JsonValueKind.Array)
            throw new AiException("服务返回的流式格式不兼容。");
        AiTokenUsage? usage = AiTokenUsage.ParseEventUsage(root);
        if (choices.GetArrayLength() == 0) return ("", null, usage);
        JsonElement choice = choices[0];
        if (choice.ValueKind != JsonValueKind.Object) throw new AiException("服务返回的流式格式不兼容。");
        string? finishReason = choice.TryGetProperty("finish_reason", out JsonElement finish) && finish.ValueKind == JsonValueKind.String ? finish.GetString() : null;
        string content = "";
        if (choice.TryGetProperty("index", out JsonElement choiceIndex) && (choiceIndex.ValueKind != JsonValueKind.Number || !choiceIndex.TryGetInt32(out int index) || index != 0))
            throw new AiException("服务返回多个回复，本次请求已停止。");
        if (choice.TryGetProperty("delta", out JsonElement delta) && delta.ValueKind == JsonValueKind.Object)
        {
            if (delta.TryGetProperty("content", out JsonElement text) && text.ValueKind == JsonValueKind.String)
                content = text.GetString() ?? "";
            if (delta.TryGetProperty("tool_calls", out JsonElement calls) && calls.ValueKind != JsonValueKind.Null)
            {
                if (calls.ValueKind != JsonValueKind.Array) throw new AiException("事项候选格式无效。");
                if (calls.GetArrayLength() > 0 && (!allowActions || hasCompleted))
                    throw new AiException("此响应不能接收事项候选，没有创建任何记录。");
                foreach (JsonElement call in calls.EnumerateArray()) AppendToolCall(call, toolCallDictionaryByIndex);
            }
        }
        return (content, finishReason, usage);
    }

    private static void AppendToolCall(JsonElement call, SortedDictionary<int, ToolCallBuffer> toolCallDictionaryByIndex)
    {
        if (call.ValueKind != JsonValueKind.Object || !call.TryGetProperty("index", out JsonElement indexElement)
            || indexElement.ValueKind != JsonValueKind.Number || !indexElement.TryGetInt32(out int index) || index is < 0 or >= 8)
            throw new AiException("一次最多生成 8 个事项候选，请分批提出请求。");
        if (!toolCallDictionaryByIndex.TryGetValue(index, out ToolCallBuffer? buffer))
        {
            buffer = new ToolCallBuffer();
            toolCallDictionaryByIndex.Add(index, buffer);
        }
        if (call.TryGetProperty("type", out JsonElement type) && type.ValueKind != JsonValueKind.Null && type.GetString() != "function")
            throw new AiException("不支持此类 AI 动作，没有创建任何记录。");
        if (call.TryGetProperty("id", out JsonElement id) && id.ValueKind != JsonValueKind.Null)
        {
            string value = id.GetString() ?? "";
            if (value.Length > 200 || (buffer.Id.Length != 0 && buffer.Id != value))
                throw new AiException("事项候选标识发生变化，没有创建任何记录。");
            buffer.Id = value;
        }
        if (!call.TryGetProperty("function", out JsonElement function)) return;
        if (function.ValueKind != JsonValueKind.Object) throw new AiException("事项候选格式无效。");
        if (function.TryGetProperty("name", out JsonElement name) && name.ValueKind != JsonValueKind.Null) buffer.Name.Append(name.GetString());
        if (function.TryGetProperty("arguments", out JsonElement arguments) && arguments.ValueKind != JsonValueKind.Null) buffer.Arguments.Append(arguments.GetString());
        if (buffer.Name.Length > 64 || buffer.Arguments.Length > 16384)
            throw new AiException("事项候选内容过长，没有创建任何记录，请缩小请求范围。");
    }

    private static async IAsyncEnumerable<string> ReadLinesAsync(StreamReader reader, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        char[] buffer = new char[4096];
        var line = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            for (int index = 0; index < count; index++)
            {
                char character = buffer[index];
                if (character == '\n')
                {
                    yield return line.ToString().TrimEnd('\r');
                    line.Clear();
                }
                else
                {
                    line.Append(character);
                    if (line.Length > MaximumEventCharacters) throw new AiException("服务返回的数据行过大，已停止接收。");
                }
            }
        }
        if (line.Length > 0) yield return line.ToString().TrimEnd('\r');
        yield return "";
    }

    #endregion

    private sealed class ToolCallBuffer
    {
        internal string Id { get; set; } = "";
        internal StringBuilder Name { get; } = new();
        internal StringBuilder Arguments { get; } = new();
    }
}
