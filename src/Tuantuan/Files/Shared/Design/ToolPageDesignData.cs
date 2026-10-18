using System.Windows.Controls;

namespace Tuantuan.Files.ToolPages;

/// <summary>仅供 XAML 设计器使用的内存样本，不访问用户文件、服务或数据库。</summary>
internal static class ToolPageDesignData
{
    internal static RuleCard CreateRuleCard()
    {
        var card = new RuleCard();
        card.RuleTitle.Text = "自动整理报销资料";
        card.HitCount.Text = "命中 12 份";
        card.SourceValue.Text = "D:\\下载";
        card.ConditionValue.Text = "名称包含「报销」";
        card.TargetValue.Text = "加入「待报销」";
        card.ActionButtons.Children.Add(new Button { Content = "预览命中" });
        return card;
    }

    internal static LocationCard CreateLocationCard()
    {
        var card = new LocationCard();
        card.LocationTitle.Text = "工作文档";
        card.LocationPath.Text = "D:\\工作文档";
        card.IndexedValue.Text = "28 个文件";
        card.PermissionValue.Text = "允许手动整理";
        card.ScopeValue.Text = "包含子文件夹";
        card.StatusValue.Text = "目录索引已就绪";
        return card;
    }

    internal static HistoryRecordCard CreateHistoryRecord()
    {
        var card = new HistoryRecordCard();
        card.ActionValue.Text = "移动";
        card.TimeValue.Text = "2026-10-16  10:30:00";
        card.SourceValue.Text = "D:\\下载\\设备协议.pdf";
        card.TargetValue.Text = "→ D:\\工作文档\\设备协议.pdf";
        card.MessageValue.Text = "文件已移动，原有事项关联保留。";
        card.ActionButtons.Children.Add(new Button { Content = "核对并撤回" });
        return card;
    }

    internal static DuplicateGroupCard CreateDuplicateGroup()
    {
        var card = new DuplicateGroupCard();
        card.HashValue.Text = "SHA-256 0adf82176c…";
        card.CountValue.Text = "2 份内容一致";
        card.SizeValue.Text = "每份 3.20 MB";
        for (int index = 0; index < 2; index++)
        {
            var row = new DuplicateMemberRow();
            row.FileName.Text = "十月报销发票.pdf";
            row.FilePath.Text = index == 0 ? "D:\\工作文档\\十月报销发票.pdf" : "D:\\下载\\十月报销发票.pdf";
            row.FileDetails.Text = "工作文档 · 2026-10-16 10:30 · 1 个关联事项";
            row.RecommendationReason.Text = "建议保留有关联事项的副本";
            row.UpdateSelection(index > 0);
            card.MemberRows.Children.Add(row);
        }
        return card;
    }
}
