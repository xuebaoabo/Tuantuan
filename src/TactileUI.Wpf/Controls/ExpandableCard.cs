using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TactileUI.Wpf;

/// <summary>保留真实摘要与编辑控件的就地展开宿主；不会复制正文截图或执行保存。</summary>
[TemplatePart(Name = "PART_Detail", Type = typeof(ContentPresenter))]
public class ExpandableCard : HeaderedContentControl, IMotionAware
{
    /// <summary>展开状态；双向绑定到宿主显示状态。</summary>
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(ExpandableCard), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnExpandedChanged));
    /// <summary>详细内容，可为宿主现有编辑控件。</summary>
    public static readonly DependencyProperty DetailContentProperty = DependencyProperty.Register(nameof(DetailContent), typeof(object), typeof(ExpandableCard));
    /// <summary>数据详细内容的呈现模板。</summary>
    public static readonly DependencyProperty DetailContentTemplateProperty = DependencyProperty.Register(nameof(DetailContentTemplate), typeof(DataTemplate), typeof(ExpandableCard));
    private DispatcherOperation? _pendingReveal;

    static ExpandableCard() => DefaultStyleKeyProperty.OverrideMetadata(typeof(ExpandableCard), new FrameworkPropertyMetadata(typeof(ExpandableCard)));

    /// <summary>创建真实内容展开宿主；卸载取消待执行的显示过渡。</summary>
    public ExpandableCard() => Unloaded += (_, _) => SettleMotion();

    /// <summary>是否展开详情。</summary>
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    /// <summary>真实详情内容；库不更改其 DataContext。</summary>
    public object? DetailContent { get => GetValue(DetailContentProperty); set => SetValue(DetailContentProperty, value); }
    /// <summary>详情数据模板。</summary>
    public DataTemplate? DetailContentTemplate { get => (DataTemplate?)GetValue(DetailContentTemplateProperty); set => SetValue(DetailContentTemplateProperty, value); }

    private static void OnExpandedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (ExpandableCard)sender;
        card._pendingReveal?.Abort();
        if (!card.IsLoaded || !Motion.ShouldAnimate(card)) return;
        // Template triggers must first expose the actual new presenter; an older queued transition is never replayed.
        card._pendingReveal = card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            card._pendingReveal = null;
            if (card.GetTemplateChild(card.IsExpanded ? "PART_Detail" : "PART_Summary") is ContentPresenter presenter)
                Motion.AnimateElement(presenter);
        }));
    }

    void IMotionAware.SettleMotion() => SettleMotion();

    /// <summary>立即停止本控件的内容过渡，保留真实展开状态。</summary>
    protected virtual void SettleMotion()
    {
        _pendingReveal?.Abort();
        _pendingReveal = null;
        if (GetTemplateChild("PART_Detail") is ContentPresenter detail) detail.BeginAnimation(OpacityProperty, null);
        if (GetTemplateChild("PART_Summary") is ContentPresenter summary) summary.BeginAnimation(OpacityProperty, null);
    }
}
