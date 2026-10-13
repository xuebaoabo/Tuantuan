using System.Globalization;
using System.Text.Json;
using Tuantuan.AI;
using Tuantuan.Data;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>验证模型动作只生成受限候选，不能注入宿主状态或绕过字段校验。</summary>
public sealed class AiActionProposalTests
{
    [Fact]
    public void ParseToolCall_Note_UsesHostIdentityAndKeepsPlainText()
    {
        const string arguments = """{"title":"  想法  ","body":"第一行\n<script>只是文本</script>"}""";
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_note", arguments);

        Assert.Equal(AiActionKind.Note, proposal.Kind);
        Assert.Equal("想法", proposal.Title);
        Assert.Equal("第一行\n<script>只是文本</script>", proposal.Body);
        Assert.True(Guid.TryParseExact(proposal.Id, "N", out Guid proposalId));
        Assert.NotEqual(Guid.Empty, proposalId);
        Assert.NotEqual(proposal.Id, AiActionProtocol.ParseToolCall("create_note", arguments).Id);
        Assert.Equal(TimeZoneInfo.Local.Id, proposal.TimeZoneId);
        Assert.Equal(AiActionStatus.Pending, proposal.Status);
        Assert.Null(proposal.RecordId);
        Assert.Equal("", proposal.RecordStatus);
    }

    [Fact]
    public void ParseToolCall_Todo_MapsDetailsAndDeadline()
    {
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_todo",
            """{"title":"提交周报","details":"写好后检查","due_date":"2028-02-29","priority":2}""");

        Assert.Equal(AiActionKind.Todo, proposal.Kind);
        Assert.Equal("写好后检查", proposal.Body);
        Assert.Equal(new DateOnly(2028, 2, 29), proposal.DueDate);
        Assert.Equal(2, proposal.Priority);
        Assert.Null(proposal.ReminderDate);
        Assert.Null(proposal.ReminderTime);
    }

    [Theory]
    [InlineData("09:05", 0)]
    [InlineData("09:05:37", 37)]
    public void ParseToolCall_Reminder_PreservesLocalCalendarValues(string time, int seconds)
    {
        string arguments = JsonSerializer.Serialize(new
        {
            title = "锻炼", reminder_date = "2026-10-09", reminder_time = time, repeat = "weekly", weekdays_mask = 42
        });
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_reminder", arguments);

        Assert.Equal(AiActionKind.Reminder, proposal.Kind);
        Assert.Equal(new DateOnly(2026, 10, 9), proposal.ReminderDate);
        Assert.Equal(new TimeOnly(9, 5, seconds), proposal.ReminderTime);
        Assert.Equal(RepeatKind.Weekly, proposal.Repeat);
        Assert.Equal(42, proposal.WeekdaysMask);
        Assert.Equal(TimeZoneInfo.Local.Id, proposal.TimeZoneId);
    }

    [Theory]
    [InlineData("""{"title":"稍后提醒"}""")]
    [InlineData("""{"title":"稍后提醒","reminder_date":null,"reminder_time":null}""")]
    public void ParseToolCall_MissingReminderDateAndTime_RequiresUserCompletion(string arguments)
    {
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_reminder", arguments);

        Assert.Null(proposal.ReminderDate);
        Assert.Null(proposal.ReminderTime);
        Assert.Equal(RepeatKind.Once, proposal.Repeat);
        Assert.Equal(0, proposal.WeekdaysMask);
        Assert.Equal(AiActionStatus.Pending, proposal.Status);
    }

    [Fact]
    public void ParseToolCall_WeeklyWithoutWeekdays_DoesNotGuessDays()
    {
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_reminder", """{"title":"定期锻炼","repeat":"weekly"}""");

        Assert.Equal(RepeatKind.Weekly, proposal.Repeat);
        Assert.Equal(0, proposal.WeekdaysMask);
    }

    [Theory]
    [InlineData("""{"title":"买菜"}""")]
    [InlineData("""{"title":"买菜","details":"","due_date":null,"priority":0}""")]
    public void ParseToolCall_TodoWithoutOptionalValues_UsesExplicitDefaults(string arguments)
    {
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_todo", arguments);

        Assert.Equal("", proposal.Body);
        Assert.Null(proposal.DueDate);
        Assert.Equal(0, proposal.Priority);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Create_Note")]
    [InlineData("create_note ")]
    [InlineData("delete_note")]
    [InlineData("read_notes")]
    [InlineData("execute_command")]
    public void ParseToolCall_UnknownAction_RejectsRequest(string? name)
    {
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall(name!, """{"title":"事项"}"""));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("Id")]
    [InlineData("status")]
    [InlineData("record_id")]
    [InlineData("record_status")]
    [InlineData("timezone")]
    [InlineData("timezone_id")]
    [InlineData("TimeZoneId")]
    [InlineData("todo_id")]
    [InlineData("is_completed")]
    [InlineData("Title")]
    public void ParseToolCall_HostOrUnknownField_RejectsEntireProposal(string field)
    {
        string arguments = JsonSerializer.Serialize(new Dictionary<string, object> { ["title"] = "事项", [field] = "外部值" });

        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_note", arguments));
    }

    [Theory]
    [InlineData("create_note", """{"title":"事项","priority":1}""")]
    [InlineData("create_todo", """{"title":"事项","body":"内容"}""")]
    [InlineData("create_reminder", """{"title":"事项","body":"内容"}""")]
    [InlineData("create_note", """{"title":"先前","title":"替换"}""")]
    [InlineData("create_note", """{"title":"先前","ti\u0074le":"替换"}""")]
    [InlineData("create_todo", """{"title":"事项","due_date":null,"due_date":"2026-10-08"}""")]
    public void ParseToolCall_UnexpectedOrDuplicateFields_RejectsProposal(string name, string arguments)
    {
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall(name, arguments));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("""{"title":""}""")]
    [InlineData("""{"title":" \t\r\n "}""")]
    [InlineData("""{"title":null}""")]
    [InlineData("""{"title":42}""")]
    [InlineData("""{"title":"事项","body":null}""")]
    [InlineData("""{"title":"事项","body":[]}""")]
    [InlineData("""{"title":"事项",}""")]
    [InlineData("""{/* comment */ "title":"事项"}""")]
    [InlineData("""{"title":"事项"} {"title":"额外对象"}""")]
    public void ParseToolCall_InvalidJsonOrText_RejectsProposal(string? arguments)
    {
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_note", arguments!));
    }

    [Theory]
    [InlineData("2026-02-29")]
    [InlineData("2026-13-01")]
    [InlineData("2026-10-32")]
    [InlineData("0000-01-01")]
    [InlineData("26-10-08")]
    [InlineData("2026-1-08")]
    [InlineData("2026/10/08")]
    [InlineData("2026-10-08T09:00:00")]
    [InlineData("2026-10-08 ")]
    [InlineData("")]
    public void ParseToolCall_InvalidDates_RejectsTodoAndReminder(string date)
    {
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_todo",
            JsonSerializer.Serialize(new { title = "事项", due_date = date })));
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_reminder",
            JsonSerializer.Serialize(new { title = "事项", reminder_date = date })));
    }

    [Theory]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("12:00:60")]
    [InlineData("9:00")]
    [InlineData("09:00Z")]
    [InlineData("09:00:00+08:00")]
    [InlineData("09:00:00.000")]
    [InlineData("2026-10-08T09:00")]
    [InlineData("09:00 ")]
    [InlineData("")]
    public void ParseToolCall_InvalidTimes_RejectsReminder(string time)
    {
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_reminder",
            JsonSerializer.Serialize(new { title = "事项", reminder_time = time })));
    }

    [Theory]
    [InlineData("create_todo", """{"title":"事项","details":null}""")]
    [InlineData("create_todo", """{"title":"事项","due_date":20261008}""")]
    [InlineData("create_todo", """{"title":"事项","priority":null}""")]
    [InlineData("create_todo", """{"title":"事项","priority":"1"}""")]
    [InlineData("create_todo", """{"title":"事项","priority":true}""")]
    [InlineData("create_todo", """{"title":"事项","priority":1.0}""")]
    [InlineData("create_todo", """{"title":"事项","priority":-1}""")]
    [InlineData("create_todo", """{"title":"事项","priority":3}""")]
    [InlineData("create_reminder", """{"title":"事项","reminder_date":true}""")]
    [InlineData("create_reminder", """{"title":"事项","reminder_time":900}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":null}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":1}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"Weekly"}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"monthly"}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"weekly","weekdays_mask":null}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"weekly","weekdays_mask":-1}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"weekly","weekdays_mask":128}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"weekly","weekdays_mask":1.5}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"weekly","weekdays_mask":4294967296}""")]
    [InlineData("create_reminder", """{"title":"事项","repeat":"daily","weekdays_mask":1}""")]
    [InlineData("create_reminder", """{"title":"事项","weekdays_mask":1}""")]
    public void ParseToolCall_InvalidTypedFields_RejectsProposal(string name, string arguments)
    {
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall(name, arguments));
    }

    [Fact]
    public void ParseToolCall_TextLengthLimits_AcceptsBoundaryAndRejectsOverflow()
    {
        string title = new('a', AiActionProtocol.MaximumTitleCharacters);
        string body = new('b', AiActionProtocol.MaximumBodyCharacters);
        AiActionProposal proposal = AiActionProtocol.ParseToolCall("create_note", JsonSerializer.Serialize(new { title, body }));
        Assert.Equal(title, proposal.Title);
        Assert.Equal(body, proposal.Body);

        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_note", JsonSerializer.Serialize(new { title = title + "x" })));
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_note", JsonSerializer.Serialize(new { title, body = body + "x" })));
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_todo", JsonSerializer.Serialize(new { title, details = body + "x" })));
    }

    [Fact]
    public void ParseToolCall_ArgumentLengthLimit_RejectsOversizeEvenWithValidShortContents()
    {
        const string json = """{"title":"事项"}""";
        string arguments = json + new string(' ', AiActionProtocol.MaximumArgumentsCharacters - json.Length);

        Assert.Equal("事项", AiActionProtocol.ParseToolCall("create_note", arguments).Title);
        Assert.Throws<AiException>(() => AiActionProtocol.ParseToolCall("create_note", arguments + " "));
    }

    [Fact]
    public void Tools_SerializeToThreeRestrictedFunctionDefinitions()
    {
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(AiActionProtocol.Tools));
        JsonElement tools = document.RootElement;
        Assert.Equal(3, tools.GetArrayLength());
        var toolNameSet = new HashSet<string>();
        foreach (JsonElement tool in tools.EnumerateArray())
        {
            Assert.Equal("function", tool.GetProperty("type").GetString());
            JsonElement function = tool.GetProperty("function");
            Assert.True(toolNameSet.Add(function.GetProperty("name").GetString()!));
            string description = function.GetProperty("description").GetString()!;
            Assert.Contains("用户明确要求创建", description);
            Assert.Contains("宿主直接添加", description);
            Assert.Contains("无需确认或打开页面", description);
            Assert.Contains("成功回执由宿主保存后生成", description);
            JsonElement parameters = function.GetProperty("parameters");
            Assert.False(parameters.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal("title", parameters.GetProperty("required")[0].GetString());
            JsonElement properties = parameters.GetProperty("properties");
            Assert.False(properties.TryGetProperty("id", out _));
            Assert.False(properties.TryGetProperty("status", out _));
            Assert.False(properties.TryGetProperty("timezone_id", out _));
        }
        Assert.True(toolNameSet.SetEquals(["create_note", "create_todo", "create_reminder"]));
    }

    [Fact]
    public void GetSystemPrompt_UsesHostZoneAndRequiresDirectSaveWithHostReceipt()
    {
        DateTimeOffset now = new(2026, 10, 7, 16, 30, 0, TimeSpan.Zero);
        string prompt = AiActionProtocol.GetSystemPrompt(now);
        string localTime = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

        Assert.Contains(localTime, prompt);
        Assert.Contains(TimeZoneInfo.Local.Id, prompt);
        Assert.Contains("仅在用户明确要求创建备忘、待办或提醒时调用对应工具", prompt);
        Assert.Contains("参数完整有效后由宿主直接添加", prompt);
        Assert.Contains("无需再次确认或打开对应页面", prompt);
        Assert.Contains("成功回执由宿主实际保存后生成", prompt);
        Assert.Contains("模型不得提前声称已创建", prompt);
        Assert.DoesNotContain("待确认候选", prompt);
    }

    [Fact]
    public void GetSystemPrompt_MissingReminderInformation_RequiresChatClarificationBeforeToolCall()
    {
        string prompt = AiActionProtocol.GetSystemPrompt(DateTimeOffset.Now);

        Assert.Contains("提醒缺少明确日期或时间时，只在聊天中询问缺失信息，不调用提醒工具", prompt);
        Assert.Contains("每周提醒未指定星期时只在聊天中询问，不调用提醒工具", prompt);
        Assert.Contains("不发送待补全的工具调用", prompt);
        Assert.Contains("不得擅自补成一小时后", prompt);
        Assert.Contains("不要把历史中已创建、已取消或未添加的事项当作新请求重复执行", prompt);
    }
}
