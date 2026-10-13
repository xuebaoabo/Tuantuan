[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][int]$TargetProcessId,
    [ValidateRange(0, 7200)][ValidateScript({ $_ -eq 0 -or $_ -ge 10 })][int]$DurationSeconds = 60,
    [ValidateRange(1, 30)][int]$IntervalSeconds = 2,
    [string]$Scenario = '仅桌宠空闲；无模型调用',
    [string]$DpiDescription = '未提供；需在实测记录中补充显示器缩放比例',
    [string]$DataScale = '未提供；需记录备忘、待办、提醒和未确认发生项数量',
    [string]$DataDirectory,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $workspaceRoot 'artifacts'))
$targetProcess = Get-Process -Id $TargetProcessId
$executablePath = [IO.Path]::GetFullPath($targetProcess.Path)
if ($targetProcess.ProcessName -ne 'Tuantuan' -or -not $executablePath.StartsWith($artifactRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '只能测量本工作区 artifacts 下已经启动的 Tuantuan 发布进程；不会启动、关闭或操作任何应用。'
}
$publishDirectory = Split-Path -Parent $executablePath
$runtimeConfigPath = Join-Path $publishDirectory 'Tuantuan.runtimeconfig.json'
if (-not (Test-Path -LiteralPath (Join-Path $publishDirectory 'coreclr.dll')) -or -not (Test-Path -LiteralPath (Join-Path $publishDirectory 'hostfxr.dll')) -or -not (Test-Path -LiteralPath $runtimeConfigPath)) {
    throw '该目录不具备自包含发布文件，拒绝将开发运行结果当作正式发布测量。'
}
$runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
if (-not $runtimeConfig.runtimeOptions.includedFrameworks) {
    throw 'runtimeconfig 未声明 includedFrameworks；请先使用 dotnet publish -c Release --self-contained true 发布。'
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $artifactRoot 'performance'
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $OutputDirectory.StartsWith($workspaceRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '性能输出目录必须位于当前工作区，避免向未指定系统位置写入。'
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

if (-not ([System.Management.Automation.PSTypeName]'TuantuanMeasurement.NativeWindows').Type) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace TuantuanMeasurement
{
    /// <summary>当前桌面可枚举的进程 HWND 数量；不是 WPF 视觉控件数量。</summary>
    public sealed class WindowCounts
    {
        public int TopLevel;
        public int VisibleTopLevel;
        public int Child;
        public int MessageOnly;
        public long ForegroundHandleIfTargetProcess;
        public List<VisibleWindowDpi> VisibleWindowDpiList = new List<VisibleWindowDpi>();
    }
    /// <summary>当前桌面一个可见顶层 HWND 的真实 DPI，0 表示 API 未取得有效值。</summary>
    public sealed class VisibleWindowDpi
    {
        public string Handle;
        public uint Dpi;
    }
    /// <summary>只读枚举 HWND，不发送输入、不移动窗口。</summary>
    public static class NativeWindows
    {
        private delegate bool EnumWindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

        /// <summary>包括隐藏顶层窗口、其子 HWND 及消息窗口；其他桌面/会话不在口径内。</summary>
        public static WindowCounts CountWindows(uint targetProcessId)
        {
            var counts = new WindowCounts();
            IntPtr foregroundWindow = GetForegroundWindow();
            uint foregroundProcessId;
            GetWindowThreadProcessId(foregroundWindow, out foregroundProcessId);
            if (foregroundProcessId == targetProcessId) counts.ForegroundHandleIfTargetProcess = foregroundWindow.ToInt64();
            var childSet = new HashSet<IntPtr>();
            EnumWindowCallback countChildren = delegate(IntPtr child, IntPtr ignored)
            {
                uint processId;
                GetWindowThreadProcessId(child, out processId);
                if (processId == targetProcessId && childSet.Add(child)) counts.Child++;
                return true;
            };
            EnumWindows(delegate(IntPtr window, IntPtr ignored)
            {
                uint processId;
                GetWindowThreadProcessId(window, out processId);
                if (processId == targetProcessId)
                {
                    counts.TopLevel++;
                    if (IsWindowVisible(window))
                    {
                        counts.VisibleTopLevel++;
                        counts.VisibleWindowDpiList.Add(new VisibleWindowDpi { Handle = "0x" + window.ToInt64().ToString("X"), Dpi = GetDpiForWindow(window) });
                    }
                    EnumChildWindows(window, countChildren, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
            IntPtr messageWindow = IntPtr.Zero;
            while ((messageWindow = FindWindowEx(new IntPtr(-3), messageWindow, null, null)) != IntPtr.Zero)
            {
                uint processId;
                GetWindowThreadProcessId(messageWindow, out processId);
                if (processId == targetProcessId)
                {
                    counts.MessageOnly++;
                    EnumChildWindows(messageWindow, countChildren, IntPtr.Zero);
                }
            }
            return counts;
        }
    }
}
'@
}

$diagnosticList = [Collections.Generic.List[string]]::new()
$machineDetails = [ordered]@{ ComputerName = $env:COMPUTERNAME; OsDescription = [Environment]::OSVersion.VersionString; LogicalProcessors = [Environment]::ProcessorCount; ProcessorNames = @(); TotalPhysicalMemoryBytes = $null }
try {
    $computer = Get-CimInstance -ClassName Win32_ComputerSystem
    $processorList = @(Get-CimInstance -ClassName Win32_Processor)
    $machineDetails.TotalPhysicalMemoryBytes = [long]$computer.TotalPhysicalMemory
    $machineDetails.LogicalProcessors = [int]$computer.NumberOfLogicalProcessors
    $machineDetails.ProcessorNames = @($processorList | ForEach-Object { $_.Name.Trim() })
} catch {
    $diagnosticList.Add('机器 CIM 信息不可用：' + $_.Exception.Message)
}
$logicalProcessors = [Math]::Max(1, [int]$machineDetails.LogicalProcessors)
$sampleList = [Collections.Generic.List[object]]::new()
$canReadPrivateWorkingSet = $true
$watch = [Diagnostics.Stopwatch]::StartNew()
$initialStartUtc = $targetProcess.StartTime.ToUniversalTime()
$measurementStartUtc = [DateTime]::UtcNow
$previousCpuSeconds = $null
$previousElapsedSeconds = 0.0

if ($DurationSeconds -eq 0) {
    Write-Output "单次快照 PID $TargetProcessId；CPU 平均值保留 null，不能代替区间采样。"
} else {
    Write-Output "采样 PID $TargetProcessId，每 $IntervalSeconds 秒，目标 $DurationSeconds 秒；请保持选定场景。"
}
while ($true) {
    $targetProcess.Refresh()
    if ($targetProcess.HasExited -or $targetProcess.StartTime.ToUniversalTime() -ne $initialStartUtc) {
        throw '目标进程已退出或 PID 已复用，本次测量停止且不会操作其他进程。'
    }
    $elapsed = $watch.Elapsed.TotalSeconds
    $cpuSeconds = $targetProcess.TotalProcessorTime.TotalSeconds
    $cpuPercent = $null
    if ($null -ne $previousCpuSeconds -and $elapsed -gt $previousElapsedSeconds) {
        $cpuPercent = 100.0 * ($cpuSeconds - $previousCpuSeconds) / ($elapsed - $previousElapsedSeconds) / $logicalProcessors
    }
    $privateWorkingSet = $null
    if ($canReadPrivateWorkingSet) {
        try {
            $privateCounter = Get-CimInstance -ClassName Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$TargetProcessId"
            if ($null -eq $privateCounter) { throw '未找到指定 PID 的性能计数器。' }
            $privateWorkingSet = [long]$privateCounter.WorkingSetPrivate
        } catch {
            $canReadPrivateWorkingSet = $false
            $diagnosticList.Add('专用工作集读取失败，结果保留 null，不使用总工作集冒充：' + $_.Exception.Message)
        }
    }
    $windowCounts = [TuantuanMeasurement.NativeWindows]::CountWindows([uint32]$TargetProcessId)
    $sampleList.Add([pscustomobject][ordered]@{
        TimestampUtc = [DateTime]::UtcNow.ToString('o')
        ElapsedSeconds = [Math]::Round($elapsed, 4)
        PrivateWorkingSetBytes = $privateWorkingSet
        PrivateBytes = $targetProcess.PrivateMemorySize64
        WorkingSetBytes = $targetProcess.WorkingSet64
        TotalCpuSeconds = $cpuSeconds
        CpuPercentOfMachine = if ($null -eq $cpuPercent) { $null } else { [Math]::Round($cpuPercent, 4) }
        HandleCount = $targetProcess.HandleCount
        ThreadCount = $targetProcess.Threads.Count
        TopLevelWindows = $windowCounts.TopLevel
        VisibleTopLevelWindows = $windowCounts.VisibleTopLevel
        ChildWindows = $windowCounts.Child
        MessageOnlyWindows = $windowCounts.MessageOnly
        TotalEnumeratedWindows = $windowCounts.TopLevel + $windowCounts.Child + $windowCounts.MessageOnly
        ForegroundHandleIfTargetProcess = $windowCounts.ForegroundHandleIfTargetProcess
        VisibleWindowDpi = @($windowCounts.VisibleWindowDpiList.ToArray())
    })
    $previousCpuSeconds = $cpuSeconds
    $previousElapsedSeconds = $elapsed
    if ($elapsed -ge $DurationSeconds) { break }
    $remainingSeconds = $DurationSeconds - $watch.Elapsed.TotalSeconds
    if ($remainingSeconds -gt 0) { Start-Sleep -Milliseconds ([int](1000 * [Math]::Min($IntervalSeconds, $remainingSeconds))) }
}
$watch.Stop()
$firstSample = $sampleList[0]
$lastSample = $sampleList[$sampleList.Count - 1]
$sampledSeconds = $lastSample.ElapsedSeconds - $firstSample.ElapsedSeconds
$summary = [ordered]@{
    ActualSampledSeconds = $sampledSeconds
    SampleCount = $sampleList.Count
    AverageCpuPercentOfMachine = if ($sampledSeconds -gt 0) { [Math]::Round(100.0 * ($lastSample.TotalCpuSeconds - $firstSample.TotalCpuSeconds) / $sampledSeconds / $logicalProcessors, 4) } else { $null }
}
foreach ($metric in @('PrivateWorkingSetBytes', 'PrivateBytes', 'HandleCount', 'TotalEnumeratedWindows')) {
    $values = @($sampleList | Where-Object { $null -ne $_.$metric } | ForEach-Object { $_.$metric })
    $summary[$metric] = if ($values.Count -gt 0) {
        $statistics = $values | Measure-Object -Average -Minimum -Maximum
        [ordered]@{ Minimum = $statistics.Minimum; Mean = [Math]::Round($statistics.Average, 2); Maximum = $statistics.Maximum }
    } else { $null }
}
$databaseBytes = $null
if ($DataDirectory -and (Test-Path -LiteralPath (Join-Path $DataDirectory 'tuantuan.db'))) {
    $databaseBytes = (Get-Item -LiteralPath (Join-Path $DataDirectory 'tuantuan.db')).Length
}
$report = [ordered]@{
    MeasurementStartUtc = $measurementStartUtc.ToString('o')
    TargetProcessId = $TargetProcessId
    ExecutablePath = $executablePath
    ExecutableSha256 = (Get-FileHash -LiteralPath $executablePath -Algorithm SHA256).Hash
    AssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $publishDirectory 'Tuantuan.dll') -Algorithm SHA256).Hash
    SelfContainedVerified = $true
    ReleaseConfiguration = '由发布命令与交付记录确认；本脚本验证自包含文件，不从路径猜测编译优化选项。'
    DebuggerAttachment = '请运行前确认未附加调试器；本脚本未改变进程调试状态。'
    Scenario = $Scenario
    SamplingMode = if ($DurationSeconds -eq 0) { 'SingleSnapshot' } else { 'TimedInterval' }
    Dpi = $DpiDescription
    DpiSource = '逐样本调用 GetDpiForWindow，枚举目标 PID 当前桌面的可见顶层 HWND；96 = 100%，144 = 150%，192 = 200%。返回 0 表示读取失败；不推断未显示窗口或未连接显示器。'
    DataScale = $DataScale
    DatabaseFileBytes = $databaseBytes
    Machine = $machineDetails
    CpuFormula = '(TotalProcessorTime 秒差 / 实際采样墙钟秒 / 逻辑处理器数量) × 100；100% 表示整机全部逻辑核占满。'
    PrivateWorkingSetSource = 'Win32_PerfRawData_PerfProc_Process.WorkingSetPrivate，按 IDProcess 精确过滤。'
    WindowCounting = '当前桌面 HWND：含隐藏顶层、其全部子 HWND、message-only HWND；不含其他桌面/会话，WPF 无句柄视觉控件不另计。'
    ModelAccounting = '仅包含指定 Tuantuan PID。Ollama/模型进程未采样，不合并且不宣称其占用为零。模块 A 不请求模型。'
    Diagnostics = @($diagnosticList.ToArray())
    Summary = $summary
    Samples = @($sampleList.ToArray())
}
$fileStem = 'tuantuan-' + $TargetProcessId + '-' + $measurementStartUtc.ToString('yyyyMMdd-HHmmssfff')
$jsonPath = Join-Path $OutputDirectory ($fileStem + '.json')
$csvPath = Join-Path $OutputDirectory ($fileStem + '.csv')
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $jsonPath -Encoding UTF8
$sampleList | ForEach-Object {
    $csvSample = [ordered]@{}
    foreach ($property in $_.PSObject.Properties) { $csvSample[$property.Name] = $property.Value }
    $csvSample.VisibleWindowDpi = ConvertTo-Json -InputObject @($_.VisibleWindowDpi) -Compress
    [pscustomobject]$csvSample
} | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding UTF8
Write-Output "JSON: $jsonPath"
Write-Output "CSV:  $csvPath"
$summary | ConvertTo-Json -Depth 4 | Write-Output
if ($diagnosticList.Count -gt 0) { Write-Warning ($diagnosticList -join [Environment]::NewLine) }
