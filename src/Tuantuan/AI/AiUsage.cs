using System.Text.Json;

namespace Tuantuan.AI;

/// <summary>服务报告的单次请求累计 token 用量；缓存数量未提供时保留 null，不估算或补零。</summary>
internal sealed record AiTokenUsage(
    long PromptTokens,
    long CompletionTokens,
    long TotalTokens,
    long? PromptCacheHitTokens = null,
    long? PromptCacheMissTokens = null)
{
    internal static AiTokenUsage? ParseEventUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out JsonElement usage) || usage.ValueKind != JsonValueKind.Object) return null;
        long? promptTokens = ReadTokenCount(usage, "prompt_tokens");
        long? completionTokens = ReadTokenCount(usage, "completion_tokens");
        long? totalTokens = ReadTokenCount(usage, "total_tokens");
        if (promptTokens is null || completionTokens is null || totalTokens is null) return null;
        long? cacheHitTokens = ReadTokenCount(usage, "prompt_cache_hit_tokens");
        if (cacheHitTokens is null && usage.TryGetProperty("prompt_tokens_details", out JsonElement details)
            && details.ValueKind == JsonValueKind.Object)
            cacheHitTokens = ReadTokenCount(details, "cached_tokens");
        return new AiTokenUsage(promptTokens.Value, completionTokens.Value, totalTokens.Value,
            cacheHitTokens, ReadTokenCount(usage, "prompt_cache_miss_tokens"));
    }

    private static long? ReadTokenCount(JsonElement usage, string propertyName) =>
        usage.TryGetProperty(propertyName, out JsonElement count) && count.ValueKind == JsonValueKind.Number
        && count.TryGetInt64(out long tokens) && tokens >= 0 ? tokens : null;
}
