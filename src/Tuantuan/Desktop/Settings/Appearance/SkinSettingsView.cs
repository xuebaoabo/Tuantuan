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
    private readonly TextBlock _systemDescription;
    private readonly TextBlock _petDescription;
    private readonly Image _petPreview;

    public SkinSettingsView(Func<AppSettings> readSettings, Action<AppSettings> saveSettings,
        PetAppearanceCatalog appearanceCatalog, Action<PetAppearance> appearanceChanged,
        Action<string, bool> reportStatus, Action<string> showSuccess) : base(reportStatus, showSuccess)
    {
        _readSettings = readSettings;
        _saveSettings = saveSettings;
        _appearanceCatalog = appearanceCatalog;
        _appearanceChanged = appearanceChanged;
        var layout = new SkinSettingsLayout();
        Body.Children.Add(layout);
        _systemPicker = layout.SystemPicker; _petPicker = layout.PetPicker;
        _colorPreview = layout.ColorPreview; _systemDescription = layout.SystemDescription;
        _petDescription = layout.PetDescription; _petPreview = layout.PetPreview;
        _systemPicker.ItemsSource = SystemSkin.Options;
        _systemPicker.SelectedValue = SystemSkin.NormalizeId(readSettings().SystemSkinId);
        _petPicker.ItemsSource = appearanceCatalog.List();
        _petPicker.SelectedValue = appearanceCatalog.Resolve(readSettings().PetAppearanceId).Id;
        layout.ApplySystemButton.Click += (_, _) => RunAction(ApplySystemSkin, "系统皮肤未应用");
        layout.ApplyPetButton.Click += (_, _) => RunAction(ApplyPetAppearance, "团团形象未应用");
        layout.ImportPetButton.Click += (_, _) => ImportPetAppearance();
        _systemPicker.SelectionChanged += (_, _) => RefreshSystemPreview();
        _petPicker.SelectionChanged += (_, _) => RefreshPetPreview();
        RefreshSystemPreview();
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
