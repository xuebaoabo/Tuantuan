using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Tuantuan.Pet;

namespace Tuantuan.Desktop;

/// <summary>分别预览和应用界面配色、宠物形象；切换候选不会写入设置。</summary>
internal sealed class SkinSettingsView : SettingsEditor
{
    private readonly Func<AppSettings> _readSettings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly PetAppearanceCatalog _appearanceCatalog;
    private readonly Action<PetAppearance> _appearanceChanged;
    private readonly ComboBox _systemPicker;
    private readonly ComboBox _petPicker;
    private readonly Border _colorPreview;
    private readonly TextBlock _systemDescription = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly TextBlock _petDescription = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly Image _petPreview = new() { Width = 84, Height = 84, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 12, 0) };

    public SkinSettingsView(Func<AppSettings> readSettings, Action<AppSettings> saveSettings,
        PetAppearanceCatalog appearanceCatalog, Action<PetAppearance> appearanceChanged,
        Action<string, bool> reportStatus, Action<string> showSuccess) : base(reportStatus, showSuccess)
    {
        _readSettings = readSettings;
        _saveSettings = saveSettings;
        _appearanceCatalog = appearanceCatalog;
        _appearanceChanged = appearanceChanged;
        var page = new StackPanel { Margin = new Thickness(2, 3, 7, 8) };
        Body.Children.Add(new ScrollViewer
        {
            Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        AddPageHeader(page, "皮肤与形象");
        StackPanel systemSection = CreateSection(page, "系统皮肤");
        _systemPicker = new ComboBox
        {
            ItemsSource = SystemSkin.Options, DisplayMemberPath = "Name", SelectedValuePath = "Id",
            SelectedValue = SystemSkin.NormalizeId(readSettings().SystemSkinId)
        };
        AutomationProperties.SetName(_systemPicker, "系统皮肤");
        systemSection.Children.Add(_systemPicker);
        var colorRow = new DockPanel { Margin = new Thickness(0, 12, 0, 12) };
        _colorPreview = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 12, 0) };
        _colorPreview.SetResourceReference(Border.BorderBrushProperty, "InputBorderBrush");
        DockPanel.SetDock(_colorPreview, Dock.Left);
        colorRow.Children.Add(_colorPreview);
        _systemDescription.VerticalAlignment = VerticalAlignment.Center;
        _systemDescription.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        colorRow.Children.Add(_systemDescription);
        systemSection.Children.Add(colorRow);
        systemSection.Children.Add(CreateButton("应用系统皮肤", () => RunAction(ApplySystemSkin, "系统皮肤未应用"), true));
        _systemPicker.SelectionChanged += (_, _) => RefreshSystemPreview();
        RefreshSystemPreview();

        StackPanel petSection = CreateSection(page, "团团形象");
        _petPicker = new ComboBox
        {
            ItemsSource = appearanceCatalog.List(), DisplayMemberPath = "Name", SelectedValuePath = "Id",
            SelectedValue = appearanceCatalog.Resolve(readSettings().PetAppearanceId).Id
        };
        AutomationProperties.SetName(_petPicker, "团团形象");
        petSection.Children.Add(_petPicker);
        var petRow = new DockPanel { Margin = new Thickness(0, 10, 0, 10) };
        DockPanel.SetDock(_petPreview, Dock.Left);
        petRow.Children.Add(_petPreview);
        _petDescription.VerticalAlignment = VerticalAlignment.Center;
        _petDescription.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        petRow.Children.Add(_petDescription);
        petSection.Children.Add(petRow);
        var buttons = new WrapPanel();
        buttons.Children.Add(CreateButton("应用团团形象", () => RunAction(ApplyPetAppearance, "团团形象未应用"), true));
        buttons.Children.Add(CreateButton("导入形象…", ImportPetAppearance));
        petSection.Children.Add(buttons);
        petSection.Children.Add(CreateLabel("支持透明 PNG 或动作包的 manifest.json。导入后可预览，点击应用即可替换。"));
        _petPicker.SelectionChanged += (_, _) => RefreshPetPreview();
        RefreshPetPreview();
    }

    private void RefreshSystemPreview()
    {
        if (_systemPicker.SelectedItem is not SystemSkinOption skin) return;
        _colorPreview.Background = BrushFromHex(skin.PreviewHex);
        _systemDescription.Text = skin.Description;
    }

    private void RefreshPetPreview()
    {
        _petPreview.Source = null;
        if (_petPicker.SelectedItem is not PetAppearance appearance) return;
        _petDescription.Text = appearance.States.Count > 1
            ? $"{appearance.Name}\n包含 {appearance.States.Count} 种动作"
            : $"{appearance.Name}\n静态形象";
        RunAction(() =>
        {
            using FileStream stream = File.OpenRead(appearance.PreviewPath);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 168;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            _petPreview.Source = bitmap;
        }, "形象预览不可用，请重新导入");
    }

    private void ApplySystemSkin()
    {
        if (_systemPicker.SelectedItem is not SystemSkinOption skin) return;
        _saveSettings(_readSettings() with { SystemSkinId = skin.Id });
        ShowSuccess("系统皮肤已应用");
    }

    private void ApplyPetAppearance()
    {
        if (_petPicker.SelectedItem is not PetAppearance appearance) return;
        _saveSettings(_readSettings() with { PetAppearanceId = appearance.Id });
        _appearanceChanged(_appearanceCatalog.Resolve(appearance.Id));
        ShowSuccess("团团形象已应用");
    }

    private void ImportPetAppearance()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入宠物形象", Filter = "宠物形象 (*.png;manifest.json)|*.png;manifest.json|PNG 图片 (*.png)|*.png|动作清单 (manifest.json)|manifest.json",
            Multiselect = false, CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        RunAction(() =>
        {
            PetAppearance appearance = _appearanceCatalog.Import(dialog.FileName);
            _petPicker.ItemsSource = _appearanceCatalog.List();
            _petPicker.SelectedValue = appearance.Id;
            ShowSuccess("形象已导入，点击应用即可替换");
        }, "形象导入失败");
    }
}
