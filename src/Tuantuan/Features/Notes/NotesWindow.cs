using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TactileUI.Wpf;
using Tuantuan.Data;
using Tuantuan.Desktop;

namespace Tuantuan.Features;

/// <summary>带防抖保存和删除撤销的独立备忘卡片。</summary>
internal sealed class NotesWindow : CardWindow
{
    #region 备忘与视图状态
    private readonly DataStore _store;
    private readonly ContentGroupBar _groupBar;
    private readonly DispatcherTimer _saveTimer;
    private readonly Grid _listView;
    private readonly Grid _editorView;
    private readonly TextBox _searchBox;
    private readonly StackPanel _noteList;
    private readonly ScrollViewer _noteViewport;
    private readonly ScaleTransform _editorScale;
    private readonly ScaleTransform _listScale;
    private readonly TextBlock _listHeading;
    private readonly TextBox _titleBox;
    private readonly TextBox _bodyBox;
    private readonly Button _undoButton;
    private readonly WrapPanel _savedNoteActions;
    private Note? _currentNote;
    private string? _deletedNoteId;
    private bool _isLoading;
    private bool _isDirty;
    private bool _isNewNote;
    private bool _isClosed;
    private string? _selectedGroupId;
    private bool _isAllGroupsSelected = true;
    private bool _isChangingGroup;
    private double _listScrollOffset;
    private string? _expandedNoteId;
    #endregion

    internal NotesWindow(DataStore store) : base("备忘", "", "#EBF8F6", 520, 452)
    {
        MinWidth = 460;
        MinHeight = 340;
        _store = store;
        _groupBar = new ContentGroupBar(store, ContentGroupKind.Notes, ChangeSelectedGroup);
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) => SaveCurrentNote();
        var view = new NotesView();
        _listView = view.ListView;
        _editorView = view.EditorView;
        _searchBox = view.SearchBox;
        _noteList = view.NoteList;
        _noteViewport = view.NoteViewport;
        _editorScale = view.EditorScale;
        _listScale = view.ListScale;
        _listHeading = view.ListHeading;
        _titleBox = view.TitleBox;
        _bodyBox = view.BodyBox;
        _savedNoteActions = view.SavedNoteActions;
        _undoButton = view.UndoButton;
        view.Root.Children.Add(_groupBar);
        Body.Children.Add(view);
        view.NewButton.Click += (_, _) => OpenNewNote();
        view.UndoButton.Click += (_, _) => UndoDelete();
        view.BackButton.Click += (_, _) => ShowNoteList();
        view.CopyButton.Click += (_, _) => CopyNoteBody();
        view.DeleteButton.Click += (_, _) => DeleteCurrentNote();
        view.SaveButton.Click += (_, _) => SaveCurrentNote();
        view.LinkedFilesButton.Click += (_, _) =>
        {
            if (_currentNote is not null && Application.Current is App app)
                app.ShowFilesForItem(this, Files.FileLinkKind.Note, _currentNote.Id);
        };
        _searchBox.TextChanged += (_, _) => view.SearchHint.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        _searchBox.TextChanged += (_, _) => ReloadNotes();
        _titleBox.TextChanged += (_, _) => ScheduleSave();
        _bodyBox.TextChanged += (_, _) => ScheduleSave();
        Closing += SaveBeforeClosing;
        _store.Changed += RefreshFromDataChange;
        Closed += (_, _) =>
        {
            _isClosed = true;
            _saveTimer.Stop();
            StopNoteTransition(_editorView, _editorScale);
            StopNoteTransition(_listView, _listScale);
            _store.Changed -= RefreshFromDataChange;
            _groupBar.Dispose();
        };
        Activated += (_, _) => ReloadSelectedNotes();
        ReloadNotes();
    }

    #region 真实列表与编辑器
    private void ReloadNotes()
    {
        if (_isClosed) return;
        RunAction(() =>
        {
            IReadOnlyList<Note> notes = _store.LoadNotes(_searchBox.Text)
                .Where(note => _groupBar.MatchesGroup(note.GroupId)).ToArray();
            _listHeading.Text = string.IsNullOrWhiteSpace(_searchBox.Text) ? $"备忘 · {notes.Count}" : $"找到 {notes.Count} 条";
            _noteList.Children.Clear();
            if (notes.Count == 0)
            {
                _noteList.Children.Add(BindBrush(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(_searchBox.Text) ? "还没有备忘。" : "没有找到相关备忘。",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 32, 8, 8), LineHeight = 20, FontSize = 11
                }, TextBlock.ForegroundProperty, "EmptyStateBrush"));
            }
            foreach (Note note in notes)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var icon = CreateGlyph("M3,6 L3,20 L22,20 L22,7 L11,7 L9,4 L3,4 Z", "#F1B95F", 17);
                icon.Width = 16;
                icon.Fill = BrushFromHex("#FFF3D7");
                icon.StrokeThickness = 1.2;
                icon.HorizontalAlignment = HorizontalAlignment.Left;
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, 2, 0, 0);
                row.Children.Add(icon);
                var text = new StackPanel();
                text.Children.Add(BindBrush(new TextBlock { Text = note.Title, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = note.Title }, TextBlock.ForegroundProperty, "InkBrush"));
                text.Children.Add(BindBrush(new TextBlock
                {
                    Text = note.Body.Replace('\r', ' ').Replace('\n', ' '), MaxHeight = 15, FontSize = 10,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 5, 0)
                }, TextBlock.ForegroundProperty, "SecondaryInkBrush"));
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                var date = BindBrush(new TextBlock
                {
                    Text = note.UpdatedUtc.ToLocalTime().ToString("MM.dd"),
                    FontSize = 10, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 2, 0, 0)
                }, TextBlock.ForegroundProperty, "SubtleInkBrush");
                Grid.SetColumn(date, 2);
                row.Children.Add(date);
                var button = CreateButton("", () => OpenNote(note));
                button.Content = new SurfaceCard
                {
                    Content = row, Padding = new Thickness(0), CornerRadius = new CornerRadius(7),
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    HoverGlowEnabled = true, ShadowEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                button.Tag = note.Id;
                button.SetResourceReference(StyleProperty, "QuietButton");
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Background = Brushes.Transparent;
                button.BorderThickness = new Thickness(0);
                button.Margin = new Thickness(0, 0, 0, 2);
                button.Padding = new Thickness(5, 7, 4, 7);
                button.MinHeight = 43;
                System.Windows.Automation.AutomationProperties.SetName(button, $"编辑备忘：{note.Title}");
                var menu = new ContextMenu();
                menu.Items.Add(_groupBar.CreateMoveMenu(note.GroupId, groupId => MoveNoteToGroup(note.Id, groupId)));
                button.ContextMenu = menu;
                var listRow = new Grid();
                listRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                listRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                listRow.Children.Add(button);
                var pinIcon = CreateGlyph("M10,1 L12.7,6.6 19,7.5 14.5,11.9 15.6,18.2 10,15.2 4.4,18.2 5.5,11.9 1,7.5 7.3,6.6 Z", note.IsPinned ? "#D9A743" : "#AABAC1", 14);
                pinIcon.Fill = note.IsPinned ? BrushFromHex("#F6D68D") : Brushes.Transparent;
                var pinButton = CreateButton("", () => ToggleNotePin(note.Id));
                pinButton.Content = pinIcon;
                pinButton.SetResourceReference(StyleProperty, "QuietButton");
                pinButton.Width = 25;
                pinButton.Height = 27;
                pinButton.MinHeight = 0;
                pinButton.Padding = new Thickness(5);
                pinButton.Margin = new Thickness(2, 6, 0, 0);
                pinButton.VerticalAlignment = VerticalAlignment.Top;
                pinButton.ToolTip = note.IsPinned ? "取消置顶" : "置顶";
                System.Windows.Automation.AutomationProperties.SetName(pinButton, $"{(note.IsPinned ? "取消置顶" : "置顶")}备忘：{note.Title}");
                Grid.SetColumn(pinButton, 1);
                listRow.Children.Add(pinButton);
                _noteList.Children.Add(listRow);
            }
        }, "读取备忘失败");
    }

    private void ChangeSelectedGroup()
    {
        if (_isClosed || _isChangingGroup) return;
        if (_editorView.Visibility == Visibility.Visible && !SaveCurrentNote())
        {
            _isChangingGroup = true;
            try { _groupBar.SelectGroup(_selectedGroupId, _isAllGroupsSelected); }
            finally { _isChangingGroup = false; }
            return;
        }
        _selectedGroupId = _groupBar.NewItemGroupId;
        _isAllGroupsSelected = _groupBar.IsAllSelected;
        ShowNoteList();
    }

    private void ReloadSelectedNotes()
    {
        if (!_isClosed && _listView.Visibility == Visibility.Visible) ReloadNotes();
    }

    private void RefreshFromDataChange()
    {
        if (_isClosed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        try { Dispatcher.BeginInvoke(DispatcherPriority.Background, ReloadSelectedNotes); }
        catch (InvalidOperationException) when (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) { }
    }

    private void MoveNoteToGroup(string noteId, string? groupId) => RunAction(() =>
    {
        _store.MoveNoteToGroup(noteId, groupId);
        ReloadNotes();
        ShowSuccess("备忘已移动");
    }, "移动备忘失败");

    private void OpenNote(Note note, bool isNewNote = false)
    {
        SetStatus("");
        if (!SaveCurrentNote()) return;
        if (_listView.Visibility == Visibility.Visible) _listScrollOffset = _noteViewport.VerticalOffset;
        _expandedNoteId = note.Id;
        _currentNote = note;
        _isNewNote = isNewNote;
        _isLoading = true;
        _titleBox.Text = note.Title;
        _bodyBox.Text = note.Body;
        // 自动保存可将新备忘写入数据库，但当前新建页面不随计时器突然增加操作。
        _savedNoteActions.Visibility = isNewNote ? Visibility.Collapsed : Visibility.Visible;
        _isLoading = false;
        _isDirty = false;
        _listView.Visibility = Visibility.Collapsed;
        _editorView.Visibility = Visibility.Visible;
        StopNoteTransition(_listView, _listScale);
        AnimateNoteTransition(_editorView, _editorScale, 0.94);
        SetEditorPresentation(true);
        _titleBox.Focus();
    }

    private void ShowNoteList()
    {
        if (!SaveCurrentNote()) return;
        bool isReturningFromEditor = _editorView.Visibility == Visibility.Visible;
        _currentNote = null;
        _editorView.Visibility = Visibility.Collapsed;
        _listView.Visibility = Visibility.Visible;
        StopNoteTransition(_editorView, _editorScale);
        if (isReturningFromEditor) AnimateNoteTransition(_listView, _listScale, 1.025);
        else StopNoteTransition(_listView, _listScale);
        SetEditorPresentation(false);
        ReloadNotes();
        _noteViewport.ScrollToVerticalOffset(_listScrollOffset);
        if (IsVisible)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_isClosed || !IsActive || _listView.Visibility != Visibility.Visible) return;
                Button? summaryButton = _noteList.Children.OfType<Grid>()
                    .SelectMany(row => row.Children.OfType<Button>())
                    .FirstOrDefault(button => Equals(button.Tag, _expandedNoteId));
                if (summaryButton is not null) summaryButton.Focus();
                else _searchBox.Focus();
            });
        }
    }

    /// <summary>从现有入口创建真实备忘，先按原规则保存当前草稿。</summary>
    internal void OpenNewNote() => OpenNote(new Note { GroupId = _groupBar.NewItemGroupId }, true);

    /// <summary>从文件助手打开同一份备忘，先保存当前草稿。</summary>
    internal void OpenLinkedNote(string id)
    {
        Note? note = _store.LoadNotes().FirstOrDefault(item => item.Id == id);
        if (note is null) throw new InvalidOperationException("关联备忘已删除或不存在。");
        OpenNote(note);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != Motion.IsEnabledProperty || !Equals(e.NewValue, false)) return;
        if (_editorView is not null && _editorScale is not null) StopNoteTransition(_editorView, _editorScale);
        if (_listView is not null && _listScale is not null) StopNoteTransition(_listView, _listScale);
    }

    private static void AnimateNoteTransition(FrameworkElement view, ScaleTransform scale, double fromScale)
    {
        StopNoteTransition(view, scale);
        if (!view.IsVisible || !Motion.ShouldAnimate(view)) return;
        double milliseconds = view.TryFindResource("Tactile.MotionMilliseconds") is double configured ? configured : 220;
        var duration = new Duration(TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 0, 1000)));
        var scaleAnimation = new DoubleAnimation(fromScale, 1, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation, HandoffBehavior.SnapshotAndReplace);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation, HandoffBehavior.SnapshotAndReplace);
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, duration) { FillBehavior = FillBehavior.Stop });
    }

    private static void StopNoteTransition(FrameworkElement view, ScaleTransform scale)
    {
        view.BeginAnimation(OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }
    #endregion

    #region 保存与撤销
    private void ScheduleSave()
    {
        if (_isLoading || _currentNote is null) return;
        _isDirty = true;
        SetStatus("尚未保存…");
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private bool SaveCurrentNote()
    {
        _saveTimer.Stop();
        if (!_isDirty || _currentNote is null) return true;
        try
        {
            Note? savedNote = _store.LoadNotes(includeDeleted: true).FirstOrDefault(note => note.Id == _currentNote.Id);
            string? groupId = savedNote is null ? _currentNote.GroupId : savedNote.GroupId;
            // 分组可在另一个视图移动或删除；正文草稿不能把旧分组写回，也不能卡住新备忘自动保存。
            if (groupId is not null && !_store.LoadGroups(ContentGroupKind.Notes).Any(group => group.Id == groupId)) groupId = null;
            Note updatedNote = _currentNote with
            {
                Title = string.IsNullOrWhiteSpace(_titleBox.Text) ? "未命名备忘" : _titleBox.Text.Trim(),
                Body = _bodyBox.Text, GroupId = groupId, UpdatedUtc = DateTimeOffset.UtcNow
            };
            _store.SaveNote(updatedNote);
            _currentNote = updatedNote;
            _isNewNote = false;
            _isDirty = false;
            ShowSuccess("备忘已保存");
            return true;
        }
        catch (Exception exception)
        {
            SetStatus($"保存失败，文字仍留在窗口中。{exception.Message}", true);
            return false;
        }
    }

    private void SaveBeforeClosing(object? sender, CancelEventArgs e)
    {
        if (SaveCurrentNote()) return;
        e.Cancel = true;
        CompanionDialog.ShowError(this, "备忘尚未保存", "窗口和内容已保留。你可以复制正文，或处理存储问题后再试一次。");
    }

    private void ToggleNotePin(string noteId) => RunAction(() =>
    {
        Note? note = _store.LoadNotes().FirstOrDefault(savedNote => savedNote.Id == noteId);
        if (note is null) throw new InvalidOperationException("这条备忘已不存在，请重新查看列表。");
        _store.SaveNote(note with { IsPinned = !note.IsPinned });
        ShowSuccess(note.IsPinned ? "已取消置顶" : "备忘已置顶");
        ReloadNotes();
    }, "置顶状态未能保存");

    private void DeleteCurrentNote()
    {
        if (_currentNote is null) return;
        if (!SaveCurrentNote()) return;
        if (_isNewNote)
        {
            ShowNoteList();
            ShowSuccess("空白备忘已丢弃");
            return;
        }
        RunAction(() =>
        {
            _store.DeleteNote(_currentNote.Id);
            _deletedNoteId = _currentNote.Id;
            _currentNote = null;
            _isDirty = false;
            _undoButton.Visibility = Visibility.Visible;
            ShowNoteList();
            ShowSuccess("备忘已删除，可撤销");
        }, "删除失败");
    }

    private void UndoDelete()
    {
        if (_deletedNoteId is null) return;
        RunAction(() =>
        {
            _store.RestoreNote(_deletedNoteId);
            _deletedNoteId = null;
            _undoButton.Visibility = Visibility.Collapsed;
            ReloadNotes();
            ShowSuccess("备忘已恢复");
        }, "恢复失败");
    }

    private void CopyNoteBody() => RunAction(() =>
    {
        Clipboard.SetText(_bodyBox.Text);
        ShowSuccess("正文已复制", clearStatus: false);
    }, "复制失败，请稍后重试");
    #endregion
}
