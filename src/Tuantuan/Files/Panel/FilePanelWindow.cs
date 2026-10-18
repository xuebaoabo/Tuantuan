using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tuantuan.Files.Views;

namespace Tuantuan.Files;

/// <summary>与完整工作台共享数据、任务与上下文的桌面收件轻面板。</summary>
internal sealed class FilePanelWindow : Window
{
    private readonly FileAssistantService _service;
    private readonly Action<string?, string?> _openWorkbench;
    private readonly StackPanel _body;
    private readonly FilePanelLayout _layout;
    private string _inboxSignature = "";
    private string _duplicatesSignature = "";
    private readonly DockPanel _monitor;
    private readonly TextBlock _receipt;
    private readonly Border _dropArea;
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _isClosed;
    private bool _isCollapsed;
    private double _expandedHeight = 620;
    private long _catalogRevision;
    private long _summaryCacheRevision = -1;
    private long _summaryRequestedRevision = -1;
    private int _ruleMatchCount;
    private string _ruleSummaryError = "";
    private CancellationTokenSource? _summaryCancellation;
    private Task? _summaryTask;

    internal FilePanelWindow(FileAssistantService service, Action<string?, string?> openWorkbench)
    {
        _service = service; _openWorkbench = openWorkbench;
        Title = "团团 · 文件轻面板"; Width = 390; Height = 620; MinWidth = 350; MinHeight = 140;
        Background = FileUi.Cream; Foreground = FileUi.Ink;
        FileUi.ApplyWindowChrome(this);
        FileTheme.Attach(this, _service.Store);
        ShowInTaskbar = false; Topmost = true; AllowDrop = true;
        _layout = new FilePanelLayout();
        _body = _layout.Body; _monitor = _layout.Monitor; _receipt = _layout.Receipt; _dropArea = _layout.DropArea;
        _layout.PinButton.Click += (_, _) => Topmost = !Topmost;
        _layout.PinButton.SetBinding(OpacityProperty, new System.Windows.Data.Binding(nameof(Topmost))
        { Source = this, Converter = new PanelPinnedOpacityConverter() });
        _layout.CollapseButton.Click += (_, _) => ToggleCollapsed();
        _layout.CloseButton.Click += (_, _) => Close();
        _layout.Header.MouseLeftButtonDown += (_, e) =>
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source is not null && source != _layout.Header && source is not System.Windows.Controls.Primitives.ButtonBase)
                source = VisualTreeHelper.GetParent(source);
            if (source is System.Windows.Controls.Primitives.ButtonBase) return;
            if (e.ClickCount == 1 && e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        _layout.ExpandButton.Click += (_, _) => Expand();
        _layout.ManageButton.Click += (_, _) => Expand("locations");
        _layout.OrganizeButton.Click += (_, _) => Expand("preview");
        _layout.DuplicatesButton.Click += (_, _) => Expand("duplicates");
        _layout.InboxButton.Click += (_, _) => Expand("inbox");
        _dropArea.MouseLeftButtonDown += (_, _) => SelectFiles();
        Content = _layout;
        DragOver += (_, e) => { bool accepts = e.Data.GetDataPresent(DataFormats.FileDrop); e.Effects = accepts ? DragDropEffects.Link : DragDropEffects.None; FileUi.SetThemeBrush(_dropArea, System.Windows.Controls.Control.BorderBrushProperty, accepts ? FileUi.Caramel : FileUi.Line); _dropArea.BorderThickness = new Thickness(accepts ? 2 : 1); e.Handled = true; };
        DragLeave += (_, _) => ResetDropHighlight();
        Drop += (_, e) => { ResetDropHighlight(); if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) RunAsync(() => _service.IntakeAsync(paths)); e.Handled = true; };
        _service.Changed += OnChanged; _service.Receipt += OnReceipt;
        _service.Catalog.Changed += OnCatalogChanged;
        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RenderSummary(); };
        Closed += (_, _) =>
        {
            _isClosed = true; _refreshTimer.Stop(); _service.Changed -= OnChanged; _service.Receipt -= OnReceipt;
            _service.Catalog.Changed -= OnCatalogChanged; _summaryCancellation?.Cancel(); _summaryCancellation?.Dispose();
            try { _service.Store.SetSetting("files.panel.window", new FileWindowPlacement { Left = Left, Top = Top, Width = Width, Height = _isCollapsed ? _expandedHeight : Height, IsTopmost = Topmost, IsCollapsed = _isCollapsed }); }
            catch (Exception exception) { System.Diagnostics.Trace.TraceError("Save panel position: {0}", exception); }
        };
        FileWindowPlacement placement = _service.Store.GetSetting("files.panel.window", new FileWindowPlacement());
        if (placement.Width > 0)
        {
            Width = Math.Clamp(placement.Width, MinWidth, SystemParameters.VirtualScreenWidth);
            Height = Math.Clamp(placement.Height, 300, SystemParameters.VirtualScreenHeight);
            Topmost = placement.IsTopmost;
            Left = Math.Clamp(placement.Left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width);
            Top = Math.Clamp(placement.Top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Math.Min(Height, SystemParameters.VirtualScreenHeight));
            WindowStartupLocation = WindowStartupLocation.Manual;
        }
        else { WindowStartupLocation = WindowStartupLocation.Manual; Left = Math.Max(0, SystemParameters.WorkArea.Right - Width - 32); Top = Math.Max(0, SystemParameters.WorkArea.Bottom - Height - 32); }
        RenderSummary();
        if (placement.IsCollapsed) ToggleCollapsed();
    }

    private void RenderSummary()
    {
        if (_isClosed) return;
        IReadOnlyList<ManagedFile> inbox = _service.Catalog.LoadFiles(new FileQuery { Inbox = true, Limit = 3 });
        int pending = _service.Catalog.CountFiles(new FileQuery { Inbox = true });
        QueueRuleSummary();
        _layout.OrganizeText.Text = pending > 0 ? $"智能整理预览（{pending} 份待整理）" : $"智能整理预览（{_service.Catalog.CountFiles()} 份文件）";
        UpdateRuleHint();
        int groupCount = _service.Duplicates.CurrentGroups.Count(group => group.Members.Count > 1);
        _layout.DuplicatesTitle.Text = $"重复文件（{groupCount} 组）";
        FileDuplicateGroup[] groups = _service.Duplicates.CurrentGroups.Where(group => group.Members.Count > 1).Take(2).ToArray();
        string duplicatesSignature = _service.Duplicates.IsScanComplete + ":" + string.Join("|", groups.Select(group =>
            group.Sha256 + ":" + group.Members.Count + ":" + group.Members[0].File.Id + ":" + group.Members[0].File.Name));
        if (_duplicatesSignature != duplicatesSignature)
        {
            _duplicatesSignature = duplicatesSignature;
            _layout.DuplicateRows.Children.Clear();
            foreach (FileDuplicateGroup group in groups)
                _layout.DuplicateRows.Children.Add(PanelFileRow(group.Members[0].File, $"{group.Members.Count} 份", () => Expand("duplicates")));
            if (groupCount == 0) _layout.DuplicateRows.Children.Add(FileUi.Text(_service.Duplicates.IsScanComplete ? "这个范围内暂未发现重复副本" : "选择范围，核对重复的文件内容", 11, FileUi.Muted));
        }
        _layout.InboxTitle.Text = $"待整理（{pending} 份）";
        string inboxSignature = string.Join("|", inbox.Select(file => file.Id + ":" + file.Name + ":" + file.Extension + ":" + file.PendingItemCount));
        if (_inboxSignature != inboxSignature || _layout.InboxRows.Children.Count == 0)
        {
            _inboxSignature = inboxSignature;
            _layout.InboxRows.Children.Clear();
            foreach (ManagedFile file in inbox)
                _layout.InboxRows.Children.Add(PanelFileRow(file, file.PendingItemCount > 0 ? "待跟进" : "查看", () => Expand("all", file.Id)));
            if (pending == 0) _layout.InboxRows.Children.Add(FileUi.Text("收件箱为空，拖入文件开始收纳。", 12, FileUi.Muted));
        }
        int monitoring = _service.Catalog.LoadLocations().Count(location => location.IsMonitoring);
        _layout.MonitorText.Text = $"正在守护 {monitoring} 个授权位置";
    }

    private void UpdateRuleHint()
    {
        string hint = "无需配置规则，先生成分类建议，再确认整理";
        if (_summaryCacheRevision == _catalogRevision && _ruleMatchCount > 0) hint += $" · 另有 {_ruleMatchCount} 份符合自定义规则";
        _layout.RuleHint.Text = hint;
    }

    private static FrameworkElement PanelFileRow(ManagedFile file, string action, Action open)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        Button button = FileUi.TextButton(action, open, FileUi.Caramel); button.Padding = new Thickness(5, 3, 0, 3); DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
        FrameworkElement badge = FileUi.FileBadge(file.Extension, 24); badge.Margin = new Thickness(0, 0, 7, 0); DockPanel.SetDock(badge, Dock.Left); row.Children.Add(badge);
        TextBlock name = FileUi.Text(file.Name, 11); name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(name); return row;
    }

    private void Expand(string? view = null, string? fileId = null) { _openWorkbench(view, fileId); Hide(); }
    private void ToggleCollapsed()
    {
        if (!_isCollapsed) _expandedHeight = Height;
        _isCollapsed = !_isCollapsed; _body.Visibility = _isCollapsed ? Visibility.Collapsed : Visibility.Visible;
        _dropArea.Visibility = _isCollapsed ? Visibility.Collapsed : Visibility.Visible; Height = _isCollapsed ? 180 : _expandedHeight;
    }
    private void ResetDropHighlight() { FileUi.SetThemeBrush(_dropArea, System.Windows.Controls.Control.BorderBrushProperty, FileUi.Line); _dropArea.BorderThickness = new Thickness(0); }

    private void SelectFiles()
    {
        FileUi.ShowIntakeSourceMenu(this, _dropArea, (paths, containsFolders) =>
        {
            bool includeSubdirectories = true;
            bool classifyByFolder = true;
            if (containsFolders)
            {
                var form = new FileForm(this, "收纳文件夹中的文件");
                var options = new FolderIntakeOptionsView();
                options.SelectedPaths.Text = string.Join("\n", paths);
                form.Fields.Children.Add(options);
                if (form.ShowDialog() != true) return;
                includeSubdirectories = options.IncludeSubdirectories.IsChecked == true;
                classifyByFolder = options.ClassifyByFolder.IsChecked == true;
            }
            RunAsync(async () =>
            {
                await _service.IntakeAsync(paths, includeSubdirectories: includeSubdirectories, classifyByFolder: classifyByFolder);
                if (containsFolders && classifyByFolder)
                {
                    string? collectionId = paths.Length == 1 ? _service.FindFolderCollectionId(paths[0]) : null;
                    Expand(collectionId is null ? "all" : "collection:" + collectionId);
                }
            });
        });
    }

    private void RunAsync(Func<Task> action) => _ = RunObservedAsync(action);

    private async Task RunObservedAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { _service.Notify("已取消后续收纳。"); }
        catch (Exception exception) { System.Diagnostics.Trace.TraceError("File panel: {0}", exception); _service.Notify("收纳未完成：" + exception.Message, true); }
    }

    private void OnChanged()
    {
        if (!_isClosed) Dispatcher.BeginInvoke(() => { if (!_isClosed && !_refreshTimer.IsEnabled) _refreshTimer.Start(); });
    }

    private void OnCatalogChanged() => Interlocked.Increment(ref _catalogRevision);

    private void QueueRuleSummary()
    {
        long revision = _catalogRevision;
        if (_summaryCacheRevision == revision || _summaryRequestedRevision == revision) return;
        _summaryRequestedRevision = revision; _ruleSummaryError = "";
        if (!_service.Catalog.LoadRules().Any(rule => rule.Enabled))
        {
            _summaryCancellation?.Cancel();
            _ruleMatchCount = 0; _summaryCacheRevision = revision;
            UpdateRuleHint();
            return;
        }
        _summaryCancellation?.Cancel(); _summaryCancellation?.Dispose(); _summaryCancellation = new CancellationTokenSource();
        _summaryTask = ComputeRuleSummaryAsync(revision, _summaryCancellation.Token);
    }

    private async Task ComputeRuleSummaryAsync(long revision, CancellationToken cancellationToken)
    {
        try
        {
            int matched = await _service.RunBackgroundAsync("计算轻面板整理摘要", async (task, token) =>
            {
                IReadOnlyList<FileRule> rules = _service.Catalog.LoadRules();
                int count = 0, completed = 0;
                int total = _service.Catalog.CountFiles(new FileQuery { Inbox = true });
                for (int offset = 0; ; offset += 200)
                {
                    await task.WaitIfPausedAsync(token);
                    IReadOnlyList<ManagedFile> batch = _service.Catalog.LoadFiles(new FileQuery { Inbox = true, Offset = offset, Limit = 200 });
                    foreach (ManagedFile file in batch)
                    {
                        await task.WaitIfPausedAsync(token);
                        if (_service.Rules.EvaluateRules([file], rules).Single().State == FileRuleMatchState.Match) count++;
                        if (++completed % 20 == 0) task.Report(completed, total);
                    }
                    if (batch.Count < 200) break;
                }
                task.Report(completed, total); return count;
            }, cancellationToken);
            if (_isClosed || cancellationToken.IsCancellationRequested || revision != _catalogRevision) return;
            _ruleMatchCount = matched; _summaryCacheRevision = revision; UpdateRuleHint();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (_isClosed || cancellationToken.IsCancellationRequested || revision != _catalogRevision) return;
            _ruleSummaryError = exception.Message; System.Diagnostics.Trace.TraceError("Panel summary: {0}", exception);
        }
    }

    private void OnReceipt(FileReceipt receipt)
    {
        if (!_isClosed) Dispatcher.BeginInvoke(() => { _receipt.Text = receipt.Message; FileUi.SetThemeBrush(_receipt, System.Windows.Controls.Control.ForegroundProperty, receipt.IsError ? FileUi.Danger : FileUi.Muted); });
    }

    private sealed class PanelPinnedOpacityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is true ? 1d : .45d;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }
}
