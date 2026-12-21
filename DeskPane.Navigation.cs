using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MyDesk;

public partial class DeskPane
{
    private const double DefaultOutlineWidth = 220;
    private const double MinOutlineWidth = 160;
    private const double MaxOutlineWidth = 380;
    private const double FloatingThresholdWithPreview = 820;
    private const double FloatingThresholdEditorOnly = 560;
    private const double HeadingTopPadding = 20;

    private enum SyncLeader
    {
        None,
        Editor,
        Preview
    }

    private readonly MarkdownScrollSync _scrollSync = new();
    private MarkdownOutlinePane? _outlinePane;
    private IReadOnlyList<MarkdownOutlineItem> _outlineItems = [];
    private ProcessedLineMap _lineMap = ProcessedLineMap.BuildIdentity("");

    private ScrollViewer? _editorScroll;
    private ScrollViewer? _previewScroll;
    private bool _editorScrollHooked;
    private bool _previewScrollHooked;

    private double _outlineWidth = DefaultOutlineWidth;
    private double _editorWidthRatio = 0.5;
    private bool _outlineFloating;

    private SyncLeader _syncLeader = SyncLeader.None;
    private long _syncLeaderUntilTick;
    private bool _suppressEditorScroll;
    private bool _suppressPreviewScroll;
    private long _lastSyncForwardTick;
    private long _lastSyncReverseTick;
    private bool _pendingForwardSync;
    private bool _pendingReverseSync;
    private long _lastOutlineHighlightTick;

    private bool _restoringState;
    private bool _skipNextPositionRestore;
    private DocumentPaneState? _pendingRestore;
    private double _pendingRestoreRatio = 0.5;
    private int _restoreGeneration;
    private int _savedEditorAnchorLine;
    private string? _savedActiveSectionKey;

    internal int PaneSlot { get; set; }
    internal bool IsEditingNote => EditorView.Visibility == Visibility.Visible && Note is not null;
    internal bool IsViewingDocument => DocumentView.Visibility == Visibility.Visible;

    internal void PreserveReadingPositionAcrossLayoutChange()
    {
        if (!IsEditingNote || Note is null)
        {
            return;
        }

        var snapshot = CaptureCurrentDocumentState();
        _pendingRestore = snapshot;
        _restoreGeneration++;
        int gen = _restoreGeneration;
        _scrollSync.InvalidateLayout();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ApplyPendingRestore(gen)));
    }

    private void InitializeNavigation()
    {
        Loaded += (_, _) => EnsureScrollViewersAttached();
        Editor.Loaded += (_, _) => EnsureScrollViewersAttached();
        Preview.Loaded += (_, _) => EnsureScrollViewersAttached();
        Editor.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
            {
                _scrollSync.InvalidateLayout();
            }
        };
    }

    private void EnsureScrollViewersAttached()
    {
        if (!_editorScrollHooked)
        {
            _editorScroll = Editor.Template?.FindName("PART_ContentHost", Editor) as ScrollViewer;
            if (_editorScroll is not null)
            {
                _editorScroll.ScrollChanged += EditorScroll_ScrollChanged;
                _editorScrollHooked = true;
            }
        }

        if (!_previewScrollHooked)
        {
            _previewScroll = Preview.Template?.FindName("PART_ContentHost", Preview) as ScrollViewer;
            if (_previewScroll is not null)
            {
                _previewScroll.ScrollChanged += PreviewScroll_ScrollChanged;
                _previewScrollHooked = true;
            }
        }
    }

    private MarkdownOutlinePane EnsureOutlinePane()
    {
        if (_outlinePane is not null)
        {
            return _outlinePane;
        }

        var pane = new MarkdownOutlinePane();
        pane.HeadingSelected += JumpToHeading;
        pane.CollapsedStateChanged += (_, _) => ScheduleDocumentStateSave();
        pane.CloseRequested += (_, _) => SetOutlineOpen(false, focusEditor: true);
        _outlinePane = pane;
        return pane;
    }

    internal void ToggleOutline()
    {
        if (!_markdown)
        {
            return;
        }

        SetOutlineOpen(!OutlineOpen, focusEditor: false);
    }

    private void OutlineToggle_Click(object sender, RoutedEventArgs e)
    {
        ToggleOutline();
    }

    private void SetOutlineOpen(bool open, bool saveState = true, bool focusEditor = false)
    {
        if (!_markdown)
        {
            open = false;
        }

        OutlineOpen = open;
        if (open)
        {
            var pane = EnsureOutlinePane();
            // Always refresh outline headings when preview is hidden so edits made while closed are reflected.
            if (!_showPreview)
            {
                RefreshOutlineOnly();
            }
            else
            {
                pane.UpdateHeadings(_outlineItems);
            }
            UpdateActiveOutlineForLine(GetCurrentEditorTopSourceLine(), scrollIntoView: true);
        }

        UpdateOutlinePresentation();
        UpdateEditorToolbarLayout();
        if (saveState && !_loading && !_restoringState)
        {
            ScheduleDocumentStateSave();
        }
        if (focusEditor && EditorView.Visibility == Visibility.Visible)
        {
            FocusEditor();
        }
    }

    private void UpdateOutlinePresentation()
    {
        if (OutlineColumn is null || FloatingOutlineOverlay is null)
        {
            return;
        }

        if (!OutlineOpen || !_markdown)
        {
            OutlineFloatingHost.Content = null;
            OutlineEmbeddedHost.Content = null;
            FloatingOutlineOverlay.Visibility = Visibility.Collapsed;
            OutlineSplitter.Visibility = Visibility.Collapsed;
            OutlineColumn.MinWidth = 0;
            OutlineColumn.Width = new GridLength(0);
            OutlineGutterColumn.Width = new GridLength(0);
            _outlineFloating = false;
            return;
        }

        var pane = EnsureOutlinePane();
        double totalWidth = EditorMainGrid.ActualWidth;
        double searchWidth = 0;
        if (_editorSearchPane is not null)
        {
            searchWidth = EditorSearchColumn.ActualWidth;
            if (searchWidth <= 0)
            {
                searchWidth = _editorSearchWidth.IsAbsolute
                    ? Math.Max(_minimumEditorSearchColumn, _editorSearchWidth.Value)
                    : _minimumEditorSearchColumn;
            }
        }
        double workspaceAvailable = totalWidth > 0 ? Math.Max(0, totalWidth - searchWidth) : 1000;
        double threshold = _showPreview ? FloatingThresholdWithPreview : FloatingThresholdEditorOnly;
        bool shouldFloat = IsSplitMode || workspaceAvailable < threshold;
        _outlineFloating = shouldFloat;
        pane.SetFloatingMode(shouldFloat);

        if (shouldFloat)
        {
            OutlineEmbeddedHost.Content = null;
            OutlineSplitter.Visibility = Visibility.Collapsed;
            OutlineColumn.MinWidth = 0;
            OutlineColumn.Width = new GridLength(0);
            OutlineGutterColumn.Width = new GridLength(0);

            FloatingOutlineCard.Width = Math.Clamp(_outlineWidth, MinOutlineWidth, Math.Max(MinOutlineWidth, Math.Min(MaxOutlineWidth, workspaceAvailable - 48)));
            OutlineFloatingHost.Content = pane;
            FloatingOutlineOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            OutlineFloatingHost.Content = null;
            FloatingOutlineOverlay.Visibility = Visibility.Collapsed;

            OutlineColumn.MinWidth = MinOutlineWidth;
            OutlineColumn.Width = new GridLength(Math.Clamp(_outlineWidth, MinOutlineWidth, MaxOutlineWidth));
            OutlineGutterColumn.Width = new GridLength(9);
            OutlineSplitter.Visibility = Visibility.Visible;
            OutlineEmbeddedHost.Content = pane;
        }
    }

    private void EditorMainGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && OutlineOpen)
        {
            UpdateOutlinePresentation();
        }
        if (e.WidthChanged)
        {
            _scrollSync.InvalidateLayout();
        }
    }

    private void OutlineSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (OutlineOpen && !_outlineFloating && OutlineColumn.ActualWidth >= MinOutlineWidth)
        {
            _outlineWidth = Math.Clamp(OutlineColumn.ActualWidth, MinOutlineWidth, MaxOutlineWidth);
            ScheduleDocumentStateSave();
        }
    }

    private void PaneSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        CaptureEditorPreviewWidthRatio();
        _scrollSync.InvalidateLayout();
        ScheduleDocumentStateSave();
    }

    private void CaptureEditorPreviewWidthRatio()
    {
        if (!_markdown || !_showPreview)
        {
            return;
        }

        double editorW = EditorColumn.ActualWidth;
        double previewW = PreviewColumn.ActualWidth;
        double total = editorW + previewW;
        if (total > 10)
        {
            _editorWidthRatio = Math.Clamp(editorW / total, 0.2, 0.8);
            EditorColumn.Width = new GridLength(_editorWidthRatio, GridUnitType.Star);
            PreviewColumn.Width = new GridLength(1.0 - _editorWidthRatio, GridUnitType.Star);
        }
    }

    private void FloatingOutlineBackdrop_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_outlineFloating && OutlineOpen)
        {
            e.Handled = true;
            SetOutlineOpen(false, focusEditor: true);
        }
    }

    private bool TryCloseFloatingOutlineOnEscape()
    {
        if (_outlineFloating && OutlineOpen)
        {
            SetOutlineOpen(false, focusEditor: true);
            return true;
        }
        return false;
    }

    private void SyncScrollToggle_Click(object sender, RoutedEventArgs e)
    {
        SyncScrollEnabled = !SyncScrollEnabled;
        if (Window.GetWindow(this) is MainWindow host)
        {
            host.DocumentStates.DefaultSyncScrollEnabled = SyncScrollEnabled;
        }

        UpdateEditorToolbarLayout();
        if (SyncScrollEnabled && _markdown && _showPreview)
        {
            SyncPreviewFromEditor(force: true);
        }

        ScheduleDocumentStateSave();
    }

    private void JumpToHeading(MarkdownOutlineNode node)
    {
        if (IsInstantRenderMode)
        {
            InstantEditor.ScrollToSourceLine(node.SourceLine);
            _savedEditorAnchorLine = node.SourceLine;
            _savedActiveSectionKey = node.Key;
            _outlinePane?.SetActiveHeading(node.Key, scrollIntoView: true);
            ScheduleDocumentStateSave();

            if (_outlineFloating && OutlineOpen)
            {
                SetOutlineOpen(false, saveState: true, focusEditor: true);
            }
            return;
        }

        EnsureScrollViewersAttached();
        int offset = Math.Clamp(node.SourceOffset, 0, Editor.Text.Length);

        // Requirement 1.3.10: Outline navigation must never modify text, select text, or push Undo entries.
        _suppressEditorScroll = true;
        _suppressPreviewScroll = true;
        try
        {
            if (_editorScroll is not null)
            {
                Rect rect = Editor.GetRectFromCharacterIndex(offset);
                if (!rect.IsEmpty && double.IsFinite(rect.Top))
                {
                    double targetEditorY = Math.Clamp(rect.Top + _editorScroll.VerticalOffset - HeadingTopPadding,
                        0, _editorScroll.ScrollableHeight);
                    _editorScroll.ScrollToVerticalOffset(targetEditorY);
                }
                else
                {
                    Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(offset));
                }
            }

            if (_markdown && _showPreview && _previewScroll is not null)
            {
                _scrollSync.EnsureMeasured(Editor, _editorScroll, Preview, _previewScroll);
                if (_scrollSync.TryGetPreviewOffsetForSourceLine(node.SourceLine, HeadingTopPadding,
                    _previewScroll.ScrollableHeight, out double targetPreviewY))
                {
                    _previewScroll.ScrollToVerticalOffset(targetPreviewY);
                }
                else if (_editorScroll is not null)
                {
                    double fallback = _scrollSync.ComputePreviewOffset(
                        _editorScroll.VerticalOffset, _editorScroll.ScrollableHeight, _previewScroll.ScrollableHeight);
                    _previewScroll.ScrollToVerticalOffset(fallback);
                }
            }
        }
        finally
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                _suppressEditorScroll = false;
                _suppressPreviewScroll = false;
            }));
        }

        _savedEditorAnchorLine = node.SourceLine;
        _savedActiveSectionKey = node.Key;
        _outlinePane?.SetActiveHeading(node.Key, scrollIntoView: true);
        ScheduleDocumentStateSave();

        if (_outlineFloating && OutlineOpen)
        {
            SetOutlineOpen(false, saveState: true, focusEditor: true);
        }
    }

    private void JumpToDocumentBoundary(bool toBottom)
    {
        if (IsInstantRenderMode)
        {
            InstantEditor.ScrollToBoundary(toBottom);
            int targetLine = toBottom ? Math.Max(0, _lineMap.OriginalLineCount - 1) : 0;
            UpdateActiveOutlineForLine(targetLine, scrollIntoView: true);
            ScheduleDocumentStateSave();
            return;
        }

        EnsureScrollViewersAttached();
        _suppressEditorScroll = true;
        _suppressPreviewScroll = true;
        try
        {
            if (_editorScroll is not null)
            {
                _editorScroll.ScrollToVerticalOffset(toBottom ? _editorScroll.ScrollableHeight : 0);
            }
            if (_markdown && _showPreview && _previewScroll is not null)
            {
                _previewScroll.ScrollToVerticalOffset(toBottom ? _previewScroll.ScrollableHeight : 0);
            }
        }
        finally
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                _suppressEditorScroll = false;
                _suppressPreviewScroll = false;
            }));
        }

        int line = toBottom ? Math.Max(0, _lineMap.OriginalLineCount - 1) : 0;
        UpdateActiveOutlineForLine(line, scrollIntoView: true);
        ScheduleDocumentStateSave();
    }

    internal void SyncAfterProgrammaticEditorJump(int targetOffset)
    {
        EnsureScrollViewersAttached();
        int sourceLine = _lineMap.GetOriginalLineForOffset(Math.Clamp(targetOffset, 0, Editor.Text.Length));
        UpdateActiveOutlineForLine(sourceLine, scrollIntoView: true);

        if (_markdown && _showPreview && SyncScrollEnabled)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => SyncPreviewFromEditor(force: true)));
        }
    }

    private void EditorScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_loading || _restoringState || _suppressEditorScroll)
        {
            return;
        }

        if (Math.Abs(e.VerticalChange) < 0.1 && Math.Abs(e.ExtentHeightChange) < 0.1)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (_syncLeader == SyncLeader.Preview && now < _syncLeaderUntilTick)
        {
            return;
        }

        if (Math.Abs(e.VerticalChange) >= 0.1)
        {
            _syncLeader = SyncLeader.Editor;
            _syncLeaderUntilTick = now + 180;
            ScheduleDocumentStateSave();
        }

        // Throttle outline active chapter updates to avoid extra work during 120Hz wheel spins.
        if (now - _lastOutlineHighlightTick >= 40)
        {
            _lastOutlineHighlightTick = now;
            UpdateActiveOutlineForLine(GetCurrentEditorTopSourceLine(), scrollIntoView: true);
        }

        if (SyncScrollEnabled && _markdown && _showPreview)
        {
            if (now - _lastSyncForwardTick >= 16)
            {
                _lastSyncForwardTick = now;
                _pendingForwardSync = false;
                SyncPreviewFromEditor(force: false);
            }
            else if (!_pendingForwardSync)
            {
                _pendingForwardSync = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    _pendingForwardSync = false;
                    if (SyncScrollEnabled && _markdown && _showPreview && _syncLeader == SyncLeader.Editor)
                    {
                        _lastSyncForwardTick = Environment.TickCount64;
                        SyncPreviewFromEditor(force: false);
                    }
                }));
            }
        }
    }

    private void PreviewHost_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0 || Keyboard.Modifiers == ModifierKeys.Control)
        {
            return;
        }

        EnsureScrollViewersAttached();
        if (_previewScroll is null || Preview.Document is null)
        {
            return;
        }

        // Shift+Wheel scrolls horizontally inside wide code blocks, tables, or display math.
        if (Keyboard.Modifiers == ModifierKeys.Shift &&
            e.OriginalSource is DependencyObject source &&
            FindNestedHorizontalScroller(source, _previewScroll) is { } horizontalScroller)
        {
            double nextH = Math.Clamp(
                horizontalScroller.HorizontalOffset - (e.Delta / 120.0) * 64.0,
                0,
                horizontalScroller.ScrollableWidth);
            horizontalScroller.ScrollToHorizontalOffset(nextH);
            e.Handled = true;
            return;
        }

        const double pixelsPerWheelLine = 32.0;
        int wheelLines = SystemParameters.WheelScrollLines;
        double deltaPx = wheelLines < 0
            ? (e.Delta / 120.0) * Math.Max(48.0, _previewScroll.ViewportHeight * 0.85)
            : (e.Delta / 120.0) * Math.Max(1, wheelLines) * pixelsPerWheelLine;

        _suppressPreviewScroll = false;
        _syncLeader = SyncLeader.Preview;
        _syncLeaderUntilTick = Environment.TickCount64 + 180;

        double targetOffset = Math.Clamp(_previewScroll.VerticalOffset - deltaPx, 0, _previewScroll.ScrollableHeight);
        _previewScroll.ScrollToVerticalOffset(targetOffset);
        e.Handled = true;
    }

    private static ScrollViewer? FindNestedHorizontalScroller(DependencyObject? node, ScrollViewer outerPreviewScroll)
    {
        while (node is not null && !ReferenceEquals(node, outerPreviewScroll))
        {
            if (node is ScrollViewer sv && sv.ScrollableWidth > 0.5)
            {
                return sv;
            }

            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return null;
    }

    private void PreviewScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_loading || _restoringState || _suppressPreviewScroll)
        {
            return;
        }

        if (Math.Abs(e.VerticalChange) < 0.1)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (_syncLeader == SyncLeader.Editor && now < _syncLeaderUntilTick)
        {
            return;
        }

        _syncLeader = SyncLeader.Preview;
        _syncLeaderUntilTick = now + 180;
        ScheduleDocumentStateSave();

        if (_previewScroll is not null && now - _lastOutlineHighlightTick >= 40)
        {
            _lastOutlineHighlightTick = now;
            if (_scrollSync.EnsureMeasured(Editor, _editorScroll, Preview, _previewScroll))
            {
                int previewLine = _scrollSync.FindSourceLineAtPreviewOffset(_previewScroll.VerticalOffset);
                UpdateActiveOutlineForLine(previewLine, scrollIntoView: true);
            }
        }

        if (SyncScrollEnabled && _markdown && _showPreview)
        {
            if (now - _lastSyncReverseTick >= 16)
            {
                _lastSyncReverseTick = now;
                _pendingReverseSync = false;
                SyncEditorFromPreview();
            }
            else if (!_pendingReverseSync)
            {
                _pendingReverseSync = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    _pendingReverseSync = false;
                    if (SyncScrollEnabled && _markdown && _showPreview && _syncLeader == SyncLeader.Preview)
                    {
                        _lastSyncReverseTick = Environment.TickCount64;
                        SyncEditorFromPreview();
                    }
                }));
            }
        }
    }

    private void SyncPreviewFromEditor(bool force)
    {
        EnsureScrollViewersAttached();
        if (!_markdown || !_showPreview || _editorScroll is null || _previewScroll is null || Preview.Document is null)
        {
            return;
        }

        if (!force && !SyncScrollEnabled)
        {
            return;
        }

        _scrollSync.EnsureMeasured(Editor, _editorScroll, Preview, _previewScroll);
        double target = _scrollSync.ComputePreviewOffset(
            _editorScroll.VerticalOffset,
            _editorScroll.ScrollableHeight,
            _previewScroll.ScrollableHeight);

        if (Math.Abs(_previewScroll.VerticalOffset - target) < 0.8)
        {
            return;
        }

        _suppressPreviewScroll = true;
        try
        {
            _previewScroll.ScrollToVerticalOffset(target);
        }
        finally
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _suppressPreviewScroll = false));
        }
    }

    private void SyncEditorFromPreview()
    {
        EnsureScrollViewersAttached();
        if (!_markdown || !_showPreview || !SyncScrollEnabled || _editorScroll is null || _previewScroll is null || Preview.Document is null)
        {
            return;
        }

        _scrollSync.EnsureMeasured(Editor, _editorScroll, Preview, _previewScroll);
        double target = _scrollSync.ComputeEditorOffset(
            _previewScroll.VerticalOffset,
            _previewScroll.ScrollableHeight,
            _editorScroll.ScrollableHeight);

        if (Math.Abs(_editorScroll.VerticalOffset - target) < 0.8)
        {
            return;
        }

        // Requirement 2.1.7: Only scroll Editor's ScrollViewer — never touch keyboard focus or caret!
        _suppressEditorScroll = true;
        try
        {
            _editorScroll.ScrollToVerticalOffset(target);
        }
        finally
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _suppressEditorScroll = false));
        }
    }

    private void OnPreviewImageLayoutChanged()
    {
        _scrollSync.InvalidateLayout();
        if (_pendingRestore is not null)
        {
            int gen = _restoreGeneration;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ApplyPendingRestore(gen)));
        }
        else if (SyncScrollEnabled && _markdown && _showPreview && _syncLeader == SyncLeader.Editor)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => SyncPreviewFromEditor(force: false)));
        }
    }

    private void RefreshOutlineOnly()
    {
        if (!_markdown)
        {
            _outlineItems = [];
            _lineMap = ProcessedLineMap.BuildIdentity(Editor.Text);
            _outlinePane?.UpdateHeadings([]);
            return;
        }

        var (outline, lineMap) = MarkdownPreview.ParseOutlineOnly(Editor.Text, _path);
        _outlineItems = outline;
        _lineMap = lineMap;
        _outlinePane?.UpdateHeadings(_outlineItems);
        UpdateActiveOutlineForLine(GetCurrentEditorTopSourceLine(), scrollIntoView: false);
    }

    private int GetCurrentEditorTopSourceLine()
    {
        if (IsInstantRenderMode)
        {
            return InstantEditor.GetTopVisibleSourceLine();
        }

        EnsureScrollViewersAttached();
        if (Editor.Text.Length == 0)
        {
            return 0;
        }

        if (_editorScroll is { VerticalOffset: <= 0.5 })
        {
            return 0;
        }

        int charIndex = Editor.GetCharacterIndexFromPoint(new Point(12, 12), snapToText: true);
        if (charIndex < 0)
        {
            charIndex = Editor.CaretIndex;
        }

        return _lineMap.GetOriginalLineForOffset(Math.Clamp(charIndex, 0, Editor.Text.Length));
    }

    private void UpdateActiveOutlineFromCaret()
    {
        if (!_markdown || _outlineItems.Count == 0)
        {
            return;
        }

        int line = _lineMap.GetOriginalLineForOffset(Math.Clamp(GetActiveCaretIndex(), 0, Editor.Text.Length));
        UpdateActiveOutlineForLine(line, scrollIntoView: true);
    }

    private void UpdateActiveOutlineForLine(int sourceLine, bool scrollIntoView)
    {
        _savedEditorAnchorLine = Math.Max(0, sourceLine);
        if (_outlineItems.Count == 0)
        {
            _savedActiveSectionKey = null;
            return;
        }

        string? key = MarkdownOutline.FindActiveHeadingKey(_outlineItems, sourceLine);
        _savedActiveSectionKey = key;
        if (OutlineOpen)
        {
            _outlinePane?.SetActiveHeading(key, scrollIntoView);
        }
    }

    internal DocumentPaneState CaptureCurrentDocumentState()
    {
        EnsureScrollViewersAttached();
        CaptureEditorPreviewWidthRatio();

        int anchorLine = GetCurrentEditorTopSourceLine();
        if (_outlineItems.Count > 0)
        {
            _savedActiveSectionKey = MarkdownOutline.FindActiveHeadingKey(_outlineItems, anchorLine);
        }

        return new DocumentPaneState
        {
            CaretIndex = Math.Clamp(GetActiveCaretIndex(), 0, Editor.Text.Length),
            SelectionStart = Math.Clamp(GetActiveSelectionStart(), 0, Editor.Text.Length),
            SelectionLength = Math.Clamp(GetActiveSelectionLength(), 0, Editor.Text.Length),
            EditorVerticalOffset = _editorScroll?.VerticalOffset ?? Editor.VerticalOffset,
            PreviewVerticalOffset = _previewScroll?.VerticalOffset ?? 0,
            InstantRenderVerticalOffset = IsInstantRenderMode ? InstantEditor.CaptureScrollOffset() : _savedInstantScrollOffset,
            AnchorSourceLine = anchorLine,
            ActiveSectionKey = _savedActiveSectionKey,
            EditorWidthRatio = _editorWidthRatio,
            ShowPreview = IsSplitPreviewMode,
            EditMode = _markdown ? EditMode : MarkdownEditMode.Source,
            ShowOutline = _markdown && OutlineOpen,
            OutlineWidth = Math.Clamp(_outlineWidth, MinOutlineWidth, MaxOutlineWidth),
            CollapsedOutlineKeys = _outlinePane is not null ? [.. _outlinePane.CollapsedKeys] : [],
            SyncScrollEnabled = SyncScrollEnabled,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    internal void SaveCurrentDocumentState(bool immediate = false)
    {
        if (_loading || _restoringState || EditorView.Visibility != Visibility.Visible ||
            Note is not { } note || string.IsNullOrWhiteSpace(note.Path))
        {
            return;
        }

        if (Window.GetWindow(this) is not MainWindow host)
        {
            return;
        }

        host.DocumentStates.SetState(note.Path, PaneSlot, CaptureCurrentDocumentState(), immediate);
    }

    private void ScheduleDocumentStateSave()
    {
        if (_loading || _restoringState || Note is null)
        {
            return;
        }

        SaveCurrentDocumentState(immediate: false);
    }

    private void PrepareDocumentStateOnAttach(NoteBuffer? note)
    {
        _restoreGeneration++;
        _pendingRestore = null;
        _scrollSync.Clear();
        _outlineItems = [];
        _lineMap = ProcessedLineMap.BuildIdentity(note?.Text ?? "");

        if (note is null)
        {
            SetOutlineOpen(false, saveState: false);
            return;
        }

        bool md = NoteFiles.IsMarkdown(note.Path);
        var host = Window.GetWindow(this) as MainWindow;
        DocumentPaneState? saved = host?.DocumentStates.GetState(note.Path, PaneSlot);
        bool skipPos = _skipNextPositionRestore;
        _skipNextPositionRestore = false;

        _restoringState = true;
        try
        {
            MarkdownEditMode resolvedMode;
            if (!md)
            {
                resolvedMode = MarkdownEditMode.Source;
            }
            else if (saved?.EditMode is { } savedMode)
            {
                resolvedMode = savedMode;
            }
            else if (saved is not null)
            {
                resolvedMode = saved.ShowPreview ? MarkdownEditMode.SplitPreview : MarkdownEditMode.Source;
            }
            else
            {
                resolvedMode = host?.DocumentStates.DefaultEditMode ?? MarkdownEditMode.SplitPreview;
            }

            EditMode = resolvedMode;
            _showPreview = md && resolvedMode == MarkdownEditMode.SplitPreview;
            PreviewOpen = _showPreview;
            _savedInstantScrollOffset = saved?.InstantRenderVerticalOffset ?? 0;
            _savedSourceScrollOffset = saved?.EditorVerticalOffset ?? 0;
            _savedSplitPreviewScrollOffset = saved?.PreviewVerticalOffset ?? 0;
            _editorWidthRatio = Math.Clamp(saved?.EditorWidthRatio ?? 0.5, 0.2, 0.8);
            _pendingRestoreRatio = _editorWidthRatio;
            _outlineWidth = Math.Clamp(saved?.OutlineWidth ?? DefaultOutlineWidth, MinOutlineWidth, MaxOutlineWidth);
            SyncScrollEnabled = saved?.SyncScrollEnabled ?? (host?.DocumentStates.DefaultSyncScrollEnabled ?? true);

            if (md)
            {
                var pane = EnsureOutlinePane();
                pane.LoadCollapsedKeys(saved?.CollapsedOutlineKeys);
                OutlineOpen = saved?.ShowOutline ?? false;
            }
            else
            {
                OutlineOpen = false;
            }

            if (!skipPos && saved is not null &&
                (saved.CaretIndex > 0 || saved.SelectionLength > 0 || saved.EditorVerticalOffset > 1 ||
                 saved.PreviewVerticalOffset > 1 || saved.InstantRenderVerticalOffset > 1 || saved.AnchorSourceLine > 0))
            {
                _pendingRestore = saved;
                // Place caret safely right away (under _loading = true -> zero undo/dirty impact).
                int safeCaret = Math.Clamp(saved.SelectionStart > 0 ? saved.SelectionStart : saved.CaretIndex, 0, Editor.Text.Length);
                int safeSelLen = Math.Clamp(saved.SelectionLength, 0, Editor.Text.Length - safeCaret);
                Editor.Select(safeCaret, safeSelLen);
                // Avoid visible flash at top before jumping to restored position.
                if (EditorSplitGrid is not null)
                {
                    EditorSplitGrid.Opacity = 0;
                }
            }
            else
            {
                Editor.CaretIndex = 0;
                Editor.ScrollToHome();
                if (EditorSplitGrid is not null)
                {
                    EditorSplitGrid.Opacity = 1;
                }
            }
        }
        finally
        {
            if (_pendingRestore is null)
            {
                _restoringState = false;
            }
        }

        UpdateOutlinePresentation();
    }

    private void SchedulePendingRestore()
    {
        if (_pendingRestore is null)
        {
            if (EditorSplitGrid is not null && EditorSplitGrid.Opacity < 1)
            {
                EditorSplitGrid.Opacity = 1;
            }
            _restoringState = false;
            return;
        }

        int gen = _restoreGeneration;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ApplyPendingRestore(gen)));
    }

    private void ApplyPendingRestore(int generation)
    {
        if (generation != _restoreGeneration || _pendingRestore is not { } saved || Note is null)
        {
            if (EditorSplitGrid is not null)
            {
                EditorSplitGrid.Opacity = 1;
            }
            _restoringState = false;
            return;
        }

        EnsureScrollViewersAttached();
        _suppressEditorScroll = true;
        _suppressPreviewScroll = true;
        try
        {
            if (IsInstantRenderMode)
            {
                if (saved.InstantRenderVerticalOffset > 1)
                {
                    InstantEditor.RestoreScrollOffset(saved.InstantRenderVerticalOffset);
                }
                else if (saved.AnchorSourceLine > 0)
                {
                    InstantEditor.ScrollToSourceLine(saved.AnchorSourceLine);
                }
                UpdateActiveOutlineForLine(saved.AnchorSourceLine, scrollIntoView: true);
                UpdateCaretStatus();
            }
            else
            {
                int safeCaret = Math.Clamp(saved.SelectionStart > 0 ? saved.SelectionStart : saved.CaretIndex, 0, Editor.Text.Length);
                int safeSelLen = Math.Clamp(saved.SelectionLength, 0, Editor.Text.Length - safeCaret);
                if (Editor.SelectionStart != safeCaret || Editor.SelectionLength != safeSelLen)
                {
                    Editor.Select(safeCaret, safeSelLen);
                }

                // Compute editor restore position: prefer AnchorSourceLine when available so content/width changes stay on topic.
                double targetEditorOffset = saved.EditorVerticalOffset;
                if (_editorScroll is not null)
                {
                    if (saved.AnchorSourceLine > 0 && _lineMap.OriginalLineCount > 0)
                    {
                        int anchorOffset = _lineMap.GetOffsetForOriginalLine(saved.AnchorSourceLine);
                        Rect rect = Editor.GetRectFromCharacterIndex(Math.Clamp(anchorOffset, 0, Editor.Text.Length));
                        if (!rect.IsEmpty && double.IsFinite(rect.Top))
                        {
                            double anchorY = Math.Max(0, rect.Top + _editorScroll.VerticalOffset - HeadingTopPadding);
                            targetEditorOffset = Math.Abs(anchorY - saved.EditorVerticalOffset) > 60
                                ? anchorY
                                : saved.EditorVerticalOffset;
                        }
                    }

                    _editorScroll.ScrollToVerticalOffset(Math.Clamp(targetEditorOffset, 0, _editorScroll.ScrollableHeight));
                }

                if (_markdown && _showPreview && _previewScroll is not null && Preview.Document is not null)
                {
                    _scrollSync.EnsureMeasured(Editor, _editorScroll, Preview, _previewScroll);
                    double targetPreviewOffset = saved.PreviewVerticalOffset;
                    if (saved.AnchorSourceLine > 0 &&
                        _scrollSync.TryGetPreviewOffsetForSourceLine(saved.AnchorSourceLine, HeadingTopPadding,
                            _previewScroll.ScrollableHeight, out double anchorPreviewY) &&
                        Math.Abs(anchorPreviewY - saved.PreviewVerticalOffset) > 80)
                    {
                        targetPreviewOffset = anchorPreviewY;
                    }
                    else if (SyncScrollEnabled && _editorScroll is not null && saved.PreviewVerticalOffset <= 0.5 && _editorScroll.VerticalOffset > 1)
                    {
                        targetPreviewOffset = _scrollSync.ComputePreviewOffset(
                            _editorScroll.VerticalOffset, _editorScroll.ScrollableHeight, _previewScroll.ScrollableHeight);
                    }

                    _previewScroll.ScrollToVerticalOffset(Math.Clamp(targetPreviewOffset, 0, _previewScroll.ScrollableHeight));
                }

                UpdateActiveOutlineForLine(saved.AnchorSourceLine, scrollIntoView: true);
                UpdateCaretStatus();
            }
        }
        finally
        {
            if (EditorSplitGrid is not null)
            {
                EditorSplitGrid.Opacity = 1;
            }

            _pendingRestore = null;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                _suppressEditorScroll = false;
                _suppressPreviewScroll = false;
                _restoringState = false;
            }));
        }
    }
}
