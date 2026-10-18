using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>主题弹卡的确认边界；只在隐藏 STA 创建控件，从不 Show 或发送桌面输入。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class DialogTests(HiddenWpfHost host)
{
    [Fact]
    public void Confirmation_ReenteredWhileAnotherConfirmationIsShowing_ReturnsCancelWithoutCreatingWindow()
    {
        host.Run(() =>
        {
            var originalDialog = new CompanionDialog(null, "取消提醒", "保留还是取消提醒？", "取消提醒", "保留");
            FieldInfo guard = typeof(CompanionDialog).GetField("_isShowingConfirmation", BindingFlags.NonPublic | BindingFlags.Static)!;
            bool previousValue = (bool)guard.GetValue(null)!;
            int windowCount = Application.Current.Windows.Count;
            try
            {
                // 模拟 ShowDialog 嵌套消息循环中的重复入口，不 Show 窗口或发送桌面按键。
                guard.SetValue(null, true);
                bool hasConfirmed = CompanionDialog.Confirm(null, "取消提醒", "这是重复命令", "取消提醒", "保留");
                Assert.False(hasConfirmed);
                Assert.False(originalDialog.HasConfirmed);
                Assert.Equal(windowCount, Application.Current.Windows.Count);
                Assert.True((bool)guard.GetValue(null)!);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(originalDialog).Handle);
            }
            finally
            {
                guard.SetValue(null, previousValue);
                originalDialog.Close();
            }
        });
    }

    [Fact]
    public void Confirmation_DefaultActionPreservesData_AndWindowCloseDoesNotConfirm()
    {
        host.Run(() =>
        {
            var dialog = new CompanionDialog(null, "删除备忘", "删除这条备忘？", "删除", "保留");
            Button defaultButton = Assert.Single(Descendants(dialog).OfType<Button>(), button => button.IsDefault);
            Assert.Equal("保留", defaultButton.Content);
            Assert.True(defaultButton.IsCancel);
            Assert.False(dialog.HasConfirmed);
            dialog.Close();
            Assert.False(dialog.HasConfirmed);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(dialog).Handle);
        });
    }

    [Theory]
    [InlineData("保留", false)]
    [InlineData("删除", true)]
    public void Confirmation_OnlyExplicitConfirmButtonReturnsConfirmed(string caption, bool expected)
    {
        host.Run(() =>
        {
            var dialog = new CompanionDialog(null, "删除备忘", "删除这条备忘？", "删除", "保留");
            Button button = Assert.Single(Descendants(dialog).OfType<Button>(), item => Equals(item.Content, caption));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(expected, dialog.HasConfirmed);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(dialog).Handle);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Confirmation_UnshownOrClosedOwner_DoesNotCreateOrResurrectOwnerHandle(bool isClosed)
    {
        host.Run(() =>
        {
            var owner = new Window();
            if (isClosed) owner.Close();
            var dialog = new CompanionDialog(owner, "恢复备份", "当前数据将先备份。", "恢复", "取消");
            Assert.Null(dialog.Owner);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
            dialog.Close();
            if (!isClosed) owner.Close();
        });
    }

    [Fact]
    public void ErrorDialog_ConstructedDuringCancelledOwnerClosing_DoesNotReenterOrDiscardOwner()
    {
        host.Run(() =>
        {
            var owner = new Window();
            int closingCount = 0;
            int closedCount = 0;
            System.ComponentModel.CancelEventHandler failedSave = (_, e) =>
            {
                closingCount++;
                e.Cancel = true;
                var dialog = new CompanionDialog(owner, "备忘尚未保存", "窗口和内容已保留。", "知道了", null, true);
                Assert.Null(dialog.Owner);
                Assert.False(dialog.HasConfirmed);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
                dialog.Close();
            };
            owner.Closing += failedSave;
            owner.Closed += (_, _) => closedCount++;
            try
            {
                Exception? error = Record.Exception(owner.Close);
                Assert.Null(error);
                Assert.Equal(1, closingCount);
                Assert.Equal(0, closedCount);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(owner).Handle);
            }
            finally
            {
                owner.Closing -= failedSave;
                owner.Close();
            }
            Assert.Equal(1, closedCount);
        });
    }

    [Fact]
    public void Confirmation_LongPathsRemainWrappedAndScrollable_WithoutPushingActionsOutside()
    {
        host.Run(() =>
        {
            string message = string.Join("\n", Enumerable.Repeat(@"C:\离屏测试\这是较长的数据备份路径\中文目录\Tuantuan-20300101-000000.db", 20));
            var dialog = new CompanionDialog(null, "恢复完成", message, "知道了", null);
            var shell = Assert.IsType<Grid>(dialog.Content);
            Assert.Equal("ResizableCardRoot", shell.Name);
            Assert.IsType<Border>(Assert.IsType<CompanionDialogLayout>(shell.Children[0]).Content);
            dialog.Content = null;
            shell.Resources = dialog.Resources;
            shell.Measure(new Size(dialog.Width, double.PositiveInfinity));
            shell.Arrange(new Rect(0, 0, dialog.Width, shell.DesiredSize.Height));
            shell.UpdateLayout();
            ScrollViewer scroll = Assert.Single(Descendants(shell).OfType<ScrollViewer>());
            Assert.True(scroll.ScrollableHeight > 0);
            Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
            TextBlock text = Assert.IsType<TextBlock>(scroll.Content);
            Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
            Button acknowledge = Assert.Single(Descendants(shell).OfType<Button>(), button => Equals(button.Content, "知道了"));
            Rect buttonBounds = acknowledge.TransformToAncestor(shell).TransformBounds(new Rect(acknowledge.RenderSize));
            Assert.True(buttonBounds.Bottom <= shell.ActualHeight && buttonBounds.Right <= shell.ActualWidth);
            Assert.True(shell.ActualHeight < Math.Max(220, SystemParameters.WorkArea.Height - 32));
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(dialog).Handle);
            dialog.Content = shell;
            dialog.Close();
        });
    }

    [Fact]
    public void DueNotification_CloseDoesNotAcknowledgeOrSnooze_AndStaysNonActivating()
    {
        host.Run(() =>
        {
            int acknowledgedCount = 0;
            int snoozedCount = 0;
            var notification = new NotificationWindow();
            notification.ShowOccurrences([new ReminderOccurrence { Id = "isolated-occurrence", Title = "离屏测试提醒" }],
                _ => acknowledgedCount++, _ => snoozedCount++, () => { });
            Assert.False(notification.ShowActivated);
            Assert.False(notification.ShowInTaskbar);
            notification.Close();
            Assert.Equal(0, acknowledgedCount);
            Assert.Equal(0, snoozedCount);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(notification).Handle);
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }
}
