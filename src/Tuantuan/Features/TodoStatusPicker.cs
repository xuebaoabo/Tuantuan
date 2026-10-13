using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Tuantuan.Data;

namespace Tuantuan.Features;

/// <summary>完整和简洁待办列表共用的状态菜单；仅明确选择时调用写入，失败不提前改变标签。</summary>
internal static class TodoStatusPicker
{
    internal static Button Create(TodoItem todo, Action<TodoStatus> changeStatus)
    {
        var button = new Button
        {
            Content = GetLabel(todo.Status) + " ▾", FontSize = 10, Height = 22, MinHeight = 0,
            MinWidth = 64, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "修改待办状态"
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "QuietButton");
        button.SetResourceReference(Control.ForegroundProperty, todo.Status == TodoStatus.InProgress ? "AccentBrush" : "MutedBrush");
        button.SetResourceReference(Control.BackgroundProperty, todo.Status == TodoStatus.InProgress ? "AccentSoftBrush" : "SurfaceHoverBrush");
        AutomationProperties.SetName(button, "待办状态：" + todo.Title);
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (TodoStatus status in new[] { TodoStatus.NotStarted, TodoStatus.InProgress, TodoStatus.Completed })
        {
            var item = new MenuItem { Header = GetLabel(status), Tag = status, IsCheckable = true };
            item.Click += (_, _) =>
            {
                menu.IsOpen = false;
                changeStatus(status);
            };
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) =>
        {
            foreach (MenuItem item in menu.Items)
            {
                bool isCurrent = Equals(item.Tag, todo.Status);
                item.IsChecked = isCurrent;
                item.IsEnabled = !isCurrent;
            }
        };
        button.ContextMenu = menu;
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    internal static string GetLabel(TodoStatus status) => status switch
    {
        TodoStatus.NotStarted => "未开始",
        TodoStatus.InProgress => "进行中",
        TodoStatus.Completed => "已完成",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };
}
