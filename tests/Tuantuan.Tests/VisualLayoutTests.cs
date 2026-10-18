using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tuantuan.Data;
using Tuantuan.AI;
using Tuantuan.Desktop;
using Tuantuan.Features;
using Tuantuan.Pet;
using Xunit;
using TactileUI.Wpf;

namespace Tuantuan.Tests;

/// <summary>离屏布局证据；不 Show 窗口、不发送输入，也不代替真实 Windows 验收。</summary>
[Collection("Hidden WPF draft lifecycle")]
public sealed class VisualLayoutTests(HiddenWpfHost host)
{
    [Fact]
    public void ReminderStatus_SeparatesOccurrenceProgressFromPlanEnabledState()
    {
        DateTimeOffset now = new(2030, 6, 10, 8, 0, 0, TimeSpan.Zero);
        var once = new Reminder { Id = "once", Title = "状态测试", Repeat = RepeatKind.Once, IsEnabled = false, NextDueUtc = null };
        var occurrence = new ReminderOccurrence { Id = "occurrence", ReminderId = once.Id, Title = once.Title, ScheduledUtc = now.AddMinutes(-1) };
        Assert.Equal("待确认 · 一次", RemindersWindow.DescribeReminderStatus(once, occurrence, now));

        DateTimeOffset snoozedUntil = now.AddMinutes(10);
        ReminderOccurrence snoozed = occurrence with { SnoozedUntilUtc = snoozedUntil };
        Assert.Equal($"稍后至 {snoozedUntil.ToLocalTime():MM.dd HH:mm} · 一次", RemindersWindow.DescribeReminderStatus(once, snoozed, now));
        Assert.Equal("待确认 · 一次", RemindersWindow.DescribeReminderStatus(once, snoozed, snoozedUntil));
        Assert.Equal("已确认 · 一次", RemindersWindow.DescribeReminderStatus(once, snoozed with { AcknowledgedUtc = now }, now));
        Assert.Equal("已暂停 · 一次", RemindersWindow.DescribeReminderStatus(once, null, now));

        DateTimeOffset nextDue = now.AddDays(1);
        Reminder repeating = once with { Repeat = RepeatKind.Daily, IsEnabled = true, NextDueUtc = nextDue };
        string repeatingStatus = RemindersWindow.DescribeReminderStatus(repeating, occurrence, now);
        Assert.Contains(nextDue.ToLocalTime().ToString("MM.dd HH:mm"), repeatingStatus);
        Assert.Contains("每天", repeatingStatus);
        Assert.Contains("待确认", repeatingStatus);
        Assert.DoesNotContain("已暂停", repeatingStatus);
    }

    [Fact]
    public void ReminderList_OnceSnoozedThenAcknowledged_ShowsOccurrenceStateWithoutDisabledPlanSwitch()
    {
        string isolatedDirectory = Path.Combine(Path.GetTempPath(), "TuantuanReminderLayoutTests", Guid.NewGuid().ToString("N"));
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(isolatedDirectory);
                store.Initialize();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                var reminder = new Reminder { Title = "隔离列表测试 · 稍后再确认", DueUtc = now.AddMinutes(-1), Repeat = RepeatKind.Once };
                store.SaveReminder(reminder);
                ReminderOccurrence occurrence = Assert.Single(store.CheckDue(now));
                Assert.False(Assert.Single(store.LoadReminders()).IsEnabled);
                store.Snooze(occurrence.Id, now.AddMinutes(10));

                var snoozedWindow = new RemindersWindow(store);
                try
                {
                    DependencyObject[] controls = Descendants(snoozedWindow).ToArray();
                    Assert.Contains(controls.OfType<TextBlock>(), text => text.Text.Contains("稍后至", StringComparison.Ordinal));
                    Assert.DoesNotContain(controls.OfType<TextBlock>(), text => text.Text.Contains("已暂停", StringComparison.Ordinal));
                    Assert.Single(controls.OfType<Button>(), button => Equals(button.Content, "查看"));
                    Assert.DoesNotContain(controls.OfType<CheckBox>(), check => System.Windows.Automation.AutomationProperties.GetName(check) == $"启用提醒：{reminder.Title}");
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(snoozedWindow).Handle);
                    Assert.False(snoozedWindow.IsVisible);
                }
                finally { snoozedWindow.Close(); }

                store.Acknowledge(occurrence.Id, now.AddMinutes(1));
                var acknowledgedWindow = new RemindersWindow(store);
                try
                {
                    DependencyObject[] controls = Descendants(acknowledgedWindow).ToArray();
                    Assert.Contains(controls.OfType<TextBlock>(), text => text.Text == "已确认 · 一次");
                    Assert.DoesNotContain(controls.OfType<TextBlock>(), text => text.Text.Contains("已暂停", StringComparison.Ordinal));
                    Assert.DoesNotContain(controls.OfType<Button>(), button => Equals(button.Content, "查看"));
                    Assert.Single(controls.OfType<Button>(), button => Equals(button.Content, "编辑"));
                    Assert.DoesNotContain(controls.OfType<CheckBox>(), check => System.Windows.Automation.AutomationProperties.GetName(check) == $"启用提醒：{reminder.Title}");
                    Assert.Equal(IntPtr.Zero, new WindowInteropHelper(acknowledgedWindow).Handle);
                    Assert.False(acknowledgedWindow.IsVisible);
                }
                finally { acknowledgedWindow.Close(); }
            });
        }
        finally
        {
            if (Directory.Exists(isolatedDirectory)) Directory.Delete(isolatedDirectory, true);
        }
    }

    [Theory]
    [InlineData(1.0, 0, 0)]
    [InlineData(1.25, -1920, 0)]
    [InlineData(1.5, 0, -1440)]
    [InlineData(2.0, -2560, -1440)]
    public void ContextMenuPlacement_AtDesktopEdges_StaysBesidePetInsideWorkArea(double scale, int workLeft, int workTop)
    {
        var work = new DesktopInterop.PixelRect(workLeft, workTop, workLeft + 1920, workTop + 1040);
        int petSize = (int)(140 * scale);
        var menuSize = new Size(164 * scale, 284 * scale);
        int gap = (int)Math.Ceiling(10 * scale);
        foreach ((int x, int y) in new[]
        {
            (work.Left, work.Top), (work.Left, work.Bottom - petSize),
            (work.Right - petSize, work.Top), (work.Right - petSize, work.Bottom - petSize),
            (work.Left + 700, work.Top + 320)
        })
        {
            var pet = new DesktopInterop.PixelRect(x, y, x + petSize, y + petSize);
            (int menuX, int menuY) = PetWindow.CalculateContextMenuPlacement(pet, menuSize, work, gap, gap)!.Value;
            var menu = new Rect(menuX, menuY, Math.Ceiling(menuSize.Width), Math.Ceiling(menuSize.Height));
            Assert.True(new Rect(work.Left, work.Top, work.Width, work.Height).Contains(menu));
            Assert.False(menu.IntersectsWith(new Rect(pet.Left, pet.Top, pet.Width, pet.Height)), "右键菜单不能遮住角色。");
            if (pet.Right + gap + menu.Width <= work.Right) Assert.Equal(pet.Right + gap, menuX);
            else Assert.Equal(pet.Left - gap - menu.Width, menuX);
            Assert.Equal(Math.Clamp(pet.Bottom - (int)menu.Height, work.Top, work.Bottom - (int)menu.Height), menuY);
        }
    }

    [Theory]
    [InlineData(380, 90)]
    [InlineData(20, 170)]
    public void ContextMenuPlacement_NoHorizontalRoom_UsesAboveOrBelowWithoutCoveringPet(int petTop, int expectedTop)
    {
        var work = new DesktopInterop.PixelRect(-300, 0, 0, 720);
        var pet = new DesktopInterop.PixelRect(-220, petTop, -80, petTop + 140);
        (int menuX, int menuY) = PetWindow.CalculateContextMenuPlacement(pet, new Size(164, 280), work, 10, 10)!.Value;
        Assert.Equal(-232, menuX);
        Assert.Equal(expectedTop, menuY);
        Assert.False(new Rect(menuX, menuY, 164, 280).IntersectsWith(new Rect(pet.Left, pet.Top, pet.Width, pet.Height)));
    }

    [Fact]
    public void ContextMenuPlacement_InsufficientSpace_DoesNotReturnOverlappingPosition()
    {
        var work = new DesktopInterop.PixelRect(-300, -300, 0, 0);
        var pet = new DesktopInterop.PixelRect(-220, -220, -80, -80);
        Assert.Null(PetWindow.CalculateContextMenuPlacement(pet, new Size(164, 280), work, 10, 10));
    }

    [Theory]
    [InlineData(80)]
    [InlineData(140)]
    [InlineData(200)]
    public void RadialMenu_UsesOriginalPetAnchor_AndKeepsEveryEntryOutsidePet(double petSize)
    {
        host.Run(() =>
        {
            var pet = new Window { Width = petSize, Height = petSize };
            var radial = new RadialMenuWindow(pet, _ => { });
            try
            {
                Canvas canvas = Assert.IsType<Canvas>(radial.Content);
                var petArea = new Rect(radial.PetAnchor.X - petSize / 2, radial.PetAnchor.Y - petSize / 2, petSize, petSize);
                Assert.Equal(6, canvas.Children.Count);
                Assert.DoesNotContain(canvas.Children.Cast<UIElement>(), element => element is Image);
                var entryAreaList = new List<Rect>();
                foreach (Button entry in canvas.Children)
                {
                    entry.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    entry.Arrange(new Rect(new Point(), entry.DesiredSize));
                    var entryArea = new Rect(Canvas.GetLeft(entry), Canvas.GetTop(entry), entry.DesiredSize.Width, entry.DesiredSize.Height);
                    Assert.False(entryArea.IntersectsWith(petArea), "入口或标签遮挡了原桌宠。");
                    Assert.All(entryAreaList, previous => Assert.False(previous.IntersectsWith(entryArea), "轮盘入口互相重叠。"));
                    entryAreaList.Add(entryArea);
                    Assert.True(entryArea.Left >= 0 && entryArea.Top >= 0 && entryArea.Right <= radial.Width && entryArea.Bottom <= radial.Height);
                    StackPanel buttonContent = Assert.IsType<StackPanel>(entry.Content);
                    Assert.Single(buttonContent.Children.OfType<System.Windows.Shapes.Path>());
                    TextBlock label = Assert.Single(buttonContent.Children.OfType<TextBlock>());
                    Assert.Equal(System.Windows.Automation.AutomationProperties.GetName(entry), label.Text);
                    Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(label.Background).Color);
                    Rect labelBounds = label.TransformToAncestor(entry).TransformBounds(new Rect(label.RenderSize));
                    double radius = entry.ActualWidth / 2;
                    foreach (Point corner in new[] { labelBounds.TopLeft, labelBounds.TopRight, labelBounds.BottomLeft, labelBounds.BottomRight })
                        Assert.True((corner - new Point(radius, radius)).Length < radius - 1, "文字必须位于同一个圆形按钮内。");
                }
                Assert.True(Canvas.GetTop((UIElement)canvas.Children[0]) < petArea.Top);
                Assert.True(Canvas.GetLeft((UIElement)canvas.Children[1]) < petArea.Left);
                Assert.True(Canvas.GetLeft((UIElement)canvas.Children[2]) > petArea.Right);
                Assert.True(Canvas.GetTop((UIElement)canvas.Children[5]) > petArea.Bottom);
            }
            finally { radial.CloseMenu(); pet.Close(); }
        });
    }

    [Theory]
    [InlineData(1.0, 0, 0)]
    [InlineData(1.5, 0, 0)]
    [InlineData(2.0, -1920, -1080)]
    public void RadialPlacement_AtScreenEdges_MovesPetAndMenuTogether(double scale, int workLeft, int workTop)
    {
        var work = new DesktopInterop.PixelRect(workLeft, workTop, workLeft + 1920, workTop + 1040);
        int petSize = (int)(140 * scale);
        int menuWidth = (int)(304 * scale);
        int menuHeight = (int)(311 * scale);
        var anchor = new Point(152 * scale, 168 * scale);
        foreach ((int x, int y) in new[] { (work.Left, work.Top), (work.Right - petSize, work.Bottom - petSize), (work.Left + 800, work.Top + 400) })
        {
            var pet = new DesktopInterop.PixelRect(x, y, x + petSize, y + petSize);
            (int menuX, int menuY, int petX, int petY) = RadialMenuWindow.CalculatePlacement(pet, menuWidth, menuHeight, anchor, work);
            Assert.InRange(menuX, work.Left, work.Right - menuWidth);
            Assert.InRange(menuY, work.Top, work.Bottom - menuHeight);
            Assert.InRange(Math.Abs(menuX + anchor.X - (petX + petSize / 2.0)), 0, 0.5);
            Assert.InRange(Math.Abs(menuY + anchor.Y - (petY + petSize / 2.0)), 0, 0.5);
        }
    }

    [Fact]
    public void CardContents_OffscreenLayout_StayWithinAllocatedSpaceWithoutOpeningWindows()
    {
        string workspace = FindWorkspaceRoot();
        string outputDirectory = Path.Combine(workspace, "docs", "visual", "offscreen");
        string isolatedDirectory = Path.Combine(Path.GetTempPath(), "TuantuanLayoutTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outputDirectory);
        var report = new StringBuilder("离屏 WPF 布局检查\n\n");
        report.AppendLine("这是 RenderTargetBitmap 输出，不是真实桌面截图、输入测试或用户验收。测试从未调用 Show，未创建顶层窗口句柄，未发送键鼠输入。");
        report.AppendLine("数据：随机临时数据库，仅含标注为“离屏样例”的测试文字；不读取用户资料，结束后删除测试库。");
        report.AppendLine("100% 表示 96 DPI 离屏像素输出，不证明真实显示器 DPI 行为。卡片构造时读取正式角色 PNG，角色及正文参与布局；没有触发 Loaded、显示窗口或桌面输入。");
        report.AppendLine("轮盘离屏图只有六个入口；中央预留给实际桌宠窗口，不绘制第二只仓鼠。组合效果以真实桌面截图为准。");
        report.AppendLine();
        try
        {
            host.Run(() =>
            {
                var store = new DataStore(isolatedDirectory);
                store.Initialize();
                store.SaveNote(new Note { Title = "离屏样例 · 今天的小想法", Body = "仅用于验证中文、留白与文本截断，不是用户资料。", IsPinned = true });
                store.SaveNote(new Note { Title = "离屏样例 · 这是一条用于检查较长标题的备忘", Body = "正文保持为真实控件。" });
                store.SaveNote(new Note { Title = "离屏样例 · 旅行计划", Body = "去海边走走，带上相机。" });
                store.SaveNote(new Note { Title = "离屏样例 · 购物清单", Body = "牛奶、鸡蛋、水果。" });
                store.SaveTodo(new TodoItem { Title = "离屏样例 · 整理桌面", DueDate = new DateOnly(2026, 10, 7), Priority = 1 });
                store.SaveTodo(new TodoItem { Title = "离屏样例 · 试试一条较长的待办标题是否自然换行", Priority = 0 });
                store.SaveTodo(new TodoItem { Title = "离屏样例 · 完成参考校对", IsCompleted = true });
                store.SaveTodo(new TodoItem { Title = "离屏样例 · 买牛奶和鸡蛋", DueDate = new DateOnly(2026, 10, 8) });
                store.SaveReminder(new Reminder { Title = "离屏样例 · 休息一下", DueUtc = new DateTimeOffset(2036, 1, 1, 9, 0, 0, TimeSpan.Zero) });
                store.SaveReminder(new Reminder { Title = "离屏样例 · 提交报告", DueUtc = new DateTimeOffset(2036, 1, 2, 2, 0, 0, TimeSpan.Zero) });
                store.SaveReminder(new Reminder { Title = "离屏样例 · 每天喝水", DueUtc = new DateTimeOffset(2036, 1, 2, 6, 0, 0, TimeSpan.Zero), Repeat = RepeatKind.Daily, LocalTime = new TimeOnly(14, 0) });

                var windowList = new List<Window>();
                try
                {
                    NotesWindow notes = new(store);
                    TodosWindow todos = new(store);
                    RemindersWindow reminders = new(store);
                    using var aiClient = new AiClient();
                    store.SetSetting("ai.chat.cloud", new ChatState
                    {
                        Draft = "这里可以继续输入问题",
                        TurnList = [new ChatTurn
                        {
                            UserText = "这是一条离屏布局样例，不会发送网络请求。",
                            AssistantText = "已添加 1 条事项。（离屏样例）", IsComplete = true,
                            ActionList = [new AiActionProposal
                            {
                                Kind = AiActionKind.Todo, Title = "离屏样例 · 整理工作资料",
                                Status = AiActionStatus.Created, RecordStatus = "未完成 · 2036-01-02 到期（离屏样例）"
                            }]
                        }]
                    });
                    store.SetSetting("ai.translation", new TranslationState { SourceText = "Layout sample only.\nNo network request.", TranslatedText = "仅用于布局的样例。\n没有发送网络请求。", Status = "翻译完成" });
                    ChatWindow chat = new(store, aiClient, () => { });
                    TranslationWindow translation = new(store, aiClient, () => { });
                    AiSettingsWindow aiSettings = new(store, aiClient);
                    SpeechSettingsWindow speechSettings = new(store, () =>
                        [new WindowsSpeechVoice("layout.zh-CN", "离屏样例 · 中文音色", "zh-CN")]);
                    using var settingsSpeech = new SpeechService(
                        (_, _, _) => throw new InvalidOperationException("离屏检查不得合成语音。"),
                        () => throw new InvalidOperationException("离屏检查不得播放语音。"));
                    SettingsWindow CreateSettingsWindow() => new(store, () => new AppSettings(),
                        _ => throw new InvalidOperationException("离屏检查不得保存系统设置。"),
                        _ => throw new InvalidOperationException("离屏检查不得发声。"),
                        _ => throw new InvalidOperationException("离屏检查不得播放动作。"), ["idle", "happy"],
                        _ => throw new InvalidOperationException("离屏检查不得恢复数据。"), ["heart"],
                        _ => throw new InvalidOperationException("离屏检查不得播放符号。"),
                        aiClient, settingsSpeech, () => [new WindowsSpeechVoice("layout.zh-CN", "离屏样例 · 中文音色", "zh-CN")]);
                    SettingsWindow generalSettings = CreateSettingsWindow();
                    var anchor = new Window { Width = 140, Height = 140 };
                    RadialMenuWindow radial = new(anchor, _ => throw new InvalidOperationException("离屏检查不得打开功能窗口。"));
                    windowList.AddRange([notes, todos, reminders, chat, translation, aiSettings, speechSettings, generalSettings, anchor, radial]);
                    RenderWindowContent(notes, "01-notes-sample.png", outputDirectory, report);
                    RenderWindowContent(todos, "02-todos-sample.png", outputDirectory, report);
                    RenderWindowContent(reminders, "03-reminders-sample.png", outputDirectory, report);
                    RenderWindowContent(chat, "04-chat.png", outputDirectory, report);
                    RenderWindowContent(translation, "05-translation.png", outputDirectory, report);
                    RenderWindowContent(aiSettings, "09-ai-settings.png", outputDirectory, report);
                    typeof(CardWindow).GetMethod("ShowSuccess", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(aiSettings, ["连接成功，保存后生效", true]);
                    RenderWindowContent(aiSettings, "31-ai-settings-success.png", outputDirectory, report);
                    aiSettings.Width = 320;
                    aiSettings.Height = 400;
                    RenderWindowContent(aiSettings, "32-ai-settings-success-minimum.png", outputDirectory, report);
                    RenderWindowContent(speechSettings, "15-speech-settings.png", outputDirectory, report);
                    speechSettings.Width = speechSettings.MinWidth;
                    speechSettings.Height = speechSettings.MinHeight;
                    RenderWindowContent(speechSettings, "16-speech-settings-minimum.png", outputDirectory, report);
                    TabControl settingsTabs = Assert.Single(Descendants(generalSettings).OfType<TabControl>());
                    foreach ((int tabIndex, string filename, string minimumFilename) in new[]
                    {
                        (0, "28-settings.png", "29-settings-minimum.png"),
                        (1, "33-settings-sound.png", "minimum-33-settings-sound.png"),
                        (2, "34-settings-ai.png", "minimum-34-settings-ai.png"),
                        (3, "35-settings-speech.png", "minimum-35-settings-speech.png"),
                        (4, "30-settings-bottom.png", "minimum-30-settings-system.png")
                    })
                    {
                        settingsTabs.SelectedIndex = tabIndex;
                        generalSettings.Width = 600;
                        generalSettings.Height = 640;
                        RenderWindowContent(generalSettings, filename, outputDirectory, report);
                        generalSettings.Width = generalSettings.MinWidth;
                        generalSettings.Height = generalSettings.MinHeight;
                        RenderWindowContent(generalSettings, minimumFilename, outputDirectory, report);
                    }
                    chat.Width = 320;
                    chat.Height = 400;
                    translation.Width = 320;
                    translation.Height = 400;
                    RenderWindowContent(chat, "10-chat-minimum.png", outputDirectory, report);
                    RenderWindowContent(translation, "11-translation-minimum.png", outputDirectory, report);
                    // 显式选择未配置的云端，避免默认 Windows 模式在布局测试中进行真实语音合成。
                    store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings { Provider = SpeechProvider.OpenAi });
                    Task speechValidation = translation.ToggleSpeechAsync(false);
                    Assert.True(speechValidation.IsCompletedSuccessfully);
                    RenderWindowContent(translation, "17-translation-speech-error-minimum.png", outputDirectory, report);
                    TextBlock speechStatus = Assert.Single(Descendants(translation).OfType<TextBlock>(),
                        text => text.Text.Contains("语音 API Key", StringComparison.Ordinal));
                    Assert.Equal(speechStatus.Text, speechStatus.ToolTip);
                    Assert.Equal(TextTrimming.CharacterEllipsis, speechStatus.TextTrimming);
                    foreach (TextBox editor in Descendants(translation).OfType<TextBox>())
                        Assert.True(editor.ActualHeight >= 32, "语音提示不能挤压原文或译文输入区域。");
                    foreach ((SpeechProvider provider, string filename) in new[]
                    {
                        (SpeechProvider.Azure, "18-speech-azure.png"),
                        (SpeechProvider.Kokoro, "19-speech-kokoro.png"),
                        (SpeechProvider.CosyVoice, "20-speech-cosyvoice.png"),
                        (SpeechProvider.Doubao, "21-speech-doubao.png"),
                        (SpeechProvider.MiniMax, "22-speech-minimax.png"),
                        (SpeechProvider.Aliyun, "23-speech-aliyun.png"),
                        (SpeechProvider.Tencent, "24-speech-tencent.png"),
                        (SpeechProvider.ElevenLabs, "25-speech-elevenlabs.png"),
                        (SpeechProvider.Cartesia, "26-speech-cartesia.png"),
                        (SpeechProvider.SiliconFlow, "27-speech-siliconflow.png")
                    })
                    {
                        store.SetSetting(SpeechSettings.SettingsKey, new SpeechSettings
                        {
                            Provider = provider, AutoPlayChatReplies = true, AutoPlayTranslations = true,
                            CosyVoiceMode = CosyVoiceMode.ZeroShot, CosyVoiceSampleRate = 24000
                        });
                        SettingsWindow providerSettings = CreateSettingsWindow();
                        providerSettings.SelectPage("speech-settings");
                        windowList.Add(providerSettings);
                        RenderWindowContent(providerSettings, filename, outputDirectory, report);
                        providerSettings.Width = providerSettings.MinWidth;
                        providerSettings.Height = providerSettings.MinHeight;
                        RenderWindowContent(providerSettings, "minimum-" + filename, outputDirectory, report);
                    }
                    RenderWindowContent(radial, "06-radial-layout.png", outputDirectory, report);

                    foreach ((AiActionKind kind, string filename) in new[]
                    {
                        (AiActionKind.Note, "12-note-proposal.png"),
                        (AiActionKind.Todo, "13-todo-proposal.png"),
                        (AiActionKind.Reminder, "14-reminder-proposal.png")
                    })
                    {
                        var proposal = new AiActionProposal
                        {
                            Kind = kind, Title = "离屏候选 · 明天的工作安排", Body = "这是候选内容的布局样例。\n可以修改后再确认创建。",
                            DueDate = new DateOnly(2036, 1, 2), ReminderDate = new DateOnly(2036, 1, 2), ReminderTime = new TimeOnly(15, 0)
                        };
                        var actionEditor = new AiActionWindow(proposal, _ => throw new InvalidOperationException("离屏检查不得创建事项。"), _ => { });
                        windowList.Add(actionEditor);
                        RenderWindowContent(actionEditor, filename, outputDirectory, report);
                        actionEditor.Width = 320;
                        actionEditor.Height = 400;
                        RenderWindowContent(actionEditor, "minimum-" + filename, outputDirectory, report);
                    }

                    RemindersWindow reminderEditor = new(store);
                    windowList.Add(reminderEditor);
                    reminderEditor.ShowNewReminder();
                    reminderEditor.Width = 320;
                    reminderEditor.Height = 420;
                    RenderWindowContent(reminderEditor, "07-reminder-editor-minimum-size.png", outputDirectory, report);

                    NotesWindow noteEditor = new(store) { Height = 400 };
                    noteEditor.Width = noteEditor.MinWidth;
                    windowList.Add(noteEditor);
                    Button newNoteButton = Assert.Single(Descendants(noteEditor).OfType<Button>(), button => Equals(button.Content, "＋ 新建"));
                    newNoteButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    RenderWindowContent(noteEditor, "08-note-editor-minimum-size.png", outputDirectory, report);
                    Assert.All(windowList, window => Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle));
                }
                finally
                {
                    foreach (Window window in windowList) window.Close();
                }
            });
            report.AppendLine("结果：上述内容完成布局与 PNG 输出，所有测试窗口句柄为 0。未验证真实焦点、输入法、多屏、系统缩放、透明命中或动画播放。");
            File.WriteAllText(Path.Combine(outputDirectory, "OFFSCREEN-NOT-DESKTOP.txt"), report.ToString(), new UTF8Encoding(false));
        }
        finally
        {
            if (Directory.Exists(isolatedDirectory)) Directory.Delete(isolatedDirectory, true);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is not DependencyObject dependency) continue;
            yield return dependency;
            foreach (DependencyObject descendant in Descendants(dependency)) yield return descendant;
        }
    }

    private static void RenderWindowContent(Window window, string filename, string directory, StringBuilder report)
    {
        Assert.False(window.IsVisible);
        Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        // 脱离不可见 Window 之后渲染内容，不触发 Loaded 或建立 HwndSource。
        window.Content = null;
        var frame = new Border
        {
            Width = window.Width, Height = window.Height, Background = window.Background,
            CornerRadius = new CornerRadius(16), Child = content, Resources = window.Resources,
            UseLayoutRounding = true, SnapsToDevicePixels = true
        };
        frame.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        frame.SetValue(TextElement.FontSizeProperty, window.FontSize);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(frame, TextRenderingMode.ClearType);
        RenderOptions.SetClearTypeHint(frame, ClearTypeHint.Enabled);
        var output = new StackPanel { Width = window.Width, Background = Brushes.White };
        output.Children.Add(frame);
        output.Children.Add(new TextBlock
        {
            Text = "离屏渲染 · 隔离样例\n非桌面交互证据", FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 10, Foreground = Brushes.DarkSlateGray, Background = Brushes.WhiteSmoke,
            Padding = new Thickness(7, 5, 7, 5), TextWrapping = TextWrapping.Wrap
        });
        output.Measure(new Size(window.Width, double.PositiveInfinity));
        output.Arrange(new Rect(new Point(), output.DesiredSize));
        output.UpdateLayout();
        Assert.True(content.ActualWidth > 0 && content.ActualHeight > 0);
        Assert.True(content.ActualWidth <= window.Width && content.ActualHeight <= window.Height);
        if (content is Grid resizeRoot && window is CardWindow)
        {
            Assert.Equal("ResizableCardRoot", resizeRoot.Name);
            Grid shell = Assert.IsType<Grid>(resizeRoot.Children[0]);
            FrameworkElement[] sections = shell.Children.Cast<FrameworkElement>().ToArray();
            Rect[] bounds = sections.Where(section => section.Visibility != Visibility.Collapsed && section is not Canvas)
                .Select(section => section.TransformToAncestor(shell).TransformBounds(new Rect(section.RenderSize))).ToArray();
            Assert.All(bounds, bound => Assert.True(bound.Top >= 0 && bound.Bottom <= shell.ActualHeight + 0.1));
            for (int index = 1; index < bounds.Length; index++)
                Assert.True(bounds[index].Top >= bounds[index - 1].Bottom - 0.1, "标题、正文或底部装饰区域发生重叠。");
            foreach (Canvas overlay in sections.OfType<Canvas>().Where(layer => layer.Visibility == Visibility.Visible))
            {
                foreach (Border toast in overlay.Children.OfType<Border>().Where(border => border.Visibility == Visibility.Visible))
                {
                    Rect toastBounds = toast.TransformToAncestor(overlay).TransformBounds(new Rect(toast.RenderSize));
                    Assert.True(toastBounds.Left >= 0 && toastBounds.Right <= overlay.ActualWidth + 0.1);
                    Assert.True(toastBounds.Top >= 0 && toastBounds.Bottom <= overlay.ActualHeight + 0.1);
                    Assert.False(toast.IsHitTestVisible);
                }
            }
            Grid cardLayers = Assert.IsType<Grid>(sections[2]);
            // 组件接入后装饰阴影由 SurfaceCard 模板拥有；继续验证正文无模糊及所有原布局边界。
            SurfaceCard contentSurface = Assert.Single(cardLayers.Children.OfType<SurfaceCard>());
            Assert.Null(contentSurface.Effect);
            Assert.Equal(BackdropMode.StyleGlass, contentSurface.BackdropMode);
            Grid contentPanel = Assert.IsType<Grid>(contentSurface.Content);
            Image decoration = Assert.Single(contentPanel.Children.OfType<Image>());
            Assert.False(decoration.IsHitTestVisible);
            if (decoration.Visibility == Visibility.Visible)
            {
                Assert.NotNull(decoration.Source);
                var contentArea = new Rect(contentPanel.RenderSize);
                Rect decorationArea = decoration.TransformToAncestor(contentPanel).TransformBounds(new Rect(decoration.RenderSize));
                Assert.True(contentArea.Contains(decorationArea), "团团应位于白色内容面板内。");
                FrameworkElement editorBody = Assert.IsType<Grid>(contentPanel.Children[0]);
                Rect editorArea = editorBody.TransformToAncestor(contentPanel).TransformBounds(new Rect(editorBody.RenderSize));
                Assert.False(editorArea.IntersectsWith(decorationArea), "装饰不得盖住可编辑或滚动的内容。");
                TextBlock status = Assert.Single(contentPanel.Children.OfType<TextBlock>());
                Rect statusArea = status.TransformToAncestor(contentPanel).TransformBounds(new Rect(status.RenderSize));
                Assert.False(statusArea.IntersectsWith(decorationArea), "状态文本不得被团团遮挡。");
            }
        }

        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(output.ActualWidth), (int)Math.Ceiling(output.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string screenshotPath = Path.Combine(directory, filename);
        string pendingPath = screenshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // 图片预览器可能仍映射上一版 PNG；先写完整新图，再替换目录项，避免截断已映射文件。
            using (FileStream stream = File.Create(pendingPath)) encoder.Save(stream);
            File.Move(pendingPath, screenshotPath, overwrite: true);
        }
        finally { if (File.Exists(pendingPath)) File.Delete(pendingPath); }
        report.AppendLine($"{filename}：{window.Width.ToString(CultureInfo.InvariantCulture)} × {window.Height.ToString(CultureInfo.InvariantCulture)} DIP；PNG 附带离屏标识。");
        frame.Child = null;
        window.Content = content;
    }

    private static string FindWorkspaceRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Tuantuan.slnx"))
                && File.Exists(Path.Combine(directory.FullName, "src", "Tuantuan", "Tuantuan.csproj"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("未找到项目工作目录，离屏截图未写入其他位置。");
    }
}
