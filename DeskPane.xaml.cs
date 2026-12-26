using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MyDesk;

public partial class DeskPane : UserControl
{
    public static readonly DependencyProperty IsSplitModeProperty = DependencyProperty.Register(
        nameof(IsSplitMode), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool IsSplitMode
    {
        get => (bool)GetValue(IsSplitModeProperty);
        private set => SetValue(IsSplitModeProperty, value);
    }

    public static readonly DependencyProperty SettingsButtonVisibilityProperty = DependencyProperty.Register(
        nameof(SettingsButtonVisibility), typeof(Visibility), typeof(DeskPane), new PropertyMetadata(Visibility.Visible));

    public Visibility SettingsButtonVisibility
    {
        get => (Visibility)GetValue(SettingsButtonVisibilityProperty);
        internal set => SetValue(SettingsButtonVisibilityProperty, value);
    }

    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly MarkdownPreview _renderer = new();
    internal NoteBuffer? Note { get; private set; }
    private MainWindow Host => (MainWindow)Window.GetWindow(this);
    private string? _path => Note?.Path;
    private bool _markdown => _path is not null && NoteFiles.IsMarkdown(_path);
    internal bool IsMarkdownNote => _markdown;
    internal bool IsEditorReadOnly => Editor.IsReadOnly;
    private bool _showPreview = true;
    private bool _loading;
    private double _minimumEditorColumn = 225;

    public DeskPane()
    {
        InitializeComponent();
        InitializeMarkdownEditing();
        InitializeInstantEditor();
        InitializeNavigation();
        // Always use unified local-diff coalescing undo in NoteBuffer across single/split panes and all 3 modes.
        Editor.IsUndoEnabled = false;
        Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo,
            (_, _) => StepUndo(redo: false), (_, e) => e.CanExecute = Note?.CanUndo == true));
        Editor.CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo,
            (_, _) => StepUndo(redo: true), (_, e) => e.CanExecute = Note?.CanRedo == true));
        _previewTimer.Tick += RenderPreview;
        Loaded += (_, _) =>
        {
            string version = Host.VersionText;
            LibraryVersionLabel.Text = version;
            LibraryVersionLabel.Visibility = version.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Note is null && _documentPath is null)
            {
                ShowLibrary(focus: false);
            }
        };
    }

    internal void RefreshLocalizedStrings()
    {
        string splitLabel = IsSplitMode ? Loc.Get("Str_Common_ExitSplit") : Loc.Get("Str_Common_Split");
        SplitButton.ToolTip = splitLabel;
        System.Windows.Automation.AutomationProperties.SetName(SplitButton, splitLabel);
        DocumentSplitButton.ToolTip = splitLabel;
        System.Windows.Automation.AutomationProperties.SetName(DocumentSplitButton, splitLabel);

        if (LibraryView.Visibility == Visibility.Visible)
        {
            RefreshLibrary(forceRefresh: true);
        }
        else
        {
            UpdateLibraryBreadcrumbs();
        }

        if (Note is not null)
        {
            RefreshLabels();
            UpdateCaretStatus();
            if (_markdown)
            {
                _renderer.ResetIncrementalState();
                if (IsInstantRenderMode)
                {
                    InstantEditor.RefreshThemeVisuals();
                }
                else if (_showPreview)
                {
                    RenderPreviewNow();
                }
            }
            _editorSearchPane?.RefreshLocalizedStrings();
        }

        if (DocumentView.Visibility == Visibility.Visible)
        {
            RefreshDocumentLocalizedStrings();
        }
    }

    internal void PrepareSplit()
    {
        IsSplitMode = true;
        string exitSplit = Loc.Get("Str_Common_ExitSplit");
        SplitButton.ToolTip = exitSplit;
        System.Windows.Automation.AutomationProperties.SetName(SplitButton, exitSplit);
        DocumentSplitButton.ToolTip = exitSplit;
        System.Windows.Automation.AutomationProperties.SetName(DocumentSplitButton, exitSplit);
        LibraryToolbar.Padding = new Thickness(12, 10, 12, 4);
        LibraryCard.Margin = new Thickness(12, 8, 12, 14);
        LibraryCard.Padding = new Thickness(16, 16, 16, 16);
        LibraryVersionLabel.Visibility = Visibility.Collapsed;
        EditorColumn.MinWidth = _minimumEditorColumn = 120;
        EditorWorkspaceColumn.MinWidth = 120;
        _minimumEditorSearchColumn = 150;
        _editorSearchWidth = new GridLength(0.65, GridUnitType.Star);
        if (_editorSearchPane is not null)
        {
            EditorSearchColumn.MinWidth = _minimumEditorSearchColumn;
            EditorSearchColumn.Width = _editorSearchWidth;
        }
        UpdatePreviewLayout();
        UpdateOutlinePresentation();
        UpdateEditorToolbarLayout();
        if (Note is not null)
        {
            RefreshUndoButtons();
        }
    }

    internal void LeaveSplit()
    {
        IsSplitMode = false;
        string split = Loc.Get("Str_Common_Split");
        SplitButton.ToolTip = split;
        System.Windows.Automation.AutomationProperties.SetName(SplitButton, split);
        DocumentSplitButton.ToolTip = split;
        System.Windows.Automation.AutomationProperties.SetName(DocumentSplitButton, split);
        LibraryToolbar.Padding = new Thickness(24, 14, 24, 6);
        LibraryCard.Margin = new Thickness(24, 10, 24, 22);
        LibraryCard.Padding = new Thickness(26, 22, 26, 22);
        LibraryVersionLabel.Visibility = Host.VersionText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EditorColumn.MinWidth = _minimumEditorColumn = 225;
        EditorWorkspaceColumn.MinWidth = 180;
        _minimumEditorSearchColumn = 220;
        _editorSearchWidth = new GridLength(300);
        if (_editorSearchPane is not null)
        {
            EditorSearchColumn.MinWidth = _minimumEditorSearchColumn;
            EditorSearchColumn.Width = _editorSearchWidth;
        }
        UpdatePreviewLayout();
        UpdateOutlinePresentation();
        UpdateEditorToolbarLayout();
        RefreshUndoButtons();
        if (EditorView.Visibility == Visibility.Visible)
            Host.SetPaneTitle($"MyDesk · {GetWindowFileTitle()}");
        else if (DocumentView.Visibility == Visibility.Visible)
            Host.SetPaneTitle($"MyDesk — {DocumentName.Text}");
        else
            Host.SetPaneTitle(_browseFolder is null ? $"MyDesk · {Loc.Get("Str_Library_Subjects")}" : $"MyDesk · {LibraryHeading.Text}");
    }

    private void Split_Click(object sender, RoutedEventArgs e) => Host.ToggleSplit(this);

    private void Settings_Click(object sender, RoutedEventArgs e) => Host.OpenSettings((Button)sender);

    private void FocusEditor()
    {
        if (IsInstantRenderMode)
            InstantEditor.FocusEditor();
        else
            Editor.Focus();
    }

    private void Pane_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsKeyboardFocusWithin)
            return;

        var previousFocus = Keyboard.FocusedElement;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible && IsMouseOver && Window.GetWindow(this) is { IsActive: true } &&
                ReferenceEquals(Keyboard.FocusedElement, previousFocus))
                FocusCurrentView();
        }));
    }

    internal void FocusCurrentView()
    {
        if (EditorView.IsVisible)
            FocusEditor();
        else if (DocumentView.IsVisible)
            FocusDocument();
        else
            LibraryEntries.Focus();
    }

    private void OpenNoteFile(string path, bool skipPositionRestore = false, bool focus = true)
    {
        try
        {
            if (!NoteFiles.IsEditable(path))
            {
                throw new IOException(Loc.Get("Str_Library_ErrSelectMdOrTxtExt"));
            }

            _skipNextPositionRestore = skipPositionRestore;
            var note = Host.FindOpenNote(path);
            if (note is null)
            {
                var content = NoteFiles.Read(path);
                note = new(path, content.Text, content.Encoding, content.LineEnding);
            }
            AttachNote(note);
            ShowEditor(focus);
        }
        catch (Exception error) when (IsFileError(error))
        {
            _skipNextPositionRestore = false;
            ShowError(Loc.Get("Str_Editor_OpenFileFailedTitle"), error.Message);
        }
    }

    internal void AttachTransferredNote(
        NoteBuffer note,
        DocumentPaneState? state,
        bool focus = false,
        bool preserveLibraryHistory = false)
    {
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        _documentPath = null;
        _linkedNotesSnapshot = null;
        HasCurrentPageLinkedNotes = false;
        DocumentView.Visibility = Visibility.Collapsed;

        if (!preserveLibraryHistory)
        {
            string? folder = Path.GetDirectoryName(note.Path);
            if (folder is not null && Directory.Exists(folder) && _library.ContainsPath(folder))
            {
                VisitLibraryFolder(folder);
            }
        }

        if (state is not null && Window.GetWindow(this) is MainWindow host)
        {
            host.DocumentStates.SetState(note.Path, PaneSlot, state, immediate: false);
        }

        AttachNote(note);
        ShowEditor(focus);
    }

    internal void ClearNoteAfterTransfer()
    {
        CloseEditorSearchPane(focusEditor: false);
        AttachNote(null);
        EditorView.Visibility = Visibility.Collapsed;
    }

    internal void OpenNoteAndJump(string path, int textOffset, int length, bool focus = true)
    {
        if (Note is { } open && NoteLibrary.SamePath(open.Path, path))
        {
            JumpToSourceLocation(textOffset, length, focus);
            return;
        }

        CloseEditorSearchPane(focusEditor: false);
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        _documentPath = null;
        _linkedNotesSnapshot = null;
        HasCurrentPageLinkedNotes = false;
        DocumentView.Visibility = Visibility.Collapsed;

        string? folder = Path.GetDirectoryName(path);
        if (folder is not null && Directory.Exists(folder) && _library.ContainsPath(folder))
        {
            VisitLibraryFolder(folder);
        }

        SetBatchSelection(false);
        OpenNoteFile(path, skipPositionRestore: true, focus: focus);
        JumpToSourceLocation(textOffset, length, focus);
    }

    internal void JumpToSourceLocation(int textOffset, int length, bool focus = true)
    {
        if (Note is not { } note)
        {
            return;
        }

        string text = Note.Text;
        int safeOffset = Math.Clamp(textOffset, 0, text.Length);
        int safeLen = Math.Clamp(length, 0, text.Length - safeOffset);
        string targetPath = note.Path;

        void PerformJump()
        {
            if (!EditorView.IsVisible || Note is null || !NoteLibrary.SamePath(Note.Path, targetPath))
            {
                return;
            }

            if (IsInstantRenderMode)
            {
                InstantEditor.NavigateToSourceOffset(safeOffset, safeLen, focusEditor: focus, activateBlock: false, scrollIntoView: true);
                SyncAfterProgrammaticEditorJump(safeOffset);
                return;
            }

            if (focus)
            {
                FocusEditor();
            }

            int currentOffset = Math.Clamp(safeOffset, 0, Editor.Text.Length);
            int currentLen = Math.Clamp(safeLen, 0, Editor.Text.Length - currentOffset);
            Editor.Select(currentOffset, currentLen);
            int lineIdx = Editor.GetLineIndexFromCharacterIndex(currentOffset);
            if (lineIdx >= 0)
            {
                Editor.ScrollToLine(lineIdx);
            }
            SyncAfterProgrammaticEditorJump(currentOffset);
        }

        if (!IsLoaded)
        {
            RoutedEventHandler? onLoaded = null;
            onLoaded = (_, _) =>
            {
                Loaded -= onLoaded;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PerformJump));
            };
            Loaded += onLoaded;
            return;
        }

        if (!IsInstantRenderMode)
        {
            if (focus)
            {
                FocusEditor();
            }
            Editor.Select(safeOffset, safeLen);
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(PerformJump));
    }

    internal void InsertCoursewareMarkdownLink(string markdownLink, bool focusEditor = true)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        int start = GetActiveSelectionStart();
        int len = GetActiveSelectionLength();
        ApplyEditorEdit(new TextEdit(start, len, markdownLink, start + markdownLink.Length, 0),
            renderPreviewImmediately: true);
        if (IsInstantRenderMode)
        {
            InstantEditor.SyncFromSource(Note?.Text ?? Editor.Text, _path, start + markdownLink.Length, 0,
                preserveActiveEditor: false, focusActive: focusEditor);
        }
        else if (focusEditor)
        {
            FocusEditor();
        }
    }

    internal void RefreshJumpSideVisuals()
    {
        if (Window.GetWindow(this) is MainWindow activeHost)
        {
            InstantEditor.CoursewareJumpSide = activeHost.DocumentStates.CoursewareJumpSide;
        }

        if (IsViewingDocument)
        {
            RefreshDocumentCitationLabels();
        }

        if (Note is not null && _markdown)
        {
            _renderer.ResetIncrementalState();
            if (IsInstantRenderMode)
            {
                InstantEditor.RefreshThemeVisuals();
            }
            else if (_showPreview)
            {
                SchedulePreview();
            }
        }
    }

    private void OnCoursewareLinkClicked(CoursewareLinkTarget target)
    {
        Host.OpenCoursewareFromNote(this, target.TargetPath, target.PageNumber);
    }

    private void Save_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        SaveNote();
        if (e.OriginalSource is Button)
            FocusEditor();
    }

    private void SaveAs_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        SaveNote(saveAs: true);
        if (e.OriginalSource is Button)
            FocusEditor();
    }

    private string? GetSaveDirectory(string? target)
    {
        if (target is not null)
        {
            return Path.GetDirectoryName(target);
        }

        string directory = _browseFolder ?? _library.Root;
        if (!Directory.Exists(directory))
        {
            directory = _library.Root;
        }
        try
        {
            return Directory.CreateDirectory(directory).FullName;
        }
        catch (Exception error) when (IsFileError(error))
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
    }

    private bool SaveNote(bool saveAs = false)
    {
        if (Note is not { } note)
        {
            return false;
        }

        string target = note.Path;
        if (saveAs)
        {
            SaveFileFilter[] filters =
            [
                new(Loc.Get("Str_Editor_FilterMarkdown"), "*.md", ".md"),
                new(Loc.Get("Str_Editor_FilterText"), "*.txt", ".txt")
            ];
            string? selected = NativeSaveFileDialog.Show(
                Host,
                title: Loc.Get("Str_Editor_SaveAsTitle"),
                fileName: Path.GetFileNameWithoutExtension(target),
                filters: filters,
                filterIndex: _markdown ? 1 : 2,
                initialDirectory: GetSaveDirectory(target));
            if (selected is null)
            {
                return false;
            }

            target = selected;
        }

        var targetNote = Host.FindOpenNote(target);
        var copied = new List<string>();
        try
        {
            if (!NoteFiles.IsEditable(target))
            {
                throw new IOException(Loc.Get("Str_Library_ErrUseMdOrTxtExt"));
            }
            if (targetNote is not null && targetNote != note && targetNote.HasChanges)
            {
                throw new IOException(Loc.Get("Str_Editor_ErrOtherPaneEditing"));
            }

            NoteFiles.CopyReferencedAssets(note.Path, target, note.Text, copied);
            NoteFiles.Write(target, note.Text, note.Encoding, note.LineEnding);
        }
        catch (Exception error) when (IsFileError(error))
        {
            NoteFiles.RemoveCopiedAssets(copied);
            ShowError(Loc.Get("Str_Editor_SaveFileFailedTitle"), error.Message);
            return false;
        }

        if (!string.Equals(note.Path, target, StringComparison.OrdinalIgnoreCase))
        {
            targetNote ??= new(target, note.Text, note.Encoding, note.LineEnding);
            targetNote.ResetToSaved(note.Text, note.Encoding, note.LineEnding);
            AttachNote(targetNote);
        }
        else
        {
            targetNote = note;
            note.MarkSaved();
        }

        Host.NotifyNoteChanged(targetNote);
        Host.NotifyLibraryChanged();
        return true;
    }

    private void AttachNote(NoteBuffer? note)
    {
        string? previousPath = Note?.Path;
        if (Note is not null && !ReferenceEquals(Note, note))
        {
            SaveCurrentDocumentState(immediate: true);
        }

        Note = note;
        _renderer.ClearImages();
        InstantEditor.ClearAndRelease();
        if (Window.GetWindow(this) is MainWindow activeHost)
        {
            InstantEditor.LibraryRoot = activeHost.Library.Root;
            InstantEditor.CoursewareJumpSide = activeHost.DocumentStates.CoursewareJumpSide;
        }
        if (!string.IsNullOrWhiteSpace(previousPath) &&
            !string.Equals(previousPath, note?.Path, StringComparison.OrdinalIgnoreCase) &&
            Window.GetWindow(this) is MainWindow host &&
            !host.Panes.Any(p => p != this && string.Equals(p.Note?.Path, previousPath, StringComparison.OrdinalIgnoreCase)))
        {
            SharedMarkdownParseCache.ReleaseDocument(previousPath);
            SharedMarkdownImageCache.ReleaseImagesUnderDirectory(Path.GetDirectoryName(previousPath));
        }

        _loading = true;
        Editor.IsUndoEnabled = false;
        Editor.Text = note?.Text ?? "";
        PrepareDocumentStateOnAttach(note);
        _loading = false;
        Preview.Document = null;
        UpdatePreviewLayout();
        RefreshLabels();
        UpdateCaretStatus();
        if (note is null)
        {
            CloseEditorSearchPane();
        }
        else
        {
            UpdateEditorSearchContext(note.Path);
            if (IsInstantRenderMode)
            {
                InstantEditor.SyncFromSource(note.Text, note.Path, Editor.SelectionStart, Editor.SelectionLength,
                    preserveActiveEditor: false, focusActive: false);
                var snapshot = SharedMarkdownParseCache.GetOrParse(note.Path, note.Text);
                _outlineItems = snapshot.Outline;
                _lineMap = snapshot.LineMap;
                _outlinePane?.UpdateHeadings(_outlineItems);
                SchedulePendingRestore();
            }
            else if (!_markdown || !_showPreview)
            {
                if (_markdown && OutlineOpen)
                {
                    RefreshOutlineOnly();
                }
                SchedulePendingRestore();
            }
        }

        if (Window.GetWindow(this) is MainWindow notifyHost)
        {
            notifyHost.RefreshDocumentCitationLabels();
        }
    }

    internal void RefreshNote(bool moved = false)
    {
        if (Note is not { } note)
        {
            return;
        }

        if (moved)
        {
            if (Window.GetWindow(this) is MainWindow activeHost)
            {
                InstantEditor.LibraryRoot = activeHost.Library.Root;
            }
            _renderer.ClearImages();
            UpdatePreviewLayout();
            UpdateEditorSearchContext(note.Path);
        }
        if (!string.Equals(Editor.Text, note.Text, StringComparison.Ordinal))
        {
            int start = GetActiveSelectionStart();
            int length = GetActiveSelectionLength();
            double offset = Editor.VerticalOffset;
            _loading = true;
            Editor.Text = note.Text;
            start = Math.Min(start, Editor.Text.Length);
            Editor.Select(start, Math.Min(length, Editor.Text.Length - start));
            Editor.ScrollToVerticalOffset(offset);
            _loading = false;

            if (IsInstantRenderMode)
            {
                InstantEditor.SyncFromSource(note.Text, note.Path, start, Math.Min(length, note.Text.Length - start),
                    preserveActiveEditor: false, focusActive: false);
            }
        }
        else if (moved && IsInstantRenderMode)
        {
            InstantEditor.SyncFromSource(note.Text, note.Path, GetActiveSelectionStart(), GetActiveSelectionLength(),
                preserveActiveEditor: false, focusActive: false);
        }

        RefreshLabels();
        if (_markdown && (_showPreview || OutlineOpen))
        {
            SchedulePreview();
        }
        _editorSearchPane?.NotifyNoteTextChanged();
    }

    internal bool ConfirmAbandon()
    {
        if (Note is not { HasChanges: true } note)
        {
            return true;
        }

        var response = ConfirmDialog.ShowThreeWay(
            Host,
            Loc.Get("Str_Editor_SaveChangesTitle"),
            Loc.Format("Str_Editor_SaveChangesMsgFormat", Path.GetFileName(note.Path)),
            primaryText: Loc.Get("Str_Common_Save"),
            secondaryText: Loc.Get("Str_Common_DontSave"),
            cancelText: Loc.Get("Str_Common_Cancel"));
        return response == ConfirmDialogResult.Secondary ||
            response == ConfirmDialogResult.Primary && SaveNote();
    }

    internal void ReleasePreviews()
    {
        CloseEditorSearchPane();
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        InstantEditor.ClearAndRelease();
        _renderer.ClearImages();
        if (!string.IsNullOrWhiteSpace(_path))
        {
            SharedMarkdownParseCache.ReleaseDocument(_path);
        }
        _previewTimer.Stop();
    }

    private void OpenButtonMenu_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (IsInstantRenderMode && InstantEditor.IsBlockEditing &&
            (ReferenceEquals(button, InsertMenuButton) || ReferenceEquals(button, MoreMenuButton)))
        {
            InstantEditor.BeginMenuInteraction(button.ContextMenu);
        }
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        StepUndo(redo: false);
        FocusEditor();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        StepUndo(redo: true);
        FocusEditor();
    }

    private void StepUndo(bool redo)
    {
        if (Note is not { } note)
        {
            return;
        }

        if (!note.Step(redo, out int restoredCaret))
        {
            return;
        }

        _loading = true;
        try
        {
            Editor.Text = note.Text;
            int safeCaret = Math.Clamp(restoredCaret, 0, Editor.Text.Length);
            Editor.Select(safeCaret, 0);
        }
        finally
        {
            _loading = false;
        }

        if (IsInstantRenderMode)
        {
            bool keepEditing = InstantEditor.IsBlockEditing;
            InstantEditor.SyncFromSource(note.Text, note.Path, restoredCaret, 0,
                preserveActiveEditor: false, focusActive: keepEditing);
        }

        Host.NotifyNoteChanged(note);
        UpdateCaretStatus();
        RefreshUndoButtons();
    }

    private void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.Get("Str_Editor_InsertLocalImageTitle"),
            Filter = Loc.Get("Str_Editor_ImageFileFilter")
        };
        bool accepted = dialog.ShowDialog(Host) == true;
        FocusEditor();
        if (!accepted || !EnsureSavedForImage())
        {
            return;
        }

        try
        {
            string name = Path.GetFileNameWithoutExtension(dialog.FileName);
            string path = NoteFiles.ImportImage(_path!, dialog.FileName);
            InsertImageReference(path, name);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Editor_InsertImageFailedTitle"), error.Message);
        }
    }

    private void Draw_Click(object sender, RoutedEventArgs e)
    {
        var drawing = new DrawingWindow { Owner = Host };
        bool accepted = drawing.ShowDialog() == true;
        FocusEditor();
        if (!accepted || drawing.Image is null || !EnsureSavedForImage())
        {
            return;
        }

        try
        {
            using var png = new MemoryStream(drawing.Image, writable: false);
            var reference = NoteFiles.AddImage(_path!, "drawing.png", png);
            InsertImageReference(reference, Loc.Get("Str_Editor_SketchAlt"));
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowError(Loc.Get("Str_Editor_InsertSketchFailedTitle"), error.Message);
        }
    }

    private void InsertImageReference(string path, string alt)
    {
        string text = Note?.Text ?? Editor.Text;
        int start = GetActiveSelectionStart();
        int len = GetActiveSelectionLength();
        string reference = NoteFiles.ImageReference(path, alt, _markdown);
        if (!_markdown)
        {
            int end = start + len;
            string before = start > 0 && text[start - 1] != '\n' ? Environment.NewLine : "";
            string after = end < text.Length && text[end] != '\r' && text[end] != '\n'
                ? Environment.NewLine : "";
            reference = before + reference + after;
        }

        InsertAtCursor(reference);
        if (_markdown)
        {
            if (IsInstantRenderMode)
            {
                InstantEditor.SyncFromSource(Note?.Text ?? Editor.Text, _path, start + reference.Length, 0,
                    preserveActiveEditor: false, focusActive: false);
            }
            else
            {
                RenderPreviewNow();
            }
        }
    }

    private bool EnsureSavedForImage()
    {
        if (_path is not null)
        {
            return true;
        }

        ConfirmDialog.ShowNotice(Host, Loc.Get("Str_Editor_InsertImageTitle"), Loc.Get("Str_Editor_SaveBeforeImageMsg"));
        return SaveNote();
    }

    private void InsertCode_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown || Editor.IsReadOnly)
        {
            return;
        }

        string language = (string)((MenuItem)sender).Tag;
        string text = Note?.Text ?? Editor.Text;
        var edit = MarkdownFormatHandler.WrapCodeBlock(
            text,
            GetActiveSelectionStart(),
            GetActiveSelectionLength(),
            Environment.NewLine,
            language);
        ApplyEditorEdit(edit, renderPreviewImmediately: true);
        FocusEditor();
    }

    private void InsertAtCursor(string text, int? caretOffset = null)
    {
        int start = GetActiveSelectionStart();
        int len = GetActiveSelectionLength();
        int nextCaret = start + (caretOffset ?? text.Length);
        ApplyEditorEdit(new TextEdit(start, len, text, nextCaret, 0), renderPreviewImmediately: true);
        FocusEditor();
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _isImeComposing || Note is not { } note || StatusLabel is null)
        {
            return;
        }

        if (_markdown && !Editor.IsReadOnly &&
            Environment.TickCount64 - _lastEditorPasteTick > 120 &&
            e.Changes.Count == 1)
        {
            var change = e.Changes.First();
            if (MarkdownAutoPairHandler.TryAdjustCaretIntoInsertedPair(
                Editor.Text, change.Offset, change.AddedLength, change.RemovedLength,
                Editor.SelectionStart, Editor.SelectionLength, out int pairCaret))
            {
                Editor.Select(pairCaret, 0);
            }
        }

        CommitSourceEditorText();
    }

    private void CommitSourceEditorText()
    {
        if (_loading || Note is not { } note || StatusLabel is null)
        {
            return;
        }

        if (string.Equals(note.Text, Editor.Text, StringComparison.Ordinal))
        {
            return;
        }

        note.SetText(Editor.Text, recordEdit: true, caretAfter: Editor.CaretIndex);
        Host.NotifyNoteChanged(note);
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RefreshUndoButtons));
    }

    private string GetWindowFileTitle()
    {
        string name = _path is null
            ? $"{Loc.Get("Str_Common_Untitled")}.{(_markdown ? "md" : "txt")}"
            : Path.GetFileName(_path);
        return Note?.HasChanges == true ? $"{name} *" : name;
    }

    private void ShowTransientStatus(string message)
    {
        if (StatusLabel is null)
        {
            return;
        }

        StatusLabel.Text = message;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (StatusLabel.Text == message)
            {
                bool changed = Note?.HasChanges == true;
                StatusLabel.Text = changed
                    ? Loc.Get("Str_Editor_UnsavedChanges")
                    : _path is null ? Loc.Get("Str_Editor_NotSaved") : Loc.Get("Str_Editor_Saved");
            }
        };
        timer.Start();
    }

    private void RefreshLabels()
    {
        string name = _path is null
            ? $"{Loc.Get("Str_Common_Untitled")}.{(_markdown ? "md" : "txt")}"
            : Path.GetFileName(_path);
        bool changed = Note?.HasChanges == true;
        FileLabel.Text = name;
        UnsavedDot.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        HasUnsavedChanges = changed;
        EditorTitleArea.ToolTip = _path is null ? name : $"{name}\n{_path}";
        if (EditorView.Visibility == Visibility.Visible)
            Host.SetPaneTitle($"MyDesk · {GetWindowFileTitle()}");
        StatusLabel.Text = changed
            ? Loc.Get("Str_Editor_UnsavedChanges")
            : _path is null ? Loc.Get("Str_Editor_NotSaved") : Loc.Get("Str_Editor_Saved");
        CountLabel.Text = Loc.Format("Str_Editor_TotalCountFormat", Editor.Text.EnumerateRunes().Count());
        RefreshUndoButtons();
        UpdateEditorToolbarLayout();
        UpdateStatusBarResponsive();
    }

    private void RefreshUndoButtons()
    {
        UndoButton.IsEnabled = Note?.CanUndo == true;
        RedoButton.IsEnabled = Note?.CanRedo == true;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (!_markdown)
        {
            return;
        }

        MarkdownEditMode next = EditMode == MarkdownEditMode.SplitPreview
            ? MarkdownEditMode.Source
            : MarkdownEditMode.SplitPreview;
        SetEditMode(next, saveState: true, focusEditor: true);
    }

    private void UpdatePreviewLayout()
    {
        ApplyEditModeLayout();
    }

    private void Preview_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && IsLoaded)
        {
            _scrollSync.InvalidateLayout();
            SchedulePreview();
        }
    }

    private void SchedulePreview()
    {
        _previewTimer.Stop();
        if (_markdown && (_showPreview || OutlineOpen) && EditorView.Visibility == Visibility.Visible)
        {
            _previewTimer.Interval = Editor.Text.Length > 25_000
                ? TimeSpan.FromMilliseconds(260)
                : TimeSpan.FromMilliseconds(180);
            _previewTimer.Start();
        }
    }

    private void RenderPreview(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        if (!_markdown)
        {
            return;
        }

        string text = Editor.Text;
        if (!_showPreview)
        {
            if (OutlineOpen)
            {
                RefreshOutlineOnly();
            }
            return;
        }

        EnsureScrollViewersAttached();
        bool empty = string.IsNullOrWhiteSpace(text);
        double previousOffset = _previewScroll?.VerticalOffset ?? 0;

        if (empty)
        {
            _renderer.ResetIncrementalState();
            Preview.Document = null;
            _outlineItems = [];
            _lineMap = ProcessedLineMap.BuildIdentity(text);
            _scrollSync.Clear();
            _outlinePane?.UpdateHeadings([]);
            SchedulePendingRestore();
            return;
        }

        var result = _renderer.RenderWithMetadata(
            text,
            _path,
            Math.Max(120, Preview.ActualWidth - 56),
            OpenPreviewImage,
            ResizePreviewImage,
            OnPreviewImageLayoutChanged,
            ShowTransientStatus,
            TogglePreviewTask,
            item => JumpToHeading(new MarkdownOutlineNode(item, 0, true)),
            existingDocument: Preview.Document,
            onImageDeleted: !Editor.IsReadOnly ? DeletePreviewImage : null,
            libraryRoot: _library.Root,
            onCoursewareLinkOpen: OnCoursewareLinkClicked,
            coursewareJumpSide: Host.DocumentStates.CoursewareJumpSide);

        _outlineItems = result.Outline;
        _lineMap = result.LineMap;
        _scrollSync.UpdateAnchors(result.Anchors);
        _outlinePane?.UpdateHeadings(_outlineItems);
        if (!ReferenceEquals(Preview.Document, result.Document))
        {
            Preview.Document = result.Document;
        }

        if (_pendingRestore is not null)
        {
            SchedulePendingRestore();
            return;
        }

        // Preserve reading position after re-render without jitter or bounce.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            EnsureScrollViewersAttached();
            if (_previewScroll is null || Preview.Document is null)
            {
                return;
            }

            if (previousOffset > 0)
            {
                _suppressPreviewScroll = true;
                try
                {
                    _previewScroll.ScrollToVerticalOffset(Math.Min(previousOffset, _previewScroll.ScrollableHeight));
                }
                finally
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _suppressPreviewScroll = false));
                }
            }

            UpdateActiveOutlineForLine(GetCurrentEditorTopSourceLine(), scrollIntoView: false);
        }));
    }

    private void ShowError(string title, string message) =>
        ConfirmDialog.ShowNotice(Host, title, message, isError: true);

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
