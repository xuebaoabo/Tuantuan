using System.Security.Cryptography;
using System.Text;

namespace Tuantuan.Desktop;

/// <summary>同一数据目录只有一个调度进程；第二次启动通知现有实例恢复桌宠。</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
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
    }
}
