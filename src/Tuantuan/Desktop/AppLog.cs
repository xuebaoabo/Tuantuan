using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Tuantuan.Pet;

namespace Tuantuan.Desktop;

/// <summary>有界错误日志与显式启用的启动诊断，不记录用户正文或异常参数。</summary>
internal sealed class AppLog(string dataDirectory)
{
    private readonly object _fileLock = new();

    /// <summary>在首轮 ContentRendered 后的 UI 空闲回调中记录启动耗时、窗口 DPI 和程序指纹；失败仅写错误日志。</summary>
    /// <param name="pet">所属 UI 线程上的桌宠窗口。</param>
    /// <param name="isFirstRun">本次启动前是否尚未创建应用数据库。</param>
    public void WriteStartupReport(Window pet, bool isFirstRun = false)
    {
        try
        {
            // 在读文件、计算哈希之前取样，避免诊断本身计入启动时间。
            DateTime timestampUtc = DateTime.UtcNow;
            pet.Dispatcher.VerifyAccess();
            using Process process = Process.GetCurrentProcess();
            DateTime processStartUtc = process.StartTime.ToUniversalTime();
            DpiScale dpi = VisualTreeHelper.GetDpi(pet);
            string executablePath = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path unavailable.");
            string assemblyPath = typeof(AppLog).Assembly.Location;
            using FileStream executableStream = File.OpenRead(executablePath);
            using FileStream assemblyStream = File.OpenRead(assemblyPath);
            var report = new
            {
                TimestampUtc = timestampUtc,
                ProcessId = process.Id,
                ProcessStartUtc = processStartUtc,
                ProcessStartToContentRenderedAndIdleMilliseconds = Math.Round((timestampUtc - processStartUtc).TotalMilliseconds, 2),
                Measurement = "进程创建至首轮 ContentRendered 后 Dispatcher ContextIdle；未清理操作系统文件缓存，不代表 OS 冷缓存启动或完整交互验收。",
                DpiX = dpi.PixelsPerInchX,
                DpiY = dpi.PixelsPerInchY,
                DpiScaleX = dpi.DpiScaleX,
                DpiScaleY = dpi.DpiScaleY,
                PetWidthDip = pet.Width,
                PetHeightDip = pet.Height,
                DebuggerAttached = Debugger.IsAttached,
                HasCharacterAsset = pet is PetWindow petWindow && petWindow.HasCharacterAsset,
                IsFirstRun = isFirstRun,
                ExecutablePath = executablePath,
                ExecutableSha256 = Convert.ToHexString(SHA256.HashData(executableStream)),
                AssemblySha256 = Convert.ToHexString(SHA256.HashData(assemblyStream)),
                HasSelfContainedCoreClr = File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll")),
                HasSelfContainedHostFxr = File.Exists(Path.Combine(AppContext.BaseDirectory, "hostfxr.dll"))
            };
            string directory = Path.Combine(dataDirectory, "logs");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"startup-{process.Id}-{timestampUtc:yyyyMMddTHHmmssfffZ}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception)
        {
            // 可选诊断处于应用边界，任何测量失败都不应阻止正常启动。
            WriteError("StartupMeasurement", exception);
        }
    }

    public void WriteError(string operation, Exception exception)
    {
        try
        {
            lock (_fileLock)
            {
                string directory = Path.Combine(dataDirectory, "logs");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "tuantuan.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                    File.Move(path, path + ".1", true);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {operation} {exception.GetType().Name} 0x{exception.HResult:X8}{Environment.NewLine}");
            }
        }
        catch (Exception logException) when (logException is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine("Tuantuan diagnostics could not be written.");
        }
    }
}
