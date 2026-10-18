using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Tuantuan.Desktop;
using Path = System.Windows.Shapes.Path;

namespace Tuantuan.Pet;

/// <summary>六个入口围绕原桌宠展开；中央不绘制副本，透明区域保留桌宠及桌面输入。</summary>
internal sealed class RadialMenuWindow : Window
{
    private const double EntryWidth = 64;
    private const double ButtonHeight = 64;
    private const double EntryHeight = 64;
    // 为中段旋转、入口回弹及阴影预留空间，避免被透明窗口边界裁切。
    private const double OuterPadding = 36;
    private const int OpeningDurationMilliseconds = 560;
    private const int EntryStaggerMilliseconds = 35;
    private readonly Window _pet;
    private readonly Point _petCenter;
    private readonly bool _hasAnimation;
    private readonly Canvas _entryCanvas;
    private readonly ScaleTransform _openingScale;
    private readonly RotateTransform _openingRotation;
    private readonly List<(Button Entry, ScaleTransform Scale, RotateTransform Rotation)> _entryAnimationList = [];
    private int _openingGeneration;
    private bool _isClosing;
    private bool _isClosed;
    private bool _isPositioning;
    private DesktopInterop.PixelRect? _originalPetBounds;
    private DesktopInterop.PixelRect? _alignedPetBounds;

    public RadialMenuWindow(Window pet, Action<string> openFeature, bool hasAnimation = true)
    {
        _pet = pet;
        _hasAnimation = hasAnimation;
        Title = "团团 · 快捷轮盘";
        double petWidth = double.IsFinite(pet.Width) ? Math.Clamp(pet.Width, 80, 200) : 140;
        double petHeight = double.IsFinite(pet.Height) ? Math.Clamp(pet.Height, 80, 200) : 140;
        double horizontalRadius = petWidth / 2 + EntryWidth / 2 + 12;
        double topRadius = petHeight / 2 + EntryHeight - ButtonHeight / 2 + 12;
        double lowerOffset = petHeight / 2 + 14;
        double lowerRadius = Math.Max(horizontalRadius * 0.88, petWidth / 2 + EntryWidth / 2 + 6);
        Width = 2 * (horizontalRadius + EntryWidth / 2 + OuterPadding);
        Height = 2 * (topRadius + ButtonHeight / 2 + OuterPadding);
        _petCenter = new Point(Width / 2, topRadius + ButtonHeight / 2 + OuterPadding);
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        SystemSkin.RegisterRadialMenu(this);
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        var view = new RadialMenuView();
        _openingScale = view.OpeningScale;
        _openingRotation = view.OpeningRotation;
        _openingScale.CenterX = _openingRotation.CenterX = _petCenter.X;
        _openingScale.CenterY = _openingRotation.CenterY = _petCenter.Y;
        _entryCanvas = view.EntryCanvas;
        view.Content = null;
        Content = _entryCanvas;
        ConfigureEntry(view.ChatEntry, "chat", 0, -topRadius, openFeature);
        ConfigureEntry(view.NotesEntry, "notes", -horizontalRadius, -petHeight * 0.32, openFeature);
        ConfigureEntry(view.TodosEntry, "todos", horizontalRadius, -petHeight * 0.32, openFeature);
        ConfigureEntry(view.RemindersEntry, "reminders", -lowerRadius, lowerOffset, openFeature);
        ConfigureEntry(view.TranslationEntry, "translation", lowerRadius, lowerOffset, openFeature);
        ConfigureEntry(view.UsageEntry, "ai-usage", 0, topRadius, openFeature);
        Loaded += (_, _) =>
        {
            PositionAroundPet();
            if (IsClosingOrClosed) return;
            _pet.LocationChanged += OnPetLayoutChanged;
            _pet.SizeChanged += OnPetSizeChanged;
            _pet.IsVisibleChanged += OnPetVisibilityChanged;
            StartOpeningAnimation();
        };
        Deactivated += (_, _) => CloseMenu();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PositionAroundPet);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; CloseMenu(); } };
    }

    /// <summary>关闭重入及迟到事件统一使用该状态，不能再对窗口调用 Show、Activate 或 Close。</summary>
    public bool IsClosingOrClosed => _isClosing || _isClosed;

    /// <summary>原桌宠中心在菜单坐标系中的锚点，单位为 DIP。</summary>
    internal Point PetAnchor => _petCenter;

    /// <summary>围绕原桌宠旋转展开，六入口顺时针依次弹出并回弹；关闭动效时直接展示。</summary>
    internal void StartOpeningAnimation()
    {
        if (!_hasAnimation || IsClosingOrClosed) return;
        StopOpeningAnimations();
        int generation = _openingGeneration;
        DoubleAnimationUsingKeyFrames scaleAnimation = CreateOpeningSequence((0.04, 0), (0.55, 220), (1.015, 400), (0.992, 480), (1, 560));
        DoubleAnimationUsingKeyFrames rotationAnimation = CreateOpeningSequence((-150, 0), (-40, 220), (3, 400), (0, 560));
        // 展开时按钮暂不响应，避免缩在角色身上的入口截获后续点击。
        _entryCanvas.IsHitTestVisible = false;
        rotationAnimation.Completed += (_, _) =>
        {
            if (!IsClosingOrClosed && generation == _openingGeneration) StopOpeningAnimations();
        };
        _openingScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
        _openingScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation);
        _openingRotation.BeginAnimation(RotateTransform.AngleProperty, rotationAnimation);
        _entryCanvas.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(120)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });

        // 视觉顺序：聊天 → 待办 → 翻译 → AI 消耗 → 提醒 → 备忘；最终布局不随动画改变。
        int[] clockwiseEntryArray = [0, 2, 4, 5, 3, 1];
        for (int order = 0; order < clockwiseEntryArray.Length; order++)
        {
            (Button entry, ScaleTransform scale, RotateTransform rotation) = _entryAnimationList[clockwiseEntryArray[order]];
            int delay = order * EntryStaggerMilliseconds;
            DoubleAnimationUsingKeyFrames pop = CreateOpeningSequence((0.45, 0), (0.45, delay), (1.10, delay + 220), (0.97, delay + 300), (1, delay + 380));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            rotation.BeginAnimation(RotateTransform.AngleProperty, CreateOpeningSequence((18, 0), (18, delay), (-4, delay + 220), (0, delay + 380)));
            entry.BeginAnimation(OpacityProperty, CreateOpeningSequence((0, 0), (0, delay), (1, delay + 150)));
        }
    }

    private static DoubleAnimationUsingKeyFrames CreateOpeningSequence(params (double Value, int Milliseconds)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(OpeningDurationMilliseconds), FillBehavior = FillBehavior.Stop
        };
        foreach ((double value, int milliseconds) in frames)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
        return animation;
    }

    private void StopOpeningAnimations()
    {
        // 正常完成、重播和关闭共用清理；旧时钟的回调不能提前解除新动画的点击保护。
        _openingGeneration++;
        _openingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _openingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _openingRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        _entryCanvas.BeginAnimation(OpacityProperty, null);
        foreach ((Button entry, ScaleTransform scale, RotateTransform rotation) in _entryAnimationList)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            rotation.BeginAnimation(RotateTransform.AngleProperty, null);
            entry.BeginAnimation(OpacityProperty, null);
        }
        _entryCanvas.IsHitTestVisible = !IsClosingOrClosed;
    }

    /// <summary>幂等地收起菜单；关闭触发的 Deactivated 不会再次进入 Window.Close。</summary>
    public void CloseMenu()
    {
        if (!IsClosingOrClosed) Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _isClosing = true;
        base.OnClosing(e);
        if (e.Cancel) _isClosing = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        StopOpeningAnimations();
        _pet.LocationChanged -= OnPetLayoutChanged;
        _pet.SizeChanged -= OnPetSizeChanged;
        _pet.IsVisibleChanged -= OnPetVisibilityChanged;
        // 只撤销为边缘避让产生的临时位移；用户已拖动桌宠时不拉回旧位置。
        if (_pet.IsVisible && _originalPetBounds is { } original && _alignedPetBounds is { } aligned)
        {
            DesktopInterop.PixelRect current = DesktopInterop.GetWindowBounds(_pet);
            if (current.Left == aligned.Left && current.Top == aligned.Top)
                DesktopInterop.MoveWindow(_pet, original.Left, original.Top);
        }
        base.OnClosed(e);
    }

    private void OnPetLayoutChanged(object? sender, EventArgs e)
    {
        if (_isPositioning || IsClosingOrClosed) return;
        DesktopInterop.PixelRect current = DesktopInterop.GetWindowBounds(_pet);
        if (_alignedPetBounds is { } aligned && current.Left == aligned.Left && current.Top == aligned.Top
            && current.Width == aligned.Width && current.Height == aligned.Height) return;
        CloseMenu();
    }

    private void OnPetSizeChanged(object sender, SizeChangedEventArgs e) => OnPetLayoutChanged(sender, e);

    private void OnPetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_pet.IsVisible) CloseMenu();
    }

    private void PositionAroundPet()
    {
        if (IsClosingOrClosed || _isPositioning || !IsLoaded) return;
        if (!_pet.IsVisible) { CloseMenu(); return; }
        _isPositioning = true;
        try
        {
            DesktopInterop.PixelRect pet = DesktopInterop.GetWindowBounds(_pet);
            _originalPetBounds ??= pet;
            // 先进入桌宠所在显示器，让 WPF 按该显示器的 DPI 更新实际窗口尺寸。
            DesktopInterop.MoveWindow(this, pet.Left, pet.Top, false);
            DesktopInterop.PixelRect menu = DesktopInterop.GetWindowBounds(this);
            Point anchorPixels = new(_petCenter.X * menu.Width / Width, _petCenter.Y * menu.Height / Height);
            (int menuX, int menuY, int petX, int petY) = CalculatePlacement(pet, menu.Width, menu.Height, anchorPixels, DesktopInterop.GetWorkingArea(pet));
            DesktopInterop.MoveWindow(_pet, petX, petY, false);
            _alignedPetBounds = DesktopInterop.GetWindowBounds(_pet);
            DesktopInterop.MoveWindow(this, menuX, menuY, false);
        }
        finally { _isPositioning = false; }
    }

    /// <summary>以物理像素对齐原桌宠；空间不足时整体避让，不改变六个按钮的顺序。</summary>
    internal static (int MenuX, int MenuY, int PetX, int PetY) CalculatePlacement(
        DesktopInterop.PixelRect pet, int menuWidth, int menuHeight, Point anchorPixels, DesktopInterop.PixelRect workArea)
    {
        int desiredX = (int)Math.Round(pet.Left + pet.Width / 2.0 - anchorPixels.X);
        int desiredY = (int)Math.Round(pet.Top + pet.Height / 2.0 - anchorPixels.Y);
        int menuX = Math.Clamp(desiredX, workArea.Left, Math.Max(workArea.Left, workArea.Right - menuWidth));
        int menuY = Math.Clamp(desiredY, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - menuHeight));
        return (menuX, menuY, pet.Left + menuX - desiredX, pet.Top + menuY - desiredY);
    }

    private void ConfigureEntry(Button button, string key, double x, double y, Action<string> openFeature)
    {
        var transforms = (TransformGroup)button.RenderTransform;
        var scale = (ScaleTransform)transforms.Children[0];
        var rotation = (RotateTransform)transforms.Children[1];
        _entryAnimationList.Add((button, scale, rotation));
        button.Click += (_, _) =>
        {
            if (IsClosingOrClosed) return;
            CloseMenu();
            openFeature(key);
        };
        Canvas.SetLeft(button, _petCenter.X + x - EntryWidth / 2);
        Canvas.SetTop(button, _petCenter.Y + y - ButtonHeight / 2);
    }
}
