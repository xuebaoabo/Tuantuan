using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Tuantuan.Pet;

/// <summary>按清单帧边界调度短动作；图像故障和动画开关不参与提醒调度。</summary>
internal sealed class PetAnimator : IDisposable
{
    internal const int IdlePriority = 0;
    internal const int PreviewPriority = 4;
    internal const int CompletionPriority = 5;
    internal const int ReminderPriority = 8;
    internal const int DragPriority = 10;
    private const int MaximumCachedFrames = 20;

    private readonly Image _image;
    private readonly Image? _symbolImage;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, BitmapSource> _frameDictionary = new();
    private readonly HashSet<string> _failedFrameSet = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _assetDirectory;
    private readonly Dictionary<string, PetAnimation> _animationDictionary;
    private readonly Dictionary<string, DrawingImage> _symbolDictionary;
    private string _state = "idle";
    private string? _previewSymbol;
    private long _stateStartedTimestamp = Stopwatch.GetTimestamp();
    private TimeSpan _stateDuration = TimeSpan.MaxValue;
    private bool _isPaused;
    private bool _hasAnimation = true;
    private bool _isDisposed;
    private int _priority;

    #region 生命周期与播放入口

    public PetAnimator(Image image, string? assetDirectory = null, Image? symbolImage = null)
    {
        _image = image;
        _symbolImage = symbolImage;
        _assetDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetDirectory ?? Path.Combine(AppContext.BaseDirectory, "Resources", "Pet")));
        _animationDictionary = LoadAnimations();
        _symbolDictionary = symbolImage is null ? new() : LoadSymbols();
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += AdvanceFrame;
        RefreshAnimation();
    }

    public IReadOnlyList<string> States => _animationDictionary.Keys.ToArray();

    /// <summary>可独立预览的符号名称；聊天和翻译符号仅是视觉资源。</summary>
    public IReadOnlyList<string> EmotionSymbols => _symbolDictionary.Keys.ToArray();

    /// <summary>在优先级允许时播放动作；seconds 为返回默认状态的最长显示秒数。</summary>
    public void PlayState(string state, int priority = PreviewPriority, double seconds = 2) =>
        PlayAnimation(state, priority, seconds, null);

    /// <summary>在默认角色上短暂预览独立符号，遵守与动作相同的优先级及可见性规则。</summary>
    public void PreviewSymbol(string symbol, double seconds = 5)
    {
        if (_symbolDictionary.ContainsKey(symbol)) PlayAnimation("idle", PreviewPriority, seconds, symbol);
    }

    private void PlayAnimation(string state, int priority, double seconds, string? previewSymbol)
    {
        if (_isDisposed) return;
        TimeSpan elapsed = Stopwatch.GetElapsedTime(_stateStartedTimestamp);
        if (!CanInterrupt(_priority, priority, elapsed >= _stateDuration)) return;
        if (!_animationDictionary.ContainsKey(state)) state = "idle";
        _state = state;
        _previewSymbol = previewSymbol;
        bool isIdle = state == "idle" && previewSymbol is null;
        _priority = isIdle ? IdlePriority : priority;
        _stateStartedTimestamp = Stopwatch.GetTimestamp();
        _stateDuration = isIdle
            ? TimeSpan.MaxValue
            : TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Clamp(seconds, 0.08, 3600) : 2);
        RefreshAnimation();
    }

    /// <summary>隐藏时停止计时；禁用动画时仅显示首帧，临时状态仍按截止时间回到默认。</summary>
    public void SetActivity(bool isVisible, bool hasAnimation)
    {
        if (_isDisposed) return;
        _isPaused = !isVisible;
        _hasAnimation = hasAnimation;
        RefreshAnimation();
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _timer.Stop();
        _timer.Tick -= AdvanceFrame;
        _frameDictionary.Clear();
        _failedFrameSet.Clear();
        _symbolDictionary.Clear();
        if (_symbolImage is not null) _symbolImage.Source = null;
    }

    #endregion

    #region 动作仲裁与帧定位

    /// <summary>高优先级动作在有效期内不能被预览或待机覆盖；过期后允许新动作。</summary>
    internal static bool CanInterrupt(int currentPriority, int requestedPriority, bool hasExpired) =>
        hasExpired || requestedPriority >= currentPriority;

    /// <summary>按真实经过时间选择变长帧；跨多个循环直接定位，不补播积压帧。</summary>
    internal static FrameSelection SelectFrame(PetAnimation animation, TimeSpan elapsed)
    {
        if (animation.Frames.Length == 0) return new(0, null);
        long totalTicks = 0;
        foreach (PetFrame frame in animation.Frames) totalTicks += GetFrameDuration(frame).Ticks;
        long positionTicks = Math.Max(0, elapsed.Ticks);
        if (animation.Loop) positionTicks %= totalTicks;
        else if (positionTicks >= totalTicks) return new(animation.Frames.Length - 1, null);

        for (int index = 0; index < animation.Frames.Length; index++)
        {
            long frameTicks = GetFrameDuration(animation.Frames[index]).Ticks;
            if (positionTicks < frameTicks)
            {
                bool isLastNonLoopFrame = !animation.Loop && index == animation.Frames.Length - 1;
                return new(index, isLastNonLoopFrame ? null : TimeSpan.FromTicks(frameTicks - positionTicks));
            }
            positionTicks -= frameTicks;
        }
        return new(animation.Frames.Length - 1, null);
    }

    /// <summary>只安排最近帧切换或状态截止；静态待机不安排周期性唤醒。</summary>
    internal static TimeSpan? SelectNextDelay(TimeSpan? untilNextFrame, TimeSpan? untilStateEnd, bool hasAnimation)
    {
        if (!hasAnimation) return untilStateEnd;
        if (untilNextFrame is null) return untilStateEnd;
        if (untilStateEnd is null) return untilNextFrame;
        return untilNextFrame < untilStateEnd ? untilNextFrame : untilStateEnd;
    }

    #endregion

    #region 帧调度

    private void AdvanceFrame(object? sender, EventArgs e) => RefreshAnimation();

    private void RefreshAnimation()
    {
        _timer.Stop();
        if (_isDisposed || _isPaused)
        {
            if (_symbolImage is not null) _symbolImage.Source = null;
            return;
        }
        TimeSpan elapsed = Stopwatch.GetElapsedTime(_stateStartedTimestamp);
        if (elapsed >= _stateDuration)
        {
            ResetToIdle();
            elapsed = TimeSpan.Zero;
        }

        PetAnimation animation = _animationDictionary[_state];
        FrameSelection selection = SelectFrame(animation, _hasAnimation ? elapsed : TimeSpan.Zero);
        if (!TryLoadFrame(animation.Frames[selection.Index].File, out BitmapSource? bitmap))
        {
            // 只尝试一次默认首帧，不递归，也不在每次 tick 重解码已知坏文件。
            ResetToIdle();
            elapsed = TimeSpan.Zero;
            animation = _animationDictionary["idle"];
            selection = SelectFrame(animation, TimeSpan.Zero);
            if (!TryLoadFrame(animation.Frames[0].File, out bitmap))
            {
                _image.Source = null;
                if (_symbolImage is not null) _symbolImage.Source = null;
                return;
            }
        }
        _image.Source = bitmap;
        if (_symbolImage is not null)
        {
            string? symbol = _previewSymbol ?? animation.Symbol;
            _symbolImage.Source = symbol is not null && _symbolDictionary.TryGetValue(symbol, out DrawingImage? drawing) ? drawing : null;
        }
        TimeSpan currentElapsed = Stopwatch.GetElapsedTime(_stateStartedTimestamp);
        TimeSpan? untilNextFrame = selection.UntilNextFrame - (currentElapsed - elapsed);
        TimeSpan? untilStateEnd = _stateDuration == TimeSpan.MaxValue ? null : _stateDuration - currentElapsed;
        TimeSpan? delay = SelectNextDelay(untilNextFrame, untilStateEnd, _hasAnimation);
        if (delay is null) return;
        // DispatcherTimer 只驱动角色帧；最小值避免截止边界自旋。
        _timer.Interval = delay.Value < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay.Value;
        _timer.Start();
    }

    private void ResetToIdle()
    {
        _state = "idle";
        _previewSymbol = null;
        _priority = IdlePriority;
        _stateStartedTimestamp = Stopwatch.GetTimestamp();
        _stateDuration = TimeSpan.MaxValue;
    }

    #endregion

    #region 资源加载与故障回退

    private static Dictionary<string, DrawingImage> LoadSymbols()
    {
        var symbolDictionary = new Dictionary<string, DrawingImage>(StringComparer.Ordinal);
        try
        {
            var resources = (ResourceDictionary)Application.LoadComponent(new Uri("/Tuantuan;component/Resources/EmotionSymbols.xaml", UriKind.Relative));
            foreach (string symbol in new[] { "ellipsis", "question", "exclamation", "heart", "sweat", "star", "clock", "note", "bubble", "translation" })
            {
                if (resources[symbol] is not DrawingImage drawing) continue;
                drawing.Freeze();
                symbolDictionary.Add(symbol, drawing);
            }
        }
        catch (Exception exception) when (IsAssetException(exception) || exception is XamlParseException)
        {
            // 符号是可缺省装饰，加载失败不改变角色动作或提醒状态。
            Trace.TraceWarning("Tuantuan emotion symbols failed: {0}: {1}", exception.GetType().Name, exception.Message);
        }
        return symbolDictionary;
    }

    private bool TryLoadFrame(string file, out BitmapSource? bitmap)
    {
        if (_frameDictionary.TryGetValue(file, out bitmap)) return true;
        if (_failedFrameSet.Contains(file)) return false;
        try
        {
            string path = Path.GetFullPath(Path.Combine(_assetDirectory, file));
            if (!path.StartsWith(_assetDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Pet frame path leaves its asset directory.");
            if (!File.Exists(path)) throw new FileNotFoundException("Pet frame is missing.", file);
            var source = new BitmapImage();
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.DecodePixelWidth = 384;
            source.UriSource = new Uri(path);
            source.EndInit();
            source.Freeze();
            bitmap = source;
            if (_frameDictionary.Count >= MaximumCachedFrames) _frameDictionary.Clear();
            _frameDictionary[file] = source;
            return true;
        }
        catch (Exception exception) when (IsAssetException(exception))
        {
            _failedFrameSet.Add(file);
            Trace.TraceWarning("Tuantuan pet frame failed ({0}): {1}: {2}", file, exception.GetType().Name, exception.Message);
            bitmap = null;
            return false;
        }
    }

    private Dictionary<string, PetAnimation> LoadAnimations()
    {
        try
        {
            string manifest = Path.Combine(_assetDirectory, "manifest.json");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
            if (!document.RootElement.TryGetProperty("states", out JsonElement states))
                throw new InvalidDataException("Pet manifest has no states.");
            Dictionary<string, PetAnimation>? animationDictionary = JsonSerializer.Deserialize<Dictionary<string, PetAnimation>>(
                states.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (animationDictionary is null || !animationDictionary.ContainsKey("idle"))
                throw new InvalidDataException("Pet manifest has no idle state.");
            foreach (PetAnimation animation in animationDictionary.Values)
            {
                if (animation is null || animation.Frames is null || animation.Frames.Length == 0 ||
                    animation.Frames.Any(frame => frame is null || string.IsNullOrWhiteSpace(frame.File)))
                    throw new InvalidDataException("Pet manifest contains an empty state or frame.");
            }
            return animationDictionary;
        }
        catch (Exception exception) when (IsAssetException(exception) || exception is JsonException)
        {
            Trace.TraceWarning("Tuantuan pet manifest failed: {0}: {1}", exception.GetType().Name, exception.Message);
            return new() { ["idle"] = new() { Frames = [new("idle.png", 4000)], Loop = false } };
        }
    }

    private static TimeSpan GetFrameDuration(PetFrame frame) => TimeSpan.FromMilliseconds(Math.Clamp(frame.DurationMs, 80, 10000));

    private static bool IsAssetException(Exception exception) => exception is
        IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
        InvalidOperationException or FormatException or COMException or System.Security.SecurityException;

    #endregion

    internal sealed record PetAnimation
    {
        public PetFrame[] Frames { get; init; } = [];
        public bool Loop { get; init; } = true;
        public string? Symbol { get; init; }
    }

    internal sealed record PetFrame(string File, int DurationMs);
    internal readonly record struct FrameSelection(int Index, TimeSpan? UntilNextFrame);
}

