using System.Security.Cryptography;
using System.Text;

namespace Tuantuan.AI;

internal enum AiProvider { Cloud, Local }

/// <summary>分别保存云端和本机兼容服务配置；密钥仅以 Windows 当前用户保护后的密文落盘。</summary>
internal sealed record AiSettings
{
    public AiProvider Provider { get; init; } = AiProvider.Cloud;
    public AiEndpoint Cloud { get; init; } = new() { BaseUrl = "https://api.deepseek.com", Model = "deepseek-flash" };
    public AiEndpoint Local { get; init; } = new() { BaseUrl = "http://127.0.0.1:11434/v1" };
    public int TimeoutSeconds { get; init; } = 120;
    public int MaxOutputTokens { get; init; } = 2048;
    public int ContextCharacters { get; init; } = 12000;

    internal AiEndpoint ActiveEndpoint => Provider switch
    {
        AiProvider.Cloud => Cloud,
        AiProvider.Local => Local,
        _ => throw new AiException("请选择云端或本地 AI。")
    };

    internal string DisplayName => $"{(Provider == AiProvider.Cloud ? "云端" : "本地")} · {ActiveEndpoint.Model}";

    internal string ConnectionIdentity => $"{Provider}|{GetCompletionUri().AbsoluteUri}|{ActiveEndpoint.Model.Trim()}";

    internal Uri GetCompletionUri()
    {
        if (!Uri.TryCreate(ActiveEndpoint.BaseUrl.Trim(), UriKind.Absolute, out Uri? address)
            || !string.IsNullOrEmpty(address.UserInfo) || !string.IsNullOrEmpty(address.Query)
            || !string.IsNullOrEmpty(address.Fragment))
            throw new AiException("API 地址无效；请填写服务的基础地址，不包含密钥、查询参数或片段。");
        if (Provider == AiProvider.Cloud && address.Scheme != Uri.UriSchemeHttps)
            throw new AiException("云端 API 地址必须使用 HTTPS。");
        if (Provider == AiProvider.Local && (!address.IsLoopback || address.Scheme is not ("http" or "https")))
            throw new AiException("本地模式请使用 localhost、127.0.0.1 或 [::1] 的 HTTP(S) 地址。");
        string path = address.AbsoluteUri.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return new Uri(path);
        return new Uri(path + "/chat/completions");
    }

    internal void Validate(bool requireKey = true)
    {
        _ = GetCompletionUri();
        if (string.IsNullOrWhiteSpace(ActiveEndpoint.Model) || ActiveEndpoint.Model.Length > 200)
            throw new AiException("请填写有效的模型名称。本地模型名称应与已安装模型一致。");
        if (TimeoutSeconds is < 10 or > 600 || MaxOutputTokens is < 16 or > 8192 || ContextCharacters is < 1000 or > 64000)
            throw new AiException("超时须为 10–600 秒，输出上限为 16–8192 token，上下文为 1000–64000 字符。");
        if (requireKey && Provider == AiProvider.Cloud && string.IsNullOrWhiteSpace(ActiveEndpoint.ProtectedApiKey))
            throw new AiException("请先在 AI 设置中填写并保存云端 API Key。");
    }
}

internal sealed record AiEndpoint
{
    public string BaseUrl { get; init; } = "";
    public string Model { get; init; } = "";
    public string ProtectedApiKey { get; init; } = "";
}

/// <summary>使用 Windows DPAPI；无法解密时要求重新输入，不回退至明文。</summary>
internal static class AiSecret
{
    internal static string Protect(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return "";
        byte[] plaintext = Encoding.UTF8.GetBytes(apiKey.Trim());
        try { return Convert.ToBase64String(ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    internal static string Unprotect(string protectedKey)
    {
        if (string.IsNullOrEmpty(protectedKey)) return "";
        try
        {
            byte[] plaintext = ProtectedData.Unprotect(Convert.FromBase64String(protectedKey), null, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(plaintext); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            throw new AiException("此 API Key 无法由当前 Windows 用户解密，请在 AI 设置中重新填写。", exception);
        }
    }
}

/// <summary>可直接展示的 AI 错误，不包含服务器原文、请求正文或密钥。</summary>
internal sealed class AiException(string message, Exception? innerException = null) : Exception(message, innerException);
