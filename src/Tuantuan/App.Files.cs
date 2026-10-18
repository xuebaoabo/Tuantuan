using System.Windows;
using System.Windows.Controls;
using Tuantuan.Features;
using Tuantuan.Files;
using Tuantuan.Desktop;
using Tuantuan.Pet;

namespace Tuantuan;

public partial class App
{
    private FileAssistantService? _fileAssistant;
    private FileQuickSearchWindow? _fileQuickSearchWindow;
    private FileDesktopFolderManager? _desktopFolderManager;
    private DesktopFolderLauncherWindow? _desktopFolderLauncherWindow;

    internal FileAssistantService FileAssistant => _fileAssistant ??= CreateFileAssistant();

    private void StartDesktopFolders()
    {
        if (_isExiting || _isRestoring || _desktopFolderManager is not null) return;
        _desktopFolderManager = new FileDesktopFolderManager(FileAssistant, Dispatcher,
            (view, fileId) => OpenFiles(true, view, fileId),
            exception => ShowError(exception, "更新桌面文件夹"));
        try { _desktopFolderManager.Start(); }
        catch (Exception exception) { ShowError(exception, "恢复桌面文件夹"); }
    }

    private void StopDesktopFolders()
    {
        DesktopFolderLauncherWindow? launcher = _desktopFolderLauncherWindow;
        _desktopFolderLauncherWindow = null;
        launcher?.Close();
        FileDesktopFolderManager? manager = _desktopFolderManager;
        _desktopFolderManager = null;
        manager?.Dispose();
    }

    private FileAssistantService CreateFileAssistant()
    {
        var service = new FileAssistantService(_store);
        service.ItemOpenRequested += OpenFileLinkedItem;
        service.Receipt += receipt => Dispatcher.BeginInvoke(() =>
            _pet?.PlayState(receipt.IsError ? "error" : "happy", PetAnimator.CompletionPriority, 1.8));
        service.Operations.RecoverInterruptedOperations();
        service.RefreshMonitoring();
        return service;
    }

    private void InitializeFileDrop()
    {
        if (_pet is null) return;
        _pet.AllowDrop = true;
        _pet.DragEnter += (_, e) =>
        {
            bool accepts = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = accepts ? DragDropEffects.Link : DragDropEffects.None;
            _pet.Opacity = accepts ? 0.82 : 1;
            _pet.ToolTip = accepts ? "松手收纳文件引用，原件不动" : null;
            e.Handled = true;
        };
        _pet.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
        _pet.DragLeave += (_, _) => { _pet.Opacity = 1; _pet.ToolTip = null; };
        _pet.Drop += async (_, e) =>
        {
            _pet.Opacity = 1;
            _pet.ToolTip = null;
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            try
            {
                OpenFiles(false);
                await FileAssistant.IntakeAsync(paths);
            }
            catch (OperationCanceledException) { FileAssistant.Notify("已停止收纳后续文件，已收纳的引用仍保留。", true); }
            catch (Exception exception) { ShowError(exception, "收纳文件"); }
        };
    }

    private void OpenFiles(bool full, string? view = null, string? fileId = null)
    {
        if (_isExiting || _isRestoring) return;
        CloseRadialMenu();
        string key = full ? "files" : "file-panel";
        string otherKey = full ? "file-panel" : "files";
        if (_windowDictionary.TryGetValue(otherKey, out Window? other)) other.Hide();
        if (!_windowDictionary.TryGetValue(key, out Window? window))
        {
            if (full)
            {
                var files = new FilesWindow(FileAssistant);
                files.CompactRequested += () => OpenFiles(false);
                window = files;
            }
            else window = new FilePanelWindow(FileAssistant, (nextView, id) => OpenFiles(true, nextView, id));
            _windowDictionary[key] = window;
            window.Closed += (_, _) => _windowDictionary.Remove(key);
            window.Loaded += (_, _) => DesktopInterop.ConstrainWindow(window);
        }
        if (window is FilesWindow workbench && (view is not null || fileId is not null))
            workbench.NavigateTo(view ?? "all", fileId);
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal void OpenFileSearch()
    {
        if (_isExiting || _isRestoring) return;
        CloseRadialMenu();
        if (_fileQuickSearchWindow is null)
        {
            _fileQuickSearchWindow = new FileQuickSearchWindow(FileAssistant, fileId => OpenFiles(true, "all", fileId));
            _fileQuickSearchWindow.Closed += (_, _) => _fileQuickSearchWindow = null;
        }
        _fileQuickSearchWindow.ShowSearch();
    }

    internal void OpenDesktopFolderLauncher()
    {
        if (_isExiting || _isRestoring) return;
        CloseRadialMenu();
        StartDesktopFolders();
        if (_desktopFolderLauncherWindow is null || _desktopFolderLauncherWindow.IsClosed)
        {
            var launcher = new DesktopFolderLauncherWindow(FileAssistant,
                nodeKey =>
                {
                    if (!_isExiting && !_isRestoring) _desktopFolderManager?.OpenFolderPage(nodeKey);
                },
                () => OpenFiles(true, "desktop-folders"));
            _desktopFolderLauncherWindow = launcher;
            launcher.Closed += (_, _) =>
            {
                if (ReferenceEquals(_desktopFolderLauncherWindow, launcher)) _desktopFolderLauncherWindow = null;
            };
        }
        _desktopFolderLauncherWindow.ShowLauncher();
    }

    private void OpenFileLinkedItem(FileLinkKind kind, string itemId)
    {
        Dispatcher.Invoke(() =>
        {
            string feature = kind switch { FileLinkKind.Note => "notes", FileLinkKind.Todo => "todos", FileLinkKind.Reminder => "reminders", _ => throw new ArgumentOutOfRangeException(nameof(kind)) };
            OpenFeature(feature, false);
            if (_windowDictionary.GetValueOrDefault(feature) is NotesWindow notes) notes.OpenLinkedNote(itemId);
            if (_windowDictionary.GetValueOrDefault(feature) is TodosWindow todos) todos.OpenLinkedTodo(itemId);
            if (_windowDictionary.GetValueOrDefault(feature) is RemindersWindow reminders) reminders.OpenLinkedReminder(itemId);
        });
    }

    /// <summary>从既有事项窗口查看当前关联的真实文件；不创建第二套事项。</summary>
    internal void ShowFilesForItem(Window owner, FileLinkKind kind, string itemId)
    {
        IReadOnlyList<ManagedFile> files = FileAssistant.Catalog.LoadLinkedFiles(kind, itemId);
        var menu = new ContextMenu();
        if (files.Count == 0) menu.Items.Add(new MenuItem { Header = "暂无关联文件（可从文件工作台关联）", IsEnabled = false });
        foreach (ManagedFile file in files)
        {
            var item = new MenuItem { Header = file.Name + (file.Missing ? " · 失联" : ""), ToolTip = file.Path };
            item.Click += (_, _) => OpenFiles(true, "all", file.Id);
            menu.Items.Add(item);
        }
        menu.PlacementTarget = owner;
        menu.IsOpen = true;
    }
}
