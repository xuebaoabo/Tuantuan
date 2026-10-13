[CmdletBinding()]
param([string]$BuildTag = (Get-Date -Format 'yyyyMMdd-HHmmss'))

$ErrorActionPreference = 'Stop'
if ($BuildTag -notmatch '^[a-zA-Z0-9-]+$') { throw 'BuildTag 只能包含字母、数字和连字符。' }
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$releaseRoot = Join-Path $workspaceRoot "artifacts\tactile-ui\release\$BuildTag"
if (Test-Path -LiteralPath $releaseRoot) { throw '拒绝复用已有发布目录；请使用新的 BuildTag。' }
New-Item -ItemType Directory -Path $releaseRoot | Out-Null

function Invoke-Dotnet([string[]]$Arguments, [string]$LogName) {
    $savedPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & dotnet @Arguments 2>&1 | Tee-Object -FilePath (Join-Path $releaseRoot $LogName)
        $commandExitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $savedPreference }
    if ($commandExitCode -ne 0) { throw "dotnet 失败，请检查 $LogName" }
}

Push-Location $workspaceRoot
try {
    # 依赖沿用缓存与锁文件；离线环境不把无法联网的漏洞审计写成已完成。
    Invoke-Dotnet @('restore','Tuantuan.slnx','-r','win-x64','--configfile','NuGet.Config','--locked-mode','-p:NuGetAudit=false') 'restore.log'
    Invoke-Dotnet @('test','tests\Tuantuan.Tests\Tuantuan.Tests.csproj','-c','Release','--no-restore','-p:UseSharedCompilation=false','--logger','trx;LogFileName=tactile-release.trx','--results-directory',(Join-Path $releaseRoot 'tests')) 'tests.log'
    $packageDirectory = Join-Path $releaseRoot 'nuget'
    Invoke-Dotnet @('pack','src\TactileUI.Wpf\TactileUI.Wpf.csproj','-c','Release','--no-restore','-p:UseSharedCompilation=false','-o',$packageDirectory) 'pack.log'

    $galleryDirectory = Join-Path $releaseRoot 'TactileUI.Gallery-0.1.0-win-x64'
    $tuantuanDirectory = Join-Path $releaseRoot 'Tuantuan-0.2.2-tactile-candidate-win-x64'
    Invoke-Dotnet @('publish','src\TactileUI.Gallery\TactileUI.Gallery.csproj','-c','Release','-r','win-x64','--self-contained','true','--no-restore','-p:UseSharedCompilation=false','-p:PublishSingleFile=false','-p:PublishTrimmed=false','-o',$galleryDirectory) 'gallery-publish.log'
    Invoke-Dotnet @('publish','src\Tuantuan\Tuantuan.csproj','-c','Release','-r','win-x64','--self-contained','true','--no-restore','-p:UseSharedCompilation=false','-p:PublishSingleFile=false','-p:PublishTrimmed=false','-o',$tuantuanDirectory) 'tuantuan-publish.log'

    $consumerDirectory = Join-Path $releaseRoot 'package-consumer'
    $consumerCache = Join-Path $releaseRoot 'package-consumer-cache'
    Invoke-Dotnet @('restore','samples\TactileUI.PackageSample\TactileUI.PackageSample.csproj','--source',$packageDirectory,'--force','--no-cache','-p:NuGetAudit=false',('-p:RestorePackagesPath=' + $consumerCache)) 'package-consumer-restore.log'
    Invoke-Dotnet @('build','samples\TactileUI.PackageSample\TactileUI.PackageSample.csproj','-c','Release','--no-restore','-p:UseSharedCompilation=false','-o',$consumerDirectory) 'package-consumer-build.log'
    & dotnet (Join-Path $consumerDirectory 'TactileUI.PackageSample.dll') --verify (Join-Path $releaseRoot 'package-consumer-verification.txt')
    if ($LASTEXITCODE -ne 0) { throw '独立 NuGet 包消费者运行失败。' }
    $galleryEvidence = Join-Path $releaseRoot 'gallery-evidence'
    $galleryProcess = Start-Process -FilePath (Join-Path $galleryDirectory 'TactileUI.Gallery.exe') -ArgumentList @('--verify', ('"' + $galleryEvidence + '"')) -WindowStyle Hidden -PassThru
    if (!$galleryProcess.WaitForExit(45000)) { $galleryProcess.Kill(); throw '发布版 Gallery 验证超时。' }
    if ($galleryProcess.ExitCode -ne 0 -or !(Test-Path (Join-Path $galleryEvidence 'verification.json'))) { throw '发布版 Gallery 独立运行验证失败。' }

    foreach ($directory in @($galleryDirectory, $tuantuanDirectory)) {
        Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\TACTILE_UI.md') -Destination (Join-Path $directory '视觉交互组件说明.md')
        Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\licenses') -Destination $directory -Recurse
        $forbidden = Get-ChildItem -LiteralPath $directory -Recurse -File | Where-Object {
            $_.Extension -in '.db','.sqlite','.sqlite3','.bak','.trx','.mp4','.webm','.cs','.xaml' -or
            $_.Name -match '(?i)(secret|api[-_]?key|reference|backup)' -or $_.Name -match '(?i)\.db-(wal|shm)$'
        }
        if ($forbidden) { throw "运行目录包含禁止分发的内容：$($forbidden.Name -join ', ')" }
    }
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\RUNNING.md') -Destination (Join-Path $tuantuanDirectory '使用说明.md')
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\THIRD-PARTY.md') -Destination (Join-Path $tuantuanDirectory '第三方说明.md')
    Compress-Archive -LiteralPath $galleryDirectory -DestinationPath "$galleryDirectory.zip"
    Compress-Archive -LiteralPath $tuantuanDirectory -DestinationPath "$tuantuanDirectory.zip"

    $manifest = foreach ($file in (Get-ChildItem -LiteralPath $releaseRoot -Recurse -File | Where-Object { $_.Extension -in '.exe','.dll','.nupkg','.zip' })) {
        [pscustomobject]@{ Path = $file.FullName.Substring($releaseRoot.Length + 1); Bytes = $file.Length; SHA256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    }
    $manifest | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $releaseRoot 'artifact-manifest.json') -Encoding utf8
    [pscustomobject]@{ BuildTag=$BuildTag; Workspace=$workspaceRoot; ReleaseRoot=$releaseRoot; Created=(Get-Date -Format o); TuantuanVersion='0.2.2'; LibraryVersion='0.1.0'; SelfContained=$true; Runtime='win-x64'; NuGetAudit='Not run: restricted network'; Status='Candidate; user acceptance pending' } | ConvertTo-Json | Set-Content (Join-Path $releaseRoot 'release.json') -Encoding utf8
    Write-Output "候选产物：$releaseRoot"
} finally { Pop-Location }
