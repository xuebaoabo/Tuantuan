using Tuantuan.AI;

namespace Tuantuan.Data;

/// <summary>与业务记录一起提交的创建收据；候选重放始终返回此记录，不重建目标。</summary>
internal sealed record AiActionReceipt
{
    public string ProposalId { get; init; } = "";
    public AiActionKind Kind { get; init; }
    public string RecordId { get; init; } = "";
    public DateTimeOffset CreatedUtc { get; init; }
}
