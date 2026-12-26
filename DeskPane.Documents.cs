using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MyDesk;

public partial class DeskPane
{
    public static readonly DependencyProperty DocumentNotesOpenProperty = DependencyProperty.Register(
        nameof(DocumentNotesOpen), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool DocumentNotesOpen
    {
        get => (bool)GetValue(DocumentNotesOpenProperty);
        private set => SetValue(DocumentNotesOpenProperty, value);
    }

    public static readonly DependencyProperty HasCurrentPageLinkedNotesProperty = DependencyProperty.Register(
        nameof(HasCurrentPageLinkedNotes), typeof(bool), typeof(DeskPane), new PropertyMetadata(false));

    public bool HasCurrentPageLinkedNotes
    {
        get => (bool)GetValue(HasCurrentPageLinkedNotesProperty);
        private set => SetValue(HasCurrentPageLinkedNotesProperty, value);
    }

    private string? _documentPath;
    private DocumentTextPane? _documentTextPane;
    private DocumentNotesPane? _documentNotesPane;
    private DocumentLinkedNotesSnapshot? _linkedNotesSnapshot;
    private CancellationTokenSource? _linkedNotesQueryCts;
    private DispatcherTimer? _linkedNotesDebounceTimer;
    private DispatcherTimer? _documentToastTimer;
    private bool _isLoadingDocumentPreview;
    private bool _documentPreviewErrorShown;
    private bool _documentOpenedExternally;

    internal void RefreshDocumentLocalizedStrings()
    {
        if (DocumentView.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(_documentPath))
        {
            return;
        }

        if (_isLoadingDocumentPreview)
        {
            DocumentStatus.Text = Loc.Get("Str_Doc_LoadingPreview");
        }
        else if (_documentPreviewErrorShown)
        {
            DocumentStatus.Text = Loc.Get("Str_Doc_CannotPreview");
        }
        else if (_documentOpenedExternally)
        {
            DocumentStatus.Text = Loc.Get("Str_Doc_OpenedExternally");
        }

        if (_pagedPreview is { } preview)
        {
            SlidePageNumber.Text = Loc.Format("Str_Doc_PageTotalFormat", preview.PageCount);
        }

        if (DocumentContent.Content is Image image)
        {
            AutomationProperties.SetName(image, NoteFiles.IsPowerPoint(_documentPath)
                ? Loc.Get("Str_Doc_SlideAutoName")
                : Loc.Get("Str_Doc_DocPageAutoName"));
        }
        else if (DocumentContent.Content is DocumentPreview shellPreview)
        {
            AutomationProperties.SetName(shellPreview, Loc.Get("Str_Doc_PreviewAutoName"));
        }

        if (DocumentNotesOpen || _linkedNotesSnapshot is not null)
        {
            ScheduleRefreshLinkedNotes(immediate: true);
        }
        else
        {
            UpdateLinkedNotesIndicators();
        }

        _documentTextPane?.RefreshLocalizedStrings();
    }

    internal bool IsViewingSameDocument(string path) =>
        DocumentView.Visibility == Visibility.Visible &&
        _documentPath is not null &&
        NoteLibrary.SamePath(_documentPath, path);

    internal (string Path, int? Page)? GetOpenCoursewareState()
    {
        if (DocumentView.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(_documentPath))
        {
            return null;
        }

        int? page = _pagedPreview is not null || _pageLoad is not null ? _pageNumber : null;
        return (_documentPath, page);
    }

    internal (string Path, int? Page, bool NotesOpen, bool TextOpen)? CaptureCoursewareTransferState()
    {
        if (DocumentView.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(_documentPath))
        {
            return null;
        }

        int? page = _pagedPreview is not null || _pageLoad is not null ? _pageNumber : null;
        return (_documentPath, page, DocumentNotesOpen, _documentTextPane is not null);
    }

    internal void AttachTransferredCourseware(
        string path,
        int? page,
        bool notesOpen,
        bool focus = false,
        bool textOpen = false,
        bool preserveLibraryHistory = false)
    {
        CloseEditorSearchPane(focusEditor: false);
        CloseDocumentSidePanes();
        if (Note is not null)
        {
            AttachNote(null);
        }
        EditorView.Visibility = Visibility.Collapsed;

        if (!preserveLibraryHistory)
        {
            string? folder = Path.GetDirectoryName(path);
            if (folder is not null && Directory.Exists(folder) && _library.ContainsPath(folder))
            {
                VisitLibraryFolder(folder);
            }
        }

        SetBatchSelection(false);
        DocumentNotesOpen = notesOpen;
        OpenDocument(path, focus, page);
        if (textOpen && !notesOpen)
        {
            OpenDocumentTextPane();
        }
    }

    internal void ClearCoursewareAfterTransfer()
    {
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        _documentPath = null;
        _linkedNotesSnapshot = null;
        HasCurrentPageLinkedNotes = false;
        DocumentView.Visibility = Visibility.Collapsed;
    }

    internal void OpenOrJumpDocument(string path, int? page = null, bool focus = true)
    {
        if (!File.Exists(path))
        {
            ShowError(Loc.Get("Str_Editor_OpenFileFailedTitle"), Loc.Get("Str_Doc_FileNotFoundRefresh"));
            return;
        }

        if (IsViewingSameDocument(path))
        {
            if (_pagedPreview is not null)
            {
                if (page.HasValue)
                {
                    GoToPage(page.Value);
                    if (_linkedNotesDebounceTimer?.IsEnabled == true)
                    {
                        ScheduleRefreshLinkedNotes(immediate: true);
                    }
                }
                else
                {
                    ScheduleRefreshLinkedNotes(immediate: true);
                }

                if (focus)
                {
                    FocusDocument();
                }
                return;
            }

            if (_pageLoad is not null)
            {
                if (page.HasValue && page.Value != _pageNumber)
                {
                    ReleaseDocumentPreview();
                    OpenPagedPreview(path, page.Value, allowShellFallback: false);
                }
                if (focus)
                {
                    FocusDocument();
                }
                return;
            }
        }

        OpenDocument(path, focus, page);
    }

    internal void SwitchToCoursewareDocument(string path, int? page = null, bool focus = true)
    {
        if (IsViewingSameDocument(path))
        {
            OpenOrJumpDocument(path, page, focus);
            return;
        }

        CloseEditorSearchPane(focusEditor: false);
        if (Note is not null)
        {
            AttachNote(null);
        }
        EditorView.Visibility = Visibility.Collapsed;

        string? folder = Path.GetDirectoryName(path);
        if (folder is not null && Directory.Exists(folder) && _library.ContainsPath(folder))
        {
            VisitLibraryFolder(folder);
        }

        SetBatchSelection(false);
        OpenDocument(path, focus, page);
    }

    private void OpenDocument(string path, bool focus = true, int? page = null)
    {
        if (!File.Exists(path))
        {
            ShowError(Loc.Get("Str_Editor_OpenFileFailedTitle"), Loc.Get("Str_Doc_FileNotFoundRefresh"));
            return;
        }

        bool keepNotesOpen = DocumentNotesOpen;
        CloseDocumentTextPane();
        ReleaseDocumentPreview();

        _documentPath = path;
        _linkedNotesSnapshot = null;
        _isLoadingDocumentPreview = true;
        _documentPreviewErrorShown = false;
        _documentOpenedExternally = false;
        DocumentName.Text = Path.GetFileName(path);
        DocumentName.ToolTip = DocumentName.Text;
        Host.SetPaneTitle($"MyDesk — {DocumentName.Text}");
        DocumentStatus.Text = Loc.Get("Str_Doc_LoadingPreview");
        DocumentStatus.ToolTip = null;
        LibraryView.Visibility = Visibility.Collapsed;
        EditorView.Visibility = Visibility.Collapsed;
        DocumentView.Visibility = Visibility.Visible;
        if (focus)
            FocusDocument();

        if (keepNotesOpen)
        {
            EnsureDocumentNotesPaneOpen();
        }
        else
        {
            UpdateLinkedNotesIndicators();
        }

        bool allowShellFallback = NoteFiles.IsWord(path) && !page.HasValue;
        OpenPagedPreview(path, page ?? 1, allowShellFallback);
        ScheduleRefreshLinkedNotes(immediate: true);
    }

    private void OpenShellPreview(string path)
    {
        if (!string.Equals(_documentPath, path, StringComparison.Ordinal))
        {
            return;
        }

        _ = Host.DocumentText.WarmAsync(path);
        var preview = new DocumentPreview();
        AutomationProperties.SetName(preview, Loc.Get("Str_Doc_PreviewAutoName"));
        DocumentContent.Content = preview;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (DocumentContent.Content != preview)
            {
                return;
            }

            try
            {
                preview.Open(path);
                _isLoadingDocumentPreview = false;
                _documentPreviewErrorShown = false;
                _documentOpenedExternally = false;
                DocumentStatus.Text = "";
                UpdateLinkedNotesIndicators();
            }
            catch (Exception error) when (error is COMException or Win32Exception or InvalidCastException ||
                IsFileError(error))
            {
                ShowDocumentPreviewError(path, error);
            }
        }));
    }

    private void DocumentBack_Click(object sender, RoutedEventArgs e)
    {
        CloseDocumentSidePanes();
        CancelLinkedNotesRefresh();
        ReleaseDocumentPreview();
        _documentPath = null;
        _linkedNotesSnapshot = null;
        HasCurrentPageLinkedNotes = false;
        DocumentView.Visibility = Visibility.Collapsed;
        ShowLibrary();
    }

    private void FocusDocument()
    {
        if (DocumentContent.Content is Image image && image.Focus())
            return;

        DocumentBackButton.Focus();
    }

    private void RefreshOpenDocument(IReadOnlyList<PathRelocation>? relocations)
    {
        if (_documentPath is not { } path)
            return;

        string relocated = PathRelocation.UpdatePath(relocations, path) ?? path;
        if (!File.Exists(relocated))
        {
            bool focus = DocumentView.IsKeyboardFocusWithin;
            CloseDocumentSidePanes();
            CancelLinkedNotesRefresh();
            ReleaseDocumentPreview();
            _documentPath = null;
            _linkedNotesSnapshot = null;
            HasCurrentPageLinkedNotes = false;
            DocumentView.Visibility = Visibility.Collapsed;
            ShowLibrary(focus);
        }
        else if (!string.Equals(path, relocated, StringComparison.Ordinal))
        {
            bool focus = DocumentView.IsKeyboardFocusWithin;
            bool textFocused = _documentTextPane?.IsKeyboardFocusWithin == true;
            CloseDocumentTextPane();
            if (_isLoadingDocumentPreview)
            {
                int? page = _pageLoad is null ? null : _pageNumber;
                ReleaseDocumentPreview();
                OpenDocument(relocated, focus, page);
                return;
            }

            _documentPath = relocated;
            DocumentName.Text = Path.GetFileName(relocated);
            DocumentName.ToolTip = relocated;
            if (textFocused)
                FocusDocument();
            ScheduleRefreshLinkedNotes(immediate: true);
        }
        else
        {
            ScheduleRefreshLinkedNotes(immediate: false);
        }
    }

    private void ReleaseDocumentPreview()
    {
        ReleasePagedPreview();
        if (DocumentContent.Content is DocumentPreview preview)
        {
            preview.Dispose();
        }

        DocumentContent.Content = null;
    }

    private void ShowDocumentPreviewError(string path, Exception error)
    {
        ReleaseDocumentPreview();
        _isLoadingDocumentPreview = false;
        _documentPreviewErrorShown = true;
        _documentOpenedExternally = false;
        DocumentStatus.Text = Loc.Get("Str_Doc_CannotPreview");
        DocumentStatus.ToolTip = error.Message;
        if (NoteFiles.IsPptx(path))
        {
            OpenInDefaultApp(path, fromPreview: true);
        }
    }

    private void OpenDocumentExternally_Click(object sender, RoutedEventArgs e)
    {
        if (_documentPath is { } path)
        {
            OpenInDefaultApp(path);
        }
    }

    private void CiteDocumentPage_Click(object sender, RoutedEventArgs e)
    {
        if (_documentPath is not { } path)
        {
            return;
        }

        int? page = _pagedPreview is not null || _pageLoad is not null ? _pageNumber : null;
        Host.InsertCoursewareReferenceIntoNote(this, path, page);
    }

    private void ToggleDocumentNotes_Click(object sender, RoutedEventArgs e)
    {
        if (DocumentNotesOpen)
        {
            CloseDocumentNotesPane();
            FocusDocument();
        }
        else
        {
            EnsureDocumentNotesPaneOpen();
        }
    }

    private void EnsureDocumentNotesPaneOpen()
    {
        if (_documentPath is null)
        {
            return;
        }

        CloseDocumentTextPane();
        if (_documentNotesPane is null)
        {
            var pane = new DocumentNotesPane();
            pane.CloseRequested += (_, _) =>
            {
                CloseDocumentNotesPane();
                DocumentNotesButton.Focus();
            };
            pane.ReferenceSelected += reference => Host.OpenNoteFromCourseware(this, reference);
            pane.PageJumpRequested += page =>
            {
                if (_pagedPreview is not null)
                {
                    GoToPage(page);
                }
            };
            pane.CiteCurrentPageRequested += (_, _) => CiteDocumentPage_Click(this, new RoutedEventArgs());
            _documentNotesPane = pane;
        }

        DocumentTextColumn.Width = new GridLength(IsSplitMode ? 0.58 : 0.42, GridUnitType.Star);
        DocumentTextHost.Content = _documentNotesPane;
        DocumentNotesOpen = true;
        UpdateLinkedNotesIndicators();
        ScheduleRefreshLinkedNotes(immediate: true);
    }

    private void CloseDocumentNotesPane()
    {
        if (_documentNotesPane is null && !DocumentNotesOpen)
        {
            return;
        }

        DocumentNotesOpen = false;
        if (ReferenceEquals(DocumentTextHost.Content, _documentNotesPane))
        {
            DocumentTextHost.Content = null;
            DocumentTextColumn.Width = new GridLength(0);
        }
        _documentNotesPane = null;
    }

    private void CloseDocumentSidePanes()
    {
        CloseDocumentTextPane();
        CloseDocumentNotesPane();
    }

    private void ExtractDocumentText_Click(object sender, RoutedEventArgs e)
    {
        if (_documentTextPane is { } existing)
        {
            existing.FocusPageInput();
            return;
        }

        OpenDocumentTextPane();
    }

    private void OpenDocumentTextPane()
    {
        if (_documentPath is { } path)
        {
            CloseDocumentNotesPane();
            var pane = new DocumentTextPane(Host.DocumentText, path, _pageNumber,
                () => ExtractDocumentTextButton.IsKeyboardFocused);
            pane.CloseRequested += (_, _) =>
            {
                CloseDocumentTextPane();
                ExtractDocumentTextButton.Focus();
            };
            _documentTextPane = pane;
            DocumentTextColumn.Width = new GridLength(0.65, GridUnitType.Star);
            DocumentTextHost.Content = pane;
        }
    }

    private void CloseDocumentTextPane()
    {
        if (_documentTextPane is not { } pane)
            return;

        _documentTextPane = null;
        pane.Close();
        if (ReferenceEquals(DocumentTextHost.Content, pane))
        {
            DocumentTextHost.Content = null;
            DocumentTextColumn.Width = new GridLength(0);
        }
    }

    internal void ScheduleRefreshLinkedNotes(bool immediate = false)
    {
        if (DocumentView.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(_documentPath))
        {
            return;
        }

        if (immediate)
        {
            _linkedNotesDebounceTimer?.Stop();
            _ = RefreshLinkedNotesCoreAsync();
            return;
        }

        if (_linkedNotesDebounceTimer is null)
        {
            _linkedNotesDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _linkedNotesDebounceTimer.Tick += (_, _) =>
            {
                _linkedNotesDebounceTimer.Stop();
                _ = RefreshLinkedNotesCoreAsync();
            };
        }
        else
        {
            _linkedNotesDebounceTimer.Stop();
        }
        _linkedNotesDebounceTimer.Start();
    }

    internal void RefreshDocumentCitationLabels()
    {
        if (DocumentView.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(_documentPath))
        {
            return;
        }

        UpdateLinkedNotesIndicators();
    }

    private void CancelLinkedNotesRefresh()
    {
        _linkedNotesDebounceTimer?.Stop();
        _linkedNotesQueryCts?.Cancel();
        _linkedNotesQueryCts?.Dispose();
        _linkedNotesQueryCts = null;
    }

    private async Task RefreshLinkedNotesCoreAsync()
    {
        if (DocumentView.Visibility != Visibility.Visible || _documentPath is not { } docPath)
        {
            return;
        }

        _linkedNotesQueryCts?.Cancel();
        _linkedNotesQueryCts?.Dispose();
        var cts = new CancellationTokenSource();
        _linkedNotesQueryCts = cts;
        var token = cts.Token;

        int page = _pageNumber;
        var library = Host.Library;
        var openNotes = OpenNotesSnapshot();

        UpdateLinkedNotesIndicators(isLoading: _linkedNotesSnapshot is null);

        try
        {
            var snapshot = await Host.CoursewareLinks.QueryDocumentLinksAsync(library, docPath, page, openNotes, token);
            if (token.IsCancellationRequested || !IsViewingSameDocument(docPath))
            {
                return;
            }

            // Re-slice if user turned the page while the background query was running.
            if (snapshot.CurrentPage != _pageNumber)
            {
                snapshot = ResliceSnapshotForPage(snapshot, _pageNumber);
            }

            _linkedNotesSnapshot = snapshot;
            UpdateLinkedNotesIndicators();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void UpdateLinkedNotesForPageChange()
    {
        if (_linkedNotesSnapshot is { } existing && _documentPath is not null &&
            NoteLibrary.SamePath(existing.DocumentPath, _documentPath))
        {
            _linkedNotesSnapshot = ResliceSnapshotForPage(existing, _pageNumber);
            UpdateLinkedNotesIndicators();
        }
        else
        {
            ScheduleRefreshLinkedNotes(immediate: true);
        }
    }

    private static DocumentLinkedNotesSnapshot ResliceSnapshotForPage(DocumentLinkedNotesSnapshot snapshot, int targetPage)
    {
        var current = new List<CoursewareReference>();
        var other = new List<CoursewareReference>();

        foreach (var item in snapshot.CurrentPageNotes.Concat(snapshot.OtherPageNotes))
        {
            if (item.PageNumber == targetPage)
            {
                current.Add(item);
            }
            else
            {
                other.Add(item);
            }
        }

        current.Sort((a, b) =>
        {
            int cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.NoteName, b.NoteName);
            return cmp != 0 ? cmp : a.LineNumber.CompareTo(b.LineNumber);
        });

        other.Sort((a, b) =>
        {
            int cmp = (a.PageNumber ?? 0).CompareTo(b.PageNumber ?? 0);
            if (cmp != 0) return cmp;
            cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.NoteName, b.NoteName);
            return cmp != 0 ? cmp : a.LineNumber.CompareTo(b.LineNumber);
        });

        return new DocumentLinkedNotesSnapshot(
            snapshot.DocumentPath,
            targetPage,
            current,
            other,
            snapshot.DocumentLevelNotes);
    }

    private void UpdateLinkedNotesIndicators(bool isLoading = false)
    {
        bool isPaged = _pagedPreview is not null || _pageLoad is not null;
        int currentCount = _linkedNotesSnapshot?.CurrentPageCount ?? 0;
        int totalCount = _linkedNotesSnapshot?.TotalCount ?? 0;
        int badgeCount = isPaged ? currentCount : totalCount;

        HasCurrentPageLinkedNotes = badgeCount > 0;
        if (DocumentNotesButtonText is not null)
        {
            if (badgeCount > 0)
            {
                DocumentNotesButtonText.Text = Loc.Format("Str_Doc_LinkedNotesCountFormat", badgeCount);
            }
            else if (totalCount > 0)
            {
                DocumentNotesButtonText.Text = Loc.Format("Str_Doc_LinkedNotesTotalFormat", totalCount);
            }
            else
            {
                DocumentNotesButtonText.Text = Loc.Get("Str_Doc_LinkedNotes");
            }
        }

        if (SlidePageNotesBadge is not null && SlidePageNotesBadgeText is not null)
        {
            if (isPaged && currentCount > 0)
            {
                SlidePageNotesBadgeText.Text = Loc.Format("Str_Doc_PageNotesBadgeFormat", currentCount);
                SlidePageNotesBadge.Visibility = Visibility.Visible;
            }
            else
            {
                SlidePageNotesBadge.Visibility = Visibility.Collapsed;
            }
        }

        if (_documentNotesPane is not null)
        {
            var host = Window.GetWindow(this) as MainWindow;
            var otherPane = host?.GetOtherPane(this);
            bool hasOpenMdNote = otherPane is { IsEditingNote: true, IsMarkdownNote: true } && !otherPane.IsEditorReadOnly;
            var noteJumpSide = host?.DocumentStates.NoteJumpSide ?? SplitPaneSide.Right;
            _documentNotesPane.UpdateState(
                _linkedNotesSnapshot,
                _pageNumber,
                _pagedPreview?.PageCount,
                isPaged,
                hasOpenMdNote,
                isLoading,
                noteJumpSide);
        }
    }

    internal void ShowDocumentToast(string message)
    {
        if (DocumentToastBanner is null || DocumentToastText is null)
        {
            return;
        }

        DocumentToastText.Text = message;
        DocumentToastBanner.Visibility = Visibility.Visible;

        if (_documentToastTimer is null)
        {
            _documentToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
            _documentToastTimer.Tick += (_, _) =>
            {
                _documentToastTimer.Stop();
                DocumentToastBanner.Visibility = Visibility.Collapsed;
            };
        }
        else
        {
            _documentToastTimer.Stop();
        }
        _documentToastTimer.Start();
    }

    private void OpenInDefaultApp(string path, bool fromPreview = false)
    {
        try
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(Loc.Get("Str_Doc_FileNotFoundBackRefresh"));
            }

            LaunchDocument(path);
            if (fromPreview)
            {
                _isLoadingDocumentPreview = false;
                _documentPreviewErrorShown = false;
                _documentOpenedExternally = true;
                DocumentStatus.Text = Loc.Get("Str_Doc_OpenedExternally");
                DocumentStatus.ToolTip = null;
            }
        }
        catch (Exception error) when (error is Win32Exception || IsFileError(error))
        {
            string message = error is Win32Exception { NativeErrorCode: 1155 }
                ? Loc.Get("Str_Doc_SetDefaultAppError")
                : error.Message;
            if (fromPreview)
            {
                DocumentStatus.ToolTip = message;
            }
            else
            {
                ShowError(Loc.Get("Str_Editor_OpenFileFailedTitle"), message);
            }
        }
    }

    private static void LaunchDocument(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
        }
        catch (Win32Exception error) when (NoteFiles.IsPptx(path) &&
            error.NativeErrorCode is 1155 or 1156 or 1722 or 1753)
        {
            // If the document association or its DDE/RPC handoff fails, use the registered Office executable.
            const string appPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\POWERPNT.EXE";
            using var perUser = Registry.CurrentUser.OpenSubKey(appPath);
            using var perMachine = Registry.LocalMachine.OpenSubKey(appPath);
            var powerPoint = new[] { perUser?.GetValue(null) as string, perMachine?.GetValue(null) as string }
                .FirstOrDefault(file => file is not null && Path.IsPathFullyQualified(file) &&
                    Path.GetFileName(file).Equals("POWERPNT.EXE", StringComparison.OrdinalIgnoreCase) && File.Exists(file));
            if (powerPoint is null)
            {
                throw;
            }

            var start = new ProcessStartInfo(powerPoint) { UseShellExecute = false };
            start.ArgumentList.Add(path);
            using var process = Process.Start(start);
        }
    }
}
