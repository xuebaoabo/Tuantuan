using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TactileUI.Wpf;

/// <summary>可模板化的本地命令搜索。宿主负责放置面板、快捷键和业务异常处理；不注册全局按键。</summary>
[TemplatePart(Name = "PART_Search", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_Results", Type = typeof(ListBox))]
[TemplatePart(Name = "PART_Status", Type = typeof(TextBlock))]
[TemplatePart(Name = "PART_Close", Type = typeof(Button))]
public class CommandPalette : Control
{
    #region 状态与依赖属性
    /// <summary>宿主命令集合，可使用 ObservableCollection 动态更新。</summary>
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(CommandPalette), new PropertyMetadata(null, OnItemsSourceChanged));
    /// <summary>打开状态，可双向绑定。</summary>
    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(CommandPalette), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOpenChanged));
    /// <summary>当前搜索文本。</summary>
    public static readonly DependencyProperty QueryProperty = DependencyProperty.Register(nameof(Query), typeof(string), typeof(CommandPalette), new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnQueryChanged));
    /// <summary>可选结果模板，数据为 CommandItem；未指定时使用带匹配高亮的默认呈现。</summary>
    public static readonly DependencyProperty ResultTemplateProperty = DependencyProperty.Register(nameof(ResultTemplate), typeof(DataTemplate), typeof(CommandPalette), new PropertyMetadata(null, OnQueryChanged));
    private TextBox? _search;
    private ListBox? _results;
    private TextBlock? _status;
    private Button? _close;
    private IInputElement? _previousFocus;
    private DispatcherOperation? _focusOperation;
    private DispatcherOperation? _compositionResetOperation;
    private bool _isComposing;
    private bool _suppressCommitKey;
    private bool _isExecuting;
    private bool _isSynchronizing;
    private readonly List<CommandItem> _filteredCommandList = new();

    static CommandPalette() => DefaultStyleKeyProperty.OverrideMetadata(typeof(CommandPalette), new FrameworkPropertyMetadata(typeof(CommandPalette)));

    /// <summary>创建无计时器、无后台工作的面板。</summary>
    public CommandPalette()
    {
        Visibility = Visibility.Collapsed;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(this, KeyboardNavigationMode.Cycle);
        Unloaded += (_, _) =>
        {
            _focusOperation?.Abort();
            _focusOperation = null;
            _compositionResetOperation?.Abort();
            _compositionResetOperation = null;
            _isComposing = false;
            _suppressCommitKey = false;
            if (IsOpen) Close();
            _previousFocus = null;
        };
    }

    /// <summary>宿主命令集合。</summary>
    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    /// <summary>当前是否打开。</summary>
    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }
    /// <summary>当前搜索文本。</summary>
    public string Query { get => (string)GetValue(QueryProperty); set => SetValue(QueryProperty, value); }
    /// <summary>可选结果模板。</summary>
    public DataTemplate? ResultTemplate { get => (DataTemplate?)GetValue(ResultTemplateProperty); set => SetValue(ResultTemplateProperty, value); }
    /// <summary>当前过滤结果的只读快照，保持宿主命令对象身份。</summary>
    public IReadOnlyList<CommandItem> FilteredCommands => _filteredCommandList.AsReadOnly();
    /// <summary>面板关闭后触发；可用于宿主窗口关闭。</summary>
    public event EventHandler? Closed;
    #endregion

    #region 输入与命令执行
    /// <summary>打开面板、记录焦点并将焦点移入搜索框。</summary>
    public void Open() => SetCurrentValue(IsOpenProperty, true);
    /// <summary>关闭面板并尽可能归还打开前的焦点。</summary>
    public void Close() => SetCurrentValue(IsOpenProperty, false);

    /// <summary>执行选中项；执行前再次检查 CanExecute，未选择/禁用/组合输入中返回 false。</summary>
    public bool ExecuteSelected()
    {
        if (!IsOpen || _isExecuting || _isComposing || _suppressCommitKey || _results is null) return false;
        int index = _results.SelectedIndex;
        if (index < 0 || index >= _filteredCommandList.Count) return false;
        CommandItem item = _filteredCommandList[index];
        if (!item.Command.CanExecute(item.Parameter))
        {
            if (_status is not null) _status.Text = "此操作当前不可用";
            return false;
        }
        _isExecuting = true;
        try
        {
            // 先归还焦点，再让宿主命令切换窗口；动画永远不决定执行时间。
            Close();
            item.Command.Execute(item.Parameter);
            return true;
        }
        finally { _isExecuting = false; }
    }

    /// <inheritdoc />
    public override void OnApplyTemplate()
    {
        DetachTemplateEvents();
        base.OnApplyTemplate();
        _search = GetTemplateChild("PART_Search") as TextBox;
        _results = GetTemplateChild("PART_Results") as ListBox;
        _status = GetTemplateChild("PART_Status") as TextBlock;
        _close = GetTemplateChild("PART_Close") as Button;
        if (_search is not null)
        {
            _search.TextChanged += OnSearchChanged;
            TextCompositionManager.AddPreviewTextInputStartHandler(_search, OnCompositionStarted);
            TextCompositionManager.AddPreviewTextInputUpdateHandler(_search, OnCompositionStarted);
            TextCompositionManager.AddPreviewTextInputHandler(_search, OnCompositionCompleted);
            AutomationProperties.SetName(_search, "搜索已有功能与操作");
        }
        if (_results is not null) _results.MouseDoubleClick += OnResultDoubleClick;
        if (_close is not null) _close.Click += OnCloseClicked;
        RefreshResults();
        if (IsOpen) ScheduleSearchFocus();
    }

    /// <inheritdoc />
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (!IsOpen || e.Key == Key.ImeProcessed || _isComposing || _suppressCommitKey) return;
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key is Key.Up or Key.Down && _results is not null && _filteredCommandList.Count > 0)
        {
            int direction = e.Key == Key.Down ? 1 : -1;
            _results.SelectedIndex = Math.Clamp(_results.SelectedIndex + direction, 0, _filteredCommandList.Count - 1);
            _results.ScrollIntoView(_results.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && !e.IsRepeat
            && (_search?.IsKeyboardFocusWithin == true || _results?.IsKeyboardFocusWithin == true))
        {
            ExecuteSelected();
            e.Handled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (e.Key is Key.Enter or Key.ImeProcessed) _suppressCommitKey = false;
    }
    #endregion

    #region 集合、模板与焦点
    private static void OnItemsSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var palette = (CommandPalette)sender;
        if (e.OldValue is INotifyCollectionChanged oldCollection) CollectionChangedEventManager.RemoveHandler(oldCollection, palette.OnCollectionChanged);
        if (e.NewValue is INotifyCollectionChanged newCollection) CollectionChangedEventManager.AddHandler(newCollection, palette.OnCollectionChanged);
        palette.RefreshResults();
    }

    private static void OnQueryChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((CommandPalette)sender).RefreshResults();
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshResults();

    private static void OnIsOpenChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var palette = (CommandPalette)sender;
        if ((bool)e.NewValue)
        {
            palette._previousFocus = Keyboard.FocusedElement;
            palette.Visibility = Visibility.Visible;
            palette.SetCurrentValue(QueryProperty, string.Empty);
            palette.ApplyTemplate();
            palette.RefreshResults();
            palette.ScheduleSearchFocus();
        }
        else
        {
            palette._focusOperation?.Abort();
            palette._focusOperation = null;
            palette._compositionResetOperation?.Abort();
            palette._compositionResetOperation = null;
            palette.Visibility = Visibility.Collapsed;
            palette._isComposing = false;
            palette._suppressCommitKey = false;
            if (palette._previousFocus is UIElement { IsVisible: true, IsEnabled: true } target) target.Focus();
            palette._previousFocus = null;
            palette.Closed?.Invoke(palette, EventArgs.Empty);
        }
    }

    private void ScheduleSearchFocus()
    {
        _focusOperation?.Abort();
        _focusOperation = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _focusOperation = null;
            if (IsOpen && IsVisible) { _search?.Focus(); _search?.SelectAll(); }
        });
    }

    private void RefreshResults()
    {
        CommandItem? selected = _results?.SelectedItem is ListBoxItem { Tag: CommandItem item } ? item : null;
        _filteredCommandList.Clear();
        if (ItemsSource is not null) _filteredCommandList.AddRange(ItemsSource.OfType<CommandItem>().Where(command => command.Matches(Query ?? string.Empty)));
        if (_search is not null && _search.Text != Query)
        {
            _isSynchronizing = true;
            _search.Text = Query ?? string.Empty;
            _isSynchronizing = false;
        }
        if (_results is not null)
        {
            _results.Items.Clear();
            foreach (CommandItem command in _filteredCommandList)
            {
                var container = new ListBoxItem { Tag = command, Padding = new Thickness(10, 8, 10, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                if (ResultTemplate is not null) { container.Content = command; container.ContentTemplate = ResultTemplate; }
                else container.Content = CreateResultContent(command);
                AutomationProperties.SetName(container, command.Title);
                _results.Items.Add(container);
            }
            int selectedIndex = selected is null ? 0 : _filteredCommandList.IndexOf(selected);
            _results.SelectedIndex = _filteredCommandList.Count == 0 ? -1 : Math.Max(0, selectedIndex);
        }
        if (_status is not null) _status.Text = _filteredCommandList.Count == 0 ? "没有匹配的已实现操作" : $"{_filteredCommandList.Count} 项 · ↑↓ 选择 · Enter 执行 · Esc 返回";
    }

    private FrameworkElement CreateResultContent(CommandItem command)
    {
        var panel = new StackPanel();
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        string query = (Query ?? string.Empty).Trim();
        int start = query.Length == 0 ? -1 : command.Title.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        if (start >= 0)
        {
            title.Inlines.Add(new Run(command.Title[..start]));
            var match = new Run(command.Title.Substring(start, query.Length));
            match.SetResourceReference(TextElement.ForegroundProperty, "Tactile.AccentBrush");
            match.TextDecorations = TextDecorations.Underline;
            title.Inlines.Add(match);
            title.Inlines.Add(new Run(command.Title[(start + query.Length)..]));
        }
        else title.Text = command.Title;
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock { Text = command.Description, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        if (!command.Command.CanExecute(command.Parameter)) panel.Children.Add(new TextBlock { Text = "当前不可用", FontSize = 11 });
        return panel;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isSynchronizing && _search is not null) SetCurrentValue(QueryProperty, _search.Text);
    }
    private void OnCompositionStarted(object sender, TextCompositionEventArgs e)
    {
        _compositionResetOperation?.Abort();
        _isComposing = true;
    }
    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        if (_isComposing) _suppressCommitKey = true;
        _isComposing = false;
        _compositionResetOperation?.Abort();
        // 只抑制当前输入周期；鼠标选候选或空格确认不能让后续命令永久失效。
        _compositionResetOperation = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _compositionResetOperation = null;
            _suppressCommitKey = false;
        });
    }
    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(_results!, e.OriginalSource as DependencyObject) is ListBoxItem) ExecuteSelected();
    }
    private void DetachTemplateEvents()
    {
        if (_search is not null)
        {
            _search.TextChanged -= OnSearchChanged;
            TextCompositionManager.RemovePreviewTextInputStartHandler(_search, OnCompositionStarted);
            TextCompositionManager.RemovePreviewTextInputUpdateHandler(_search, OnCompositionStarted);
            TextCompositionManager.RemovePreviewTextInputHandler(_search, OnCompositionCompleted);
        }
        if (_results is not null) _results.MouseDoubleClick -= OnResultDoubleClick;
        if (_close is not null) _close.Click -= OnCloseClicked;
    }
    #endregion
}
