using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TactileUI.Wpf;

namespace Tuantuan.Files.Views;

/// <summary>将文件卡片收在固定底座的文件夹中，以原生 WPF 动画展开；不读取磁盘或启动业务服务。</summary>
public sealed partial class DesktopFolderStackView : UserControl
{
    private const int HoverCollapseDelayMilliseconds = 170;

    #region 依赖属性

    /// <summary>文件夹显示名称。</summary>
    public static readonly DependencyProperty FolderNameProperty = DependencyProperty.Register(
        nameof(FolderName), typeof(string), typeof(DesktopFolderStackView), new PropertyMetadata("工作文档"));

    /// <summary>底部文件数量或状态摘要。</summary>
    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary), typeof(string), typeof(DesktopFolderStackView), new PropertyMetadata("悬停展开 · 双击查看文件"));

    /// <summary>当前卡片展开状态；悬停展开不作为持久化的文件夹设置。</summary>
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(DesktopFolderStackView),
        new PropertyMetadata(false, (source, _) => ((DesktopFolderStackView)source).UpdateExpansion()));

    /// <summary>允许鼠标进入时展开卡片；静态预览可关闭。</summary>
    public static readonly DependencyProperty HoverExpansionEnabledProperty = DependencyProperty.Register(
        nameof(HoverExpansionEnabled), typeof(bool), typeof(DesktopFolderStackView),
        new PropertyMetadata(true, (source, _) => ((DesktopFolderStackView)source).RefreshHoverExpansion()));

    /// <summary>操作或拖动期间保持展开，解除后重新依据鼠标位置收起。</summary>
    public static readonly DependencyProperty KeepExpandedProperty = DependencyProperty.Register(
        nameof(KeepExpanded), typeof(bool), typeof(DesktopFolderStackView),
        new PropertyMetadata(false, (source, _) => ((DesktopFolderStackView)source).RefreshHoverExpansion()));

    /// <summary>当前展示的最多四张文件卡片；控件只使用元数据与调用方提供的命令。</summary>
    public static readonly DependencyProperty CardsProperty = DependencyProperty.Register(
        nameof(Cards), typeof(IEnumerable), typeof(DesktopFolderStackView), new PropertyMetadata(null));

    /// <summary>使用深色玻璃文件夹外观。</summary>
    public static readonly DependencyProperty IsDarkProperty = DependencyProperty.Register(
        nameof(IsDark), typeof(bool), typeof(DesktopFolderStackView), new PropertyMetadata(false));

    /// <summary>允许动画；离屏、设计期及系统关闭客户端动画时始终直接设置终态。</summary>
    public static readonly DependencyProperty AnimationsEnabledProperty = DependencyProperty.Register(
        nameof(AnimationsEnabled), typeof(bool), typeof(DesktopFolderStackView),
        new PropertyMetadata(true, (source, _) => ((DesktopFolderStackView)source).AnimateExpansion()));

    private static readonly DependencyProperty ExpansionProgressProperty = DependencyProperty.Register(
        nameof(ExpansionProgress), typeof(double), typeof(DesktopFolderStackView),
        new PropertyMetadata(0d, (source, _) => ((DesktopFolderStackView)source).UpdateCardPoses()));

    private readonly List<ContentPresenter> _cardContainerList = [];
    private readonly HashSet<ContextMenu> _observedMenuSet = [];
    private readonly HashSet<ContextMenu> _openMenuSet = [];
    private readonly DispatcherTimer _collapseTimer;
    private bool _isPointerInside;
    private bool _isInteractionSuspended;

    #endregion

    /// <summary>为独立 XAML 设计器创建无业务依赖的文件夹视图。</summary>
    public DesktopFolderStackView()
    {
        _collapseTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(HoverCollapseDelayMilliseconds)
        };
        _collapseTimer.Tick += (_, _) => CollapseAfterPointerLeaves();
        InitializeComponent();
        FrontButton.Click += (_, arguments) => arguments.Handled = true;
        FrontButton.PreviewMouseDoubleClick += (_, arguments) =>
        {
            if (arguments.ChangedButton != MouseButton.Left || _isInteractionSuspended) return;
            arguments.Handled = true;
            OpenRequested?.Invoke(this, EventArgs.Empty);
        };
        BackPlate.MouseLeftButtonDown += (_, arguments) =>
        {
            if (arguments.ClickCount != 2 || _isInteractionSuspended) return;
            arguments.Handled = true;
            OpenRequested?.Invoke(this, EventArgs.Empty);
        };
        FrontButton.PreviewKeyDown += (_, arguments) =>
        {
            if (arguments.Key != Key.Enter || _isInteractionSuspended) return;
            arguments.Handled = true;
            if (!arguments.IsRepeat) OpenRequested?.Invoke(this, EventArgs.Empty);
        };
        MouseEnter += (_, _) =>
        {
            if (_isInteractionSuspended) return;
            _isPointerInside = true;
            UpdateHoverExpansion();
            AnimateFolderHover(true);
        };
        MouseLeave += (_, _) =>
        {
            _isPointerInside = false;
            UpdateHoverExpansion();
            AnimateFolderHover(false);
        };
        FileCards.ItemContainerGenerator.StatusChanged += (_, _) => SynchronizeCardContainers();
        Loaded += (_, _) =>
        {
            _isInteractionSuspended = false;
            SynchronizeCardContainers();
            RefreshHoverExpansion();
            AnimateExpansion();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) SuspendInteraction();
            else
            {
                _isInteractionSuspended = false;
                RefreshHoverExpansion();
            }
        };
        Unloaded += (_, _) => SuspendInteraction();
    }

    #region 属性与交互

    /// <summary>文件夹显示名称。</summary>
    public string FolderName { get => (string)GetValue(FolderNameProperty); set => SetValue(FolderNameProperty, value); }

    /// <summary>底部文件数量或状态摘要。</summary>
    public string Summary { get => (string)GetValue(SummaryProperty); set => SetValue(SummaryProperty, value); }

    /// <summary>控制卡片是否展开，保持文件夹底座位置和控件外部尺寸不变。</summary>
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }

    /// <summary>是否根据悬停自动展开及收起。</summary>
    public bool HoverExpansionEnabled { get => (bool)GetValue(HoverExpansionEnabledProperty); set => SetValue(HoverExpansionEnabledProperty, value); }

    /// <summary>拥有者执行操作或拖动时暂时保持展开。</summary>
    public bool KeepExpanded { get => (bool)GetValue(KeepExpandedProperty); set => SetValue(KeepExpandedProperty, value); }

    internal bool HasOpenContextMenu => _openMenuSet.Count > 0;

    /// <summary>当前最多四张卡片；分页由拥有者完成。</summary>
    public IEnumerable? Cards { get => (IEnumerable?)GetValue(CardsProperty); set => SetValue(CardsProperty, value); }

    /// <summary>是否使用深色外观。</summary>
    public bool IsDark { get => (bool)GetValue(IsDarkProperty); set => SetValue(IsDarkProperty, value); }

    /// <summary>是否允许播放展开及悬停动画。</summary>
    public bool AnimationsEnabled { get => (bool)GetValue(AnimationsEnabledProperty); set => SetValue(AnimationsEnabledProperty, value); }

    /// <summary>设计器使用的内存示例；不会读取用户文件。</summary>
    public static IEnumerable DesignCards { get; } = new[]
    {
        new DesignCard("项目说明.docx", "DOCX", "说明文档", "#FF3B76DF"),
        new DesignCard("设计参考.png", "PNG", "图片文件", "#FF7C52D6"),
        new DesignCard("项目计划.xlsx", "XLSX", "工作表", "#FF288C60"),
        new DesignCard("设备接口协议.pdf", "PDF", "协议文档", "#FFE05246")
    };

    internal event EventHandler? OpenRequested;
    internal event EventHandler? ExpansionChanged;

    internal double ExpansionProgress
    {
        get => (double)GetValue(ExpansionProgressProperty);
        private set => SetValue(ExpansionProgressProperty, value);
    }

    private bool CanAnimate => !_isInteractionSuspended && AnimationsEnabled && IsVisible && Motion.ShouldAnimate(this)
        && !DesignerProperties.GetIsInDesignMode(this);

    #endregion

    #region 悬停与菜单生命周期

    /// <summary>为窗口自有菜单保留展开区域；卡片菜单通过模板事件自动参与。</summary>
    internal void ObserveContextMenu(ContextMenu menu)
    {
        if (!_observedMenuSet.Add(menu)) return;
        menu.Opened += OnContextMenuOpened;
        menu.Closed += OnContextMenuClosed;
    }

    private void OnContextMenuOpened(object sender, RoutedEventArgs arguments)
    {
        if (_isInteractionSuspended || sender is not ContextMenu menu) return;
        _openMenuSet.Add(menu);
        UpdateHoverExpansion();
    }

    private void OnContextMenuClosed(object sender, RoutedEventArgs arguments)
    {
        if (sender is not ContextMenu menu) return;
        _openMenuSet.Remove(menu);
        RefreshHoverExpansion();
    }

    private void RefreshHoverExpansion()
    {
        if (_collapseTimer is null) return;
        _isPointerInside = IsMouseOver;
        UpdateHoverExpansion();
    }

    private void UpdateHoverExpansion()
    {
        _collapseTimer.Stop();
        if (_isInteractionSuspended || !HoverExpansionEnabled || DesignerProperties.GetIsInDesignMode(this)) return;
        if (_isPointerInside || KeepExpanded || _openMenuSet.Count > 0)
            SetCurrentValue(IsExpandedProperty, true);
        else if (IsExpanded)
            _collapseTimer.Start();
    }

    private void CollapseAfterPointerLeaves()
    {
        _collapseTimer.Stop();
        if (_isInteractionSuspended || !HoverExpansionEnabled || _isPointerInside || KeepExpanded || _openMenuSet.Count > 0) return;
        SetCurrentValue(IsExpandedProperty, false);
    }

    private void SuspendInteraction()
    {
        _isInteractionSuspended = true;
        _isPointerInside = false;
        _collapseTimer.Stop();
        _openMenuSet.Clear();
        if (HoverExpansionEnabled) SetCurrentValue(IsExpandedProperty, false);
        StopAnimations();
    }

    private void UpdateExpansion()
    {
        AnimateExpansion();
        ExpansionChanged?.Invoke(this, EventArgs.Empty);
    }

    #endregion

    /// <summary>继承动效开关关闭时立即停止已有时钟，不等待下一次交互。</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs arguments)
    {
        base.OnPropertyChanged(arguments);
        if (arguments.Property == Motion.IsEnabledProperty && arguments.NewValue is false && FrontPitch is not null)
            StopAnimations();
    }

    #region 卡片与前盖动画

    private void AnimateExpansion()
    {
        if (FileCards is null) return;
        if (!CanAnimate)
        {
            StopAnimations();
            return;
        }
        double target = IsExpanded ? 1 : 0;
        double current = ExpansionProgress;
        BeginAnimation(ExpansionProgressProperty, null);
        ExpansionProgress = target;
        if (CanAnimate)
        {
            BeginAnimation(ExpansionProgressProperty, new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }
        AnimateFolderHover(IsMouseOver);
    }

    private void SynchronizeCardContainers()
    {
        if (FileCards.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated) return;
        foreach (ContentPresenter container in _cardContainerList)
        {
            container.MouseEnter -= RaiseHoveredCard;
            container.MouseLeave -= RestoreHoveredCard;
        }
        _cardContainerList.Clear();
        for (int index = 0; index < FileCards.Items.Count; index++)
        {
            if (FileCards.ItemContainerGenerator.ContainerFromIndex(index) is not ContentPresenter container) continue;
            // Template transforms are shared by the style; each animated card needs its own mutable instance.
            container.RenderTransform = new TransformGroup
            {
                Children = { new RotateTransform(), new TranslateTransform() }
            };
            container.MouseEnter += RaiseHoveredCard;
            container.MouseLeave += RestoreHoveredCard;
            _cardContainerList.Add(container);
        }
        UpdateCardPoses();
    }

    private void UpdateCardPoses()
    {
        double progress = ExpansionProgress;
        for (int index = 0; index < _cardContainerList.Count; index++)
        {
            ContentPresenter container = _cardContainerList[index];
            container.Visibility = index < 4 ? Visibility.Visible : Visibility.Collapsed;
            container.IsHitTestVisible = IsExpanded;
            Canvas.SetLeft(container, 43 + index * 3 + progress * index * 7);
            Canvas.SetTop(container, 226 + index * 3 - progress * (201 - index * 29));
            Panel.SetZIndex(container, container.IsMouseOver && IsExpanded ? 10 : index);
            var transforms = (TransformGroup)container.RenderTransform;
            ((RotateTransform)transforms.Children[0]).Angle = -3 + index * 1.5 + progress * (-5 + index * 3);
            if (!IsExpanded)
            {
                var translation = (TranslateTransform)transforms.Children[1];
                translation.BeginAnimation(TranslateTransform.YProperty, null);
                translation.Y = 0;
            }
        }
    }

    private void RaiseHoveredCard(object sender, MouseEventArgs arguments)
    {
        if (!IsExpanded || sender is not ContentPresenter container) return;
        Panel.SetZIndex(container, 10);
        AnimateCardHover(container, -12);
    }

    private void RestoreHoveredCard(object sender, MouseEventArgs arguments)
    {
        if (sender is not ContentPresenter container) return;
        Panel.SetZIndex(container, _cardContainerList.IndexOf(container));
        AnimateCardHover(container, 0);
    }

    private void AnimateCardHover(ContentPresenter container, double target)
    {
        var transforms = (TransformGroup)container.RenderTransform;
        var translation = (TranslateTransform)transforms.Children[1];
        AnimateTransform(translation, TranslateTransform.YProperty, target, 170);
    }

    private void AnimateFolderHover(bool isHovered)
    {
        if (FrontPitch is null) return;
        AnimateTransform(FrontPitch, ScaleTransform.ScaleYProperty, isHovered ? .955 : 1, 200);
        AnimateTransform(FolderLean, SkewTransform.AngleXProperty, isHovered ? -.8 : 0, 220);
    }

    private void AnimateTransform(Animatable target, DependencyProperty property, double value, int milliseconds)
    {
        double current = (double)target.GetValue(property);
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
        if (!CanAnimate) return;
        target.BeginAnimation(property, new DoubleAnimation(current, value, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    private void StopAnimations()
    {
        BeginAnimation(ExpansionProgressProperty, null);
        ExpansionProgress = IsExpanded ? 1 : 0;
        FrontPitch.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        FrontPitch.ScaleY = 1;
        FolderLean.BeginAnimation(SkewTransform.AngleXProperty, null);
        FolderLean.AngleX = 0;
        foreach (ContentPresenter container in _cardContainerList)
        {
            var transforms = (TransformGroup)container.RenderTransform;
            var translation = (TranslateTransform)transforms.Children[1];
            translation.BeginAnimation(TranslateTransform.YProperty, null);
            translation.Y = 0;
        }
    }

    #endregion

    private sealed class DesignCard(string name, string extension, string detail, string color)
    {
        public string Name { get; } = name;
        public string Path => Name;
        public string Extension { get; } = extension;
        public string KindLabel => Extension;
        public string Detail { get; } = detail;
        public Brush CoverBrush { get; } = CreateFrozenBrush(color);
        public Brush HeaderBrush { get; } = Brushes.White;
        public ImageSource? Thumbnail => null;
        public bool HasThumbnail => false;
        public string BodyLines => "";
        public ICommand? OpenCommand => null;

        private static Brush CreateFrozenBrush(string color)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromInvariantString(color)!;
            brush.Freeze();
            return brush;
        }
    }
}
