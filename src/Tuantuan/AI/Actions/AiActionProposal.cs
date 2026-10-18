using System.Globalization;
using System.Text.Json;
using Tuantuan.Data;

namespace Tuantuan.AI;

internal enum AiActionKind { Note, Todo, Reminder }
internal enum AiActionStatus { Pending, Created, Cancelled }

/// <summary>模型仅提供创建参数；标识、时区、保存和执行状态由宿主管理。</summary>
internal sealed record AiActionProposal
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public AiActionKind Kind { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public DateOnly? DueDate { get; init; }
    public int Priority { get; init; }
    public DateOnly? ReminderDate { get; init; }
    public TimeOnly? ReminderTime { get; init; }
    public RepeatKind Repeat { get; init; } = RepeatKind.Once;
    public int WeekdaysMask { get; init; }
    public string TimeZoneId { get; init; } = TimeZoneInfo.Local.Id;
    public AiActionStatus Status { get; init; } = AiActionStatus.Pending;
    public string? RecordId { get; init; }
    public string RecordStatus { get; init; } = "";
}

/// <summary>受限创建动作的结构化协议；解析只产生候选，不写库或执行动作。</summary>
internal static class AiActionProtocol
{
    internal const int MaximumTitleCharacters = 200;
    internal const int MaximumBodyCharacters = 8000;
    internal const int MaximumArgumentsCharacters = 16384;
    internal const string PromptInstructions = "你是团团，一位友好、简洁的中文桌面助手。根据用户语言回答。仅在用户明确要求创建备忘、待办或提醒时调用对应工具；参数完整有效后由宿主直接添加，无需再次确认或打开对应页面。本次调用的成功回执由宿主实际保存后生成，模型不得提前声称已创建、已保存或已设置成功，也不要要求用户去页面确认。不得删除、修改、读取数据、执行命令、操作电脑或调用网络工具。日期按当前本地时间和时区理解，格式 yyyy-MM-dd；提醒时间格式 HH:mm:ss。提醒缺少明确日期或时间时，只在聊天中询问缺失信息，不调用提醒工具，不得猜测日期或时间，也不得擅自补成一小时后。重复仅支持 once、daily、weekly；星期掩码星期日为 bit 0，每周提醒未指定星期时只在聊天中询问，不调用提醒工具；非每周提醒星期掩码填 0。待办优先级为 0 普通、1 重要、2 优先；未指定到期日可省略或填 null。";

    internal static IReadOnlyList<object> Tools { get; } = BuildTools();

    #region 候选解析

    /// <summary>只接收允许的创建参数；标识、状态和时区不能由模型指定。</summary>
    internal static AiActionProposal ParseToolCall(string name, string arguments)
    {
        AiActionKind kind = name switch
        {
            "create_note" => AiActionKind.Note,
            "create_todo" => AiActionKind.Todo,
            "create_reminder" => AiActionKind.Reminder,
            _ => throw new AiException("模型请求了不支持的动作，未执行任何操作。")
        };
        if (string.IsNullOrWhiteSpace(arguments) || arguments.Length > MaximumArgumentsCharacters)
            throw new AiException("动作参数为空或超过安全长度，未生成候选。");

        try
        {
            using JsonDocument document = JsonDocument.Parse(arguments, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new AiException("动作参数必须是 JSON 对象。");
            string[] allowedFields = kind switch
            {
                AiActionKind.Note => ["title", "body"],
                AiActionKind.Todo => ["title", "details", "due_date", "priority"],
                _ => ["title", "reminder_date", "reminder_time", "repeat", "weekdays_mask"]
            };
            var fieldNameSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!allowedFields.Contains(property.Name, StringComparer.Ordinal) || !fieldNameSet.Add(property.Name))
                    throw new AiException("动作参数包含未知或重复字段，未生成候选。");
            }

            string title = ReadText(root, "title", MaximumTitleCharacters, isRequired: true).Trim();
            if (string.IsNullOrWhiteSpace(title)) throw new AiException("动作标题不能为空。");
            var proposal = new AiActionProposal { Kind = kind, Title = title };
            if (kind == AiActionKind.Note)
                return proposal with { Body = ReadText(root, "body", MaximumBodyCharacters) };
            if (kind == AiActionKind.Todo)
                return proposal with
                {
                    Body = ReadText(root, "details", MaximumBodyCharacters),
                    DueDate = ReadDate(root, "due_date"),
                    Priority = ReadInteger(root, "priority", 2)
                };

            RepeatKind repeat = ReadRepeat(root);
            int weekdaysMask = ReadInteger(root, "weekdays_mask", 127);
            if (repeat != RepeatKind.Weekly && weekdaysMask != 0)
                throw new AiException("只有每周提醒可以指定星期。");
            return proposal with
            {
                ReminderDate = ReadDate(root, "reminder_date"),
                ReminderTime = ReadTime(root),
                Repeat = repeat,
                WeekdaysMask = weekdaysMask
            };
        }
        catch (JsonException exception)
        {
            throw new AiException("动作参数不是有效的 JSON，未生成候选。", exception);
        }
    }

    private static string ReadText(JsonElement root, string name, int maximumCharacters, bool isRequired = false)
    {
        if (!root.TryGetProperty(name, out JsonElement value))
        {
            if (isRequired) throw new AiException("动作缺少标题。");
            return "";
        }
        if (value.ValueKind != JsonValueKind.String) throw new AiException("动作文本字段必须是字符串。");
        string text = value.GetString() ?? "";
        if (text.Length > maximumCharacters) throw new AiException("动作文本超过安全长度，未生成候选。");
        return text;
    }

    private static DateOnly? ReadDate(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 10 } text
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            return date;
        throw new AiException("日期必须是有效的 yyyy-MM-dd 格式或 null。");
    }

    private static TimeOnly? ReadTime(JsonElement root)
    {
        if (!root.TryGetProperty("reminder_time", out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text)
        {
            string format = text.Length == 5 ? "HH:mm" : "HH:mm:ss";
            if (text.Length is 5 or 8
                && TimeOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time))
                return time;
        }
        throw new AiException("提醒时间必须是有效的 HH:mm 或 HH:mm:ss 格式或 null。");
    }

    private static int ReadInteger(JsonElement root, string name, int maximum)
    {
        if (!root.TryGetProperty(name, out JsonElement value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) && number >= 0 && number <= maximum)
            return number;
        throw new AiException("优先级或星期掩码必须是允许范围内的整数。");
    }

    private static RepeatKind ReadRepeat(JsonElement root)
    {
        if (!root.TryGetProperty("repeat", out JsonElement value)) return RepeatKind.Once;
        if (value.ValueKind != JsonValueKind.String) throw new AiException("重复规则必须是字符串。");
        return value.GetString() switch
        {
            "once" => RepeatKind.Once,
            "daily" => RepeatKind.Daily,
            "weekly" => RepeatKind.Weekly,
            _ => throw new AiException("重复规则仅支持 once、daily 或 weekly。")
        };
    }

    #endregion

    #region 模型提示与工具定义

    internal static string GetSystemPrompt(DateTimeOffset now)
    {
        TimeZoneInfo zone = TimeZoneInfo.Local;
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(now, zone);
        return $"{PromptInstructions}\n“过几天”“下班后”等模糊时间只在聊天中询问，不发送待补全的工具调用。不要把历史中已创建、已取消或未添加的事项当作新请求重复执行，除非本轮明确要求另建或重新添加。待办到期日不会自动创建提醒。\n当前本地时间：{localNow.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}；时区：{zone.Id}。";
    }

    private static IReadOnlyList<object> BuildTools()
    {
        var titleSchema = new { type = "string", minLength = 1, maxLength = MaximumTitleCharacters, description = "事项标题，不能为空。" };
        var bodySchema = new { type = "string", maxLength = MaximumBodyCharacters, description = "纯文本内容，可以省略或为空。" };
        var dateSchema = new { type = new[] { "string", "null" }, format = "date", description = "当地日期 yyyy-MM-dd；未指定时省略或为 null。" };
        return [
            CreateTool("create_note", "用户明确要求创建备忘时调用；有效参数由宿主直接添加，无需确认或打开页面，成功回执由宿主保存后生成。", new { title = titleSchema, body = bodySchema }),
            CreateTool("create_todo", "用户明确要求创建待办时调用；有效参数由宿主直接添加，无需确认或打开页面，成功回执由宿主保存后生成。", new
            {
                title = titleSchema, details = bodySchema, due_date = dateSchema,
                priority = new { type = "integer", minimum = 0, maximum = 2, description = "0 普通（默认）、1 重要、2 优先。" }
            }),
            CreateTool("create_reminder", "用户明确要求创建提醒且日期、时间和重复规则完整时调用；有效参数由宿主直接添加，无需确认或打开页面，成功回执由宿主保存后生成。缺少日期、时间或每周提醒的星期时只在聊天中询问，不调用本工具。", new
            {
                title = titleSchema,
                reminder_date = new { type = new[] { "string", "null" }, format = "date", description = "明确的当地日期 yyyy-MM-dd；未指定时先在聊天中询问，不调用本工具，不得猜测。" },
                reminder_time = new { type = new[] { "string", "null" }, description = "明确的当地时间 HH:mm:ss；未指定时先在聊天中询问，不调用本工具，不得猜测。" },
                repeat = new { type = "string", @enum = new[] { "once", "daily", "weekly" }, description = "一次、每天或每周；默认 once。" },
                weekdays_mask = new { type = "integer", minimum = 0, maximum = 127, description = "星期日为 bit 0；每周规则使用明确指定的星期位之和，未指定星期时先在聊天中询问，不调用本工具。非每周规则须为 0。" }
            })
        ];
    }

    private static object CreateTool(string name, string description, object properties) => new
    {
        type = "function",
        function = new
        {
            name,
            description,
            parameters = new { type = "object", properties, required = new[] { "title" }, additionalProperties = false }
        }
    };

    #endregion
}
