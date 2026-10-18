using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tuantuan.AI;

namespace Tuantuan.Data;

/// <summary>团团本地数据边界。写操作同步事务提交，失败向调用方抛出；不使用真实用户数据进行测试。</summary>
public sealed class DataStore(string dataDirectory)
{
    private readonly DatabaseFile _database = new(dataDirectory);

    /// <summary>已成功提交的数据变化；调用方应按需调度回 UI 线程。</summary>
    public event Action? Changed;
    public string DataDirectory => _database.DataDirectory;
    public string DatabasePath => _database.DatabasePath;
    internal DatabaseFile Database => _database;
    internal void NotifyFileChanges() => Changed?.Invoke();

    /// <summary>验证现有库或事务化建立全新库；不重置不受支持或损坏的库。</summary>
    public void Initialize() => _database.Initialize();

    #region 备忘与待办

    /// <summary>查询备忘；搜索使用原样子串，不将用户输入当作 SQL 通配符。</summary>
    public IReadOnlyList<Note> LoadNotes(string? search = null, bool includeDeleted = false) => _database.Read(connection =>
        Query(connection, null, "SELECT * FROM Notes WHERE (@deleted=1 OR IsDeleted=0) AND (@search='' OR instr(lower(Title||char(10)||Body),lower(@search))>0) ORDER BY IsPinned DESC,UpdatedUtc DESC,Id;", ReadNote,
            ("@deleted", includeDeleted), ("@search", search ?? "")));

    /// <summary>保存备忘；成功返回前已提交到磁盘数据库。</summary>
    public void SaveNote(Note note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note.Id);
        _database.Write((connection, transaction) =>
        {
            ValidateContentGroup(connection, transaction, note.GroupId, ContentGroupKind.Notes);
            return Execute(connection, transaction, """
                INSERT INTO Notes(Id,Title,Body,IsPinned,IsDeleted,GroupId,UpdatedUtc) VALUES(@id,@title,@body,@pinned,@deleted,@group,@updated)
                ON CONFLICT(Id) DO UPDATE SET Title=excluded.Title,Body=excluded.Body,IsPinned=excluded.IsPinned,IsDeleted=excluded.IsDeleted,GroupId=excluded.GroupId,UpdatedUtc=excluded.UpdatedUtc;
                """, ("@id", note.Id), ("@title", note.Title), ("@body", note.Body), ("@pinned", note.IsPinned), ("@deleted", note.IsDeleted),
                ("@group", note.GroupId), ("@updated", Utc(DateTimeOffset.UtcNow)));
        });
        Changed?.Invoke();
    }

    /// <summary>软删除备忘，可以 RestoreNote 撤销。</summary>
    public void DeleteNote(string id) => SetNoteDeleted(id, true);

    /// <summary>恢复指定的已删除备忘。</summary>
    public void RestoreNote(string id) => SetNoteDeleted(id, false);

    /// <summary>读取待办，由卡片选择今日、全部或已完成视图。</summary>
    public IReadOnlyList<TodoItem> LoadTodos() => _database.Read(connection => Query(connection, null,
        "SELECT * FROM Todos ORDER BY IsCompleted,Priority DESC,COALESCE(DueDate,'9999-12-31'),UpdatedUtc DESC,Id;", ReadTodo));

    /// <summary>保存待办；完成状态和取消关联提醒在同一事务内提交。</summary>
    public void SaveTodo(TodoItem todo)
    {
        ValidateTitle(todo.Id, todo.Title);
        if (todo.Priority is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(todo), "优先级应为 0、1 或 2。");
        if (todo.DueTime.HasValue && !todo.DueDate.HasValue) throw new ArgumentException("设置截止时间前，请先选择截止日期。", nameof(todo));
        if (todo.DueTime is TimeOnly dueTime && dueTime.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new ArgumentException("截止时间应精确到秒。", nameof(todo));
        _database.Write((connection, transaction) =>
        {
            ValidateContentGroup(connection, transaction, todo.GroupId, ContentGroupKind.Todos);
            int affected = Execute(connection, transaction, """
                INSERT INTO Todos(Id,Title,Details,DueDate,DueTime,Priority,IsCompleted,IsInProgress,GroupId,UpdatedUtc) VALUES(@id,@title,@details,@due,@dueTime,@priority,@completed,@inProgress,@group,@updated)
                ON CONFLICT(Id) DO UPDATE SET Title=excluded.Title,Details=excluded.Details,DueDate=excluded.DueDate,DueTime=excluded.DueTime,Priority=excluded.Priority,IsCompleted=excluded.IsCompleted,IsInProgress=excluded.IsInProgress,GroupId=excluded.GroupId,UpdatedUtc=excluded.UpdatedUtc;
                """, ("@id", todo.Id), ("@title", todo.Title.Trim()), ("@details", todo.Details), ("@due", todo.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("@dueTime", todo.DueTime?.ToString("HH:mm:ss", CultureInfo.InvariantCulture)), ("@priority", todo.Priority), ("@completed", todo.IsCompleted),
                ("@inProgress", todo.IsInProgress && !todo.IsCompleted), ("@group", todo.GroupId), ("@updated", Utc(DateTimeOffset.UtcNow)));
            if (todo.IsCompleted) CancelTodoReminders(connection, transaction, todo.Id);
            return affected;
        });
        Changed?.Invoke();
    }

    /// <summary>兼容完成勾选：true 标为已完成，false 标为未开始；不会重新启用旧提醒。</summary>
    public void SetTodoCompleted(string id, bool isCompleted) =>
        SetTodoStatus(id, isCompleted ? TodoStatus.Completed : TodoStatus.NotStarted);

    /// <summary>原子修改待办状态；仅已完成会取消关联提醒，回到未开始或进行中不会复活旧计划。</summary>
    public void SetTodoStatus(string id, TodoStatus status)
    {
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status), "请选择有效的待办状态。");
        bool isCompleted = status == TodoStatus.Completed;
        bool isInProgress = status == TodoStatus.InProgress;
        _database.Write((connection, transaction) =>
        {
            int affected = Execute(connection, transaction,
                "UPDATE Todos SET IsCompleted=@completed,IsInProgress=@inProgress,UpdatedUtc=@updated WHERE Id=@id;",
                ("@id", id), ("@completed", isCompleted), ("@inProgress", isInProgress), ("@updated", Utc(DateTimeOffset.UtcNow)));
            if (affected != 1) throw new KeyNotFoundException("待办已不存在。");
            if (isCompleted) CancelTodoReminders(connection, transaction, id);
            return affected;
        });
        Changed?.Invoke();
    }

    /// <summary>删除待办，同时取消它的提醒，不将已删除事项作为独立提醒继续发送。</summary>
    public void DeleteTodo(string id)
    {
        _database.Write((connection, transaction) =>
        {
            CancelTodoReminders(connection, transaction, id);
            return Execute(connection, transaction, "DELETE FROM Todos WHERE Id=@id;", ("@id", id));
        });
        Changed?.Invoke();
    }

    #endregion

    #region 备忘与待办分组

    /// <summary>读取指定内容类型的分组，按名称及标识稳定排序。</summary>
    public IReadOnlyList<ContentGroup> LoadGroups(ContentGroupKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), "不支持的分组类型。");
        return _database.Read(connection => Query(connection, null,
            "SELECT Id,Kind,Name,ParentId FROM ContentGroups WHERE Kind=@kind ORDER BY Name COLLATE NOCASE,Id;",
            ReadContentGroup, ("@kind", (int)kind)));
    }

    /// <summary>创建根分组或子分组，同类且同父节点的名称忽略大小写后必须唯一。</summary>
    public ContentGroup CreateGroup(ContentGroupKind kind, string name, string? parentId = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind), "不支持的分组类型。");
        var group = new ContentGroup { Kind = kind, Name = NormalizeGroupName(name), ParentId = parentId };
        _database.Write((connection, transaction) =>
        {
            ValidateContentGroup(connection, transaction, parentId, kind);
            EnsureUniqueGroupName(connection, transaction, group.Kind, group.Name, group.ParentId, null);
            return Execute(connection, transaction, "INSERT INTO ContentGroups(Id,Kind,Name,ParentId) VALUES(@id,@kind,@name,@parent);",
                ("@id", group.Id), ("@kind", (int)group.Kind), ("@name", group.Name), ("@parent", group.ParentId));
        });
        Changed?.Invoke();
        return group;
    }

    /// <summary>重命名已有分组，不改变类型或其中的记录。</summary>
    public void RenameGroup(string id, string name)
    {
        string normalizedName = NormalizeGroupName(name);
        _database.Write((connection, transaction) =>
        {
            ContentGroup? group = Query(connection, transaction, "SELECT Id,Kind,Name,ParentId FROM ContentGroups WHERE Id=@id;",
                ReadContentGroup, ("@id", id)).SingleOrDefault();
            if (group is null) throw new KeyNotFoundException("分组已不存在，请刷新列表。");
            EnsureUniqueGroupName(connection, transaction, group.Kind, normalizedName, group.ParentId, id);
            return Execute(connection, transaction, "UPDATE ContentGroups SET Name=@name WHERE Id=@id;", ("@id", id), ("@name", normalizedName));
        });
        Changed?.Invoke();
    }

    /// <summary>移动分组及其整棵子树；null 移到根层，不允许跨类型、同级重名或形成父子循环。</summary>
    public void MoveGroup(string id, string? parentId)
    {
        _database.Write((connection, transaction) =>
        {
            ContentGroup? group = Query(connection, transaction, "SELECT Id,Kind,Name,ParentId FROM ContentGroups WHERE Id=@id;",
                ReadContentGroup, ("@id", id)).SingleOrDefault();
            if (group is null) throw new KeyNotFoundException("分组已不存在，请刷新列表。");
            ValidateContentGroup(connection, transaction, parentId, group.Kind);
            if (parentId is not null)
            {
                long matchingAncestorCount = Convert.ToInt64(Scalar(connection, transaction, """
                    WITH RECURSIVE Ancestors(Id,ParentId) AS (
                        SELECT Id,ParentId FROM ContentGroups WHERE Id=@parent
                        UNION
                        SELECT g.Id,g.ParentId FROM ContentGroups g JOIN Ancestors a ON g.Id=a.ParentId
                    ) SELECT COUNT(*) FROM Ancestors WHERE Id=@id;
                    """, ("@id", id), ("@parent", parentId)));
                if (matchingAncestorCount != 0) throw new InvalidOperationException("不能将分组移入自身或它的子分组。");
            }
            EnsureUniqueGroupName(connection, transaction, group.Kind, group.Name, parentId, id);
            return Execute(connection, transaction, "UPDATE ContentGroups SET ParentId=@parent WHERE Id=@id;",
                ("@id", id), ("@parent", parentId));
        });
        Changed?.Invoke();
    }

    /// <summary>删除选中分组及全部子分组，将整个子树中的记录移回未分组；内容、状态和提醒均保留。</summary>
    public void DeleteGroup(string id)
    {
        _database.Write((connection, transaction) =>
        {
            int affected = Execute(connection, transaction, """
                WITH RECURSIVE Subtree(Id) AS (
                    SELECT Id FROM ContentGroups WHERE Id=@id
                    UNION
                    SELECT g.Id FROM ContentGroups g JOIN Subtree s ON g.ParentId=s.Id
                ) DELETE FROM ContentGroups WHERE Id IN (SELECT Id FROM Subtree);
                """, ("@id", id));
            if (affected == 0) throw new KeyNotFoundException("分组已不存在，请刷新列表。");
            return affected;
        });
        Changed?.Invoke();
    }

    /// <summary>移动未删除的备忘；null 移回未分组，只修改所属分组。</summary>
    public void MoveNoteToGroup(string id, string? groupId)
    {
        _database.Write((connection, transaction) =>
        {
            ValidateContentGroup(connection, transaction, groupId, ContentGroupKind.Notes);
            int affected = Execute(connection, transaction, "UPDATE Notes SET GroupId=@group WHERE Id=@id AND IsDeleted=0;",
                ("@id", id), ("@group", groupId));
            if (affected != 1) throw new KeyNotFoundException("备忘已删除或不存在，请刷新列表。");
            return affected;
        });
        Changed?.Invoke();
    }

    /// <summary>移动待办；null 移回未分组，不修改完成状态、正文或关联提醒。</summary>
    public void MoveTodoToGroup(string id, string? groupId)
    {
        _database.Write((connection, transaction) =>
        {
            ValidateContentGroup(connection, transaction, groupId, ContentGroupKind.Todos);
            int affected = Execute(connection, transaction, "UPDATE Todos SET GroupId=@group WHERE Id=@id;",
                ("@id", id), ("@group", groupId));
            if (affected != 1) throw new KeyNotFoundException("待办已不存在，请刷新列表。");
            return affected;
        });
        Changed?.Invoke();
    }

    private static string NormalizeGroupName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw new ArgumentException("分组名称须为 1–40 个字符，不能包含控制字符。", nameof(name));
        string normalizedName = name.Trim();
        if (normalizedName.Length > 40) throw new ArgumentException("分组名称不能超过 40 个字符。", nameof(name));
        return normalizedName;
    }

    private static void EnsureUniqueGroupName(SqliteConnection connection, SqliteTransaction transaction,
        ContentGroupKind kind, string name, string? parentId, string? excludedId)
    {
        IReadOnlyList<ContentGroup> groups = Query(connection, transaction,
            "SELECT Id,Kind,Name,ParentId FROM ContentGroups WHERE Kind=@kind AND ParentId IS @parent;",
            ReadContentGroup, ("@kind", (int)kind), ("@parent", parentId));
        // SQLite NOCASE 仅覆盖 ASCII；应用层同时校验 Unicode 大小写，仍在同一写事务中。
        if (groups.Any(group => group.Id != excludedId && string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("同一层级中已有同名分组，请使用其他名称。");
    }

    private static void ValidateContentGroup(SqliteConnection connection, SqliteTransaction transaction, string? groupId, ContentGroupKind kind)
    {
        if (groupId is null) return;
        object? storedKind = Scalar(connection, transaction, "SELECT Kind FROM ContentGroups WHERE Id=@id;", ("@id", groupId));
        if (storedKind is null) throw new KeyNotFoundException("分组已不存在，请刷新列表。");
        if (Convert.ToInt32(storedKind) != (int)kind)
            throw new InvalidOperationException("备忘和待办使用各自的分组，不能移动到另一类内容的分组。");
    }

    #endregion

    #region 提醒计划与持久化发生记录

    /// <summary>读取计划，包括停用及一次性已到期计划。</summary>
    public IReadOnlyList<Reminder> LoadReminders() => _database.Read(connection => Query(connection, null,
        "SELECT * FROM Reminders ORDER BY IsEnabled DESC,COALESCE(NextDueUtc,9223372036854775807),Id;", ReadReminder));

    /// <summary>新增或修改计划。修改版本递增，旧未确认发生项取消；创建时区保持明确。</summary>
    public void SaveReminder(Reminder reminder, DateTimeOffset? now = null)
    {
        ValidateTitle(reminder.Id, reminder.Title);
        if (!Enum.IsDefined(reminder.Repeat)) throw new ArgumentException("不支持的重复规则。", nameof(reminder));
        if (reminder.Repeat == RepeatKind.Weekly && (reminder.WeekdaysMask & 127) == 0)
            throw new ArgumentException("请至少选择一个星期。", nameof(reminder));
        _ = TimeZoneInfo.FindSystemTimeZoneById(reminder.TimeZoneId);
        DateTimeOffset? nextDueUtc = reminder.IsEnabled ? ReminderSchedule.FindNext(reminder, reminder.DueUtc) : null;
        _database.Write((connection, transaction) =>
        {
            if (reminder.TodoId is not null)
            {
                object? completed = Scalar(connection, transaction, "SELECT IsCompleted FROM Todos WHERE Id=@id;", ("@id", reminder.TodoId));
                if (completed is null) throw new ArgumentException("关联待办不存在。", nameof(reminder));
                if (reminder.IsEnabled && Convert.ToInt64(completed) != 0) throw new InvalidOperationException("已完成待办不能启用提醒，请先撤销完成。");
            }
            int version = Convert.ToInt32(Scalar(connection, transaction, "SELECT COALESCE(MAX(PlanVersion),0)+1 FROM Reminders WHERE Id=@id;", ("@id", reminder.Id)));
            Execute(connection, transaction, "UPDATE ReminderOccurrences SET IsCancelled=1 WHERE ReminderId=@id AND AcknowledgedUtc IS NULL;", ("@id", reminder.Id));
            return Execute(connection, transaction, """
                INSERT INTO Reminders(Id,Title,TodoId,Repeat,DueUtc,LocalTime,TimeZoneId,WeekdaysMask,IsEnabled,PlanVersion,NextDueUtc)
                VALUES(@id,@title,@todo,@repeat,@due,@time,@zone,@days,@enabled,@version,@next)
                ON CONFLICT(Id) DO UPDATE SET Title=excluded.Title,TodoId=excluded.TodoId,Repeat=excluded.Repeat,DueUtc=excluded.DueUtc,LocalTime=excluded.LocalTime,TimeZoneId=excluded.TimeZoneId,WeekdaysMask=excluded.WeekdaysMask,IsEnabled=excluded.IsEnabled,PlanVersion=excluded.PlanVersion,NextDueUtc=excluded.NextDueUtc;
                """, ("@id", reminder.Id), ("@title", reminder.Title.Trim()), ("@todo", reminder.TodoId), ("@repeat", (int)reminder.Repeat),
                ("@due", Utc(reminder.DueUtc)), ("@time", reminder.LocalTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)), ("@zone", reminder.TimeZoneId),
                ("@days", reminder.WeekdaysMask & 127), ("@enabled", reminder.IsEnabled), ("@version", version), ("@next", Utc(nextDueUtc)));
        });
        Changed?.Invoke();
    }

    /// <summary>删除计划及其发生记录，取消之后不会由旧缓存再次触发。</summary>
    public void DeleteReminder(string id)
    {
        _database.Write((connection, transaction) => Execute(connection, transaction, "DELETE FROM Reminders WHERE Id=@id;", ("@id", id)));
        Changed?.Invoke();
    }

    /// <summary>原子登记到期记录并推进计划，重复错过的多次发生合并为一条。返回此刻可展示的全部未确认记录。</summary>
    public IReadOnlyList<ReminderOccurrence> CheckDue(DateTimeOffset now)
    {
        bool hasChanges = _database.Write((connection, transaction) =>
        {
            IReadOnlyList<Reminder> reminders = Query(connection, transaction, "SELECT * FROM Reminders WHERE IsEnabled=1 AND NextDueUtc<=@now;", ReadReminder, ("@now", Utc(now)));
            foreach (Reminder reminder in reminders)
            {
                DateTimeOffset scheduledUtc = reminder.NextDueUtc!.Value;
                (DateTimeOffset? nextUtc, int missedCount) = ReminderSchedule.AdvancePast(reminder, scheduledUtc, now);
                // 未确认记录继续累积错过次数；避免每次恢复产生历史弹窗队列。
                object? pendingId = Scalar(connection, transaction, "SELECT Id FROM ReminderOccurrences WHERE ReminderId=@id AND PlanVersion=@version AND IsCancelled=0 AND AcknowledgedUtc IS NULL LIMIT 1;", ("@id", reminder.Id), ("@version", reminder.PlanVersion));
                if (pendingId is string occurrenceId)
                {
                    Execute(connection, transaction, "UPDATE ReminderOccurrences SET MissedCount=MissedCount+@count WHERE Id=@id;", ("@id", occurrenceId), ("@count", missedCount));
                }
                else
                {
                    string stableId = $"{reminder.Id}:{reminder.PlanVersion}:{Utc(scheduledUtc)}";
                    Execute(connection, transaction, "INSERT OR IGNORE INTO ReminderOccurrences(Id,ReminderId,Title,PlanVersion,ScheduledUtc,MissedCount) VALUES(@id,@reminder,@title,@version,@scheduled,@count);",
                        ("@id", stableId), ("@reminder", reminder.Id), ("@title", reminder.Title), ("@version", reminder.PlanVersion), ("@scheduled", Utc(scheduledUtc)), ("@count", missedCount));
                }
                Execute(connection, transaction, "UPDATE Reminders SET NextDueUtc=@next,IsEnabled=@enabled WHERE Id=@id;", ("@id", reminder.Id), ("@next", Utc(nextUtc)), ("@enabled", nextUtc.HasValue));
            }
            return reminders.Count != 0;
        });
        if (hasChanges) Changed?.Invoke();
        return LoadPendingOccurrences(now);
    }

    /// <summary>读取全部未确认记录；传入 now 时只返回已到稍后时间的记录。</summary>
    public IReadOnlyList<ReminderOccurrence> LoadPendingOccurrences(DateTimeOffset? now = null) => _database.Read(connection => Query(connection, null,
        "SELECT * FROM ReminderOccurrences WHERE AcknowledgedUtc IS NULL AND IsCancelled=0 AND (@now IS NULL OR SnoozedUntilUtc IS NULL OR SnoozedUntilUtc<=@now) ORDER BY ScheduledUtc,Id;",
        ReadOccurrence, ("@now", Utc(now))));

    /// <summary>读取当前计划版本的未取消发生项，用于列表区分待确认、稍后和一次提醒已确认；不返回重复计划的已确认历史。</summary>
    public IReadOnlyList<ReminderOccurrence> LoadCurrentReminderOccurrences() => _database.Read(connection => Query(connection, null,
        """
        SELECT o.* FROM ReminderOccurrences o
        INNER JOIN Reminders r ON r.Id=o.ReminderId AND r.PlanVersion=o.PlanVersion
        WHERE o.IsCancelled=0 AND (o.AcknowledgedUtc IS NULL OR r.Repeat=@once)
        ORDER BY o.ScheduledUtc,o.Id;
        """, ReadOccurrence, ("@once", (int)RepeatKind.Once)));

    /// <summary>登记展示，不将用户尚未确认的提醒当作完成。</summary>
    public void MarkDisplayed(string id, DateTimeOffset? now = null) => UpdateOccurrence(id,
        "UPDATE ReminderOccurrences SET DisplayedUtc=@time WHERE Id=@id AND AcknowledgedUtc IS NULL AND IsCancelled=0;", now ?? DateTimeOffset.UtcNow);

    /// <summary>仅在用户明确确认后调用；更新持久化确认时间。</summary>
    public void Acknowledge(string id, DateTimeOffset? now = null) => UpdateOccurrence(id,
        "UPDATE ReminderOccurrences SET AcknowledgedUtc=@time,SnoozedUntilUtc=NULL WHERE Id=@id AND AcknowledgedUtc IS NULL AND IsCancelled=0;", now ?? DateTimeOffset.UtcNow);

    /// <summary>保存稍后时间并清除展示标记；重启后继续生效，不改变原重复规则。</summary>
    public void Snooze(string id, DateTimeOffset until) => UpdateOccurrence(id,
        "UPDATE ReminderOccurrences SET SnoozedUntilUtc=@time,DisplayedUtc=NULL WHERE Id=@id AND AcknowledgedUtc IS NULL AND IsCancelled=0;", until);

    /// <summary>查询检查快照之后的最近计划或稍后时间，避免本轮查询期间跨过截止时刻而漏掉唤醒。</summary>
    public DateTimeOffset? GetNextWakeUtc(DateTimeOffset? checkedAtUtc = null) => _database.Read<DateTimeOffset?>(connection =>
    {
        object? value = Scalar(connection, null, "SELECT MIN(Due) FROM (SELECT NextDueUtc AS Due FROM Reminders WHERE IsEnabled=1 UNION ALL SELECT SnoozedUntilUtc AS Due FROM ReminderOccurrences WHERE IsCancelled=0 AND AcknowledgedUtc IS NULL AND SnoozedUntilUtc IS NOT NULL AND SnoozedUntilUtc>@now);", ("@now", Utc(checkedAtUtc ?? DateTimeOffset.UtcNow)));
        return value is null or DBNull ? null : DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(value));
    });

    #endregion

    #region 聊天创建与收据

    /// <summary>保存聊天中的明确创建请求；目标与收据一次提交，重放不覆盖目标的后续变化。</summary>
    internal AiActionReceipt CreateAiAction(AiActionProposal proposal, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ValidateAiActionProposalId(proposal.Id);
        DateTimeOffset createdUtc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        (AiActionReceipt receipt, bool isCreated) = _database.Write((connection, transaction) =>
        {
            // 收据必须先于内容和过期校验读取，已创建的旧候选始终保持幂等。
            AiActionReceipt? existingReceipt = ReadAiActionReceipt(connection, transaction, proposal.Id);
            if (existingReceipt is not null) return (existingReceipt, false);

            if (proposal.Status != AiActionStatus.Pending || proposal.RecordId is not null)
                throw new InvalidOperationException("候选已取消或已处理，请重新提出创建请求。");
            if (!Enum.IsDefined(proposal.Kind)) throw new ArgumentException("不支持的创建类型。", nameof(proposal));
            ValidateTitle(proposal.Id, proposal.Title);
            if (proposal.Title.Length > AiActionProtocol.MaximumTitleCharacters)
                throw new ArgumentException("标题过长，请缩短后重新添加。", nameof(proposal));
            if (proposal.Body is null || proposal.Body.Length > AiActionProtocol.MaximumBodyCharacters)
                throw new ArgumentException("正文为空值或过长，请修改后重新添加。", nameof(proposal));

            string recordId = Guid.NewGuid().ToString("N");
            switch (proposal.Kind)
            {
                case AiActionKind.Note:
                    Execute(connection, transaction, "INSERT INTO Notes(Id,Title,Body,IsPinned,IsDeleted,UpdatedUtc) VALUES(@id,@title,@body,0,0,@updated);",
                        ("@id", recordId), ("@title", proposal.Title.Trim()), ("@body", proposal.Body), ("@updated", Utc(createdUtc)));
                    break;
                case AiActionKind.Todo:
                    if (proposal.Priority is < 0 or > 2) throw new ArgumentException("优先级应为 0、1 或 2。", nameof(proposal));
                    Execute(connection, transaction, "INSERT INTO Todos(Id,Title,Details,DueDate,Priority,IsCompleted,UpdatedUtc) VALUES(@id,@title,@details,@due,@priority,0,@updated);",
                        ("@id", recordId), ("@title", proposal.Title.Trim()), ("@details", proposal.Body),
                        ("@due", proposal.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("@priority", proposal.Priority), ("@updated", Utc(createdUtc)));
                    break;
                case AiActionKind.Reminder:
                    Reminder reminder = BuildAiReminder(proposal, recordId, createdUtc);
                    Execute(connection, transaction, """
                        INSERT INTO Reminders(Id,Title,TodoId,Repeat,DueUtc,LocalTime,TimeZoneId,WeekdaysMask,IsEnabled,PlanVersion,NextDueUtc)
                        VALUES(@id,@title,NULL,@repeat,@due,@time,@zone,@days,1,1,@next);
                        """, ("@id", reminder.Id), ("@title", reminder.Title), ("@repeat", (int)reminder.Repeat), ("@due", Utc(reminder.DueUtc)),
                        ("@time", reminder.LocalTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)), ("@zone", reminder.TimeZoneId),
                        ("@days", reminder.WeekdaysMask), ("@next", Utc(reminder.NextDueUtc)));
                    break;
            }

            AiActionReceipt createdReceipt = new() { ProposalId = proposal.Id, Kind = proposal.Kind, RecordId = recordId, CreatedUtc = createdUtc };
            Execute(connection, transaction, "INSERT INTO Settings(Key,Value) VALUES(@key,@value);",
                ("@key", "ai.created." + proposal.Id), ("@value", JsonSerializer.Serialize(createdReceipt)));
            return (createdReceipt, true);
        });
        if (isCreated) Changed?.Invoke();
        return receipt;
    }

    /// <summary>恢复单个动作的持久化收据；没有提交时返回 null，损坏收据不会被覆盖。</summary>
    internal AiActionReceipt? GetAiActionReceipt(string proposalId)
    {
        ValidateAiActionProposalId(proposalId);
        return _database.Read(connection => ReadAiActionReceipt(connection, null, proposalId));
    }

    /// <summary>读取收据目标的当前标题与状态；已删除目标仍保留收据，且不会重新创建。</summary>
    internal string GetAiActionRecordStatus(AiActionReceipt receipt, DateTimeOffset? now = null) => _database.Read(connection =>
    {
        switch (receipt.Kind)
        {
            case AiActionKind.Note:
                Note? note = Query(connection, null, "SELECT * FROM Notes WHERE Id=@id;", ReadNote, ("@id", receipt.RecordId)).SingleOrDefault();
                if (note is null) return "备忘已删除";
                return note.IsDeleted ? $"备忘：{note.Title} · 已删除" : $"备忘：{note.Title}";
            case AiActionKind.Todo:
                TodoItem? todo = Query(connection, null, "SELECT * FROM Todos WHERE Id=@id;", ReadTodo, ("@id", receipt.RecordId)).SingleOrDefault();
                if (todo is null) return "待办已删除";
                string todoStatus = todo.Status switch
                {
                    TodoStatus.Completed => "已完成",
                    TodoStatus.InProgress => "进行中",
                    _ => "未完成"
                };
                return $"待办：{todo.Title} · {todoStatus}";
            case AiActionKind.Reminder:
                Reminder? reminder = Query(connection, null, "SELECT * FROM Reminders WHERE Id=@id;", ReadReminder, ("@id", receipt.RecordId)).SingleOrDefault();
                if (reminder is null) return "提醒已删除";
                ReminderOccurrence? occurrence = Query(connection, null, """
                    SELECT * FROM ReminderOccurrences WHERE ReminderId=@id AND PlanVersion=@version AND IsCancelled=0
                    ORDER BY (AcknowledgedUtc IS NULL) DESC,ScheduledUtc DESC,Id LIMIT 1;
                    """, ReadOccurrence, ("@id", reminder.Id), ("@version", reminder.PlanVersion)).SingleOrDefault();
                string status;
                if (occurrence?.AcknowledgedUtc is null && occurrence is not null)
                    status = occurrence.SnoozedUntilUtc > (now ?? DateTimeOffset.UtcNow) ? "稍后提醒" : "待确认";
                else if (occurrence?.AcknowledgedUtc is not null && reminder.Repeat == RepeatKind.Once)
                    status = "已确认";
                else
                    status = reminder.IsEnabled ? "已启用" : "已停用";
                return $"提醒：{reminder.Title} · {status}";
            default:
                throw new InvalidDataException("创建收据的记录类型不受支持。");
        }
    });

    #endregion

    #region 设置与备份

    /// <summary>读取 JSON 设置；键不存在时返回默认值，损坏值向调用方报告。</summary>
    public T GetSetting<T>(string key, T defaultValue) => _database.Read(connection =>
    {
        object? value = Scalar(connection, null, "SELECT Value FROM Settings WHERE Key=@key;", ("@key", key));
        return value is string json ? JsonSerializer.Deserialize<T>(json) ?? defaultValue : defaultValue;
    });

    /// <summary>立即持久化单项设置，键用于隔离各功能草稿。</summary>
    public void SetSetting<T>(string key, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _database.Write((connection, transaction) => Execute(connection, transaction,
            "INSERT INTO Settings(Key,Value) VALUES(@key,@value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value;", ("@key", key), ("@value", JsonSerializer.Serialize(value))));
        Changed?.Invoke();
    }

    /// <summary>使用 SQLite BackupDatabase 创建一致备份，目标已存在时拒绝覆盖。</summary>
    public void CreateBackup(string path) => _database.CreateBackup(path);

    /// <summary>验证备份，再备份当前数据库，最后恢复。返回恢复前数据库的备份路径。</summary>
    public string RestoreBackup(string path)
    {
        string currentBackupPath = _database.RestoreBackup(path);
        Changed?.Invoke();
        return currentBackupPath;
    }

    #endregion

    #region SQL 映射与原子更新

    private static void ValidateAiActionProposalId(string proposalId)
    {
        if (!Guid.TryParseExact(proposalId, "N", out Guid id) || id == Guid.Empty)
            throw new ArgumentException("候选标识无效，请重新提出创建请求。", nameof(proposalId));
    }

    private static AiActionReceipt? ReadAiActionReceipt(SqliteConnection connection, SqliteTransaction? transaction, string proposalId)
    {
        object? value = Scalar(connection, transaction, "SELECT Value FROM Settings WHERE Key=@key;", ("@key", "ai.created." + proposalId));
        if (value is not string json) return null;
        AiActionReceipt? receipt = JsonSerializer.Deserialize<AiActionReceipt>(json);
        if (receipt is null || receipt.ProposalId != proposalId || !Enum.IsDefined(receipt.Kind) ||
            !Guid.TryParseExact(receipt.RecordId, "N", out Guid recordId) || recordId == Guid.Empty)
            throw new InvalidDataException("创建收据损坏，请先检查或恢复备份。");
        return receipt;
    }

    private static Reminder BuildAiReminder(AiActionProposal proposal, string recordId, DateTimeOffset now)
    {
        if (proposal.ReminderDate is not DateOnly date || proposal.ReminderTime is not TimeOnly time)
            throw new ArgumentException("请填写具体的提醒日期和时间。", nameof(proposal));
        if (!string.Equals(proposal.TimeZoneId, TimeZoneInfo.Local.Id, StringComparison.Ordinal))
            throw new ArgumentException("本机时区已改变，请重新提出提醒请求。", nameof(proposal));
        if (!Enum.IsDefined(proposal.Repeat) || proposal.WeekdaysMask is < 0 or > 127)
            throw new ArgumentException("不支持的重复规则。", nameof(proposal));
        if (proposal.Repeat == RepeatKind.Weekly && proposal.WeekdaysMask == 0)
            throw new ArgumentException("请至少选择一个星期。", nameof(proposal));
        if (time.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new ArgumentException("提醒时间应精确到秒。", nameof(proposal));
        DateTimeOffset dueUtc = ReminderSchedule.ResolveLocalTime(date, time, TimeZoneInfo.Local);
        if (dueUtc <= now) throw new ArgumentException("提醒时间已过去，请修改为未来的日期和时间。", nameof(proposal));
        Reminder reminder = new()
        {
            Id = recordId, Title = proposal.Title.Trim(), Repeat = proposal.Repeat, DueUtc = dueUtc,
            LocalTime = time, TimeZoneId = proposal.TimeZoneId, WeekdaysMask = proposal.WeekdaysMask
        };
        return reminder with { NextDueUtc = ReminderSchedule.FindNext(reminder, dueUtc) };
    }

    private void SetNoteDeleted(string id, bool isDeleted)
    {
        _database.Write((connection, transaction) =>
        {
            int affected = Execute(connection, transaction, "UPDATE Notes SET IsDeleted=@deleted,UpdatedUtc=@updated WHERE Id=@id;", ("@id", id), ("@deleted", isDeleted), ("@updated", Utc(DateTimeOffset.UtcNow)));
            if (affected != 1) throw new KeyNotFoundException("备忘已不存在。");
            return affected;
        });
        Changed?.Invoke();
    }

    private void UpdateOccurrence(string id, string sql, DateTimeOffset time)
    {
        _database.Write((connection, transaction) =>
        {
            int affected = Execute(connection, transaction, sql, ("@id", id), ("@time", Utc(time)));
            if (affected != 1) throw new InvalidOperationException("这条提醒已取消、确认或不存在，请刷新列表。");
            return affected;
        });
        Changed?.Invoke();
    }

    private static void CancelTodoReminders(SqliteConnection connection, SqliteTransaction transaction, string todoId)
    {
        Execute(connection, transaction, "UPDATE ReminderOccurrences SET IsCancelled=1 WHERE AcknowledgedUtc IS NULL AND ReminderId IN (SELECT Id FROM Reminders WHERE TodoId=@id);", ("@id", todoId));
        Execute(connection, transaction, "UPDATE Reminders SET IsEnabled=0,NextDueUtc=NULL,PlanVersion=PlanVersion+1 WHERE TodoId=@id;", ("@id", todoId));
    }

    private static void ValidateTitle(string id, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("标题不能为空。", nameof(title));
    }

    private static object? Utc(DateTimeOffset? value) => value?.ToUnixTimeMilliseconds();
    private static DateTimeOffset Time(SqliteDataReader reader, string field) => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(reader.GetOrdinal(field)));
    private static DateTimeOffset? NullableTime(SqliteDataReader reader, string field) => reader[field] is DBNull ? null : Time(reader, field);

    private static Note ReadNote(SqliteDataReader reader) => new()
    {
        Id = (string)reader["Id"], Title = (string)reader["Title"], Body = (string)reader["Body"],
        IsPinned = (long)reader["IsPinned"] != 0, IsDeleted = (long)reader["IsDeleted"] != 0,
        GroupId = reader["GroupId"] as string, UpdatedUtc = Time(reader, "UpdatedUtc")
    };

    private static TodoItem ReadTodo(SqliteDataReader reader) => new()
    {
        Id = (string)reader["Id"], Title = (string)reader["Title"], Details = (string)reader["Details"],
        DueDate = reader["DueDate"] is string due ? DateOnly.ParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
        DueTime = reader["DueTime"] is string dueTime ? TimeOnly.ParseExact(dueTime, "HH:mm:ss", CultureInfo.InvariantCulture) : null,
        Priority = Convert.ToInt32(reader["Priority"]), IsCompleted = (long)reader["IsCompleted"] != 0,
        IsInProgress = (long)reader["IsInProgress"] != 0, GroupId = reader["GroupId"] as string, UpdatedUtc = Time(reader, "UpdatedUtc")
    };

    private static ContentGroup ReadContentGroup(SqliteDataReader reader) => new()
    {
        Id = (string)reader["Id"], Kind = (ContentGroupKind)Convert.ToInt32(reader["Kind"]), Name = (string)reader["Name"],
        ParentId = reader["ParentId"] as string
    };

    private static Reminder ReadReminder(SqliteDataReader reader) => new()
    {
        Id = (string)reader["Id"], Title = (string)reader["Title"], TodoId = reader["TodoId"] as string,
        Repeat = (RepeatKind)Convert.ToInt32(reader["Repeat"]), DueUtc = Time(reader, "DueUtc"),
        LocalTime = TimeOnly.ParseExact((string)reader["LocalTime"], "HH:mm:ss", CultureInfo.InvariantCulture), TimeZoneId = (string)reader["TimeZoneId"],
        WeekdaysMask = Convert.ToInt32(reader["WeekdaysMask"]), IsEnabled = (long)reader["IsEnabled"] != 0,
        PlanVersion = Convert.ToInt32(reader["PlanVersion"]), NextDueUtc = NullableTime(reader, "NextDueUtc")
    };

    private static ReminderOccurrence ReadOccurrence(SqliteDataReader reader) => new()
    {
        Id = (string)reader["Id"], ReminderId = (string)reader["ReminderId"], Title = (string)reader["Title"],
        ScheduledUtc = Time(reader, "ScheduledUtc"), DisplayedUtc = NullableTime(reader, "DisplayedUtc"),
        AcknowledgedUtc = NullableTime(reader, "AcknowledgedUtc"), SnoozedUntilUtc = NullableTime(reader, "SnoozedUntilUtc"),
        IsCancelled = (long)reader["IsCancelled"] != 0, MissedCount = Convert.ToInt32(reader["MissedCount"])
    };

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        return command.ExecuteScalar();
    }

    private static IReadOnlyList<T> Query<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, Func<SqliteDataReader, T> readValue, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Command(connection, transaction, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        List<T> valueList = [];
        while (reader.Read()) valueList.Add(readValue(reader));
        return valueList;
    }

    #endregion
}
