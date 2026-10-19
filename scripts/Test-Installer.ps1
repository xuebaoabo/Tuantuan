[CmdletBinding()]
param([string]$CompilerPath = '')

$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testRoot = [IO.Path]::GetFullPath((Join-Path $workspaceRoot 'artifacts\installer-tests'))
$runDirectory = Join-Path $testRoot ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$installDirectory = Join-Path $runDirectory 'installed'
$payloadDirectory = Join-Path $runDirectory 'payload'
$outputDirectory = Join-Path $runDirectory 'packages'
$logDirectory = Join-Path $runDirectory 'logs'
$dataDirectory = Join-Path $runDirectory 'simulated-user-data'
$testAppId = '{0C68AD6A-09D7-4939-B455-20C670F04E82}'
$testUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + $testAppId + '_is1'
$productionUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E897603-83A3-4E76-B24A-37744F4698B7}_is1'
$installerSource = Join-Path $workspaceRoot 'packaging\Tuantuan.iss'
$stepList = [Collections.Generic.List[object]]::new()
$failure = $null
$completed = $false
$startupBefore = $null
$productionBefore = $null
$hasCapturedUserState = $false
$minimumWindowsVersion = ''
$windowsVersionPolicyList = [Collections.Generic.List[object]]::new()

function Assert-TestPath([string]$Path) {
    $resolvedPath = [IO.Path]::GetFullPath($Path)
    if (!$resolvedPath.StartsWith($testRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "隔离路径越界：$resolvedPath"
    }
    return $resolvedPath
}

function Get-Installation([string]$KeyPath) {
    $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $key = $baseKey.OpenSubKey($KeyPath, $false)
        if ($null -eq $key) { return $null }
        try {
            return [pscustomobject]@{
                Version = [string]$key.GetValue('DisplayVersion')
                Directory = [string]$key.GetValue('InstallLocation')
                UninstallString = [string]$key.GetValue('UninstallString')
            }
        } finally { $key.Dispose() }
    } finally { $baseKey.Dispose() }
}

function Get-StartupValue {
    return [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run', 'Tuantuan', $null)
}

function Assert-InstalledVersion([string]$Version) {
    $installation = Get-Installation $testUninstallKey
    if ($null -eq $installation -or $installation.Version -ne $Version) {
        throw "隔离安装版本不正确，预期 $Version。"
    }
    $registeredDirectory = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($installation.Directory))
    if ($registeredDirectory -ne (Assert-TestPath $installDirectory)) { throw '隔离安装注册的目录不正确。' }
    if ((Get-Content -LiteralPath (Join-Path $installDirectory 'payload-version.txt') -Raw).Trim() -ne $Version) {
        throw "安装内容与预期版本 $Version 不一致。"
    }
}

function Invoke-InstallerStep([string]$Name, [string]$Executable, [bool]$ShouldSucceed, [bool]$IsUninstall = $false) {
    $executablePath = Assert-TestPath $Executable
    if (!(Test-Path -LiteralPath $executablePath -PathType Leaf)) { throw "缺少隔离安装程序：$executablePath" }
    $logPath = Join-Path $logDirectory ($Name + '.log')
    $argumentList = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/LOG="' + $logPath + '"'))
    if (!$IsUninstall) { $argumentList += '/DIR="' + (Assert-TestPath $installDirectory) + '"' }
    $started = [DateTimeOffset]::Now
    $process = Start-Process -FilePath $executablePath -ArgumentList $argumentList -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit(45000)) { throw "隔离安装步骤 $Name 超过 45 秒仍未退出（PID $($process.Id)），未强制结束。" }
        $exitCode = $process.ExitCode
    } finally { $process.Dispose() }
    $passed = if ($ShouldSucceed) { $exitCode -eq 0 } else { $exitCode -ne 0 }
    $stepList.Add([pscustomobject]@{
        Name = $Name; Started = $started.ToString('O'); ExitCode = $exitCode
        Expected = $(if ($ShouldSucceed) { 'success' } else { 'rejected' }); Passed = $passed; Log = $logPath
    })
    if (!$passed) { throw "隔离安装步骤 $Name 不符合预期，退出码 $exitCode，详情见 $logPath。" }
}

function Assert-UserStateUnchanged {
    if ((Get-StartupValue) -cne $startupBefore) { throw '正式团团的开机启动项发生变化。' }
    $productionAfter = Get-Installation $productionUninstallKey | ConvertTo-Json -Compress
    if ($productionAfter -cne $productionBefore) { throw '正式团团的安装注册信息发生变化。' }
}

New-Item -ItemType Directory -Path $runDirectory, $payloadDirectory, $outputDirectory, $logDirectory, $dataDirectory -Force | Out-Null
try {
    [void](Assert-TestPath $installDirectory)
    if (!(Get-Content -LiteralPath $installerSource -Raw).Contains('#define ProductId "' + $testAppId + '"')) {
        throw '安装脚本缺少规定的独立 TestMode AppId，拒绝运行。'
    }
    $minimumVersionMatch = [regex]::Match((Get-Content -LiteralPath $installerSource -Raw), '(?m)^MinVersion=(\d+\.\d+\.\d+)\r?$')
    if (!$minimumVersionMatch.Success) { throw '安装脚本缺少可验证的最低系统版本。' }
    $minimumWindowsVersion = $minimumVersionMatch.Groups[1].Value
    # These are declared version-policy checks, not Windows 10 runtime emulation.
    foreach ($case in @(
        @{ Version = '10.0.19045.6456'; Expected = $true },
        @{ Version = '10.0.19045.0'; Expected = $true },
        @{ Version = '10.0.22000.0'; Expected = $true },
        @{ Version = '10.0.26200.0'; Expected = $true },
        @{ Version = '10.0.19044.0'; Expected = $false },
        @{ Version = '6.1.7601.0'; Expected = $false }
    )) {
        $isAllowed = [version]$case.Version -ge [version]$minimumWindowsVersion
        $passed = $isAllowed -eq $case.Expected
        $windowsVersionPolicyList.Add([pscustomobject]@{ Version = $case.Version; Expected = $case.Expected; Allowed = $isAllowed; Passed = $passed })
        if (!$passed) { throw "安装门槛对 Windows $($case.Version) 的判断不符合兼容范围。" }
    }
    if ($CompilerPath.Length -eq 0) { $CompilerPath = Join-Path $workspaceRoot 'artifacts\tools\inno-6.7.3\ISCC.exe' }
    $CompilerPath = [IO.Path]::GetFullPath($CompilerPath)
    if (!(Test-Path -LiteralPath $CompilerPath -PathType Leaf)) { throw '未找到 Inno Setup 编译器。' }
    if ($null -ne (Get-Installation $testUninstallKey)) {
        throw '独立 TestMode AppId 已安装。请先通过其原有卸载器清理，避免覆盖另一轮隔离测试。'
    }
    $startupBefore = Get-StartupValue
    $productionBefore = Get-Installation $productionUninstallKey | ConvertTo-Json -Compress
    $hasCapturedUserState = $true
    $dataMarkerPath = Join-Path $dataDirectory 'keep-this-data.txt'
    $dataMarker = 'installer-test-data-' + [Guid]::NewGuid().ToString('N')
    Set-Content -LiteralPath $dataMarkerPath -Value $dataMarker -Encoding utf8
    foreach ($version in @('1.0.0', '1.0.1')) {
        Set-Content -LiteralPath (Join-Path $payloadDirectory 'payload-version.txt') -Value $version -Encoding utf8
        Set-Content -LiteralPath (Join-Path $payloadDirectory 'Tuantuan.exe') -Value ('ISOLATED TEST PAYLOAD ' + $version) -Encoding utf8
        $compilerArguments = @('/Qp', '/DTestMode', "/DAppVersion=$version", "/DPublishDir=$payloadDirectory", "/DOutputDir=$outputDirectory", $installerSource)
        & $CompilerPath @compilerArguments *> (Join-Path $logDirectory ("compile-$version.log"))
        if ($LASTEXITCODE -ne 0) { throw "隔离安装器 $version 编译失败。" }
    }
    $versionOne = Join-Path $outputDirectory 'Tuantuan-1.0.0-Setup.exe'
    $versionTwo = Join-Path $outputDirectory 'Tuantuan-1.0.1-Setup.exe'
    Invoke-InstallerStep '01-install-1.0.0' $versionOne $true
    Assert-InstalledVersion '1.0.0'
    Set-Content -LiteralPath (Join-Path $installDirectory 'payload-version.txt') -Value 'repair-needed' -Encoding utf8
    Invoke-InstallerStep '02-repair-1.0.0' $versionOne $true
    Assert-InstalledVersion '1.0.0'
    $legacyDocumentArray = @('TactileUI.Wpf.xml', 'Resources\Files\Fonts\README.md', 'Home\Tuantuan.Home_BackUpThisFolder_ButDontShipItWithYourGame\symbols.txt', 'Home\Tuantuan.Home.exe', 'Home\Tuantuan.Home_Data\globalgamemanagers', 'licenses\Home\LICENSE')
    foreach ($relative in $legacyDocumentArray) {
        $legacyPath = Assert-TestPath (Join-Path $installDirectory $relative)
        New-Item -ItemType Directory -Path (Split-Path -Parent $legacyPath) -Force | Out-Null
        Set-Content -LiteralPath $legacyPath -Value 'legacy development artifact' -Encoding utf8
    }
    Invoke-InstallerStep '03-upgrade-1.0.1' $versionTwo $true
    Assert-InstalledVersion '1.0.1'
    foreach ($relative in $legacyDocumentArray) {
        if (Test-Path -LiteralPath (Assert-TestPath (Join-Path $installDirectory $relative))) {
            throw "升级后仍保留旧开发资料：$relative"
        }
    }
    if ((Test-Path -LiteralPath (Join-Path $installDirectory 'Home')) -or (Test-Path -LiteralPath (Join-Path $installDirectory 'licenses\Home'))) { throw '升级后仍有已下线的家园运行目录。' }
    if ((Get-Content -LiteralPath $dataMarkerPath -Raw).Trim() -cne $dataMarker) { throw '升级清理影响了个人数据。' }
    Invoke-InstallerStep '04-reject-downgrade' $versionOne $false
    Assert-InstalledVersion '1.0.1'
    $runningMutex = [Threading.Mutex]::new($false, 'Local\Tuantuan.Setup.Test.Running')
    try {
        Invoke-InstallerStep '05-reject-running-install' $versionTwo $false
        Assert-InstalledVersion '1.0.1'
        Invoke-InstallerStep '06-reject-running-uninstall' (Join-Path $installDirectory 'unins000.exe') $false $true
        Assert-InstalledVersion '1.0.1'
    } finally { $runningMutex.Dispose() }
    Invoke-InstallerStep '07-uninstall-preserve-data' (Join-Path $installDirectory 'unins000.exe') $true $true
    if ($null -ne (Get-Installation $testUninstallKey)) { throw '卸载后 TestMode 注册项仍然存在。' }
    if (Test-Path -LiteralPath (Join-Path $installDirectory 'payload-version.txt')) { throw '卸载后安装的文件仍然存在。' }
    if (!(Test-Path -LiteralPath $dataMarkerPath) -or (Get-Content -LiteralPath $dataMarkerPath -Raw).Trim() -cne $dataMarker) {
        throw '卸载后安装目录外的模拟用户数据未完整保留。'
    }
    Assert-UserStateUnchanged
    $completed = $true
} catch {
    $failure = $_.Exception.Message
} finally {
    # 失败清理也只允许调用本轮隔离目录的卸载器；不手改注册表，不递归删除目录。
    if (!$completed) {
        try {
            $remaining = Get-Installation $testUninstallKey
            if ($null -ne $remaining -and [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($remaining.Directory)) -eq (Assert-TestPath $installDirectory)) {
                Invoke-InstallerStep '99-cleanup-isolated-installation' (Join-Path $installDirectory 'unins000.exe') $true $true
            }
        } catch { $failure += ' 清理未完成：' + $_.Exception.Message }
    }
    if ($hasCapturedUserState) {
        try { Assert-UserStateUnchanged }
        catch { $completed = $false; $failure += ' ' + $_.Exception.Message }
    }
    $report = [ordered]@{
        Completed = $completed; Created = [DateTimeOffset]::Now.ToString('O'); TestAppId = $testAppId
        RunDirectory = $runDirectory; InstallDirectory = $installDirectory; DataDirectory = $dataDirectory
        RealUserDataUsed = $false; Steps = @($stepList.ToArray()); Failure = $failure
        MinimumWindowsVersion = $minimumWindowsVersion; WindowsVersionPolicy = @($windowsVersionPolicyList.ToArray())
    }
    $reportPath = Join-Path $runDirectory 'result.json'
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding utf8
    Write-Output "安装器验证报告：$reportPath"
}
if (!$completed) { throw $failure }
