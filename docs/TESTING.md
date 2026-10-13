# Tuantuan 验证记录

阅读口径：按各节版本区分证据；历史段落中的“本轮/最终”只指该节对应版本。公共 visual/offscreen 文件会随最新回归更新，不作为旧版本的冻结画面。项目全局完成度见 [项目进度报告](PROJECT_PROGRESS.md)。

## 银龙动作扩展 V2（2026-10-09）

Release编译通过，无编译警告或错误；[94/94相关回归通过](../artifacts/silver-dragon-v2/test-results/silver-dragon-v2.trx)，0失败、0跳过。本轮验证范围为银龙、点击交互、形象目录、动画播放器与皮肤设置，未重复全量业务回归。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SilverDragon|FullyQualifiedName~PetInteractionTests|FullyQualifiedName~PetAppearance|FullyQualifiedName~PetAnimator|FullyQualifiedName~SkinSettings" --logger "trx;LogFileName=silver-dragon-v2.trx" --results-directory artifacts/silver-dragon-v2/test-results
```

验证了24种状态及全部PNG加载、90秒待机时序、独立眨眼、显式形象切换与资源故障回退。真实隐藏银龙实例使用完整清单，确定性选择全部17个单击候选并验证相邻去重、实际播放状态/首帧、优先级与2秒截止；入口保留原双击/拖动/可见性门控，未模拟真实鼠标。新增多帧动作总时长1.40–1.86秒，均在单击2秒期限内。

[两页姿态总览之一](../artifacts/silver-dragon-previews/contact-sheet.png)、[第二页](../artifacts/silver-dragon-previews/contact-sheet-02.png)及六组motion预览按清单帧序输出；坐下与跳跃的代表帧选择另有回归。检查[浅色](../artifacts/silver-dragon-previews/pet-light.png)/[深色](../artifacts/silver-dragon-previews/pet-dark.png)背景下140/200 DIP真实PetWindow离屏布局，以及160/180px动作图。没有打开日常桌面窗口、改动真实数据或进行长期动画流畅度验收；当前是低帧数姿态动画。

最初Debug构建因正在运行的Tuantuan/Visual Studio占用输出文件而失败，改用Release输出完成验证，未结束用户进程。首次资源检查为92通过/1失败（[记录](../artifacts/silver-dragon-v2/test-results/silver-dragon-v2-initial.trx)）：3张图的左下角仅有1/255 alpha量化残留；角点检查现明确限定0或1，其余真实透明与可见内容检查保留，不修改原图。全部尺寸、alpha及哈希见[素材记录](../artifacts/silver-dragon-v2/asset-validation.json)。

[独立V2形象包](../artifacts/SilverDragon-appearance-v2.zip)为44,624,571字节，含29张使用中的PNG、清单和NOTICE共31个文件。源码保留旧sleep.png及V1包；未重打完整应用便携包。旧程序导入素材后可以预览新状态，扩大的单击池需重新编译源码使用。

## 银龙初版验证（2026-10-08）

Release编译0警告、0错误；[65/65形象、动画与皮肤相关测试通过](../artifacts/test-results/silver-dragon/silver-dragon-targeted.trx)，0失败、0跳过。本轮未重复全量业务回归。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~SilverDragon|FullyQualifiedName~PetAppearance|FullyQualifiedName~PetAnimator|FullyQualifiedName~SkinSettingsTests|FullyQualifiedName~BuiltInAppearanceLayout" --logger "trx;LogFileName=silver-dragon-targeted.trx" --results-directory artifacts/test-results/silver-dragon
```

校验银龙内置注册顺序、全部声明帧可读、真实alpha、60秒待机与140毫秒眨眼时序、原形象选择保持、显式切换与重开、损坏或缺失资源回退。9张原图均为1254×1254 RGBA，alpha范围0–255，尺寸、可见边界与SHA-256记录见[素材校验](../artifacts/silver-dragon-masters/asset-validation.json)。

已检查[九种姿态](../artifacts/silver-dragon-previews/contact-sheet.png)、[浅色140/200 DIP](../artifacts/silver-dragon-previews/pet-light.png)、[深色140/200 DIP](../artifacts/silver-dragon-previews/pet-dark.png)。实际PetWindow保持Stretch.Uniform并使用现有384像素显示缓存，未改写源图。预览均为离屏渲染，没有显示用户桌面窗口或改动日常设置；生成的是姿态图和轻眨眼，不宣称连续走跑、飞行或实机长期动画验收。

另已生成[独立形象包](../artifacts/SilverDragon-appearance-v1.zip)，可解压后导入manifest；没有重打完整应用便携包。

## 早前源码：分组侧栏背景区分（2026-10-08）

分组树增加独立圆角底色与右侧分隔线：浅色为灰蓝色，深色为更深的炭灰色；分组标题提高对比度。完整与简洁视图共用动态主题资源。Release编译通过，[67/67相关布局和主题回归通过](../artifacts/test-results/group-sidebar-contrast/group-sidebar-contrast.trx)。已检查浅深预览，文字、分组展开和右侧列表无明显遮挡；未进行真实桌面操作或重新打包。

## 早前源码：左侧多级分组树（2026-10-08）

Release编译0警告、0错误；[全量1082/1082通过](../artifacts/test-results/group-tree/group-tree-full.trx)，0失败、0跳过；[针对性156/156通过](../artifacts/test-results/group-tree/group-tree-targeted-verified.trx)。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=group-tree-full.trx" --results-directory artifacts/test-results/group-tree
```

完整备忘／待办改为默认520、最小460 DIP宽度，左侧140 DIP分组树常驻，右侧显示列表或编辑器；简洁视图使用420／最小380 DIP及112 DIP侧栏。验证左右区域独立、浅深主题、最小尺寸、编辑时侧栏可用、导航前保存、失败保留正文／草稿并恢复原节点，以及父组包含子孙内容和结构改变后的筛选刷新。

树控件覆盖初始化静默、展开／收起与选择保持、选择深层节点展开祖先、级联目标可选择父组自身和子组、子分组编辑器传递父节点。v5迁移覆盖非空v4分组和记录归属原样保留、重建父表失败完整回滚、同连接外键恢复、旧备份只读、兄弟节点重名、防循环与整棵子树删除后保留内容／状态／提醒。迁移失败测试先在同一连接检查外键恢复，再关闭连接做字节级回滚比较，避免Windows文件共享冲突。

已检查[待办左侧树](../artifacts/todo-group-previews/light-normal.png)、[备忘深色树](../artifacts/note-group-previews/notes-groups-dark-minimum.png)和简洁视图预览。全部为离屏样例；没有操作日常数据或真实桌面，未更新便携包。

## 早前源码：待办进行中与备忘／待办独立分组（2026-10-08）

Release编译0警告、0错误；[全量1055/1055通过](../artifacts/test-results/groups-status/groups-status-full.trx)，0失败、0跳过；[针对性188/188通过](../artifacts/test-results/groups-status/groups-status-targeted-verified.trx)。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=groups-status-full.trx" --results-directory artifacts/test-results/groups-status
```

状态覆盖未开始／进行中／已完成转换、持久化、筛选与庆祝时机、完成时提醒事务取消、回退状态不复活提醒、旧草稿保持最新状态。分组覆盖两类独立命名、Unicode大小写重名校验、创建／重命名／删除／移动、错误事务回滚、删除分组内容回未分组、筛选与搜索／状态交集、新建继承及失效草稿归组、AI新建默认未分组。

数据库v4回归包含v1/v2/v3逐级升级、单份升级前备份、各步骤失败整体回滚、旧备份只读与恢复前备份、未来／伪造版本拒绝。测试均使用隔离临时库，没有打开或迁移用户日常数据。

分组栏初次布局检查发现150% DPI下管理按钮超出父控件1个物理像素，修复为内容拉伸和右侧1 DIP留白；保留严格边界断言。已检查 [待办分组和状态](../artifacts/todo-group-previews/light-normal.png)、[备忘分组最小深色](../artifacts/note-group-previews/notes-groups-dark-minimum.png)及简洁视图预览；未进行真实桌面交互、真实AI调用或重新打包。

## 早前源码：水位圆球放大（2026-10-08）

圆球直径从42增至52 DIP，百分比文字等比例放大；悬浮窗宽度从224增至234 DIP，文字区宽度、66 DIP高度和侧边居中锚点保持。Release编译通过，[33/33 UI与定位回归通过](../artifacts/test-results/ai-orb-larger/ai-orb-larger.trx)。已检查更新后的[浅色预览](../artifacts/ai-usage-previews/light-orb-beside-pet.png)和深色预览，无明显裁切或重叠；未操作真实桌面或重新打包。

## 早前源码：侧边居中与水位消耗百分比（2026-10-08）

Release 编译通过，[最终80/80相关回归通过](../artifacts/test-results/ai-water-orb/ai-water-orb-verified.trx)，0失败、0跳过。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~AiUsage|FullyQualifiedName~FeatureDisplayTests" --logger "trx;LogFileName=ai-water-orb-verified.trx" --results-directory artifacts/test-results/ai-water-orb
```

圆球与文字的中心改为跟随桌宠高度50%的中点。球内增加按本次扣减计算的消耗百分比和水位，保留静态波纹，无额外动画计时器。验证0%、25%、50%、100%、极小比例与未知状态的文字／绘制，严格核对圆外透明及各水位实际填充；首次像素断言发现WPF渐变中心alpha存在254/255的一级量化差，修正为该窄容差，外部透明和填充比较保持原严格断言。

金额比例仅在当前查询成功、单一币种、分母大于零时计算；覆盖首次正余额0%、充值占比下降、负余额满水位、零分母／多币种／失败查询未知，以及原连接切换隔离。公式和共用账户口径显示于圆球提示。

已查看 [浅色居中水位球](../artifacts/ai-usage-previews/light-orb-beside-pet.png) 和 [深色预览](../artifacts/ai-usage-previews/dark-orb-beside-pet.png)。预览使用32%示例数据，为离屏组合图；未查询真实账户、操作用户桌面或重新打包。

## 早前源码：小圆球＋文字与悬浮位置上移（2026-10-08）

Release 编译通过，[24/24 UI 与定位回归通过](../artifacts/test-results/ai-orb-display/ai-orb-display.trx)，0 失败、0 跳过。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~AiUsageWindowTests|FullyQualifiedName~AiUsagePlacementTests" --logger "trx;LogFileName=ai-orb-display.trx" --results-directory artifacts/test-results/ai-orb-display
```

流量模式改为224×66 DIP的圆球加文字，圆球直径42 DIP，整体外部透明；三行数值保留完整悬停文本。Flow 定位从底部对齐改为窗口中心跟随桌宠高度28%的上部锚点，左右空间不足继续上下避让；普通卡片保持原定位。回归包含圆球菜单、模式切换、主题、长文本，以及左右／上下退让、顶部边界、负坐标、100／125／150／200% DPI与空间不足隐藏。

已检查使用当前团团素材与实际控件组成的 [浅色位置预览](../artifacts/ai-usage-previews/light-orb-beside-pet.png) 和 [深色预览](../artifacts/ai-usage-previews/dark-orb-beside-pet.png)。它们是离屏组合示意，非桌面截图。本轮未调用真实账户、操作用户窗口或重新打包。

## 早前源码：AI 消耗整窗外观切换（2026-10-08）

Release 编译通过，[最终相关回归 113/113 通过](../artifacts/test-results/ai-traffic-display/ai-traffic-display-verified.trx)，0 失败、0 跳过。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~AiUsage|FullyQualifiedName~FeatureDisplay|FullyQualifiedName~Hotkey" --logger "trx;LogFileName=ai-traffic-display-verified.trx" --results-directory artifacts/test-results/ai-traffic-display
```

普通卡片保留188×128 DIP，流量模式改为174×78 DIP的整窗紧凑统计条，移除进度条、百分比和额度比例模型。验证两种外观尺寸／内容切换、同一数值保持、持久化失败不改变界面、长数值／微小金额／多币种和不可用状态、悬浮窗菜单动作以及已有显隐／快捷键设置兼容。最终构建包含自身 SizeChanged 后重新定位的补充，防止延迟调整原生窗口尺寸后仍沿用旧边界。

已检查 [浅色两种样式对照](../artifacts/ai-usage-previews/light-comparison.png) 和 [深色对照](../artifacts/ai-usage-previews/dark-comparison.png)。均为离屏渲染；没有显示实际窗口、查询真实账户、占用全局快捷键或更新便携包。本轮未重复执行全量951项，上一节全量证据属于此前实现。

## 早前源码：简洁视图、全局快捷键与 AI 流量显示（2026-10-08）

Release 编译通过；[全量隔离回归 951/951 通过](../artifacts/test-results/compact-shortcuts/compact-shortcuts-full.trx)，0 失败、0 跳过；[针对性回归 226/226 通过](../artifacts/test-results/compact-shortcuts/compact-shortcuts-targeted-verified.trx)。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=compact-shortcuts-full.trx" --results-directory artifacts/test-results/compact-shortcuts
```

覆盖快捷键组合校验、重复检测、模拟系统占用、事务回滚、启动部分注册、录入暂停／恢复、禁止重复触发标记、旧配置消息过滤；设置页明确保存／撤销／恢复默认、当前值重试注册、七页最小布局及旧设置兼容。首次针对性运行发现测试夹具将 Ctrl+Alt 修饰位误写为6，已按 Windows MOD_ALT=1、MOD_CONTROL=2 修正为3；生产映射未改。失败记录保留在同目录，以上链接指向修正后的结果。

简洁列表覆盖真实隔离数据、待办完成与关联提醒取消、删除后旧控件不复活记录、提醒只读不确认、更新与关闭退订；完整待办／提醒重新激活时刷新隐藏期间变化的列表，同时保持未保存编辑草稿。路由验证快捷键强制简洁、菜单沿用偏好、业务入口可明确打开完整提醒页面。

AI 卡片覆盖持久化回调失败不提前改变界面、主动收起不被临时菜单展开、多币种进度独立计算、充值／零余额／负余额／未知余额状态、极小金额与百分比精度，以及六入口轮盘不互相覆盖。已检查 [快捷键设置](../artifacts/hotkey-previews/hotkeys-light-440.png)、[AI 流量模式](../artifacts/ai-usage-previews/dark-flow-multiple.png)、[轮盘](visual/offscreen/06-radial-layout.png)，并逐张检查 [简洁视图目录](../artifacts/compact-feature-previews/) 中三功能×两主题×常规／最小尺寸的12张图。

新增键盘测试使用模拟注册器，未占用真实全局快捷键或发送按键；UI 预览不显示真实窗口。全量中的既有原生窗口测试沿用桌外自有窗口策略。未读取日常数据、查询真实 AI 账户或重新打包；实际全局按键、窗口焦点与多屏体验仍需实机验证。

## 早前源码：团团旁的 AI 消耗与余额（2026-10-08）

Release 编译通过；[全量隔离回归 863/863 通过](../artifacts/test-results/ai-usage/ai-usage-full.trx)，0 失败、0 跳过。先行 [147/147 针对性验证](../artifacts/test-results/ai-usage/ai-usage-targeted.trx) 后补充了真实客户端事件到监控器的模拟接线和微小扣减不舍入为零测试，已包含在最终全量结果。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=ai-usage-full.trx" --results-directory artifacts/test-results/ai-usage
```

验证覆盖：流式 Token 用量的最终累计值、重复块、缺失和无效元数据、取消／断流／HTTP 失败；余额固定官方地址、认证与禁止重定向、取消、响应上限、无效格式及多币种；切换账户的旧响应隔离、并发刷新合并、关闭后停止更新、余额失败不冒充最新值、充值不抵销已有扣减与微小金额精度。全部 HTTP 使用模拟处理器，未调用真实账户或发送付费生成请求。

卡片以离屏方式验证右／左／上／下侧避让、负坐标／DPI、无空间隐藏、主题、生命周期和置顶同步；没有创建真实桌宠窗口或操作用户桌面。已查看 [浅色金额](../artifacts/ai-usage-previews/light-amounts.png) 与 [深色长状态](../artifacts/ai-usage-previews/dark-long-status.png)。全量中的既有原生窗口测试沿用桌外自有窗口策略。真实余额响应、桌面跟随及多屏实机体验尚待验收；未重打便携包。

## 早前源码：全部内容卡片拖动缩放（2026-10-08）

Release 编译通过；[最终全量回归 771/771 通过](../artifacts/test-results/card-resize/card-resize-full-verified.trx)，0 失败、0 跳过。共享缩放、弹窗和原生命中回归 [31/31 通过](../artifacts/test-results/card-resize/card-resize-verified.trx)，页签与内容布局修复后 [51/51 通过](../artifacts/test-results/card-resize/card-resize-layout-verified.trx)。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=card-resize-full-verified.trx" --results-directory artifacts/test-results/card-resize
```

九类功能／设置卡片及确认／消息框、提醒／欢迎通知统一接入四边 8 DIP、四角 20 DIP 的缩放命中区，右下角有可见手柄。自动定高弹窗在首次用户拉伸后改为手动尺寸，正文解除初始高度上限；通知继续不抢焦点，调整大小不触发确认或提醒回调。紧凑卡片收起角色装饰并释放底部留白，放大恢复；编辑状态始终让出正文空间。聊天输入区随高度调整，设置最低 360×320 下保持六个分类单行可用，其余内容窗口按实际表单保留必要下限。

覆盖八方向命中、角优先、中央控件不被遮挡、首次拉伸状态、11 类窗口接入、装饰收起／恢复，以及最小与放大后的正文、输入区、滚动区域和操作栏边界。原生命中测试仅使用不激活、无任务栏、按物理像素定位在虚拟桌面之外的自有测试窗口，分别验证透明和非透明窗口的 `WM_NCHITTEST` 返回值；测试结束关闭，不移动鼠标或操作用户窗口。页签曾在 150% DPI 下出现约一物理像素重叠，已通过收紧横向间距让最小宽度仍容纳全部分类，保留严格的二维不重叠断言。

已检查 [聊天最小](../artifacts/card-resize-previews/chat-minimum.png)／[放大](../artifacts/card-resize-previews/chat-expanded.png)、[设置最小](../artifacts/card-resize-previews/settings-5-minimum.png)、[备忘编辑最小](../artifacts/card-resize-previews/notes-editor-minimum.png)、[提醒通知最小](../artifacts/card-resize-previews/notification-minimum.png)／[放大](../artifacts/card-resize-previews/notification-expanded.png)、[确认框最小](../artifacts/card-resize-previews/confirmation-minimum.png)等离屏图。未用真实鼠标进行桌面拖动验收，未重新发布运行包。

## 早前源码：待办到期时间（2026-10-08）

Release 编译通过；[全量隔离回归 758/758 通过](../artifacts/test-results/todo-time/todo-time-full.trx)，0 失败、0 跳过；[待办时间 UI 14/14 通过](../artifacts/test-results/todo-time/todo-time-ui-verified.trx)。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=todo-time-full.trx" --results-directory artifacts/test-results/todo-time
```

待办新增可空 `DueTime`，保存为本地时、分、秒；时间需有日期，空时间仍表示仅日期。回归覆盖午夜、秒数、修改与清空、清除日期联动、时间输入控件的启用/禁用、旧日期待办、旧扁平草稿、未完成时间输入的原文草稿恢复、列表显示、重启恢复和显式提醒预填。禁用状态在控件完成离屏模板布局后同时核对时间控件、文本框和时钟按钮；没有通过显示窗口或发送真实输入验收。

数据库结构由 v1 升级至 v2，新增可空 `Todos.DueTime`。已有库先保留 `backups/before-migration-*.db`，再事务升级；恢复旧备份先在临时副本中升级，源备份不修改。隔离测试验证迁移保留旧记录、升级失败及未来版本不覆盖当前库、旧备份恢复和恢复前备份可用。旧程序不支持升级后的 v2 格式，升级前副本可用于旧版恢复。测试未读取或迁移用户日常数据库。

已检查 [浅色编辑](../artifacts/todo-time-previews/editor-light.png) 与 [深色最小窗口](../artifacts/todo-time-previews/editor-dark-minimum.png) 离屏图；日期与时间可滚动显示，保存操作固定可见。没有播放声音、创建真实提醒、重新发布运行包或进行实机交互验收。

## 早前源码：内置蓝色大肥鱼（2026-10-08）

Release 编译通过；[全量隔离回归 730/730 通过](../artifacts/test-results/skins/blue-fat-fish-full.trx)，0 失败、0 跳过。相关回归先行执行 [94/94 通过](../artifacts/test-results/skins/blue-fat-fish-targeted.trx)。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=blue-fat-fish-full.trx" --results-directory artifacts/test-results/skins
```

新增验证覆盖内置目录无需导入即出现、21 个状态可加载、所有帧通过资源校验、桌宠和卡片切换、配置跨实例恢复、原团团恢复，以及缺清单、坏清单、缺帧、损坏 PNG、越界帧五类故障下保留默认团团。浅色与深色隐藏 UI 测试通过真实选择框及应用按钮验证形象同步、系统模式和备忘正文保留，所有窗口句柄为 0。

已检查 [浅色设置](../artifacts/blue-fat-fish-previews/settings-light.png)、[深色设置](../artifacts/blue-fat-fish-previews/settings-dark.png)、[备忘卡片](../artifacts/blue-fat-fish-previews/card-light.png) 与 [桌宠](../artifacts/blue-fat-fish-previews/pet.png) 的离屏预览。构建输出确认包含 81 张 PNG、动作清单、完整 LICENSE、ASSET_LICENSE.md 和 NOTICE.txt；来源固定提交、图集哈希及拆帧记录见 [素材说明](ASSETS.md)。测试没有显示真实窗口、更改用户日常设置或访问真实聊天服务；未重新发布便携包，真实桌面动作效果仍待用户体验。

## 早前源码：浅色、深色与跟随系统（2026-10-08）

Release 构建 **0 警告 / 0 错误**；[全量隔离回归 721/721 通过](../artifacts/test-results/skins/theme-modes-full.trx)，0 失败、0 跳过。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=theme-modes-full.trx" --results-directory artifacts/test-results/skins
```

系统皮肤选项改为浅色、深色、跟随系统。新增测试覆盖旧配色迁移、跟随模式浅色→深色→浅色变化、保留 system 选择、固定模式不被系统偏好覆盖、同一偏好不重建主题、新窗口继承当前实际配色，以及轮盘恢复浅色原色。系统偏好通过参数注入，未更改本机 Windows 设置。程序使用 [SystemEvents.UserPreferenceChanged](https://learn.microsoft.com/en-us/dotnet/api/microsoft.win32.systemevents.userpreferencechanged) 监听偏好变化并在 UI 线程更新，退出时解除订阅。

已检查 [浅色](../artifacts/skin-previews/skins-light.png)、[深色](../artifacts/skin-previews/skins-dark.png)、[跟随系统深色最小窗口](../artifacts/skin-previews/skins-system-dark-minimum.png) 以及包含隔离样例的 [聊天](../artifacts/skin-previews/dark-chat.png)、[备忘](../artifacts/skin-previews/dark-notes.png)、[待办](../artifacts/skin-previews/dark-todos.png)、[提醒](../artifacts/skin-previews/dark-reminders.png)、[翻译](../artifacts/skin-previews/dark-translation.png) 离屏图。测试核对正文、辅助文字、完成状态与面板的动态资源绑定，以及最小窗口布局；没有显示真实窗口、操作日常数据、播放声音或重新发布便携包。真实 Windows 主题切换仍待实机体验。

## 早前源码：系统皮肤与团团形象（2026-10-08）

Release 编译通过，最终测试构建未报告警告；[全量隔离回归 707/707 通过](../artifacts/test-results/skins/skins-full.trx)，0 失败、0 跳过。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=skins-full.trx" --results-directory artifacts/test-results/skins
```

新增验证覆盖两类皮肤分别应用、候选预览不保存、保存失败保留设置与反馈、已有及新窗口换色、经典原色恢复、轮盘跟随配色、公共控件样式兜底、PNG 与动作包独立复制、无效路径和损坏图片拒绝、缺失形象启动回退、旧 JSON 默认值、数据库跨实例恢复，以及卡片更换形象时保留编辑器与草稿。

三套主题均检查 440×480 最小设置窗口：六个页签可见且不重叠，内容不横向溢出，应用按钮可滚动进入视口。已查看正常尺寸和最小尺寸的离屏预览，例如 [樱花](../artifacts/skin-previews/skins-sakura.png) 和 [森林最小窗口](../artifacts/skin-previews/skins-forest-minimum.png)。这些测试使用隔离数据、隐藏 WPF 控件和离屏渲染；没有操作用户日常数据、显示真实窗口或重新发布便携包，实机切换效果仍待用户体验。

## 早前源码：设置分类 Tab（2026-10-08）

Release 构建 **0 警告 / 0 错误**；[75/75 设置与相关回归通过](testing/settings-tabs-verified.trx)，0 失败、0 跳过。新增隐藏 WPF 用例覆盖四页分类、切页无保存/播放/导航副作用、预览选项保留、AI/语音入口独立、滑块和开关即时保存且不覆盖其他值、最小尺寸 Tab 头/内容容器/滚动区域边界。自启、备份/恢复沿用原回调，测试不点击真实注册表或文件对话框操作。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~SettingsWindowTests|FullyQualifiedName~CardToastTests|FullyQualifiedName~VisualLayoutTests|FullyQualifiedName~AiWindowTests" --logger "trx;LogFileName=settings-tabs-verified.trx" --results-directory docs/testing
```

初版基础回归 [75/75 通过](testing/settings-tabs.trx)，但视觉检查发现 TabItem 的内容居中和选中字重继承影响整页。补充内容应铺满/顶部对齐及普通标签字重断言后，[精准用例确认失败](testing/settings-tabs-alignment-repro.trx)；将 TabItem 内容对齐设为 Stretch，标题独立居中并仅加粗标题后最终通过。另保留一次无匹配用例的筛选记录 `settings-tabs-alignment-before.trx`，未计为通过证据。

已查看默认及最小尺寸的[桌宠](visual/offscreen/28-settings.png)、[声音](visual/offscreen/33-settings-sound.png)、[AI 与语音](visual/offscreen/34-settings-ai.png)、[系统](visual/offscreen/30-settings-bottom.png)页。使用隔离数据和离屏渲染，没有显示真实窗口、写日常设置、修改启动项、恢复备份或播放声音；未重新打包。

## 顶部成功提示（上一轮）

宽度后续调整：提示按文字、图标和内边距自动定宽，长文本只受窗口可用宽度限制；内容或窗口尺寸改变后重新居中。[11/11 相关布局与提示回归通过](testing/success-toast-autowidth-verified.trx)，覆盖短→长→短、换行、窗口缩放和连接成功提示，构建 0 警告 / 0 错误。命令筛选为 `FullyQualifiedName~CardToastTests|FullyQualifiedName~VisualLayoutTests.CardContents|FullyQualifiedName~AiWindowTests.AiSettingsWindow_ConnectionSucceeds`，其余参数同下。首次[10 通过 / 1 失败](testing/success-toast-autowidth.trx)定位为隐藏 Window 父级未执行连续内容重排；改用与离屏截图一致的独立 Border 容器测量后通过，宽度/高度/居中断言均保留。

Release 构建 **0 警告 / 0 错误**；[166/166 相关回归通过](testing/success-toast-verified.trx)，0 失败、0 跳过。覆盖公共顶部浮层的正文零占位、连续消息复用、2.5 秒自动隐藏与重新计时、保持焦点、窗口关闭清理、错误/未保存状态优先，以及复制成功保留尚未保存或保存错误。AI 连接成功、设置保存、工具页操作和原有草稿/语音/布局回归均通过。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~CardToastTests|FullyQualifiedName~VisualLayoutTests|FullyQualifiedName~DraftLifecycleTests|FullyQualifiedName~AiWindowTests|FullyQualifiedName~AiActionWindowTests|FullyQualifiedName~AiActionChatTests|FullyQualifiedName~SpeechWindowTests|FullyQualifiedName~AutoSpeechWindowTests|FullyQualifiedName~SpeechSettingsWindowTests|FullyQualifiedName~SpeechProviderTests|FullyQualifiedName~CloudSpeechProfilesTests|FullyQualifiedName~DialogTests" --logger "trx;LogFileName=success-toast-verified.trx" --results-directory docs/testing
```

首次[165 通过 / 1 失败](testing/success-toast.trx)为“空白备忘已丢弃”仍匹配旧文案的断言；改为明确验证成功浮层与新文案，同时保留不写业务记录、撤销目标不变等断言后重跑通过。没有删除失败用例。

已查看 [AI 连接成功默认尺寸](visual/offscreen/31-ai-settings-success.png)和[最小尺寸](visual/offscreen/32-ai-settings-success-minimum.png)：提示覆于正文顶部，底部不再为成功字符串预留空间。真实窗口入场动画为 160ms，系统禁用界面动效时直接显示；离屏测试直接呈现终态，没有显示真实窗口或声称已完成动态观感验收。所有测试使用隔离数据库、模拟 HTTP 和隐藏 WPF，不调用真实服务、不发声、不抢焦点或改日常设置。

## 页面提示精简（上一轮）

Release 构建 **0 警告 / 0 错误**；[167/167 页面与交互回归通过](testing/compact-page-hints.trx)，0 失败、0 跳过。覆盖备忘/待办/提醒草稿、关联提醒从无到有时的显示、聊天/翻译、候选编辑、语音开关与设置切换、错误可见性、对话框、时间选择和离屏布局。未改 HTTP 合成协议、数据规则、提醒调度或设置持久化逻辑，未重跑不受影响的客户端协议测试。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~VisualLayoutTests|FullyQualifiedName~DraftLifecycleTests|FullyQualifiedName~AiWindowTests|FullyQualifiedName~AiActionWindowTests|FullyQualifiedName~AiActionChatTests|FullyQualifiedName~SpeechWindowTests|FullyQualifiedName~AutoSpeechWindowTests|FullyQualifiedName~SpeechSettingsWindowTests|FullyQualifiedName~SpeechProviderTests|FullyQualifiedName~CloudSpeechProfilesTests|FullyQualifiedName~DialogTests|FullyQualifiedName~TimePickerTests" --logger "trx;LogFileName=compact-page-hints.trx" --results-directory docs/testing
```

补充通用设置底部截图后，使用 `FullyQualifiedName~VisualLayoutTests.CardContents` 筛选重新构建并执行[1/1 离屏布局验证](testing/compact-page-hints-layout.trx)。已查看备忘、待办、提醒、聊天、翻译、AI 设置、Windows/豆包语音设置、通用设置上部/下部及最小尺寸图；语音错误仍清晰可见。截图使用隔离样例数据，窗口未 Show，句柄为零；未对用户桌面发输入、播放声音、写启动项或调用真实 AI。

说明改为悬停提示，正常系统音色不再显示使用说明，缺失/枚举失败仍展示；字段名保留，范围和例子移到 Tooltip。现有语音与草稿用例补充显示/隐藏断言，没有为每条静态文案新增镜像测试。未重新打包。

## Windows 默认本地朗读（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~Speech|FullyQualifiedName~AiWindowTests|FullyQualifiedName~AiActionChatTests|FullyQualifiedName~VisualLayoutTests.CardContents" --logger "trx;LogFileName=windows-local-speech-verified.trx" --results-directory docs/testing
```

Release 构建 **0 警告 / 0 错误**；[361/361 相关测试通过](testing/windows-local-speech-verified.trx)，0 失败、0 跳过。覆盖 Windows 新默认与旧枚举编号、缺省 Provider 的旧云端字段保留、显式 AI 服务选择保留、系统音色选择/缺失/刷新、独立整数语速、STA 线程资源归属、纯文字合成、UTF-16 与 PCM 边界、取消和超时、无音色时不回退云端。路由测试给出不可解密的云端 Key、无效云端地址及不适用的 AI 语速，确认默认 Windows 成功/失败路径均不调用 HTTP。既有云端、本地 AI、自动朗读、聊天创建事项及窗口回归一并通过。

首轮 [359 项中 1 项失败](testing/windows-local-speech.trx)，后续 [361 项中 3 项失败](testing/windows-local-speech-final.trx)，均保留。定位到离屏布局脱离 Window 后未继承 DPI 取整设置，产生控件 257.333 DIP / 视口 257 DIP 的差异，以及测试直接加载尚未密封的音色模板。修复为继承窗口布局取整、用实际视口坐标检查（容差仍 0.1）、密封模板；同时限制表单宽度，长音色名称收起省略、悬停显示全文、下拉换行。精准布局 4/4 通过后执行上述最终回归，没有删除或放宽边界断言。

此外使用 [静默检查程序](../artifacts/windows-speech-smoke/Program.cs) 调用正式编译的 WindowsSpeechClient：只在内存合成，不打开输出设备、不联网、不读取日常数据库。运行 `dotnet run --project artifacts/windows-speech-smoke/WindowsSpeechSmoke.csproj -c Release --no-restore -p:UseSharedCompilation=false`，[结果](testing/windows-speech-smoke.json)显示本机 Huihui 中文、Zira 英文可用，生成 246258 字节的 22050 Hz / 16 位单声道 WAV，存在非零样本，并成功取消长文本合成。此证据确认本机原生 COM 边界可用，不代表人耳音质或所有系统音色均验收。

已查看默认和最小尺寸 [Windows 语音设置](visual/offscreen/15-speech-settings.png) / [最小设置](visual/offscreen/16-speech-settings-minimum.png)及聊天状态。测试在沙箱外运行，使用隔离数据库和无声替身；本轮未新增 NuGet、安装语音包、修改用户已保存的豆包选择、实际播放声音或重新打包。

## 七家云端语音适配与豆包接入（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~Speech|FullyQualifiedName~AiWindowTests|FullyQualifiedName~AiActionChatTests|FullyQualifiedName~VisualLayoutTests.CardContents" --logger "trx;LogFileName=cloud-tts-providers.trx" --results-directory docs/testing
```

Release 构建 **0 警告 / 0 错误**；[327/327 相关测试通过](testing/cloud-tts-providers.trx)，0 失败、0 跳过。新增豆包新版 Key/资源 ID/JSON 音频分片、MiniMax 国内同步 hex MP3、百炼区域/受限 OSS 下载与无鉴权转发、腾讯 TC3 签名/Base64 WAV、ElevenLabs 模型语速差异/Voice ID 路径、Cartesia 固定版本/语言/MP3，以及硅基流动独立凭据路由。覆盖业务错误脱敏、断流/截断/超长、取消/超时、分段不拆代理对、WAV 格式一致与总大小上限；七家配置切换和保存、旧四种模式兼容、自动朗读及聊天创建事项回归继续通过。

增加七家设置的默认/最小尺寸离屏图后，复跑 [36/36 设置与布局测试](testing/cloud-tts-layout.trx)，筛选为 `FullyQualifiedName~CloudSpeechProfilesTests|FullyQualifiedName~SpeechSettingsWindowTests|FullyQualifiedName~VisualLayoutTests.CardContents`，日志名 `cloud-tts-layout.trx`。已查看 [豆包](visual/offscreen/21-speech-doubao.png)、[最小豆包](visual/offscreen/minimum-21-speech-doubao.png)、[MiniMax](visual/offscreen/22-speech-minimax.png)、[百炼](visual/offscreen/23-speech-aliyun.png)、[腾讯](visual/offscreen/24-speech-tencent.png)、[ElevenLabs](visual/offscreen/25-speech-elevenlabs.png)、[Cartesia](visual/offscreen/26-speech-cartesia.png) 和[硅基流动](visual/offscreen/27-speech-siliconflow.png)，长表单滚动、底部操作固定。

所有验证使用模拟 HTTP、隔离数据库、隐藏 WPF 与无声播放器，沿用已验证的沙箱外运行方式。腾讯固定签名向量另用 Python hashlib/hmac 离线计算，未调用腾讯服务。没有注册账号、开通产品、充值、读取用户实际 Key、真实合成或打包；真实账号权限、模型/音色可用性、网络与音质仍需用户填写凭据后测试。豆包开通说明见 [DOUBAO_SPEECH](DOUBAO_SPEECH.md)，各家配置见 [RUNNING](RUNNING.md)。

## 自动朗读与 Azure / Kokoro / CosyVoice（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --filter "FullyQualifiedName~Speech|FullyQualifiedName~AiWindowTests|FullyQualifiedName~AiActionChatTests|FullyQualifiedName~VisualLayoutTests.CardContents" --logger "trx;LogFileName=speech-providers-autoplay.trx" --results-directory docs/testing
```

Release 构建 **0 警告 / 0 错误**；[192/192 相关测试通过](testing/speech-providers-autoplay.trx)，0 失败、0 跳过。覆盖 Azure 区域认证与 SSML 转义/语速/MP3、Kokoro 本机 OpenAI 兼容请求且不携带云端密钥、CosyVoice 官方 SFT/Zero-shot 表单和参考 WAV 限制、原始 PCM 到 WAV 封装与播放器扩展名；错误、长度、取消、超时、文件清理及设置迁移/各模式隔离。自动朗读覆盖两个独立开关、保存恢复、完整结果触发一次、旧历史不补播、失败/取消不播放、语音生成不锁文字界面，以及关开关/新请求/关闭取消自动播放而保留手动朗读。

模拟 HTTP、随机临时库和无声播放器测试均使用此前已验证的沙箱外执行方式，不调用真实服务。已查看 [Azure](visual/offscreen/18-speech-azure.png)、[Kokoro](visual/offscreen/19-speech-kokoro.png)、[CosyVoice](visual/offscreen/20-speech-cosyvoice.png) 及最小尺寸离屏图，未打开真实窗口。开发中一次子任务 Debug 测试构建受正在运行的 Debug EXE 占用而失败，另一次独立输出测试被主动停止，均未计入通过结果；最终证据为上述统一 Release 运行。

本轮没有注册账户、申请 Key、安装 Python/Docker/模型、启动本地服务、实际发声或打包。Azure 的真实资源匹配、额度、音色，Kokoro/CosyVoice 实际部署及性能/音质仍待用户配置后验证。具体配置见 [RUNNING](RUNNING.md)，本地部署见 [LOCAL_SPEECH](LOCAL_SPEECH.md)。

## 聊天直接添加事项（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~AiAction|FullyQualifiedName~AiToolCallTests|FullyQualifiedName~AiClientTests|FullyQualifiedName~AiWindowTests|FullyQualifiedName~SpeechWindowTests|FullyQualifiedName~VisualLayoutTests.CardContents" --logger "trx;LogFileName=direct-chat-actions.trx" --results-directory docs/testing
```

Release 构建 **0 警告 / 0 错误**；[212/212 相关测试通过](testing/direct-chat-actions.trx)，0 失败、0 跳过。聊天创建集成测试改为验证三类直接添加、没有确认/导航按钮或额外窗口；旧 Pending/Cancelled 重开不写业务记录、收据恢复、成功项删除后不复建；SQLite 触发器模拟部分事项失败和动作标识存档失败，重试保持原 ID 且不再请求模型；提交后的 Changed 订阅异常按收据认定结果；提醒缺参、工具断流、停止和关闭均不误写。原协议、数据库收据、聊天/翻译和语音窗口相关用例一并通过。

沿用前轮已验证的沙箱外隐藏测试方式，使用随机临时库、模拟 HTTP，不操作用户日常数据、不调用真实模型。[聊天默认尺寸](visual/offscreen/04-chat.png)及[最小尺寸](visual/offscreen/10-chat-minimum.png)已离屏生成并查看，结果卡只有事项状态。未显示真实窗口或重新打包，真实模型语义理解仍待实际服务验证。

## 聊天与翻译云端语音（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~Speech|FullyQualifiedName~AiWindowTests|FullyQualifiedName~AiActionChatTests|FullyQualifiedName~VisualLayoutTests.CardContents" --logger "trx;LogFileName=cloud-speech-verified.trx" --results-directory docs/testing
```

Release 构建 **0 警告 / 0 错误**；[98/98 相关测试通过](testing/cloud-speech-verified.trx)，0 失败、0 跳过。覆盖 Speech 协议与请求字段、HTTPS 和密钥边界、4096 字符/32 MiB 限制、空体/截断/错误响应、取消与超时；单路播放、切换窗口、重复点击停止、迟到响应/播放器事件、同步重入和临时文件释放；独立设置保存、地址变更凭据保护、选中文本朗读及未完成/过期内容禁用。既有聊天、翻译及聊天创建事项窗口回归继续通过。

随后将语音状态提示限制为单行省略、悬停显示全文，避免最小翻译窗口的长错误挤压文本区；重新构建通过，并复跑 [13/13 窗口与布局测试](testing/cloud-speech-layout.trx)。新增[最小窗口缺少语音密钥状态图](visual/offscreen/17-translation-speech-error-minimum.png)，确认原文/译文区域均保持至少 32 DIP。该复跑使用同一测试命令，将筛选改为 `FullyQualifiedName~SpeechWindowTests|FullyQualifiedName~AiWindowTests|FullyQualifiedName~VisualLayoutTests.CardContents`，日志名为 `cloud-speech-layout.trx`。

首次沙箱内运行在 testhost 连接阶段 90 秒超时并中止，未执行测试，保留[中止记录](testing/cloud-speech.trx)。经工具审批后在沙箱外运行同一组隔离测试通过，未增加超时或更改全局配置。

测试只使用模拟 HTTP、随机临时数据库、无声播放器替身及隐藏 WPF 宿主，不使用真实密钥或消耗云端额度。[聊天](visual/offscreen/04-chat.png)、[翻译](visual/offscreen/05-translation.png)、[语音设置](visual/offscreen/15-speech-settings.png)及其最小尺寸图已生成并查看，未显示真实窗口。未测试真实云端合成、实际扬声器输出、音质/语言效果及真实 MediaPlayer 解码器延迟释放；没有将离屏图或替身播放计为实机试听。未打包或部署。

## 轮盘展开增强（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~PetInteractionTests|FullyQualifiedName~VisualLayoutTests" --logger "trx;LogFileName=radial-opening-polish.trx" --results-directory docs/testing
```

构建 0 警告 / 0 错误；[32/32 相关回归通过](testing/radial-opening-polish.trx)。在原动画开关和关闭清理用例中补充五入口独立缩放、旋转及透明度时钟的释放检查，既有锚点、关闭幂等和离屏布局继续通过。静态复核了旋转 / 回弹的边缘留白、时序和迟到回调保护。

本轮只做源码和隐藏验证，未显示真实窗口、未录制动画或打包；离屏最终布局不代表动态效果实机验收。没有重跑不受本次修改影响的 AI / 数据全量测试，上一轮 312 项结果如下。

## 聊天创建事项与桌宠交互（上一轮）

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --logger "trx;LogFileName=chat-actions-pet-interactions.trx" --results-directory docs/testing
```

最终构建 **0 警告 / 0 错误**；[312/312 回归通过](testing/chat-actions-pet-interactions.trx)，0 失败、0 跳过。本轮不发布、不打包，也未启动应用操作用户桌面。测试仍按既有审批在沙箱外运行，使用随机临时数据库、模拟 HTTP 和隐藏 WPF 宿主。

覆盖工具调用分片 / 交错 / 完成标记、未知字段 / 动作 / 模型状态注入拒绝、长度与日期边界、翻译不执行工具；确认前无业务写入、编辑后创建、取消、重复确认、收据先提交后恢复聊天、删除 / 完成状态同步；收据事务回滚、多访问器并发、后续修改不被旧候选覆盖；候选关闭与无效时间保护；单击 / 双击 / 拖动仲裁、表情范围、锚点变换、动效开关与关闭清理。原有 137 项一并回归。

首轮有一项发现中文状态在嵌套 JSON 上下文中被编码成转义序列，影响可读性和字符预算；已改为保留 Unicode 的 JSON 编码并重跑通过，保留[首轮结果](testing/chat-actions-pet-interactions-initial.trx)。没有把失败计为通过。

[聊天候选](visual/offscreen/04-chat.png)、[备忘确认](visual/offscreen/12-note-proposal.png)、[待办确认](visual/offscreen/13-todo-proposal.png)、[提醒确认](visual/offscreen/14-reminder-proposal.png)及相应 `minimum-*.png` 已生成并查看，所有窗口未 Show、句柄为零；图中文字是明确的隔离样例，不是模型输出。

协议按 [DeepSeek Chat Completions](https://api-docs.deepseek.com/api/create-chat-completion/) 的流式 `tool_calls` 和 [Ollama 兼容接口](https://docs.ollama.com/api/openai-compatibility) 实现。测试未连接真实服务；模型选择、真实 AI 解析质量、IME、鼠标单双击、动画观感、多屏及性能仍待用户实机复核。

## 0.2.2 翻译回车发送

Release 构建 0 警告、0 错误；已有 AI 窗口回归 [9/9 通过](testing/module-b-0.2.2-translation.trx)，覆盖翻译、语言交换、草稿及共享 AI 窗口流程。运行命令：

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~AiWindowTests --logger "trx;LogFileName=module-b-0.2.2-translation.trx" --results-directory docs/testing
```

沿用已验证的沙箱外隐藏测试方式，使用隔离数据库及模拟 HTTP。本轮未重跑全量、未进行真实键盘 / 输入法输入；按键与组合输入逻辑参照 0.2.1 已核对的 WPF 事件语义。真实 Enter 翻译、Shift+Enter 换行和中文选词仍待实机复核。

## 0.2.1 聊天回车发送

Release 构建 0 警告、0 错误；已有 AI 窗口回归 [9/9 通过](testing/module-b-0.2.1-chat.trx)，涵盖发送、重试、关闭、草稿、提供方隔离和翻译等。运行命令：

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --filter FullyQualifiedName~AiWindowTests --logger "trx;LogFileName=module-b-0.2.1-chat.trx" --results-directory docs/testing
```

测试在已验证可用的沙箱外运行，不显示窗口或发送真实请求。本轮不重跑全量、不将已有回归称作真实键盘或中文输入法验收。按键修改按 WPF 的 [IME 按键语义](https://learn.microsoft.com/en-us/dotnet/api/system.windows.input.keyeventargs.imeprocessedkey?view=windowsdesktop-10.0)及[组合开始](https://learn.microsoft.com/en-us/dotnet/api/system.windows.input.textcompositionmanager.previewtextinputstart?view=windowsdesktop-10.0) / [完成](https://learn.microsoft.com/en-us/dotnet/api/system.windows.input.textcompositionmanager.previewtextinput?view=windowsdesktop-10.0)事件检查；真实 Enter、Shift+Enter、Ctrl+Enter 和拼音选词需要实机复核。

## 0.2.0 云端 / 本地 AI 首阶段

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --logger "trx;LogFileName=module-b-0.2.0.trx" --results-directory docs/testing
```

最终构建 0 警告 / 0 错误；[137/137 测试通过](testing/module-b-0.2.0.trx)，0 失败、0 跳过。保留原有 99 项，新增 38 项覆盖：

- DeepSeek 与本地请求序列化、鉴权隔离、专属字段边界、安全地址及完整路径处理。
- SSE 多行、CRLF、UTF-8 按字节分片、心跳、用量帧和结束标记；空正文、断流、错误帧、超长数据与输出截断。
- 401 / 402 / 404 / 429 / 500 / 重定向的安全提示，不回显敏感服务响应、不自动重试。
- 同时请求被拒绝，流式读取取消后释放生成名额；上下文按完整轮次裁剪，失败回复排除，翻译上下文隔离。
- DPAPI 密钥往返 / 坏密文拒绝，配置切换保留独立凭据，改变地址阻止转交旧密钥。
- 隐藏 WPF 真控件的发送 / 重试 / 重开、关闭取消及迟到结果不覆盖恢复后的数据、云端 / 本地草稿隔离、翻译方向交换。
- V1 备忘及新增 AI 设置 / 草稿通过现有备份恢复流程回归。

本轮首次沙箱内测试在连接 testhost 时 90 秒超时，未执行测试，保留 [中止记录](testing/module-b-client-sandbox-aborted.trx)。后续经过工具审批在沙箱外运行相同隔离测试，不增加超时、不改全局环境；测试不 Show、不触发真实外部请求。

[聊天](visual/offscreen/04-chat.png)、[翻译](visual/offscreen/05-translation.png)、[AI 设置](visual/offscreen/09-ai-settings.png)、[最小聊天](visual/offscreen/10-chat-minimum.png)、[最小翻译](visual/offscreen/11-translation-minimum.png)已生成并查看。截图中的回复明确为排版样例，不是模型返回；历史 `*-unavailable.png` 仅保留为旧占位页证据。

未完成真实 DeepSeek / 本地模型请求（未配置用户密钥 / 模型）、真实 IME / 焦点 / 多 DPI 交互、性能与长驻检查。自动测试不能替代这些验收。

## 0.1.8 Replica 视觉移植（历史）

沿用上轮已验证的沙箱外构建/隐藏测试方式，不更改全局配置，不显示窗口或操作桌面。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --logger "trx;LogFileName=module-a-0.1.8.trx" --results-directory docs/testing
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.8-win-x64 -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.8
```

构建 0 警告、0 错误；[99 项最终通过](testing/module-a-0.1.8.trx)，0 失败、0 跳过。保留完整业务/数据库/提醒/草稿/窗口关闭回归及下拉日历模板校验，未新增只检查色值的低价值测试。现有离屏入口加密度样本至四条备忘、四条待办、三条提醒，使用隔离随机数据库。确认白卡角色不盖正文/状态、标题区不重叠，最小备忘/提醒编辑仍可用；日历 140/190 DIP 宽度检查继续通过。

已查看 [备忘列表](visual/offscreen/01-notes-sample.png)、[待办列表](visual/offscreen/02-todos-sample.png)、[提醒列表](visual/offscreen/03-reminders-sample.png)、[轮盘](visual/offscreen/06-radial-layout.png)、[最小提醒](visual/offscreen/07-reminder-editor-minimum-size.png)、[最小备忘](visual/offscreen/08-note-editor-minimum-size.png)。均为真实 WPF 控件离屏排版，测试不 Show、HWND 为零，不代表实机截图/IME/焦点验证。样板裁片和浏览器检查没有计入本项目测试。

## 0.1.7 备忘可见字段名称

在既有离屏验证中补充 320×400 新建备忘画面，确认标题、正文标签与实际输入框同页显示，正文仍伸展/滚动；无新独立测试。[99 项最终通过](testing/module-a-0.1.7.trx)。

沙箱内初次 `dotnet test` 和一次 `--no-build` 重试均在 testhost 连接阶段 90 秒超时，未进入测试，记录为 [首次中止](testing/module-a-0.1.7-startup-aborted.trx) / [重试中止](testing/module-a-0.1.7-startup-retry-aborted.trx)。经工具授权在沙箱外执行以下测试命令后通过；未修改全局环境或增加连接超时。沙箱内完整 build 一次异常退出（工具给出 0 编译错误），最终核对使用沙箱外单进程构建。应用自包含 publish 在沙箱内成功。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --logger "trx;LogFileName=module-a-0.1.7.trx" --results-directory docs/testing
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false -m:1
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.7-win-x64 -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.7
```

[编辑页预览](visual/offscreen/08-note-editor-minimum-size.png)为离屏渲染，未操作用户桌面。用户新增样板的浏览器图片与其自报检查属于外部参考，未作为本项目的构建/实机证据。

## 0.1.6 新建操作与计划/发生项状态

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --logger "trx;LogFileName=module-a-0.1.6.trx" --results-directory docs/testing
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.6-win-x64 -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.6
```

[99 项全部通过](testing/module-a-0.1.6.trx)，0 失败、0 跳过。新增 12 项覆盖：提醒取消和待办删除在新建/已有草稿/重开/保存后的显隐；备忘新建保存后操作区稳定、列表星标更新且不覆盖新正文/复活已删记录；当前版本发生项到期、稍后、重建、确认、暂停后旧版本隔离与重复计划历史过滤；列表实际文字/按钮不将一次待确认误作暂停。时间由测试参数推进，未修改系统时间。

新版[备忘列表](visual/offscreen/01-notes-sample.png)及[新建提醒](visual/offscreen/07-reminder-editor-minimum-size.png)是明确标注的离屏图。所有新窗口回归不调用 Show、句柄为零；未触发删除确认窗、未调用真实剪贴板、未控制桌面、未启停用户应用。实际交互与性能仍待实机复验。

## 0.1.5 常驻说明精简

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --logger "trx;LogFileName=module-a-0.1.5.trx" --results-directory docs/testing
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.5-win-x64 -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.5
```

[87 项通过](testing/module-a-0.1.5.trx)，无失败、无跳过。新增状态区隐藏/错误可见/空间恢复回归；原时间校验、数据保护、提醒确认和窗口生命周期回归保留。已检查[提醒编辑离屏图](visual/offscreen/07-reminder-editor-minimum-size.png)：时区长说明、策略段落和底部说明已移除，表单可用空间增加。静态说明移除不改变提醒调度或保存语义。未操作桌面、未启停用户进程，未新增实机截图或性能记录。

## 0.1.4 全面视觉对齐、角色姿态与菜单

2026-10-07，后台验证，没有操作桌面。图标文字合并至圆形 Button；ContextMenu 使用角色锚点和自定义工作区定位，避免默认鼠标位置遮挡角色。继续按用户补充修正完整卡片视觉：图标、字体、颜色、控件、白色内容区中的团团以及四个姿态资源，待机加入非正面短动作。

```powershell
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --logger "trx;LogFileName=module-a-0.1.4.trx" --results-directory docs/testing
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.4-win-x64 -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.4
```

[86 项测试通过](testing/module-a-0.1.4.trx)，0 失败、0 跳过。保留关闭重入、重复按钮、业务和数据保护回归；原三个轮盘布局用例增加实际排版后文字四角均在圆内的检查，三个角色尺寸均保留中央空间。新增七个右键位置用例包含四种缩放的各五个位置、负坐标、左右均无空间时上下退让及全无空间时拒绝重叠位置。这里的缩放是物理像素计算输入，不是实际显示器测试。

离屏布局断言额外检查：正文层不承载阴影 Effect，正式角色图在白卡内且不接收输入，与正文和状态区域不相交；编辑时不挡输入。日期框按新 32–36 DIP 高度范围检查完整显示，保留宽度 140/190 DIP 的裁切回归。

已查看更新后的[离屏轮盘图](visual/offscreen/06-radial-layout.png)，图中文字与图标一体、无外部白底标签；中央留给独立的原桌宠窗口。[备忘](visual/offscreen/01-notes-sample.png)、[待办](visual/offscreen/02-todos-sample.png)、[提醒](visual/offscreen/03-reminders-sample.png)也属于离屏预览，包含正式角色但不证明真实输入。没有生成本版桌面截图，真实右键弹出、动作衔接、混合 DPI、原应用完整主线及性能未重测。所有 WPF 测试仍不 Show 窗口、不发键鼠输入、不读取日常数据。既有 IME/听音/多屏等待验项继续保留。

## 0.1.3 视觉收尾候选

2026-10-07。保留一个应用和一个测试项目，未升级依赖、未修改数据库结构。数据仅使用合成资料副本 `artifacts/visual-ui`；后半段用户需要电脑，停止 GUI，只执行不 Show 窗口的隐藏 STA 测试、构建和打包。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore -p:UseSharedCompilation=false
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-build --no-restore --logger "trx;LogFileName=module-a-0.1.3.trx" --results-directory docs/testing
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.3-visual-win-x64 -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.3
```

最终构建 0 警告、0 错误；[79 项测试全部通过](testing/module-a-0.1.3.trx)，0 失败、0 跳过；自包含发布成功。保留原数据、调度、备份、角色与菜单回归，补充日期尺寸与选择、时间合法格式/非法原文/显式应用、确认默认取消/显式确认/长内容滚动/关闭Owner/重复确认保护，以及提醒窗不自动激活等测试。没有把隐藏控件测试称为桌面交互或 IME 测试。

真实 Windows 检查（150% 显示环境，角色和资料沿用隔离测试配置）：

| 实际操作 | 结果与画面 |
|---|---|
| 提醒列表与编辑 | 分段筛选、铃铛、开关、输入框及蓝色按钮显示；[列表](visual/runtime/0.1.3/01-reminders-list.png)、[编辑](visual/runtime/0.1.3/02-reminder-editor.png) |
| 日期 | 打开主题日历并选择 2026/10/8，编辑值变化、日历收起；[日历](visual/runtime/0.1.3/03-calendar.png) |
| 非法时间 | 输入 25:99 后保存被拒绝，错误反馈出现，未先显示保存成功；[反馈](visual/runtime/0.1.3/04-invalid-time.png) |
| 时间选择 | 弹层打开时非法原文不自动改写，显式应用后为 15:12:10；[时间弹层](visual/runtime/0.1.3/05-time-picker.png) |
| 下拉与确认 | 重复方式主题弹层可打开/收起；取消计划显示主题确认，“保留提醒”保留原计划；[下拉](visual/runtime/0.1.3/06-dropdown.png)、[确认](visual/runtime/0.1.3/07-themed-confirmation.png) |
| 保存与待办 | 保存更新后的日期时间成功，原计划仍停用；打开待办看到分段筛选与圆角勾选框；[待办](visual/runtime/0.1.3/08-todos.png) |

确认弹卡验证时，工具把 Return 发送给 Owner 后出现重复确认窗；这不能证明真实键盘默认操作相同。已增加确认入口重入保护及隐藏回归，测试通过。上表八张真实截图来自该最终保护加入前的同版自包含候选，外观不受此补丁影响；最终 DLL 指纹见 [RELEASE](RELEASE.md)，最终包尚未再次启动验证。

未完成：新备忘/设置/退出样式实机复查、修复后重复确认的桌面复查、最终包全离线主线与性能重测、真实 IME/听音/托盘/特殊 DPI 多屏及长驻。用户需要电脑后没有继续点击、输入、启停应用或改变焦点；测试窗口留给用户，后续包输出到新目录以避开正在运行的文件。离屏布局图已随最终测试更新，继续明确标注，不替代桌面画面。以下 0.1.2 和 0.1.1 均为历史证据。

## 0.1.2 菜单补丁

2026-10-07：修复窗口Close触发Deactivated后重复Close的重入异常，并将五个入口定位到原桌宠周围、移除重复角色。

`dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=module-a-0.1.2.trx" --results-directory docs/testing`：59通过、0失败、0跳过，构建0警告0错误。[TRX](testing/module-a-0.1.2.trx)。旧代码通过隐藏STA测试精确复现用户同文异常，修复后重入/取消/重复调用4项通过；另有6项布局定位用例。

当前150% Windows隔离目录为artifacts/radial-fix-ui，复用的是先前合成测试数据，不读取或修改日常业务库。实测展开围绕原角色、再次点击收起，无错误弹框或新异常日志。未重新跑49项原流程之外的整套实机主线、性能或特殊显示器场景；下文0.1.1记录为历史。

日期：2026-10-07，Asia/Shanghai（UTC+08:00）。**0.1.1 候选包，待用户验收；未标记 PASS。** 本轮完成自动回归及真实 Windows 主线；设备、输入法和长驻等未覆盖项仍单列。模块 B 未实施，未修改旧小棉或全局配置。

## 最终版本、命令与结果

Windows x64 / SDK 10.0.302；一个应用项目、一个测试项目，沿用现有依赖与锁文件。本轮业务测试使用随机临时目录或 `artifacts/closeout-ui`，不访问用户日常 Tuantuan 数据。历史 0.1.0 使用的 `artifacts/ui-test` 与本轮目录分开。

```powershell
dotnet build Tuantuan.slnx -c Release --no-restore
dotnet test tests/Tuantuan.Tests/Tuantuan.Tests.csproj -c Release --no-restore --logger "trx;LogFileName=module-a-0.1.1.trx" --results-directory docs/testing
dotnet publish src/Tuantuan/Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o artifacts/release/Tuantuan-0.1.1-win-x64 -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=0.1.1
```

该版 Release 构建与自包含发布已完成。当前归档的 [module-a-0.1.1.trx](testing/module-a-0.1.1.trx) 记录 **49 执行、49 通过、0 失败、0 跳过**，实际测试区间为 2026-10-07 13:22:02–13:22:07（+08:00），以文件为准，修正旧文中的 12:54 时间。历史 [module-a-final.trx](testing/module-a-final.trx) 的 40 项属于 0.1.0；两者都不是当前 0.1.8 候选包的测试总数。

最终 `Tuantuan.dll` SHA-256 为 `D89D6B8F2FCEA5196FA723F3833E4FD99303A874DE01FEF3C878BB21BB68853B`，下文简称 **D89 最终包**。同为 0.1.1 的修复前程序 DLL 哈希以 `1AC` 开头，简称 **1AC 早期包**；版本号相同不代表代码相同。最终 EXE、ZIP 和完整发布指纹见 [RELEASE](RELEASE.md)。

## 自动测试与修复证据

| 领域 | 实际覆盖 |
|---|---|
| 备忘 | 新增编辑、重建 DataStore 读取、中文搜索、软删除撤销、只读失败不触发成功事件；未保存空白备忘删除不报错并保留前一条撤销记录 |
| 关联与草稿 | 完成停用关联提醒、撤销不复活、非法关联回滚；多记录草稿、完成后保存旧草稿、非法时间原文保留；提醒变化后激活待办编辑器更新摘要且不覆盖未提交说明 |
| 提醒 | 一次、重复合并、去重、并发登记、编辑版本、取消、稍后跨重启、展示与确认分离、时钟倒退 |
| 时间与调度 | 创建时区每日/指定星期、DST 无效与重叠时间；无窗口真实后台 Timer 到期、稍后重投；固定检查时点与查询跨过稍后截止的回归 |
| 备份保护 | 真实 BackupDatabase 一致备份、恢复前备份、关联一致、损坏/未来版本拒绝、原文件保留 |
| 动作与独立符号 | 帧时长、优先级、长时间跳帧、非循环末帧、禁动效、坏帧回退；十类独立资源加载、正式映射、未知符号、提醒/拖动优先级、隐藏后过期 |
| 单实例与布局 | 同一规范化数据路径的主实例及恢复信号；隐藏 STA WPF 控件和七张明确标注的离屏布局、最小提醒时间不裁切 |

本轮三个明确缺陷已形成修复前失败与修复后通过的局部证据，副本与原 TRX 已核对 SHA-256 一致。局部数量不与最终 49 项相加：

| 修复 | 修复前 | 修复后 |
|---|---|---|
| 空白未保存备忘直接删除误报失败 | [1 项失败](testing/note-draft-before-fix.trx) | [草稿相关 4/4](testing/note-draft-after-fix.trx) |
| 外部保存关联提醒后，待办编辑器摘要仍显示无提醒 | [1 项失败](testing/todo-hint-before-fix.trx) | [草稿相关 5/5](testing/todo-hint-after-fix.trx) |
| 稍后截止落在检查与下一次读时钟之间，被过滤后迟投 60 秒 | [固定时点 1 项失败](testing/snooze-before-fix.trx) | [数据/调度相关 18/18](testing/snooze-after-fix.trx) |

迟投修复使用同一轮 `CheckDue(now)` 的时间快照查询下一次唤醒；同时将清除检查标记和安排 Timer 放在同一锁边界，避免外部立即重查被并发检查标记丢弃。没有用未展示状态触发常驻 20ms 轮询。跨截止 Timer 回归只阻塞测试自有后台回调，不改变系统时间。声音同步启动异常的播放状态清理也已修正；没有声称使用真实输出设备复现了所有异常。

## 真实 Windows 主线与数据核对

电脑控制本轮已恢复，可正常操作；上一轮物理 Esc 停止状态保留为历史限制，不再用它说明本轮未执行。所有以下操作来自自包含 Release 目录和隔离库 `artifacts/closeout-ui/tuantuan.db`。没有修改系统时间、填满磁盘、强制关机或干扰其他程序。

真实主线已完成：看到团团 → 打开轮盘 → 新建保存备忘 → 创建待办并保存关联提醒 → 首次到期 → 稍后十分钟 → 再次到期并明确确认 → 正常退出重启核对。主线在发现问题后更新过候选包，不能将前段 1AC 画面都标为 D89 最终包证据。

| 阶段 | 实际结果与证据 |
|---|---|
| 备忘、待办与首次到期 | GUI 保存测试备忘、创建“模块A定时验收”待办及关联一次提醒，明确到期时间 12:37:30。初次记录见 [确认前数据](testing/closeout-ui-evidence-before-ack.json)；早期截图 01–05 属于 1AC。 |
| 第一次十分钟稍后：发现缺陷 | `SnoozedUntil=12:49:11.957`，`Displayed=12:50:11.991`，**迟 60.034 秒**。角色隐藏、卡片关闭时应用仍在调度，但迟投不算准时通过。[迟投证据](testing/closeout-ui-evidence-snooze-late.json) 保留。 |
| 第二次十分钟稍后：D89 回归 | GUI 再点稍后后截止为 **13:06:32.259**，期间测试进程停止并重启，截止没有修改。最终 `Displayed=13:06:32.285`，差 **26ms**，发生记录 ID 未变；到期时仍未确认。[开始数据](testing/closeout-ui-evidence-fixed-snooze-start.json)、[到期数据](testing/closeout-ui-evidence-fixed-snooze-due.json)、[真实提示](visual/runtime/0.1.1/19-fixed-snooze-due.png)。这是一次实际样本，不是长期准时性保证。 |
| 明确确认 | 点击确认按钮后 `AcknowledgedUtc=13:07:40.018`，稍后字段清空。[确认数据](testing/closeout-ui-evidence-fixed-confirmed.json)。没有把展示、收起或自动注入当成用户确认。 |
| GUI 备份与恢复 | 保存 `artifacts/closeout-ui/backups/manual-mainline.db`，将备忘正文改为“备份后的临时修改，恢复后应消失。”，再通过 GUI 恢复。原正文恢复；恢复前备份 `before-restore-20261007-045409-20c4e850753843a88180f7f42facc844.db` 存在，两个库各 57,344 字节。[恢复数据](testing/closeout-ui-evidence-restored.json)。备份操作画面 12、14、15 属于 1AC；最终重启数据仍保存恢复后的正文。 |
| 完成待办取消未来提醒 | GUI 创建关联同一待办的“完成取消检查”，时间为当日 13:30。完成待办后该计划 `IsEnabled=0`、`NextDueUtc=null`；撤销完成后待办回到未完成，旧计划仍停用。[完成数据](testing/closeout-ui-evidence-todo-completed.json)、[撤销数据](testing/closeout-ui-evidence-todo-undone.json)。 |
| 正常退出与重启 | GUI 退出时显示 0 条未确认；再次启动后原备忘、待办 ID 与关联保持一致，两条提醒计划均暂停，待办未完成，发生项保留已确认状态。[重启数据](testing/closeout-ui-evidence-final-restart.json)、[计划截图](visual/runtime/0.1.1/28-restarted-reminders.png)、[未确认列表](visual/runtime/0.1.1/29-restart-zero-unconfirmed.png)。 |
| 隐藏与单实例恢复 | GUI 隐藏桌宠后，用同一数据目录再次启动。第二进程 PID 34412 自动退出，仅主进程 PID 39844 留存，角色恢复显示。[恢复截图](visual/runtime/0.1.1/31-single-instance-restored.png)。这是第二次启动恢复路径；直接双击托盘图标未测。 |

核对数据由既有 Microsoft.Data.Sqlite 10.0.10 / SQLitePCLRaw 3.0.5 / SQLite 3.53.4 以 `Mode=ReadOnly;Pooling=False`、单个 deferred 只读事务采集。JSON 内保留原始 Unix 毫秒及 UTC / Asia/Shanghai 时间；这是实际 GUI 隔离库状态证据，不能替代桌面截图或证明 IME 输入。辅助读取脚本位于 `artifacts/verification/Read-CloseoutEvidence.ps1`，没有加入生产调试后门或新项目。

最后通过 GUI 正常退出主进程 PID 39844，并用进程查询确认无 Tuantuan 残留；未关闭其他项目或进程。交付时没有留下本轮测试提醒进程。

## 画面、输入与声音覆盖

真实显示器本轮为 **144 DPI / 150%**，角色 **140 DIP**。角色拖动后位置 `(3563, 1808)` 在重启后恢复；拖动未误开轮盘，轮盘外点和 Esc 关闭、窄右键菜单、轮盘备忘入口均已真实操作。输入卡片可获得焦点并编辑；长期不抢焦点及不同设备下的行为仍需用户实机验收。

最终 D89 的画面可复核：

| 场景 | 最终截图 |
|---|---|
| 角色与位置恢复 | [24](visual/runtime/0.1.1/24-pet-position-restored-final.png) |
| 分散圆形轮盘 | [25](visual/runtime/0.1.1/25-radial-final.png) |
| 备忘真实编辑器 | [26](visual/runtime/0.1.1/26-note-editor-final.png) |
| 待办关联摘要 | [21](visual/runtime/0.1.1/21-todo-linked-summary-fixed.png) |
| 提醒编辑器 | [20](visual/runtime/0.1.1/20-reminder-editor-final.png) |
| 第二次稍后到期 | [19](visual/runtime/0.1.1/19-fixed-snooze-due.png) |
| 待办撤销完成 | [23](visual/runtime/0.1.1/23-todo-undo.png) |

`docs/visual/runtime/0.1.1/01`–`15` 为 1AC 早期包真实截图，保留过程与缺陷证据；不得因目录写着 0.1.1 就冒称最终包画面。旧 `docs/visual/runtime/01-note-edit.png`、`02-note-saved.png` 属于上一轮 0.1.0。

真实中文 IME **尚未验证通过**：输入尝试没有取得候选窗口，按 `n` 得到拉丁字符。已经保存的中文文字是工具注入，不能算中文组合输入验证。用户应自行切换中文输入法，在标题和正文输入拼音、选候选字、退格与提交后保存。

欢迎音重试与提醒音试听均走到实际播放服务，返回 Windows 默认输出静音提示；没有更改系统音量。隔离库 `HasPlayedWelcome=true` 说明已有播放完成记录，不能据此称本轮人耳听见声音。解除静音、试听、输出设备切换和听感留给用户确认。

## 离屏资源与发布边界

`VisualLayoutTests` 在专用 STA 构造真实 WPF 控件，只做 Measure/Arrange/RenderTargetBitmap，不调用 Show，窗口句柄为 0；七张布局图均明确标注“离屏、隔离样例、非桌面交互证据”。十类独立符号及角色的 100%/150%/200% 图同样是离屏采样，不能代替真实显示器 DPI 切换测试。角色来源、实际分辨率、基线及符号检查见 [ASSETS](ASSETS.md)。

正式角色仍为 30 张透明 PNG 与 21 个状态；本轮独立矢量符号通过 WPF 资源机制随程序集交付，未把符号烘焙进动作帧。聊天、翻译符号存在不代表模块 B 接入。原实施方案及三张参考图当前不在根目录，已只读核对 Downloads 原包中的来源及哈希，本轮没有擅自恢复或改写原资料。

自包含包使用既有 .NET Core / WindowsDesktop 10.0.10，含 hostfxr/coreclr/WPF、SQLite 原生库和三段短 WAV。运行包不应包含源码、参考海报、测试库或 TRX；最终归档检查与使用说明见 [RELEASE](RELEASE.md)。本轮性能测量与资源计数见 [PERFORMANCE](PERFORMANCE.md)，不能用自动测试数或一次采样声称全部性能目标达标。

## 仍需用户或特殊环境完成

- 真实中文 IME 候选与组合输入；解除静音后的人耳欢迎音、提醒音确认，以及输出设备异常/切换。
- 直接双击托盘图标恢复、透明边缘点击穿透的专门验证；最终动作衔接和视觉一致性由用户对照批准图验收。当前无短录屏交付。
- 100%/200% 实际显示器、多屏负坐标/混合 DPI、拔屏、任务栏换位、真实全屏、睡眠唤醒及系统时区变化。
- 磁盘满、会话结束与断电窗口、100 次卡片开关、约两小时长驻、操作系统冷缓存启动、无 .NET 的干净 Windows 虚拟机。

上述未覆盖项没有伪造为通过，也没有为验收修改系统时钟或使用用户资料做破坏性测试。**源码完成、自动验证、真实主线与用户验收分别记录；模块 A 仍是候选包，只有用户确认后才能标记 PASS。**
