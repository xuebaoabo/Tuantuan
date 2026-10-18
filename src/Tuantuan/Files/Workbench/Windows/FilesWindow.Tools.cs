using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Text.Json;
using Tuantuan.Files.ToolPages;
using Tuantuan.Files.ToolPages.Editors;

namespace Tuantuan.Files;

internal sealed partial class FilesWindow
{
    private RulesPage? _rulesPage;
    private LocationsPage? _locationsPage;
    private HistoryPage? _historyPage;
    private HistoryPage? _recycleHistoryPage;
    private string _renderedRulesKey = "";
    private string _renderedLocationsKey = "";
    private readonly Dictionary<string, RuleCard> _ruleCardDictionary = new();

    #region 文件操作与预览
    private Task StartFileOperationAsync(FileActionKind kind, IReadOnlyList<ManagedFile>? selected = null) =>
        FileOperationDialogs.StartAsync(this, _service, kind, selected ?? SelectedFiles(),
            canContinue: () => !_isClosed, onExecuted: () => { if (!_isClosed) RefreshWorkspace(); });

    private async Task PreviewRulesAsync(string? ruleId)
    {
        IReadOnlyList<ManagedFile>? scope = _view == "rules" ? null : CurrentScopeFiles();
        if (scope is { Count: 0 }) { _service.Notify("当前范围没有可以预览的文件。"); return; }
        FileOperationPlan plan = await _service.RunBackgroundAsync("计算规则预览", (_, token) =>
            _service.Rules.PreviewRulesAsync(scope ?? LoadAllFiles(cancellationToken: token), ruleId, token));
        await ConfirmAndExecutePlanAsync(plan);
    }

    private async Task ConfirmAndExecutePlanAsync(FileOperationPlan plan, bool intake = false, Func<FileOperationPlan, Task<IReadOnlyList<FileOperationRecord>>>? executePlan = null)
    {
        if (_isClosed) return;
        IReadOnlyList<FileOperationRecord>? results = await FileOperationDialogs.ConfirmAndExecuteAsync(this, _service, plan, intake, executePlan);
        if (results is null || _isClosed) return;
        if (intake && results.Any(record => record.Status == FileOperationStatus.Succeeded) && plan.FolderClassifications.Count > 0)
            NavigateToFolderCollections(plan.FolderClassifications.Select(item => item.SelectedDirectory));
        else RefreshWorkspace();
    }

    private static string ActionText(FileActionKind kind) => FileOperationDialogs.ActionText(kind);
    private static string StatusText(FileOperationStatus status) => FileOperationDialogs.StatusText(status);

    private IReadOnlyList<ManagedFile> LoadAllFiles(FileQuery? query = null, CancellationToken cancellationToken = default)
    {
        var files = new List<ManagedFile>();
        for (int offset = 0; ; offset += 2000)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ManagedFile> batch = _service.Catalog.LoadFiles((query ?? new FileQuery()) with { Offset = offset, Limit = 2000 });
            files.AddRange(batch); if (batch.Count < 2000) return files;
        }
    }
    #endregion

    #region 规则流水线
    private void RenderRules()
    {
        if (_rulesPage is null)
        {
            _rulesPage = new RulesPage();
            _rulesPage.CreateRuleButton.Click += (_, _) => EditRule(null);
            _rulesPage.PreviewRulesButton.Click += (_, _) => RunAsync(() => PreviewRulesAsync(null));
            _rulesPage.RefreshCountsButton.Click += (_, _) => { _requestedCountsKey = ""; _countsCacheKey = ""; RefreshRuleCountsView(); };
        }
        IReadOnlyList<FileRule> rules = _service.Catalog.LoadRules();
        string key = JsonSerializer.Serialize(new
        {
            Rules = rules,
            Collections = _service.Catalog.LoadCollections().Select(collection => new { collection.Id, collection.Name }),
            Tags = _service.Catalog.LoadTags().Select(tag => new { tag.Id, tag.Name })
        });
        if (_renderedRulesKey != key)
        {
            var cardList = new List<UIElement>();
            _ruleCardDictionary.Clear();
            foreach (FileRule rule in rules.OrderBy(rule => rule.Priority))
            {
                var card = new RuleCard();
                card.RuleTitle.Text = rule.Name; card.RuleTitle.ToolTip = rule.Name;
                card.DisabledNotice.Visibility = rule.Enabled ? Visibility.Collapsed : Visibility.Visible;
                card.ConflictDescription.Text = rule.Actions.Any(action => action.ConflictPolicy == FileConflictPolicy.AppendNumber) ? "同名追加序号 · 保留两份文件" : "冲突默认跳过 · 不覆盖同名文件";
                card.SourceValue.Text = rule.SourceDirectory.Length == 0 ? "全部已管理文件" : rule.SourceDirectory;
                card.SourceValue.ToolTip = card.SourceValue.Text;
                card.ConditionLabel.Text = rule.MatchAny ? "满足任一匹配条件" : "当满足匹配条件";
                card.ConditionValue.Text = string.Join("；", rule.Conditions.Select(DescribeCondition));
                card.ConditionValue.ToolTip = card.ConditionValue.Text;
                card.TargetValue.Text = string.Join("；", rule.Actions.Select(DescribeAction));
                card.TargetValue.ToolTip = card.TargetValue.Text;
                StackPanel actions = card.ActionButtons;
                bool automatic = FileRuleEngine.HasCurrentAuthorization(rule);
                actions.Children.Add(ToolsSwitch(automatic, automatic ? "自动执行已开启" : "仅生成整理建议", () => ToggleAutomaticRule(rule)));
                Button preview = FileUi.Button("预览命中", () => RunAsync(() => PreviewRulesAsync(rule.Id)));
                FileUi.SetThemeBrush(preview, System.Windows.Controls.Control.BackgroundProperty, FileUi.Sidebar); preview.Margin = new Thickness(12, 0, 6, 0); actions.Children.Add(preview);
                var menu = new ContextMenu();
                Button more = FileUi.IconButton("more", () => menu.IsOpen = true, "规则设置与优先级");
                menu.PlacementTarget = more;
                void AddAction(string title, Action action)
                {
                    var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); menu.Items.Add(item);
                }
                AddAction("编辑规则", () => EditRule(rule));
                AddAction(rule.Enabled ? "停用规则" : "启用规则", () => Run(() => { _service.Catalog.SaveRule(rule with { Enabled = !rule.Enabled }); _service.RefreshMonitoring(); }));
                AddAction("提高优先级", () => MoveRulePriority(rule, -1)); AddAction("降低优先级", () => MoveRulePriority(rule, 1));
                menu.Items.Add(new Separator());
                AddAction("删除规则", () => Run(() => { if (FileUi.Confirm(this, "删除规则", "仅删除规则，不撤销已执行动作或删除文件。")) _service.Catalog.DeleteRule(rule.Id); }));
                more.ContextMenu = menu; actions.Children.Add(more);
                cardList.Add(card);
                _ruleCardDictionary.Add(rule.Id, card);
            }
            if (rules.Count == 0) cardList.Add(ToolsEmptyState("rules", "让团团记住你的整理习惯", "新建一条规则，选择来源、条件和目标位置。"));
            ReplaceToolCards(_rulesPage.RuleCards, cardList);
            _renderedRulesKey = key;
        }
        RefreshRuleCountsView();
        AttachWorkspacePage(_rulesPage);
    }

    private void RefreshRuleCountsView()
    {
        if (_rulesPage is null || _view != "rules") return;
        IReadOnlyList<FileRule> rules = _service.Catalog.LoadRules();
        IReadOnlyList<FileRuleCounts>? counts = GetOrQueueRuleCounts(rules);
        foreach (FileRule rule in rules)
        {
            if (!_ruleCardDictionary.TryGetValue(rule.Id, out RuleCard? card)) continue;
            FileRuleCounts? count = counts?.FirstOrDefault(item => item.RuleId == rule.Id);
            card.HitCount.Text = count is null ? "正在计算" : $"命中 {count.ClaimedMatches} 份";
            string detail = "正在读取真实文件范围…";
            if (count is not null) detail = $"原始匹配 {count.RawMatches} · 前序规则接管 {count.TakenByEarlierRules} · 待正文 {count.PendingContent}";
            else if (_countsError.Length > 0) detail = "统计未完成：" + _countsError;
            card.HitBadge.ToolTip = detail;
        }
    }

    private static void ReplaceToolCards(Panel container, IEnumerable<UIElement> cards)
    {
        // 先完整生成新卡片再替换内容，滚动容器始终保持同一个实例。
        container.Children.Clear();
        foreach (UIElement card in cards) container.Children.Add(card);
    }

    private string DescribeAction(FileRuleAction action) => action.Kind switch
    {
        FileActionKind.AddCollection => "加入「" + (_service.Catalog.LoadCollections().FirstOrDefault(item => item.Id == action.TargetId)?.Name ?? "已删除集合") + "」",
        FileActionKind.AddTag => "标签「" + (_service.Catalog.LoadTags().FirstOrDefault(item => item.Id == action.TargetId)?.Name ?? "已删除标签") + "」",
        _ => ActionText(action.Kind) + " → " + action.TargetDirectory + (action.Subdirectory switch { FileRuleSubdirectory.None => "", FileRuleSubdirectory.FileType => " / 文件类型", _ => " / 年月" }) + " · " + (action.ConflictPolicy == FileConflictPolicy.Skip ? "同名跳过" : "同名追加序号")
    };

    private static string DescribeCondition(FileRuleCondition condition)
    {
        string field = condition.Field switch { FileRuleConditionField.Extension => "扩展名", FileRuleConditionField.Name => "名称包含", FileRuleConditionField.Content => "正文包含", FileRuleConditionField.NameOrContent => "名称或正文包含", FileRuleConditionField.Size => "大小范围", _ => "修改日期范围" };
        string value = condition.Field switch { FileRuleConditionField.Size => $"{condition.MinimumSize?.ToString() ?? "不限"} ～ {condition.MaximumSize?.ToString() ?? "不限"} 字节", FileRuleConditionField.ModifiedUtc => $"{condition.AfterUtc?.ToLocalTime():yyyy-MM-dd} ～ {condition.BeforeUtc?.ToLocalTime():yyyy-MM-dd}", _ => condition.Value };
        return (condition.Exclude ? "排除 " : "") + field + "「" + value + "」";
    }

    private void EditRule(FileRule? existing)
    {
        FileRule original = existing ?? new FileRule { Priority = _service.Catalog.LoadRules().Count };
        var form = new FileForm(this, existing is null ? "新建整理规则" : "编辑整理规则") { Width = 650 };
        var editor = new RuleEditor(); form.Fields.Children.Add(editor);
        TextBox name = editor.NameInput, source = editor.SourceInput;
        name.Text = original.Name; source.Text = original.SourceDirectory;
        editor.BrowseSourceButton.Click += (_, _) => { string? path = FileUi.PickFolder(form, "选择规则来源（仅已授权目录可自动执行）"); if (path is not null) source.Text = path; };
        ComboBox match = editor.MatchChoice; match.SelectedIndex = original.MatchAny ? 1 : 0;
        var conditionList = original.Conditions.ToList(); var actionList = original.Actions.ToList();
        StackPanel conditions = editor.ConditionsPanel, actions = editor.ActionsPanel;
        void RenderEditors()
        {
            conditions.Children.Clear(); actions.Children.Clear();
            foreach (FileRuleCondition condition in conditionList.ToArray())
            {
                var row = new WrapPanel(); row.Children.Add(FileUi.Text(DescribeCondition(condition), 12));
                row.Children.Add(FileUi.Button("编辑", () => { FileRuleCondition? changed = EditRuleCondition(form, condition); if (changed is not null) { conditionList[conditionList.IndexOf(condition)] = changed; RenderEditors(); } }));
                row.Children.Add(FileUi.Button("移除", () => { conditionList.Remove(condition); RenderEditors(); })); conditions.Children.Add(row);
            }
            foreach (FileRuleAction action in actionList.ToArray())
            {
                var row = new WrapPanel(); row.Children.Add(FileUi.Text(DescribeAction(action), 12));
                row.Children.Add(FileUi.Button("移除", () => { actionList.Remove(action); RenderEditors(); })); actions.Children.Add(row);
            }
        }
        editor.AddConditionButton.Click += (_, _) => { FileRuleCondition? condition = EditRuleCondition(form, null); if (condition is not null) { conditionList.Add(condition); RenderEditors(); } };
        editor.AddActionButton.Click += (_, _) => { FileRuleAction? action = EditRuleAction(form); if (action is not null) { actionList.Add(action); RenderEditors(); } };
        CheckBox enabled = editor.EnabledCheck; enabled.IsChecked = original.Enabled;
        RenderEditors(); FileRule? updated = null;
        form.Validate = () =>
        {
            updated = original with { Name = name.Text.Trim(), SourceDirectory = source.Text.Trim(), MatchAny = match.SelectedIndex == 1, Conditions = conditionList.ToArray(), Actions = actionList.ToArray(), Enabled = enabled.IsChecked == true, AutoRun = false, AuthorizedUtc = null, AuthorizationFingerprint = "" };
            FileRuleEngine.ValidateRule(updated); return null;
        };
        if (form.ShowDialog() == true && updated is not null) Run(() => { _service.Catalog.SaveRule(updated); _service.RefreshMonitoring(); _service.Notify("规则已保存，匹配数量已重新计算。"); });
    }

    private static FileRuleCondition? EditRuleCondition(Window owner, FileRuleCondition? current)
    {
        var form = new FileForm(owner, "规则条件");
        var editor = new RuleConditionEditor(); form.Fields.Children.Add(editor);
        ComboBox field = editor.FieldChoice; field.SelectedIndex = (int)(current?.Field ?? FileRuleConditionField.Extension);
        TextBox value = editor.ValueInput; value.Text = current?.Value ?? "";
        TextBox minimum = editor.MinimumInput; minimum.Text = current?.MinimumSize?.ToString() ?? "";
        TextBox maximum = editor.MaximumInput; maximum.Text = current?.MaximumSize?.ToString() ?? "";
        TextBox after = editor.AfterInput; after.Text = current?.AfterUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
        TextBox before = editor.BeforeInput; before.Text = current?.BeforeUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
        CheckBox exclude = editor.ExcludeCheck; exclude.IsChecked = current?.Exclude == true;
        form.Validate = () =>
        {
            if (!TryLong(minimum.Text, out _) || !TryLong(maximum.Text, out _) || !TryDate(after.Text, out _) || !TryDate(before.Text, out _)) return "大小或日期格式无效。";
            return field.SelectedIndex < 4 && string.IsNullOrWhiteSpace(value.Text) ? "请输入关键词或扩展名。" : null;
        };
        if (form.ShowDialog() != true) return null;
        TryLong(minimum.Text, out long? min); TryLong(maximum.Text, out long? max); TryDate(after.Text, out DateTimeOffset? start); TryDate(before.Text, out DateTimeOffset? end);
        return new FileRuleCondition { Field = (FileRuleConditionField)field.SelectedIndex, Value = value.Text.Trim(), Exclude = exclude.IsChecked == true, MinimumSize = min, MaximumSize = max, AfterUtc = start, BeforeUtc = end };
    }

    private FileRuleAction? EditRuleAction(Window owner)
    {
        var form = new FileForm(owner, "规则动作");
        var editor = new RuleActionEditor(); form.Fields.Children.Add(editor);
        ComboBox kind = editor.KindChoice;
        TextBox target = editor.TargetInput;
        editor.BrowseTargetButton.Click += (_, _) => { string? path = FileUi.PickFolder(form, "选择真实归档目标"); if (path is not null) target.Text = path; };
        ComboBox subdirectory = editor.SubdirectoryChoice, conflict = editor.ConflictChoice;
        IReadOnlyList<FileCollection> collections = _service.Catalog.LoadCollections(); IReadOnlyList<FileTag> tags = _service.Catalog.LoadTags();
        ComboBox collection = editor.CollectionChoice, tag = editor.TagChoice;
        collection.ItemsSource = new[] { "请选择" }.Concat(collections.Select(item => item.Name)).ToArray(); collection.SelectedIndex = 0;
        tag.ItemsSource = new[] { "请选择" }.Concat(tags.Select(item => item.Name)).ToArray(); tag.SelectedIndex = 0;
        form.Validate = () =>
        {
            if (kind.SelectedIndex < 2 && !Path.IsPathFullyQualified(target.Text)) return "请选择完整目标目录。";
            if (kind.SelectedIndex == 2 && collection.SelectedIndex <= 0) return "请选择集合；可先在左侧新建。";
            if (kind.SelectedIndex == 3 && tag.SelectedIndex <= 0) return "请选择标签；可先在文件详情添加标签。";
            return null;
        };
        if (form.ShowDialog() != true) return null;
        return new FileRuleAction { Kind = new[] { FileActionKind.Move, FileActionKind.Copy, FileActionKind.AddCollection, FileActionKind.AddTag }[kind.SelectedIndex],
            TargetDirectory = target.Text.Trim(), TargetId = kind.SelectedIndex switch { 2 => collections[collection.SelectedIndex - 1].Id, 3 => tags[tag.SelectedIndex - 1].Id, _ => "" },
            Subdirectory = (FileRuleSubdirectory)subdirectory.SelectedIndex, ConflictPolicy = (FileConflictPolicy)conflict.SelectedIndex };
    }

    private void ToggleAutomaticRule(FileRule rule) => Run(() =>
    {
        if (rule.AutoRun) { _service.Catalog.SaveRule(rule with { AutoRun = false }); _service.RefreshMonitoring(); return; }
        string authorization = "来源：" + rule.SourceDirectory + "\n条件：" + string.Join("；", rule.Conditions.Select(DescribeCondition)) + "\n动作：" + string.Join("；", rule.Actions.Select(DescribeAction)) + "\n仅处理授权目录的后续稳定新增或变更文件，不补跑历史文件。来源目录还需单独启用自动整理权限。";
        if (FileUi.Confirm(this, "授权这条自动规则", authorization)) { _service.Catalog.SaveRule(FileRuleEngine.AuthorizeAutomaticRule(rule)); _service.RefreshMonitoring(); _service.Notify("规则自动授权已保存；目录权限和冲突仍会逐项检查。"); }
    });

    private void MoveRulePriority(FileRule rule, int delta) => Run(() =>
    {
        List<FileRule> rules = _service.Catalog.LoadRules().OrderBy(item => item.Priority).ToList();
        int from = rules.FindIndex(item => item.Id == rule.Id); int to = from + delta;
        if (to < 0 || to >= rules.Count) return;
        rules.RemoveAt(from); rules.Insert(to, rule);
        for (int index = 0; index < rules.Count; index++) _service.Catalog.SaveRule(rules[index] with { Priority = index });
    });
    #endregion

    #region 目录卡片与记录
    private void RenderLocations()
    {
        if (_locationsPage is null)
        {
            _locationsPage = new LocationsPage();
            _locationsPage.AddLocationButton.Click += (_, _) => EditLocation(null);
        }
        IReadOnlyList<FileLocation> locations = _service.Catalog.LoadLocations();
        var indexedCounts = locations.ToDictionary(location => location.Id, location => _service.Catalog.CountFiles(new FileQuery { LocationId = location.Id }));
        string key = JsonSerializer.Serialize(new { Locations = locations, Counts = indexedCounts });
        if (_renderedLocationsKey != key)
        {
            var cardList = new List<UIElement>();
            foreach (FileLocation location in locations)
            {
                var card = new LocationCard();
                string name = Path.GetFileName(location.Path.TrimEnd(Path.DirectorySeparatorChar));
                card.LocationTitle.Text = name.Length > 0 ? name : location.Path;
                card.LocationTitle.ToolTip = card.LocationTitle.Text;
                card.LocationPath.Text = location.Path; card.LocationPath.ToolTip = location.Path;
                card.MonitoringState.Text = location.IsMonitoring ? "● 实时守护中" : "● 已暂停监控";
                FileUi.SetThemeBrush(card.MonitoringBadge, System.Windows.Controls.Control.BackgroundProperty, FileUi.Brush(location.IsMonitoring ? "#F2F8F5" : "#FFF7E8"));
                FileUi.SetThemeBrush(card.MonitoringState, System.Windows.Controls.Control.ForegroundProperty, FileUi.Brush(location.IsMonitoring ? "#366E52" : "#94631E"));
                card.IndexedValue.Text = $"{indexedCounts[location.Id]} 个文件";
                card.PermissionValue.Text = "仅建立索引";
                if (location.CanAutoOrganize) card.PermissionValue.Text = "允许自动整理";
                else if (location.CanOrganizeManually) card.PermissionValue.Text = "允许手动整理";
                FileUi.SetThemeBrush(card.PermissionValue, System.Windows.Controls.Control.ForegroundProperty, location.CanAutoOrganize ? FileUi.Caramel : FileUi.Ink);
                card.ScopeValue.Text = location.IncludeSubdirectories ? "包含子文件夹" : "仅当前文件夹";
                card.PermissionChips.Children.Add(FileUi.Pill(location.CanIndexMetadata ? "文件信息索引" : "索引已关闭", FileUi.Sidebar, FileUi.Muted));
                Border contentPermission = FileUi.Pill(location.CanReadContent ? "正文搜索已授权" : "正文读取未授权", FileUi.Sidebar, FileUi.Muted);
                contentPermission.Margin = new Thickness(6, 0, 0, 0); card.PermissionChips.Children.Add(contentPermission);
                foreach (string pattern in location.ExcludePatterns)
                {
                    Border chip = FileUi.Pill(pattern, FileUi.Sidebar, FileUi.Muted); chip.Margin = new Thickness(0, 2, 6, 2); card.ExclusionChips.Children.Add(chip);
                }
                if (location.ExcludePatterns.Count == 0) card.ExclusionChips.Children.Add(FileUi.Text("未额外设置过滤项", 11, FileUi.Muted));
                card.AutoExclusionValue.Text = "不自动整理：" + string.Join(" · ", location.AutoExcludePatterns);
                card.AutoExclusionValue.Visibility = location.AutoExcludePatterns.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                card.ErrorValue.Text = location.LastError;
                card.ErrorValue.Visibility = location.LastError.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                card.StatusValue.Text = location.Status;
                card.MonitoringButton.Content = location.IsMonitoring ? "暂停监控" : "恢复监控";
                card.PermissionsButton.Click += (_, _) => EditLocation(location);
                card.MonitoringButton.Click += (_, _) => Run(() => { _service.Catalog.SaveLocation(location with { IsMonitoring = !location.IsMonitoring }); _service.RefreshMonitoring(); });
                card.ScanButton.Click += (_, _) => RunAsync(() => _service.ScanLocationAsync(location.Id));
                card.RemoveButton.Click += (_, _) => Run(() =>
                {
                    if (FileUi.Confirm(this, "移除管理位置", "停止这个目录的扫描、监控及自动任务；保留文件身份、事项与操作记录，不触碰原文件。"))
                    { _service.Catalog.DeleteLocation(location.Id); _service.RefreshMonitoring(); }
                });
                cardList.Add(card);
            }
            ReplaceToolCards(_locationsPage.LocationCards, cardList);
            _locationsPage.EmptyState.Content = locations.Count == 0 ? ToolsEmptyState("folder", "添加第一个守护位置", "选一个常用文件夹，团团会在你授权的范围里帮忙。") : null;
            _renderedLocationsKey = key;
        }
        AttachWorkspacePage(_locationsPage);
    }

    private static FrameworkElement ToolsSwitch(bool enabled, string label, Action action)
    {
        var view = new ToolToggleSwitch();
        FileUi.SetThemeBrush(view.Track, System.Windows.Controls.Control.BackgroundProperty, enabled ? FileUi.Brush("#478767") : FileUi.Line);
        view.Thumb.HorizontalAlignment = enabled ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        view.Label.Text = label; FileUi.SetThemeBrush(view.Label, System.Windows.Controls.Control.ForegroundProperty, enabled ? FileUi.Brush("#2A5740") : FileUi.Muted);
        view.ToggleButton.ToolTip = label;
        view.ToggleButton.Click += (_, _) => action();
        return view;
    }

    private static FrameworkElement ToolsEmptyState(string icon, string title, string description)
    {
        var view = new ToolEmptyState();
        view.IconHost.Content = FileUi.Icon(icon, 19, FileUi.Caramel);
        view.Heading.Text = title; view.Description.Text = description;
        return view;
    }

    private void EditLocation(FileLocation? existing)
    {
        string? selected = existing?.Path ?? FileUi.PickFolder(this, "添加管理位置"); if (selected is null) return;
        FileLocation original = existing ?? new FileLocation { Path = selected };
        var form = new FileForm(this, "目录范围与独立权限") { Width = 650 };
        var editor = new LocationEditor(); form.Fields.Children.Add(editor);
        TextBox path = editor.PathInput; path.Text = original.Path;
        CheckBox metadata = editor.MetadataCheck; metadata.IsChecked = original.CanIndexMetadata;
        CheckBox children = editor.ChildrenCheck; children.IsChecked = original.IncludeSubdirectories;
        CheckBox monitor = editor.MonitorCheck; monitor.IsChecked = original.IsMonitoring;
        CheckBox inbox = editor.InboxCheck; inbox.IsChecked = original.InboxForNewFiles;
        CheckBox content = editor.ContentCheck; content.IsChecked = original.CanReadContent;
        CheckBox manual = editor.ManualCheck; manual.IsChecked = original.CanOrganizeManually;
        CheckBox automatic = editor.AutomaticCheck; automatic.IsChecked = original.CanAutoOrganize;
        TextBox excluded = editor.ExcludedInput; excluded.Text = string.Join("; ", original.ExcludePatterns);
        TextBox autoExcluded = editor.AutoExcludedInput; autoExcluded.Text = string.Join("; ", original.AutoExcludePatterns);
        form.Validate = () => !Directory.Exists(path.Text) ? "目录不存在或当前不可访问。" : null;
        if (form.ShowDialog() != true) return;
        Run(() =>
        {
            _service.Catalog.SaveLocation(original with { Path = path.Text.Trim(), CanIndexMetadata = metadata.IsChecked == true, IncludeSubdirectories = children.IsChecked == true,
                IsMonitoring = monitor.IsChecked == true, InboxForNewFiles = inbox.IsChecked == true, CanReadContent = content.IsChecked == true,
                CanOrganizeManually = manual.IsChecked == true, CanAutoOrganize = automatic.IsChecked == true,
                ExcludePatterns = SplitPatterns(excluded.Text), AutoExcludePatterns = SplitPatterns(autoExcluded.Text) });
            _service.RefreshMonitoring(); _service.Notify("目录权限已保存。点击立即补扫读取这个授权范围。");
        });
    }

    private static string[] SplitPatterns(string value) => value.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void RenderHistory()
    {
        bool recycle = _view == "recycle";
        HistoryPage? page = recycle ? _recycleHistoryPage : _historyPage;
        if (page is null)
        {
            page = new HistoryPage();
            if (recycle) _recycleHistoryPage = page; else _historyPage = page;
            page.Heading.Text = recycle ? "回收记录" : "操作记录";
            page.RecycleNotice.Visibility = recycle ? Visibility.Visible : Visibility.Collapsed;
            page.SearchInput.TextChanged += (_, _) => { page.PageIndex = 0; RefreshHistoryRecords(page, recycle); };
            page.PreviousButton.Click += (_, _) => { if (page.PageIndex > 0) page.PageIndex--; RefreshHistoryRecords(page, recycle); page.PageScroll.ScrollToTop(); };
            page.NextButton.Click += (_, _) => { page.PageIndex++; RefreshHistoryRecords(page, recycle); page.PageScroll.ScrollToTop(); };
            page.OpenRecycleButton.Click += (_, _) => Run(() => Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }));
        }
        RefreshHistoryRecords(page, recycle);
        AttachWorkspacePage(page);
    }

    private void RefreshHistoryRecords(HistoryPage page, bool recycle)
    {
        IReadOnlyList<FileOperationRecord> batch = _service.Catalog.LoadOperations(offset: page.PageIndex * 200, limit: 200, search: page.SearchInput.Text, kind: recycle ? FileActionKind.Recycle : null);
        HashSet<string> smartMoveFailureIdSet = batch
            .Where(record => record.Kind == FileActionKind.Move && record.Status == FileOperationStatus.Failed)
            .Where(record => _service.Catalog.FindOperation(record.Id + ":smart")?.Kind == FileActionKind.SmartClassify)
            .Select(record => record.Id).ToHashSet();
        string key = JsonSerializer.Serialize(new { page.PageIndex, Search = page.SearchInput.Text, Records = batch, SmartMoveFailures = smartMoveFailureIdSet });
        if (page.RenderedRecordsKey == key) return;
        var cardList = new List<UIElement>();
        foreach (FileOperationRecord record in batch)
        {
            bool hasError = record.Status is FileOperationStatus.Failed or FileOperationStatus.NeedsReview;
            var card = new HistoryRecordCard();
            card.StateValue.Text = StatusText(record.Status);
            FileUi.SetThemeBrush(card.StateBadge, System.Windows.Controls.Control.BackgroundProperty, FileUi.Brush(hasError ? "#FDF3F2" : "#F2F8F5"));
            FileUi.SetThemeBrush(card.StateValue, System.Windows.Controls.Control.ForegroundProperty, hasError ? FileUi.Danger : FileUi.Brush("#366E52"));
            card.ActionValue.Text = ActionText(record.Kind);
            card.TimeValue.Text = record.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss");
            card.SourceValue.Text = record.SourcePath; card.SourceValue.ToolTip = record.SourcePath;
            card.TargetValue.Text = "→  " + record.TargetPath; card.TargetValue.ToolTip = record.TargetPath;
            card.TargetValue.Visibility = record.TargetPath.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            card.MessageValue.Text = record.Message; FileUi.SetThemeBrush(card.MessageValue, System.Windows.Controls.Control.ForegroundProperty, hasError ? FileUi.Danger : FileUi.Muted);
            card.MessageValue.Visibility = record.Message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            WrapPanel actions = card.ActionButtons;
            if (record.CanUndo) actions.Children.Add(FileUi.TextButton("核对并撤回", () => RunAsync(async () =>
            {
                if (!FileUi.Confirm(this, "撤回文件变更", "将重新核对文件版本与原位置，不覆盖任何后来出现的文件。\n" + record.TargetPath + "\n→ " + record.SourcePath)) return;
                await _service.RunBackgroundAsync("撤回文件变更", (_, token) => _service.Operations.UndoAsync(record.Id, token));
            })));
            bool folderClassificationFailure = record.Kind == FileActionKind.AddCollection && record.TargetValue.Length == 0;
            bool smartMoveFailure = smartMoveFailureIdSet.Contains(record.Id);
            if (record.Status == FileOperationStatus.Failed && !folderClassificationFailure && !smartMoveFailure && record.Kind is not (FileActionKind.Reference or FileActionKind.Forget or FileActionKind.ClassifyFolder or FileActionKind.SmartClassify)) actions.Children.Add(FileUi.TextButton("只重试此失败项", () => RunAsync(async () => { await _service.RunBackgroundAsync("重试失败项", (_, token) => _service.Operations.RetryAsync([record.Id], token)); }), FileUi.Caramel));
            if (smartMoveFailure) actions.Children.Add(FileUi.TextButton("重新预览智能整理", () =>
            {
                if (!SaveNoteDraft()) return;
                NavigateTo("all", record.FileId);
                SetFileSelectionMode(true);
                _checkedIdSet.Clear(); _checkedIdSet.Add(record.FileId);
                foreach (FileRow row in _rowList) row.NotifySelectionChanged();
                RenderBatchBar();
                RunAsync(StartSmartOrganizationAsync);
            }, FileUi.Caramel));
            if (record.Status == FileOperationStatus.Failed && folderClassificationFailure) card.AdditionalMessages.Children.Add(FileUi.Text("文件操作已完成；可在文件详情确认集合，或引用收纳目标文件夹以重新归类。", 12, FileUi.Muted));
            if (record.Status == FileOperationStatus.Failed && record.Kind == FileActionKind.Reference) card.AdditionalMessages.Children.Add(FileUi.Text("请通过“收纳新文件”重新选择可访问的真实文件。", 12, FileUi.Muted));
            if (record.Kind == FileActionKind.ClassifyFolder && record.Status is FileOperationStatus.Failed or FileOperationStatus.NeedsReview or FileOperationStatus.Running)
            {
                if (record.TargetValue.Length > 0) actions.Children.Add(FileUi.TextButton("补齐文件夹归类", () => RunAsync(async () =>
                {
                    FileOperationRecord resumed = await _service.ResumeFolderClassificationAsync(record.Id);
                    _service.Notify(StatusText(resumed.Status) + " · " + resumed.Message, resumed.Status != FileOperationStatus.Succeeded);
                }), FileUi.Caramel));
                else card.AdditionalMessages.Children.Add(FileUi.Text("文件引用已保留；请在详情确认集合，或再次引用收纳来源文件夹以重新归类。", 12, FileUi.Muted));
            }
            if (record.Kind == FileActionKind.SmartClassify && record.Status is FileOperationStatus.Failed or FileOperationStatus.NeedsReview)
            {
                if (record.TargetValue.Length > 0) actions.Children.Add(FileUi.TextButton("补齐智能分类", () => RunAsync(async () =>
                {
                    FileOperationRecord resumed = await _service.ResumeSmartClassificationAsync(record.Id);
                    _service.Notify(StatusText(resumed.Status) + " · " + resumed.Message, resumed.Status != FileOperationStatus.Succeeded);
                }), FileUi.Caramel));
                else card.AdditionalMessages.Children.Add(FileUi.Text("请修改分类名称或刷新文件状态后，重新生成智能整理建议。", 12, FileUi.Muted));
            }
            if (record.Status == FileOperationStatus.NeedsReview && record.Kind is not (FileActionKind.ClassifyFolder or FileActionKind.SmartClassify)) actions.Children.Add(FileUi.TextButton("核对磁盘结果", () => RunAsync(async () =>
            {
                FileOperationRecord reconciled = await _service.RunBackgroundAsync("核对中断操作", (_, token) => _service.Operations.ReconcileOperationAsync(record.Id, token));
                _service.Notify("核对结果：" + StatusText(reconciled.Status) + " · " + reconciled.Message, reconciled.Status == FileOperationStatus.NeedsReview);
            })));
            actions.Children.Add(FileUi.TextButton("复制详情", () => Run(() => Clipboard.SetText($"{record.SourcePath}\n{record.TargetPath}\n{record.Message}")), FileUi.Muted));
            cardList.Add(card);
        }
        if (cardList.Count == 0) cardList.Add(FileUi.Text("当前没有匹配的操作记录。", 14, FileUi.Muted));
        ReplaceToolCards(page.RecordCards, cardList);
        page.PreviousButton.IsEnabled = page.PageIndex > 0;
        page.PageLabel.Text = $"第 {page.PageIndex + 1} 页 · 每页 200 条日志";
        page.NextButton.IsEnabled = batch.Count == 200;
        page.RenderedRecordsKey = key;
    }
    #endregion
}
