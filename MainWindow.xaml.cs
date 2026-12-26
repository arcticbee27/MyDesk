using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MyDesk;

internal enum LibraryClipboardMode
{
    Copy,
    Cut
}

internal sealed record LibraryClipboardData(LibraryClipboardMode Mode, IReadOnlyList<LibraryEntry> Entries);

public partial class MainWindow : Window
{
    internal LibraryStorageSettings StorageSettings { get; } = new();
    internal NoteLibrary Library { get; private set; }
    internal SearchHistory SearchHistory { get; private set; }
    internal SearchHistory EditorSearchHistory { get; private set; }
    internal DocumentStateStore DocumentStates { get; } = new();
    internal CoursewareLinkIndex CoursewareLinks { get; } = new();
    internal string VersionText { get; } = AppVersion.ReadLatest(AppContext.BaseDirectory);
    internal DocumentTextCache DocumentText { get; private set; } = new();
    internal LibraryClipboardData? LibraryClipboard { get; set; }
    private readonly DispatcherTimer _recoveryTimer = new() { Interval = TimeSpan.FromHours(1) };
    private DeskPane? _rightPane;
    private Button? _settingsEntry;
    private Action<IReadOnlyList<string>>? _entriesPurgedHandler;

    internal bool IsSplit => _rightPane is not null;
    internal DeskPane? GetOtherPane(DeskPane pane)
    {
        if (_rightPane is null)
        {
            return null;
        }
        return ReferenceEquals(pane, LeftPane) ? _rightPane : LeftPane;
    }
    internal IEnumerable<DeskPane> Panes
    {
        get
        {
            yield return LeftPane;
            if (_rightPane is not null)
                yield return _rightPane;
        }
    }

    public MainWindow()
    {
        _entriesPurgedHandler = paths => DocumentStates.RemovePaths(paths);
        Library = new(StorageSettings.CurrentRoot);
        SearchHistory = new(Library.Root, SearchHistory.LibraryFileName);
        EditorSearchHistory = new(Library.Root, SearchHistory.EditorFileName);
        Library.EntriesPurged += _entriesPurgedHandler;
        InitializeComponent();
        LeftPane.PaneSlot = 0;
        Rect workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        _recoveryTimer.Tick += (_, _) => RefreshRecovery();
        Loaded += (_, _) =>
        {
            RefreshRecovery();
            _recoveryTimer.Start();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(CheckInitialStorageStatus));
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(OnWindowMessage);
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmSettingChange = 0x001A;
        const int WmThemeChanged = 0x031A;
        if (message is WmSettingChange or WmThemeChanged)
        {
            var theme = ((App)Application.Current).Theme;
            if (theme.Mode == AppearanceMode.System)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(theme.Refresh));
        }
        return IntPtr.Zero;
    }

    internal void RefreshLocalizedStrings()
    {
        if (_rightPane is not null)
        {
            AutomationProperties.SetName(_rightPane, Loc.Get("Str_Common_RightPane"));
        }

        foreach (var pane in Panes)
        {
            pane.RefreshLocalizedStrings();
        }

        Settings.RefreshLocalizedStrings();
    }

    internal void OpenSettings(Button? entry)
    {
        _settingsEntry = entry;
        Workspace.Visibility = Visibility.Hidden;
        Settings.Visibility = Visibility.Visible;
        Settings.FocusSelectedMode();
    }

    internal void CloseSettings()
    {
        Settings.Visibility = Visibility.Collapsed;
        Workspace.Visibility = Visibility.Visible;
        if (_settingsEntry is { IsVisible: true } entry)
        {
            entry.Focus();
        }
        else
        {
            LeftPane.FocusCurrentView();
        }
        _settingsEntry = null;
    }

    internal bool EnsureAllNotesSavedOrConfirmed()
    {
        var checkedNotes = new HashSet<NoteBuffer>();
        foreach (var pane in Panes)
        {
            if (pane.Note is { } note && checkedNotes.Add(note) && !pane.ConfirmAbandon())
            {
                return false;
            }
        }
        return true;
    }

    internal async Task<bool> SwitchLibraryLocationAsync(string? newCustomPath)
    {
        string targetRoot = newCustomPath is null
            ? StorageSettings.DefaultRoot
            : LibraryStorageSettings.ValidateDirectoryForSwitch(newCustomPath);

        if (newCustomPath is null)
        {
            Directory.CreateDirectory(targetRoot);
            LibraryStorageSettings.ProbeWriteAccess(targetRoot);
        }

        if (NoteLibrary.SamePath(targetRoot, Library.Root) &&
            (newCustomPath is null) == !StorageSettings.IsCustom)
        {
            return false;
        }

        if (!EnsureAllNotesSavedOrConfirmed())
        {
            return false;
        }

        await SuspendWorkspaceForLibraryTransitionAsync();

        try
        {
            StorageSettings.SaveCustomPath(newCustomPath);
            ReplaceLibraryInstance(StorageSettings.CurrentRoot);
        }
        catch
        {
            bool focusWorkspace = Settings.Visibility != Visibility.Visible;
            foreach (var pane in Panes)
            {
                pane.ResetToHome(focus: focusWorkspace);
            }
            _recoveryTimer.Start();
            throw;
        }

        bool shouldFocus = Settings.Visibility != Visibility.Visible;
        foreach (var pane in Panes)
        {
            pane.ResetToHome(focus: shouldFocus);
        }

        RefreshRecovery();
        _recoveryTimer.Start();
        return true;
    }

    internal async Task<Dictionary<DeskPane, DeskPane.PaneSessionSnapshot>?> PrepareForLibraryMigrationAsync()
    {
        if (!EnsureAllNotesSavedOrConfirmed())
        {
            return null;
        }

        var snapshots = new Dictionary<DeskPane, DeskPane.PaneSessionSnapshot>();
        foreach (var pane in Panes)
        {
            snapshots[pane] = pane.CaptureSessionSnapshot();
        }

        await SuspendWorkspaceForLibraryTransitionAsync();
        return snapshots;
    }

    internal void CommitMigratedLibrary(
        string sourceRoot,
        string newRoot,
        bool updateStorageLocation,
        Dictionary<DeskPane, DeskPane.PaneSessionSnapshot> snapshots,
        bool preservePaneSession)
    {
        if (updateStorageLocation)
        {
            StorageSettings.SaveCustomPath(newRoot);
        }

        ReplaceLibraryInstance(StorageSettings.CurrentRoot);

        IReadOnlyList<PathRelocation> relocations = [new PathRelocation(sourceRoot, newRoot)];
        DocumentStates.ApplyRelocations(relocations);
        DocumentStates.SaveNow();

        bool shouldFocus = Settings.Visibility != Visibility.Visible;
        foreach (var pane in Panes)
        {
            if (preservePaneSession && snapshots.TryGetValue(pane, out var snapshot))
            {
                pane.RestoreSessionSnapshot(snapshot, relocations, focus: shouldFocus);
            }
            else
            {
                pane.ResetToHome(focus: shouldFocus);
            }
        }

        RefreshRecovery();
        _recoveryTimer.Start();
    }

    internal void RestoreAfterCancelledMigration(Dictionary<DeskPane, DeskPane.PaneSessionSnapshot> snapshots)
    {
        bool shouldFocus = Settings.Visibility != Visibility.Visible;
        foreach (var pane in Panes)
        {
            if (snapshots.TryGetValue(pane, out var snapshot))
            {
                pane.RestoreSessionSnapshot(snapshot, relocations: null, focus: shouldFocus);
            }
            else
            {
                pane.ResetToHome(focus: shouldFocus);
            }
        }

        RefreshRecovery();
        _recoveryTimer.Start();
    }

    private async Task SuspendWorkspaceForLibraryTransitionAsync()
    {
        _recoveryTimer.Stop();
        LibraryClipboard = null;

        foreach (var pane in Panes)
        {
            pane.SuspendForLibraryTransition();
        }

        DocumentStates.SaveNow();
        SharedMarkdownParseCache.ClearAll();
        SharedMarkdownImageCache.ClearAll();

        var previousCache = DocumentText;
        DocumentText = new DocumentTextCache();
        await previousCache.StopAndWaitAsync();
    }

    private void ReplaceLibraryInstance(string root)
    {
        if (_entriesPurgedHandler is not null)
        {
            Library.EntriesPurged -= _entriesPurgedHandler;
        }

        Library = new NoteLibrary(root);
        if (_entriesPurgedHandler is not null)
        {
            Library.EntriesPurged += _entriesPurgedHandler;
        }

        SearchHistory = new SearchHistory(Library.Root, SearchHistory.LibraryFileName);
        EditorSearchHistory = new SearchHistory(Library.Root, SearchHistory.EditorFileName);
        CoursewareLinks.InvalidateAll();
    }

    private async void CheckInitialStorageStatus()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (StorageSettings.IsCustom && !LibraryStorageSettings.IsDirectoryAccessible(Library.Root))
        {
            bool openSettings = ConfirmDialog.Show(
                this,
                Loc.Get("Str_Main_StorageInaccessibleTitle"),
                Loc.Format("Str_Main_StorageInaccessibleMsgFormat", Library.Root),
                confirmText: Loc.Get("Str_Main_GoToSettings"),
                cancelText: Loc.Get("Str_Main_HandleLater"),
                tone: ConfirmDialogTone.Error);
            if (openSettings)
            {
                OpenSettings(null);
            }
            return;
        }

        if (StorageSettings.GetMigratableLegacyPath(AppContext.BaseDirectory) is { } legacyPath)
        {
            var choice = ConfirmDialog.ShowThreeWay(
                this,
                Loc.Get("Str_Main_LegacyFoundTitle"),
                Loc.Format("Str_Main_LegacyFoundMsgFormat", StorageSettings.DefaultRoot, legacyPath),
                primaryText: Loc.Get("Str_Main_MigrateNow"),
                secondaryText: Loc.Get("Str_Main_DontAskAgain"),
                cancelText: Loc.Get("Str_Common_Later"),
                tone: ConfirmDialogTone.Question);

            if (choice == ConfirmDialogResult.Primary)
            {
                await RunLegacyMigrationAsync(legacyPath);
            }
            else if (choice == ConfirmDialogResult.Secondary)
            {
                StorageSettings.DismissLegacyPrompt();
            }
        }
    }

    internal async Task<bool> RunLegacyMigrationAsync(string legacyPath)
    {
        LibraryMigrationPlan plan;
        try
        {
            plan = await Task.Run(() => LibraryMigrator.Prepare(legacyPath, StorageSettings.DefaultRoot));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ConfirmDialog.ShowNotice(this, Loc.Get("Str_Main_CannotMigrateLegacyTitle"), error.Message, isError: true);
            return false;
        }

        var dialog = new LibraryMigrationDialog(
            this,
            plan,
            title: Loc.Get("Str_Main_MigrateLegacyTitle"),
            defaultDeleteSource: false,
            onCommitAfterCopy: () =>
            {
                StorageSettings.DismissLegacyPrompt();
                ReplaceLibraryInstance(StorageSettings.CurrentRoot);
                DocumentStates.ApplyRelocations([new PathRelocation(plan.SourceRoot, plan.ResolvedTarget)]);
                DocumentStates.SaveNow();
                bool shouldFocus = Settings.Visibility != Visibility.Visible;
                foreach (var pane in Panes)
                {
                    pane.ResetToHome(focus: shouldFocus);
                }
                RefreshRecovery();
                _recoveryTimer.Start();
            },
            prepareBeforeCopy: async () =>
            {
                if (!EnsureAllNotesSavedOrConfirmed())
                {
                    return false;
                }
                await SuspendWorkspaceForLibraryTransitionAsync();
                return true;
            },
            onCancelledOrFailedBeforeCommit: () =>
            {
                bool shouldFocus = Settings.Visibility != Visibility.Visible;
                foreach (var pane in Panes)
                {
                    pane.ResetToHome(focus: shouldFocus);
                }
                RefreshRecovery();
                _recoveryTimer.Start();
            });

        bool migrated = dialog.ShowDialog() == true;
        if (migrated && Settings.Visibility == Visibility.Visible)
        {
            Settings.RefreshStorageSection();
        }
        return migrated;
    }

    internal void ToggleSplit(DeskPane? requester = null)
    {
        if (IsSplit)
            ExitSplit(requester);
        else
            EnterSplit();
    }

    internal void EnterSplit()
    {
        if (IsSplit)
        {
            return;
        }

        bool leftInEditor = LeftPane.IsEditingNote;
        if (leftInEditor)
        {
            LeftPane.SaveCurrentDocumentState(immediate: true);
        }

        _rightPane = new DeskPane { PaneSlot = 1 };
        AutomationProperties.SetName(_rightPane, Loc.Get("Str_Common_RightPane"));
        LeftPane.SettingsButtonVisibility = Visibility.Collapsed;
        LeftPane.PrepareSplit();
        _rightPane.PrepareSplit();
        LeftColumn.MinWidth = RightColumn.MinWidth = 300;
        LeftColumn.Width = new GridLength(1, GridUnitType.Star);
        RightColumn.Width = new GridLength(1, GridUnitType.Star);
        SplitGutter.Width = new GridLength(10);
        ScreenSplitter.Visibility = Visibility.Visible;
        RightPaneHost.Content = _rightPane;
        if (leftInEditor)
        {
            LeftPane.PreserveReadingPositionAcrossLayoutChange();
        }
        RefreshDocumentCitationLabels();
        Title = "MyDesk";
    }

    internal void ExitSplit(DeskPane? keepPane = null)
    {
        if (_rightPane is not { } rightPane)
        {
            return;
        }

        bool keepRight = ReferenceEquals(keepPane, rightPane);
        if (keepRight)
        {
            if (LeftPane.Note is { } leftNote && rightPane.Note != leftNote && !LeftPane.ConfirmAbandon())
            {
                return;
            }
        }
        else if (rightPane.Note is { } rightNote && LeftPane.Note != rightNote && !rightPane.ConfirmAbandon())
        {
            return;
        }

        rightPane.SaveCurrentDocumentState(immediate: true);
        LeftPane.SaveCurrentDocumentState(immediate: true);
        bool focusLeftPane = keepRight || rightPane.IsKeyboardFocusWithin;

        if (keepRight)
        {
            var rightHistory = rightPane.CaptureLibraryHistory();
            if (rightPane.IsEditingNote && rightPane.Note is { } keepNote)
            {
                var keepNoteState = rightPane.CaptureCurrentDocumentState();
                LeftPane.RestoreLibraryHistory(rightHistory.History, rightHistory.Index);
                LeftPane.AttachTransferredNote(keepNote, keepNoteState, focus: false, preserveLibraryHistory: true);
                rightPane.ClearNoteAfterTransfer();
            }
            else if (rightPane.IsViewingDocument && rightPane.CaptureCoursewareTransferState() is { } keepDoc)
            {
                LeftPane.RestoreLibraryHistory(rightHistory.History, rightHistory.Index);
                LeftPane.AttachTransferredCourseware(
                    keepDoc.Path,
                    keepDoc.Page,
                    keepDoc.NotesOpen,
                    focus: false,
                    textOpen: keepDoc.TextOpen,
                    preserveLibraryHistory: true);
                rightPane.ClearCoursewareAfterTransfer();
            }
            else
            {
                LeftPane.SwitchToTransferredLibrary(rightHistory.History, rightHistory.Index, focus: false);
            }
        }

        rightPane.ReleasePreviews();
        RightPaneHost.Content = null;
        _rightPane = null;
        ScreenSplitter.Visibility = Visibility.Collapsed;
        SplitGutter.Width = new GridLength(0);
        RightColumn.MinWidth = 0;
        RightColumn.Width = new GridLength(0);
        LeftColumn.MinWidth = 0;
        LeftColumn.Width = new GridLength(1, GridUnitType.Star);
        LeftPane.SettingsButtonVisibility = Visibility.Visible;
        LeftPane.LeaveSplit();
        if (!keepRight && LeftPane.IsEditingNote)
        {
            LeftPane.PreserveReadingPositionAcrossLayoutChange();
        }
        RefreshDocumentCitationLabels();
        if (focusLeftPane)
            LeftPane.FocusCurrentView();
    }

    internal void RefreshDocumentCitationLabels()
    {
        foreach (var pane in Panes)
        {
            pane.RefreshDocumentCitationLabels();
        }
    }

    internal void RefreshJumpSideVisuals()
    {
        foreach (var pane in Panes)
        {
            pane.RefreshJumpSideVisuals();
        }
    }

    internal void OpenCoursewareFromNote(DeskPane sourcePane, string documentPath, int? pageNumber)
    {
        if (!File.Exists(documentPath))
        {
            ConfirmDialog.ShowNotice(this, Loc.Get("Str_Main_CoursewareNotFoundTitle"),
                Loc.Format("Str_Main_CoursewareNotFoundMsgFormat", Path.GetFileName(documentPath)),
                isError: true);
            if (sourcePane.Note is not null)
            {
                sourcePane.RefreshNote(moved: true);
            }
            return;
        }

        SplitPaneSide targetSide = DocumentStates.CoursewareJumpSide;

        if (!IsSplit)
        {
            NoteBuffer? note = LeftPane.Note;
            DocumentPaneState? noteState = note is not null ? LeftPane.CaptureCurrentDocumentState() : null;
            EnterSplit();
            if (targetSide == SplitPaneSide.Left)
            {
                if (note is not null && _rightPane is not null)
                {
                    _rightPane.AttachTransferredNote(note, noteState, focus: false);
                    LeftPane.ClearNoteAfterTransfer();
                }
                LeftPane.SwitchToCoursewareDocument(documentPath, pageNumber, focus: true);
            }
            else if (_rightPane is not null)
            {
                _rightPane.SwitchToCoursewareDocument(documentPath, pageNumber, focus: true);
            }
            return;
        }

        DeskPane targetPane = targetSide == SplitPaneSide.Left ? LeftPane : _rightPane!;
        DeskPane otherPane = GetOtherPane(targetPane)!;

        if (ReferenceEquals(sourcePane, otherPane))
        {
            if (targetPane.Note is { } targetNote && targetNote != sourcePane.Note && !targetPane.ConfirmAbandon())
            {
                return;
            }

            targetPane.SwitchToCoursewareDocument(documentPath, pageNumber, focus: true);
            return;
        }

        // Source note is currently in the chosen target pane; move the note to the opposite pane first.
        if (otherPane.Note is { } otherNote && otherNote != sourcePane.Note && !otherPane.ConfirmAbandon())
        {
            return;
        }

        NoteBuffer? movingNote = sourcePane.Note;
        DocumentPaneState? movingState = movingNote is not null ? sourcePane.CaptureCurrentDocumentState() : null;
        if (movingNote is not null)
        {
            otherPane.AttachTransferredNote(movingNote, movingState, focus: false);
            sourcePane.ClearNoteAfterTransfer();
        }

        targetPane.SwitchToCoursewareDocument(documentPath, pageNumber, focus: true);
    }

    internal void OpenNoteFromCourseware(DeskPane sourcePane, CoursewareReference reference)
    {
        if (!File.Exists(reference.NotePath))
        {
            ConfirmDialog.ShowNotice(this, Loc.Get("Str_Main_NoteNotFoundTitle"),
                Loc.Format("Str_Main_NoteNotFoundMsgFormat", reference.NoteName),
                isError: true);
            CoursewareLinks.InvalidatePaths([reference.NotePath]);
            sourcePane.ScheduleRefreshLinkedNotes(immediate: true);
            return;
        }

        SplitPaneSide targetSide = DocumentStates.NoteJumpSide;

        if (!IsSplit)
        {
            var coursewareState = LeftPane.CaptureCoursewareTransferState();
            EnterSplit();
            if (targetSide == SplitPaneSide.Right)
            {
                _rightPane!.OpenNoteAndJump(reference.NotePath, reference.TextOffset, reference.TextLength, focus: true);
            }
            else
            {
                if (coursewareState is { } cw && _rightPane is not null)
                {
                    _rightPane.AttachTransferredCourseware(cw.Path, cw.Page, cw.NotesOpen, focus: false);
                    LeftPane.ClearCoursewareAfterTransfer();
                }
                LeftPane.OpenNoteAndJump(reference.NotePath, reference.TextOffset, reference.TextLength, focus: true);
            }
            return;
        }

        DeskPane targetPane = targetSide == SplitPaneSide.Left ? LeftPane : _rightPane!;
        DeskPane otherPane = GetOtherPane(targetPane)!;

        if (ReferenceEquals(sourcePane, otherPane))
        {
            if (targetPane.Note is { } existing && NoteLibrary.SamePath(existing.Path, reference.NotePath))
            {
                targetPane.JumpToSourceLocation(reference.TextOffset, reference.TextLength, focus: true);
                return;
            }

            if (targetPane.Note is { } otherNote &&
                !Panes.Any(pane => pane != targetPane && pane.Note == otherNote) &&
                !targetPane.ConfirmAbandon())
            {
                return;
            }

            targetPane.OpenNoteAndJump(reference.NotePath, reference.TextOffset, reference.TextLength, focus: true);
            return;
        }

        // Source courseware is currently in the chosen target pane; move courseware to the opposite pane.
        bool otherAlreadyHasTargetNote = otherPane.Note is { } existingOther &&
            NoteLibrary.SamePath(existingOther.Path, reference.NotePath);
        if (!otherAlreadyHasTargetNote &&
            otherPane.Note is { } unsavedOther &&
            !Panes.Any(pane => pane != otherPane && pane.Note == unsavedOther) &&
            !otherPane.ConfirmAbandon())
        {
            return;
        }

        NoteBuffer? transferNote = otherAlreadyHasTargetNote ? otherPane.Note : null;
        DocumentPaneState? transferNoteState = transferNote is not null ? otherPane.CaptureCurrentDocumentState() : null;
        var movingCourseware = sourcePane.CaptureCoursewareTransferState();

        if (transferNote is not null)
        {
            targetPane.AttachTransferredNote(transferNote, transferNoteState, focus: true);
            otherPane.ClearNoteAfterTransfer();
            if (movingCourseware is { } cw)
            {
                otherPane.AttachTransferredCourseware(cw.Path, cw.Page, cw.NotesOpen, focus: false);
            }
            targetPane.JumpToSourceLocation(reference.TextOffset, reference.TextLength, focus: true);
        }
        else
        {
            if (movingCourseware is { } cw)
            {
                otherPane.AttachTransferredCourseware(cw.Path, cw.Page, cw.NotesOpen, focus: false);
                sourcePane.ClearCoursewareAfterTransfer();
            }
            targetPane.OpenNoteAndJump(reference.NotePath, reference.TextOffset, reference.TextLength, focus: true);
        }
    }

    internal void InsertCoursewareReferenceIntoNote(DeskPane sourcePane, string documentPath, int? pageNumber)
    {
        DeskPane? otherPane = GetOtherPane(sourcePane);
        if (otherPane is { IsEditingNote: true, IsMarkdownNote: true } && !otherPane.IsEditorReadOnly)
        {
            string link = CoursewareLinkParser.BuildMarkdownLink(
                documentPath,
                pageNumber,
                otherPane.Note?.Path,
                Library.Root);
            otherPane.InsertCoursewareMarkdownLink(link, focusEditor: false);
            string side = ReferenceEquals(otherPane, LeftPane)
                ? Loc.Get("Str_Common_LeftSide")
                : Loc.Get("Str_Common_RightSide");
            string toast = pageNumber is >= 1
                ? Loc.Format("Str_Main_InsertedPageSourceFormat", pageNumber.Value, side)
                : Loc.Format("Str_Main_InsertedCoursewareSourceFormat", side);
            sourcePane.ShowDocumentToast(toast);
            return;
        }

        string portableLink = CoursewareLinkParser.BuildMarkdownLink(
            documentPath,
            pageNumber,
            notePath: null,
            Library.Root);
        try
        {
            Clipboard.SetText(portableLink);
            string toast = pageNumber is >= 1
                ? Loc.Format("Str_Main_CopiedPageSourceFormat", pageNumber.Value)
                : Loc.Get("Str_Main_CopiedCoursewareSource");
            sourcePane.ShowDocumentToast(toast);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ConfirmDialog.ShowNotice(this, Loc.Get("Str_Main_CopySourceFailedTitle"),
                Loc.Get("Str_Common_ClipboardUnavailable"), isError: true);
        }
    }

    internal void SetPaneTitle(string title)
    {
        if (!IsSplit)
            Title = title;
    }

    internal NoteBuffer? FindOpenNote(string path) => Panes.Select(pane => pane.Note)
        .FirstOrDefault(note => note is not null && string.Equals(note.Path, path, StringComparison.OrdinalIgnoreCase));

    internal void NotifyNoteChanged(NoteBuffer note)
    {
        foreach (var pane in Panes)
        {
            if (pane.Note == note)
            {
                pane.RefreshNote();
            }
            else if (pane.IsViewingDocument)
            {
                pane.ScheduleRefreshLinkedNotes(immediate: false);
            }
        }
    }

    internal void NotifyLibraryChanged(IReadOnlyList<PathRelocation>? relocations = null)
    {
        IReadOnlyList<NoteBuffer> rewrittenOpenNotes = [];
        if (relocations is { Count: > 0 })
        {
            DocumentStates.ApplyRelocations(relocations);
            var openNotes = Panes.Select(pane => pane.Note).OfType<NoteBuffer>().Distinct().ToArray();
            foreach (var note in openNotes)
                note.Path = PathRelocation.UpdatePath(relocations, note.Path)!;
            rewrittenOpenNotes = CoursewareLinkParser.RewriteLinksForRelocations(Library, relocations, openNotes);
            CoursewareLinks.InvalidateAll();
        }

        foreach (var pane in Panes)
        {
            pane.RefreshAfterLibraryChange(relocations);
            if (pane.IsViewingDocument)
            {
                pane.ScheduleRefreshLinkedNotes(immediate: relocations is { Count: > 0 });
            }
        }

        foreach (var note in rewrittenOpenNotes)
        {
            NotifyNoteChanged(note);
        }
    }

    private void RefreshRecovery()
    {
        try { Library.ReadRecent(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }

        foreach (var pane in Panes)
            pane.RefreshRecentView();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        var checkedNotes = new HashSet<NoteBuffer>();
        foreach (var pane in Panes)
        {
            if (pane.Note is { } note && checkedNotes.Add(note) && !pane.ConfirmAbandon())
            {
                e.Cancel = true;
                return;
            }
        }

        foreach (var pane in Panes)
        {
            pane.SaveCurrentDocumentState(immediate: true);
        }
        DocumentStates.SaveNow();

        _recoveryTimer.Stop();
        DocumentText.Stop();
        foreach (var pane in Panes)
            pane.ReleasePreviews();
    }
}
