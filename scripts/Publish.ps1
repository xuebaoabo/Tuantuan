[CmdletBinding()]
param(
    [string]$Version,
    [string]$InnoCompiler,
    [string]$PublishedAppDirectory,
    [switch]$SkipTests,
    [switch]$Repackage
)
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
[xml]$project = Get-Content -LiteralPath (Join-Path $workspaceRoot 'src\Tuantuan\Tuantuan.csproj') -Raw -Encoding UTF8
$projectVersion = [string]$project.Project.PropertyGroup.Version
if (!$Version) { $Version = $projectVersion }
if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or $Version -ne $projectVersion) {
    throw '请先在 Tuantuan.csproj 中设置相同的三段正式版本号，例如 1.0.1。'
}
if (@($Version.Split('.') | Where-Object { [long]$_ -gt 65535 }).Count) { throw '版本号每段不能超过 65535。' }
$installationGuidePath = Join-Path $workspaceRoot 'docs\user\INSTALL_UPDATE.md'
$installationGuide = Get-Content -LiteralPath $installationGuidePath -Raw -Encoding UTF8
if ($installationGuide -match '(?i)(Visual Studio|Tuantuan\.slnx|\.csproj|artifacts[/\\]|scripts[/\\]|localhost|发布网站|部署|AppId)') {
    throw '面向用户的安装和更新说明中包含开发或部署内容。'
}
$changelogPath = Join-Path $workspaceRoot 'CHANGELOG.md'
$changelog = Get-Content -LiteralPath $changelogPath -Raw -Encoding UTF8
$releaseMatch = [regex]::Match($changelog, '(?ms)^## ' + [regex]::Escape($Version) + ' · (\d{4}-\d{2}-\d{2})\r?\n(.*?)(?=^## |\z)')
if (!$releaseMatch.Success) { throw 'CHANGELOG.md 缺少本版本的日期和版本记录。' }
$releaseDate = $releaseMatch.Groups[1].Value
[void][datetime]::ParseExact($releaseDate, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
if ($releaseMatch.Groups[2].Value.Trim().Length -gt 32768) { throw '本版更新说明超过客户端 32 KiB 字符限制。' }
if (!$InnoCompiler) {
    $candidateArray = @(
        (Join-Path $workspaceRoot 'artifacts\tools\inno-6.7.3\ISCC.exe'),
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )
    $InnoCompiler = $candidateArray | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (!$InnoCompiler -or !(Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) {
    throw '缺少 Inno Setup。先运行 scripts\Install-PackagingTools.ps1，或使用 -InnoCompiler 指定 ISCC.exe。'
}
$releaseDirectory = Join-Path $workspaceRoot "artifacts\releases\$Version"
if ((Test-Path -LiteralPath $releaseDirectory) -and !$Repackage) { throw "版本 $Version 已有安装包。如仅调整打包或说明，请使用 -Repackage 保留版本号并备份旧包；正式内容升级时再递增版本号。" }
if ($PublishedAppDirectory) {
    $PublishedAppDirectory = [IO.Path]::GetFullPath($PublishedAppDirectory).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $visualStudioPublishRoot = [IO.Path]::GetFullPath((Join-Path $workspaceRoot 'artifacts\visual-studio-publish')) + [IO.Path]::DirectorySeparatorChar
    if (!$PublishedAppDirectory.StartsWith($visualStudioPublishRoot, [StringComparison]::OrdinalIgnoreCase) -or
        !(Test-Path -LiteralPath $PublishedAppDirectory -PathType Container)) {
        throw '已有发布目录必须是本仓库 artifacts\visual-studio-publish 下的完整 Visual Studio 发布目录。'
    }
    $publishSourceArray = @(Get-Item -LiteralPath $PublishedAppDirectory) + @(Get-ChildItem -LiteralPath $PublishedAppDirectory -Recurse -Force)
    if (@($publishSourceArray | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        throw '已有发布目录不能包含目录链接或符号链接。'
    }
}
$stagingRoot = Join-Path $workspaceRoot ('artifacts\release-staging\' + $Version + '-' + [guid]::NewGuid().ToString('N'))
$publishDirectory = Join-Path $stagingRoot 'app'
$outputDirectory = Join-Path $stagingRoot 'output'
New-Item -ItemType Directory -Path $publishDirectory, $outputDirectory -Force | Out-Null
Push-Location $workspaceRoot
try {
    if (!$PublishedAppDirectory -or !$SkipTests) {
        & dotnet restore Tuantuan.slnx --runtime win-x64 --configfile NuGet.Config --locked-mode
        if ($LASTEXITCODE -ne 0) { throw '依赖还原失败。' }
    }
    if ($SkipTests) {
        Write-Output '已按 -SkipTests 跳过测试；发布前请在 Visual Studio 测试资源管理器中运行全部测试。'
    } else {
        & dotnet test tests\Tuantuan.Tests\Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --results-directory (Join-Path $stagingRoot 'tests') --logger 'trx;LogFileName=release-tests.trx'
        if ($LASTEXITCODE -ne 0) { throw '测试失败，未打包。' }
    }
    if ($PublishedAppDirectory) {
        Write-Output '使用 Visual Studio 已生成的自包含发布文件打包。'
        Get-ChildItem -LiteralPath $PublishedAppDirectory -Force | Copy-Item -Destination $publishDirectory -Recurse
    } else {
        & dotnet publish src\Tuantuan\Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o $publishDirectory -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false
        if ($LASTEXITCODE -ne 0) { throw '发布失败。' }
    }
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\user\QUICKSTART.md') -Destination (Join-Path $publishDirectory '使用说明.md')
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\user\THIRD-PARTY.md') -Destination (Join-Path $publishDirectory '第三方说明.md')
    Copy-Item -LiteralPath $changelogPath -Destination (Join-Path $publishDirectory 'CHANGELOG.md')
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\licenses') -Destination $publishDirectory -Recurse
    # Remove only known development documents from this checked staging directory.
    $stagingPrefix = [IO.Path]::GetFullPath($publishDirectory) + [IO.Path]::DirectorySeparatorChar
    foreach ($relative in @('TactileUI.Wpf.xml', 'Resources\Files\Fonts\README.md')) {
        $developmentDocument = [IO.Path]::GetFullPath((Join-Path $publishDirectory $relative))
        if (!$developmentDocument.StartsWith($stagingPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw '文档路径超出发布暂存目录。' }
        if (Test-Path -LiteralPath $developmentDocument -PathType Leaf) { Remove-Item -LiteralPath $developmentDocument }
    }
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\user\SILVER-DRAGON-NOTICE.txt') -Destination (Join-Path $publishDirectory 'Resources\Pet\SilverDragon\NOTICE.txt')
    # These two original characters keep runtime animation data; authoring provenance stays in source control.
    foreach ($relative in @('Resources\Pet\manifest.json', 'Resources\Pet\SilverDragon\manifest.json')) {
        $manifestPath = Join-Path $publishDirectory $relative
        $characterManifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $characterManifest.PSObject.Properties.Remove('source')
        $characterManifest.PSObject.Properties.Remove('emotionSymbols')
        $characterManifest | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
    }
    foreach ($relative in @('Home', 'licenses\Home')) {
        if (Test-Path -LiteralPath (Join-Path $publishDirectory $relative)) { throw "当前桌面安装包不能包含家园目录：$relative。请重新生成干净的发布文件。" }
    }
    $fileArray = @(Get-ChildItem -LiteralPath $publishDirectory -Recurse -File)
    $userDocumentArray = @('使用说明.md', '第三方说明.md', 'CHANGELOG.md', 'Resources\Pet\BlueFatFish\ASSET_LICENSE.md')
    $forbiddenArray = @($fileArray | Where-Object {
        $relativePath = $_.FullName.Substring($publishDirectory.Length + 1)
        $_.Name -eq 'Tuantuan.development' -or
        $_.Name -match '(?i)^(Tuantuan\.Home(?:\.|$)|UnityPlayer\.dll$|UnityCrashHandler.*\.exe$)' -or
        ($_.Extension -eq '.md' -and $relativePath -notin $userDocumentArray) -or
        $relativePath -match '(?i)(BackUpThisFolder_ButDontShipItWithYourGame|BurstDebugInformation_DoNotShip)' -or
        $_.Extension -in '.cs', '.xaml', '.db', '.db-wal', '.db-shm', '.sqlite', '.sqlite3', '.trx', '.pdb', '.log', '.user' -or
        ($_.Name -match '(?i)(testhost|\.Tests\.|^xunit|secrets|credentials|appsettings\.Development|^\.env|reference)') -or
        $_.FullName -match '(?i)[\\/](backups|profiles|TestResults|updates)[\\/]'
    })
    if ($forbiddenArray.Count) { throw ('发布目录包含源码、测试产物或用户数据：' + ($forbiddenArray.Name -join ', ')) }
    foreach ($relative in @('使用说明.md', '第三方说明.md', 'Resources\Pet\SilverDragon\NOTICE.txt')) {
        $document = Get-Content -LiteralPath (Join-Path $publishDirectory $relative) -Raw -Encoding UTF8
        if ($document -match '(?i)(artifacts[/\\]|src[/\\]Tuantuan|Visual Studio|--data-dir|generation-prompts|localhost:18765)') {
            throw "用户说明中仍包含开发信息：$relative"
        }
    }
    foreach ($relative in @('Tuantuan.exe', 'Tuantuan.dll', 'coreclr.dll', 'PresentationFramework.dll', 'e_sqlite3.dll', 'CHANGELOG.md')) {
        if (!(Test-Path -LiteralPath (Join-Path $publishDirectory $relative))) { throw "发布目录缺少 $relative。" }
    }
    $binaryVersion = (Get-Item -LiteralPath (Join-Path $publishDirectory 'Tuantuan.dll')).VersionInfo.FileVersion
    if ($binaryVersion -ne "$Version.0") { throw "程序集版本不一致：$binaryVersion。" }
    & $InnoCompiler /Q "/DAppVersion=$Version" "/DPublishDir=$publishDirectory" "/DOutputDir=$outputDirectory" (Join-Path $workspaceRoot 'packaging\Tuantuan.iss')
    if ($LASTEXITCODE -ne 0) { throw '安装包编译失败。' }
    $installerName = "Tuantuan-$Version-Setup.exe"
    $installer = Get-Item -LiteralPath (Join-Path $outputDirectory $installerName)
    if ($installer.Length -gt 1GB) { throw '安装包超过客户端 1 GiB 下载上限。' }
    $installerHash = (Get-FileHash -LiteralPath $installer.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $updateManifest = [ordered]@{
        version = $Version
        releaseDate = $releaseDate
        notes = $releaseMatch.Groups[2].Value.Trim()
        url = $installerName
        sha256 = $installerHash
        size = $installer.Length
    } | ConvertTo-Json -Depth 4
    if ([Text.Encoding]::UTF8.GetByteCount($updateManifest) -gt 64KB) { throw '更新清单超过客户端 64 KiB 上限。' }
    [IO.File]::WriteAllText((Join-Path $outputDirectory 'latest.json'), $updateManifest, [Text.UTF8Encoding]::new($false))
    "$installerHash  $installerName" | Set-Content -LiteralPath (Join-Path $outputDirectory 'SHA256SUMS.txt') -Encoding ascii
    Copy-Item -LiteralPath $changelogPath -Destination (Join-Path $outputDirectory 'CHANGELOG.md')
    Copy-Item -LiteralPath $installationGuidePath -Destination (Join-Path $outputDirectory '安装和更新说明.md')
    $inventory = @($fileArray | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($publishDirectory.Length + 1); size = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    [ordered]@{
        version = $Version
        builtAtUtc = [datetime]::UtcNow.ToString('o')
        sourceCommit = (& git rev-parse HEAD)
        sourceHasUncommittedChanges = [bool](& git status --porcelain)
        innoVersion = (Get-Item -LiteralPath $InnoCompiler).VersionInfo.FileVersion
        testsRun = !$SkipTests
        includesHome = $false
        files = $inventory
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $stagingRoot 'release-manifest.json') -Encoding utf8
    New-Item -ItemType Directory -Path (Split-Path -Parent $releaseDirectory) -Force | Out-Null
    # Both checked absolute paths stay beneath this repository's artifacts directory.
    $artifactRoot = [IO.Path]::GetFullPath((Join-Path $workspaceRoot 'artifacts')) + [IO.Path]::DirectorySeparatorChar
    foreach ($path in @($outputDirectory, $releaseDirectory)) {
        if (![IO.Path]::GetFullPath($path).StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) { throw '输出路径超出 artifacts。' }
    }
    if (Test-Path -LiteralPath $releaseDirectory) {
        if (!$Repackage) { throw '发布期间出现了同版本安装包，已停止替换。' }
        $backupRoot = Join-Path $workspaceRoot 'artifacts\release-backups'
        $previousReleaseDirectory = [IO.Path]::GetFullPath((Join-Path $backupRoot ($Version + '-' + [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N'))))
        if (!$previousReleaseDirectory.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) { throw '旧包备份路径超出 artifacts。' }
        New-Item -ItemType Directory -Path $backupRoot -Force | Out-Null
        Move-Item -LiteralPath $releaseDirectory -Destination $previousReleaseDirectory
        Write-Output "同版本旧包已备份：$previousReleaseDirectory"
    }
    Move-Item -LiteralPath $outputDirectory -Destination $releaseDirectory
    Write-Output "安装包：$(Join-Path $releaseDirectory $installerName)"
    Write-Output "网站更新信息：$(Join-Path $releaseDirectory 'latest.json')"
    Write-Output "SHA-256：$installerHash"
} finally { Pop-Location }
