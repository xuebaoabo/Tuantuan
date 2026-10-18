using System.Windows;
using System.Windows.Controls;

namespace Tuantuan.Files.Views;

/// <summary>可在设计器使用的本地图标原语；只绘制嵌入矢量和文件类型徽标，不访问文件或服务。</summary>
public sealed class FileGlyph : ContentControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(FileGlyph), new PropertyMetadata("folder", Refresh));
    public static readonly DependencyProperty ExtensionProperty = DependencyProperty.Register(nameof(Extension), typeof(string), typeof(FileGlyph), new PropertyMetadata(".txt", Refresh));
    public static readonly DependencyProperty GlyphSizeProperty = DependencyProperty.Register(nameof(GlyphSize), typeof(double), typeof(FileGlyph), new PropertyMetadata(16d, Refresh));
    private bool _ready;

    public FileGlyph() { IsTabStop = false; _ready = true; RefreshGlyph(); }
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string Extension { get => (string)GetValue(ExtensionProperty); set => SetValue(ExtensionProperty, value); }
    public double GlyphSize { get => (double)GetValue(GlyphSizeProperty); set => SetValue(GlyphSizeProperty, value); }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_ready && e.Property == ForegroundProperty) RefreshGlyph();
    }
    private static void Refresh(DependencyObject source, DependencyPropertyChangedEventArgs e) => ((FileGlyph)source).RefreshGlyph();
    private void RefreshGlyph()
    {
        if (!_ready) return;
        Content = Kind switch
        {
            "mascot" => FileUi.Mascot(GlyphSize),
            "badge" => FileUi.FileBadge(Extension ?? "", GlyphSize),
            _ => FileUi.Icon(Kind ?? "folder", GlyphSize, Foreground, bindToTheme: false)
        };
    }
}
