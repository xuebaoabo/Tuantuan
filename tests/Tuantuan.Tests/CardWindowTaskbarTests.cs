using System.Windows.Interop;
using Tuantuan.Data;
using Tuantuan.Features;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>在隐藏 WPF 线程中验证功能卡片的任务栏策略，不创建桌面窗口。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class CardWindowTaskbarTests(HiddenWpfHost host)
{
    [Theory]
    [InlineData("notes")]
    [InlineData("todos")]
    [InlineData("reminders")]
    public void Constructor_FullContentEditor_HidesTaskbarEntry(string feature)
    {
        string directory = Directory.CreateTempSubdirectory("Tuantuan.Taskbar.Tests-").FullName;
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(directory);
                store.Initialize();
                CardWindow window = feature switch
                {
                    "notes" => new NotesWindow(store),
                    "todos" => new TodosWindow(store),
                    "reminders" => new RemindersWindow(store),
                    _ => throw new ArgumentException("未知测试功能。", nameof(feature))
                };
                try
                {
                    Assert.False(window.ShowInTaskbar);
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            string absoluteDirectory = Path.GetFullPath(directory);
            string tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!absoluteDirectory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(absoluteDirectory).StartsWith("Tuantuan.Taskbar.Tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("隔离测试目录不在临时目录内，未执行清理。");
            Directory.Delete(absoluteDirectory, true);
        }
    }

    [Theory]
    [InlineData("翻译")]
    [InlineData("聊天")]
    public void Constructor_OtherCard_KeepsTaskbarEntry(string title)
    {
        host.Run(() =>
        {
            var window = new CardWindow(title, "", "#EBF8F6");
            try
            {
                Assert.True(window.ShowInTaskbar);
                Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            }
            finally { window.Close(); }
        });
    }
}
