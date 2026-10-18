# 团团更新网站

标准 ASP.NET Core 10 网站，与桌面客户端在同一个 Visual Studio 解决方案中。无需 Node.js，也没有额外 NuGet 依赖。

## 在 Visual Studio 运行

打开 `Tuantuan.slnx`，右键 **Tuantuan.UpdateSite** → **设为启动项目** → 按 F5。浏览器会打开 `http://localhost:18765/`。停止调试即可停止网站。

开发环境的安装包目录在 `appsettings.Development.json` 中指定，默认自动读取仓库 `artifacts/releases/`。新增完整发布包后刷新页面即可看到新版本。

## 在 Visual Studio 发布

右键 **Tuantuan.UpdateSite** → **发布** → **WindowsFolder** → **发布**。输出在仓库的 `artifacts/update-site-publish/`，是 Windows x64 自包含网站。

复制整个发布目录后，在目录内运行 `Tuantuan.UpdateSite.exe`。默认监听 `http://localhost:18765`，可通过发布目录的 `appsettings.json` 修改 `Urls`。IIS 使用发布时生成的 `web.config`，服务器需要 ASP.NET Core Hosting Bundle。

生产配置的 `UpdateSite:ReleasesPath` 默认是网站目录旁边的 `../releases`，也可指定绝对目录。各版本按以下结构独立存放：

```text
releases/
  1.0.3/
    latest.json
    Tuantuan-1.0.3-Setup.exe
    SHA256SUMS.txt
```

网站发布不包含桌面安装包，也不会清空这个独立目录；避免将它放进 `wwwroot`。网站按独立站点根路径部署。

## 更新接口

- `/api/releases`：已完成版本的列表，按数字版本降序。
- `/latest.json`：客户端读取的最新版本清单，无可用版本时返回 404。
- `/releases/<版本>/<安装包>`：下载完整安装包，支持 GET 和 HEAD。

现有网页、客户端地址和升级协议保持兼容。普通用户只需在团团中点击“应用升级”；正式分发前，发布者统一设置客户端的 `TuantuanUpdateManifestUrl` 为网站的局域网 IP 或 HTTPS 域名。
