# 运行包来源

- .NET 10 / WPF：Microsoft，MIT，运行包包含相应 runtime License/ThirdPartyNotices。
- Microsoft.Data.Sqlite 10.0.10：Microsoft，MIT。
- SQLitePCLRaw.bundle_e_sqlite3 3.0.5：Eric Sink，Apache-2.0；显式固定以替代默认有已知漏洞的原生 2.1.11 依赖。
- SQLite 3.53.4 原生包：SQLite / SourceGear 分发。实际依赖图见源码 packages.lock.json。
- 仓鼠 PNG：本次使用 OpenAI 内置 image_gen 根据用户提供的设计重新制作；来源、提示、母版、透明度检验见源码 docs/ASSETS.md 与 docs/visual/assets。
- 蓝色大肥鱼 PNG：作者 **YunYueSama**，来源 [codex-deepseek-pet](https://github.com/YunYueSama/codex-deepseek-pet)，固定版本 `7661c8b304c5400701f91da01b1a643a207331de`。按原始图集单元格拆帧、选取关键帧并映射团团状态，属于经过修改的适配。采用随附的“大肥鱼项目署名许可 1.0”（自定义许可，非 MIT）；完整 `LICENSE`、`ASSET_LICENSE.md`、`NOTICE.txt` 随资源复制到运行输出。未包含授权待核实的社区参考原图，许可不授予底层第三方角色、参考作品或标志的额外权利，也不代表 DeepSeek 官方授权。
- 三个短提示音：本项目脚本合成 PCM 音阶，没有使用外部录音或音乐。

未包含旧小棉代码、数据、PASS/Frozen 成果或外部模型。原始设计参考及测试资料不进入运行包。

官方说明：
https://learn.microsoft.com/dotnet/standard/data/sqlite/backup
https://learn.microsoft.com/dotnet/core/deploying/
https://www.nuget.org/packages/SQLitePCLRaw.bundle_e_sqlite3/3.0.5
