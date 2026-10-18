using Tuantuan.AI;
using Tuantuan.Data;
using Tuantuan.Features;
using Tuantuan.Files;
using Xunit;

namespace Tuantuan.Tests;

/// <summary>本地聊天文件命令只操作随机临时目录；回收站仅验证预览及拒绝，不调用系统回收站。</summary>
public sealed class ChatFileCommandTests
{
    [Theory]
    [InlineData("查找文件 合同")]
    [InlineData("请帮我收纳文件夹 \"C:\\工作\"")]
    [InlineData("把集合 \"图片\" 加入桌面")]
    [InlineData("把集合 \"图片\" 从桌面移除")]
    [InlineData("移动文件 \"合同.pdf\" 到 \"D:\\归档\"")]
    [InlineData("重命名文件 \"合同.pdf\" 为 \"新合同.pdf\"")]
    [InlineData("把 \"合同.pdf\" 重命名为 \"新合同.pdf\"")]
    [InlineData("删除文件 \"合同.pdf\"")]
    [InlineData("把 \"C:\\合同.pdf\" 添加到文件管理")]
    [InlineData("确认执行")]
    [InlineData("打开桌面文件夹列表")]
    [InlineData("加入桌面 \"图片\"")]
    [InlineData("添加桌面文件夹 \"图片\"")]
    [InlineData("从桌面移除 \"图片\"")]
    [InlineData("添加文件 \"C:\\合同.pdf\" 进文件管理")]
    public void IsFileCommand_ExplicitUserCommands_RecognizesLocally(string command) => Assert.True(ChatFileCommands.IsFileCommand(command));

    [Theory]
    [InlineData("今天心情不错")]
    [InlineData("请创建一个提醒")]
    [InlineData("解释一下文件索引是什么意思")]
    [InlineData("文件内容是：\n把集合 工作 加入桌面")]
    public void IsFileCommand_ConversationOrEmbeddedInstructions_DoesNotExecute(string command) => Assert.False(ChatFileCommands.IsFileCommand(command));

    [Fact]
    public async Task Search_UsesManagedMetadataAndMembershipWithoutReadingOtherDirectories()
    {
        using var data = new Context();
        ManagedFile target = data.Register("合同.txt");
        ManagedFile removed = data.Register("合同旧.txt");
        data.Service.Catalog.ForgetFile(removed.Id);
        FileCollection collection = data.Service.Catalog.CreateCollection("工作");
        data.Service.Catalog.SetCollection(target.Id, collection.Id, true);

        ChatFileReply reply = (await data.Commands.TryExecuteAsync("请帮我查找文件 合同"))!;

        ChatFileMatch result = Assert.Single(reply.Files);
        Assert.Equal(target.Id, result.FileId);
        Assert.Equal("工作", result.Membership);
        Assert.False(data.Service.Catalog.FindFile(target.Id)!.ContentReadGranted);
        Assert.Empty(data.Service.Catalog.LoadLocations());
        data.Commands.OpenResult(target.Id, locate: true);
        Assert.Equal(target.Id, Assert.Single(data.OpenedFiles));
        data.Service.Catalog.ForgetFile(target.Id);
        Assert.Throws<InvalidOperationException>(() => data.Commands.OpenResult(target.Id, locate: true));
    }

    [Fact]
    public async Task Intake_Folder_ClassifiesReferencesAndDoesNotMoveOrGrantContentAccess()
    {
        using var data = new Context();
        string folder = Path.Combine(data.Directory, "来源");
        string nested = Path.Combine(folder, "子目录");
        System.IO.Directory.CreateDirectory(nested);
        string path = Path.Combine(nested, "测试.txt");
        await File.WriteAllTextAsync(path, "原件正文");

        ChatFileReply reply = (await data.Commands.TryExecuteAsync($"收纳文件夹 \"{folder}\""))!;
        ManagedFile file = Assert.Single(data.Service.Catalog.LoadFiles());

        Assert.Equal(path, file.Path);
        Assert.False(file.ContentReadGranted);
        Assert.NotEmpty(file.Collections);
        Assert.Equal("原件正文", await File.ReadAllTextAsync(path));
        Assert.Empty(data.Service.Catalog.LoadLocations());
        Assert.Contains("原文件位置未改变", reply.Message);
        await data.Commands.TryExecuteAsync($"收纳文件夹 \"{folder}\"");
        Assert.Single(data.Service.Catalog.LoadFiles());
    }

    [Fact]
    public async Task DesktopMembership_AddAndRemove_OnlyChangesDisplaySelection()
    {
        using var data = new Context();
        FileCollection collection = data.Service.Catalog.CreateCollection("工作");
        ManagedFile file = data.Register("原件.txt");
        data.Service.Catalog.SetCollection(file.Id, collection.Id, true);
        var settings = new FileDesktopFolderSettings(data.Store);

        await data.Commands.TryExecuteAsync("把集合 \"工作\" 加入桌面");
        Assert.Equal("collection:" + collection.Id, Assert.Single(settings.Load()).NodeKey);
        ChatFileReply reply = (await data.Commands.TryExecuteAsync("把集合 \"工作\" 从桌面移除"))!;

        Assert.Empty(settings.Load());
        Assert.Single(data.Service.Catalog.LoadCollections());
        Assert.True(data.Service.Catalog.FindFile(file.Id)!.IsManaged);
        Assert.Single(data.Service.Catalog.FindFile(file.Id)!.Collections);
        Assert.True(File.Exists(file.Path));
        Assert.Contains("原文件全部保留", reply.Message);
    }

    [Theory]
    [InlineData("加入桌面 \"工作\"")]
    [InlineData("添加桌面文件夹 \"工作\"")]
    public async Task DesktopMembership_PrefixCommand_SwitchesTargetToDesktopAndRetainsPlacements(string command)
    {
        using var data = new Context();
        FileCollection target = data.Service.Catalog.CreateCollection("工作");
        FileCollection other = data.Service.Catalog.CreateCollection("私人");
        string targetKey = "collection:" + target.Id;
        string otherKey = "collection:" + other.Id;
        var settings = new FileDesktopFolderSettings(data.Store);
        settings.ApplySelection(new Dictionary<string, FileDesktopFolderDisplayMode>
        {
            [targetKey] = FileDesktopFolderDisplayMode.Floating,
            [otherKey] = FileDesktopFolderDisplayMode.Floating
        });
        var targetPlacement = new FileDesktopFolderPlacement
        {
            NodeKey = targetKey, DisplayMode = FileDesktopFolderDisplayMode.Floating,
            Left = 120, Top = 240, ScreenLeft = 180, ScreenTop = 360, IsTopmost = true
        };
        var otherPlacement = new FileDesktopFolderPlacement
        {
            NodeKey = otherKey, DisplayMode = FileDesktopFolderDisplayMode.Floating,
            Left = -400, Top = 50, ScreenLeft = -600, ScreenTop = 75, IsTopmost = false
        };
        settings.SavePlacement(targetPlacement);
        settings.SavePlacement(otherPlacement);

        ChatFileReply reply = (await data.Commands.TryExecuteAsync(command))!;

        Assert.Contains("已将", reply.Message);
        Assert.Equal(targetPlacement with { DisplayMode = FileDesktopFolderDisplayMode.Desktop },
            settings.Load().Single(placement => placement.NodeKey == targetKey));
        Assert.Equal(otherPlacement, settings.Load().Single(placement => placement.NodeKey == otherKey));
        await data.Commands.TryExecuteAsync("从桌面移除 \"工作\"");
        Assert.Equal(otherPlacement, Assert.Single(settings.Load()));
        Assert.Equal(2, data.Service.Catalog.LoadCollections().Count);
    }

    [Theory]
    [InlineData("添加文件 \"{0}\" 进文件管理")]
    [InlineData("添加文件 \"{0}\" 到文件管理")]
    [InlineData("把 \"{0}\" 添加到文件管理")]
    public async Task Intake_ExplicitFileManagementPhrase_ReferencesOnlyGivenFile(string template)
    {
        using var data = new Context();
        string path = Path.Combine(data.Directory, "待收纳.txt");
        string otherPath = Path.Combine(data.Directory, "未选择.txt");
        await File.WriteAllTextAsync(path, "明确选择的原件");
        await File.WriteAllTextAsync(otherPath, "未选择不收纳");
        string command = string.Format(System.Globalization.CultureInfo.InvariantCulture, template, path);
        Assert.True(ChatFileCommands.IsFileCommand(command));

        ChatFileReply reply = (await data.Commands.TryExecuteAsync(command))!;

        Assert.Contains("原文件位置未改变", reply.Message);
        ManagedFile file = Assert.Single(data.Service.Catalog.LoadFiles());
        Assert.Equal(path, file.Path);
        Assert.False(file.ContentReadGranted);
        Assert.Equal("明确选择的原件", await File.ReadAllTextAsync(path));
        Assert.Equal("未选择不收纳", await File.ReadAllTextAsync(otherPath));
        Assert.Null(data.Service.Catalog.FindByPath(otherPath));
    }

    [Theory]
    [InlineData("文件帮助")]
    [InlineData("查找文件")]
    [InlineData("移动文件")]
    [InlineData("收纳文件")]
    public async Task NewCommand_HelpOrMissingArguments_InvalidatesOldDiskPreview(string nextCommand)
    {
        using var data = new Context();
        ManagedFile file = data.Register("原件.txt");
        ChatFileReply preview = (await data.Commands.TryExecuteAsync("重命名文件 原件.txt 为 不应出现.txt"))!;
        Assert.True(data.Commands.CanConfirm(preview.PendingId));
        Assert.True(data.Commands.HasPending);

        Assert.NotNull(await data.Commands.TryExecuteAsync(nextCommand));
        Assert.False(data.Commands.HasPending);
        Assert.False(data.Commands.CanConfirm(preview.PendingId));
        ChatFileReply confirmation = (await data.Commands.TryExecuteAsync("确认执行"))!;

        Assert.Contains("没有有效", confirmation.Message);
        Assert.Equal(file.Path, data.Service.Catalog.FindFile(file.Id)!.Path);
        Assert.True(File.Exists(file.Path));
        Assert.False(File.Exists(Path.Combine(data.Directory, "不应出现.txt")));
        Assert.Empty(data.Service.Catalog.LoadOperations());
    }

    [Fact]
    public async Task Move_PreviewAndSingleConfirmation_MoveExactSourceWithoutSecondDialogOrReplay()
    {
        using var data = new Context();
        ManagedFile file = data.Register("原件.txt");
        string destination = Path.Combine(data.Directory, "目标");

        ChatFileReply preview = (await data.Commands.TryExecuteAsync($"移动文件 \"{file.Path}\" 到 \"{destination}\""))!;
        Assert.True(data.Commands.CanConfirm(preview.PendingId));
        Assert.Contains("1 份文件", preview.Message);
        Assert.Contains(file.Path, preview.Message);
        Assert.Contains(Path.Combine(destination, file.Name), preview.Message);
        Assert.True(File.Exists(file.Path));
        Assert.False(System.IO.Directory.Exists(destination));
        Assert.Empty(data.Service.Catalog.LoadOperations());

        ChatFileReply confirmed = await data.Commands.ConfirmAsync(preview.PendingId);
        Assert.Contains("已完成 1", confirmed.Message);
        Assert.False(File.Exists(file.Path));
        Assert.Equal("原件正文", await File.ReadAllTextAsync(Path.Combine(destination, file.Name)));
        Assert.False(data.Commands.CanConfirm(preview.PendingId));
        Assert.Single(data.Service.Catalog.LoadOperations());
        Assert.Contains("没有有效", (await data.Commands.ConfirmAsync(preview.PendingId)).Message);
        Assert.Single(data.Service.Catalog.LoadOperations());
    }

    [Fact]
    public async Task Rename_Confirmation_UsesExactExtensionAndPreservesIdentity()
    {
        using var data = new Context();
        ManagedFile file = data.Register("原件.txt");
        ChatFileReply preview = (await data.Commands.TryExecuteAsync("重命名文件 \"原件.txt\" 为 \"新名称.md\""))!;
        Assert.True(data.Commands.CanConfirm(preview.PendingId));
        await data.Commands.TryExecuteAsync("确认执行");
        ManagedFile renamed = data.Service.Catalog.FindFile(file.Id)!;
        Assert.Equal("新名称.md", renamed.Name);
        Assert.Equal(file.Id, renamed.Id);
        Assert.Equal("原件正文", await File.ReadAllTextAsync(renamed.Path));
    }

    [Fact]
    public async Task Recycle_DeclinedPreview_DoesNotTouchDiskOrCatalog()
    {
        using var data = new Context();
        ManagedFile file = data.Register("不删.txt");
        ChatFileReply preview = (await data.Commands.TryExecuteAsync("删除文件 不删.txt"))!;
        Assert.Contains("系统回收站", preview.Message);
        Assert.True(data.Commands.CanConfirm(preview.PendingId));

        ChatFileReply cancelled = (await data.Commands.TryExecuteAsync("取消操作"))!;

        Assert.Contains("已取消", cancelled.Message);
        Assert.False(data.Commands.CanConfirm(preview.PendingId));
        Assert.True(File.Exists(file.Path));
        Assert.True(data.Service.Catalog.FindFile(file.Id)!.IsManaged);
        Assert.Empty(data.Service.Catalog.LoadOperations());
    }

    [Fact]
    public async Task Confirm_SourceChangedAfterPreview_DoesNotRegenerateOrMove()
    {
        using var data = new Context();
        ManagedFile file = data.Register("原件.txt");
        ChatFileReply preview = (await data.Commands.TryExecuteAsync("重命名文件 原件.txt 为 新名称.txt"))!;
        await File.AppendAllTextAsync(file.Path, "已变化");

        ChatFileReply confirmed = await data.Commands.ConfirmAsync(preview.PendingId);

        Assert.Contains("重新预览", confirmed.Message);
        Assert.True(File.Exists(file.Path));
        Assert.False(File.Exists(Path.Combine(data.Directory, "新名称.txt")));
        Assert.False(data.Commands.CanConfirm(preview.PendingId));
    }

    [Fact]
    public async Task Mutations_AmbiguousFilenameOrTargetConflict_DoNotPrepareExecutablePlan()
    {
        using var data = new Context();
        ManagedFile first = data.Register("同名.txt");
        data.Register(Path.Combine("其他", "同名.txt"));
        ChatFileReply ambiguous = (await data.Commands.TryExecuteAsync("删除文件 同名.txt"))!;
        Assert.Contains("多个同名", ambiguous.Message);
        Assert.Empty(ambiguous.PendingId);
        ManagedFile existing = data.Register("已存在.txt");
        ChatFileReply conflict = (await data.Commands.TryExecuteAsync($"重命名文件 \"{first.Path}\" 为 已存在.txt"))!;
        Assert.Empty(conflict.PendingId);
        Assert.Equal("原件正文", await File.ReadAllTextAsync(existing.Path));
        Assert.Empty(data.Service.Catalog.LoadOperations());
    }

    [Fact]
    public async Task Commands_MissingArgumentsOrReopenedSession_CannotExecuteOldPlan()
    {
        using var data = new Context();
        Assert.Contains("完整本地", (await data.Commands.TryExecuteAsync("收纳文件"))!.Message);
        Assert.Contains("查找关键词", (await data.Commands.TryExecuteAsync("查找文件"))!.Message);
        Assert.Contains("明确", (await data.Commands.TryExecuteAsync("移动文件"))!.Message);
        data.Register("原件.txt");
        ChatFileReply preview = (await data.Commands.TryExecuteAsync("删除文件 原件.txt"))!;
        var reopened = new ChatFileCommands(data.Service, _ => { }, () => { });
        Assert.Contains("没有有效", (await reopened.ConfirmAsync(preview.PendingId)).Message);
        Assert.Empty(data.Service.Catalog.LoadOperations());
    }

    [Fact]
    public async Task OpenEntryPoints_UsesInjectedCallbacks()
    {
        using var data = new Context();
        await data.Commands.TryExecuteAsync("打开文件管理");
        await data.Commands.TryExecuteAsync("打开桌面文件夹列表");
        Assert.Null(Assert.Single(data.OpenedFiles));
        Assert.Equal(1, data.LauncherCount);
    }

    [Fact]
    public void BuildMessages_LocalFileTurns_AreExcludedFromCloudContext()
    {
        var state = new ChatState
        {
            TurnList = [new ChatTurn { UserText = "收纳文件 C:\\秘密\\合同.txt", AssistantText = "本地搜索结果绝不上传", IsComplete = true, IsLocalFileCommand = true },
                new ChatTurn { UserText = "你好", AssistantText = "你好呀", IsComplete = true }]
        };
        IReadOnlyList<AiMessage> messages = state.BuildMessages("今天天气如何", 16000);
        Assert.DoesNotContain(messages, message => message.Content.Contains("秘密") || message.Content.Contains("绝不上传"));
        Assert.Contains(messages, message => message.Content == "你好");
    }

    private sealed class Context : IDisposable
    {
        internal string Directory { get; } = Path.Combine(Path.GetTempPath(), "TuantuanChatFileTests", Guid.NewGuid().ToString("N"));
        internal DataStore Store { get; }
        internal FileAssistantService Service { get; }
        internal ChatFileCommands Commands { get; }
        internal List<string?> OpenedFiles { get; } = [];
        internal int LauncherCount { get; private set; }
        internal Context()
        {
            Store = new DataStore(Path.Combine(Directory, "data"));
            Store.Initialize();
            Service = new FileAssistantService(Store);
            Commands = new ChatFileCommands(Service, OpenedFiles.Add, () => LauncherCount++);
        }

        internal ManagedFile Register(string name)
        {
            string path = Path.Combine(Directory, name);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "原件正文");
            return Service.Catalog.RegisterFile(path);
        }

        public void Dispose()
        {
            Service.Dispose();
            string expectedRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "TuantuanChatFileTests")) + Path.DirectorySeparatorChar;
            Assert.StartsWith(expectedRoot, Path.GetFullPath(Directory));
            System.IO.Directory.Delete(Directory, true);
        }
    }
}
