# 豆包语音注册与团团配置

核对日期：2026-10-07。团团接入火山引擎「豆包语音」TTS 2.0 的官方 HTTP API，使用新版语音控制台的 API Key。无需购买豆包 App 会员；火山方舟聊天模型的 Key、旧版语音 AppID/Access Token 也不能直接填入这里。

## 1. 注册并开通语音服务

1. 打开[火山引擎控制台](https://console.volcengine.com/)，注册账号、登录并完成实名认证。
2. 进入[豆包语音新版控制台](https://console.volcengine.com/speech/new/)，选择一个项目，例如 `default`。后面的开通服务、创建 Key 和查看额度都使用这个项目。
3. 在「开通管理」中确认「豆包语音合成模型 2.0」已开通。新用户也可按页面的快捷入口开通服务；以控制台显示的开通状态为准。
4. 在服务详情中检查试用额度、有效期和计费方式。官方说明首次开通可能赠送试用资源，耗尽后按后付费规则计费；试用不是永久免费的无限调用。先用短句测试即可。

操作入口、首次开通和项目隔离规则见[官方新版控制台快速入门](https://docs.volcengine.com/docs/DoubaoVoice/QuickStartNewConsole?lang=zh)。

## 2. 创建 API Key 并选择音色

打开[语音 API Key 管理](https://console.volcengine.com/speech/new/setting/apikeys)，创建或复制当前项目的 API Key。也可从「概览 → API 接入」获取。密钥只填进团团的密码输入框，不需要发到聊天里。官方入口说明见[API Key 使用指南](https://docs.volcengine.com/docs/DoubaoVoice/APIKeyUsage?lang=zh)。

在语音控制台「音色库」试听 TTS 2.0 音色，点击音色卡片的「···」复制音色 ID。团团默认使用 Vivi 2.0，ID 为 `zh_female_vv_uranus_bigtts`。更多音色及支持语种见[官方音色列表](https://docs.volcengine.com/docs/DoubaoVoice/Tonelist-1)。

## 3. 填入团团

运行新版团团，打开「语音设置」并填写：

| 设置 | 首次测试填写 |
| --- | --- |
| 语音服务 | 豆包语音 |
| API Key | 复制的豆包语音新版控制台 Key |
| 资源 ID | `seed-tts-2.0` |
| 音色 | `zh_female_vv_uranus_bigtts` |
| 语速 | `1`，可调范围 `0.5–2` |

资源 ID 选择模型与计费资源，音色字段对应 API 的 `speaker`；这两项需要匹配。默认组合用于 TTS 2.0 公共音色。团团固定使用官方接口地址，无需填写 URL、AppID 或聊天模型名称。[官方 HTTP 接口说明](https://docs.volcengine.com/docs/DoubaoVoice/unidirectional-streaming-text-to-speech-http?lang=zh)

按需要勾选「自动朗读聊天回复」和「自动朗读译文」，保存后发一条短消息或完成一次翻译。自动播放在新回复或译文完成后开始；启用前的历史内容不会批量朗读。也可手动朗读进行首次测试。

## 常见排查

- 鉴权或权限错误：确认使用「豆包语音」新版控制台的 Key，Key 已启用，并与已开通服务位于同一项目。
- 模型、资源或音色错误：先恢复上述默认资源 ID 和 Vivi 2.0 音色。TTS 1.0、声音复刻与 TTS 2.0 公共音色使用不同资源，不能任意混填。
- 额度不足或受限：检查该项目的服务状态、资源包余量、账户余额和并发配额。
- 超时：缩短文本，检查网络后重试；团团不会自动重试可能产生费用的合成请求。

密钥在本机通过 Windows 当前用户的 DPAPI 加密保存。每次朗读将对应文本发送给豆包语音；团团接收完整 MP3 后播放。代码和模拟 HTTP 验证不等于真实账号已经开通或音质已试听，真实服务需要填入自己的 Key 后测试。
