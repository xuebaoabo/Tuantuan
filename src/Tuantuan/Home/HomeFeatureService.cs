using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.HomeLink;

namespace Tuantuan.Home;

/// <summary>家园的受限业务入口。复用原 DataStore、聊天/翻译流程和语音服务，所有操作调度到 WPF UI 线程。</summary>
internal sealed class HomeFeatureService : IDisposable
{
    private readonly DataStore _store;
    private readonly Func<ChatWindow> _getChat;
    private readonly Func<TranslationWindow> _getTranslation;
    private readonly SpeechService _speech;
    private readonly Action<string> _openFeature;
    private readonly Func<AppSettings> _readSettings;
    private readonly Dispatcher _dispatcher;
    private long _revision;
    private bool _homeChatRunning;
    private bool _homeTranslationRunning;
    private ChatWindow? _activeHomeChat;
    private TranslationWindow? _activeHomeTranslation;
    private object? _requestedSpeechOwner;
    private object? _homeSpeechOwner;
    private long _homeSpeechGeneration = -1;

    internal HomeFeatureService(DataStore store, Func<ChatWindow> getChat, Func<TranslationWindow> getTranslation,
        SpeechService speech, Action<string> openFeature, Func<AppSettings> readSettings, Dispatcher dispatcher)
    {
        _store = store; _getChat = getChat; _getTranslation = getTranslation; _speech = speech;
        _openFeature = openFeature; _readSettings = readSettings; _dispatcher = dispatcher;
        _store.Changed += OnStoreChanged;
        _speech.Changed += OnSpeechChanged;
    }

    internal async Task<HomeReply> HandleRequestAsync(HomeRequest request)
    {
        _dispatcher.VerifyAccess();
        try
        {
            ValidateRequest(request);
            HomeReply reply;
            switch (request.Operation)
            {
                case "host.state": case "ping": reply = ReadHostState(); break;
                case "notes.list": reply = ReadNotes(request); break;
                case "notes.save": reply = SaveNote(request); break;
                case "notes.delete": case "notes.restore": reply = ChangeNoteDeletion(request); break;
                case "todos.list": reply = ReadTodos(request); break;
                case "todos.save": reply = SaveTodo(request); break;
                case "todos.status": reply = ChangeTodoStatus(request); break;
                case "todos.delete": reply = DeleteTodo(request); break;
                case "groups.list": reply = ReadGroups(request); break;
                case "groups.create": reply = CreateGroup(request); break;
                case "reminders.list": reply = ReadReminders(request); break;
                case "reminders.save": reply = SaveReminder(request); break;
                case "reminders.delete": reply = DeleteReminder(request); break;
                case "reminders.ack": case "reminders.snooze": case "reminders.displayed": reply = UpdateOccurrence(request); break;
                case "chat.state": reply = _getChat().ReadHomeChat(request.Page); break;
                case "chat.send": case "chat.retry": case "chat.new":
                    _activeHomeChat = _getChat();
                    _homeChatRunning = true;
                    try { reply = await _activeHomeChat.SendFromHomeAsync(request); }
                    finally { _homeChatRunning = false; }
                    break;
                case "chat.cancel": _getChat().CancelHomeChat(); reply = Success("已请求停止聊天生成。"); break;
                case "chat.speak":
                    _requestedSpeechOwner = _getChat();
                    try { await ((ChatWindow)_requestedSpeechOwner).SpeakHomeChatAsync(request.Page); }
                    finally { _requestedSpeechOwner = null; }
                    reply = Success(_speech.Status); break;
                case "translation.state": reply = _getTranslation().ReadHomeTranslation(); break;
                case "translation.send":
                    _activeHomeTranslation = _getTranslation();
                    _homeTranslationRunning = true;
                    try { reply = await _activeHomeTranslation.TranslateFromHomeAsync(request); }
                    finally { _homeTranslationRunning = false; }
                    break;
                case "translation.cancel": _getTranslation().CancelHomeTranslation(); reply = Success("已请求停止翻译。"); break;
                case "translation.speak":
                    _requestedSpeechOwner = _getTranslation();
                    try { await ((TranslationWindow)_requestedSpeechOwner).ToggleSpeechAsync(request.Flag); }
                    finally { _requestedSpeechOwner = null; }
                    reply = Success(_speech.Status); break;
                case "speech.stop":
                    if (_speech.CurrentOwner != null) _speech.Stop(_speech.CurrentOwner);
                    reply = Success(_speech.Status); break;
                case "feature.open":
                    if (request.Status is not ("notes" or "todos" or "reminders" or "chat" or "translation" or "settings" or "ai-settings" or "speech-settings" or "skins" or "ai-usage"))
                        throw new ArgumentException("不支持的原程序功能入口。");
                    _openFeature(request.Status); reply = Success("已打开 Tuantuan 原功能界面。"); break;
                default: return new HomeReply { Code = "Unsupported", Message = "不支持的家园业务操作。" };
            }
            reply.DataRevision = Interlocked.Read(ref _revision);
            return reply;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return new HomeReply { Code = "InvalidOrConflict", Message = exception.Message }; }
        catch (Exception exception) when (exception is IOException or SqliteException or UnauthorizedAccessException)
        { return new HomeReply { Code = "StorageFailure", Message = "读取或保存失败，原数据未清空；请保留编辑内容并检查数据目录。" }; }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError("Home feature failed: {0}", exception.GetType().Name);
            return new HomeReply { Code = "FeatureFailure", Message = "操作未完成，请重试或在原界面查看状态。" };
        }
    }

    internal void CancelOwnedOperations()
    {
        if (_homeChatRunning) _activeHomeChat?.CancelHomeChat();
        if (_homeTranslationRunning) _activeHomeTranslation?.CancelHomeTranslation();
        if (_homeSpeechOwner != null && ReferenceEquals(_speech.CurrentOwner, _homeSpeechOwner) && _speech.OperationGeneration == _homeSpeechGeneration)
            _speech.Stop(_homeSpeechOwner);
    }

    private HomeReply ReadHostState()
    {
        AppSettings settings = _readSettings();
        IReadOnlyList<ReminderOccurrence> pending = settings.DoNotDisturb ? Array.Empty<ReminderOccurrence>() : _store.LoadPendingOccurrences(DateTimeOffset.UtcNow);
        return new HomeReply { Ok = true, AppearanceId = settings.PetAppearanceId, SpeechState = _speech.State.ToString(), SpeechStatus = _speech.Status,
            Items = pending.Take(50).Select(MapOccurrence).ToArray(), Total = pending.Count, DataRevision = Interlocked.Read(ref _revision) };
    }

    private HomeReply ReadNotes(HomeRequest request)
    {
        IEnumerable<Note> query = _store.LoadNotes(request.Search, request.IncludeDeleted);
        if (request.IncludeDeleted) query = query.Where(note => note.IsDeleted);
        if (request.GroupId.Length > 0) query = query.Where(note => note.GroupId == request.GroupId);
        Note[] notes = query.ToArray();
        return new HomeReply { Ok = true, Items = notes.Skip(request.Page * 40).Take(40).Select(MapNote).ToArray(), Total = notes.Length,
            Groups = _store.LoadGroups(ContentGroupKind.Notes).Select(MapGroup).ToArray() };
    }

    private HomeReply SaveNote(HomeRequest request)
    {
        EnsureRecordId(request.ItemId);
        Note? previous = _store.LoadNotes(includeDeleted: true).FirstOrDefault(note => note.Id == request.ItemId);
        EnsureVersion(previous?.UpdatedUtc.ToString("O"), request.ExpectedVersion);
        if (previous?.IsDeleted == true) throw new InvalidOperationException("备忘已删除，请先恢复。");
        _store.SaveNote((previous ?? new Note { Id = request.ItemId }) with { Title = request.Title, Body = request.Text,
            IsPinned = request.Flag, GroupId = NullIfEmpty(request.GroupId) });
        return new HomeReply { Ok = true, Item = MapNote(_store.LoadNotes().First(note => note.Id == request.ItemId)), Message = "备忘已保存到 Tuantuan。" };
    }

    private HomeReply ChangeNoteDeletion(HomeRequest request)
    {
        Note note = _store.LoadNotes(includeDeleted: true).FirstOrDefault(candidate => candidate.Id == request.ItemId) ?? throw new KeyNotFoundException("备忘已不存在。");
        EnsureVersion(note.UpdatedUtc.ToString("O"), request.ExpectedVersion);
        if (request.Operation == "notes.delete") { RequireConfirmation(request); _store.DeleteNote(note.Id); }
        else _store.RestoreNote(note.Id);
        return Success(request.Operation == "notes.delete" ? "备忘已移入回收站。" : "备忘已恢复。");
    }

    private HomeReply ReadTodos(HomeRequest request)
    {
        IEnumerable<TodoItem> query = _store.LoadTodos();
        if (request.Search.Length > 0) query = query.Where(todo => (todo.Title + "\n" + todo.Details).Contains(request.Search, StringComparison.OrdinalIgnoreCase));
        if (request.GroupId.Length > 0) query = query.Where(todo => todo.GroupId == request.GroupId);
        if (request.Status.Length > 0) query = query.Where(todo => todo.Status.ToString() == request.Status);
        TodoItem[] todos = query.ToArray();
        return new HomeReply { Ok = true, Items = todos.Skip(request.Page * 40).Take(40).Select(MapTodo).ToArray(), Total = todos.Length,
            Groups = _store.LoadGroups(ContentGroupKind.Todos).Select(MapGroup).ToArray() };
    }

    private HomeReply SaveTodo(HomeRequest request)
    {
        EnsureRecordId(request.ItemId);
        TodoItem? previous = _store.LoadTodos().FirstOrDefault(todo => todo.Id == request.ItemId);
        EnsureVersion(previous?.UpdatedUtc.ToString("O"), request.ExpectedVersion);
        if (!Enum.TryParse(request.Status, out TodoStatus status) || !Enum.IsDefined(status)) throw new ArgumentException("待办状态无效。");
        _store.SaveTodo((previous ?? new TodoItem { Id = request.ItemId }) with { Title = request.Title, Details = request.Text,
            DueDate = ParseDate(request.Date), DueTime = ParseTime(request.Time), Priority = request.Priority,
            IsCompleted = status == TodoStatus.Completed, IsInProgress = status == TodoStatus.InProgress, GroupId = NullIfEmpty(request.GroupId) });
        return new HomeReply { Ok = true, Item = MapTodo(_store.LoadTodos().First(todo => todo.Id == request.ItemId)), Message = "待办已保存到 Tuantuan。" };
    }

    private HomeReply ChangeTodoStatus(HomeRequest request)
    {
        TodoItem todo = _store.LoadTodos().FirstOrDefault(item => item.Id == request.ItemId) ?? throw new KeyNotFoundException("待办已不存在。");
        EnsureVersion(todo.UpdatedUtc.ToString("O"), request.ExpectedVersion);
        if (!Enum.TryParse(request.Status, out TodoStatus status) || !Enum.IsDefined(status)) throw new ArgumentException("待办状态无效。");
        _store.SetTodoStatus(todo.Id, status);
        return new HomeReply { Ok = true, Item = MapTodo(_store.LoadTodos().First(item => item.Id == request.ItemId)), Message = "待办状态已更新。" };
    }

    private HomeReply DeleteTodo(HomeRequest request)
    {
        RequireConfirmation(request);
        TodoItem todo = _store.LoadTodos().FirstOrDefault(item => item.Id == request.ItemId) ?? throw new KeyNotFoundException("待办已不存在。");
        EnsureVersion(todo.UpdatedUtc.ToString("O"), request.ExpectedVersion);
        _store.DeleteTodo(todo.Id);
        return Success("待办及其关联提醒已取消。");
    }

    private HomeReply ReadGroups(HomeRequest request) => new() { Ok = true, Items = _store.LoadGroups(GroupKind(request.Status)).Select(MapGroup).ToArray() };

    private HomeReply CreateGroup(HomeRequest request)
    {
        ContentGroup group = _store.CreateGroup(GroupKind(request.Status), request.Title, NullIfEmpty(request.GroupId));
        return new HomeReply { Ok = true, Item = MapGroup(group), Message = "分组已创建。" };
    }

    private HomeReply ReadReminders(HomeRequest request)
    {
        Reminder[] reminders = _store.LoadReminders().Where(reminder => reminder.Title.Contains(request.Search, StringComparison.OrdinalIgnoreCase)).ToArray();
        return new HomeReply { Ok = true, Items = reminders.Skip(request.Page * 40).Take(40).Select(MapReminder).ToArray(), Total = reminders.Length };
    }

    private HomeReply SaveReminder(HomeRequest request)
    {
        EnsureRecordId(request.ItemId);
        Reminder? previous = _store.LoadReminders().FirstOrDefault(item => item.Id == request.ItemId);
        EnsureVersion(previous == null ? null : ReminderVersion(previous), request.ExpectedVersion);
        if (!Enum.IsDefined((RepeatKind)request.Repeat)) throw new ArgumentException("提醒重复规则无效。");
        DateOnly date = ParseDate(request.Date) ?? throw new ArgumentException("请填写提醒日期，例如 2026-10-09。");
        TimeOnly time = ParseTime(request.Time) ?? throw new ArgumentException("请填写提醒时间，例如 18:30。");
        TimeZoneInfo zone = previous == null ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(previous.TimeZoneId);
        DateTime wallTime = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wallTime) || zone.IsAmbiguousTime(wallTime)) throw new ArgumentException("该时间位于夏令时跳变或重复时段，请在原界面调整。");
        var due = new DateTimeOffset(wallTime, zone.GetUtcOffset(wallTime)).ToUniversalTime();
        _store.SaveReminder((previous ?? new Reminder { Id = request.ItemId, TimeZoneId = zone.Id }) with
        { Title = request.Title, Repeat = (RepeatKind)request.Repeat, DueUtc = due, LocalTime = time,
            WeekdaysMask = request.Weekdays, IsEnabled = request.Flag });
        return new HomeReply { Ok = true, Item = MapReminder(_store.LoadReminders().First(item => item.Id == request.ItemId)), Message = "提醒已交给原调度服务。" };
    }

    private HomeReply DeleteReminder(HomeRequest request)
    {
        RequireConfirmation(request);
        Reminder reminder = _store.LoadReminders().FirstOrDefault(item => item.Id == request.ItemId) ?? throw new KeyNotFoundException("提醒计划已不存在。");
        EnsureVersion(ReminderVersion(reminder), request.ExpectedVersion);
        _store.DeleteReminder(reminder.Id);
        return Success("提醒计划已删除。");
    }

    private HomeReply UpdateOccurrence(HomeRequest request)
    {
        ReminderOccurrence occurrence = _store.LoadPendingOccurrences().FirstOrDefault(item => item.Id == request.ItemId) ?? throw new KeyNotFoundException("提醒已确认或取消。");
        switch (request.Operation)
        {
            case "reminders.ack": _store.Acknowledge(occurrence.Id); break;
            case "reminders.snooze": _store.Snooze(occurrence.Id, DateTimeOffset.UtcNow.AddMinutes(10)); break;
            case "reminders.displayed": if (occurrence.DisplayedUtc == null) _store.MarkDisplayed(occurrence.Id); break;
        }
        return Success("提醒状态已更新。");
    }

    private static HomeItem MapNote(Note note) => new() { Id = note.Id, Title = note.Title, Text = note.Body,
        GroupId = note.GroupId ?? "", Flag = note.IsPinned, Deleted = note.IsDeleted, Version = note.UpdatedUtc.ToString("O") };
    private static HomeItem MapTodo(TodoItem todo) => new() { Id = todo.Id, Title = todo.Title, Text = todo.Details,
        GroupId = todo.GroupId ?? "", Status = todo.Status.ToString(), Priority = todo.Priority,
        Date = todo.DueDate?.ToString("yyyy-MM-dd") ?? "", Time = todo.DueTime?.ToString("HH:mm:ss") ?? "", Version = todo.UpdatedUtc.ToString("O") };
    private static HomeItem MapGroup(ContentGroup group) => new() { Id = group.Id, Title = group.Name, GroupId = group.ParentId ?? "", Status = group.Kind.ToString() };
    private static HomeItem MapReminder(Reminder reminder)
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(reminder.DueUtc, TimeZoneInfo.FindSystemTimeZoneById(reminder.TimeZoneId));
        return new HomeItem { Id = reminder.Id, Title = reminder.Title, Repeat = (int)reminder.Repeat, Weekdays = reminder.WeekdaysMask,
            Flag = reminder.IsEnabled, Date = local.ToString("yyyy-MM-dd"), Time = reminder.LocalTime.ToString("HH:mm:ss"),
            Version = ReminderVersion(reminder), Role = reminder.TimeZoneId, Text = reminder.NextDueUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "无下一次提醒" };
    }
    private static HomeItem MapOccurrence(ReminderOccurrence occurrence) => new() { Id = occurrence.Id, Title = occurrence.Title,
        Date = occurrence.ScheduledUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), Flag = occurrence.DisplayedUtc != null,
        Text = occurrence.MissedCount > 1 ? $"累计 {occurrence.MissedCount} 次" : "等待确认" };
    private static string ReminderVersion(Reminder reminder) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reminder))));
    private static HomeReply Success(string message) => new() { Ok = true, Message = message };
    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static ContentGroupKind GroupKind(string value) => value switch { "Notes" => ContentGroupKind.Notes, "Todos" => ContentGroupKind.Todos, _ => throw new ArgumentException("分组类型无效。") };
    private static DateOnly? ParseDate(string value) => value.Length == 0 ? null : DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static TimeOnly? ParseTime(string value) => value.Length == 0 ? null : TimeOnly.ParseExact(value, new[] { "HH:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture);
    private static void EnsureRecordId(string id) { if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("记录编号无效。"); }
    private static void RequireConfirmation(HomeRequest request) { if (!request.Flag) throw new ArgumentException("此操作需要明确确认。"); }
    private static void EnsureVersion(string? actual, string expected)
    {
        if ((actual ?? "") != expected) throw new InvalidOperationException("记录已在另一界面改变，请刷新后再保存。编辑内容已保留。");
    }
    private static void ValidateRequest(HomeRequest request)
    {
        if (request.Operation == null || request.Title == null || request.Text == null || request.Search == null || request.GroupId == null ||
            request.ItemId == null || request.Date == null || request.Time == null || request.Status == null || request.ExpectedVersion == null ||
            request.Language == null || request.TargetLanguage == null || request.Title.Length > 500 || request.Text.Length > 128000 ||
            request.Search.Length > 500 || request.ItemId.Length > 300 || request.GroupId.Length > 128 || request.Page < 0 || request.Page > 100000)
            throw new ArgumentException("请求字段或长度无效。");
    }
    private void OnStoreChanged() => Interlocked.Increment(ref _revision);
    private void OnSpeechChanged()
    {
        object? owner = _speech.CurrentOwner;
        if (owner != null && (ReferenceEquals(owner, _requestedSpeechOwner) || _homeChatRunning && ReferenceEquals(owner, _activeHomeChat)
            || _homeTranslationRunning && ReferenceEquals(owner, _activeHomeTranslation)))
        { _homeSpeechOwner = owner; _homeSpeechGeneration = _speech.OperationGeneration; }
    }
    public void Dispose() { CancelOwnedOperations(); _store.Changed -= OnStoreChanged; _speech.Changed -= OnSpeechChanged; }
}
