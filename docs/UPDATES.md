# 开发者发布与更新网站部署说明

本文件供项目维护者使用，不随安装包分发。给普通用户的说明单独保存在[安装和更新说明](user/INSTALL_UPDATE.md)。

仅调整打包方式、附带说明或分发文件时，沿用当前正式版本号，不单列新版本。Visual Studio 发布会在新包生成成功后自动备份同版本旧包；命令行使用 `./scripts/Publish.ps1 -Repackage`。旧包保留在 `artifacts/release-backups/`，不覆盖个人数据。正式功能内容更新时再调整版本号和版本记录。

## 首版安装

正式版本从 1.0.0 开始；0.1.x、0.2.x 历史开发包保留在 RELEASE.md。

当前安装包位于 `artifacts/releases/1.0.2/Tuantuan-1.0.2-Setup.exe`。Windows 10 22H2（19045）或 Windows 11 x64，当前用户安装，无需单独安装 .NET。从 1.0.1 起可在安装向导中选择有写入权限的目录，后续升级默认沿用上次选择的位置。升级使用相同 AppId 和用户数据目录，禁止旧版本覆盖新版。安装器不会强制结束团团或家园，也不会删除个人数据。

默认程序目录：`%LOCALAPPDATA%\Programs\Tuantuan`，也可选择例如 `D:\Apps\Tuantuan`。团团数据：`%LOCALAPPDATA%\Tuantuan`。家园存档：`%LOCALAPPDATA%\TuantuanHome`。选择安装目录不会迁移个人数据，卸载保留后两者，重新安装可以继续使用。数据库结构升级沿用现有迁移逻辑：迁移前备份、事务失败回滚。

## 在 Visual Studio 一键生成完整安装包

1. 打开 `Tuantuan.slnx`，右键 **Tuantuan** 项目 → **发布**，选择 **TuantuanInstaller**。如果仍显示旧配置，关闭发布页后重新打开。旧 ClickOnce 配置已停用，备份在 `artifacts/legacy-publish-profiles`。
2. 正式内容升级时修改 `src/Tuantuan/Tuantuan.csproj` 的 `<Version>`；仅重打安装包时保持原版本号。在根目录 `CHANGELOG.md` 顶部添加对应版本的完整记录，然后保存全部文件。版本记录只维护这一份，程序和安装包使用同一份内容。
3. 发布前可在 **测试 → 测试资源管理器 → 运行所有测试** 中验证。VS 发布入口直接使用当前构建结果，不在发布过程中重复构建测试，生成清单如实记录 `testsRun=false`。
4. 点击 **发布**。VS 自包含发布主程序后自动打包桌面资源、运行时和许可证，生成完整安装包与 `latest.json`。不是 ClickOnce，也不是差分补丁。
5. 显示“成功发布”后，点击当前发布页的 **导航**（或 **目标位置**），打开 **安装包** 文件夹，里面的 `Tuantuan-<版本>-Setup.exe` 就是可双击安装的完整安装包。正式归档同时保存在 `artifacts/releases/<版本>/`。新安装和升级使用同一个安装包，同版本重打会先将旧包另存备份。

发布页显示“文件夹”是 VS 的发布入口类型；当前 **TuantuanInstaller** 配置会在文件发布完成后自动编译安装包，直接点击右上角 **发布** 即可，无需改成 ClickOnce 或另外寻找安装包选项。

不要在 VS 中改动发布配置的暂存目标目录。固定暂存目录为项目相对路径 `..\..\artifacts\visual-studio-publish\app\`，正式安装包仍按版本放入 `artifacts/releases/<版本>/`。发布页不再依赖版本变量展开；配置外部修改后请关闭并重新打开发布页。`TactileUI.Wpf` 作为依赖自动打包，`TactileUI.Gallery` 和 `Tuantuan.Tests` 不会装进正式程序。

## 本地运行更新网站

网站现在是解决方案中的 **Tuantuan.UpdateSite** ASP.NET Core 项目，不需要 Node.js。

1. 在 Visual Studio 中重新加载 `Tuantuan.slnx`。
2. 右键 **Tuantuan.UpdateSite** → **设为启动项目**。
3. 点击绿色运行按钮或按 **F5**（不调试可按 Ctrl+F5），会自动打开 `http://localhost:18765/`。
4. 调试模式下点 VS 的停止按钮即可停止网站。团团客户端仍是另一个独立的启动项目。

开发运行自动读取仓库中的 `artifacts/releases/`，网页与客户端升级地址均保持不变。如果之前运行过旧版 Node 网站，先停止旧网站释放 18765 端口。

仍需通过脚本运行时，可从项目根目录执行以下兼容入口；它现在启动同一个 .NET 网站项目：

```powershell
.\scripts\Start-UpdateSite.ps1
```

网站提供下载入口与版本记录。脚本运行时保持终端打开，按 Ctrl+C 停止；日常开发推荐直接在 VS 启动。

当前发行包不预置本机测试更新地址。维护者配置更新来源、运行网站后，在团团托盘菜单点 **应用升级**（或设置 → 系统），依次点 **检查更新 → 下载更新 → 安装更新并退出**。程序比较版本并校验下载长度和 SHA-256；草稿保存失败时不会启动安装；如旧版家园仍在运行，安装器会要求先退出。打开更新页不会自动联网。

以后网站改用局域网 IP 或正式域名时，发布者在 `src/Tuantuan/Tuantuan.csproj` 修改 `TuantuanUpdateManifestUrl` 后再发布；地址通过程序集元数据内置给新用户。开发者需要临时切换时可使用客户端的“高级设置”，已保存的自定义地址或显式停用设置保留。localhost 只指运行客户端的本机；给其他电脑使用的安装包应内置网站电脑的局域网 IP 或 HTTPS 地址。

网站只读取 `artifacts/releases/` 中已完成的正式安装包。在 VS 发布新版本后，网站及更新地址自动使用新版本；未完成的包、源码和个人数据不对外提供。

同一局域网的其他电脑访问时，运行 `.\scripts\Start-UpdateSite.ps1 -Lan`，把 localhost 换成网站电脑的私有 IPv4 地址，例如 `http://192.168.1.10:18765/latest.json`。如系统提示防火墙，只允许需要的专用网络；默认启动只接受本机访问。公网使用时应部署到 HTTPS 站点。

## 发布网站

右键 **Tuantuan.UpdateSite** → **发布** → 选择 **WindowsFolder** → **发布**。此操作发布网站，与 Tuantuan 项目的桌面安装包发布互相独立。

完整网站输出到 `artifacts/update-site-publish/`，包括 `Tuantuan.UpdateSite.exe`、运行时、`wwwroot`、`appsettings.json` 和 IIS 使用的 `web.config`。发布目录内双击 EXE 即可独立运行，不需要 Node.js，也不需要另外安装 .NET 运行时。

发布后的 `appsettings.json` 默认使用 `../releases` 作为安装包目录，即网站目录旁边的 `releases`；本机发布路径正好对应现有 `artifacts/releases`。部署到其他服务器时，复制完整网站目录，并将安装包按 `releases/<版本>/` 布置到这个独立目录，或将 `UpdateSite:ReleasesPath` 改成安装包存储的绝对路径。不要把个人数据或源码放进去。

正式网站不会自动打包桌面安装程序，也不会在重新发布网站时清空安装包目录。独立运行的监听地址在 `appsettings.json` 的 `Urls` 中设置，当前仅监听本机。IIS 部署可使用生成的 `web.config`，服务器仍需安装 ASP.NET Core Hosting Bundle 提供 IIS 模块；网站以独立站点根路径托管。

## 命令行发布（可选）

1. 修改 `src/Tuantuan/Tuantuan.csproj` 中的 Version：例如修复用 1.0.3，新增兼容功能用 1.1.0，重大不兼容改变用 2.0.0。每段为 0–65535 的整数，无前导零。
2. 在根目录 `CHANGELOG.md` 顶部新增对应版本的完整记录，不拆分精简版或开发版。安装包附带同一份完整文件，更新信息取其中当前版本的说明。安装和更新指南另用 `docs/user/INSTALL_UPDATE.md`，开发者打包与部署步骤留在本文。仅重打安装包时沿用当前正式版本并使用 `-Repackage`，旧包自动保留备份。
3. 首次准备打包工具时运行 `./scripts/Install-PackagingTools.ps1`。它从官方仓库下载固定 Inno Setup 6.7.3，核验发布者签名，以便携方式解压到项目 artifacts/tools。
4. 运行 `./scripts/Publish.ps1`。脚本校验版本记录，按锁文件还原依赖，运行完整测试，自包含发布，附带桌面资源和许可证，检查发布内容，然后编译安装包。
5. 对外目录 `artifacts/releases/<版本>/` 保留安装包、完整 `CHANGELOG.md`、用户版 `安装和更新说明.md`、`latest.json` 和 `SHA256SUMS.txt`；给普通用户发送安装包及两份说明即可。包含本机路径的 `release-manifest.json` 和测试报告仅留在本次 `artifacts/release-staging/<版本-标识>/` 下，不对外分发。明确交由人工验证时可运行 `./scripts/Publish.ps1 -SkipTests`；此时不生成测试报告，发布清单记录 testsRun=false。同一版本目录已存在时使用 `-Repackage`，新包完成后先备份旧目录，再更新发布目录。失败构建保留在暂存目录，修复后可重新运行。
6. 把安装包上传到网站，确认能完整下载，再最后替换网站的 `latest.json`。这样客户端不会先看到不存在的安装包。

编译器可以用 `-InnoCompiler` 指定。当前只发布桌面端，不读取相邻 TuantuanHome 项目的构建文件，不再接受 `-HomeDirectory` 或 `-HomeLicenseDirectory`。家园集成源码保留用于后续开发；现有存档仍保存在用户数据目录。覆盖安装只清理程序目录下的 `Home` 和 `licenses/Home`，不删除用户存档。

安装器隔离回归：运行 `./scripts/Test-Installer.ps1`，使用独立测试 AppId 和 artifacts 内安装目录，验证安装、修复、升级、拒绝降级、运行互斥和卸载保留外部数据。

## 网站只需静态文件

可用现有 IIS、Nginx 或其他静态文件服务，放置以下文件：

```text
/tuantuan/
  latest.json
  Tuantuan-1.0.0-Setup.exe
  Tuantuan-1.0.1-Setup.exe
```

在团团“设置 → 系统 → 应用更新”填写 `http://192.168.1.10/tuantuan/latest.json`。如果网站仅在这台电脑运行，也可以用 `http://localhost:8080/tuantuan/latest.json`；另一台电脑上的 localhost 指向它自己。局域网 HTTP 使用私有 IP（10.x、172.16–31.x、192.168.x），公网地址必须使用 HTTPS。HTTPS 更新信息不能指向 HTTP 安装包。

网站须允许静态下载 .json 和 .exe，分别返回 application/json 和 application/octet-stream；不要把 .exe 配置为服务器执行程序。latest.json 建议返回 `Cache-Control: no-cache`，带版本号的安装包可长期缓存。先在浏览器验证 JSON 与文件可访问，随后在团团点击检查更新。

脚本自动生成的 `latest.json` 协议如下（sha256 和 size 必须来自真实安装包，勿照抄占位值）：

```json
{
  "version": "1.0.1",
  "releaseDate": "2026-10-15",
  "notes": "本次版本的实际变化",
  "url": "Tuantuan-1.0.1-Setup.exe",
  "sha256": "安装包的64位SHA256十六进制值",
  "size": 123456789
}
```

url 可以是相对于 latest.json 的路径，也可以是允许的绝对地址。仅比当前程序版本大的版本会显示为更新。清单上限 64 KiB，安装包上限 1 GiB；客户端逐跳验证重定向，检查长度和 SHA-256，安装前再次校验文件。下载取消不会运行安装包。更新包缓存位于数据目录 updates。

当前为个人使用的未签名安装包；更新站点应由你控制。SHA-256 用于检查下载与清单是否一致，并非发布者数字签名。将来公开发布时可给安装包增加代码签名。

工具依据：[Inno Setup 官方下载](https://jrsoftware.org/isdl.php)、[便携工具模式](https://jrsoftware.org/ishelp/topic_technotes.htm)、[当前用户安装](https://jrsoftware.org/ishelp/topic_setup_privilegesrequired.htm)。中文安装语言文件来自官方仓库的 is-6_7_3 版本，保留原始署名。
