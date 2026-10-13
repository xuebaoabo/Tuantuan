using System.Net.Http;
using System.Text.Json;
using Tuantuan.AI;
using Xunit;

namespace Tuantuan.Tests;

public sealed class AiToolCallTests
{
    [Fact]
    public async Task StreamChatReplyAsync_SplitFunctionCall_ReturnsCandidateOnlyAfterCompleteStream()
    {
        IReadOnlyList<AiActionProposal>? proposals = null;
        string args = "{\"title\":\"买牛奶\",\"details\":\"两瓶\",\"priority\":1}";
        string stream = ToolEvent(0, "call-1", "create_todo", args[..17]) + ToolEvent(0, null, null, args[17..]) + Finish("tool_calls");
        using var client = new AiClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(3, body.RootElement.GetProperty("tools").GetArrayLength());
            Assert.Equal("auto", body.RootElement.GetProperty("tool_choice").GetString());
            return AiClientTests.EventResponse(stream);
        }));
        await foreach (string _ in client.StreamChatReplyAsync(AiClientTests.LocalSettings, [new AiMessage("user", "帮我创建待办")], value => proposals = value))
            Assert.Null(proposals);
        AiActionProposal proposal = Assert.Single(proposals!);
        Assert.Equal(AiActionKind.Todo, proposal.Kind);
        Assert.Equal("买牛奶", proposal.Title);
        Assert.Equal("两瓶", proposal.Body);
        Assert.Equal(AiActionStatus.Pending, proposal.Status);
        Assert.Null(proposal.RecordId);
    }

    [Fact]
    public async Task StreamChatReplyAsync_InterleavedCalls_KeepArgumentsSeparate()
    {
        string stream = ToolEvent(1, "b", "create_note", "{\"title\":") + ToolEvent(0, "a", "create_todo", "{\"title\":\"todo\"}")
            + ToolEvent(1, null, null, "\"note\",\"body\":\"text\"}") + Finish("tool_calls");
        IReadOnlyList<AiActionProposal> proposals = await ReadProposalsAsync(stream);
        Assert.Equal(new[] { AiActionKind.Todo, AiActionKind.Note }, proposals.Select(proposal => proposal.Kind));
        Assert.Equal(2, proposals.Select(proposal => proposal.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("create_note", "{\"title\":\"note\"}", "stop", true)]
    [InlineData("create_note", "{\"title\":\"note\"}", "tool_calls", false)]
    [InlineData("delete_note", "{\"title\":\"note\"}", "tool_calls", true)]
    [InlineData("create_note", "{\"title\":", "tool_calls", true)]
    [InlineData("create_note", "{\"title\":\"note\",\"id\":\"evil\"}", "tool_calls", true)]
    [InlineData("create_note", "{\"title\":\"note\"}", "length", true)]
    public async Task StreamChatReplyAsync_InvalidOrTruncatedToolCall_DoesNotExposeCandidate(string name, string arguments, string finish, bool hasDone)
    {
        string stream = ToolEvent(0, "a", name, arguments) + Finish(finish, hasDone);
        bool hasReceived = false;
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(stream))));
        await Assert.ThrowsAsync<AiException>(async () =>
        {
            await foreach (string _ in client.StreamChatReplyAsync(AiClientTests.LocalSettings, [new AiMessage("user", "test")], _ => hasReceived = true)) { }
        });
        Assert.False(hasReceived);
    }

    [Fact]
    public async Task StreamReplyAsync_TranslationReceivesToolCall_RejectsWithoutActions()
    {
        string stream = ToolEvent(0, "a", "create_note", "{\"title\":\"note\"}") + Finish("tool_calls");
        using var client = new AiClient(new AiClientTests.StubHandler(async (request, token) =>
        {
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.False(body.RootElement.TryGetProperty("tools", out _));
            return AiClientTests.EventResponse(stream);
        }));
        await Assert.ThrowsAsync<AiException>(() => AiClientTests.ReadAllAsync(client, AiClientTests.LocalSettings));
    }

    [Fact]
    public async Task StreamChatReplyAsync_InvalidSecondCall_RejectsWholeProposalBatch()
    {
        string stream = ToolEvent(0, "a", "create_note", "{\"title\":\"note\"}")
            + ToolEvent(1, "b", "run_command", "{\"command\":\"anything\"}") + Finish("tool_calls");
        await Assert.ThrowsAsync<AiException>(() => ReadProposalsAsync(stream));
    }

    [Fact]
    public async Task StreamChatReplyAsync_RepeatedOrChangedCallId_RejectsProtocol()
    {
        string first = ToolEvent(0, "a", "create_note", "{\"title\":\"note\"}");
        await Assert.ThrowsAsync<AiException>(() => ReadProposalsAsync(first + ToolEvent(1, "a", "create_note", "{\"title\":\"two\"}") + Finish("tool_calls")));
        await Assert.ThrowsAsync<AiException>(() => ReadProposalsAsync(first + ToolEvent(0, "b", null, "") + Finish("tool_calls")));
    }

    [Fact]
    public async Task StreamChatReplyAsync_TooManyOrOversizedCandidates_RejectsProtocol()
    {
        await Assert.ThrowsAsync<AiException>(() => ReadProposalsAsync(ToolEvent(8, "a", "create_note", "{\"title\":\"note\"}") + Finish("tool_calls")));
        await Assert.ThrowsAsync<AiException>(() => ReadProposalsAsync(ToolEvent(0, "a", "create_note", new string('x', 17000)) + Finish("tool_calls")));
    }

    internal static string ToolEvent(int index, string? id, string? name, string arguments) => "data: " + JsonSerializer.Serialize(new
    {
        choices = new[] { new { index = 0, delta = new { tool_calls = new[] { new { index, id, type = "function", function = new { name, arguments } } } } } }
    }) + "\n\n";

    internal static string Finish(string reason, bool hasDone = true) => "data: " + JsonSerializer.Serialize(new
    {
        choices = new[] { new { index = 0, delta = new { }, finish_reason = reason } }
    }) + "\n\n" + (hasDone ? "data: [DONE]\n\n" : "");

    private static async Task<IReadOnlyList<AiActionProposal>> ReadProposalsAsync(string stream)
    {
        IReadOnlyList<AiActionProposal> proposals = [];
        using var client = new AiClient(new AiClientTests.StubHandler((_, _) => Task.FromResult(AiClientTests.EventResponse(stream))));
        await foreach (string _ in client.StreamChatReplyAsync(AiClientTests.LocalSettings, [new AiMessage("user", "test")], value => proposals = value)) { }
        return proposals;
    }
}
