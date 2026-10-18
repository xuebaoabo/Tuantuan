# 团团更新网站已迁移

网站现在是 [Tuantuan.UpdateSite](../../src/Tuantuan.UpdateSite/README.md) ASP.NET Core 项目。

在 Visual Studio 中将 **Tuantuan.UpdateSite** 设为启动项目，按 F5 运行；右键项目选择 **发布 → WindowsFolder** 可生成完整网站发布目录。无需 Node.js 或手动执行命令。

原有页面和角色图片已迁到 `src/Tuantuan.UpdateSite/wwwroot/`，更新接口与地址保持不变。旧 Node 入口保留在本机 `artifacts/legacy-update-site/` 作为迁移备份。
