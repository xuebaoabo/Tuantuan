# 团团 1.0.2 · Visual Studio 完整安装包与应用内升级

2026-10-14。使用 `TuantuanInstaller` 文件夹发布配置生成完整 Inno Setup 安装包，包含家园、运行资源和 .NET 运行时；支持首次安装与覆盖升级，停用原 ClickOnce 发布配置。托盘新增应用升级入口，本地版内置 `http://localhost:18765/latest.json`，普通用户无需填写更新地址。

- [Windows x64 安装包](../artifacts/releases/1.0.2/Tuantuan-1.0.2-Setup.exe)，150,609,152 字节。
- [更新清单](../artifacts/releases/1.0.2/latest.json)、[SHA-256](../artifacts/releases/1.0.2/SHA256SUMS.txt)、[完整操作说明](UPDATES.md)。
- [本地更新网站源代码](../sites/tuantuan-updates/README.md)：团团角色风格，提供真实下载与版本记录，自动发现新的完整发布包。

安装包 SHA-256：`b034bbb839554658439fae01368447d0fc5fc1ab12903b380ebd3f3558fb3263`。已实际执行与 VS 共用的发布配置并完成安装包生成；没有操作 Visual Studio 界面或安装到日常电脑环境。该发布入口不重复构建测试，清单记录 `testsRun=false`。发布前独立运行完整回归，修正了高级来源折叠后的测试导航；最终相关 138 项回归与网站 6 项 HTTP 测试通过，结果位于 `artifacts/test-results/release-1.0.2/`。

已使用生产 `AppUpdateService` 从 1.0.1 检查到 1.0.2，并从本地网站完整下载、复验安装包；清单、下载文件和发布源 SHA-256 一致。以 1.0.2 检查不再提示更新，未执行安装器。[联调报告](../artifacts/update-site-smoke/report.json)。

## 团团 1.0.1 · 可选择安装目录（历史）

2026-10-14。安装向导开放“选择目标位置”，可安装到其他有写入权限的目录；后续升级默认沿用上次安装位置，个人数据继续使用原目录。

- [Windows x64 安装包](../artifacts/releases/1.0.1/Tuantuan-1.0.1-Setup.exe)
- [更新清单](../artifacts/releases/1.0.1/latest.json)、[SHA-256](../artifacts/releases/1.0.1/SHA256SUMS.txt)、[版本记录](../CHANGELOG.md)

按用户要求，本次只构建和打包，未运行自动测试、安装验证或下载联调，由用户自行验证。未在日常电脑环境执行安装。1.0.0 历史包继续保留。

## 团团 1.0.0 · 首个正式安装版（历史）

2026-10-14。正式安装版本从 1.0.0 开始，开发阶段的 0.x 便携包记录保留在下方。

- [Windows x64 安装包](../artifacts/releases/1.0.0/Tuantuan-1.0.0-Setup.exe)：自包含运行时，包含现有“我的家”程序与许可。
- [版本记录](../CHANGELOG.md)、[使用说明](RUNNING.md)、[发布与更新网站配置](UPDATES.md)。
- [网站更新清单](../artifacts/releases/1.0.0/latest.json)、[SHA-256](../artifacts/releases/1.0.0/SHA256SUMS.txt)、[发布文件清单](../artifacts/releases/1.0.0/release-manifest.json)。

设置 → 系统新增版本记录及联网更新；支持自建 HTTPS 网站、本机或局域网私有 IP 的 HTTP 网站。地址默认留空，用户手动检查、下载、验证并启动安装；未来网站尚未部署，本次没有上传或启用更新源。

安装在当前用户 Programs 目录，保留既有团团与家园数据；固定安装身份支持覆盖升级和同版修复，阻止降级。安装前须正常退出团团与家园，不强制结束进程。按用户选择，本次只制作安装包，不安装到日常电脑环境。

安装器已在独立 AppId 和 artifacts 目录完成安装、同版修复、升级、拒绝降级、运行互斥与卸载保留数据的 7 项验证；[隔离报告](../artifacts/installer-tests/20261014-091924-f5273a03/result.json)。最终完整发布回归 **1,228/1,228 通过，0 失败、0 跳过**，[测试报告](../artifacts/releases/1.0.0/release-tests.trx)随安装包保存。应用更新协议与 UI 使用模拟服务验证，未来实际网站尚待部署后联调。三维家园程序沿用 2026-10-09 已有集成构建，本轮未重新构建 Unity 或操作真实世界存档。

实际安装包为 150,592,244 字节，SHA-256：`b53c0c36334430a0590732574de7499b3848739d052a30ac82e858271506fa25`。已用临时 localhost 网站提供这份真实安装包及 latest.json，以 0.9.0 为检查基准，通过真实更新服务发现 1.0.0、完整下载、安装前复验和独立哈希比对；[联调报告](../artifacts/update-feed-validation/validation-result.json)。临时服务已关闭，没有执行安装器。

## 0.2.2 翻译回车发送候选包（历史）

> 当前源码已继续加入聊天确认创建提醒 / 待办 / 备忘，以及桌宠单击表情、双击轮盘、手形指针和展开动画。按用户要求本轮不打包，直接在 Visual Studio 运行；下方 0.2.2 便携包不包含这些最新改动。验证见 [TESTING](TESTING.md)。

2026-10-07。翻译原文框支持 **Enter 翻译、Shift+Enter 换行**，Ctrl+Enter 也可翻译；组合输入、IME 按键和重复按键不触发请求。Release 构建 0 警告、0 错误，[相关窗口 9/9 回归通过](testing/module-b-0.2.2-translation.trx)；静态复核通过，真实键盘及输入法仍待实机验收。

- [运行程序](../artifacts/release/Tuantuan-0.2.2-win-x64/Tuantuan.exe)；先正常退出旧版团团。
- [完整 ZIP](../artifacts/Tuantuan-0.2.2-win-x64.zip)，82,516,114 字节；Windows x64 自包含。
- EXE SHA-256：`BC32DEC8EF590256262011EFBC7E1DB31AAC5259E15CA82833DE8E1C28ADB04F`
- DLL SHA-256：`04E95A6C2124F86EBA1ED832AE7F97E1C0EE05723F1C75027E93B76CA2D53F87`
- ZIP SHA-256：`C44DC68D12AA53CD0B282956080D25F229D73BDDCA6564FB421C6DDA53023BBF`

未覆盖旧版运行包，未操作日常桌面或调用真实 AI。

## 0.2.1 聊天回车发送候选包（历史）

2026-10-07。聊天改为 **Enter 发送、Shift+Enter 换行**，保留 Ctrl+Enter 发送；增加组合输入与重复按键保护。Release 构建 0 警告、0 错误，[相关窗口 9/9 回归通过](testing/module-b-0.2.1-chat.trx)；真实键盘及中文输入法仍待实机复核。

- [运行程序](../artifacts/release/Tuantuan-0.2.1-win-x64/Tuantuan.exe)；先正常退出旧版团团。
- [完整 ZIP](../artifacts/Tuantuan-0.2.1-win-x64.zip)，82,515,673 字节；Windows x64 自包含。
- EXE SHA-256：`2ADEBB877A4073920657DFB5078905200F2F17BA64A883B7B7CED184FC08D62B`
- DLL SHA-256：`0D1F95C78010F2344C68068102DA0F4CF357A989228BD5741B140FDDD08D6351`
- ZIP SHA-256：`BABA5146CDF57ABF244C2E9BE0EA1AA0D7DD1C90D4C2FA74EE92F655D9E0AD06`

本轮未使用真实模型或操作日常桌面，未覆盖 0.2.0 包。真实 AI 联调及完整模块 B 验收边界仍同下方记录。

## 0.2.0 云端 / 本地 AI 首阶段候选包（历史）

2026-10-07。默认 DeepSeek 云端配置，支持手动切换本机兼容服务。聊天 / 翻译已有真实 HTTP 实现，**真实服务联调待用户配置密钥 / 模型后验收**，未标记完整模块 B / v1 PASS。

- [运行程序](../artifacts/release/Tuantuan-0.2.0-win-x64/Tuantuan.exe)
- [完整便携 ZIP](../artifacts/Tuantuan-0.2.0-win-x64.zip)，82,515,224 字节，520 个条目。
- EXE SHA-256：`5C7B9DDCF99CD49352ACD1B1C9AF2B8A2294753DAF13BDAB474C2253F3377304`
- DLL SHA-256：`323ABAB6CAEE253E6A276B116F3CC19951A1E9FF61EC711BC2D21A38AFC52776`
- ZIP SHA-256：`BE4477131C540736DB9EC591C1A6B32AE2F297C4EE6F27EDB4FA60582D77BAA6`

Windows x64 自包含，保留全部运行时与资源；**请先正常退出旧版团团，再运行新版**。否则单实例机制会唤醒旧进程。打开聊天 / 翻译 → AI 设置 → 输入 DeepSeek API Key → 保存 / 测试连接。完整操作与边界见 [使用说明](RUNNING.md)。

Release 构建 0 警告、0 错误，[137/137 回归通过](testing/module-b-0.2.0.trx)。已检查必需运行文件（含 DPAPI 支持库）、每个角色 / 声音资源的 SHA-256、禁止源码 / 测试数据库 / 测试程序集进入发布目录。包内附使用说明、第三方说明与许可证。

未启动候选包操作用户桌面；未使用真实 AI 密钥、未发真实云端请求、未下载或启动本地模型。离屏排版 / 模拟 HTTP 不等于真实服务、输入法、焦点、多屏、长驻或性能验收。完整模块 B 的创建事项、语音与多会话归档仍在后续。

0.1.8 EXE / ZIP 保留不覆盖；修改前源码快照为 [Tuantuan-0.1.8-source-before-ai.zip](../artifacts/Tuantuan-0.1.8-source-before-ai.zip)，SHA-256 `4636F366871DF91EE1A3A10D251327D6C585E974E8C5DAD990248DEC44897CE9`。数据库保持 V1；备份包含当前会话及加密后的 AI 凭据，跨 Windows 用户后需重填密钥。

## 0.1.8 Replica 样板视觉移植候选包（历史）

项目完成度与未交付范围见 [项目进度报告](PROJECT_PROGRESS.md)。下方历史章节中的“本次/当前/最终”只指当时版本，当前交付以本页顶部版本为准。

2026-10-07。**候选包，待用户验收；未标记 PASS，未进入模块 B。**

- EXE：`C:\Projects\Personal\Tuantuan\artifacts\release\Tuantuan-0.1.8-win-x64\Tuantuan.exe`
- EXE SHA-256：`95F219AF0AD2EA5BB6338BEDF2559BD3DD4A719C4FA460805978143E67F9BC27`
- 同目录 DLL SHA-256：`AE6BCA367DA878AF25511B126BFEC99FAECF7FC8973B5C8E0366A0D63E4EE62E`
- ZIP：`C:\Projects\Personal\Tuantuan\artifacts\Tuantuan-0.1.8-win-x64.zip`
- ZIP SHA-256：`219E3FFF8E68521B38A8BCC5278C08FC6AF9C5B483912EFCA10FBD536C34C0B9`
- ZIP 大小：82,482,506 字节；产品版本 0.1.8；自包含 Windows x64 / Core、WPF 10.0.10。

已将用户 Replica 样板的视觉参数用于现有应用：17号标题、19DIP爪印、五套双色渐变、14DIP外部留白、11圆角白卡、浅底功能色按钮、31DIP列表工具栏、精细矢量图标和输入控件。轮盘同样改用样板图标与渐变，保留原角色周围图文同圆及侧边右键定位。备忘保存按钮改为右侧小按钮，三功能列表密度与最小编辑布局已检查。

近期已确认的交互继续保留：备忘标题/正文标签和列表星标、新建页无多余管理按钮、页面无常驻说明、一次提醒不误标暂停、10分钟持久化稍后、SQLite一致备份和草稿保护。完整 Combo/日期模板没有回退，角色继续使用现有正式透明资源；没有移植低清裁片、样板JSON、固定AI回复、五分钟稍后或浏览器展示背景。

Release 构建通过，**99/99 最终回归通过**。自包含发布、必需运行文件检查及角色/清单与源文件的逐个 SHA-256 校验通过。包内不含源码、测试库、参考图或外部样板。测试沿用已授权沙箱外隐藏方式，无可见窗口或桌面输入；未改变全局设置。

本版[备忘](visual/offscreen/01-notes-sample.png)、[待办](visual/offscreen/02-todos-sample.png)、[提醒](visual/offscreen/03-reminders-sample.png)、[轮盘](visual/offscreen/06-radial-layout.png)、[备忘编辑](visual/offscreen/08-note-editor-minimum-size.png)均为**离屏预览，不是实机截图**。尚待实际桌面视觉、中文IME、焦点、多屏和性能复验。完整记录见 [STATUS](STATUS.md)、[TESTING](TESTING.md)、[ASSETS](ASSETS.md)、[PERFORMANCE](PERFORMANCE.md)。

请解压完整 ZIP；先正常退出旧版团团，再运行本版，避免单实例机制只恢复旧窗口。

## 0.1.7 历史发布记录

2026-10-07。**候选包，待用户验收，未标记 PASS。**

- EXE：`C:\Projects\Personal\Tuantuan\artifacts\release\Tuantuan-0.1.7-win-x64\Tuantuan.exe`
- EXE SHA-256：`234CCB74F6ED6F8337508E61B4A0D900E0DB9A82F41D51BD54C028A098A490CE`
- 同目录 DLL SHA-256：`CBC565FAD74DD12FD97D8AA302021987D57F03E36681FBB30025EE4546DA080E`
- ZIP：`C:\Projects\Personal\Tuantuan\artifacts\Tuantuan-0.1.7-win-x64.zip`
- ZIP SHA-256：`B1E0D086459CB813DDEE9C101661F8032EC0AEC2432BD42933B927C9D1019D30`
- ZIP 大小：82,482,130 字节；产品版本 0.1.7；自包含 Windows x64 / Core、WPF 10.0.10。

备忘编辑页补齐“标题”和“正文”字段名称，沿用待办标签样式、关联辅助功能标签，正文继续自动伸展/滚动。未恢复常驻说明小字，未更改保存逻辑或已确认的新建操作规则。[320×400 离屏预览](visual/offscreen/08-note-editor-minimum-size.png)。

最终 Release 完整构建 **0 警告、0 错误**，**99/99 测试通过**。两次沙箱内 testhost 连接超时及一次无编译错误的 build 异常已记录；经工具授权在沙箱外重跑隐藏测试与单进程构建通过。自包含发布和运行文件检查完成，未控制桌面、未更改全局配置；实机验收仍待用户。[测试记录](TESTING.md)。

用户补充的 HTML/WPF Replica 已只读评估，可用于视觉细化；本版没有移植样板主题、静态裁片或 JSON/演示业务，也没有执行包内脚本。可参考项和边界见 [STATUS](STATUS.md)。请退出旧版团团后再运行本包，解压时保留完整目录。

## 0.1.6 历史发布记录

2026-10-07。**候选包，待用户验收，未标记 PASS。**

- EXE：`C:\Projects\Personal\Tuantuan\artifacts\release\Tuantuan-0.1.6-win-x64\Tuantuan.exe`
- EXE SHA-256：`1DA6FEE018ACE7DC4021C82216E528BC0AAD50AC8DA0093C99B821B07A40690D`
- 同目录 DLL SHA-256：`F50D06A5EFCF1C17E00B5C0944C2C2BF2BFCE4799F2927AAAB1329F08E798F71`
- ZIP：`C:\Projects\Personal\Tuantuan\artifacts\Tuantuan-0.1.6-win-x64.zip`
- ZIP SHA-256：`9448FBC873788B74083DCF1D6F1FCAA3E8EB7CA73389F822A5F9F9361F323CDD`
- ZIP 大小：82,482,013 字节；产品版本 0.1.6；自包含 Windows x64 / Core、WPF 10.0.10。

本版统一新建和已有记录的操作：新建提醒不显示取消计划，新建待办不显示删除，新建备忘不显示复制/删除，备忘列表提供星标置顶；已有备忘中的复制明确为“复制正文”。新建草稿不会因为有 ID 而误判已保存，自动保存也不会让新建备忘突然出现管理按钮。一次提醒到期后按发生项显示待确认、稍后或已确认，不再误标暂停；当期状态排除已取消和旧计划版本，未修改数据库结构或调度/确认规则。

Release 构建 **0 警告、0 错误**，**99/99 自动测试通过**，自包含发布与包内容检查通过。新增回归覆盖草稿显隐/重开/保存、置顶数据保护、一次提醒生命周期及当前版本隔离。未操作桌面、未读写日常资料、未调用真实剪贴板或启停用户进程；真实交互仍待用户验收，性能未重测。[测试记录](TESTING.md) · [当前状态](STATUS.md)。

请解压完整 ZIP；如旧团团仍在运行，先正常退出旧版再启动本版，否则单实例机制会恢复旧窗口。以下保留历史发布记录。

## 0.1.5 历史发布记录

2026-10-07。**候选包，待用户验收，未标记 PASS。**

- EXE：`C:\Projects\Personal\Tuantuan\artifacts\release\Tuantuan-0.1.5-win-x64\Tuantuan.exe`
- EXE SHA-256：`CFBB8203EFCBCF7206C8BBEA719116B9134A4CFB209351EB336EBB84704BDBA4`
- 同目录 DLL SHA-256：`F32D629AC7C2CDEF2094E842E4C9F0057ED70761C50A838559D2C2075515B432`
- ZIP：`C:\Projects\Personal\Tuantuan\artifacts\Tuantuan-0.1.5-win-x64.zip`
- ZIP SHA-256：`D142F235CC138CEDDA0FA639E40BC8E38A281DA6FFC1F0A78B21A65A8B7A705C`
- ZIP 大小：82,480,188 字节；产品版本 0.1.5；自包含 Windows x64 / Core、WPF 10.0.10。

移除各页面常驻的解释性小字：提醒时区长段/计划策略/底部调度说明、备忘待办的操作引导、默认离线脚注、时间选择说明、设置和到期窗口的重复说明。需要时可悬停查看时区、免打扰或备份详情。状态区默认隐藏并释放空间，只有真实保存状态、操作结果和错误才按需显示。字段标签、数据、尚未接入标识及确认语义保留；没有改变保存和提醒逻辑、角色资源或依赖。

Release 构建 0 警告、0 错误；**87/87 自动测试通过**，含状态默认隐藏与错误继续可见的回归。自包含发布、必需运行文件和包内容检查通过，无源码、参考图、测试数据库或 TRX。[提醒编辑离屏预览](visual/offscreen/07-reminder-editor-minimum-size.png)已更新；本轮未操作桌面、未启停其他程序，未实测新包交互或性能。完整命令见 [TESTING](TESTING.md)，当前状态见 [STATUS](STATUS.md)。

请解压完整 ZIP 后运行，勿只复制 EXE。本次使用 **0.1.5**，以下保留旧版记录。

## 0.1.4 历史发布记录

日期：2026-10-07。**候选包，待用户验收；未标记 PASS，未进入模块 B。**

- EXE：`C:\Projects\Personal\Tuantuan\artifacts\release\Tuantuan-0.1.4-win-x64\Tuantuan.exe`
- EXE SHA-256：`08F53B27E1CCA6D91391DD8EF4A6F16D46AB6587527CBE6CA49F4C9BA2756058`
- 同目录应用 DLL SHA-256：`34C6CB5ABCCB502920A5163647041818E3EA63004779E41162CC4BD6552A955D`
- ZIP：`C:\Projects\Personal\Tuantuan\artifacts\Tuantuan-0.1.4-win-x64.zip`
- ZIP SHA-256：`B3EA81BFAF0111EEBCFC59EA9FA813AB18401EDF35889CB631844ED89FAD9374`
- ZIP 大小：82,480,980 字节（约 78.66 MiB）；产品版本 0.1.4。

本版集中处理用户指出的视觉差异：轮盘图标文字一体、右键菜单固定在角色旁；五类卡片的图标造型/线条、字体字号字重、颜色、按钮/下拉/日期等控件及布局按 02 重新调整。团团放入白卡右下角，按参考比例增大，编辑时隐藏以保留操作空间；阴影单独绘在背板以保持正文清晰。四张姿态由内置 image_gen 重新制作并保留真实原稿，待机增加转身、坐下、低趴，提醒不再跳回正面惊讶。依赖和数据结构没有升级。

最终 Release 构建 **0 警告、0 错误**，**86/86 自动测试通过**；透明资源检查 **30 PNG / 21 状态 / 10 符号 / 12 映射通过**。自包含 Core/WPF 10.0.10，Windows x64。包内角色文件和清单逐个与源文件 SHA-256 一致；不包含源码、参考图、测试数据库、原稿或 TRX。解压整个目录运行，不能只复制 EXE。

预览：[备忘](visual/offscreen/01-notes-sample.png)、[待办](visual/offscreen/02-todos-sample.png)、[提醒](visual/offscreen/03-reminders-sample.png)、[轮盘](visual/offscreen/06-radial-layout.png)、[角色联系图](visual/assets/runtime-contact-sheet.png)。**这些是离屏渲染/素材检查，不是真实桌面截图。** 本轮继续遵守用户需要使用电脑的边界，没有启动/关闭应用或执行鼠标键盘操作。尚未实测本版菜单弹出、动作衔接、中文 IME、听音、多屏与新性能；历史 0.1.1 数值不作为本版性能达标依据。

修改、测试命令、实际来源和剩余验收见 [STATUS](STATUS.md)、[TESTING](TESTING.md)、[ASSETS](ASSETS.md)、[PERFORMANCE](PERFORMANCE.md)。本次请使用 **0.1.4**；0.1.3 及以下保留为历史，不要将旧测试进程的画面误认作新包。

## 0.1.3 历史发布记录

日期：2026-10-07。**候选包，待用户验收，未标记 PASS。** 未启动模块 B。

## 当前交付

- EXE：`C:\Projects\Personal\Tuantuan\artifacts\release\Tuantuan-0.1.3-visual-win-x64\Tuantuan.exe`
- EXE SHA-256：`BD69D864BF776045C7D55DC316872084314BFF5AE39BC5C73B013F115E37887A`
- 应用 DLL：同目录 `Tuantuan.dll`
- DLL SHA-256：`7263C1433C2DCB8641CE95CC43659FFC99079CBF9997B5AAA34AA724B69429AB`
- ZIP：`C:\Projects\Personal\Tuantuan\artifacts\Tuantuan-0.1.3-win-x64.zip`
- ZIP SHA-256：`63FA7140A4754A0EE2272BF83F766874C9EFFFA85F7089C5A9E61C295B452920`
- ZIP 大小：82,633,729 字节（约 78.81 MiB）。

解压整个目录后运行 EXE，不要只复制 EXE。自包含 Windows x64，Core/WPF 运行时 10.0.10，版本 0.1.3。EXE 是宿主入口，必须同时核对应用 DLL 才能辨认代码。包内有运行资源、使用说明、第三方说明及许可证；不含源码、参考图、测试库和 TRX。程序未签名，干净 Windows 免 .NET 启动仍待验收。

## 本轮变化与验证

按既有轻柔配色统一按钮、输入框、下拉、复选与开关、筛选、菜单、日期日历及时间选择；调整备忘、待办、提醒独立卡片的尺寸和留白。时间选择明确应用，非法原文保留并阻止保存。常规确认和错误弹卡使用统一主题、默认取消，加入重复确认入口保护；设置与到期提示同步样式。角色图未重新生成，业务库结构未改，依赖未升级，没有引入第三方 UI 框架。

最终 Release 构建 0 警告、0 错误；**79 项自动测试通过**，0 失败、0 跳过；自包含发布及运行文件检查完成。完整命令与证据见 [TESTING](TESTING.md)，改动与待验项见 [STATUS](STATUS.md)。

真实 Windows 已操作提醒编辑、日历、时间选择、非法时间保存保护、主题下拉、保留取消确认和待办卡：[提醒编辑](visual/runtime/0.1.3/02-reminder-editor.png)、[日历](visual/runtime/0.1.3/03-calendar.png)、[时间](visual/runtime/0.1.3/05-time-picker.png)、[确认](visual/runtime/0.1.3/07-themed-confirmation.png)、[待办](visual/runtime/0.1.3/08-todos.png)。截图来自最后确认重入保护加入前的同版候选；最终保护有隐藏自动回归，尚未实机重验，未将这些图标为最终 DLL 已启动的证据。

用户需要使用电脑后已停止所有桌面操作，只在后台测试、生成文档和打包。运行中的测试文件没有替换，最终包独立输出到名称含 `visual` 的目录；此前 `Tuantuan-0.1.3-win-x64` 目录属于较早测试构建，本次请使用上面的最终路径或 ZIP。未关闭用户正在查看的测试实例，其数据目录为 `artifacts/visual-ui`，与默认 `%LocalAppData%\Tuantuan` 日常数据分离。

## 尚待实机验收

最终包重启后的完整主线、新备忘/设置/退出样式、确认重入修复、真实中文 IME、听音、直接托盘、多屏及特殊 DPI、长驻与重新性能采样。已有性能数值为 0.1.1 历史，见 [PERFORMANCE](PERFORMANCE.md)，不能据此宣称 0.1.3 达标。

可集中检查：启动最终包 → 在团团周围展开菜单 → 新建并保存备忘 → 待办关联明确时间提醒 → 到期、稍后、确认 → 正常退出并重启核对；同时查看新控件的悬停、下拉、日期/时间选择和确认弹卡。仅用户明确接受后才能将模块 A 标记 PASS。

## 0.1.2 历史包

旧菜单修复包保留供追溯：ZIP SHA-256 `D028B15302BCA47374CB11D588C2ED159FC196BBCEE017E1EBB411ABCB465AD6`，应用 DLL SHA-256 `4D6CB4D809E6E7A57C406D180C241A54B72A0180A168F107D019FB6FDF6842D4`。对应 59 项测试和菜单实拍保留在 [TESTING](TESTING.md) 与 [STATUS](STATUS.md)，不作为本版全部实机证据。
