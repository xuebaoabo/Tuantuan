using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace TactileUI.Gallery;

/// <summary>Gallery 图标导航的演示标签。</summary>
public sealed record DockEntry(string Symbol, string Title);

/// <summary>仅存于内存的明确演示状态，不读写团团目录或数据库。</summary>
public sealed class GalleryState : INotifyPropertyChanged
{
    private double _value = 64;
    private double _count = 1284;
    private bool _isPowered = true;
    private bool _isMotionEnabled = true;
    private bool _isCommandEnabled = true;
    private string _status = "演示数据 · 所有操作只改变本窗口状态";
    /// <summary>旋钮与滑条共同绑定的数值。</summary>
    public double Value { get => _value; set { _value = value; Notify(); } }
    /// <summary>机械数字的实际目标。</summary>
    public double Count { get => _count; set { _count = value; Notify(); } }
    /// <summary>演示通电状态。</summary>
    public bool IsPowered { get => _isPowered; set { _isPowered = value; Notify(); } }
    /// <summary>库动效开关，叠加系统动画偏好。</summary>
    public bool IsMotionEnabled { get => _isMotionEnabled; set { _isMotionEnabled = value; Notify(); } }
    /// <summary>测试命令的真实可执行状态。</summary>
    public bool IsCommandEnabled { get => _isCommandEnabled; set { _isCommandEnabled = value; Notify(); CommandManager.InvalidateRequerySuggested(); } }
    /// <summary>最近的真实演示操作反馈。</summary>
    public string Status { get => _status; set { _status = value; Notify(); } }
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class DemoCommand(Action action, Func<bool>? canExecute = null) : ICommand
{
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => action();
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
}
