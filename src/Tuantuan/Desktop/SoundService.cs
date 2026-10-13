using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Tuantuan.Desktop;

/// <summary>短 PCM 提示音与输出状态检查；播放完成不代表用户实际听见。</summary>
internal sealed class SoundService : IDisposable
{
    internal const string PlaybackCompletedMessage = "短音播放已结束。若没听到，请检查系统音量、应用音量与输出设备。";
    private readonly MediaPlayer _player = new();
    private TaskCompletionSource<string>? _completion;

    public SoundService()
    {
        _player.MediaEnded += (_, _) => FinishPlayback(PlaybackCompletedMessage);
        _player.MediaFailed += (_, _) => FinishPlayback("播放失败：输出设备或音频解码不可用，可以重试。");
    }

    public Task<string> PlayAsync(string sound, AppSettings settings, bool isPreview = false)
    {
        if (_completion is not null) return Task.FromResult("短音正在播放，请稍后再试。");
        if (settings.IsMuted || settings.Volume <= 0) return Task.FromResult("团团声音已静音，请先调整音量。");
        if (settings.DoNotDisturb && !isPreview) return Task.FromResult("免打扰已开启，本次不播放提示音。");
        string? outputProblem = CheckOutputDevice();
        if (outputProblem is not null) return Task.FromResult(outputProblem);
        string file = Path.Combine(AppContext.BaseDirectory, "Resources", "Sounds", sound + ".wav");
        if (!File.Exists(file)) return Task.FromResult("缺少声音资源，未播放。");
        _completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> task = _completion.Task;
        try
        {
            _player.Volume = Math.Clamp(settings.Volume, 0, 1);
            _player.Open(new Uri(file));
            _player.Play();
        }
        catch
        {
            // 同步输出设备故障也必须释放“正在播放”状态，允许下一次重试。
            _completion?.TrySetResult("播放失败，可以重试。");
            _completion = null;
            throw;
        }
        return WaitForPlaybackAsync(task);
    }

    public void Dispose()
    {
        FinishPlayback("播放已停止。");
        _player.Close();
    }

    private async Task<string> WaitForPlaybackAsync(Task<string> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException)
        {
            FinishPlayback("播放没有完成，请检查输出设备后重试。");
            return "播放没有完成，请检查输出设备后重试。";
        }
    }

    private void FinishPlayback(string message)
    {
        _player.Stop();
        TaskCompletionSource<string>? completion = _completion;
        _completion = null;
        completion?.TrySetResult(message);
    }

    private static string? CheckOutputDevice()
    {
        object? enumeratorObject = null;
        IAudioDevice? device = null;
        object? endpointObject = null;
        try
        {
            enumeratorObject = new AudioDeviceEnumerator();
            var enumerator = (IAudioDeviceEnumerator)enumeratorObject;
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out device));
            Guid endpointId = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref endpointId, 23, 0, out endpointObject));
            var endpoint = (IAudioEndpointVolume)endpointObject;
            Marshal.ThrowExceptionForHR(endpoint.GetMute(out bool isMuted));
            Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out float volume));
            if (isMuted || volume <= 0.001) return "Windows 默认输出已静音或音量为零，尚未播放；请调整后重试。";
            return null;
        }
        catch (COMException) { return "无法访问默认音频输出设备，尚未播放；请连接设备后重试。"; }
        finally
        {
            if (endpointObject is not null) Marshal.ReleaseComObject(endpointObject);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumeratorObject is not null) Marshal.ReleaseComObject(enumeratorObject);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class AudioDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IAudioDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, nint activation, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint callback);
        [PreserveSig] int UnregisterControlChangeNotify(nint callback);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, nint context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, nint context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, nint context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, nint context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
