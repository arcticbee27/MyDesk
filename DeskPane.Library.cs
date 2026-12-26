using System.IO;
using System.Windows.Automation;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Windows.Input;
using System.Windows.Threading;

namespace MyDesk;

public partial class DeskPane
{
    private NoteLibrary _library => Host.Library;
    private readonly List<string?> _libraryHistory = [null];
    private int _libraryHistoryIndex;
    private string? _browseFolder => _libraryHistory[_libraryHistoryIndex];

    private void EditorCommand_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = EditorView?.Visibility == Visibility.Visible;
        e.Handled = true;
    }

    private void ShowEditor(bool focus = true)
    {
        LibraryView.Visibility = Visibility.Collapsed;
        EditorView.Visibility = Visibility.Visible;
        CommandManager.InvalidateRequerySuggested();
        UpdateOutlinePresentation();
        UpdateEditorToolbarLayout();
        if (_pendingRestore is not null && _markdown && _showPreview)
        {
            RenderPreviewNow();
        }
        else
        {
            SchedulePreview();
        }
        if (focus)
        {
            FocusEditor();
        }
    }

    private void ShowLibrary(bool focus = true)
    {
        SaveCurrentDocumentState(immediate: true);
        CloseEditorSearchPane();
        EditorView.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        _previewTimer.Stop();
        CommandManager.InvalidateRequerySuggested();
        RefreshLibrary();
        if (focus && !LibraryView.IsKeyboardFocusWithin)
        {
            LibraryEntries.Focus();
        }
    }

    private void RefreshLibrary(bool forceRefresh = false)
    {
        bool restoreFocus = LibraryView.IsKeyboardFocusWithin;
        var focusedRow = Keyboard.FocusedElement is DependencyObject element
            ? ItemsControl.ContainerFromElement(LibraryEntries, element) as ListBoxItem : null;
        string? focusedPath = (focusedRow?.Content as LibraryEntry)?.Path;
        bool home = _browseFolder is null;
        bool unfiled = _browseFolder is not null &&
            string.Equals(_browseFolder, _library.Root, StringComparison.OrdinalIgnoreCase);
        bool recent = IsRecoveryView;
        LibraryNewButton.IsEnabled = BackgroundNewMenu.IsEnabled = !recent;
        LibraryImportButton.IsEnabled = BackgroundImportMenu.IsEnabled = !home && !recent;
        string newAction = home
            ? Loc.Get("Str_Library_NewSubject")
            : Loc.Get("Str_Library_NewFileOrFolder");
        AutomationProperties.SetName(LibraryNewButton, newAction);
        ContextMenuService.SetIsEnabled(LibraryNewButton, !home);
        LibraryBackButton.IsEnabled = FindHistoryEntry(-1) >= 0;
        LibraryForwardButton.IsEnabled = FindHistoryEntry(1) >= 0;
        LibraryHomeButton.IsEnabled = !home;
        NewFolderMenuItem.Visibility = unfiled ? Visibility.Collapsed : Visibility.Visible;
        BackgroundSubjectItem.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        BackgroundMarkdownItem.Visibility = BackgroundTextItem.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        BackgroundFolderItem.Visibility = home || unfiled ? Visibility.Collapsed : Visibility.Visible;
        string heading = home
            ? Loc.Get("Str_Library_Subjects")
            : recent ? Loc.Get("Str_Library_RecentlyDeleted")
            : unfiled ? Loc.Get("Str_Library_Unfiled")
            : Path.GetFileName(_browseFolder!);
        LibraryHeading.Text = heading;
        UpdateLibraryBreadcrumbs();
        Host.SetPaneTitle($"MyDesk · {heading}");

        try
        {
            var rawEntries = home ? _library.ReadHome() : _library.ReadFolder(_browseFolder!);
            var entries = ApplyCutHighlight(rawEntries);
            if (forceRefresh || LibraryEntries.ItemsSource is not IEnumerable<LibraryEntry> current || !current.SequenceEqual(entries))
            {
                var selection = SelectedLibraryEntries().Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _updatingBatchSelection = true;
                try
                {
                    LibraryEntries.ItemsSource = null;
                    LibraryEntries.ItemsSource = entries;
                    if (BatchSelection)
                    {
                        foreach (var entry in entries.Where(entry => !entry.IsVirtual && selection.Contains(entry.Path)))
                            LibraryEntries.SelectedItems.Add(entry);
                    }
                }
                finally { _updatingBatchSelection = false; }
            }
            UpdateBatchControls();
            LibraryStatus.Text = "";
            LibraryStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (IsFileError(error))
        {
            LibraryEntries.ItemsSource = null;
            LibraryStatus.Text = Loc.Format("Str_Library_ReadErrorFormat", error.Message);
            LibraryStatus.Visibility = Visibility.Visible;
        }

        if (restoreFocus && Host.IsActive &&
            (!LibraryView.IsKeyboardFocusWithin || (focusedPath is not null && LibraryEntries.IsKeyboardFocused)))
        {
            var entry = LibraryEntries.Items.OfType<LibraryEntry>()
                .FirstOrDefault(item => string.Equals(item.Path, focusedPath, StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
            {
                LibraryEntries.ScrollIntoView(entry);
                LibraryEntries.UpdateLayout();
                if (LibraryEntries.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem row && row.Focus())
                    return;
            }
            LibraryEntries.Focus();
        }
    }

    private sealed record LibraryBreadcrumb(string Name, string? Folder, bool HasSeparator);

    private void UpdateLibraryBreadcrumbs()
    {
        var parts = new List<LibraryBreadcrumb> { new(Loc.Get("Str_Library_Subjects"), null, false) };
        if (_browseFolder is { } folder)
        {
            if (_library.IsRecentPath(folder))
            {
                parts.Add(new(Loc.Get("Str_Library_RecentlyDeleted"), _library.RecentPath, true));
            }
            else if (string.Equals(folder, _library.Root, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(new(Loc.Get("Str_Library_Unfiled"), _library.Root, true));
            }
            else
            {
                string path = _library.Root;
                foreach (string name in Path.GetRelativePath(_library.Root, folder).Split(Path.DirectorySeparatorChar))
                {
                    path = Path.Combine(path, name);
                    parts.Add(new(name, path, true));
                }
            }
        }

        if (LibraryLocation.ItemsSource is not IEnumerable<LibraryBreadcrumb> current || !current.SequenceEqual(parts))
        {
            LibraryLocation.ItemsSource = parts;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(LibraryPathScroll.ScrollToRightEnd));
        }
    }

    private void LibraryBreadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button item)
        {
            NavigateLibrary(item.Tag as string);
        }
    }

    private string LibraryRelativeName(string folder) =>
        Path.GetRelativePath(_library.Root, folder).Replace(Path.DirectorySeparatorChar.ToString(), " / ");

    private void RefreshLibrary_Click(object sender, RoutedEventArgs e) => RefreshLibrary();

    private void LibraryBack_Click(object sender, RoutedEventArgs e) => NavigateHistory(-1);

    private void LibraryForward_Click(object sender, RoutedEventArgs e) => NavigateHistory(1);

    private void LibraryHome_Click(object sender, RoutedEventArgs e) => NavigateLibrary(null);

    private int FindHistoryEntry(int direction)
    {
        for (int index = _libraryHistoryIndex + direction; index >= 0 && index < _libraryHistory.Count; index += direction)
        {
            string? folder = _libraryHistory[index];
            if (!string.Equals(folder, _browseFolder, StringComparison.OrdinalIgnoreCase) &&
                (folder is null || _library.IsRecentPath(folder) || Directory.Exists(folder)))
            {
                return index;
            }
        }

        return -1;
    }

    private void NavigateHistory(int direction)
    {
        int index = FindHistoryEntry(direction);
        if (index >= 0)
        {
            _libraryHistoryIndex = index;
            ShowVisitedFolder();
        }
    }

    private bool VisitLibraryFolder(string? folder)
    {
        if (string.Equals(folder, _browseFolder, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int next = _libraryHistoryIndex + 1;
        _libraryHistory.RemoveRange(next, _libraryHistory.Count - next);
        _libraryHistory.Add(folder);
        _libraryHistoryIndex = next;
        return true;
    }

    private void NavigateLibrary(string? folder)
    {
        if (VisitLibraryFolder(folder))
        {
            ShowVisitedFolder();
        }
    }

    private void ShowVisitedFolder()
    {
        LibraryImportNotice.Visibility = Visibility.Collapsed;
        SetBatchSelection(false);
        ShowLibrary();
    }

    internal sealed record PaneSessionSnapshot(
        IReadOnlyList<string?> History,
        int HistoryIndex,
        string? NotePath,
        string? DocumentPath,
        int? DocumentPage);

    internal (IReadOnlyList<string?> History, int Index) CaptureLibraryHistory() =>
        ([.. _libraryHistory], _libraryHistoryIndex);

    internal void RestoreLibraryHistory(IReadOnlyList<string?> history, int index)
    {
        _libraryHistory.Clear();
        foreach (string? entry in history)
        {
            _libraryHistory.Add(entry);
        }

        if (_libraryHistory.Count == 0)
        {
            _libraryHistory.Add(null);
        }

        _libraryHistoryIndex = Math.Clamp(index, 0, _libraryHistory.Count - 1);
        if (_browseFolder is { } currentFolder &&
            !_library.IsRecentPath(currentFolder) &&
            (!_library.ContainsPath(currentFolder) || !Directory.Exists(currentFolder)))
        {
            _libraryHistory.Clear();
            _libraryHistory.Add(null);
            _libraryHistoryIndex = 0;
        }
    }

    internal void SwitchToTransferredLibrary(IReadOnlyList<string?> history, int index, bool focus = false)
    {
        CloseEditorSearchPane(focusEditor: false);
        ClearCoursewareAfterTransfer();
        if (Note is not null)
        {
            AttachNote(null);
        }
        EditorView.Visibility = Visibility.Collapsed;
        LibraryImportNotice.Visibility = Visibility.Collapsed;
        RestoreLibraryHistory(history, index);
        SetBatchSelection(false);
        ShowLibrary(focus);
    }

    internal PaneSessionSnapshot CaptureSessionSnapshot()
    {
        string? notePath = EditorView.Visibility == Visibility.Visible ? Note?.Path : null;
        string? documentPath = DocumentView.Visibility == Visibility.Visible ? _documentPath : null;
        int? documentPage = documentPath is not null && _pagedPreview is not null ? _pageNumber : null;
        return new PaneSessionSnapshot([.. _libraryHistory], _libraryHistoryIndex, notePath, documentPath, documentPage);
    }

    internal void SuspendForLibraryTransition()
    {
        SaveCurrentDocumentState(immediate: true);
        CloseEditorSearchPane(focusEditor: false);
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        _documentPath = null;
        _linkedNotesSnapshot = null;
        HasCurrentPageLinkedNotes = false;
        DocumentView.Visibility = Visibility.Collapsed;
        if (Note is not null)
        {
            AttachNote(null);
        }
        EditorView.Visibility = Visibility.Collapsed;
        LibraryView.Visibility = Visibility.Visible;
        _previewTimer.Stop();
        SetBatchSelection(false);
        LibraryEntries.ItemsSource = null;
    }

    internal void ResetToHome(bool focus = true)
    {
        LibraryImportNotice.Visibility = Visibility.Collapsed;
        _libraryHistory.Clear();
        _libraryHistory.Add(null);
        _libraryHistoryIndex = 0;
        SetBatchSelection(false);
        ShowLibrary(focus);
    }

    internal void RestoreSessionSnapshot(
        PaneSessionSnapshot snapshot,
        IReadOnlyList<PathRelocation>? relocations,
        bool focus = false)
    {
        LibraryImportNotice.Visibility = Visibility.Collapsed;
        _libraryHistory.Clear();
        foreach (string? entry in snapshot.History)
        {
            _libraryHistory.Add(PathRelocation.UpdatePath(relocations, entry));
        }

        if (_libraryHistory.Count == 0)
        {
            _libraryHistory.Add(null);
        }

        _libraryHistoryIndex = Math.Clamp(snapshot.HistoryIndex, 0, _libraryHistory.Count - 1);
        if (_browseFolder is { } currentFolder &&
            !_library.IsRecentPath(currentFolder) &&
            (!_library.ContainsPath(currentFolder) || !Directory.Exists(currentFolder)))
        {
            _libraryHistory.Clear();
            _libraryHistory.Add(null);
            _libraryHistoryIndex = 0;
        }

        SetBatchSelection(false);

        if (snapshot.NotePath is { } oldNotePath)
        {
            string targetNotePath = PathRelocation.UpdatePath(relocations, oldNotePath) ?? oldNotePath;
            if (File.Exists(targetNotePath))
            {
                OpenNoteFile(targetNotePath, focus: focus);
                return;
            }
        }
        else if (snapshot.DocumentPath is { } oldDocPath)
        {
            string targetDocPath = PathRelocation.UpdatePath(relocations, oldDocPath) ?? oldDocPath;
            if (File.Exists(targetDocPath))
            {
                OpenDocument(targetDocPath, focus: focus, page: snapshot.DocumentPage);
                return;
            }
        }

        ShowLibrary(focus);
    }

    internal void RefreshAfterLibraryChange(IReadOnlyList<PathRelocation>? relocations)
    {
        if (relocations is { Count: > 0 })
        {
            for (int index = 0; index < _libraryHistory.Count; index++)
                _libraryHistory[index] = PathRelocation.UpdatePath(relocations, _libraryHistory[index]);
        }

        if (_browseFolder is { } folder && !IsRecoveryView && !Directory.Exists(folder))
        {
            string? parent = Path.GetDirectoryName(folder);
            while (parent is not null && !Directory.Exists(parent))
                parent = Path.GetDirectoryName(parent);

            VisitLibraryFolder(parent is null || !_library.ContainsPath(parent) || NoteLibrary.SamePath(parent, _library.Root)
                ? null : parent);
        }

        if (Note is { } note)
        {
            if (File.Exists(note.Path))
            {
                RefreshNote(moved: relocations is { Count: > 0 });
                return;
            }

            bool focus = IsKeyboardFocusWithin;
            AttachNote(null);
            ShowLibrary(focus);
            return;
        }

        if (_documentPath is not null)
        {
            RefreshOpenDocument(relocations);
            return;
        }

        RefreshLibrary();
    }

    private void LibraryNew_Click(object sender, RoutedEventArgs e)
    {
        if (_browseFolder is null)
        {
            NewSubject_Click(sender, e);
        }
        else
        {
            OpenButtonMenu_Click(sender, e);
        }
    }

    private void EditorBack_Click(object sender, RoutedEventArgs e)
    {
        if (!Host.Panes.Any(pane => pane != this && pane.Note == Note) && !ConfirmAbandon())
        {
            return;
        }

        string? folder = _path is not null ? Path.GetDirectoryName(_path) : null;
        if (folder is not null && Directory.Exists(folder) && _library.ContainsPath(folder))
        {
            VisitLibraryFolder(folder);
        }

        AttachNote(null);
        EditorView.Visibility = Visibility.Collapsed;
        ShowLibrary();
    }

    private void LibraryEntry_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LibraryEntry entry } button)
            ActivateLibraryEntry(entry, ItemsControl.ContainerFromElement(LibraryEntries, button) as ListBoxItem);
    }

    private void LibraryEntries_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem { Content: LibraryEntry entry } row)
        {
            e.Handled = true;
            ActivateLibraryEntry(entry, row);
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && !IsRecoveryView)
        {
            if (e.Key == Key.X)
            {
                var targets = ClipboardTargetEntries(e.OriginalSource);
                if (targets.Length > 0)
                {
                    e.Handled = true;
                    SetLibraryClipboard(LibraryClipboardMode.Cut, targets, finishBatch: BatchSelection);
                }
            }
            else if (e.Key == Key.C)
            {
                var targets = ClipboardTargetEntries(e.OriginalSource);
                if (targets.Length > 0)
                {
                    e.Handled = true;
                    SetLibraryClipboard(LibraryClipboardMode.Copy, targets, finishBatch: BatchSelection);
                }
            }
            else if (e.Key == Key.V && CanPasteIntoCurrentView())
            {
                e.Handled = true;
                PasteLibraryItems(_browseFolder ?? _library.Root, isHome: _browseFolder is null);
            }
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None &&
                 Host.LibraryClipboard is { Mode: LibraryClipboardMode.Cut })
        {
            e.Handled = true;
            Host.LibraryClipboard = null;
            Host.NotifyLibraryChanged();
        }
    }

    private IReadOnlyList<LibraryEntry> ApplyCutHighlight(IReadOnlyList<LibraryEntry> entries)
    {
        if (Host.LibraryClipboard is not { Mode: LibraryClipboardMode.Cut, Entries.Count: > 0 } clipboard)
        {
            return entries;
        }

        return entries.Select(entry =>
            !entry.IsVirtual && !entry.IsRecovered &&
            clipboard.Entries.Any(cut => NoteLibrary.SamePath(cut.Path, entry.Path))
                ? entry with { IsCut = true }
                : entry).ToArray();
    }

    private LibraryEntry[] ClipboardTargetEntries(object? originalSource)
    {
        var selected = SelectedLibraryEntries().Where(entry => entry.CanManage).ToArray();
        if (selected.Length > 0)
        {
            return selected;
        }

        if (originalSource is DependencyObject dep &&
            ItemsControl.ContainerFromElement(LibraryEntries, dep) is ListBoxItem { Content: LibraryEntry { CanManage: true } focused })
        {
            return [focused];
        }

        return [];
    }

    private void ActivateLibraryEntry(LibraryEntry entry, ListBoxItem? row)
    {
        if (BatchSelection)
        {
            if (!entry.IsVirtual && row is not null)
                row.IsSelected = !row.IsSelected;
            return;
        }

        OpenLibraryEntry(entry);
    }

    private void OpenLibraryEntry(LibraryEntry entry)
    {
        if (entry.IsRecovered)
        {
            OpenRecoveryEntry(entry);
        }
        else if (entry.IsPage && NoteFiles.IsDocument(entry.Path))
        {
            OpenDocument(entry.Path);
        }
        else if (entry.IsPage)
        {
            OpenNoteFile(entry.Path);
        }
        else
        {
            NavigateLibrary(entry.Path);
        }
    }

    private void NewSubject_Click(object sender, RoutedEventArgs e) =>
        CreateLibraryFolder(_library.Root, Loc.Get("Str_Library_NewSubject"), Loc.Get("Str_Library_SubjectNamePrompt"));

    private void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_browseFolder is not null)
        {
            CreateLibraryFolder(_browseFolder, Loc.Get("Str_Library_NewFolder"), Loc.Get("Str_Library_FolderNamePrompt"));
        }
    }

    private void CreateLibraryFolder(string parent, string title, string prompt)
    {
        var dialog = new LibraryDialog(Host, title, prompt);
        if (dialog.ShowDialog() != true || dialog.Value is not { } name)
        {
            return;
        }

        try
        {
            _library.CreateFolder(parent, name);
            Host.NotifyLibraryChanged();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Format("Str_Library_ActionFailedFormat", title), error.Message);
        }
    }

    private void NewLibraryPage_Click(object sender, RoutedEventArgs e)
    {
        if (_browseFolder is not { } folder || sender is not MenuItem { Tag: string extension })
        {
            return;
        }

        var dialog = new LibraryDialog(Host, Loc.Get("Str_Library_NewFileTitle"),
            Loc.Format("Str_Library_FileNamePromptFormat", extension));
        if (dialog.ShowDialog() != true || dialog.Value is not { } name)
        {
            return;
        }

        try
        {
            _library.CreatePage(folder, name, extension);
            Host.NotifyLibraryChanged();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Library_NewFileFailedTitle"), error.Message);
        }
    }

    private void LibraryBackgroundMenu_Opened(object sender, RoutedEventArgs e)
    {
        BackgroundPasteMenuItem.IsEnabled = CanPasteIntoCurrentView();
    }

    private void LibraryItemMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        string? folderPath = menu.DataContext is LibraryEntry { IsActiveFolder: true } folder ? folder.Path : null;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Tag is "PasteIntoFolder")
            {
                item.IsEnabled = CanPasteInto(folderPath);
            }
        }
    }

    private bool CanPasteInto(string? destination, bool isHome = false)
    {
        if (Host.LibraryClipboard is not { Entries.Count: > 0 } clipboard)
        {
            return false;
        }

        if (isHome)
        {
            return clipboard.Entries.All(entry => !entry.IsPage);
        }

        if (destination is null || _library.IsRecentPath(destination))
        {
            return false;
        }

        if (NoteLibrary.SamePath(destination, _library.Root))
        {
            return clipboard.Entries.All(entry => entry.IsPage);
        }

        return true;
    }

    private bool CanPasteIntoCurrentView() =>
        _browseFolder is null ? CanPasteInto(null, isHome: true) : CanPasteInto(_browseFolder);

    private void OpenLibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry entry })
        {
            OpenLibraryEntry(entry);
        }
    }

    private void RenameLibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { CanManage: true } entry })
        {
            RenameLibraryEntry(entry);
        }
    }

    private void CutLibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { CanManage: true } entry })
        {
            SetLibraryClipboard(LibraryClipboardMode.Cut, [entry]);
        }
    }

    private void CopyLibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { CanManage: true } entry })
        {
            SetLibraryClipboard(LibraryClipboardMode.Copy, [entry]);
        }
    }

    private void PasteLibrary_Click(object sender, RoutedEventArgs e) =>
        PasteLibraryItems(_browseFolder ?? _library.Root, isHome: _browseFolder is null);

    private void PasteIntoFolderItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { IsActiveFolder: true } folder })
        {
            PasteLibraryItems(folder.Path);
        }
    }

    private void SetLibraryClipboard(LibraryClipboardMode mode, IReadOnlyList<LibraryEntry> entries, bool finishBatch = false)
    {
        var manageable = entries.Where(entry => entry.CanManage).ToArray();
        if (manageable.Length == 0)
        {
            return;
        }

        Host.LibraryClipboard = new LibraryClipboardData(mode, manageable);
        if (finishBatch)
        {
            SetBatchSelection(false);
        }

        Host.NotifyLibraryChanged();
    }

    private void PasteLibraryItems(string? destination, bool isHome = false)
    {
        if (!CanPasteInto(destination, isHome) || Host.LibraryClipboard is not { Entries.Count: > 0 } clipboard)
        {
            return;
        }

        var host = Host;
        string targetFolder = destination!;
        try
        {
            if (clipboard.Mode == LibraryClipboardMode.Cut)
            {
                if (clipboard.Entries.All(entry => NoteLibrary.SamePath(Path.GetDirectoryName(entry.Path)!, targetFolder)))
                {
                    host.LibraryClipboard = null;
                    host.NotifyLibraryChanged();
                    return;
                }

                var relocations = _library.MoveItems(
                    clipboard.Entries,
                    targetFolder,
                    path => host.FindOpenNote(path)?.Text);
                host.LibraryClipboard = null;
                host.NotifyLibraryChanged(relocations);
            }
            else
            {
                _library.CopyItems(
                    clipboard.Entries,
                    targetFolder,
                    path => host.FindOpenNote(path)?.Text);
                host.NotifyLibraryChanged();
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Library_PasteFailedTitle"), error.Message);
        }
    }

    private void ExportLibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LibraryEntry { IsActivePage: true } page })
        {
            return;
        }

        string path = page.Path;
        string extension = Path.GetExtension(path);
        string format = NoteFiles.IsMarkdown(path) ? "Markdown" : NoteFiles.TypeLabel(path);
        SaveFileFilter[] filters = [new(Loc.Format("Str_Library_ExportFileFilterFormat", format, extension), $"*{extension}", extension)];
        string? destination = NativeSaveFileDialog.Show(
            Host,
            title: Loc.Get("Str_Library_ExportFileTitle"),
            fileName: Path.GetFileNameWithoutExtension(path),
            filters: filters);
        if (destination is null)
        {
            return;
        }

        try
        {
            _library.ExportPage(path, destination);
            Host.NotifyLibraryChanged();
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Library_ExportFailedTitle"), error.Message);
        }
    }

    private void DeleteLibraryItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryEntry { CanManage: true } entry })
        {
            DeleteLibraryItems([entry]);
        }
    }

    private void FinishLibraryOperation(bool finishBatch, IReadOnlyList<PathRelocation>? relocations = null)
    {
        if (finishBatch)
        {
            SetBatchSelection(false);
        }

        Host.NotifyLibraryChanged(relocations);
    }

    private void RenameLibraryEntry(LibraryEntry entry)
    {
        string current = entry.IsPage ? Path.GetFileNameWithoutExtension(entry.Name) : entry.Name;
        string prompt = entry.IsPage
            ? Loc.Format("Str_Library_FileNamePromptFormat", Path.GetExtension(entry.Name))
            : Loc.Get("Str_Library_NewNamePrompt");
        var dialog = new LibraryDialog(Host, Loc.Get("Str_Common_Rename"), prompt, current);
        if (dialog.ShowDialog() != true || dialog.Value is not { } name)
        {
            return;
        }

        try
        {
            var relocations = _library.Rename(entry, name);
            if (relocations is not null)
            {
                Host.NotifyLibraryChanged(relocations);
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Library_RenameFailedTitle"), error.Message);
        }
    }

    public static readonly DependencyProperty BatchSelectionProperty = DependencyProperty.Register(
        nameof(BatchSelection), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool BatchSelection
    {
        get => (bool)GetValue(BatchSelectionProperty);
        private set => SetValue(BatchSelectionProperty, value);
    }

    private bool _updatingBatchSelection;

    private LibraryEntry[] SelectableLibraryEntries() => LibraryEntries.Items
        .OfType<LibraryEntry>().Where(entry => !entry.IsVirtual).ToArray();

    private LibraryEntry[] SelectedLibraryEntries() => LibraryEntries.SelectedItems
        .OfType<LibraryEntry>().Where(entry => !entry.IsVirtual).ToArray();

    private void BatchSelection_Click(object sender, RoutedEventArgs e) => SetBatchSelection(!BatchSelection);

    private void BatchSelectAll_Click(object sender, RoutedEventArgs e)
    {
        var selectable = SelectableLibraryEntries();
        if (selectable.Length == 0)
        {
            BatchSelectAllCheckBox.IsChecked = false;
            return;
        }

        bool selectAll = SelectedLibraryEntries().Length < selectable.Length;
        _updatingBatchSelection = true;
        try
        {
            LibraryEntries.UnselectAll();
            if (selectAll)
            {
                foreach (var entry in selectable)
                    LibraryEntries.SelectedItems.Add(entry);
            }
        }
        finally
        {
            _updatingBatchSelection = false;
        }

        UpdateBatchControls();
    }

    private void SetBatchSelection(bool enabled)
    {
        bool returnFocusToToggle = !enabled && BatchToolbar.IsKeyboardFocusWithin;
        BatchSelection = enabled;
        _updatingBatchSelection = true;
        try
        {
            LibraryEntries.UnselectAll();
        }
        finally
        {
            _updatingBatchSelection = false;
        }
        UpdateBatchControls();
        if (returnFocusToToggle)
            BatchToggleButton.Focus();
    }

    private void LibraryEntries_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingBatchSelection)
            return;

        if (BatchSelection)
        {
            var virtualSelected = LibraryEntries.SelectedItems.OfType<LibraryEntry>().Where(entry => entry.IsVirtual).ToArray();
            if (virtualSelected.Length > 0)
            {
                _updatingBatchSelection = true;
                try
                {
                    foreach (var item in virtualSelected)
                        LibraryEntries.SelectedItems.Remove(item);
                }
                finally
                {
                    _updatingBatchSelection = false;
                }
            }
        }

        UpdateBatchControls();
    }

    private void UpdateBatchControls()
    {
        if (BatchToolbar is null || LibraryEntries is null)
        {
            return;
        }

        string action = BatchSelection
            ? Loc.Get("Str_Library_ExitMultiSelect")
            : Loc.Get("Str_Library_MultiSelect");
        AutomationProperties.SetName(BatchToggleButton, action);
        BatchToolbar.Visibility = BatchSelection ? Visibility.Visible : Visibility.Collapsed;
        int total = SelectableLibraryEntries().Length;
        int count = SelectedLibraryEntries().Length;
        if (BatchSelectAllCheckBox is not null)
        {
            BatchSelectAllCheckBox.IsEnabled = total > 0;
            BatchSelectAllCheckBox.IsChecked = total == 0 || count == 0
                ? false
                : count == total ? true : null;
        }
        SelectionCount.Text = Loc.Format("Str_Library_SelectedCountFormat", count);
        bool recent = IsRecoveryView;
        BatchCutButton.Visibility = BatchCopyButton.Visibility = BatchExportButton.Visibility =
            recent ? Visibility.Collapsed : Visibility.Visible;
        BatchRestoreButton.Visibility = recent ? Visibility.Visible : Visibility.Collapsed;
        BatchDeleteButton.Content = recent
            ? Loc.Get("Str_Library_BatchPurge")
            : Loc.Get("Str_Common_Delete");
        BatchCutButton.IsEnabled = BatchCopyButton.IsEnabled = BatchDeleteButton.IsEnabled =
            BatchExportButton.IsEnabled = BatchRestoreButton.IsEnabled = count > 0;
    }

    private void BatchCut_Click(object sender, RoutedEventArgs e) =>
        SetLibraryClipboard(LibraryClipboardMode.Cut, SelectedLibraryEntries(), finishBatch: true);

    private void BatchCopy_Click(object sender, RoutedEventArgs e) =>
        SetLibraryClipboard(LibraryClipboardMode.Copy, SelectedLibraryEntries(), finishBatch: true);

    private void BatchDelete_Click(object sender, RoutedEventArgs e)
    {
        if (IsRecoveryView)
            PurgeLibraryEntries(SelectedLibraryEntries(), finishBatch: true);
        else
            DeleteLibraryItems(SelectedLibraryEntries(), finishBatch: true);
    }

    private void BatchExport_Click(object sender, RoutedEventArgs e)
    {
        var entries = SelectedLibraryEntries();
        if (entries.Length == 0)
        {
            return;
        }

        var dialog = new OpenFolderDialog { Title = Loc.Get("Str_Library_SelectExportFolderTitle") };
        if (dialog.ShowDialog(Host) == true)
        {
            ExportLibraryBatch(entries, dialog.FolderName);
        }
    }

    private void ExportLibraryBatch(IReadOnlyList<LibraryEntry> entries, string destination)
    {
        try
        {
            _library.ExportItems(entries, destination);
            FinishLibraryOperation(finishBatch: true);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Library_ExportFailedTitle"), error.Message);
        }
    }

    private void DeleteLibraryItems(IReadOnlyList<LibraryEntry> entries, bool finishBatch = false)
    {
        if (entries.Count == 0)
        {
            return;
        }

        string confirmMsg = entries.Count == 1
            ? Loc.Format("Str_Library_DeleteSingleMsgFormat", entries[0].Name)
            : Loc.Format("Str_Library_DeleteMultiMsgFormat", entries.Count);
        if (!ConfirmDialog.Show(Host, Loc.Get("Str_Library_DeleteItemsTitle"), confirmMsg,
                confirmText: Loc.Get("Str_Common_Delete"), isDanger: true))
        {
            return;
        }

        try
        {
            var asked = new HashSet<NoteBuffer>();
            foreach (var pane in Host.Panes)
            {
                if (pane.Note is { HasChanges: true } note &&
                    entries.Any(entry => NoteLibrary.IsAtOrBelow(note.Path, entry.Path)) &&
                    asked.Add(note) && !pane.ConfirmAbandon())
                {
                    return;
                }
            }

            _library.DeleteItems(entries);
            FinishLibraryOperation(finishBatch);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Library_DeleteFailedTitle"), error.Message);
        }
    }
}
