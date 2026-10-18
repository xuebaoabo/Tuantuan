using System.Text.Json;
using System.Windows.Input;
using Tuantuan.Desktop;
using Xunit;

namespace Tuantuan.Tests;

public sealed class HotkeyTests
{
    [Fact]
    public void ParseBindings_Defaults_UsesSixDistinctActionsAndStableNativeKeys()
    {
        IReadOnlyList<HotkeyBinding> bindings = new HotkeySettings().ParseBindings();
        Assert.Equal(new[] { "notes", "todos", "reminders", "ai-usage", "file-search", "desktop-folders" }, bindings.Select(value => value.Action));
        Assert.Equal(new uint[] { 0x31, 0x32, 0x33, 0x34, 0x46, 0x44 }, bindings.Select(value => value.VirtualKey));
        Assert.All(bindings, binding => Assert.Equal(3u, binding.Modifiers));
        Assert.Equal(new[] { 0x5410, 0x5411, 0x5412, 0x5413, 0x5414, 0x5415 }, bindings.Select(value => value.Id));
    }

    [Theory]
    [InlineData(" alt + control + a ", "Ctrl+Alt+A")]
    [InlineData("shift+Ctrl+9", "Ctrl+Shift+9")]
    [InlineData("windows+control+f24", "Ctrl+Win+F24")]
    [InlineData("alt+return", "Alt+Enter")]
    [InlineData("Ctrl+esc", "Ctrl+Escape")]
    [InlineData("Alt+numpad5", "Alt+NumPad5")]
    [InlineData("Ctrl+PageDown", "Ctrl+PageDown")]
    [InlineData("  ", "")]
    public void Normalize_ValidShortcut_UsesCanonicalForm(string input, string expected)
    {
        HotkeySettings settings = DisabledSettings with { Notes = input };
        Assert.Equal(expected, settings.Normalize().Notes);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl++A")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Ctrl+F12")]
    [InlineData("Ctrl+F25")]
    [InlineData("Ctrl+MouseLeft")]
    [InlineData("Ctrl+D1")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+0x41")]
    public void Validate_UnsupportedShortcut_ReportsSafeFieldName(string shortcut)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            (DisabledSettings with { Notes = shortcut }).Validate());
        Assert.Contains("备忘", error.Message);
    }

    [Fact]
    public void Validate_ReorderedDuplicateModifiers_RejectsDuplicateActions()
    {
        HotkeySettings settings = DisabledSettings with { Notes = "Ctrl+Alt+1", Todos = "alt+control+1" };
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(settings.Validate);
        Assert.Contains("备忘和待办", error.Message);
        Assert.Contains("Ctrl+Alt+1", error.Message);
    }

    [Fact]
    public void ParseBindings_BlankShortcuts_DisablesAllRegistrations()
    {
        Assert.Empty(DisabledSettings.ParseBindings());
    }

    [Fact]
    public void Validate_FileSearchDuplicatesExistingShortcut_IdentifiesConflictingActions()
    {
        HotkeySettings settings = new() { FileSearch = "alt+control+1" };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(settings.Validate);

        Assert.Contains("备忘和文件快速搜索", error.Message);
        Assert.Contains("Ctrl+Alt+1", error.Message);
    }

    [Theory]
    [InlineData(Key.D1, ModifierKeys.Control | ModifierKeys.Alt, "Ctrl+Alt+1")]
    [InlineData(Key.A, ModifierKeys.Control | ModifierKeys.Shift, "Ctrl+Shift+A")]
    [InlineData(Key.F11, ModifierKeys.Alt, "Alt+F11")]
    [InlineData(Key.NumPad0, ModifierKeys.Control, "Ctrl+NumPad0")]
    [InlineData(Key.Enter, ModifierKeys.Control, "Ctrl+Enter")]
    public void TryCapture_ModifiedSupportedKey_ProducesParseableShortcut(Key key, ModifierKeys modifiers, string expected)
    {
        Assert.True(HotkeySettings.TryCapture(key, modifiers, out string shortcut));
        Assert.Equal(expected, shortcut);
        Assert.Equal(shortcut, (DisabledSettings with { Notes = shortcut }).Normalize().Notes);
    }

    [Theory]
    [InlineData(Key.LeftCtrl, ModifierKeys.Control)]
    [InlineData(Key.A, ModifierKeys.None)]
    [InlineData(Key.A, ModifierKeys.Shift)]
    [InlineData(Key.F12, ModifierKeys.Control)]
    [InlineData(Key.OemPlus, ModifierKeys.Control)]
    [InlineData(Key.A, (ModifierKeys)32)]
    public void TryCapture_ModifierOrUnsupportedKey_DoesNotReplaceShortcut(Key key, ModifierKeys modifiers)
    {
        Assert.False(HotkeySettings.TryCapture(key, modifiers, out string shortcut));
        Assert.Equal("", shortcut);
    }

    [Fact]
    public void ApplySettings_Defaults_DispatchesMatchingActionsWithNoRepeat()
    {
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);
        service.ApplySettings(new HotkeySettings());

        foreach (HotkeyBinding binding in new HotkeySettings().ParseBindings())
        {
            Assert.Equal(binding.Modifiers | GlobalHotkeyService.NoRepeatModifier, registration.Active[binding.Id].Modifiers);
            Assert.True(service.DispatchHotkey(binding.Id, PackKeys(binding)));
        }

        Assert.Equal(new[] { "notes", "todos", "reminders", "ai-usage", "file-search", "desktop-folders" }, actionList);
    }

    [Fact]
    public void ApplySettings_Conflict_RestoresPreviousBindingsAndDiscardsFailedConfiguration()
    {
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);
        var previous = new HotkeySettings();
        service.ApplySettings(previous);
        registration.Blocked.Add((3, 0x39));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => service.ApplySettings(previous with { Notes = "Ctrl+Alt+9" }));

        Assert.Contains("备忘", error.Message);
        Assert.Contains("Ctrl+Alt+9", error.Message);
        Assert.Equal(6, registration.Active.Count);
        HotkeyBinding oldNotes = previous.ParseBindings()[0];
        Assert.True(service.DispatchHotkey(oldNotes.Id, PackKeys(oldNotes)));
        service.SetCaptureActive(true);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.True(service.DispatchHotkey(oldNotes.Id, PackKeys(oldNotes)));
        Assert.Equal(new[] { "notes", "notes" }, actionList);
    }

    [Fact]
    public void ApplySettings_SwappedShortcuts_RejectsQueuedOldMessages()
    {
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);
        var previous = new HotkeySettings();
        service.ApplySettings(previous);
        HotkeyBinding previousNotes = previous.ParseBindings()[0];
        HotkeySettings swapped = previous with { Notes = previous.Todos, Todos = previous.Notes };

        service.ApplySettings(swapped);

        Assert.False(service.DispatchHotkey(previousNotes.Id, PackKeys(previousNotes)));
        Assert.False(service.DispatchHotkey(-1, PackKeys(previousNotes)));
        HotkeyBinding currentNotes = swapped.ParseBindings()[0];
        Assert.True(service.DispatchHotkey(currentNotes.Id, PackKeys(currentNotes)));
        Assert.Equal(new[] { "notes" }, actionList);
    }

    [Fact]
    public void ApplyAvailableSettings_StartupConflict_KeepsOtherActionsAndRetriesDesiredSettingAfterCapture()
    {
        var registration = new FakeHotkeyRegistration();
        registration.Blocked.Add((3, 0x32));
        using var service = new GlobalHotkeyService(registration, _ => { });

        IReadOnlyList<string> errors = service.ApplyAvailableSettings(new HotkeySettings());

        Assert.Contains("待办", Assert.Single(errors));
        Assert.Equal(5, registration.Active.Count);
        service.SetCaptureActive(true);
        Assert.Empty(registration.Active);
        registration.Blocked.Clear();
        Assert.Empty(service.SetCaptureActive(false));
        Assert.Equal(6, registration.Active.Count);
    }

    [Fact]
    public void ApplyAvailableSettings_FileSearchOccupied_KeepsExistingActionsAndReportsSearchConflict()
    {
        var registration = new FakeHotkeyRegistration();
        registration.Blocked.Add((3, 0x46));
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);

        IReadOnlyList<string> errors = service.ApplyAvailableSettings(new HotkeySettings());

        Assert.Contains("文件快速搜索", Assert.Single(errors));
        Assert.Contains("Ctrl+Alt+F", errors[0]);
        Assert.Equal(5, registration.Active.Count);
        HotkeyBinding search = new HotkeySettings().ParseBindings().Single(binding => binding.Action == "file-search");
        Assert.False(service.DispatchHotkey(search.Id, PackKeys(search)));
        registration.Blocked.Clear();
        service.SetCaptureActive(true);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.True(service.DispatchHotkey(search.Id, PackKeys(search)));
        Assert.Equal(new[] { "file-search" }, actionList);
    }

    [Fact]
    public void ApplyAvailableSettings_NewDefaultConflictsWithExistingAction_KeepsExistingShortcutAndDoesNotChangeSettings()
    {
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);
        HotkeySettings settings = JsonSerializer.Deserialize<HotkeySettings>(
            """{"Notes":"alt+control+f","Todos":"Ctrl+Alt+2","Reminders":"Ctrl+Alt+3","AiUsage":"Ctrl+Alt+4"}""")!;

        IReadOnlyList<string> warnings = service.ApplyAvailableSettings(settings);

        Assert.Contains("已用于备忘", Assert.Single(warnings));
        Assert.Contains("Ctrl+Alt+F", warnings[0]);
        Assert.Equal(5, registration.Active.Count);
        HotkeyBinding notes = (settings with { FileSearch = "" }).ParseBindings()[0];
        Assert.True(service.DispatchHotkey(notes.Id, PackKeys(notes)));
        Assert.DoesNotContain(0x5414, registration.Active.Keys);
        Assert.Equal(new[] { "notes" }, actionList);
        Assert.Equal("alt+control+f", settings.Notes);
        Assert.Equal("Ctrl+Alt+F", settings.FileSearch);
        Assert.Throws<InvalidOperationException>(() => service.ApplySettings(settings));
        Assert.Equal(5, registration.Active.Count);
        service.SetCaptureActive(true);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.True(service.DispatchHotkey(notes.Id, PackKeys(notes)));
    }

    [Fact]
    public void ApplyAvailableSettings_ExistingActionsConflict_StillRejectsInvalidConfiguration()
    {
        var registration = new FakeHotkeyRegistration();
        using var service = new GlobalHotkeyService(registration, _ => { });

        Assert.Throws<InvalidOperationException>(() =>
            service.ApplyAvailableSettings(new HotkeySettings { Notes = "Ctrl+Alt+2" }));

        Assert.Empty(registration.Active);
    }

    [Fact]
    public void ApplyAvailableSettings_LegacySettingsOccupyBothNewDefaults_PreservesBothExistingBindings()
    {
        HotkeySettings settings = JsonSerializer.Deserialize<HotkeySettings>(
            """{"Notes":"alt+control+f","Todos":"alt+control+d","Reminders":"Ctrl+Alt+3","AiUsage":"Ctrl+Alt+4"}""")!;
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);

        IReadOnlyList<string> warnings = service.ApplyAvailableSettings(settings);

        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, warning => warning.Contains("文件快速搜索") && warning.Contains("已用于备忘"));
        Assert.Contains(warnings, warning => warning.Contains("桌面文件夹") && warning.Contains("已用于待办"));
        Assert.All(warnings, warning => Assert.Contains("原快捷键保留", warning));
        Assert.Equal(4, registration.Active.Count);
        Assert.DoesNotContain(0x5414, registration.Active.Keys);
        Assert.DoesNotContain(0x5415, registration.Active.Keys);
        IReadOnlyList<HotkeyBinding> previousBindings = (settings with { FileSearch = "", DesktopFolders = "" }).ParseBindings();
        Assert.True(service.DispatchHotkey(previousBindings[0].Id, PackKeys(previousBindings[0])));
        Assert.True(service.DispatchHotkey(previousBindings[1].Id, PackKeys(previousBindings[1])));
        Assert.Equal(new[] { "notes", "todos" }, actionList);
        Assert.Equal("alt+control+f", settings.Notes);
        Assert.Equal("alt+control+d", settings.Todos);
        Assert.Equal("Ctrl+Alt+F", settings.FileSearch);
        Assert.Equal("Ctrl+Alt+D", settings.DesktopFolders);
        service.SetCaptureActive(true);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.Equal(4, registration.Active.Count);
    }

    [Theory]
    [InlineData("Ctrl+Alt+D", "Ctrl+Alt+D", "file-search", "desktop-folders")]
    [InlineData("Ctrl+Alt+F", "Ctrl+Alt+F", "desktop-folders", "file-search")]
    public void ApplyAvailableSettings_NewDefaultConflictsWithOtherCustomAction_PreservesCustomAction(
        string fileSearch, string desktopFolders, string preservedAction, string skippedAction)
    {
        var settings = new HotkeySettings { FileSearch = fileSearch, DesktopFolders = desktopFolders };
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);

        IReadOnlyList<string> warnings = service.ApplyAvailableSettings(settings);

        Assert.Single(warnings);
        Assert.Equal(5, registration.Active.Count);
        HotkeySettings effective = preservedAction == "file-search"
            ? settings with { DesktopFolders = "" }
            : settings with { FileSearch = "" };
        HotkeyBinding preserved = effective.ParseBindings().Single(binding => binding.Action == preservedAction);
        Assert.True(service.DispatchHotkey(preserved.Id, PackKeys(preserved)));
        HotkeyBinding skipped = new HotkeySettings().ParseBindings().Single(binding => binding.Action == skippedAction);
        Assert.DoesNotContain(skipped.Id, registration.Active.Keys);
        Assert.Equal(new[] { preservedAction }, actionList);
        Assert.Throws<InvalidOperationException>(() => service.ApplySettings(settings));
        Assert.Equal(5, registration.Active.Count);
    }

    [Fact]
    public void ApplyAvailableSettings_DesktopFoldersOccupied_PreservesOtherActionsAndCanRetryAfterCapture()
    {
        var registration = new FakeHotkeyRegistration();
        registration.Blocked.Add((3, 0x44));
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);

        IReadOnlyList<string> warnings = service.ApplyAvailableSettings(new HotkeySettings());

        Assert.Contains("桌面文件夹快捷键 Ctrl+Alt+D", Assert.Single(warnings));
        Assert.Equal(5, registration.Active.Count);
        HotkeyBinding folders = new HotkeySettings().ParseBindings().Single(binding => binding.Action == "desktop-folders");
        Assert.False(service.DispatchHotkey(folders.Id, PackKeys(folders)));
        registration.Blocked.Clear();
        service.SetCaptureActive(true);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.True(service.DispatchHotkey(folders.Id, PackKeys(folders)));
        Assert.Equal(new[] { "desktop-folders" }, actionList);
    }

    [Fact]
    public void SetCaptureActive_Enabled_ReleasesRegistrationsAndSuppressesDispatch()
    {
        var registration = new FakeHotkeyRegistration();
        var actionList = new List<string>();
        using var service = new GlobalHotkeyService(registration, actionList.Add);
        var settings = new HotkeySettings();
        service.ApplySettings(settings);
        HotkeyBinding notes = settings.ParseBindings()[0];

        service.SetCaptureActive(true);

        Assert.Empty(registration.Active);
        Assert.False(service.DispatchHotkey(notes.Id, PackKeys(notes)));
        Assert.Empty(actionList);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.Equal(6, registration.Active.Count);
    }

    [Fact]
    public void ApplySettings_DuringCapture_ProbesConflictsAndRemainsSuspended()
    {
        var registration = new FakeHotkeyRegistration();
        using var service = new GlobalHotkeyService(registration, _ => { });
        service.ApplySettings(new HotkeySettings());
        service.SetCaptureActive(true);
        registration.Blocked.Add((3, 0x39));

        Assert.Throws<InvalidOperationException>(() => service.ApplySettings(new HotkeySettings { Notes = "Ctrl+Alt+9" }));
        Assert.Empty(registration.Active);
        service.ApplySettings(new HotkeySettings { Notes = "Ctrl+Alt+8" });
        Assert.Empty(registration.Active);
        Assert.Empty(service.SetCaptureActive(false));
        Assert.Contains(registration.Active.Values, value => value.VirtualKey == 0x38);
    }

    [Fact]
    public void SetCaptureActive_ResumeConflict_ReturnsWarningAndPreservesOtherRegistrations()
    {
        var registration = new FakeHotkeyRegistration();
        using var service = new GlobalHotkeyService(registration, _ => { });
        service.ApplySettings(new HotkeySettings());
        service.SetCaptureActive(true);
        registration.Blocked.Add((3, 0x31));

        Assert.Contains("备忘", Assert.Single(service.SetCaptureActive(false)));
        Assert.Equal(5, registration.Active.Count);
    }

    [Fact]
    public void ApplySettings_InvalidFormat_DoesNotReleaseExistingBindings()
    {
        var registration = new FakeHotkeyRegistration();
        using var service = new GlobalHotkeyService(registration, _ => { });
        service.ApplySettings(new HotkeySettings());

        Assert.Throws<InvalidOperationException>(() => service.ApplySettings(new HotkeySettings { Notes = "bad" }));

        Assert.Equal(6, registration.Active.Count);
        Assert.Equal(0, registration.UnregisterCount);
    }

    [Fact]
    public void Dispose_RepeatedCall_ReleasesRegistrationsAndRejectsQueuedDispatch()
    {
        var registration = new FakeHotkeyRegistration();
        var service = new GlobalHotkeyService(registration, _ => { });
        var settings = new HotkeySettings();
        service.ApplySettings(settings);
        HotkeyBinding notes = settings.ParseBindings()[0];

        service.Dispose();
        service.Dispose();

        Assert.Empty(registration.Active);
        Assert.Equal(6, registration.UnregisterCount);
        Assert.False(service.DispatchHotkey(notes.Id, PackKeys(notes)));
        Assert.Empty(service.SetCaptureActive(false));
    }

    private static HotkeySettings DisabledSettings => new() { Notes = "", Todos = "", Reminders = "", AiUsage = "", FileSearch = "", DesktopFolders = "" };
    private static nint PackKeys(HotkeyBinding binding) => (nint)((binding.VirtualKey << 16) | binding.Modifiers);

    private sealed class FakeHotkeyRegistration : IHotkeyRegistration
    {
        internal Dictionary<int, (uint Modifiers, uint VirtualKey)> Active { get; } = new();
        internal HashSet<(uint Modifiers, uint VirtualKey)> Blocked { get; } = new();
        internal int UnregisterCount { get; private set; }

        public bool Register(int id, uint modifiers, uint virtualKey)
        {
            uint physicalModifiers = modifiers & 0xF;
            if (Blocked.Contains((physicalModifiers, virtualKey)) || Active.ContainsKey(id)
                || Active.Values.Any(value => (value.Modifiers & 0xF) == physicalModifiers && value.VirtualKey == virtualKey)) return false;
            Active.Add(id, (modifiers, virtualKey));
            return true;
        }

        public void Unregister(int id)
        {
            Assert.True(Active.Remove(id));
            UnregisterCount++;
        }
    }
}
