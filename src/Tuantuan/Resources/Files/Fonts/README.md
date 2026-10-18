# 文件助手原稿字体

这些字体与 `code_artifact.html` 的 Google Fonts 配置保持一致，供原生 WPF 控件使用。无需用户安装字体，也不通过浏览器加载字体。

| 字体 | 原稿字重 | 本地静态文件 |
| --- | --- | --- |
| Noto Sans SC | 400、500、600、700 | `NotoSansSC-{Regular,Medium,SemiBold,Bold}.ttf` |
| Plus Jakarta Sans | 500、600、700 | `PlusJakartaSans-{Medium,SemiBold,Bold}.ttf` |

原稿没有加载 Plus Jakarta Sans 400。CSS 在请求普通 400 字重的拉丁文字时会使用可用的 500，汉字仍使用 Noto Sans SC 400；这里也只包含原稿使用的字重，以保持这个匹配结果。

## WPF 引用

在项目文件中将字体声明为程序集资源，并将许可随发布产物保留：

```xml
<Resource Include="Resources\Files\Fonts\*.ttf" />
<Content Include="Resources\Files\Fonts\*-OFL.txt">
  <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
  <CopyToPublishDirectory>PreserveNewest</CopyToPublishDirectory>
</Content>
```

字体顺序与原稿相同：拉丁字母优先使用 Plus Jakarta Sans，汉字使用 Noto Sans SC。

```csharp
new FontFamily(
    new Uri("pack://application:,,,/Tuantuan;component/"),
    "./Resources/Files/Fonts/#Plus Jakarta Sans, ./Resources/Files/Fonts/#Noto Sans SC");
```

不要改成仅含字体名称的 `new FontFamily("Noto Sans SC")`：没有安装字体的电脑会回退到系统字体。

## 来源与处理

2026-10-15 从 Google Fonts 官方仓库下载：

- [Noto Sans SC 可变 TTF](https://github.com/google/fonts/blob/main/ofl/notosanssc/NotoSansSC%5Bwght%5D.ttf)
- [Plus Jakarta Sans 可变 TTF](https://github.com/google/fonts/blob/main/ofl/plusjakartasans/PlusJakartaSans%5Bwght%5D.ttf)

使用 fontTools 4.67.0 的 `varLib.instancer` 按上述字重生成静态实例，并更新标准字体名称表。保留完整字符、轮廓、hinting 与 OpenType 特性，没有做字符裁剪。Noto Sans SC 每个字重保留 31,036 个字形、30,890 个字符映射；Plus Jakarta Sans 每个字重保留 1,188 个字形、721 个字符映射。文件 SHA256 记录于 `sources.json`。

两套字体按 SIL Open Font License 1.1 分发，原许可证分别保存在 `Noto-Sans-SC-OFL.txt` 与 `Plus-Jakarta-Sans-OFL.txt`。

## 已执行的验证

使用独立 net10.0-windows WPF 程序将这七个 TTF 以同样资源路径嵌入程序集，检查所有字体请求的 `GlyphTypeface.FontUri`、实际字重和汉字/拉丁样本文字形。随后对中英混排文本进行 WPF 绘制，检查所有实际 `GlyphRun` 的字体 URI 均为嵌入的 pack 资源，确认两套字体都实际参与渲染，没有系统字体回退。

验证程序与截图位于 `artifacts/file-assistant-wpf/font-probe/`；静态字体生成脚本位于 `artifacts/file-assistant-wpf/font-source/build_static_fonts.py`。
