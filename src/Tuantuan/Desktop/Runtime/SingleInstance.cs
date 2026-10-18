using System.Security.Cryptography;
using System.Text;

namespace Tuantuan.Desktop;

/// <summary>同一数据目录只有一个调度进程；第二次启动通知现有实例恢复桌宠。</summary>
internal sealed class SingleInstance : IDisposable
{
    internal const string SetupMutexName = @"Local\Tuantuan.Setup.Running";
    private readonly Mutex _mutex;
    private readonly Mutex? _setupMutex;
    private readonly EventWaitHandle _activateEvent;
    private RegisteredWaitHandle? _waitHandle;
    private readonly bool _ownsMutex;

    public SingleInstance(string dataDirectory)
    {
        string canonicalPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant();
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalPath)))[..24];
        _mutex = new Mutex(true, @"Local\Tuantuan.Mutex." + key, out bool created);
        _ownsMutex = created;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Tuantuan.Activate." + key);
        // 安装器只检查对象是否存在；不同数据目录的主进程可共同持有，不改变原有单实例规则。
        if (_ownsMutex) _setupMutex = new Mutex(false, SetupMutexName);
    }

    public bool IsPrimary => _ownsMutex;

    public void ListenForActivation(Action activate)
    {
        _waitHandle = ThreadPool.RegisterWaitForSingleObject(_activateEvent, (_, _) => activate(), null, Timeout.Infinite, false);
    }

    public void ActivatePrimary() => _activateEvent.Set();

    public void Dispose()
    {
        _waitHandle?.Unregister(null);
        _activateEvent.Dispose();
        if (_ownsMutex) _mutex.ReleaseMutex();
        _mutex.Dispose();
        _setupMutex?.Dispose();
    }
}
