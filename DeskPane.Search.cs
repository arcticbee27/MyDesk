using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace MyDesk;

public partial class DeskPane
{
    public static readonly DependencyProperty EditorSearchOpenProperty = DependencyProperty.Register(
        nameof(EditorSearchOpen), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool EditorSearchOpen
    {
        get => (bool)GetValue(EditorSearchOpenProperty);
        private set => SetValue(EditorSearchOpenProperty, value);
    }

    private EditorSearchPane? _editorSearchPane;
    private double _minimumEditorSearchColumn = 220;
    private GridLength _editorSearchWidth = new(300);

    private void Search_Click(object sender, RoutedEventArgs e) => ShowLibrarySearch();

    private void EditorSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editorSearchPane is not null)
            CloseEditorSearchPane(focusEditor: true);
        else
            ShowEditorSearch();
    }

    private void Search_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        if (EditorView.Visibility == Visibility.Visible && Note is not null)
            ShowEditorSearch();
        else
            ShowLibrarySearch(global: e.Parameter is "Global");
    }

    private void EditorView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && _markdown && !Editor.IsReadOnly)
        {
            Key key = ResolveEffectiveKey(e);
            if (key == Key.L)
            {
                e.Handled = true;
                OpenInsertCoursewareLinkDialog();
                return;
            }
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && _markdown)
        {
            Key key = ResolveEffectiveKey(e);
            if (key == Key.O)
            {
                e.Handled = true;
                ToggleOutline();
                return;
            }
            if (key is Key.D1 or Key.NumPad1)
            {
                e.Handled = true;
                SetEditMode(MarkdownEditMode.InstantRender, saveState: true, focusEditor: true);
                return;
            }
            if (key is Key.D2 or Key.NumPad2)
            {
                e.Handled = true;
                SetEditMode(MarkdownEditMode.Source, saveState: true, focusEditor: true);
                return;
            }
            if (key is Key.D3 or Key.NumPad3)
            {
                e.Handled = true;
                SetEditMode(MarkdownEditMode.SplitPreview, saveState: true, focusEditor: true);
                return;
            }
        }

        if (e.Key == Key.Escape && TryCloseFloatingOutlineOnEscape())
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F3 && _editorSearchPane is { IsKeyboardFocusWithin: false } pane)
        {
            e.Handled = true;
            pane.StepNoteMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1,
                focusEditor: Editor.IsKeyboardFocusWithin || InstantEditor.IsKeyboardFocusWithin);
        }
    }

    private Dictionary<string, string> OpenNotesSnapshot() => Host.Panes
        .Select(pane => pane.Note).OfType<NoteBuffer>()
        .DistinctBy(note => note.Path, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(note => note.Path, note => note.Text, StringComparer.OrdinalIgnoreCase);

    private string? SearchFolder(string? file)
    {
        string? folder = file is null ? _browseFolder : Path.GetDirectoryName(file);
        if (folder is not null && (!_library.ContainsPath(folder) || _library.IsRecentPath(folder)))
            return null;
        return folder;
    }

    private void ShowLibrarySearch(bool global = false)
    {
        var host = Host;
        string? folder = SearchFolder(_documentPath);
        var scope = global || folder is null ? LibrarySearchScope.Global : LibrarySearchScope.Folder;
        var dialog = new LibrarySearchWindow(host, OpenNotesSnapshot(), scope, folder);
        bool selected = dialog.ShowDialog() == true;
        if (selected && dialog.SelectedHit is { } hit)
            OpenSearchHit(hit, dialog.Query);
    }

    private void ShowEditorSearch()
    {
        if (Note is not { } note)
            return;

        if (_editorSearchPane is { } existing)
        {
            existing.Activate(note.Path);
            return;
        }

        var pane = new EditorSearchPane(_library, Host.EditorSearchHistory, () => Note?.Text ?? "",
            ApplyEditorBatchReplace, note.Path);
        pane.Loaded += (_, _) =>
        {
            if (_editorSearchPane == pane && IsKeyboardFocusWithin && Host.IsActive)
                pane.FocusInput();
        };
        pane.HitActivated += (hit, query, focusEditor) =>
            SelectSearchText(hit.Entry.Path, hit.TextOffset, query, focusEditor);
        pane.CloseRequested += (_, _) => CloseEditorSearchPane(focusEditor: true);
        _editorSearchPane = pane;
        EditorSearchSplitter.Visibility = Visibility.Visible;
        EditorSearchGutterColumn.Width = new GridLength(9);
        EditorSearchColumn.MinWidth = _minimumEditorSearchColumn;
        EditorSearchColumn.Width = _editorSearchWidth;
        EditorSearchHost.Content = pane;
        EditorSearchOpen = true;
        UpdateOutlinePresentation();
    }

    private int ApplyEditorBatchReplace(IReadOnlyList<LibrarySearchHit> hits, string query, string replacement)
    {
        if (Note is null || query.Length == 0 || hits.Count == 0)
            return 0;

        string text = Editor.Text;
        var validOffsets = new List<int>(hits.Count);
        int previousStart = text.Length + 1;
        foreach (int offset in hits.Select(hit => hit.TextOffset).OfType<int>().Distinct().OrderDescending())
        {
            if (offset >= 0 && offset + query.Length <= text.Length &&
                offset + query.Length <= previousStart &&
                text.AsSpan(offset, query.Length).Equals(query.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                validOffsets.Add(offset);
                previousStart = offset;
            }
        }

        if (validOffsets.Count == 0)
            return 0;

        int firstOffset = validOffsets[^1];
        if (IsInstantRenderMode)
        {
            var sb = new System.Text.StringBuilder(text);
            foreach (int offset in validOffsets)
            {
                sb.Remove(offset, query.Length);
                sb.Insert(offset, replacement);
            }

            string updated = sb.ToString();
            int nextCaret = Math.Clamp(firstOffset + replacement.Length, 0, updated.Length);
            Note.SetText(updated, recordEdit: true, caretBefore: GetActiveCaretIndex(), caretAfter: nextCaret, allowCoalesce: false);
            _loading = true;
            try
            {
                Editor.Text = updated;
                Editor.Select(nextCaret, 0);
            }
            finally
            {
                _loading = false;
            }

            InstantEditor.SyncFromSource(updated, Note.Path, nextCaret, 0, preserveActiveEditor: false, focusActive: false);
            Host.NotifyNoteChanged(Note);
            UpdateCaretStatus();
            RefreshUndoButtons();
            return validOffsets.Count;
        }

        double verticalOffset = Editor.VerticalOffset;
        Editor.BeginChange();
        try
        {
            foreach (int offset in validOffsets)
            {
                Editor.Select(offset, query.Length);
                Editor.SelectedText = replacement;
            }
        }
        finally
        {
            Editor.EndChange();
        }

        int caret = Math.Clamp(firstOffset + replacement.Length, 0, Editor.Text.Length);
        Editor.Select(caret, 0);
        Editor.ScrollToVerticalOffset(verticalOffset);
        return validOffsets.Count;
    }

    private void UpdateEditorSearchContext(string notePath)
    {
        _editorSearchPane?.UpdateContext(notePath);
    }

    private void CloseEditorSearchPane(bool focusEditor = false)
    {
        if (_editorSearchPane is not { } pane)
            return;

        if (EditorSearchColumn.Width.Value > 0)
            _editorSearchWidth = EditorSearchColumn.Width;

        _editorSearchPane = null;
        pane.Close();
        EditorSearchHost.Content = null;
        EditorSearchSplitter.Visibility = Visibility.Collapsed;
        EditorSearchGutterColumn.Width = new GridLength(0);
        EditorSearchColumn.MinWidth = 0;
        EditorSearchColumn.Width = new GridLength(0);
        EditorSearchOpen = false;
        UpdateOutlinePresentation();
        if (focusEditor && EditorView.Visibility == Visibility.Visible)
            FocusEditor();
    }

    private void OpenSearchHit(LibrarySearchHit hit, string query, bool focusEditor = true)
    {
        var entry = hit.Entry;
        if (string.Equals(Note?.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (hit.TextOffset is not null)
                SelectSearchText(entry.Path, hit.TextOffset, query, focusEditor);
            else if (focusEditor)
                FocusEditor();
            return;
        }

        if (!_library.ContainsPath(entry.Path) || (entry.IsPage ? !File.Exists(entry.Path) : !Directory.Exists(entry.Path)))
        {
            ShowError(Loc.Get("Str_Search_OpenResultFailedTitle"), Loc.Get("Str_Search_OpenResultMissingMsg"));
            return;
        }

        if (Note is { } note && !Host.Panes.Any(pane => pane != this && pane.Note == note) && !ConfirmAbandon())
            return;

        CloseEditorSearchPane();
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        _documentPath = null;
        _linkedNotesSnapshot = null;
        HasCurrentPageLinkedNotes = false;
        DocumentView.Visibility = Visibility.Collapsed;
        if (Note is not null)
            AttachNote(null);
        VisitLibraryFolder(entry.IsPage ? Path.GetDirectoryName(entry.Path) : entry.Path);
        SetBatchSelection(false);
        ShowLibrary(focus: !entry.IsPage);

        if (entry.IsPage && NoteFiles.IsDocument(entry.Path))
        {
            OpenDocument(entry.Path, page: hit.Page);
        }
        else if (entry.IsPage)
        {
            OpenNoteFile(entry.Path, skipPositionRestore: true);
            SelectSearchText(entry.Path, hit.TextOffset, query, focusEditor);
        }
    }

    private void SelectSearchText(string path, int? offset, string query, bool focusEditor = true)
    {
        if (offset is not { } start || start < 0 || query.Length == 0 ||
            !string.Equals(Note?.Path, path, StringComparison.OrdinalIgnoreCase))
            return;

        string text = Editor.Text;
        int index = start <= text.Length - query.Length &&
            text.AsSpan(start, query.Length).Equals(query.AsSpan(), StringComparison.OrdinalIgnoreCase)
            ? start : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return;

        if (IsInstantRenderMode)
        {
            InstantEditor.NavigateToSourceOffset(index, query.Length, focusEditor: focusEditor, activateBlock: true);
            SyncAfterProgrammaticEditorJump(index);
            return;
        }

        if (focusEditor)
            FocusEditor();
        Editor.Select(index, query.Length);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (EditorView.IsVisible && string.Equals(Note?.Path, path, StringComparison.OrdinalIgnoreCase) &&
                Editor.SelectionStart == index && Editor.SelectionLength == query.Length)
            {
                Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(index));
                SyncAfterProgrammaticEditorJump(index);
            }
        }));
    }
}
