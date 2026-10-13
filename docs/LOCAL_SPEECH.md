# 本地语音部署与团团配置

如果只需要 Windows 自带的离线朗读，直接在团团选择默认的“Windows 本地朗读”即可，不需要执行本文的模型部署步骤。它使用已安装的 SAPI 音色，可选择中文或英文音色，语速 0 为正常；没有可用音色时按 Windows 设置安装对应语音包后刷新列表。本文以下内容仅针对可选的 Kokoro / CosyVoice 本地 AI 模式。

本文对应源码中的 Kokoro / CosyVoice 语音模式，按 2026-10-07 的上游接口核对。团团只连接已经启动的本地服务，不安装 Python、Docker、模型或驱动，也不代为启动服务。本次开发没有在此电脑下载模型或完成真实合成试听；以下步骤供自行部署时使用。

两个本地模式都不需要语音 API Key，地址只接受本机回环地址。聊天文字 AI 仍可继续使用 DeepSeek；语音服务与文字 AI 分开配置。

## Kokoro：先用 CPU 镜像即可验证

这里使用 [Kokoro-FastAPI](https://github.com/remsky/Kokoro-FastAPI)，它为 Kokoro 提供团团支持的 OpenAI 兼容语音接口。安装 Docker Desktop 并使用 Linux 容器后，在 PowerShell 中按硬件选择**一条**命令启动。以下命令沿用上游镜像，并把宿主机端口限定在回环地址。

CPU：

```powershell
docker run --rm -p 127.0.0.1:8880:8880 ghcr.io/remsky/kokoro-fastapi-cpu:latest
```

NVIDIA GPU（上游默认 CUDA 12.6 镜像；需要宿主机驱动及 Docker GPU 支持）：

```powershell
docker run --rm --gpus all -p 127.0.0.1:8880:8880 ghcr.io/remsky/kokoro-fastapi-gpu:latest
```

RTX 50 系列 / Blackwell 使用上游提供的 CUDA 12.8 镜像：

```powershell
docker run --rm --gpus all -p 127.0.0.1:8880:8880 ghcr.io/remsky/kokoro-fastapi-gpu:latest-cu128
```

`latest` 会随上游更新；第一次验证成功后，可改用该项目发布的具体版本标签固定环境。镜像较大，首次需要下载；上游当前预构建镜像包含模型，源码启动 / 带本地挂载的 Compose 部署可能另行下载模型。CPU 无须独立显卡，但生成速度取决于硬件，首次加载也会较慢。[部署入口](https://github.com/remsky/Kokoro-FastAPI#get-started)、[模型与镜像配置](https://github.com/remsky/Kokoro-FastAPI/blob/master/docs/configuration.md)。

服务就绪后，可以打开 `http://127.0.0.1:8880/docs` 查看接口。在团团的语音设置中选择 Kokoro 并填写：

| 设置 | 值 |
| --- | --- |
| 基础地址 | `http://127.0.0.1:8880/v1` |
| 模型 | `kokoro` |
| 中文女声音色 | `zf_xiaobei` |
| 中文男声音色 | `zm_yunxi` |
| 英语音色示例 | `af_heart` |
| 语速 | 初次先用 `1` |

Kokoro 音色与语言相关。朗读英文译文时可切换英语音色；中文还可试 `zf_xiaoni`、`zf_xiaoxiao`、`zf_xiaoyi`、`zm_yunjian`、`zm_yunxia`、`zm_yunyang`。实际已安装音色以本地 `GET /v1/audio/voices` 为准。[官方模型音色表](https://huggingface.co/hexgrad/Kokoro-82M/blob/main/VOICES.md)。

团团调用 `POST /v1/audio/speech`，发送 `model`、`input`、`voice`、`response_format="mp3"`、`speed`，接收 MP3。不要把浏览器页面地址 `/web` 或文档地址 `/docs` 填为基础地址。[接口示例](https://github.com/remsky/Kokoro-FastAPI#core)。

## CosyVoice：使用官方 FastAPI 服务

团团直接对接 [CosyVoice 官方 FastAPI](https://github.com/QwenAudio/CosyVoice/blob/main/runtime/python/fastapi/server.py)。该服务使用表单接口，与 OpenAI `/audio/speech` 不同。请选择团团的 CosyVoice 模式，不要选 Kokoro 或云端兼容模式。

先根据 [官方安装文档](https://github.com/QwenAudio/CosyVoice#install)准备 Git、Conda 和模型运行环境。以下命令在自己的部署目录执行，不必放进团团目录：

```powershell
git clone --recursive https://github.com/FunAudioLLM/CosyVoice.git
cd CosyVoice
git submodule update --init --recursive
conda create -n cosyvoice -y python=3.10
conda activate cosyvoice
python -m pip install -r requirements.txt
```

需要联网下载子模块、Python 依赖和模型，磁盘与内存也需容纳完整环境。CUDA 加速需要对应的 NVIDIA 驱动与 PyTorch 环境；CPU 推理能力和耗时以本机实测为准。上游依赖有平台差异，安装失败时按所选版本的官方说明解决；团团不会调整系统 Python 或 CUDA。[上游依赖清单](https://github.com/QwenAudio/CosyVoice/blob/main/requirements.txt)、[上游模型加载逻辑](https://github.com/QwenAudio/CosyVoice/blob/main/cosyvoice/cli/cosyvoice.py)。

### 默认：内置音色，CosyVoice-300M-SFT

在已激活的 `cosyvoice` 环境、CosyVoice 仓库根目录下载 SFT 模型：

```powershell
python -c "from modelscope import snapshot_download; snapshot_download('iic/CosyVoice-300M-SFT', local_dir='pretrained_models/CosyVoice-300M-SFT')"
```

官方服务源码默认绑定 `0.0.0.0` 且没有 `--host` 参数。仅供本机团团使用时，先将自己下载的 `runtime/python/fastapi/server.py` 最后一处 `uvicorn.run` 中的 `host="0.0.0.0"` 改为 `host="127.0.0.1"`，然后启动：

```powershell
python runtime/python/fastapi/server.py --port 50000 --model_dir pretrained_models/CosyVoice-300M-SFT
```

保持服务终端运行，在团团填写：

| 设置 | 值 |
| --- | --- |
| 基础地址 | `http://127.0.0.1:50000` |
| 合成模式 | 内置音色 / SFT |
| 音色 / Speaker | `中文女` |
| 输出采样率 | `22050` |
| 参考音频与文本 | SFT 模式不使用 |

`中文女` 是上游 SFT 示例中的名称；其他名称必须来自当前模型的 `list_available_spks()`，官方没有 HTTP 音色列表接口。[官方使用示例](https://github.com/QwenAudio/CosyVoice/blob/main/example.py)、[SFT 模型的采样率](https://huggingface.co/FunAudioLLM/CosyVoice-300M-SFT/blob/main/cosyvoice.yaml)。

团团向 `/inference_sft` 发送 `tts_text` 与 `spk_id`。官方响应是 16 位单声道 PCM，未携带音频文件头；团团按设置的输出采样率包装成 WAV 后播放。这里的采样率必须与服务加载的模型一致，填错会导致变速或变调。官方这两个 HTTP 接口不接收 `speed` 参数，因此 CosyVoice 按服务原速生成，团团的语速设置不作用于它。[接口源码](https://github.com/QwenAudio/CosyVoice/blob/main/runtime/python/fastapi/server.py)。

### 可选：参考音频，CosyVoice2 / CosyVoice3

需要参考声音时，可以另行下载 CosyVoice2，然后关闭上一进程并用对应模型重新启动：

```powershell
python -c "from modelscope import snapshot_download; snapshot_download('iic/CosyVoice2-0.5B', local_dir='pretrained_models/CosyVoice2-0.5B')"
python runtime/python/fastapi/server.py --port 50000 --model_dir pretrained_models/CosyVoice2-0.5B
```

在团团改为参考音频 / Zero-shot 模式，输出采样率设为 `24000`，选择一段本机 WAV 并填写与录音内容相符的参考文本。使用清晰的单人录音；团团要求文件不超过 10 MiB。参考文件通过表单上传给所选本机服务，每次合成都需要它，保存设置后请保留原文件路径。[CosyVoice2 模型配置](https://huggingface.co/FunAudioLLM/CosyVoice2-0.5B/blob/main/cosyvoice2.yaml)。

若部署 CosyVoice3，官方当前模型下载及启动方式为：

```powershell
python -c "from modelscope import snapshot_download; snapshot_download('FunAudioLLM/Fun-CosyVoice3-0.5B-2512', local_dir='pretrained_models/Fun-CosyVoice3-0.5B')"
python runtime/python/fastapi/server.py --port 50000 --model_dir pretrained_models/Fun-CosyVoice3-0.5B
```

CosyVoice3 同样选参考音频模式、`24000` 采样率，并按官方示例在参考文本前加入 `You are a helpful assistant.<|endofprompt|>`，后面接录音实际内容。[CosyVoice3 官方示例](https://github.com/QwenAudio/CosyVoice/blob/main/example.py)、[模型配置](https://huggingface.co/FunAudioLLM/Fun-CosyVoice3-0.5B-2512/blob/main/cosyvoice3.yaml)。

参考音频模式调用 `/inference_zero_shot`，表单字段为 `tts_text`、`prompt_text`、`prompt_wav`；SFT 音色名称不适用于这个模式。服务启动时加载哪个模型由服务端的 `--model_dir` 决定，修改团团中的模式或采样率不会帮服务切换模型。

## 第一次试听

1. 先确认所选本地服务已成功加载模型且仍在运行。
2. 保存对应语音设置，使用一段短中文进行试听；验证英文译文时再选择适合该语言的音色或模型。
3. 确认能播放后，勾选并保存“自动朗读聊天回复”和 / 或“自动朗读译文”。开关影响以后新完成的结果，不补播历史内容。
4. 连接被拒绝时检查端口和服务进程；请求超时时先看模型是否仍在加载或合成，再按需增加团团语音超时。CosyVoice 播放变调时核对采样率，Kokoro 音色无效时查看服务实际音色列表。

本地模型没有每次调用的云端 API 费用，但运行会使用自己的算力、内存、磁盘和电力。服务停止后，团团不会自动回退到云端；需要手动切换提供方。
