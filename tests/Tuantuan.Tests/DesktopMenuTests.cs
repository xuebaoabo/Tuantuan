using System.Windows;
using System.Windows.Controls;
using Tuantuan.Desktop;
using Xunit;
using Forms = System.Windows.Forms;

namespace Tuantuan.Tests;

[Collection("Hidden WPF draft lifecycle")]
public sealed class DesktopMenuTests(HiddenWpfHost host)
{
    [Fact]
    public void CreatePetMenu_DesktopRelease_OmitsHomeAndPreservesCommands() => host.Run(() =>
    {
        var commandList = new List<string>();
        bool hasHidden = false;
        bool hasExited = false;
        ContextMenu menu = App.CreatePetMenu(commandList.Add, () => hasHidden = true, () => hasExited = true);

        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "我的家"));
        foreach (MenuItem item in menu.Items.OfType<MenuItem>())
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.DoesNotContain("home", commandList);
        Assert.Contains("file-panel", commandList);
        Assert.Contains("notes", commandList);
        Assert.Contains("todos", commandList);
        Assert.Contains("reminders", commandList);
        Assert.Contains("settings", commandList);
        Assert.True(hasHidden);
        Assert.True(hasExited);
    });

    [Fact]
    public void CreateTrayMenu_DesktopRelease_OmitsHomeAndPreservesCommands() => host.Run(() =>
    {
        var commandList = new List<string>();
        bool hasShown = false;
        bool hasHidden = false;
        bool hasExited = false;
        using Forms.ContextMenuStrip menu = TrayController.CreateMenu(
            () => hasShown = true, commandList.Add, () => hasHidden = true, () => hasExited = true);

        Assert.DoesNotContain(menu.Items.OfType<Forms.ToolStripMenuItem>(), item => item.Text == "我的家");
        foreach (Forms.ToolStripMenuItem item in menu.Items.OfType<Forms.ToolStripMenuItem>()) item.PerformClick();

        Assert.DoesNotContain("home", commandList);
        Assert.Contains("files", commandList);
        Assert.Contains("desktop-folders", commandList);
        Assert.Contains("notes", commandList);
        Assert.Contains("app-update", commandList);
        Assert.True(hasShown);
        Assert.True(hasHidden);
        Assert.True(hasExited);
    });
}
