# WPF 界面设计与维护

团团的功能窗口使用实际运行的 XAML 布局；窗口控制器保留数据加载、业务回调、状态保存和设备／服务生命周期。桌宠角色本体 `PetWindow` 按要求保留原绘制方式。

## 打开设计器

1. 在支持本项目 `.NET 10 / WPF` 的 Visual Studio 中打开 `Tuantuan.slnx`，先生成 `src/Tuantuan/Tuantuan.csproj`。
2. 打开下表中的 **`.xaml` 布局文件**，使用“设计”或“拆分”视图。原来的 `*Window.cs` 是业务控制器，不是设计器入口。
3. 修改布局控件、模板、间距与样式。运行时加载的正是这些文件，不是另做的示意图。

`App.xaml` 和 `Resources/*Styles.xaml` 等资源字典主要存放样式；查看完整页面应打开具体 View／Layout。无需运行桌宠或连接数据库来预览布局。`*.xaml.cs` 的无参构造仅加载视觉树，`d:` 数据和设计模式样例不写业务数据。

每个界面的根节点现在显式声明 `d:Background`、`d:Foreground` 和设计时字体。设置、功能卡片、轻面板在各自 XAML 的 `MergedDictionaries` 中通过 `d:ResourceDictionary` 加载所需主题，独立预览不再依赖代码后置的构造函数注入。设置页按 `Styles.xaml → SettingsStyles.xaml` 的顺序加载，包含基础画刷与设置控件模板。

修改实际布局和控件样式时编辑普通 XAML 属性；`d:` 属性仅用于设计器，不改变运行时。不要为了修正设计器背景，把完整浅色主题改成每个视图的普通局部资源，这会覆盖窗口的深色主题及强调色。全局控件样式在 `Resources/Styles.xaml`，设置控件在 `Resources/SettingsStyles.xaml`，文件助手在 `Files/Shared/Styles/FileVisuals.xaml`。

文件助手的四种外观由 `Files/Shared/Appearance/` 管理：`FileThemeColors.cs` 保留原始暖色并映射极简浅／深色，`FileThemePalette.cs` 提供颜色、圆角和阴影资源，`FileTheme.cs` 保存选择并观察系统配色。XAML 使用 `Files.Color.<原始 ARGB>` 等动态键；每个独立布局的主题字典都参与更新，设计器默认加载经典色且不读取用户设置。代码生成的控件使用 `FileUi.SetThemeBrush` 绑定相同资源。不要给已经通过 `ResourceDictionary.Source` 加载 `FileVisuals` 的窗口再次追加同一字典。

高频侧栏节点、文件行、文件卡片和右键菜单使用 `Files/Shared/Styles/FileVisualResources.cs` 按 Dispatcher 共享字典，仍能独立从包内加载 `FileVisuals.xaml`，不依赖 App 资源。修改实际样式仍编辑 `FileVisuals.xaml` 或 `FileContextMenuStyles.xaml`；菜单控件及其文件命令不共享。新颜色按键增量加入调色板，不应为注册一个颜色替换全套已有画刷，否则首次排版会反复失效。

## 项目分组

`src/Tuantuan/` 采用“模块 → 功能 → 必要时再分职责”。改一个功能时，先进入该功能目录；简单功能的布局、后台代码与窗口放在一起，文件较多的功能才分 `Views`、`Services` 等子目录。

| 模块 | 功能目录与用途 |
| --- | --- |
| 功能卡片 | `Features/Notes/`、`Features/Todos/`、`Features/Reminders/`、`Features/Chat/`、`Features/Translation/`、`Features/AiActions/`；共用卡片、分组和控件分别在 `Features/Shared/Cards/`、`Features/Shared/Groups/`、`Features/Shared/Controls/`。 |
| 桌宠 | `Pet/Companion/` 保存角色窗口、动画及外观目录；`Pet/RadialMenu/` 是快捷轮盘；`Pet/AiUsage/` 是 AI 消耗卡片及悬浮球面板。 |
| 文件工作台 | `Files/Workbench/Windows/` 保存主窗口及其 partial 文件；`Files/Workbench/Views/` 是实际页面与面板；`Files/Workbench/Controls/` 是工作台专用布局控件。 |
| 文件整理工具 | `Files/Rules/`、`Files/Duplicates/`、`Files/SmartOrganization/`、`Files/Operations/` 各自设有视图和服务子目录，例如 `Files/Rules/Views/` 与 `Files/Rules/Services/`；`Files/Intake/`、`Files/Preview/`、`Files/Locations/`、`Files/Panel/` 直接放本功能的关联文件。 |
| 文件共用代码 | `Files/Shared/Views/`、`Files/Shared/Styles/`、`Files/Shared/Controls/`、`Files/Shared/Design/`、`Files/Shared/Models/`、`Files/Shared/Services/`、`Files/Shared/Infrastructure/` 分别保存共用表单、样式、控件、设计数据、模型、跨功能服务和 UI 辅助代码。 |
| 桌面设置与配套功能 | 设置在 `Desktop/Settings/`，细分 `Desktop/Settings/AI/`、`Desktop/Settings/Speech/`、`Desktop/Settings/Hotkeys/`、`Desktop/Settings/Appearance/`；更新、对话框、命令分别在 `Desktop/Updates/`、`Desktop/Dialogs/`、`Desktop/Commands/`。主题、音效、用量监测及桌面运行支持分别在 `Desktop/Appearance/`、`Desktop/Audio/`、`Desktop/AiUsage/`、`Desktop/Runtime/`。 |
| AI 能力 | `AI/Conversation/`、`AI/Actions/`、`AI/Usage/`；语音分为 `AI/Speech/Clients/`、`AI/Speech/Models/`、`AI/Speech/Audio/`、`AI/Speech/Infrastructure/`。 |
| 数据与调度 | `Data/Storage/` 保存数据存储，`Data/Actions/` 保存操作回执，`Data/Reminders/` 保存提醒调度，`Data/Shared/` 保存共用模型。 |

例如修改更新界面时，打开 `Desktop/Updates/AppUpdateLayout.xaml`；相关交互逻辑 `Desktop/Updates/AppUpdateView.cs` 和更新服务 `Desktop/Updates/AppUpdateService.cs` 就在同一目录。修改备忘时，布局与窗口都在 `Features/Notes/`。

`Home/` 目前只有一个功能，`Home/HomeFeatureService.cs`、`Home/HomeMessages.cs`、`Home/HomePipeServer.cs` 保持同目录，不再为三个关联文件增加层级。应用入口 `App.xaml`、`App.xaml.cs`、`App.Home.cs`、`App.Files.cs`，以及 `Properties/`、`Resources/` 保持 WPF 项目约定的位置；资源、字体和桌宠素材仍在 `Resources/`。

`.xaml` 与配对的 `.xaml.cs` 始终同目录，保留 Visual Studio 默认文件嵌套。一个类的 partial 文件也放在一起，例如 `Features/Chat/ChatWindow.cs` 与 `Features/Chat/ChatWindow.Home.cs`。本次目录整理保留现有命名空间、`x:Class` 和类名；目录名无需与命名空间逐级一致。共享字典使用更新后的程序集资源路径，移动布局时需同时检查资源引用与测试中的源码路径。

本说明覆盖团团应用 `src/Tuantuan/`；独立项目 `TactileUI.Wpf`、`Tuantuan.UpdateSite` 保持各自目录结构。

## 功能与入口

下表每条路径均相对于 `src/Tuantuan/`，可直接定位实际 XAML 文件。

| 功能 | 实际 XAML 入口 |
| --- | --- |
| 通用卡片外壳、标题栏、状态和提示 | `Features/Shared/Cards/CardShell.xaml` |
| 备忘列表、搜索与编辑 | `Features/Notes/NotesView.xaml` |
| 待办列表与编辑 | `Features/Todos/TodosView.xaml` |
| 提醒列表与编辑 | `Features/Reminders/RemindersView.xaml` |
| 聊天与输入区 | `Features/Chat/ChatView.xaml` |
| 翻译 | `Features/Translation/TranslationView.xaml` |
| AI 事项确认 | `Features/AiActions/AiActionView.xaml` |
| 简洁卡片 | `Features/Shared/Cards/CompactFeatureView.xaml` |
| 分组与分组编辑 | `Features/Shared/Groups/ContentGroupView.xaml`、`Features/Shared/Groups/ContentGroupEditorView.xaml` |
| 卡片外观与颜色选择 | `Features/Shared/Cards/CardAppearanceView.xaml`、`Features/Shared/Controls/ColorPaletteView.xaml` |
| 时间选择 | `Features/Shared/Controls/TimePickerView.xaml` |
| 设置主界面、桌宠／提示音／系统页 | `Desktop/Settings/SettingsWindowLayout.xaml` |
| AI 设置 | `Desktop/Settings/AI/AiSettingsLayout.xaml`、`Desktop/Settings/AI/AiSettingsWindowLayout.xaml` |
| 语音设置 | `Desktop/Settings/Speech/SpeechSettingsLayout.xaml`、`Desktop/Settings/Speech/SpeechSettingsWindowLayout.xaml` |
| 皮肤与快捷键 | `Desktop/Settings/Appearance/SkinSettingsLayout.xaml`、`Desktop/Settings/Hotkeys/HotkeySettingsLayout.xaml` |
| 应用更新 | `Desktop/Updates/AppUpdateLayout.xaml` |
| 通知、确认与命令面板 | `Desktop/Dialogs/NotificationLayout.xaml`、`Desktop/Dialogs/CompanionDialogLayout.xaml`、`Desktop/Commands/LocalCommandLayout.xaml` |
| AI 消耗卡片与悬浮球面板 | `Pet/AiUsage/AiUsageDetailsView.xaml`、`Pet/AiUsage/AiUsageTrafficView.xaml` |
| 快捷轮盘 | `Pet/RadialMenu/RadialMenuView.xaml` |
| 文件助手外壳、导航、工具栏 | `Files/Workbench/Views/FilesWorkbenchView.xaml` |
| 文件列表、列模板、筛选、分页 | `Files/Workbench/Views/FilesListPage.xaml` |
| 文件网格卡片、侧栏分类节点 | `Files/Workbench/Views/FileCardView.xaml`、`Files/Workbench/Views/CollectionNodeView.xaml` |
| 侧栏集合中的文件入口 | `Files/Workbench/Views/CollectionFileView.xaml` |
| 桌面文件夹选择页 | `Files/DesktopFolders/Views/DesktopFoldersPage.xaml` |
| 桌面文件夹图标与堆叠卡片窗口 | `Files/DesktopFolders/Windows/DesktopFolderWindow.xaml` |
| 桌面文件夹的独立卡片浏览页 | `Files/DesktopFolders/Windows/DesktopFolderFilesWindow.xaml` |
| 桌面文件夹快捷列表 | `Files/DesktopFolders/Windows/DesktopFolderLauncherWindow.xaml` |
| 聊天文件结果与确认按钮 | `Features/Chat/Files/ChatFileResultView.xaml` |
| 玻璃前盖、卡片原位扇出与悬停动画 | `Files/DesktopFolders/Views/DesktopFolderStackView.xaml`（窗口和选择页共用） |
| 文件详情、备注与操作 | `Files/Workbench/Views/FileInspectorView.xaml` |
| 文件内容预览 | `Files/Preview/FilePreviewView.xaml` |
| 独立文件快速搜索 | `Files/Search/Windows/FileQuickSearchWindow.xaml` |
| 列表与卡片共用右键菜单 | `Files/Shared/Views/FileContextMenu.xaml` |
| 文件筛选、批量标签 | `Files/Workbench/Views/FileFiltersView.xaml`、`Files/Workbench/Views/FileBatchMetadataView.xaml` |
| 文件分类选择、更多菜单 | `Files/Workbench/Views/FileCollectionChoiceView.xaml`、`Files/Workbench/Views/FileMoreMenuView.xaml` |
| 文件轻面板 | `Files/Panel/FilePanelLayout.xaml` |
| 文件与文件夹收纳选项 | `Files/Intake/FileIntakeOptionsView.xaml`、`Files/Intake/FolderIntakeOptionsView.xaml` |
| 智能整理方式与预览 | `Files/SmartOrganization/Views/SmartOrganizationOptionsContent.xaml`、`Files/SmartOrganization/Views/SmartOrganizationPreviewContent.xaml` |
| 智能整理单项与批量父级 | `Files/SmartOrganization/Views/SmartSuggestionRow.xaml`、`Files/SmartOrganization/Views/SmartBatchParentEditor.xaml` |
| 规则页与规则卡片 | `Files/Rules/Views/RulesPage.xaml`、`Files/Rules/Views/RuleCard.xaml` |
| 规则编辑、条件与动作 | `Files/Rules/Views/RuleEditor.xaml`、`Files/Rules/Views/RuleConditionEditor.xaml`、`Files/Rules/Views/RuleActionEditor.xaml` |
| 监控位置页、位置卡片与权限编辑 | `Files/Locations/LocationsPage.xaml`、`Files/Locations/LocationCard.xaml`、`Files/Locations/LocationEditor.xaml` |
| 查重页、重复组与文件行 | `Files/Duplicates/Views/DuplicatesPage.xaml`、`Files/Duplicates/Views/DuplicateGroupCard.xaml`、`Files/Duplicates/Views/DuplicateMemberRow.xaml` |
| 查重扫描选项 | `Files/Duplicates/Views/DuplicateScanEditor.xaml` |
| 重复文件回收预览 | `Files/Duplicates/Views/DuplicateRecycleEditor.xaml`、`Files/Duplicates/Views/DuplicateRecycleGroup.xaml` |
| 操作／回收记录页与记录卡片 | `Files/Operations/Views/HistoryPage.xaml`、`Files/Operations/Views/HistoryRecordCard.xaml` |
| 改名与文件操作选项 | `Files/Operations/Views/RenameOptionsEditor.xaml`、`Files/Operations/Views/FileOperationOptionsEditor.xaml` |
| 文件操作执行预览与步骤 | `Files/Operations/Views/OperationPreviewEditor.xaml`、`Files/Operations/Views/OperationPreviewStep.xaml` |
| 通用动态表单窗口 | `Files/Shared/Views/FileForm.xaml` |
| 通用文本／选择／勾选字段 | `Files/Shared/Views/FileFormTextField.xaml`、`Files/Shared/Views/FileFormChoiceField.xaml`、`Files/Shared/Views/FileFormCheckField.xaml` |
| 工具页开关与空状态 | `Files/Shared/Views/ToolToggleSwitch.xaml`、`Files/Shared/Views/ToolEmptyState.xaml` |

同一个功能 XAML 中若同时包含列表和编辑区，运行时控制器会切换其 `Visibility`。编辑某个隐藏区域时，可用 `d:Visibility="Visible"` 预览目标区域，并将另一区域设为 `d:Visibility="Collapsed"`；`d:` 不改变运行行为。

桌面文件夹的独立卡片页在 `Files/DesktopFolders/Windows/DesktopFolderFilesWindow.xaml` 中维护完整布局、路径导航、子文件夹和文件模板；`Files/DesktopFolders/Design/DesktopFolderFilesDesignData.cs` 提供不读取磁盘的设计样例。该窗口同目录的 `.Navigation.cs` 管理目录层级，`.Session.cs` 管理窗口与浏览位置恢复，均不承担布局绘制。持久化按根文件夹节点使用独立设置键，每个浏览层级另存选中文件、筛选、分页与滚动位置。

桌面／悬浮模式共用 `DesktopFolderWindow.xaml` 与 `DesktopFolderStackView.xaml`，模式切换不更换造型。运行时挂接与屏幕拖动位于 `DesktopFolderWindow.Placement.cs`，原生窗口边界在 `Services/DesktopFolderDesktopHost.cs`。无参构造和设计器不会连接 Explorer 或创建原生窗口；原生访问有独立适配边界，离屏回归使用模拟句柄。

停靠标签 `DockHandle` 与原文件夹内容同在 `DesktopFolderWindow.xaml`，可通过 `d:Visibility` 单独预览。`.Docking.cs` 管理边缘吸附、延迟收起和设置恢复，`.Paging.cs` 处理滚轮与键盘翻页。快捷列表使用 `DesktopFolderLauncherDesignData.cs` 的内存样例，聊天文件卡片通过 `d:ItemsSource` 引用 `DesignResults` 内存样例；无参构造不读取用户文件。

停靠标签中的 `DockHandleName` 绑定真实 `FolderStack.FolderName`，图标、文本和箭头均在 XAML。桌面文件夹窗口高 430 DIP，底部不再有提示条。`.Arrangement.cs` 仅应用当前窗口内部的标签位置及透明避让区域，`FileDesktopFolderManager.Docking.cs` 协调同屏同侧窗口的悬停与标签刷新；`DesktopFolderDockLayout.cs` 保留输入屏幕位置，不再自动排列或移动窗口。前盖和名称标签共用拖动手势，实际屏幕位置只由用户拖动、必要吸边及位置恢复处理。

列表数据、聊天消息、动态菜单项等仍由 C# 根据真实数据生成或绑定；不要把数据库、网络、语音枚举、计时器或文件扫描放进布局的无参构造。界面中纯绘制原语（图标、颜色渐变、用量球）保留绘制代码，其容器和操作控件使用实际 XAML。

## 保持切换稳定

- 文件工作台每种页面保留固定实例。相同页面刷新只更新内容；切到另一页时一次替换页面，不先清空工作区。
- 文件行按身份增量同步，未变化的行与控件保持原实例；WPF `DataGrid` 在集合变化期间会访问当前项，因此不要在 `CollectionView.DeferRefresh()` 内修改其已绑定源集合。
- 文件页标题固定单行并显示省略号，完整名称放在提示中。筛选栏和位置网格在 `Measure` 阶段确定响应布局，不在首帧 `SizeChanged` 后二次改列。
- 异步建议、规则数量、图片结果只更新对应区域；丢弃已取消或过期结果，不让旧请求重建新页面。
- 保存侧栏状态等设置变更不会重建未变化的分类节点、文件行和详情。历史／回收记录保留搜索和分页状态。
- 备忘只有从编辑器返回列表时播放过渡，列表内切换分组停止残留动画。

## 验证入口

`FeatureXamlViewTests`、`DesktopDesignerLayoutTests`、`FileToolPageStabilityTests` 检查无服务布局加载；`FileWorkspaceStabilityTests` 检查连续切页、长标题、过期异步结果和实例复用。旧的保存、撤回、提醒、设置、聊天及文件操作回归仍需保留。

`StandaloneXamlDesignerTests` 另外读取原始 XAML、隔离应用资源，不运行页面根类的构造函数，检查独立预览的背景、文字和按钮模板；运行时用例检查宿主主题仍可动态传递。此检查将设计时声明转换为 WPF 属性进行离屏验证，不替代 Visual Studio 自身的设计器验证。

自动检查采用隔离数据和离屏 WPF；它们验证编译、布局和控件生命周期，不等同于已在每个 Visual Studio 版本内实际打开设计器。实际设计器需要先完成本项目生成并能加载对应 .NET/WPF 目标。
