using System.Drawing;
using Forms = System.Windows.Forms;

namespace Tuantuan.Desktop;

/// <summary>隐藏桌宠后的恢复入口，生命周期与应用而非任一功能窗口绑定。</summary>
internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _normalIcon;

    public TrayController(Action showPet, Action<string> openFeature, Action hidePet, Action exit)
    {
        _normalIcon = CreatePetIcon();
        _menu = CreateMenu(showPet, openFeature, hidePet, exit);
        _icon = new Forms.NotifyIcon { Icon = _normalIcon, Text = "团团 · 离线桌宠", ContextMenuStrip = _menu, Visible = true };
        _icon.DoubleClick += (_, _) => showPet();
        _icon.BalloonTipClicked += (_, _) => openFeature("reminders");
    }

    /// <summary>只创建菜单，不注册托盘图标；入口均为当前开放的桌面功能。</summary>
    internal static Forms.ContextMenuStrip CreateMenu(Action showPet, Action<string> openFeature, Action hidePet, Action requestExit)
    {
        var menu = new Forms.ContextMenuStrip { Font = new Font("Microsoft YaHei UI", 9) };
        menu.Items.Add("显示团团", null, (_, _) => showPet());
        foreach ((string label, string key) in new[] { ("文件助手", "files"), ("文件轻面板", "file-panel"), ("桌面文件夹", "desktop-folders"), ("备忘", "notes"), ("待办", "todos"), ("提醒", "reminders"), ("聊天", "chat"), ("翻译", "translation"), ("AI 消耗", "ai-usage"), ("快捷键设置", "hotkey-settings"), ("设置", "settings"), ("应用升级", "app-update") })
            menu.Items.Add(label, null, (_, _) => openFeature(key));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("隐藏桌宠（提醒继续）", null, (_, _) => hidePet());
        menu.Items.Add("退出", null, (_, _) => requestExit());
        return menu;
    }

    public void UpdatePending(int count)
    {
        _icon.Text = count > 0 ? $"团团 · {count} 条提醒未确认" : "团团 · 离线桌宠";
        _icon.Icon = count > 0 ? SystemIcons.Information : _normalIcon;
    }

    public void ShowMessage(string title, string message)
    {
        _icon.ShowBalloonTip(5000, title, message, Forms.ToolTipIcon.Info);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _normalIcon.Dispose();
    }

    private static Icon CreatePetIcon()
    {
        // 使用正式角色缩略图；ICO容器直接嵌入PNG，避免未释放的本机HICON。
        string path = Path.Combine(AppContext.BaseDirectory, "Resources", "Pet", "idle.png");
        if (!File.Exists(path)) return (Icon)SystemIcons.Application.Clone();
        using var source = new Bitmap(path);
        using var bitmap = new Bitmap(source, 48, 48);
        using var png = new MemoryStream();
        bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        byte[] bytes = png.ToArray();
        using var ico = new MemoryStream();
        using var writer = new BinaryWriter(ico, System.Text.Encoding.UTF8, true);
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)1);
        writer.Write((byte)48); writer.Write((byte)48); writer.Write((byte)0); writer.Write((byte)0);
        writer.Write((short)1); writer.Write((short)32); writer.Write(bytes.Length); writer.Write(22); writer.Write(bytes);
        ico.Position = 0;
        using var icon = new Icon(ico);
        return (Icon)icon.Clone();
    }
}
