[CmdletBinding()]
param([string]$Version = '0.2.2')
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+([-.][a-zA-Z0-9]+)?$') { throw '版本号格式不正确' }
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$publishDirectory = Join-Path $workspaceRoot "artifacts\release\Tuantuan-$Version-win-x64"
$zipPath = Join-Path $workspaceRoot "artifacts\Tuantuan-$Version-win-x64.zip"
Push-Location $workspaceRoot
try {
    dotnet restore Tuantuan.slnx --runtime win-x64 --configfile NuGet.Config --locked-mode
    if ($LASTEXITCODE -ne 0) { throw '依赖还原失败' }
    dotnet test tests\Tuantuan.Tests\Tuantuan.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false --logger 'trx;LogFileName=release-tests.trx'
    if ($LASTEXITCODE -ne 0) { throw '测试失败，未打包' }
    dotnet publish src\Tuantuan\Tuantuan.csproj -c Release -r win-x64 --self-contained true --no-restore -o $publishDirectory -p:UseSharedCompilation=false -p:PublishSingleFile=false -p:PublishTrimmed=false -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw '发布失败' }
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\RUNNING.md') -Destination (Join-Path $publishDirectory '使用说明.md')
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\THIRD-PARTY.md') -Destination (Join-Path $publishDirectory '第三方说明.md')
    Copy-Item -LiteralPath (Join-Path $workspaceRoot 'docs\licenses') -Destination $publishDirectory -Recurse -Force
    $forbiddenFiles = Get-ChildItem -LiteralPath $publishDirectory -Recurse -File | Where-Object { $_.Extension -in '.cs','.xaml','.db','.trx' -or $_.Name -like '*reference*' }
    if ($forbiddenFiles) { throw '发布目录意外包含源码、参考或测试数据，拒绝打包' }
    Compress-Archive -LiteralPath $publishDirectory -DestinationPath $zipPath -Force
    Get-FileHash -LiteralPath $zipPath -Algorithm SHA256 | Format-List
} finally { Pop-Location }
