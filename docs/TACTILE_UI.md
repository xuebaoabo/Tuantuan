# WPF 视觉交互组件库与团团接入交付记录

更新：2026-10-08（Asia/Shanghai）。状态：**候选交付，尚未通过用户集中验收，不标记模块 PASS。**

本记录集中维护使用方式、实现差距、测试、性能和验收证据。实际工作区为 `C:\Projects\Personal\Tuantuan`，没有 Git，不存在切换到另一份工作树。团团沿用 `net10.0-windows`、SDK `10.0.302` 和程序集版本 `0.2.2`；新库/Gallery 版本 `0.1.0`。未升级现有依赖。

**本次有效交付目录：** `C:\Projects\Personal\Tuantuan\artifacts\tactile-ui\release\20261008-visual-candidate05`。下文 `<BuildTag>` 均指 `20261008-visual-candidate05`。01/02 的还原诊断、03 的失败回归和04的共享阴影保留问题记录均被保留，不是最终交付包。

| 完成层次 | 本轮结论 |
|---|---|
| 源码 | 库、11个演示入口与团团真实接入已交付；视觉简化与未实现高级效果见第4节。 |
| 自动回归 | **1115/1115通过，0失败、0跳过**，包含原1094项及新增21项。 |
| 独立运行/包引用 | 发布版 Gallery 与独立 PackageReference 示例进程运行成功；检查真实控件、BAML资源、双向绑定和命令执行。 |
| 真实桌面操作 | 未执行完整鼠标/IME/多屏DPI/锁屏验收；仅自动控件操作和离屏证据。 |
| 用户集中验收 | 待验收，模块不标记 PASS。 |

## 1. 基线与资料

- 修改前源码/必要资源快照：`artifacts/tactile-ui/baseline/Tuantuan-0.2.2-before-tactile.zip`，共 514 个文件。
- 快照 SHA-256：`005FE75C46581BAFBDF4B9BC17386214180EAE8E107595F357FA1BD6809FB982`；逐文件哈希见同目录 `source-manifest.json`，工作区记录见 `baseline.json`。
- 已检查适用开发规范、实际解决方案、项目文件、最新进度报告、相关界面/测试，并应用用户指定的 `csharp-code-standards`。没有修改全局配置或技能开关。
- 指定的 `docs/tuantuan_ui_reference` 原先未展开；从项目已有 `docs/tuantuan_wpf_video_reference.zip` 原样解出。README **全文已读**，`frames` 的 **13 张 JPG 全部实际查看**。视频原始文件未提供，也未声称观看。参考内 0.1.8/99 测试是历史记录。
- 当前基线为 **1094/1094 自动测试通过，0 失败、0 跳过**；最新银龙、分组树、三态待办和既有其他功能保留。没有更改数据库结构、调度、备份恢复或角色状态逻辑。

## 2. 源码与产物位置

| 产物 | 位置 |
|---|---|
| 独立库源码及主题 | `src/TactileUI.Wpf/` |
| 独立 Gallery 源码 | `src/TactileUI.Gallery/` |
| 仅用 NuGet 的独立引用示例 | `samples/TactileUI.PackageSample/`（不加入主解决方案，不引用团团或库项目） |
| 本轮构建入口 | `scripts/Publish-TactileUI.ps1` |
| 本地 NuGet 包 | `artifacts/tactile-ui/release/<BuildTag>/nuget/TactileUI.Wpf.0.1.0.nupkg` |
| Gallery 自包含运行目录与 ZIP | 同一 BuildTag 下 `TactileUI.Gallery-0.1.0-win-x64/` 及同名 `.zip` |
| 团团自包含候选目录与 ZIP | 同一 BuildTag 下 `Tuantuan-0.2.2-tactile-candidate-win-x64/` 及同名 `.zip` |
| 产物来源/哈希/构建日志 | 同一 BuildTag 下 `release.json`、`artifact-manifest.json` 和 `*.log` |

发布沿用原 `win-x64`、自包含、非 single-file、非裁剪方式，使用**全新发布目录**。旧发布文件没有被覆盖。运行包不包含源码、演示数据库、用户数据库、备份、密钥或参考视频。Gallery 演示值只在内存中存在；团团包仍使用原持久化逻辑。库无第三方包依赖，WPF BAML 主题在 DLL 中，不需要旁置 XAML。包只保存在本地，未上传公共源。

## 3. 构建、运行与引用

在工作区 PowerShell 中：

```powershell
dotnet build Tuantuan.slnx -c Release -p:UseSharedCompilation=false
dotnet run --project src/TactileUI.Gallery -c Release
dotnet run --project src/Tuantuan -c Release -- --data-dir "C:\Temp\Tuantuan-acceptance" --open notes
```

`--data-dir` 是团团已有参数。验收使用新建的隔离目录；不应把用户正式数据复制进 Gallery 或发布包。日常使用直接运行候选目录的 `Tuantuan.exe`，会沿用原正式数据目录。

完整复建并生成新的唯一候选目录：

```powershell
powershell -NoProfile -File scripts/Publish-TactileUI.ps1 -BuildTag my-validation-001
```

脚本运行完整回归、打包、自包含发布、独立包消费验证及发布版 Gallery 验证，已有同名目录会拒绝复用。当前受限网络无法完成 NuGet 在线漏洞审计，发布脚本仅在本次 restore 使用 `NuGetAudit=false`，没有修改全局 NuGet 配置；这不表示漏洞审计通过。测试宿主若被环境阻断，应解决本地进程通信权限，不能跳过测试制造通过。

第三方 WPF 项目只需本地包引用：

```powershell
dotnet add MyWpfApp.csproj package TactileUI.Wpf --version 0.1.0 --source "<本次发布目录>\nuget"
```

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="TactileUI.Wpf" Version="0.1.0" /></ItemGroup>
</Project>
```

主题按窗口或局部资源合并，原生控件使用显式键：

```xml
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:ui="clr-namespace:TactileUI.Wpf;assembly=TactileUI.Wpf">
  <Window.Resources>
    <ResourceDictionary><ResourceDictionary.MergedDictionaries>
      <ResourceDictionary Source="/TactileUI.Wpf;component/Themes/SoftGlass.xaml" />
    </ResourceDictionary.MergedDictionaries></ResourceDictionary>
  </Window.Resources>
  <ui:SurfaceCard Padding="16" ui:Motion.IsEnabled="{Binding HasAnimation}">
    <StackPanel>
      <Button Content="保存" Style="{StaticResource Tactile.Button}" Command="{Binding SaveCommand}" />
      <CheckBox Content="声音" Style="{StaticResource Tactile.Switch}" IsChecked="{Binding HasSound, Mode=TwoWay}" />
      <ui:LiquidSelector ItemsSource="{Binding Filters}" SelectedItem="{Binding SelectedFilter, Mode=TwoWay}" />
    </StackPanel>
  </ui:SurfaceCard>
</Window>
```

库不会替换宿主全局 `Button/TextBox/Window` 样式。团团在自己的资源字典中主动选择库模板，并映射浅/深色语义色。颜色、圆角、间距、阴影和时长以 `Tactile.*` 资源集中覆盖，完整键见库 README 与 `SoftGlass.xaml`。

命令由宿主提供：

```csharp
palette.ItemsSource = new[]
{
    new CommandItem("打开备忘", "打开宿主已有备忘", viewModel.OpenNotesCommand, keywords: "notes 便签")
};
palette.Open(); // 宿主负责放置/显示面板与局部 Ctrl+K 路由
```

`CommandPalette` 接收 `ItemsSource`、`Query`、`IsOpen`、可选 `ResultTemplate`；`CommandItem` 保留 `ICommand` 和参数。实际执行前再次检查 `CanExecute`，先关闭/归还焦点再执行宿主命令。库不吞掉宿主执行异常或返回假成功，宿主应使用自己的错误提示边界；团团已经接到原错误处理。IME 组合/提交周期不会执行命令。默认不注册任何全局快捷键。

独立样例复验：

```powershell
dotnet restore samples/TactileUI.PackageSample --source "<本次发布目录>\nuget" -p:NuGetAudit=false
dotnet run --project samples/TactileUI.PackageSample -c Release --no-restore
```

这个样例是 `PackageReference`，不存在 `ProjectReference`，使用独立本地包缓存。发布脚本还运行 `--verify` 检查主题、真实控件、双向数值绑定及宿主命令调用。

## 4. 十一种交互对照

这里的“完整实现”指所述二维操作语义齐备，**不表示参考视频逐像素还原或实机验收通过**。所有条目均有 Gallery 中可操作的真实控件入口。

| 效果 / Gallery 入口 | 等级 | 已实现与参考差距 |
|---|---|---|
| 01 实体按键 / 触感与数值 | 完整实现 | Button 分层表面、悬停抬起、2px 按压凹陷、弹性回弹、禁用/焦点；持续选中由 Toggle 单独表达。内凹使用渐变层，不声称 CSS inset 阴影。 |
| 02 旋钮调值 / 触感与数值 | 完整实现 | RangeBase 真 Value、拖动捕获/取消、刻度吸附、上下限、亮弧/刻度、键盘/滚轮，精确输入与进度联动；拖动为横/纵位移映射，不是物理旋转阻尼模拟。 |
| 03 开关通电 / 触感与数值 | 简化实现 | CheckBox/ToggleButton 真勾选、滑块弹性和通电颜色；关联示例颜色即时同步，没有全模块灰度渐变。 |
| 04 机械数字 / 触感与数值 | 简化实现 | 每位独立裁剪滚动、低位更快、过冲回弹、进位/负号/分隔符；快速重入从上次目标字符重新滚动，未跟踪每个滚筒的连续角位置。 |
| 05 卡片抽拉 / 触感与数值下部 | 简化实现 | 专用 Thumb、阈值不足回弹、超过展开、Esc 取消、点击替代、后层下沉/回弹、真编辑详情；后两层是堆叠装饰，不是多条数据可选卡。 |
| 06 液态高亮块 / 液态与展开 | 完整实现 | 一枚共享指示器平移、沿方向拉伸、落位，支持非等宽项、连续选择和原 ListBox 键盘语义。 |
| 07 鼠标跟随光 / 液态与展开 | 简化实现 | 裁剪在卡片内的径向弱光、移出复位；不做 3D 倾斜或逐段边缘聚光。编辑区域保持稳定。 |
| 08 模块就地展开 / 液态与展开 | 简化实现 | 同一摘要/详情实例切换与有限过渡，编辑内容不销毁，其他入口保持；没有底部其它模块缩略带，也没有完整连续几何变形。 |
| 09 水滴融合筛选 / 液态与展开 | 完整实现（几何融合） | 胶囊几何并集、曲线桥肩、颈部连续变细至断开、反向融合。真实选中立即生效；提供慢动作滑条观察中间态。不是普通按钮平移，也不是光学折射或标量场 shader。 |
| 10 命令面板 / Ctrl+K 或命令与 Dock | 简化实现 | 本地搜索/匹配高亮/禁用判断/方向键/Enter/Esc/组合输入保护/焦点归还；背景压暗，未做整面板后方场景模糊。 |
| 11 玻璃 Dock / 命令与 Dock | 完整实现（样式玻璃） | 图标当前与邻项按距离放大，名称 Tooltip，选中点，ListBox 方向键；保留内容安全空间，不替换团团轮盘。 |

### 材质边界

| 模式 | 实际行为 |
|---|---|
| 样式玻璃 | 默认模式，半透明填充、描边、高光、有限阴影；不采样桌面。团团本轮使用此模式。 |
| 应用内背景模糊 | Gallery 材质页真实 `VisualBrush` 采样独立背景 Visual，仅装饰层 BlurEffect，前景文字/输入不模糊。必须同视觉树且不得包含卡片；不满足时明确降级。布局移动会重算采样矩形；只有 RenderTransform 移动时宿主须调用 `RefreshBackdrop()`。 |
| 系统背景材质 | **条件降级到样式玻璃**。核对到角色/轮盘为透明窗、功能卡片为独立不透明原生窗；没有为特效改变它们。当前版没有 DWM 背景实现，也不把运行系统支持该 API 等同于已启用。 |
| 液态折射 / 3D 透视倾斜 | 未完成，本版不提供。 |

系统背景 API 的最低要求为 Windows 11 Build 22621，且是窗口级能力；这不保证团团当前承载可直接套用。[Microsoft DWM 文档](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type)。WPF 透明窗口的形状/WindowStyle 约束见 [AllowsTransparency](https://learn.microsoft.com/en-us/dotnet/api/system.windows.window.allowstransparency?view=windowsdesktop-10.0)。

## 5. 团团真实接入与保护边界

| 位置 | 实际接入 |
|---|---|
| `Resources/Styles.xaml`、`SettingsStyles.xaml` | 原新建/保存/确认/稍后等按钮继承显式库模板；设置开关用原 IsChecked 与保存逻辑。原状态/错误信息保留。 |
| `Features/Shared/Cards/CardWindow.cs` | 功能卡片 SurfaceCard 样式玻璃、原尺寸/缩放/原生窗口逻辑、头部搜索入口；筛选工厂返回 LiquidSelector，仍接原 SelectionChanged。 |
| `Features/Notes/NotesWindow.cs` | 真备忘摘要弱跟随光；原右侧编辑区短展开/收回，同一个正文控件和分组树，保留保存失败处理、草稿、滚动与焦点。返回延迟焦点仅在窗口仍活跃时执行。 |
| 待办/提醒筛选与通知 | 共享选择块对应原真实过滤；三态待办、稍后/确认仍调用原数据操作，没有动画完成回调触发业务。 |
| `Desktop/Appearance/SystemSkin.cs` | 将组件 token 映射为当前浅深色与功能强调色，编辑区保持足够实底。 |
| `App.xaml.cs`、`Desktop/Commands/LocalCommandWindow.cs` | 局部 Ctrl+K；10 项真实命令：打开/新建备忘、待办、提醒，未确认提醒、设置、快捷键设置、皮肤设置。仅调用已有入口，不做 AI/外部执行。 |
| 原“播放短动作”设置 | 同步控制库动效；运行中关闭立即取消新增活动过渡并落到当前状态。 |

保留角色素材、角色状态、轮盘、托盘、所有独立卡片、声音与既有数据行为。没有加入新的聊天/翻译/Agent 功能。现存聊天、翻译等源码不删除；库和 Gallery 均不引用这些业务程序集。长业务列表原组织方式未重构，也未宣称增加分页/虚拟化。FusionFilter、LiquidSelector、Dock 仅用于少量导航项，不应当作大数据列表。

新增动画无常驻计时器或 `CompositionTarget.Rendering` 订阅。按钮/开关的属性监听仅在 Loaded 时注册、Unloaded 时解除；各自控件在卸载/关闭动效时清理动画和排队 Dispatcher 操作。动画不写数据库、不决定提醒时间，不触发重复保存。

## 6. 验证证据与限制

- 基线全量：`artifacts/tactile-ui/baseline/test-results/baseline-release-local.trx`，1094/1094。两次沙箱运行因 testhost 进程通信超时，0 条执行；获准本地运行后全部通过，因此归为环境限制，而非旧用例失败。
- 新增回归集中于既有测试工程：`TactileLibraryTests.cs`、`TactileCommandTests.cs`、`TactileIntegrationTests.cs`，覆盖阈值取消、资源加载/卸载、低动效即时落位、融合连接/收颈/断裂、真实过滤/保存/提醒操作、中文组合事件、CanExecute 与异常边界。
- 开发定向接入 104/104 通过。开发中主题资源与冻结变换问题已修复；失败日志/TRX 保留在本轮 evidence，未删除或弱化原测试。
- 发布全量结果、构建/包消费结果以本次 `<BuildTag>/tests/tactile-release.trx`、`tests.log`、`package-consumer-verification.txt` 为准。
- 最终全量为 1115/1115。唯一需要调整的旧测试是 `VisualLayoutTests` 的旧 `Border` 固定下标定位：改为定位新 `SurfaceCard`；原无模糊、正文边界、角色不遮挡输入/状态等断言均保留，并增加样式玻璃模式断言。没有删除、跳过或弱化旧用例。
- 本地包检查包含 README、XML API文档和 `lib/net10.0-windows7.0/TactileUI.Wpf.dll`；只有 WPF 框架引用，无业务/SQLite依赖。两个发布目录共 1028 个文件，禁止分发项扫描为 0。脚本尾部元数据写入曾遇 Windows PowerShell 5 不支持 `Path.GetRelativePath`，已改为安全相对路径截取并补齐元数据；本次编译/测试/发布/包消费本身均成功。
- Gallery 独立进程 `--verify <输出目录>` 运行真实 WPF Window（屏幕外、不激活），检查四页、数值绑定、真命令、禁用拒绝、展开与收回、融合中间几何、关闭动效。系统为 Windows NT 10.0.26200、WPF RenderTier 2、.NET 10.0.10；它仍是**自动控件交互与离屏渲染**，不代表真实用户鼠标、IME 或桌面合成验收。
- 截图：修改前 `artifacts/tactile-ui/baseline/before-reproducible/`，修改后及性能路径见下节；Gallery 发布证据位于 `<BuildTag>/gallery-evidence/`。已实际查看 Gallery 四页、命令面板与融合中间帧，不能把这些截图当作动态输入验收。
- 无HWND的团团布局截图不会触发Loaded事件，因此开关滑块位置/共享指示器等Loaded后行为不由这些图证明；Gallery屏幕外Window进程触发了Loaded并验证其正常显示。两种证据不可混用。
- 本轮没有可用的原生桌面操作/录屏工具，未录制真实桌面视频。没有将帧图拼成视频冒称运行录屏。动态验收使用 Gallery 的真实按钮、拖动和慢动作入口。

### 性能口径

可复跑工具：`artifacts/tactile-ui/baseline/Run-OffscreenEvidence.ps1`。同条件为随机隔离目录、30 备忘 + 30 待办 + 30 提醒、96 DPI、浅色、每种卡片 2 轮热身 + 12 轮构造/布局/渲染/关闭，以及关闭后的 10 秒空闲观察。保留原始采样、程序集 SHA-256、进程内存/句柄与分配量。

这是离屏 UI 构造/渲染成本比较；不是桌面帧率、GPU 帧时间、真实桌宠常驻空闲 CPU、多屏或锁屏性能测试。开启窗口动画的开销不由这个 harness 的数字证明。与其它编译/测试并发时壁钟值存在噪声；以实际记录报告差异，不预报 60fps。

最终测量在停止构建与回归后顺序执行 baseline→candidate05，输入为**本次运行包内程序集**。原始证据集中于 `artifacts/tactile-ui/baseline/candidate05-evidence/`，汇总为 `comparison.json`；`before-performance` 与 `after-performance` 各含浅深主题/编辑状态的10张对照PNG及完整采样。

| 30条各类数据 / 每卡12轮 | 基线中位数 | 候选中位数 | 变化 | 平均线程分配量（基线→候选） |
|---|---:|---:|---:|---:|
| 备忘构造/布局/渲染/关闭 | 86.65 ms | 108.11 ms | +24.77% | 7.33→8.25 MiB（+12.44%） |
| 待办构造/布局/渲染/关闭 | 116.07 ms | 117.87 ms | +1.55% | 9.13→9.30 MiB（+1.88%） |
| 提醒构造/布局/渲染/关闭 | 81.92 ms | 79.01 ms | −3.56% | 5.16→5.18 MiB（+0.33%） |

**已知性能成本：备忘摘要在该离屏场景增加约25%的构造/渲染时间，不能宣称无性能回退。** 提醒本轮中位数下降也不能解读为普遍提速。此结果尚不能换算成用户操作帧率；真实桌面动画与较大数据量仍需验收。关闭卡片后10秒的测试进程CPU为基线3.031 CPU秒→候选2.953 CPU秒（24逻辑处理器下整机比例1.262%→1.230%），它包含WPF测试宿主的剩余工作，不是桌宠常驻CPU。

另以3轮热身后运行100轮，每轮各构造/布局/渲染/关闭备忘、待办、提醒一次，共300张卡：

| 50轮→100轮，全GC后 | 基线 | 候选 |
|---|---|---|
| 托管字节 | 3,409,696→3,409,088 | 2,923,192→3,135,208 |
| PrivateBytes | 70,541,312→69,799,936 | 75,952,128→82,669,568 |
| 句柄 | 440→440 | 439→439 |
| 当前批150个关闭窗的弱引用存活 | 0→0 | 0→0 |
| Application.Windows | 0→0 | 0→0 |

该有限观察未发现关闭窗口被保留；候选仍有6,717,440字节PrivateBytes及212,016字节托管内存增加，不能宣称原生内存完全稳定或长期无泄漏。此表基线复用同一不可变基线程序集的早前100轮记录（路径保留于 `comparison.json`），候选使用最终05运行包复测。它没有HWND，不能覆盖Loaded订阅。命令窗口已复验浅/深色500×410和最小340×340：最小尺寸结果区底部y269、提示区始于y281，没有重叠，证据见同目录 `commands/`。

另外使用**最终NuGet包、全新包缓存、一个屏幕外不激活的真实HWND**重复100批Loaded→Unloaded，每批8个标准反馈控件和7个自定义控件；未在宿主中补任何Freeze调用，也没有额外等待来掩盖保留。50→100批卸载根存活数0→0，托管字节2,842,824→2,857,544（+14,720），PrivateBytes145,494,016→147,013,632，句柄919→920。标准控件每批均验证Loaded建立订阅、Unloaded解除订阅，详见 `loaded-lifecycle/loaded-lifecycle.json`。它证明本次有限自动生命周期路径，不等于真实鼠标、IME或长期内存验收。

开发候选04在相同探针中每批50个卸载根全部保留，已通过分组对照定位到共享的未冻结 `Tactile.Shadow`。在主题中冻结静态阴影后，最终05原探针复验归零；没有改动已正确解绑的描述符机制。旧失败及冻结对照仍在 `candidate04-evidence/loaded-lifecycle`、`loaded-groups` 中保留。新增回归同时验证阴影冻结和单实例克隆修改不会影响其它实例。

最终运行包指纹：团团 `5582F522D204965649F407CE34D172453B8AFF430E9ECF5883B8F33C694452E3`；库 `AC47D9419143C631C979CC07BBB840697855CB8BC79C4BC318052F64F8128BEC`。NuGet中非RID构建库指纹为 `AE86D100FDAE8E0DE1419985636AE3B27A2EA12A80465B2C5DB657DF6008261E`；构建配置不同，因此分别核验，不拿旧开发目录冒充本次产物。

## 7. 集中实机验收清单（均待用户验收）

1. 使用隔离 `--data-dir` 开启候选版；核对原角色、轮盘、托盘、备忘/待办/提醒/设置/声音入口与多分组不丢失。
2. 新建并保存中文备忘，摘要→详情→返回→重开；确认正文、草稿、滚动/选字/光标、失败状态仍正确。查看其他卡片时不被延迟焦点抢回。
3. 三态待办与多条件过滤立即对应真实记录；重启确认持久化。提醒分别点“稍后”和“确认”，核对一次操作只执行一次。
4. 按 Ctrl+K 搜索中文、空格/鼠标选择输入法候选，确认候选不执行命令；再用方向键/Enter执行真实入口；Esc/关闭按钮归还原焦点。应用失焦时 Ctrl+K 不拦截其他应用。
5. Gallery 逐项点击/拖动/切换/连续改值。抽拉不到阈值回弹、Esc取消、超过阈值展开，输入框选字不启动拖动。观察融合完整连接→细颈→分离→反向合并。
6. Tab/Shift+Tab、方向键、Home/End、Enter/Esc、滚轮与禁用态；关闭按钮焦点按 Enter 只关闭。连点命令不重复执行。
7. 动效运行中关闭“播放短动作”/Gallery“开启动效”；检查立即落到最新状态，反复打开关闭 100 轮无持续增长或关闭后残留动画。
8. 100%、125%、150%、200% DPI，多屏跨屏、屏幕四角/边缘，窗口拖动/拉伸、透明区域命中、锁屏/恢复；正文、候选窗与编辑光标清楚。
9. 实测真实桌面空闲 CPU、交互帧时间、内存/句柄，与相同用户数据量的基线比较；干净 Windows 上解压两个自包含目录分别运行。

## 8. 回滚

不使用破坏性重置。关闭自己要替换的候选实例，先另外保存本轮之后的用户修改。将基线 ZIP 解压到新的恢复目录，对照 `source-manifest.json` 核验并比较需要还原的旧文件；有后续修改时人工合并。不要把快照直接覆盖到仍在开发的工作区。

本次新增库/Gallery/样例/构建脚本可移到独立归档目录；恢复原 `Tuantuan.slnx` 和相关原应用文件即可撤销接入。快照内不含正式用户数据库，本轮没有更改 schema；回滚源码不应删除或回退用户数据库。旧发布目录仍可使用，但应注意其功能较当前源码更旧，不应把它当作本轮构建产物。
