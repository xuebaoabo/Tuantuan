namespace Tuantuan.AI;

internal enum SpeechProvider { OpenAi, Azure, Kokoro, CosyVoice, Doubao, MiniMax, Aliyun, Tencent, ElevenLabs, Cartesia, SiliconFlow, Windows }
internal enum CosyVoiceMode { Sft, ZeroShot }

/// <summary>分别保存云端和本地语音配置；云端密钥通过当前 Windows 用户的 DPAPI 保护后落盘。</summary>
internal sealed record SpeechSettings
{
    internal const string SettingsKey = "ai.speech";

    public SpeechProvider Provider { get; init; } = SpeechProvider.Windows;
    /// <summary>空值表示自动选择已安装的本地音色，优先中文；不安装或下载语音包。</summary>
    public string WindowsVoiceId { get; init; } = "";
    /// <summary>Windows SAPI 原生语速，范围 -10 至 10，0 为正常速度。</summary>
    public int WindowsRate { get; init; }
    public string BaseUrl { get; init; } = "https://api.openai.com/v1";
    public string Model { get; init; } = "gpt-4o-mini-tts";
    public string Voice { get; init; } = "coral";
    public string ProtectedApiKey { get; init; } = "";
    public double Speed { get; init; } = 1;
    public int TimeoutSeconds { get; init; } = 120;
    public string AzureRegion { get; init; } = "eastasia";
    public string AzureVoice { get; init; } = "zh-CN-XiaoxiaoNeural";
    public string AzureProtectedApiKey { get; init; } = "";
    public string KokoroBaseUrl { get; init; } = "http://127.0.0.1:8880/v1";
    public string KokoroModel { get; init; } = "kokoro";
    public string KokoroVoice { get; init; } = "zf_xiaobei";
    public string CosyVoiceBaseUrl { get; init; } = "http://127.0.0.1:50000";
    public CosyVoiceMode CosyVoiceMode { get; init; } = CosyVoiceMode.Sft;
    public string CosyVoiceSpeaker { get; init; } = "中文女";
    public string CosyVoicePromptText { get; init; } = "";
    public string CosyVoicePromptAudioPath { get; init; } = "";
    public int CosyVoiceSampleRate { get; init; } = 22050;
    public CloudSpeechProfile Doubao { get; init; } = new() { Voice = "zh_female_vv_uranus_bigtts", ResourceId = "seed-tts-2.0" };
    public CloudSpeechProfile MiniMax { get; init; } = new() { Model = "speech-2.8-hd", Voice = "female-shaonv" };
    public CloudSpeechProfile Aliyun { get; init; } = new() { Model = "qwen3-tts-flash", Voice = "Cherry", Region = "cn-beijing", Language = "Auto" };
    public CloudSpeechProfile Tencent { get; init; } = new() { Voice = "101001", Region = "ap-guangzhou", Language = "1" };
    public CloudSpeechProfile ElevenLabs { get; init; } = new() { Model = "eleven_multilingual_v2", Voice = "JBFqnCBsd6RMkjVDRZzb" };
    public CloudSpeechProfile Cartesia { get; init; } = new() { Model = "sonic-3.6", Voice = "db6b0ed5-d5d3-463d-ae85-518a07d3c2b4" };
    public CloudSpeechProfile SiliconFlow { get; init; } = new() { Model = "FunAudioLLM/CosyVoice2-0.5B", Voice = "FunAudioLLM/CosyVoice2-0.5B:alex" };
    /// <summary>新聊天回复完成后自动生成并播放语音；旧配置默认关闭。</summary>
    public bool AutoPlayChatReplies { get; init; }
    /// <summary>新翻译完成后自动朗读译文，原文仍可手动朗读；旧配置默认关闭。</summary>
    public bool AutoPlayTranslations { get; init; }

    /// <summary>允许基础地址或完整的语音接口地址；只接受不带凭据、查询参数和片段的 HTTPS 地址。</summary>
    internal Uri GetSpeechUri()
    {
        if (Provider == SpeechProvider.SiliconFlow) return new Uri("https://api.siliconflow.cn/v1/audio/speech");
        if (Provider == SpeechProvider.Kokoro) return GetLocalUri(KokoroBaseUrl, "/audio/speech");
        if (string.IsNullOrWhiteSpace(BaseUrl) || BaseUrl.Any(char.IsControl)
            || !Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out Uri? address)
            || !string.IsNullOrEmpty(address.UserInfo) || !string.IsNullOrEmpty(address.Query)
            || !string.IsNullOrEmpty(address.Fragment))
            throw new AiException("语音 API 地址无效；请填写基础地址，不包含密钥、查询参数或片段。");
        if (address.Scheme != Uri.UriSchemeHttps)
            throw new AiException("云端语音 API 地址必须使用 HTTPS。");
        string path = address.AbsoluteUri.TrimEnd('/');
        return new Uri(path.EndsWith("/audio/speech", StringComparison.OrdinalIgnoreCase) ? path : path + "/audio/speech");
    }

    /// <summary>校验地址、模型、音色、倍速和秒制超时；保存未配置密钥的设置时可关闭密钥必填校验。</summary>
    internal void Validate(bool requireKey = true)
    {
        if (Provider == SpeechProvider.Windows) { ValidateWindows(); return; }
        if (Provider is >= SpeechProvider.Doubao and <= SpeechProvider.SiliconFlow) { ValidateCloudSpeech(Provider, requireKey); return; }
        if (Provider == SpeechProvider.Azure) { ValidateAzure(requireKey); return; }
        if (Provider == SpeechProvider.CosyVoice) { ValidateCosyVoice(requireKey); return; }
        if (Provider is not (SpeechProvider.OpenAi or SpeechProvider.Kokoro)) throw new AiException("请选择有效的语音服务。");
        _ = GetSpeechUri();
        string model = Provider == SpeechProvider.Kokoro ? KokoroModel : Model;
        string voice = Provider == SpeechProvider.Kokoro ? KokoroVoice : Voice;
        if (string.IsNullOrWhiteSpace(model) || model.Length > 200 || model.Any(char.IsControl))
            throw new AiException("请填写有效的语音模型名称。");
        if (string.IsNullOrWhiteSpace(voice) || voice.Length > 200 || voice.Any(char.IsControl))
            throw new AiException("请填写有效的语音音色名称。");
        if (!double.IsFinite(Speed) || Speed is < 0.25 or > 4)
            throw new AiException("语音倍速须为 0.25–4。");
        if (TimeoutSeconds is < 10 or > 600)
            throw new AiException("语音请求超时须为 10–600 秒。");
        if (requireKey && Provider == SpeechProvider.OpenAi && string.IsNullOrWhiteSpace(ProtectedApiKey))
            throw new AiException("请先在语音设置中填写并保存语音 API Key。");
    }

    internal Uri GetAzureSpeechUri()
    {
        if (string.IsNullOrWhiteSpace(AzureRegion)) throw new AiException("请填写 Azure 语音资源的区域标识，例如 eastasia。");
        string region = AzureRegion.Trim();
        if (region.Length is < 2 or > 40 || region.Any(character => !char.IsAsciiLetterOrDigit(character)))
            throw new AiException("请填写 Azure 语音资源的区域标识，例如 eastasia。");
        return new Uri($"https://{region.ToLowerInvariant()}.tts.speech.microsoft.com/cognitiveservices/v1");
    }

    internal void ValidateWindows()
    {
        if (WindowsVoiceId is null || WindowsVoiceId.Length > 2000 || WindowsVoiceId.Any(char.IsControl))
            throw new AiException("Windows 音色设置无效，请重新选择本机音色。");
        if (WindowsRate is < -10 or > 10) throw new AiException("Windows 本地朗读语速须为 -10–10，0 为正常速度。");
        if (TimeoutSeconds is < 10 or > 600) throw new AiException("语音合成超时须为 10–600 秒。");
    }

    internal void ValidateAzure(bool requireKey = true)
    {
        _ = GetAzureSpeechUri();
        if (string.IsNullOrWhiteSpace(AzureVoice) || AzureVoice.Length > 200 || AzureVoice.Any(char.IsControl))
            throw new AiException("请填写 Azure 音色名称，例如 zh-CN-XiaoxiaoNeural。");
        if (!double.IsFinite(Speed) || Speed is < 0.5 or > 2) throw new AiException("Azure 语速须为 0.5–2。");
        if (TimeoutSeconds is < 10 or > 600) throw new AiException("语音请求超时须为 10–600 秒。");
        if (requireKey && string.IsNullOrWhiteSpace(AzureProtectedApiKey))
            throw new AiException("请先在语音设置中填写 Azure Speech Key。");
    }

    internal Uri GetCosyVoiceUri() => GetLocalUri(CosyVoiceBaseUrl,
        CosyVoiceMode == CosyVoiceMode.ZeroShot ? "/inference_zero_shot" : "/inference_sft");

    internal void ValidateCosyVoice(bool requireKey = true)
    {
        _ = GetCosyVoiceUri();
        if (!Enum.IsDefined(CosyVoiceMode)) throw new AiException("请选择 CosyVoice 内置音色或参考音频模式。");
        if (CosyVoiceMode == CosyVoiceMode.Sft
            && (string.IsNullOrWhiteSpace(CosyVoiceSpeaker) || CosyVoiceSpeaker.Length > 200 || CosyVoiceSpeaker.Any(char.IsControl)))
            throw new AiException("请填写 CosyVoice 服务支持的内置音色名称。");
        if (CosyVoiceMode == CosyVoiceMode.ZeroShot && requireKey
            && (string.IsNullOrWhiteSpace(CosyVoicePromptText) || string.IsNullOrWhiteSpace(CosyVoicePromptAudioPath)))
            throw new AiException("参考音频模式需要填写 WAV 文件路径及对应的参考文字。");
        if (CosyVoicePromptText is { Length: > 4096 }) throw new AiException("参考文字最多支持 4096 字符。");
        if (CosyVoiceSampleRate is not (16000 or 22050 or 24000 or 44100 or 48000))
            throw new AiException("请选择与 CosyVoice 模型一致的输出采样率。");
        if (TimeoutSeconds is < 10 or > 600) throw new AiException("语音请求超时须为 10–600 秒。");
    }

    private static Uri GetLocalUri(string baseUrl, string suffix)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || baseUrl.Any(char.IsControl)
            || !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out Uri? address)
            || !address.IsLoopback || address.Scheme is not ("http" or "https")
            || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            throw new AiException("本地语音服务请使用 localhost、127.0.0.1 或 [::1] 的 HTTP(S) 地址，不包含密钥或查询参数。");
        string path = address.AbsoluteUri.TrimEnd('/');
        return new Uri(path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? path : path + suffix);
    }

    internal CloudSpeechProfile GetCloudProfile(SpeechProvider provider) => provider switch
    {
        SpeechProvider.Doubao => Doubao, SpeechProvider.MiniMax => MiniMax, SpeechProvider.Aliyun => Aliyun,
        SpeechProvider.Tencent => Tencent, SpeechProvider.ElevenLabs => ElevenLabs,
        SpeechProvider.Cartesia => Cartesia, SpeechProvider.SiliconFlow => SiliconFlow,
        _ => throw new AiException("请选择有效的云端语音服务。")
    };

    internal SpeechSettings WithCloudProfile(SpeechProvider provider, CloudSpeechProfile profile) => provider switch
    {
        SpeechProvider.Doubao => this with { Doubao = profile }, SpeechProvider.MiniMax => this with { MiniMax = profile },
        SpeechProvider.Aliyun => this with { Aliyun = profile }, SpeechProvider.Tencent => this with { Tencent = profile },
        SpeechProvider.ElevenLabs => this with { ElevenLabs = profile }, SpeechProvider.Cartesia => this with { Cartesia = profile },
        SpeechProvider.SiliconFlow => this with { SiliconFlow = profile },
        _ => throw new AiException("请选择有效的云端语音服务。")
    };

    /// <summary>校验独立云端配置；固定服务域名，凭据不跨服务复用。</summary>
    internal void ValidateCloudSpeech(SpeechProvider provider, bool requireKey = true)
    {
        CloudSpeechProfile profile = GetCloudProfile(provider);
        if (profile is null) throw new AiException("语音配置无效，请重新保存语音设置。");
        if (string.IsNullOrWhiteSpace(profile.Voice) || profile.Voice.Length > 200 || profile.Voice.Any(char.IsControl))
            throw new AiException("请填写该语音服务支持的音色或音色 ID。");
        if (provider is not (SpeechProvider.Doubao or SpeechProvider.Tencent)
            && (string.IsNullOrWhiteSpace(profile.Model) || profile.Model.Length > 200 || profile.Model.Any(char.IsControl)))
            throw new AiException("请填写该语音服务支持的模型名称。");
        (double minimum, double maximum) = provider switch
        {
            SpeechProvider.Doubao or SpeechProvider.MiniMax => (0.5, 2),
            SpeechProvider.Tencent => (0.6, 2.5), SpeechProvider.ElevenLabs => (0.7, 1.2),
            SpeechProvider.Cartesia => (0.6, 1.5), _ => (0.25, 4)
        };
        if (provider != SpeechProvider.Aliyun && (!double.IsFinite(Speed) || Speed < minimum || Speed > maximum))
            throw new AiException($"该语音服务的语速须为 {minimum}–{maximum}。");
        if (provider == SpeechProvider.ElevenLabs && Speed != 1 && !ElevenLabsSpeechClient.SupportsSpeed(profile.Model.Trim()))
            throw new AiException("此 ElevenLabs 模型不支持可调语速，请使用 1 倍速。");
        if (provider == SpeechProvider.Cartesia && profile.Model.Trim() is not ("sonic-3" or "sonic-3.5" or "sonic-3.6" or "sonic-latest"))
            throw new AiException("Cartesia 请选择 sonic-3、sonic-3.5、sonic-3.6 或 sonic-latest 模型。");
        if (TimeoutSeconds is < 10 or > 600) throw new AiException("语音请求超时须为 10–600 秒。");
        if (provider == SpeechProvider.Doubao
            && (string.IsNullOrWhiteSpace(profile.ResourceId) || profile.ResourceId.Length > 100
                || profile.ResourceId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.'))))
            throw new AiException("请填写豆包语音资源 ID，例如 seed-tts-2.0。");
        if (provider == SpeechProvider.Aliyun && profile.Region is not ("cn-beijing" or "ap-southeast-1"))
            throw new AiException("百炼语音区域请使用 cn-beijing 或 ap-southeast-1，并匹配对应区域的 Key。");
        if (provider == SpeechProvider.Tencent)
        {
            if (!long.TryParse(profile.Voice, out long voiceId) || voiceId < 0) throw new AiException("腾讯云音色 ID 必须为非负整数。");
            if (profile.Language is not ("1" or "2")) throw new AiException("腾讯云语言请选择中文或英文。");
            if (string.IsNullOrWhiteSpace(profile.Region) || profile.Region.Length > 40
                || profile.Region.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
                throw new AiException("请填写有效的腾讯云区域，例如 ap-guangzhou。");
            if (requireKey && (string.IsNullOrWhiteSpace(profile.SecretId) || string.IsNullOrWhiteSpace(profile.ProtectedSecretKey)))
                throw new AiException("请填写腾讯云 SecretId 和 SecretKey。");
            if (!string.IsNullOrEmpty(profile.SecretId) && (profile.SecretId.Length > 200
                || profile.SecretId.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))))
                throw new AiException("腾讯云 SecretId 格式无效。");
        }
        else if (requireKey && string.IsNullOrWhiteSpace(profile.ProtectedApiKey))
            throw new AiException("请先填写并保存所选语音服务的 API Key。");
        if (profile.Language is { Length: > 100 } || profile.Language?.Any(char.IsControl) == true)
            throw new AiException("语音语言设置无效。");
    }
}

/// <summary>独立的云端语音配置；密钥字段只保存 DPAPI 密文，未使用的服务字段保持空值。</summary>
internal sealed record CloudSpeechProfile
{
    public string Model { get; init; } = "";
    public string Voice { get; init; } = "";
    public string ProtectedApiKey { get; init; } = "";
    public string AppId { get; init; } = "";
    public string ResourceId { get; init; } = "";
    public string Region { get; init; } = "";
    public string SecretId { get; init; } = "";
    public string ProtectedSecretKey { get; init; } = "";
    public string Language { get; init; } = "";
}
