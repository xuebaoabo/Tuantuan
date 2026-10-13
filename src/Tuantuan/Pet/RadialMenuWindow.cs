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
        _openingScale = new ScaleTransform(1, 1, _petCenter.X, _petCenter.Y);
        _openingRotation = new RotateTransform(0, _petCenter.X, _petCenter.Y);
        var openingTransform = new TransformGroup();
        openingTransform.Children.Add(_openingScale);
        openingTransform.Children.Add(_openingRotation);
        var canvas = new Canvas { RenderTransform = openingTransform };
        _entryCanvas = canvas;
        Content = canvas;
        AddEntry(canvas, "聊天", "chat", 0, -topRadius, "M5,4 L19,4 Q22,4 22,7 L22,16 Q22,19 19,19 L10,19 L5,23 L5,19 Q2,19 2,16 L2,7 Q2,4 5,4 Z M7,11 L7.1,11 M12,11 L12.1,11 M17,11 L17.1,11", openFeature);
        AddEntry(canvas, "备忘", "notes", -horizontalRadius, -petHeight * 0.32, "M5,3 L17,3 Q20,3 20,6 L20,20 L4,20 L4,5 Q4,3 6,3 M8,7 L16,7 M8,11 L16,11 M8,15 L12,15 M16,16 L21,11 M15,17 L16,14", openFeature);
        AddEntry(canvas, "待办", "todos", horizontalRadius, -petHeight * 0.32, "M8,4 L5,4 Q3,4 3,6 L3,21 L21,21 L21,6 Q21,4 18,4 M8,3 L16,3 L16,7 L8,7 Z M7,12 L10,15 L17,10 M7,18 L15,18", openFeature);
        AddEntry(canvas, "提醒", "reminders", -lowerRadius, lowerOffset, "M6,10 C6,5 18,5 18,10 L18,15 L21,18 L3,18 L6,15 Z M10,21 Q12,23 14,21 M12,3 L12,5", openFeature);
        AddEntry(canvas, "翻译", "translation", lowerRadius, lowerOffset, "M2,3 L14,3 L14,14 L10,14 L6,18 L6,14 L2,14 Z M6,6 L10,6 M8,5 L8,7 M5,8 Q8,12 11,8 M12,11 L22,11 L22,23 L12,23 Z M15,20 L17,14 L19,20 M15.7,18 L18.3,18", openFeature);
        AddEntry(canvas, "AI 消耗", "ai-usage", 0, topRadius, "M3,21 L3,4 M3,21 L22,21 M7,17 L7,12 M12,17 L12,8 M17,17 L17,4 M6,7 L10,3 L14,6 L20,1", openFeature);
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

    private void AddEntry(Canvas canvas, string label, string key, double x, double y, string geometry, Action<string> openFeature)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var icon = new Path
        {
            Data = Geometry.Parse(geometry), StrokeThickness = 1.6, Stretch = Stretch.Uniform,
            Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
        };
        icon.SetResourceReference(Path.StrokeProperty, $"Radial.{key}.Ink");
        content.Children.Add(icon);
        var caption = new TextBlock
        {
            Text = label, FontSize = 11, Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0)
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, $"Radial.{key}.Ink");
        content.Children.Add(caption);
        var button = new Button
        {
            Width = EntryWidth, Height = ButtonHeight, Padding = new Thickness(0), Margin = new Thickness(0),
            BorderThickness = new Thickness(1),
            Content = content, FocusVisualStyle = null,
            ToolTip = label, Cursor = Cursors.Hand
        };
        button.SetResourceReference(BorderBrushProperty, "RadialBorderBrush");
        button.SetResourceReference(BackgroundProperty, $"Radial.{key}.Background");
        var entryScale = new ScaleTransform(1, 1, EntryWidth / 2, ButtonHeight / 2);
        var entryRotation = new RotateTransform(0, EntryWidth / 2, ButtonHeight / 2);
        var entryTransform = new TransformGroup();
        entryTransform.Children.Add(entryScale);
        entryTransform.Children.Add(entryRotation);
        button.RenderTransform = entryTransform;
        _entryAnimationList.Add((button, entryScale, entryRotation));
        var template = new ControlTemplate(typeof(Button));
        var layers = new FrameworkElementFactory(typeof(Grid));
        var shadow = new FrameworkElementFactory(typeof(Border));
        shadow.SetValue(Border.CornerRadiusProperty, new CornerRadius(EntryWidth / 2));
        shadow.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        shadow.SetValue(IsHitTestVisibleProperty, false);
        shadow.SetValue(EffectProperty, new DropShadowEffect { Color = Color.FromRgb(129, 113, 91), BlurRadius = 10, ShadowDepth = 3, Opacity = 0.10 });
        layers.AppendChild(shadow);
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "ButtonSurface";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(EntryWidth / 2));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        layers.AppendChild(border);
        template.VisualTree = layers;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("RadialHoverBorderBrush"), "ButtonSurface"));
        template.Triggers.Add(hover);
        var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(OpacityProperty, 0.82, "ButtonSurface"));
        template.Triggers.Add(pressed);
        var focused = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("RadialFocusBorderBrush"), "ButtonSurface"));
        focused.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "ButtonSurface"));
        template.Triggers.Add(focused);
        button.Template = template;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) =>
        {
            if (IsClosingOrClosed) return;
            CloseMenu();
            openFeature(key);
        };
        Canvas.SetLeft(button, _petCenter.X + x - EntryWidth / 2);
        Canvas.SetTop(button, _petCenter.Y + y - ButtonHeight / 2);
        canvas.Children.Add(button);
    }
}
