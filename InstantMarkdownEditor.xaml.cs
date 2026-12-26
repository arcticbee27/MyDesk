using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MyDesk;

public sealed class InstantBlockItem : INotifyPropertyChanged
{
    private static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    private bool _isEditing;
    private string _editText = "";
    private FlowDocument? _renderedDocument;
    private UIElement? _livePreviewVisual;

    internal int Index { get; set; }
    internal MarkdownBlockKind Kind { get; set; }
    internal int HeadingLevel { get; set; }
    internal int StartLine { get; set; }
    internal int EndLine { get; set; }
    internal int StartOffset { get; set; }
    internal int EndOffset { get; set; }
    internal string Fingerprint { get; set; } = "";
    internal MarkdownSourceBlock? SourceBlock { get; set; }
    internal int PriorImageCount { get; set; }
    internal bool ContainsImages { get; set; }
    internal bool ContainsTasks { get; set; }
    internal bool NeedsRender { get; set; } = true;

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value)
            {
                return;
            }
            _isEditing = value;
            OnPropertyChanged(nameof(IsEditing));
        }
    }

    public string EditText
    {
        get => _editText;
        set
        {
            if (string.Equals(_editText, value, StringComparison.Ordinal))
            {
                return;
            }
            _editText = value;
            UpdateDynamicHeadingStyle();
            OnPropertyChanged(nameof(EditText));
        }
    }

    public FlowDocument? RenderedDocument
    {
        get => _renderedDocument;
        set
        {
            if (ReferenceEquals(_renderedDocument, value))
            {
                return;
            }
            _renderedDocument = value;
            OnPropertyChanged(nameof(RenderedDocument));
        }
    }

    public UIElement? LivePreviewVisual
    {
        get => _livePreviewVisual;
        set
        {
            if (ReferenceEquals(_livePreviewVisual, value))
            {
                return;
            }
            _livePreviewVisual = value;
            OnPropertyChanged(nameof(LivePreviewVisual));
            OnPropertyChanged(nameof(HasLivePreview));
        }
    }

    public bool HasLivePreview => _livePreviewVisual is not null;

    public FontFamily EditorFontFamily =>
        Kind is MarkdownBlockKind.CodeBlock or MarkdownBlockKind.Table or MarkdownBlockKind.MathBlock
            ? MonoFont
            : UiFont;

    public double EditorFontSize => Kind switch
    {
        MarkdownBlockKind.Heading => HeadingLevel switch
        {
            1 => 28,
            2 => 23,
            3 => 20,
            4 => 18,
            5 => 17,
            _ => 16
        },
        MarkdownBlockKind.CodeBlock or MarkdownBlockKind.Table or MarkdownBlockKind.MathBlock => 15,
        _ => 17
    };

    public FontWeight EditorFontWeight =>
        Kind == MarkdownBlockKind.Heading ? FontWeights.SemiBold : FontWeights.Normal;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void NotifyStyleChanged()
    {
        OnPropertyChanged(nameof(EditorFontFamily));
        OnPropertyChanged(nameof(EditorFontSize));
        OnPropertyChanged(nameof(EditorFontWeight));
    }

    private void UpdateDynamicHeadingStyle()
    {
        if (Kind is MarkdownBlockKind.CodeBlock or MarkdownBlockKind.MathBlock or MarkdownBlockKind.Table or MarkdownBlockKind.Details)
        {
            return;
        }

        int newLevel = DetectAtxHeadingLevel(_editText);
        if (newLevel > 0)
        {
            if (Kind != MarkdownBlockKind.Heading || HeadingLevel != newLevel)
            {
                Kind = MarkdownBlockKind.Heading;
                HeadingLevel = newLevel;
                NotifyStyleChanged();
            }
        }
        else if (Kind == MarkdownBlockKind.Heading && !_editText.Contains('\n'))
        {
            Kind = MarkdownBlockKind.Paragraph;
            HeadingLevel = 0;
            NotifyStyleChanged();
        }
    }

    internal static int DetectAtxHeadingLevel(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        int i = 0;
        while (i < text.Length && i < 3 && text[i] == ' ')
        {
            i++;
        }

        int hashes = 0;
        while (i + hashes < text.Length && hashes < 6 && text[i + hashes] == '#')
        {
            hashes++;
        }

        if (hashes > 0 && i + hashes < text.Length && text[i + hashes] == ' ')
        {
            return hashes;
        }

        return 0;
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public partial class InstantMarkdownEditor : UserControl
{
    private readonly ObservableCollection<InstantBlockItem> _blocks = [];
    private readonly Dictionary<string, int> _footnoteCitationBlocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly MarkdownPreview _blockRenderer = new();
    private MarkdownParsedSnapshot? _snapshot;
    private string _fullText = "";
    private string? _notePath;
    private ScrollViewer? _scrollViewer;
    private TextBox? _activeTextBox;
    private InstantBlockItem? _activeBlock;
    private InstantBlockItem? _contextMenuBlock;
    private bool _suppressEditSync;
    private bool _suppressSelectionSync;
    private bool _isImeComposing;
    private long _lastBlockPasteTick;
    private int _activeMenuHoldCount;
    private int _pendingLocalCaret = -1;
    private int _pendingLocalSelLen;
    private bool _pendingFocusActive;
    private int _docCaretOffset;
    private int _docSelectionLength;
    private double _lastRenderWidth = 640;
    private bool _lastNotifiedBlockEditing;
    private bool _ensureCaretVisibleScheduled;

    internal event Action<string, int, int>? DocumentTextEdited;
    internal event Action<int, int>? CaretOrSelectionChanged;
    internal event Action<bool>? BlockEditingStateChanged;
    internal event Action<int>? VisibleTopLineChanged;
    internal event Action<double>? ScrollOffsetChanged;
    internal event Action<bool>? UndoRedoRequested;
    internal event Action<string, string>? ImageOpenRequested;
    internal event Action<int, string, int>? ImageResizeRequested;
    internal event Action<int, string>? ImageDeleteRequested;
    internal event Action<int, bool>? TaskToggleRequested;
    internal event Action<MarkdownOutlineItem>? HeadingSelectRequested;
    internal event Action<CoursewareLinkTarget>? CoursewareLinkRequested;
    internal event Action<string>? StatusNoticeRequested;
    internal event Func<KeyEventArgs, int, int, bool>? InterceptKeyDown;
    internal event Func<string, int, int, bool>? InterceptTextInput;
    internal event Func<IDataObject, int, int, bool>? InterceptPaste;
    internal event Action<DragEventArgs, int>? ImageDropRequested;
    internal event Action<ContextMenu, TextBox?, InstantBlockItem?>? ContextMenuRequested;

    internal int CaretOffset => _docCaretOffset;
    internal int SelectionStart => _docCaretOffset;
    internal int SelectionLength => _docSelectionLength;
    internal bool IsReadOnly { get; set; }
    internal string? LibraryRoot { get; set; }
    internal SplitPaneSide CoursewareJumpSide { get; set; } = SplitPaneSide.Left;
    internal bool IsBlockEditing => _activeBlock is { IsEditing: true };

    private void NotifyBlockEditingStateChanged()
    {
        bool editing = IsBlockEditing;
        if (editing == _lastNotifiedBlockEditing)
        {
            return;
        }

        _lastNotifiedBlockEditing = editing;
        BlockEditingStateChanged?.Invoke(editing);
    }

    public InstantMarkdownEditor()
    {
        InitializeComponent();
        BlockList.ItemsSource = _blocks;
        PreviewKeyDown += Root_PreviewKeyDown;
        PreviewTextInput += Root_PreviewTextInput;
        Loaded += (_, _) => EnsureScrollViewer();
    }

    internal void BeginMenuInteraction(ContextMenu menu)
    {
        _activeMenuHoldCount++;
        RoutedEventHandler? onClosed = null;
        onClosed = (_, _) =>
        {
            menu.Closed -= onClosed;
            _activeMenuHoldCount = Math.Max(0, _activeMenuHoldCount - 1);
            var blockAtClose = _activeBlock;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_activeMenuHoldCount == 0 &&
                    ReferenceEquals(_activeBlock, blockAtClose) &&
                    _activeTextBox is not null &&
                    !_activeTextBox.IsKeyboardFocusWithin &&
                    Window.GetWindow(this) is { IsActive: true } &&
                    !IsFocusInMenuOrToolbarDropdown())
                {
                    DeactivateCurrentBlock();
                }
            }));
        };
        menu.Closed += onClosed;
    }

    internal bool TryApplySelectionInPlace(int selStart, int selLen)
    {
        if (_activeBlock is not { IsEditing: true } block ||
            _activeTextBox is not { IsVisible: true } tb ||
            !ReferenceEquals(tb.DataContext, block))
        {
            return false;
        }

        if (selStart < block.StartOffset || selStart + selLen > block.EndOffset)
        {
            return false;
        }

        int localStart = Math.Clamp(selStart - block.StartOffset, 0, tb.Text.Length);
        int localLen = Math.Clamp(selLen, 0, Math.Max(0, tb.Text.Length - localStart));
        _suppressSelectionSync = true;
        try
        {
            tb.Select(localStart, localLen);
            if (!tb.IsKeyboardFocused)
            {
                tb.Focus();
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        _docCaretOffset = Math.Clamp(selStart, 0, _fullText.Length);
        _docSelectionLength = Math.Clamp(selLen, 0, _fullText.Length - _docCaretOffset);
        CaretOrSelectionChanged?.Invoke(_docCaretOffset, _docSelectionLength);
        return true;
    }

    internal bool TryApplyEditInPlace(
        string nextFullText,
        int replaceStart,
        int replaceLength,
        string replacement,
        int selStart,
        int selLen)
    {
        if (_activeBlock is not { IsEditing: true } block ||
            _activeTextBox is not { IsVisible: true } tb ||
            !ReferenceEquals(tb.DataContext, block))
        {
            return false;
        }

        int blockStart = block.StartOffset;
        int blockEnd = block.EndOffset;
        int replaceEnd = replaceStart + replaceLength;
        if (replaceStart < blockStart || replaceEnd > blockEnd)
        {
            return false;
        }

        int delta = replacement.Length - replaceLength;
        int nextBlockEnd = blockEnd + delta;
        if (nextBlockEnd < blockStart || nextBlockEnd > nextFullText.Length)
        {
            return false;
        }

        if (selStart < blockStart || selStart + selLen > nextBlockEnd)
        {
            return false;
        }

        string nextBlockText = nextFullText.Substring(blockStart, nextBlockEnd - blockStart);
        int localSelStart = selStart - blockStart;
        int localSelLen = selLen;

        _fullText = nextFullText;
        block.EndOffset = nextBlockEnd;
        block.Fingerprint = "";
        block.NeedsRender = true;

        if (delta != 0)
        {
            foreach (var other in _blocks)
            {
                if (!ReferenceEquals(other, block) && other.StartOffset >= blockEnd)
                {
                    other.StartOffset += delta;
                    other.EndOffset += delta;
                }
            }
        }

        _suppressEditSync = true;
        _suppressSelectionSync = true;
        try
        {
            block.EditText = nextBlockText;
            if (!string.Equals(tb.Text, nextBlockText, StringComparison.Ordinal))
            {
                tb.Text = nextBlockText;
            }
            tb.Select(Math.Clamp(localSelStart, 0, tb.Text.Length),
                Math.Clamp(localSelLen, 0, Math.Max(0, tb.Text.Length - localSelStart)));
            if (!tb.IsKeyboardFocused)
            {
                tb.Focus();
            }
        }
        finally
        {
            _suppressSelectionSync = false;
            _suppressEditSync = false;
        }

        if (replacement.IndexOfAny(['\r', '\n']) >= 0)
        {
            ScheduleEnsureActiveCaretVisible();
        }

        if (block.Kind == MarkdownBlockKind.MathBlock)
        {
            UpdateLiveMathPreview(block);
        }

        _docCaretOffset = Math.Clamp(selStart, 0, _fullText.Length);
        _docSelectionLength = Math.Clamp(selLen, 0, _fullText.Length - _docCaretOffset);
        CaretOrSelectionChanged?.Invoke(_docCaretOffset, _docSelectionLength);
        return true;
    }

    internal void SyncFromSource(
        string text,
        string? notePath,
        int caretOffset,
        int selectionLength,
        bool preserveActiveEditor = false,
        bool focusActive = false,
        bool scrollIntoView = false)
    {
        text ??= "";
        _fullText = text;
        _notePath = notePath;
        _docCaretOffset = Math.Clamp(caretOffset, 0, text.Length);
        _docSelectionLength = Math.Clamp(selectionLength, 0, text.Length - _docCaretOffset);

        var snapshot = SharedMarkdownParseCache.GetOrParse(notePath, text);
        _snapshot = snapshot;

        double renderWidth = GetRenderWidth();
        bool widthChanged = Math.Abs(renderWidth - _lastRenderWidth) >= 8.0;
        _lastRenderWidth = renderWidth;

        if (snapshot.Blocks.Count == 0)
        {
            _suppressEditSync = true;
            try
            {
                bool shouldEditEmpty = focusActive || (preserveActiveEditor && _activeBlock is not null);
                if (shouldEditEmpty)
                {
                    if (_blocks.Count != 1 || _blocks[0].SourceBlock is not null)
                    {
                        ClearBlockVisuals();
                        var emptyItem = CreateEmptyDraftBlock(0, text);
                        _blocks.Add(emptyItem);
                        _activeBlock = emptyItem;
                    }
                    else
                    {
                        _blocks[0].EditText = text;
                        _blocks[0].EndOffset = text.Length;
                        _blocks[0].IsEditing = true;
                        _activeBlock = _blocks[0];
                    }
                }
                else
                {
                    ClearBlockVisuals();
                    _activeBlock = null;
                    _activeTextBox = null;
                }
            }
            finally
            {
                _suppressEditSync = false;
            }

            UpdateEmptyPlaceholder();
            NotifyBlockEditingStateChanged();
            if (focusActive && _activeBlock is not null)
            {
                _pendingLocalCaret = _docCaretOffset;
                _pendingLocalSelLen = _docSelectionLength;
                _pendingFocusActive = true;
                FocusActiveTextBoxDeferred();
            }
            return;
        }

        int maxParsedEndOffset = 0;
        MarkdownSourceBlock? lastBySourceOrder = null;
        for (int i = 0; i < snapshot.Blocks.Count; i++)
        {
            if (snapshot.Blocks[i].EndOffset >= maxParsedEndOffset)
            {
                maxParsedEndOffset = snapshot.Blocks[i].EndOffset;
                lastBySourceOrder = snapshot.Blocks[i];
            }
        }
        int targetCaret = _docCaretOffset;
        int targetSelLen = _docSelectionLength;
        bool caretOnTrailingBlankLine = focusActive && targetSelLen == 0 && targetCaret > maxParsedEndOffset;

        int activeIdx = _activeBlock is not null ? _blocks.IndexOf(_activeBlock) : -1;
        int keepEditIdx = -1;
        if (preserveActiveEditor && activeIdx >= 0 && activeIdx < snapshot.Blocks.Count)
        {
            keepEditIdx = activeIdx;
        }
        else if (focusActive && !caretOnTrailingBlankLine && _blocks.Count == snapshot.Blocks.Count)
        {
            int targetIdx = snapshot.FindBlockIndexForOffset(targetCaret);
            if (targetIdx >= 0 && targetIdx == activeIdx)
            {
                keepEditIdx = targetIdx;
            }
        }

        _suppressEditSync = true;
        _suppressSelectionSync = true;
        try
        {
            ReconcileBlocks(snapshot, widthChanged, keepEditIdx);
        }
        finally
        {
            _suppressSelectionSync = false;
            _suppressEditSync = false;
        }

        _docCaretOffset = Math.Clamp(targetCaret, 0, _fullText.Length);
        _docSelectionLength = Math.Clamp(targetSelLen, 0, _fullText.Length - _docCaretOffset);

        UpdateEmptyPlaceholder();
        if (caretOnTrailingBlankLine)
        {
            InsertAndActivateTrailingDraftBlock(_docCaretOffset, maxParsedEndOffset,
                lastBySourceOrder?.Kind == MarkdownBlockKind.Heading, scrollIntoView);
        }
        else if (focusActive)
        {
            ActivateBlockAtOffset(_docCaretOffset, _docSelectionLength, scrollIntoView: scrollIntoView, focus: true);
        }
    }

    private void InsertAndActivateTrailingDraftBlock(
        int caretOffset,
        int lastBlockEndOffset,
        bool afterHeading,
        bool scrollIntoView,
        double? preserveScrollOffset = null,
        bool anchorAtBottom = false)
    {
        int insertIndex = _blocks.Count;
        while (insertIndex > 0 && _blocks[insertIndex - 1].Kind == MarkdownBlockKind.Footnote)
        {
            insertIndex--;
        }

        // Preserve any extra trailing blank lines beyond one standard block separator inside the draft block
        // so repeated Enter presses at EOF smoothly add visible blank lines instead of bouncing back.
        int draftStart = ComputeTrailingDraftStart(_fullText, lastBlockEndOffset, afterHeading);
        draftStart = Math.Clamp(draftStart, 0, Math.Min(caretOffset, _fullText.Length));
        string initialDraftText = draftStart < _fullText.Length ? _fullText[draftStart..] : "";
        int localCaret = Math.Clamp(caretOffset - draftStart, 0, initialDraftText.Length);

        _suppressEditSync = true;
        _suppressSelectionSync = true;
        InstantBlockItem draft;
        try
        {
            draft = CreateEmptyDraftBlock(draftStart, initialDraftText);
            draft.Index = insertIndex;
            _blocks.Insert(insertIndex, draft);
            for (int i = insertIndex + 1; i < _blocks.Count; i++)
            {
                _blocks[i].Index = i;
            }
            _activeBlock = draft;
            _activeTextBox = null;
        }
        finally
        {
            _suppressSelectionSync = false;
            _suppressEditSync = false;
        }

        UpdateEmptyPlaceholder();
        NotifyBlockEditingStateChanged();
        _pendingLocalCaret = localCaret;
        _pendingLocalSelLen = 0;
        _pendingFocusActive = true;
        _docCaretOffset = Math.Clamp(draftStart + localCaret, 0, _fullText.Length);
        _docSelectionLength = 0;
        if (preserveScrollOffset is { } savedOffset)
        {
            EnsureScrollViewer();
            if (_scrollViewer is not null && _scrollViewer.ScrollableHeight > 0)
            {
                _scrollViewer.ScrollToVerticalOffset(Math.Clamp(savedOffset, 0, _scrollViewer.ScrollableHeight));
            }
        }
        FocusActiveTextBoxDeferred(ensureCaretVisible: scrollIntoView, anchorAtBottom: anchorAtBottom);
        CaretOrSelectionChanged?.Invoke(_docCaretOffset, 0);
    }

    private static int ComputeTrailingDraftStart(string fullText, int lastBlockEndOffset, bool afterHeading)
    {
        int pos = Math.Clamp(lastBlockEndOffset, 0, fullText.Length);
        int maxSeparators = afterHeading ? 1 : 2;
        int consumed = 0;
        while (consumed < maxSeparators && pos < fullText.Length)
        {
            if (fullText[pos] == '\r')
            {
                pos++;
                if (pos < fullText.Length && fullText[pos] == '\n')
                {
                    pos++;
                }
                consumed++;
            }
            else if (fullText[pos] == '\n')
            {
                pos++;
                consumed++;
            }
            else
            {
                break;
            }
        }
        return pos;
    }

    private void ClearBlockVisuals()
    {
        foreach (var item in _blocks)
        {
            DetachItemDocument(item);
            DetachItemLivePreview(item);
        }
        _blocks.Clear();
    }

    private InstantBlockItem CreateEmptyDraftBlock(int startOffset, string initialText = "") => new()
    {
        Index = _blocks.Count,
        Kind = MarkdownBlockKind.Paragraph,
        StartLine = _blocks.Count > 0 ? _blocks[^1].EndLine + 1 : 0,
        EndLine = _blocks.Count > 0 ? _blocks[^1].EndLine + 1 : 0,
        StartOffset = startOffset,
        EndOffset = startOffset + initialText.Length,
        EditText = initialText,
        Fingerprint = "EMPTY",
        IsEditing = true,
        NeedsRender = false
    };

    private void UpdateEmptyPlaceholder()
    {
        if (EmptyPlaceholder is not null)
        {
            EmptyPlaceholder.Visibility = _blocks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BeginEmptyDocumentEdit(string initialText = "", int? initialCaret = null)
    {
        if (IsReadOnly)
        {
            return;
        }

        _suppressEditSync = true;
        InstantBlockItem emptyItem;
        try
        {
            ClearBlockVisuals();
            emptyItem = CreateEmptyDraftBlock(0, initialText);
            _blocks.Add(emptyItem);
            _activeBlock = emptyItem;
            _activeTextBox = null;
        }
        finally
        {
            _suppressEditSync = false;
        }

        UpdateEmptyPlaceholder();
        NotifyBlockEditingStateChanged();
        int caretPos = Math.Clamp(initialCaret ?? initialText.Length, 0, initialText.Length);
        _pendingLocalCaret = caretPos;
        _pendingLocalSelLen = 0;
        _pendingFocusActive = true;
        _docCaretOffset = caretPos;
        _docSelectionLength = 0;
        FocusActiveTextBoxDeferred();

        if (initialText.Length > 0)
        {
            _fullText = initialText;
            DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
        }
    }

    internal void NavigateToSourceOffset(int offset, int selectionLength = 0, bool focusEditor = true, bool activateBlock = true, bool scrollIntoView = true)
    {
        int clamped = Math.Clamp(offset, 0, _fullText.Length);
        int selLen = Math.Clamp(selectionLength, 0, _fullText.Length - clamped);
        _docCaretOffset = clamped;
        _docSelectionLength = selLen;

        if (_blocks.Count == 0)
        {
            return;
        }

        int targetIdx = FindBlockIndexForOffset(clamped);
        if (targetIdx < 0 || targetIdx >= _blocks.Count)
        {
            return;
        }

        if (activateBlock)
        {
            ActivateBlockAtOffset(clamped, selLen, scrollIntoView: scrollIntoView, focus: focusEditor);
        }
        else if (scrollIntoView)
        {
            ScrollBlockIntoView(targetIdx);
        }
    }

    private int FindBlockIndexForOffset(int docOffset)
    {
        if (_blocks.Count == 0)
        {
            return -1;
        }

        int nearestIdx = 0;
        int nearestDist = int.MaxValue;
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            if (docOffset >= block.StartOffset && docOffset <= block.EndOffset)
            {
                return i;
            }

            int dist = docOffset < block.StartOffset
                ? block.StartOffset - docOffset
                : docOffset - block.EndOffset;
            if (dist < nearestDist)
            {
                nearestDist = dist;
                nearestIdx = i;
            }
        }

        return nearestIdx;
    }

    internal void ScrollToSourceLine(int sourceLine)
    {
        if (_snapshot is null || _blocks.Count == 0)
        {
            return;
        }

        int idx = _snapshot.FindBlockIndexForLine(sourceLine);
        if (idx >= 0 && idx < _blocks.Count)
        {
            DeactivateCurrentBlock();
            ScrollBlockToTop(idx);
        }
    }

    internal void ScrollToBoundary(bool toBottom)
    {
        EnsureScrollViewer();
        if (_scrollViewer is null)
        {
            return;
        }

        _scrollViewer.ScrollToVerticalOffset(toBottom ? _scrollViewer.ScrollableHeight : 0);
    }

    internal double CaptureScrollOffset()
    {
        EnsureScrollViewer();
        return _scrollViewer?.VerticalOffset ?? 0;
    }

    internal void RestoreScrollOffset(double verticalOffset)
    {
        EnsureScrollViewer();
        if (_scrollViewer is null)
        {
            return;
        }

        double clamped = Math.Clamp(verticalOffset, 0, Math.Max(0, _scrollViewer.ScrollableHeight));
        _scrollViewer.ScrollToVerticalOffset(clamped);
    }

    internal int GetTopVisibleSourceLine()
    {
        EnsureScrollViewer();
        if (_blocks.Count == 0)
        {
            return 0;
        }

        if (_scrollViewer is { VerticalOffset: <= 1.0 })
        {
            return _blocks[0].StartLine;
        }

        for (int i = 0; i < _blocks.Count; i++)
        {
            if (BlockList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container && container.IsVisible)
            {
                try
                {
                    Point topLeft = container.TranslatePoint(new Point(0, 0), BlockList);
                    if (topLeft.Y + container.ActualHeight >= 10)
                    {
                        return _blocks[i].StartLine;
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        return _activeBlock?.StartLine ?? 0;
    }

    internal void FocusEditor()
    {
        if (_activeBlock is not null)
        {
            _pendingFocusActive = true;
            FocusActiveTextBoxDeferred();
            return;
        }

        // Keep rendered view clean when focusing without an active block; click any block or empty canvas to edit.
        BlockList.Focus();
    }

    internal void RefreshThemeVisuals()
    {
        foreach (var item in _blocks)
        {
            item.NeedsRender = true;
            DetachItemDocument(item);
            if (item.IsEditing && item.Kind == MarkdownBlockKind.MathBlock)
            {
                UpdateLiveMathPreview(item);
            }
        }

        RenderRealizedBlocks();
        NotifyBlockEditingStateChanged();
    }

    internal void ClearAndRelease()
    {
        _activeBlock = null;
        _contextMenuBlock = null;
        _activeTextBox = null;
        _snapshot = null;
        _fullText = "";
        _notePath = null;
        foreach (var item in _blocks)
        {
            DetachItemDocument(item);
            DetachItemLivePreview(item);
        }
        _blocks.Clear();
        _footnoteCitationBlocks.Clear();
        _blockRenderer.ClearImages();
        UpdateEmptyPlaceholder();
        NotifyBlockEditingStateChanged();
    }

    private void ReconcileBlocks(MarkdownParsedSnapshot snapshot, bool forceRerenderAll, int preserveEditIndex)
    {
        var srcBlocks = snapshot.Blocks;
        int oldCount = _blocks.Count;
        int newCount = srcBlocks.Count;

        int runningImages = 0;
        var priorImages = new int[newCount];
        var hasImages = new bool[newCount];
        var hasTasks = new bool[newCount];
        // Compute prior image counts strictly in source-offset order (footnotes are displayed at the bottom).
        var orderByOffset = Enumerable.Range(0, newCount)
            .OrderBy(i => srcBlocks[i].StartOffset)
            .ThenBy(i => srcBlocks[i].EndOffset)
            .ToArray();
        foreach (int i in orderByOffset)
        {
            priorImages[i] = runningImages;
            int imgCount = MarkdownPreview.EnumerateInlines<LinkInline>(srcBlocks[i].AstBlock).Count(l => l.IsImage);
            hasImages[i] = imgCount > 0 || srcBlocks[i].RawMarkdown.Contains("<img", StringComparison.OrdinalIgnoreCase);
            runningImages += imgCount;
            hasTasks[i] = MarkdownPreview.EnumerateInlines<TaskList>(srcBlocks[i].AstBlock).Any();
        }

        // Fast path: same block count -> update in-place, reusing unchanged rendered FlowDocuments.
        if (oldCount == newCount)
        {
            for (int i = 0; i < newCount; i++)
            {
                UpdateBlockItem(_blocks[i], srcBlocks[i], forceRerenderAll, isEditing: i == preserveEditIndex,
                    priorImages[i], hasImages[i], hasTasks[i]);
            }
        }
        else
        {
            // Prefix/suffix match to preserve visual instances for untouched blocks.
            int prefix = 0;
            while (prefix < oldCount && prefix < newCount &&
                   _blocks[prefix].Fingerprint == srcBlocks[prefix].Fingerprint &&
                   !forceRerenderAll)
            {
                SyncReusedBlockMetadata(_blocks[prefix], srcBlocks[prefix], isEditing: prefix == preserveEditIndex,
                    priorImages[prefix], hasImages[prefix], hasTasks[prefix]);
                prefix++;
            }

            int suffix = 0;
            while (suffix < (oldCount - prefix) && suffix < (newCount - prefix) &&
                   _blocks[oldCount - 1 - suffix].Fingerprint == srcBlocks[newCount - 1 - suffix].Fingerprint &&
                   !forceRerenderAll)
            {
                suffix++;
            }

            int oldMidEnd = oldCount - suffix;
            int newMidEnd = newCount - suffix;

            // Remove replaced middle items
            for (int i = oldMidEnd - 1; i >= prefix; i--)
            {
                var removed = _blocks[i];
                if (ReferenceEquals(removed, _activeBlock))
                {
                    _activeBlock = null;
                    _activeTextBox = null;
                }
                DetachItemDocument(removed);
                DetachItemLivePreview(removed);
                _blocks.RemoveAt(i);
            }

            // Insert new middle items
            for (int i = prefix; i < newMidEnd; i++)
            {
                var item = CreateBlockItem(srcBlocks[i], priorImages[i], hasImages[i], hasTasks[i]);
                _blocks.Insert(i, item);
            }

            // Re-index suffix items
            for (int i = newMidEnd; i < _blocks.Count; i++)
            {
                SyncReusedBlockMetadata(_blocks[i], srcBlocks[i], isEditing: i == preserveEditIndex,
                    priorImages[i], hasImages[i], hasTasks[i]);
            }
        }

        if (preserveEditIndex >= 0 && preserveEditIndex < _blocks.Count)
        {
            _activeBlock = _blocks[preserveEditIndex];
            _activeBlock.IsEditing = true;
        }
        else
        {
            _activeBlock = null;
            _activeTextBox = null;
        }

        RenderRealizedBlocks();
        NotifyBlockEditingStateChanged();
    }

    private static void SyncReusedBlockMetadata(
        InstantBlockItem item,
        MarkdownSourceBlock sb,
        bool isEditing,
        int priorImageCount,
        bool containsImages,
        bool containsTasks)
    {
        bool styleChanged = item.Kind != sb.Kind || item.HeadingLevel != sb.HeadingLevel;
        bool taskLineShifted = (item.ContainsTasks || containsTasks) && item.StartLine != sb.StartLine;
        bool imageIndexShifted = (item.ContainsImages || containsImages) && item.PriorImageCount != priorImageCount;

        item.Index = sb.Index;
        item.Kind = sb.Kind;
        item.HeadingLevel = sb.HeadingLevel;
        item.StartLine = sb.StartLine;
        item.EndLine = sb.EndLine;
        item.StartOffset = sb.StartOffset;
        item.EndOffset = sb.EndOffset;
        item.SourceBlock = sb;
        item.PriorImageCount = priorImageCount;
        item.ContainsImages = containsImages;
        item.ContainsTasks = containsTasks;

        if (styleChanged)
        {
            item.NotifyStyleChanged();
        }

        if (!string.Equals(item.EditText, sb.RawMarkdown, StringComparison.Ordinal))
        {
            item.EditText = sb.RawMarkdown;
        }

        if (!isEditing && item.IsEditing)
        {
            item.IsEditing = false;
            DetachItemLivePreview(item);
            item.NeedsRender = true;
        }
        else if (taskLineShifted || imageIndexShifted)
        {
            item.NeedsRender = true;
            if (!isEditing)
            {
                DetachItemDocument(item);
            }
        }
    }

    private InstantBlockItem CreateBlockItem(MarkdownSourceBlock sb, int priorImageCount, bool containsImages, bool containsTasks) => new()
    {
        Index = sb.Index,
        Kind = sb.Kind,
        HeadingLevel = sb.HeadingLevel,
        StartLine = sb.StartLine,
        EndLine = sb.EndLine,
        StartOffset = sb.StartOffset,
        EndOffset = sb.EndOffset,
        EditText = sb.RawMarkdown,
        Fingerprint = sb.Fingerprint,
        SourceBlock = sb,
        PriorImageCount = priorImageCount,
        ContainsImages = containsImages,
        ContainsTasks = containsTasks,
        NeedsRender = true
    };

    private void UpdateBlockItem(
        InstantBlockItem item,
        MarkdownSourceBlock sb,
        bool forceRerender,
        bool isEditing,
        int priorImageCount,
        bool containsImages,
        bool containsTasks)
    {
        bool contentChanged = !string.Equals(item.Fingerprint, sb.Fingerprint, StringComparison.Ordinal);
        bool styleChanged = item.Kind != sb.Kind || item.HeadingLevel != sb.HeadingLevel;
        bool taskLineShifted = (item.ContainsTasks || containsTasks) && item.StartLine != sb.StartLine;
        bool imageIndexShifted = (item.ContainsImages || containsImages) && item.PriorImageCount != priorImageCount;

        item.Index = sb.Index;
        item.Kind = sb.Kind;
        item.HeadingLevel = sb.HeadingLevel;
        item.StartLine = sb.StartLine;
        item.EndLine = sb.EndLine;
        item.StartOffset = sb.StartOffset;
        item.EndOffset = sb.EndOffset;
        item.SourceBlock = sb;
        item.Fingerprint = sb.Fingerprint;
        item.PriorImageCount = priorImageCount;
        item.ContainsImages = containsImages;
        item.ContainsTasks = containsTasks;

        if (styleChanged)
        {
            item.NotifyStyleChanged();
        }

        if (!isEditing)
        {
            item.IsEditing = false;
            DetachItemLivePreview(item);
            if (!string.Equals(item.EditText, sb.RawMarkdown, StringComparison.Ordinal))
            {
                item.EditText = sb.RawMarkdown;
            }
        }
        else if (!string.Equals(item.EditText, sb.RawMarkdown, StringComparison.Ordinal))
        {
            item.EditText = sb.RawMarkdown;
        }

        if (contentChanged || forceRerender || taskLineShifted || imageIndexShifted)
        {
            item.NeedsRender = true;
            if (!isEditing)
            {
                DetachItemDocument(item);
            }
        }
    }

    private void ActivateBlockAtOffset(int docOffset, int selLength, bool scrollIntoView, bool focus)
    {
        if (_blocks.Count == 0)
        {
            return;
        }

        int idx = FindBlockIndexForOffset(docOffset);
        idx = Math.Clamp(idx, 0, _blocks.Count - 1);

        var target = _blocks[idx];
        int localStart = Math.Clamp(docOffset - target.StartOffset, 0, target.EditText.Length);
        int localLen = Math.Clamp(selLength, 0, target.EditText.Length - localStart);

        ActivateBlock(target, localStart, localLen, scrollIntoView, focus);
    }

    private void ActivateBlock(InstantBlockItem target, int localCaret, int localSelLen, bool scrollIntoView, bool focus)
    {
        int targetDocOffset = Math.Clamp(
            target.StartOffset + Math.Clamp(localCaret, 0, target.EditText.Length),
            0,
            _fullText.Length);

        if (!ReferenceEquals(_activeBlock, target) || !target.IsEditing || _activeTextBox is null)
        {
            if (_activeBlock is not null && !ReferenceEquals(_activeBlock, target))
            {
                DeactivateCurrentBlock();
            }

            if (!_blocks.Contains(target))
            {
                if (_blocks.Count == 0)
                {
                    return;
                }

                int resolvedIdx = _snapshot is not null
                    ? Math.Clamp(_snapshot.FindBlockIndexForOffset(targetDocOffset), 0, _blocks.Count - 1)
                    : 0;
                target = _blocks[resolvedIdx];
                localCaret = Math.Clamp(targetDocOffset - target.StartOffset, 0, target.EditText.Length);
                localSelLen = Math.Clamp(localSelLen, 0, target.EditText.Length - localCaret);
            }

            _activeBlock = target;
            _activeTextBox = null;
            target.IsEditing = true;
            if (target.Kind == MarkdownBlockKind.MathBlock)
            {
                UpdateLiveMathPreview(target);
            }
            SyncContainerVisualsForItem(target);
        }

        _pendingLocalCaret = Math.Clamp(localCaret, 0, target.EditText.Length);
        _pendingLocalSelLen = Math.Clamp(localSelLen, 0, target.EditText.Length - _pendingLocalCaret);
        _pendingFocusActive = focus;
        _docCaretOffset = Math.Clamp(target.StartOffset + _pendingLocalCaret, 0, _fullText.Length);
        _docSelectionLength = _pendingLocalSelLen;

        if (scrollIntoView && BlockList.ItemContainerGenerator.ContainerFromItem(target) is null)
        {
            ScrollBlockIntoView(target.Index);
        }

        FocusActiveTextBoxDeferred(ensureCaretVisible: scrollIntoView);
        NotifyBlockEditingStateChanged();
        CaretOrSelectionChanged?.Invoke(_docCaretOffset, _docSelectionLength);
    }

    private void DeactivateCurrentBlock()
    {
        if (_activeBlock is not { } oldBlock)
        {
            return;
        }

        oldBlock.IsEditing = false;
        DetachItemLivePreview(oldBlock);
        oldBlock.NeedsRender = true;
        _activeBlock = null;
        _contextMenuBlock = null;
        _activeTextBox = null;
        NotifyBlockEditingStateChanged();

        // Re-sync snapshot so any structural changes (e.g., new heading, list, split paragraphs) are reflected cleanly.
        if (_snapshot is null || !string.Equals(_snapshot.SourceText, _fullText, StringComparison.Ordinal) || oldBlock.SourceBlock is null)
        {
            SyncFromSource(_fullText, _notePath, _docCaretOffset, 0, preserveActiveEditor: false, focusActive: false);
        }
        else
        {
            EnsureBlockRendered(oldBlock);
            SyncContainerVisualsForItem(oldBlock);
            UpdateEmptyPlaceholder();
        }
    }

    private void FocusActiveTextBoxDeferred(bool allowLoadedRetry = true, bool ensureCaretVisible = false, bool anchorAtBottom = false)
    {
        if (_activeTextBox is not null && _activeTextBox.IsVisible && ReferenceEquals(_activeTextBox.DataContext, _activeBlock))
        {
            ApplyPendingSelectionToActiveTextBox();
            if (ensureCaretVisible)
            {
                ScheduleEnsureActiveCaretVisible();
            }
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_activeBlock is null)
            {
                return;
            }

            if (TryAttachAndFocusActiveTextBox())
            {
                if (ensureCaretVisible)
                {
                    ScheduleEnsureActiveCaretVisible();
                }
                return;
            }

            // Newly inserted block containers may not be realized yet; force realization and retry once on Loaded.
            if (allowLoadedRetry)
            {
                if (anchorAtBottom)
                {
                    EnsureScrollViewer();
                    if (_scrollViewer is not null && _scrollViewer.ScrollableHeight > 0)
                    {
                        _scrollViewer.ScrollToEnd();
                    }
                    BlockList.UpdateLayout();
                    if (TryAttachAndFocusActiveTextBox())
                    {
                        if (ensureCaretVisible)
                        {
                            ScheduleEnsureActiveCaretVisible();
                        }
                        return;
                    }
                }

                if (BlockList.ItemContainerGenerator.ContainerFromItem(_activeBlock) is null)
                {
                    BlockList.ScrollIntoView(_activeBlock);
                }
                BlockList.UpdateLayout();
                if (TryAttachAndFocusActiveTextBox())
                {
                    if (ensureCaretVisible)
                    {
                        ScheduleEnsureActiveCaretVisible();
                    }
                }
                else
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (_activeBlock is not null)
                        {
                            BlockList.UpdateLayout();
                            if (TryAttachAndFocusActiveTextBox() && ensureCaretVisible)
                            {
                                ScheduleEnsureActiveCaretVisible();
                            }
                        }
                    }));
                }
            }
        }));
    }

    private bool TryAttachAndFocusActiveTextBox()
    {
        if (_activeBlock is null)
        {
            return false;
        }

        if (BlockList.ItemContainerGenerator.ContainerFromItem(_activeBlock) is DependencyObject container)
        {
            var tb = FindVisualChild<TextBox>(container);
            if (tb is not null)
            {
                _activeTextBox = tb;
                HookTextBoxComposition(tb);
                ApplyPendingSelectionToActiveTextBox();
                return true;
            }
        }

        return false;
    }

    private void ApplyPendingSelectionToActiveTextBox()
    {
        if (_activeTextBox is null)
        {
            return;
        }

        _suppressSelectionSync = true;
        try
        {
            if (_pendingLocalCaret >= 0)
            {
                int start = Math.Clamp(_pendingLocalCaret, 0, _activeTextBox.Text.Length);
                int len = Math.Clamp(_pendingLocalSelLen, 0, _activeTextBox.Text.Length - start);
                _activeTextBox.Select(start, len);
                if (_activeBlock is not null)
                {
                    _docCaretOffset = Math.Clamp(_activeBlock.StartOffset + start, 0, _fullText.Length);
                    _docSelectionLength = len;
                }
                _pendingLocalCaret = -1;
                _pendingLocalSelLen = 0;
            }

            if (_pendingFocusActive)
            {
                _pendingFocusActive = false;
                _activeTextBox.Focus();
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }
    }

    private void BlockContainer_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement container)
        {
            SyncContainerVisuals(container, container.DataContext as InstantBlockItem);
        }
    }

    private void BlockContainer_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement container)
        {
            DetachContainerVisuals(container);
        }
    }

    private void BlockContainer_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement container)
        {
            DetachContainerVisuals(container);
            if (e.NewValue is InstantBlockItem item)
            {
                SyncContainerVisuals(container, item);
            }
        }
    }

    private void RenderRealizedBlocks()
    {
        for (int i = 0; i < _blocks.Count; i++)
        {
            if (BlockList.ItemContainerGenerator.ContainerFromIndex(i) is DependencyObject listBoxItem)
            {
                var item = _blocks[i];
                EnsureBlockRendered(item);
                if (FindBlockContainerRoot(listBoxItem) is { } root)
                {
                    SyncContainerVisuals(root, item);
                }
            }
        }
    }

    private void SyncContainerVisualsForItem(InstantBlockItem item)
    {
        if (BlockList.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject listBoxItem &&
            FindBlockContainerRoot(listBoxItem) is { } root)
        {
            SyncContainerVisuals(root, item);
        }
    }

    private static FrameworkElement? FindBlockContainerRoot(DependencyObject listBoxItem)
    {
        var presenter = FindVisualChild<ContentPresenter>(listBoxItem);
        if (presenter is not null && VisualTreeHelper.GetChildrenCount(presenter) > 0 &&
            VisualTreeHelper.GetChild(presenter, 0) is FrameworkElement root)
        {
            return root;
        }
        return null;
    }

    private static void DetachContainerVisuals(FrameworkElement container)
    {
        if (container.FindName("BlockViewer") is FlowDocumentScrollViewer viewer && viewer.Document is not null)
        {
            viewer.Document = null;
        }

        if (container.FindName("LivePreviewHost") is ContentPresenter liveHost && liveHost.Content is not null)
        {
            liveHost.Content = null;
        }
    }

    private static void DetachItemDocument(InstantBlockItem item)
    {
        if (item.RenderedDocument is { } doc)
        {
            if (doc.Parent is FlowDocumentScrollViewer owner)
            {
                owner.Document = null;
            }
            item.RenderedDocument = null;
        }
    }

    private static void DetachItemLivePreview(InstantBlockItem item)
    {
        if (item.LivePreviewVisual is { } visual)
        {
            if (LogicalTreeHelper.GetParent(visual) is ContentPresenter logicalOwner)
            {
                logicalOwner.Content = null;
            }
            else if (FindVisualAncestor<ContentPresenter>(visual) is { } visualOwner &&
                     ReferenceEquals(visualOwner.Content, visual))
            {
                visualOwner.Content = null;
            }
            item.LivePreviewVisual = null;
        }
    }

    private void SyncContainerVisuals(FrameworkElement container, InstantBlockItem? item)
    {
        var viewer = container.FindName("BlockViewer") as FlowDocumentScrollViewer;
        var liveHost = container.FindName("LivePreviewHost") as ContentPresenter;

        if (item is null)
        {
            if (viewer is not null)
            {
                viewer.Document = null;
            }
            if (liveHost is not null)
            {
                liveHost.Content = null;
            }
            return;
        }

        if (viewer is not null)
        {
            if (item.IsEditing)
            {
                if (viewer.Document is not null)
                {
                    viewer.Document = null;
                }
            }
            else
            {
                EnsureBlockRendered(item);
                var doc = item.RenderedDocument;
                if (doc is null)
                {
                    viewer.Document = null;
                }
                else if (!ReferenceEquals(viewer.Document, doc))
                {
                    if (doc.Parent is FlowDocumentScrollViewer prevOwner && !ReferenceEquals(prevOwner, viewer))
                    {
                        prevOwner.Document = null;
                    }
                    else if (doc.Parent is not null && !ReferenceEquals(doc.Parent, viewer))
                    {
                        item.NeedsRender = true;
                        item.RenderedDocument = null;
                        EnsureBlockRendered(item);
                        doc = item.RenderedDocument;
                    }

                    viewer.Document = doc;
                }
            }
        }

        if (liveHost is not null)
        {
            if (!item.IsEditing || item.LivePreviewVisual is null)
            {
                if (liveHost.Content is not null)
                {
                    liveHost.Content = null;
                }
            }
            else if (!ReferenceEquals(liveHost.Content, item.LivePreviewVisual))
            {
                var visual = item.LivePreviewVisual;
                if (LogicalTreeHelper.GetParent(visual) is ContentPresenter prevHost && !ReferenceEquals(prevHost, liveHost))
                {
                    prevHost.Content = null;
                }
                else if (FindVisualAncestor<ContentPresenter>(visual) is { } prevVisualHost &&
                         !ReferenceEquals(prevVisualHost, liveHost) &&
                         ReferenceEquals(prevVisualHost.Content, visual))
                {
                    prevVisualHost.Content = null;
                }

                if (LogicalTreeHelper.GetParent(visual) is null && VisualTreeHelper.GetParent(visual) is null)
                {
                    liveHost.Content = visual;
                }
            }
        }
    }

    private void EnsureBlockRendered(InstantBlockItem item)
    {
        if (item.IsEditing || (!item.NeedsRender && item.RenderedDocument is not null) || item.SourceBlock is null || _snapshot is null)
        {
            return;
        }

        item.NeedsRender = false;
        DetachItemDocument(item);
        item.RenderedDocument = _blockRenderer.RenderSingleBlockDocument(
            _snapshot,
            item.SourceBlock,
            _notePath,
            GetRenderWidth(),
            onImageOpen: (path, alt) => ImageOpenRequested?.Invoke(path, alt),
            onImageResized: (occ, url, width) => ImageResizeRequested?.Invoke(occ, url, width),
            onImageLayoutChanged: null,
            onStatusNotice: msg => StatusNoticeRequested?.Invoke(msg),
            onTaskToggled: (line, isChecked) => TaskToggleRequested?.Invoke(line, isChecked),
            onHeadingSelected: h => HeadingSelectRequested?.Invoke(h),
            onFootnoteNavigate: label => ScrollToFootnoteDefinition(label, item.Index),
            onFootnoteReturn: ScrollToFootnoteCitation,
            onImageDeleted: !IsReadOnly ? (occ, url) => ImageDeleteRequested?.Invoke(occ, url) : null,
            showDetailsEditHint: !IsReadOnly,
            libraryRoot: LibraryRoot,
            onCoursewareLinkOpen: target => CoursewareLinkRequested?.Invoke(target),
            coursewareJumpSide: CoursewareJumpSide);
    }

    private void ScrollToFootnoteDefinition(string label, int fromBlockIndex)
    {
        _footnoteCitationBlocks[label] = fromBlockIndex;
        for (int i = 0; i < _blocks.Count; i++)
        {
            if (_blocks[i].SourceBlock?.AstBlock is Footnote fn &&
                string.Equals(fn.Label ?? fn.Order.ToString(), label, StringComparison.OrdinalIgnoreCase))
            {
                DeactivateCurrentBlock();
                ScrollBlockToTop(i);
                return;
            }
        }
    }

    private void ScrollToFootnoteCitation(string label)
    {
        if (_footnoteCitationBlocks.TryGetValue(label, out int savedIdx) &&
            savedIdx >= 0 && savedIdx < _blocks.Count &&
            BlockContainsFootnoteCitation(_blocks[savedIdx], label))
        {
            DeactivateCurrentBlock();
            ScrollBlockToTop(savedIdx);
            return;
        }

        for (int i = 0; i < _blocks.Count; i++)
        {
            if (BlockContainsFootnoteCitation(_blocks[i], label))
            {
                _footnoteCitationBlocks[label] = i;
                DeactivateCurrentBlock();
                ScrollBlockToTop(i);
                return;
            }
        }
    }

    private static bool BlockContainsFootnoteCitation(InstantBlockItem block, string label)
    {
        if (block.Kind == MarkdownBlockKind.Footnote || block.SourceBlock?.AstBlock is not { } ast)
        {
            return false;
        }

        return MarkdownPreview.EnumerateInlines<FootnoteLink>(ast).Any(link =>
            !link.IsBackLink &&
            (string.Equals(link.Footnote?.Label ?? link.Index.ToString(), label, StringComparison.OrdinalIgnoreCase) ||
             (link.Footnote?.Order > 0 && string.Equals(link.Footnote.Order.ToString(), label, StringComparison.OrdinalIgnoreCase))));
    }

    private void UpdateLiveMathPreview(InstantBlockItem item)
    {
        DetachItemLivePreview(item);
        string raw = item.EditText.Trim();
        if (raw.StartsWith("$$", StringComparison.Ordinal))
        {
            raw = raw[2..];
        }
        if (raw.EndsWith("$$", StringComparison.Ordinal))
        {
            raw = raw[..^2];
        }

        raw = raw.Trim();
        if (raw.Length == 0)
        {
            SyncContainerVisualsForItem(item);
            return;
        }

        try
        {
            item.LivePreviewVisual = LatexMathRenderer.RenderDisplay(raw, baseFontSize: 18);
        }
        catch (Exception error)
        {
            var errText = new TextBlock
            {
                Text = Loc.Format("Str_Math_ParseHintFormat", error.Message),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            };
            errText.SetResourceReference(TextBlock.ForegroundProperty, "Error");
            item.LivePreviewVisual = errText;
        }

        SyncContainerVisualsForItem(item);
    }

    private void RenderedBlock_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: InstantBlockItem item })
        {
            return;
        }

        // Let interactive controls (task checkbox, courseware source link pill, code copy Button, image resize Thumb) handle their own clicks.
        DependencyObject? source = e.OriginalSource as DependencyObject;
        if (HasTaskCheckboxAncestor(source) || HasCoursewareLinkAncestor(source) || HasAncestor<CheckBox>(source) || HasAncestor<ButtonBase>(source) || HasAncestor<Thumb>(source))
        {
            return;
        }

        // Hyperlink: internal hyperlinks ([TOC], footnotes) handle Click directly; Ctrl+Click opens external links.
        if (FindAncestorContent<Hyperlink>(source) is { } link)
        {
            if (link.NavigateUri is null)
            {
                return;
            }

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(link.NavigateUri.AbsoluteUri) { UseShellExecute = true });
                }
                catch
                {
                }
                e.Handled = true;
                return;
            }
        }

        // Clicking an image opens the full ImageViewerWindow (handled by Image element).
        if (HasAncestor<Image>(source))
        {
            return;
        }

        // Estimate local caret offset from click position inside the rendered block.
        int estimatedLocalOffset = EstimateCaretOffsetFromClick(sender as FrameworkElement, item, e.GetPosition(sender as IInputElement));
        e.Handled = true;
        ActivateBlock(item, estimatedLocalOffset, 0, scrollIntoView: false, focus: true);
    }

    private static bool HasTaskCheckboxAncestor(DependencyObject? node) =>
        HasTaggedAncestor(node, "MyDesk.TaskCheckbox");

    private static bool HasCoursewareLinkAncestor(DependencyObject? node) =>
        HasTaggedAncestor(node, "MyDesk.CoursewareLink");

    private static bool HasTaggedAncestor(DependencyObject? node, string tag)
    {
        while (node is not null)
        {
            if (node is FrameworkElement fe && Equals(fe.Tag, tag))
            {
                return true;
            }
            node = node is ContentElement ce
                ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce)
                : node is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private static int EstimateCaretOffsetFromClick(FrameworkElement? host, InstantBlockItem item, Point clickPos)
    {
        if (host is null || item.EditText.Length == 0)
        {
            return 0;
        }

        if (host.ActualHeight <= 1 || host.ActualWidth <= 1)
        {
            return item.EditText.Length;
        }

        string[] lines = item.EditText.Split('\n');
        int targetLine = Math.Clamp((int)(clickPos.Y / Math.Max(1.0, host.ActualHeight) * lines.Length), 0, lines.Length - 1);
        int lineStart = 0;
        for (int i = 0; i < targetLine; i++)
        {
            lineStart += lines[i].Length + 1;
        }

        string rawLine = lines[targetLine];
        int lineContentLength = rawLine.EndsWith('\r') ? rawLine.Length - 1 : rawLine.Length;
        if (lineContentLength <= 0)
        {
            return Math.Clamp(lineStart, 0, item.EditText.Length);
        }

        string lineText = rawLine[..lineContentLength];
        double dpi = VisualTreeHelper.GetDpi(host).PixelsPerDip;
        if (dpi <= 0)
        {
            dpi = 1.0;
        }

        var typeface = new Typeface(item.EditorFontFamily, FontStyles.Normal, item.EditorFontWeight, FontStretches.Normal);
        double MeasureWidth(string segment)
        {
            if (segment.Length == 0)
            {
                return 0;
            }
            var ft = new FormattedText(segment, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, typeface, item.EditorFontSize, Brushes.Black, dpi);
            return ft.WidthIncludingTrailingWhitespace;
        }

        double leftPadding = item.Kind == MarkdownBlockKind.Quote ? 18.0 : 6.0;
        double localX = Math.Max(0.0, clickPos.X - leftPadding);
        double fullLineWidth = MeasureWidth(lineText);
        if (fullLineWidth <= 0.5 || localX >= fullLineWidth)
        {
            return Math.Clamp(lineStart + lineContentLength, 0, item.EditText.Length);
        }

        int lo = 0;
        int hi = lineContentLength;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (MeasureWidth(lineText[..mid]) < localX)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int col = lo;
        if (col > 0)
        {
            double rightW = MeasureWidth(lineText[..col]);
            double leftW = MeasureWidth(lineText[..(col - 1)]);
            if (Math.Abs(localX - leftW) < Math.Abs(rightW - localX))
            {
                col--;
            }
        }

        return Math.Clamp(lineStart + col, 0, item.EditText.Length);
    }

    private void RenderedBlock_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers == ModifierKeys.Shift)
        {
            return;
        }

        EnsureScrollViewer();
        if (_scrollViewer is null)
        {
            return;
        }

        int wheelLines = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines : 3;
        double step = (e.Delta / 120.0) * wheelLines * 30.0;
        e.Handled = true;
        _scrollViewer.ScrollToVerticalOffset(
            Math.Clamp(_scrollViewer.VerticalOffset - step, 0, _scrollViewer.ScrollableHeight));
    }

    private void BlockList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Right && e.OriginalSource is DependencyObject rightDep)
        {
            _contextMenuBlock = FindVisualAncestor<ListBoxItem>(rightDep)?.DataContext as InstantBlockItem;
            return;
        }

        // Only left-clicking empty space below all blocks (never scrollbar controls).
        if (e.ChangedButton == MouseButton.Left &&
            e.OriginalSource is DependencyObject dep &&
            FindVisualAncestor<ListBoxItem>(dep) is null &&
            FindVisualAncestor<ScrollBar>(dep) is null &&
            !HasAncestor<Thumb>(dep) &&
            !HasAncestor<RepeatButton>(dep))
        {
            if (_blocks.Count == 0)
            {
                BeginEmptyDocumentEdit();
                return;
            }

            // If currently editing a non-empty block, clicking empty space commits & renders it cleanly.
            if (_activeBlock is not null && _activeBlock.IsEditing)
            {
                if (!string.IsNullOrWhiteSpace(_activeBlock.EditText))
                {
                    DeactivateCurrentBlock();
                    BlockList.Focus();
                }
                return;
            }

            var last = _blocks[^1];
            ActivateBlock(last, last.EditText.Length, 0, scrollIntoView: false, focus: true);
        }
    }

    private void BlockList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && IsLoaded)
        {
            double newWidth = GetRenderWidth();
            if (Math.Abs(newWidth - _lastRenderWidth) >= 16.0)
            {
                _lastRenderWidth = newWidth;
                foreach (var item in _blocks)
                {
                    item.NeedsRender = true;
                }
                RenderRealizedBlocks();
            }
        }
    }

    private void BlockEditor_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox tb)
        {
            return;
        }

        HookTextBoxComposition(tb);
        if (ReferenceEquals(tb.DataContext, _activeBlock))
        {
            _activeTextBox = tb;
            ApplyPendingSelectionToActiveTextBox();
        }
    }

    private void EditHost_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Prevent VirtualizingStackPanel (ScrollUnit=Pixel) from snapping tall editing blocks to the top
        // on empty-rect focus events or looping MakeVisible on nested TextBox ScrollViewer requests.
        e.Handled = true;
        if (!e.TargetRect.IsEmpty && _activeBlock is { IsEditing: true } && _activeTextBox is { IsVisible: true })
        {
            ScheduleEnsureActiveCaretVisible();
        }
    }

    private void ScheduleEnsureActiveCaretVisible()
    {
        if (_ensureCaretVisibleScheduled)
        {
            return;
        }

        _ensureCaretVisibleScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _ensureCaretVisibleScheduled = false;
            EnsureActiveCaretVisible();
        }));
    }

    private void EnsureActiveCaretVisible()
    {
        EnsureScrollViewer();
        if (_scrollViewer is null || _activeBlock is not { IsEditing: true } ||
            _activeTextBox is not { IsVisible: true } tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        if (_scrollViewer.ScrollableHeight <= 0.5 || _scrollViewer.ViewportHeight <= 1.0)
        {
            return;
        }

        int caretIndex = Math.Clamp(tb.CaretIndex, 0, tb.Text.Length);
        Rect caretRect = tb.GetRectFromCharacterIndex(caretIndex, trailingEdge: false);
        if (caretRect.IsEmpty || !double.IsFinite(caretRect.Top) || !double.IsFinite(caretRect.Bottom))
        {
            return;
        }

        try
        {
            Point topInScroll = tb.TranslatePoint(new Point(0, caretRect.Top), _scrollViewer);
            Point bottomInScroll = tb.TranslatePoint(new Point(0, caretRect.Bottom), _scrollViewer);

            const double topMargin = 16.0;
            const double bottomMargin = 20.0;
            double viewportBottom = Math.Max(topMargin + 16.0, _scrollViewer.ViewportHeight - bottomMargin);

            double delta = 0;
            if (bottomInScroll.Y > viewportBottom)
            {
                delta = bottomInScroll.Y - viewportBottom;
            }
            else if (topInScroll.Y < topMargin)
            {
                delta = topInScroll.Y - topMargin;
            }

            if (Math.Abs(delta) >= 0.5)
            {
                double target = Math.Clamp(_scrollViewer.VerticalOffset + delta, 0, _scrollViewer.ScrollableHeight);
                if (Math.Abs(target - _scrollViewer.VerticalOffset) >= 0.5)
                {
                    _scrollViewer.ScrollToVerticalOffset(target);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void HookTextBoxComposition(TextBox tb)
    {
        if (tb.Tag is "Hooked")
        {
            return;
        }

        tb.Tag = "Hooked";
        TextCompositionManager.AddPreviewTextInputStartHandler(tb, (_, args) =>
        {
            if (args.TextComposition is { } comp &&
                (comp.GetType().Name.Contains("InputMethod", StringComparison.Ordinal) ||
                 !string.IsNullOrEmpty(comp.CompositionText)))
            {
                _isImeComposing = true;
            }
        });
        TextCompositionManager.AddPreviewTextInputUpdateHandler(tb, (s, args) =>
        {
            bool stillComposing = !string.IsNullOrEmpty(args.TextComposition?.CompositionText);
            bool wasComposing = _isImeComposing;
            _isImeComposing = stillComposing;
            if (wasComposing && !stillComposing && s is TextBox box)
            {
                ScheduleFlushImeCommit(box);
            }
        });
        TextCompositionManager.AddPreviewTextInputHandler(tb, BlockEditor_PreviewTextInput);
        TextCompositionManager.AddTextInputHandler(tb, (s, _) =>
        {
            bool wasComposing = _isImeComposing;
            _isImeComposing = false;
            if (wasComposing && s is TextBox box)
            {
                ScheduleFlushImeCommit(box);
            }
        });
        CommandManager.AddPreviewCanExecuteHandler(tb, BlockEditor_PreviewPasteCanExecute);
        CommandManager.AddPreviewExecutedHandler(tb, BlockEditor_PreviewPasteExecuted);
    }

    private void ScheduleFlushImeCommit(TextBox tb)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_isImeComposing && !_suppressEditSync && _activeBlock is not null &&
                _activeBlock.IsEditing && ReferenceEquals(tb.DataContext, _activeBlock))
            {
                CommitBlockEditorText(tb, isFromImeCommit: true);
            }
        }));
    }

    private void BlockEditor_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        bool wasComposing = _isImeComposing;
        _isImeComposing = false;

        if (IsReadOnly || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        bool isMatchedPair = MarkdownAutoPairHandler.IsMatchedPairText(e.Text);
        if (wasComposing)
        {
            CommitBlockEditorText(tb, isFromImeCommit: true);
            // Never trigger Markdown auto-pair mid-IME commit of multi-character CJK words (except matched punctuation pairs).
            if (e.Text.Length != 1 && !isMatchedPair)
            {
                ScheduleFlushImeCommit(tb);
                return;
            }
        }
        else
        {
            // Ensure any pending TextBox diff (e.g. immediately after IME commit) is flushed before intercepting.
            CommitBlockEditorText(tb, isFromImeCommit: false);
        }

        int docStart = _activeBlock.StartOffset + tb.SelectionStart;
        if (InterceptTextInput?.Invoke(e.Text, docStart, tb.SelectionLength) == true)
        {
            e.Handled = true;
            return;
        }

        if (wasComposing)
        {
            ScheduleFlushImeCommit(tb);
        }
    }

    private void BlockEditor_PreviewPasteCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || IsReadOnly)
        {
            return;
        }

        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is not null && !MarkdownImageHelper.HasPlainText(data) &&
                (data.GetDataPresent("PNG") || data.GetDataPresent(DataFormats.Bitmap) ||
                 data.GetDataPresent(DataFormats.Dib) || MarkdownImageHelper.ExtractDroppedImageFiles(data, out _, out _)))
            {
                e.CanExecute = true;
                e.Handled = true;
            }
        }
        catch
        {
        }
    }

    private void BlockEditor_PreviewPasteExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste || IsReadOnly || _activeBlock is null || !_activeBlock.IsEditing ||
            sender is not TextBox tb || !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        _lastBlockPasteTick = Environment.TickCount64;

        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is null)
            {
                return;
            }

            int docStart = _activeBlock.StartOffset + tb.SelectionStart;
            if (InterceptPaste?.Invoke(data, docStart, tb.SelectionLength) == true)
            {
                e.Handled = true;
            }
        }
        catch
        {
        }
    }

    private void BlockEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Do not push transient IME composition text (e.g. uncommitted pinyin) into _fullText or Undo history.
        if (_suppressEditSync || _isImeComposing || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        if (!IsReadOnly && Environment.TickCount64 - _lastBlockPasteTick > 120 && e.Changes.Count == 1)
        {
            var change = e.Changes.First();
            if (MarkdownAutoPairHandler.TryAdjustCaretIntoInsertedPair(
                tb.Text, change.Offset, change.AddedLength, change.RemovedLength,
                tb.SelectionStart, tb.SelectionLength, out int pairCaret))
            {
                _suppressSelectionSync = true;
                try
                {
                    tb.Select(pairCaret, 0);
                }
                finally
                {
                    _suppressSelectionSync = false;
                }
            }
        }

        CommitBlockEditorText(tb, isFromImeCommit: false);
    }

    private void CommitBlockEditorText(TextBox tb, bool isFromImeCommit)
    {
        if (_activeBlock is null || !_activeBlock.IsEditing || !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        _activeTextBox = tb;
        string newBlockText = tb.Text;
        int start = Math.Clamp(_activeBlock.StartOffset, 0, _fullText.Length);
        int end = Math.Clamp(_activeBlock.EndOffset, start, _fullText.Length);
        if (newBlockText.Length == end - start &&
            _fullText.AsSpan(start, end - start).Equals(newBlockText.AsSpan(), StringComparison.Ordinal))
        {
            return;
        }

        int oldLength = end - start;
        int delta = newBlockText.Length - oldLength;

        string nextFull = string.Concat(_fullText.AsSpan(0, start), newBlockText, _fullText.AsSpan(end));
        _fullText = nextFull;
        _activeBlock.EndOffset = start + newBlockText.Length;
        _activeBlock.Fingerprint = "";
        _activeBlock.NeedsRender = true;

        // Shift offsets of all blocks whose source position follows the edited slice (footnotes may sit at end of _blocks).
        if (delta != 0)
        {
            foreach (var block in _blocks)
            {
                if (!ReferenceEquals(block, _activeBlock) && block.StartOffset >= end)
                {
                    block.StartOffset += delta;
                    block.EndOffset += delta;
                }
            }
        }

        if (_activeBlock.Kind == MarkdownBlockKind.MathBlock)
        {
            UpdateLiveMathPreview(_activeBlock);
        }

        _docCaretOffset = Math.Clamp(_activeBlock.StartOffset + tb.SelectionStart, 0, _fullText.Length);
        _docSelectionLength = tb.SelectionLength;

        DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, _docSelectionLength);
        if (delta != 0)
        {
            ScheduleEnsureActiveCaretVisible();
        }

        if (!isFromImeCommit && ShouldCheckLiveBlockSplit(newBlockText, delta))
        {
            string expectedFull = _fullText;
            int expectedCaret = _docCaretOffset;
            bool isLargePaste = delta > 30;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_suppressEditSync || _isImeComposing || !string.Equals(_fullText, expectedFull, StringComparison.Ordinal))
                {
                    return;
                }

                TryPerformLiveBlockSplit(expectedCaret, isLargePaste);
            }));
        }
    }

    private static bool ShouldCheckLiveBlockSplit(string blockText, int delta)
    {
        if (string.IsNullOrWhiteSpace(blockText))
        {
            return false;
        }

        // Ignore leading blank lines in a draft block so repeated Enter presses at EOF
        // or typing after leading blank lines never trigger a bounce-back split.
        string trimmedStart = blockText.TrimStart('\r', '\n');
        if (trimmedStart.Length == 0)
        {
            return false;
        }

        bool hasNewline = trimmedStart.IndexOf('\n') >= 0 || trimmedStart.IndexOf('\r') >= 0;
        if (!hasNewline)
        {
            return false;
        }

        // Never split while inside an unclosed fenced code block or unclosed $$ math block.
        if (MarkdownContext.IsInsideFencedCodeBlock(trimmedStart, trimmedStart.Length))
        {
            return false;
        }
        if (HasUnclosedDisplayMath(trimmedStart))
        {
            return false;
        }
        if (MarkdownPreview.DetailsTagHelper.HasUnclosedDetails(trimmedStart))
        {
            return false;
        }

        // Split when blank line entered, multi-line paste occurred, or Enter pressed after an ATX heading.
        if (delta > 20 ||
            trimmedStart.Contains("\r\n\r\n", StringComparison.Ordinal) ||
            trimmedStart.Contains("\n\n", StringComparison.Ordinal) ||
            trimmedStart.Contains("\r\r", StringComparison.Ordinal))
        {
            return true;
        }

        int firstLineEnd = trimmedStart.IndexOfAny(['\r', '\n']);
        if (firstLineEnd > 0 && InstantBlockItem.DetectAtxHeadingLevel(trimmedStart[..firstLineEnd]) > 0)
        {
            return true;
        }

        return false;
    }

    private static bool HasUnclosedDisplayMath(string text)
    {
        int count = 0;
        int pos = 0;
        while (pos < text.Length)
        {
            int end = pos;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
            {
                end++;
            }

            if (text.AsSpan(pos, end - pos).Trim().SequenceEqual("$$".AsSpan()))
            {
                count++;
            }

            pos = end + 1;
            if (end < text.Length && text[end] == '\r' && pos < text.Length && text[pos] == '\n')
            {
                pos++;
            }
        }
        return (count & 1) == 1;
    }

    private void TryPerformLiveBlockSplit(int caretOffset, bool isLargePaste)
    {
        var parsed = SharedMarkdownParseCache.GetOrParse(_notePath, _fullText);
        if (parsed.Blocks.Count == 0)
        {
            return;
        }

        int previousRealBlocks = _blocks.Count(b => b.SourceBlock is not null);
        int lastSourceEndOffset = 0;
        MarkdownSourceBlock? lastBySourceOrder = null;
        foreach (var b in parsed.Blocks)
        {
            if (b.EndOffset >= lastSourceEndOffset)
            {
                lastSourceEndOffset = b.EndOffset;
                lastBySourceOrder = b;
            }
        }
        bool caretAfterLastBlock = lastBySourceOrder is not null &&
                                   caretOffset > lastSourceEndOffset &&
                                   (_fullText.EndsWith("\r\n\r\n", StringComparison.Ordinal) ||
                                    _fullText.EndsWith("\n\n", StringComparison.Ordinal) ||
                                    (lastBySourceOrder.Kind == MarkdownBlockKind.Heading &&
                                     (_fullText.EndsWith('\n') || _fullText.EndsWith('\r'))));

        // Scenario 1: Large multi-block paste -> reconcile & render all pasted blocks immediately.
        if (isLargePaste && parsed.Blocks.Count >= 2 && parsed.Blocks.Count > previousRealBlocks)
        {
            SyncFromSource(_fullText, _notePath, caretOffset, 0, preserveActiveEditor: false, focusActive: false);
            BlockList.Focus();
            return;
        }

        // Scenario 2: User finished a block with trailing blank line (or Enter after heading) ->
        // render the finished block above and place cursor in a fresh editing block below it.
        if (caretAfterLastBlock)
        {
            // Never re-split an already blank trailing draft block.
            if (_activeBlock is { SourceBlock: null } && string.IsNullOrWhiteSpace(_activeBlock.EditText))
            {
                return;
            }

            EnsureScrollViewer();
            double savedScrollOffset = _scrollViewer?.VerticalOffset ?? 0;
            bool wasNearBottom = _scrollViewer is not null &&
                                 _scrollViewer.ScrollableHeight > 0 &&
                                 (_scrollViewer.ScrollableHeight - _scrollViewer.VerticalOffset) <= 48.0;

            SyncFromSource(_fullText, _notePath, caretOffset, 0, preserveActiveEditor: false, focusActive: false);
            InsertAndActivateTrailingDraftBlock(caretOffset, lastSourceEndOffset,
                lastBySourceOrder!.Kind == MarkdownBlockKind.Heading,
                scrollIntoView: true,
                preserveScrollOffset: savedScrollOffset,
                anchorAtBottom: wasNearBottom);
            return;
        }

        // Scenario 3: Active block split into multiple blocks (e.g. blank line inserted in middle of paragraph) ->
        // render sibling blocks immediately and keep only the block at caret editing.
        if (parsed.Blocks.Count > previousRealBlocks && parsed.Blocks.Count >= 2)
        {
            EnsureScrollViewer();
            double savedScrollOffset = _scrollViewer?.VerticalOffset ?? 0;
            _snapshot = parsed;
            int caretIdx = Math.Clamp(parsed.FindBlockIndexForOffset(caretOffset), 0, parsed.Blocks.Count - 1);
            _suppressEditSync = true;
            _suppressSelectionSync = true;
            try
            {
                ReconcileBlocks(parsed, forceRerenderAll: false, preserveEditIndex: caretIdx);
            }
            finally
            {
                _suppressSelectionSync = false;
                _suppressEditSync = false;
            }
            UpdateEmptyPlaceholder();
            if (_scrollViewer is not null && _scrollViewer.ScrollableHeight > 0)
            {
                _scrollViewer.ScrollToVerticalOffset(Math.Clamp(savedScrollOffset, 0, _scrollViewer.ScrollableHeight));
            }

            if (caretIdx >= 0 && caretIdx < _blocks.Count)
            {
                var target = _blocks[caretIdx];
                _activeBlock = target;
                _activeTextBox = null;
                _pendingLocalCaret = Math.Clamp(caretOffset - target.StartOffset, 0, target.EditText.Length);
                _pendingLocalSelLen = 0;
                _pendingFocusActive = true;
                FocusActiveTextBoxDeferred(ensureCaretVisible: true);
                NotifyBlockEditingStateChanged();
            }
        }
    }

    private void BlockEditor_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionSync || _isImeComposing || _pendingLocalCaret >= 0 || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        _docCaretOffset = Math.Clamp(_activeBlock.StartOffset + tb.SelectionStart, 0, _fullText.Length);
        _docSelectionLength = tb.SelectionLength;
        CaretOrSelectionChanged?.Invoke(_docCaretOffset, _docSelectionLength);
    }

    private void InstantContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        TextBox? activeBox = menu.PlacementTarget is TextBox tb
            ? tb
            : (_activeBlock is { IsEditing: true } ? _activeTextBox : null);
        InstantBlockItem? block = activeBox?.DataContext as InstantBlockItem
            ?? _contextMenuBlock
            ?? _activeBlock;
        ContextMenuRequested?.Invoke(menu, activeBox, block);
    }

    internal void PasteFromClipboard(int? targetOffset = null)
    {
        if (IsReadOnly)
        {
            return;
        }

        if (_activeBlock is { IsEditing: true } && _activeTextBox is { IsVisible: true } tb &&
            ReferenceEquals(tb.DataContext, _activeBlock))
        {
            ApplicationCommands.Paste.Execute(null, tb);
            return;
        }

        int insertAt = Math.Clamp(targetOffset ?? _docCaretOffset, 0, _fullText.Length);
        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data is not null && InterceptPaste?.Invoke(data, insertAt, 0) == true)
            {
                return;
            }

            if (Clipboard.ContainsText())
            {
                string pasted = Clipboard.GetText().Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
                if (!string.IsNullOrEmpty(pasted))
                {
                    _fullText = string.Concat(_fullText.AsSpan(0, insertAt), pasted, _fullText.AsSpan(insertAt));
                    _docCaretOffset = insertAt + pasted.Length;
                    _docSelectionLength = 0;
                    DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
                    SyncFromSource(_fullText, _notePath, _docCaretOffset, 0, preserveActiveEditor: false, focusActive: false);
                    BlockList.Focus();
                }
            }
        }
        catch
        {
        }
    }

    private void Root_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (IsReadOnly || _activeBlock is not null || _blocks.Count > 0 || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        e.Handled = true;
        if (MarkdownAutoPairHandler.TryHandleTextInput("", 0, 0, e.Text, isImeComposing: false, out TextEdit pairEdit))
        {
            BeginEmptyDocumentEdit(pairEdit.Replacement, pairEdit.NewSelectionStart);
        }
        else
        {
            BeginEmptyDocumentEdit(e.Text);
        }
    }

    private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        ModifierKeys mods = Keyboard.Modifiers;
        bool hasCtrl = mods.HasFlag(ModifierKeys.Control);
        bool isImeEscape = e.Key == Key.ImeProcessed && !_isImeComposing && e.ImeProcessedKey == Key.Escape;
        if (e.Handled || _isImeComposing || (e.Key == Key.ImeProcessed && !hasCtrl && !isImeEscape))
        {
            return;
        }

        Key key = DeskPane.ResolveEffectiveKey(e);

        // Fallback Escape exit when an editing block is active (e.g., focus inside EditHost/LivePreview or under IME).
        if (key == Key.Escape && mods == ModifierKeys.None && _activeBlock is { IsEditing: true })
        {
            e.Handled = true;
            if (_activeTextBox is not null && ReferenceEquals(_activeTextBox.DataContext, _activeBlock))
            {
                CommitBlockEditorText(_activeTextBox, isFromImeCommit: false);
            }
            DeactivateCurrentBlock();
            BlockList.Focus();
            return;
        }

        // Paste directly onto an empty InstantRender canvas.
        if (!IsReadOnly && _activeBlock is null && _blocks.Count == 0 && mods == ModifierKeys.Control && key == Key.V)
        {
            try
            {
                IDataObject? data = Clipboard.GetDataObject();
                if (data is not null && !MarkdownImageHelper.HasPlainText(data) &&
                    InterceptPaste?.Invoke(data, 0, 0) == true)
                {
                    e.Handled = true;
                    return;
                }

                if (Clipboard.ContainsText())
                {
                    string pasted = Clipboard.GetText().Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
                    if (!string.IsNullOrEmpty(pasted))
                    {
                        e.Handled = true;
                        _fullText = pasted;
                        _docCaretOffset = pasted.Length;
                        _docSelectionLength = 0;
                        DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
                        SyncFromSource(_fullText, _notePath, _docCaretOffset, 0, preserveActiveEditor: false, focusActive: false);
                        BlockList.Focus();
                        return;
                    }
                }
            }
            catch
            {
            }
        }

        // Undo / Redo routed to unified NoteBuffer history even when no block TextBox is active.
        if (mods == ModifierKeys.Control && key == Key.Z)
        {
            e.Handled = true;
            UndoRedoRequested?.Invoke(false);
            return;
        }

        if ((mods == ModifierKeys.Control && key == Key.Y) ||
            (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z))
        {
            e.Handled = true;
            UndoRedoRequested?.Invoke(true);
            return;
        }

        // Format shortcuts directly on an empty or inactive InstantRender canvas (e.g. Ctrl+B, Ctrl+I, Ctrl+Shift+7).
        if (!IsReadOnly && _activeBlock is null && hasCtrl &&
            DeskPane.TryMapFormatShortcut(key, mods, out _) &&
            InterceptKeyDown?.Invoke(e, _docCaretOffset, _docSelectionLength) == true)
        {
            e.Handled = true;
        }
    }

    private void BlockEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        bool hasCtrl = mods.HasFlag(ModifierKeys.Control);
        bool isImeControlKey = e.Key == Key.ImeProcessed &&
            !_isImeComposing &&
            e.ImeProcessedKey is Key.Enter or Key.Tab or Key.Back or Key.Delete or Key.Escape;
        if (e.Key == Key.ImeProcessed && !hasCtrl && !isImeControlKey)
        {
            return;
        }

        // Safety valve: if a non-IME, non-modifier key arrives while _isImeComposing is still set, clear and flush.
        if (_isImeComposing)
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
            {
                return;
            }
            _isImeComposing = false;
            CommitBlockEditorText(tb, isFromImeCommit: true);
        }
        else
        {
            // Ensure any deferred IME commit or TextBox text update is synced into _fullText/Note.Text before handling Enter/Tab/Shortcuts.
            CommitBlockEditorText(tb, isFromImeCommit: false);
        }

        Key key = DeskPane.ResolveEffectiveKey(e);

        // Escape exits active block editing and renders it immediately.
        if (key == Key.Escape && mods == ModifierKeys.None)
        {
            e.Handled = true;
            DeactivateCurrentBlock();
            BlockList.Focus();
            return;
        }

        // Seamless Up/Down navigation across blocks.
        if (mods == ModifierKeys.None && key == Key.Up)
        {
            int lineIdx = tb.GetLineIndexFromCharacterIndex(tb.CaretIndex);
            if (lineIdx <= 0)
            {
                int blockIdx = _blocks.IndexOf(_activeBlock);
                if (blockIdx > 0)
                {
                    e.Handled = true;
                    var prev = _blocks[blockIdx - 1];
                    ActivateBlock(prev, prev.EditText.Length, 0, scrollIntoView: true, focus: true);
                    return;
                }
            }
        }
        else if (mods == ModifierKeys.None && key == Key.Down)
        {
            int lineIdx = tb.GetLineIndexFromCharacterIndex(tb.CaretIndex);
            if (lineIdx >= tb.LineCount - 1)
            {
                int blockIdx = _blocks.IndexOf(_activeBlock);
                if (blockIdx >= 0 && blockIdx < _blocks.Count - 1)
                {
                    e.Handled = true;
                    var next = _blocks[blockIdx + 1];
                    ActivateBlock(next, 0, 0, scrollIntoView: true, focus: true);
                    return;
                }
            }
        }
        else if (!IsReadOnly && mods == ModifierKeys.None && key == Key.Back &&
                 tb.SelectionStart == 0 && tb.SelectionLength == 0)
        {
            if (TryMergeWithPreviousBlock())
            {
                e.Handled = true;
                return;
            }
        }
        else if (!IsReadOnly && mods == ModifierKeys.None && key == Key.Delete &&
                 tb.SelectionStart == tb.Text.Length && tb.SelectionLength == 0)
        {
            if (TryMergeWithNextBlock())
            {
                e.Handled = true;
                return;
            }
        }

        // Route Markdown shortcuts, list Enter, table Tab, code fence Enter, Backspace/Delete to DeskPane handlers.
        int docStart = _activeBlock.StartOffset + tb.SelectionStart;
        if (!IsReadOnly && InterceptKeyDown?.Invoke(e, docStart, tb.SelectionLength) == true)
        {
            e.Handled = true;
        }
    }

    private static bool IsStructuralUnmergeableBlock(InstantBlockItem block) =>
        block.Kind is MarkdownBlockKind.CodeBlock or MarkdownBlockKind.MathBlock or MarkdownBlockKind.Table
            or MarkdownBlockKind.ThematicBreak or MarkdownBlockKind.Callout or MarkdownBlockKind.Details or MarkdownBlockKind.Footnote ||
        block.Fingerprint.StartsWith("TOC:", StringComparison.Ordinal);

    private bool TryMergeWithPreviousBlock()
    {
        if (_activeBlock is null)
        {
            return false;
        }

        int blockIdx = _blocks.IndexOf(_activeBlock);
        if (blockIdx <= 0)
        {
            return false;
        }

        var prev = _blocks[blockIdx - 1];
        int sepStart = Math.Clamp(prev.EndOffset, 0, _fullText.Length);
        int sepEnd = Math.Clamp(_activeBlock.StartOffset, sepStart, _fullText.Length);

        // Fresh empty draft block created by Enter after previous block: trim trailing separator and return to previous block.
        if (_activeBlock.SourceBlock is null && _activeBlock.EditText.Length == 0)
        {
            int removeEnd = Math.Clamp(_activeBlock.EndOffset, sepStart, _fullText.Length);
            if (removeEnd > sepStart)
            {
                _fullText = string.Concat(_fullText.AsSpan(0, sepStart), _fullText.AsSpan(removeEnd));
                _docCaretOffset = sepStart;
                _docSelectionLength = 0;
                DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
            }

            SyncFromSource(_fullText, _notePath, sepStart, 0, preserveActiveEditor: false, focusActive: true);
            return true;
        }

        // Current block was emptied by user: remove separator and return to previous block.
        if (_activeBlock.EditText.Length == 0)
        {
            if (sepEnd > sepStart)
            {
                _fullText = string.Concat(_fullText.AsSpan(0, sepStart), _fullText.AsSpan(sepEnd));
                _docCaretOffset = sepStart;
                _docSelectionLength = 0;
                DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
            }

            SyncFromSource(_fullText, _notePath, sepStart, 0, preserveActiveEditor: false, focusActive: true);
            return true;
        }

        // Avoid corrupting code fences, math blocks, tables, HRs, or TOC by raw text concatenation; move cursor instead.
        if (IsStructuralUnmergeableBlock(prev) || IsStructuralUnmergeableBlock(_activeBlock))
        {
            ActivateBlock(prev, prev.EditText.Length, 0, scrollIntoView: true, focus: true);
            return true;
        }

        if (sepEnd <= sepStart)
        {
            return false;
        }

        // Delete separator between prev and active block to merge them cleanly.
        _fullText = string.Concat(_fullText.AsSpan(0, sepStart), _fullText.AsSpan(sepEnd));
        _docCaretOffset = sepStart;
        _docSelectionLength = 0;
        DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
        SyncFromSource(_fullText, _notePath, sepStart, 0, preserveActiveEditor: false, focusActive: true);
        return true;
    }

    private bool TryMergeWithNextBlock()
    {
        if (_activeBlock is null)
        {
            return false;
        }

        int blockIdx = _blocks.IndexOf(_activeBlock);
        if (blockIdx < 0 || blockIdx >= _blocks.Count - 1)
        {
            return false;
        }

        var next = _blocks[blockIdx + 1];
        int sepStart = Math.Clamp(_activeBlock.EndOffset, 0, _fullText.Length);
        int sepEnd = Math.Clamp(next.StartOffset, sepStart, _fullText.Length);

        if (IsStructuralUnmergeableBlock(_activeBlock) || IsStructuralUnmergeableBlock(next))
        {
            ActivateBlock(next, 0, 0, scrollIntoView: true, focus: true);
            return true;
        }

        if (sepEnd <= sepStart)
        {
            return false;
        }

        // Delete separator between active block and next block to merge them cleanly.
        _fullText = string.Concat(_fullText.AsSpan(0, sepStart), _fullText.AsSpan(sepEnd));
        _docCaretOffset = sepStart;
        _docSelectionLength = 0;
        DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, 0);
        SyncFromSource(_fullText, _notePath, sepStart, 0, preserveActiveEditor: false, focusActive: true);
        return true;
    }

    private void BlockEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        bool wasComposing = _isImeComposing;
        _isImeComposing = false;
        if (wasComposing && sender is TextBox tb && _activeBlock is not null && ReferenceEquals(tb.DataContext, _activeBlock))
        {
            CommitBlockEditorText(tb, isFromImeCommit: true);
        }

        if (_activeBlock is null)
        {
            return;
        }

        // Delay deactivation slightly so focus transitions inside the same block or toolbar menus don't flicker.
        var leavingBlock = _activeBlock;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_activeMenuHoldCount > 0)
            {
                return;
            }

            if (ReferenceEquals(_activeBlock, leavingBlock) &&
                _activeTextBox is not null &&
                !_activeTextBox.IsKeyboardFocusWithin &&
                Window.GetWindow(this) is { IsActive: true } &&
                !IsFocusInMenuOrToolbarDropdown())
            {
                DeactivateCurrentBlock();
            }
        }));
    }

    private static bool IsFocusInMenuOrToolbarDropdown()
    {
        if (Keyboard.FocusedElement is not DependencyObject d)
        {
            return false;
        }

        if (FindVisualAncestor<ContextMenu>(d) is not null || FindVisualAncestor<MenuBase>(d) is not null)
        {
            return true;
        }

        return d is ButtonBase { ContextMenu: not null };
    }

    private void Root_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (IsReadOnly || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (MarkdownImageHelper.ExtractDroppedImageFiles(e.Data, out _, out _))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Root_PreviewDrop(object sender, DragEventArgs e)
    {
        if (IsReadOnly || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Handled = true;
        ImageDropRequested?.Invoke(e, _docCaretOffset);
    }

    private void EnsureScrollViewer()
    {
        if (_scrollViewer is not null)
        {
            return;
        }

        _scrollViewer = FindVisualChild<ScrollViewer>(BlockList);
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged += ScrollViewer_ScrollChanged;
        }
    }

    private void ScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Math.Abs(e.VerticalChange) < 0.5)
        {
            return;
        }

        ScrollOffsetChanged?.Invoke(_scrollViewer?.VerticalOffset ?? 0);
        VisibleTopLineChanged?.Invoke(GetTopVisibleSourceLine());
    }

    private void ScrollBlockIntoView(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= _blocks.Count)
        {
            return;
        }

        BlockList.ScrollIntoView(_blocks[blockIndex]);
    }

    private void ScrollBlockToTop(int blockIndex)
    {
        if (blockIndex < 0 || blockIndex >= _blocks.Count)
        {
            return;
        }

        EnsureScrollViewer();
        var item = _blocks[blockIndex];
        BlockList.ScrollIntoView(item);

        void AlignTop()
        {
            EnsureScrollViewer();
            if (_scrollViewer is null || blockIndex < 0 || blockIndex >= _blocks.Count || !ReferenceEquals(_blocks[blockIndex], item))
            {
                return;
            }

            BlockList.UpdateLayout();
            var container = BlockList.ItemContainerGenerator.ContainerFromIndex(blockIndex) as FrameworkElement;
            if (container is null)
            {
                BlockList.ScrollIntoView(item);
                BlockList.UpdateLayout();
                container = BlockList.ItemContainerGenerator.ContainerFromIndex(blockIndex) as FrameworkElement;
            }

            if (container is null)
            {
                return;
            }

            try
            {
                const double topPadding = 10.0;
                Point rel = container.TranslatePoint(new Point(0, 0), _scrollViewer);
                double targetOffset = _scrollViewer.VerticalOffset + rel.Y - topPadding;
                double clamped = Math.Clamp(targetOffset, 0, Math.Max(0, _scrollViewer.ScrollableHeight));
                _scrollViewer.ScrollToVerticalOffset(clamped);
            }
            catch (InvalidOperationException)
            {
            }
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            AlignTop();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(AlignTop));
        }));
    }

    private double GetRenderWidth()
    {
        double w = BlockList.ActualWidth;
        if (w <= 0)
        {
            w = ActualWidth;
        }
        return Math.Max(180, (w > 0 ? w : 680) - 68);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }
            if (FindVisualChild<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }
            node = node is ContentElement ce
                ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce)
                : node is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static bool HasAncestor<T>(DependencyObject? node) where T : DependencyObject =>
        FindVisualAncestor<T>(node) is not null;

    private static T? FindAncestorContent<T>(DependencyObject? node) where T : FrameworkContentElement
    {
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }
            node = node is ContentElement ce
                ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce)
                : node is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }
}
