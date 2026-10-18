using Tuantuan.Files;
using Tuantuan.Files.Views;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>仅检查内存显示模型，集合身份和原始文件路径始终保持不变。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class FileMembershipLabelsTests
{
    [Fact]
    public void CreateLabels_FolderBranchWithVirtualParent_ShowsLeafAndKeepsFullTooltip()
    {
        var root = new FileCollection { Id = "root", Name = "工作文档" };
        var leaf = new FileCollection { Id = "leaf", Name = "工作文档 / 设备协议 / 印尼" };
        var file = new ManagedFile { Path = @"C:\sample\协议.pdf", Collections = [root, leaf] };
        FileCollectionTreeNode[] tree =
        [
            Node(root, "工作文档", new FileCollectionTreeNode
            {
                Key = "folder-group:protocols", Name = "设备协议",
                Children = [Node(leaf, "印尼")]
            })
        ];

        FileMembershipLabel label = Assert.Single(FileMembershipLabels.CreateLabels(file, tree));

        Assert.Equal("印尼", label.Name);
        Assert.Equal("工作文档 / 设备协议 / 印尼", label.Tooltip);
        Assert.Equal([root, leaf], file.Collections);
        Assert.Equal(@"C:\sample\协议.pdf", file.Path);
    }

    [Fact]
    public void CreateLabels_SameLeafNameInSeparateBranches_KeepsBothAndTheirPaths()
    {
        var firstRoot = new FileCollection { Id = "project-a", Name = "项目 A" };
        var secondRoot = new FileCollection { Id = "project-b", Name = "项目 B" };
        var firstLeaf = new FileCollection { Id = "first-protocol", Name = "项目 A / 协议" };
        var secondLeaf = new FileCollection { Id = "second-protocol", Name = "项目 B / 协议" };
        var file = new ManagedFile { Collections = [firstRoot, firstLeaf, secondRoot, secondLeaf] };

        IReadOnlyList<FileMembershipLabel> labels = FileMembershipLabels.CreateLabels(file,
            [Node(firstRoot, "项目 A", Node(firstLeaf, "协议")), Node(secondRoot, "项目 B", Node(secondLeaf, "协议"))]);

        Assert.Equal(["协议", "协议"], labels.Select(label => label.Name));
        Assert.Equal(["项目 A / 协议", "项目 B / 协议"], labels.Select(label => label.Tooltip));
    }

    [Fact]
    public void CreateLabels_ManualSlashNamesAndUnrelatedTags_PreservesNamesWithoutInventingHierarchy()
    {
        var root = new FileCollection { Id = "project", Name = "项目" };
        var manual = new FileCollection { Id = "manual", Name = "项目 / 手工分类" };
        var unknown = new FileCollection { Id = "new", Name = "签字 / 待处理" };
        var file = new ManagedFile
        {
            Collections = [root, manual, unknown],
            Tags = [new FileTag { Name = "合同" }, new FileTag { Name = "本月" }]
        };

        IReadOnlyList<FileMembershipLabel> labels = FileMembershipLabels.CreateLabels(file, [Node(root, root.Name), Node(manual, manual.Name)]);

        Assert.Equal(["项目", "项目 / 手工分类", "签字 / 待处理", "#合同", "#本月"], labels.Select(label => label.Name));
        Assert.Equal("项目 / 手工分类", labels[1].Tooltip);
        Assert.Equal("签字 / 待处理", labels[2].Tooltip);
    }

    [Fact]
    public void CreateLabels_OnlyAncestorMembership_DoesNotInventMembershipInDescendant()
    {
        var parent = new FileCollection { Id = "parent", Name = "原存储名称" };
        var child = new FileCollection { Id = "child", Name = "原存储名称 / 子级" };
        var file = new ManagedFile { Collections = [parent] };

        FileMembershipLabel label = Assert.Single(FileMembershipLabels.CreateLabels(file, [Node(parent, "客户交付", Node(child, "子级"))]));

        Assert.Equal("客户交付", label.Name);
        Assert.Equal("客户交付", label.Tooltip);
    }

    [Fact]
    public void CreateLabels_UncategorizedFile_KeepsPlaceholderAndTags()
    {
        var file = new ManagedFile { Tags = [new FileTag { Name = "待确认" }] };

        IReadOnlyList<FileMembershipLabel> labels = FileMembershipLabels.CreateLabels(file, []);

        Assert.Equal(["未归类", "#待确认"], labels.Select(label => label.Name));
    }

    private static FileCollectionTreeNode Node(FileCollection collection, string name, params FileCollectionTreeNode[] children) => new()
    {
        Key = "collection:" + collection.Id,
        Name = name,
        Collection = collection,
        Children = children
    };
}
