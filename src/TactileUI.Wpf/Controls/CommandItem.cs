using System;
using System.Windows.Input;

namespace TactileUI.Wpf;

/// <summary>宿主提供的本地命令；组件库仅搜索与调用，不负责业务、权限或持久化。</summary>
public sealed class CommandItem
{
    /// <summary>创建命令项，关键词仅参与搜索，参数原样传给 ICommand。</summary>
    public CommandItem(string title, string description, ICommand command, object? parameter = null, string? keywords = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(command);
        Title = title;
        Description = description;
        Command = command;
        Parameter = parameter;
        Keywords = keywords ?? string.Empty;
    }

    /// <summary>面向用户的命令标题。</summary>
    public string Title { get; }
    /// <summary>命令的实际作用。</summary>
    public string Description { get; }
    /// <summary>执行与可用状态始终由宿主提供。</summary>
    public ICommand Command { get; }
    /// <summary>宿主命令参数。</summary>
    public object? Parameter { get; }
    /// <summary>可选的额外搜索关键词。</summary>
    public string Keywords { get; }

    /// <summary>不区分大小写地匹配标题、说明与关键词；空查询匹配全部。</summary>
    public bool Matches(string query)
    {
        string text = query.Trim();
        return text.Length == 0 || Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || Description.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || Keywords.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    }
}
