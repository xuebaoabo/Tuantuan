using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

namespace Tuantuan.Files;

/// <summary>在同一 UI 线程共享文件控件样式，仍可由独立 XAML 设计器自行加载。</summary>
public sealed class FileVisualResources : ResourceDictionary
{
    private static readonly ConditionalWeakTable<Dispatcher, SharedResources> _resourcesByDispatcher = new();
    private readonly SharedResources _sharedResources;
    private readonly Dispatcher _dispatcher;
    private bool _includeMenuStyles;

    /// <summary>只加载程序集内样式；不读取业务设置，也不要求宿主窗口或应用资源。</summary>
    public FileVisualResources()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _sharedResources = _resourcesByDispatcher.GetValue(_dispatcher, _ => new SharedResources());
        MergedDictionaries.Add(_sharedResources.Visuals);
    }

    /// <summary>是否同时合并文件右键菜单样式；菜单控件与命令仍由每个视图独立创建。</summary>
    public bool IncludeMenuStyles
    {
        get => _includeMenuStyles;
        set
        {
            _dispatcher.VerifyAccess();
            if (_includeMenuStyles == value) return;
            _includeMenuStyles = value;
            if (value) MergedDictionaries.Add(_sharedResources.MenuStyles);
            else MergedDictionaries.Remove(_sharedResources.MenuStyles);
        }
    }

    private sealed class SharedResources
    {
        private ResourceDictionary? _menuStyles;

        internal ResourceDictionary Visuals { get; } = LoadDictionary("FileVisuals.xaml");
        internal ResourceDictionary MenuStyles => _menuStyles ??= LoadDictionary("FileContextMenuStyles.xaml");

        private static ResourceDictionary LoadDictionary(string fileName) => new()
        {
            Source = new Uri("/Tuantuan;component/Files/Shared/Styles/" + fileName, UriKind.Relative)
        };
    }
}
