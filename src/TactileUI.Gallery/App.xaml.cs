using System.Windows;

namespace TactileUI.Gallery;

/// <summary>独立 Gallery，仅依赖 WPF 组件库，全部示例保存在进程内。</summary>
public partial class App : Application
{
    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        if (e.Args.Length == 2 && e.Args[0] == "--verify")
        {
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -30000;
            window.Top = -30000;
            window.Loaded += async (_, _) =>
            {
                try
                {
                    await GalleryVerification.VerifyAsync(window, e.Args[1]);
                    Shutdown(0);
                }
                catch (Exception exception)
                {
                    System.IO.Directory.CreateDirectory(e.Args[1]);
                    await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(e.Args[1], "failure.txt"), exception.ToString());
                    Shutdown(1);
                }
            };
        }
        window.Show();
    }
}
