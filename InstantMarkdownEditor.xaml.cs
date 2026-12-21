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
        if (Kind is MarkdownBlockKind.CodeBlock or MarkdownBlockKind.MathBlock or MarkdownBlockKind.Table)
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

    private static int DetectAtxHeadingLevel(string text)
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
    private readonly MarkdownPreview _blockRenderer = new();
    private MarkdownParsedSnapshot? _snapshot;
    private string _fullText = "";
    private string? _notePath;
    private ScrollViewer? _scrollViewer;
    private TextBox? _activeTextBox;
    private InstantBlockItem? _activeBlock;
    private bool _suppressEditSync;
    private bool _suppressSelectionSync;
    private bool _isImeComposing;
    private int _pendingLocalCaret = -1;
    private int _pendingLocalSelLen;
    private bool _pendingFocusActive;
    private int _docCaretOffset;
    private int _docSelectionLength;
    private double _lastRenderWidth = 640;

    internal event Action<string, int, int>? DocumentTextEdited;
    internal event Action<int, int>? CaretOrSelectionChanged;
    internal event Action<int>? VisibleTopLineChanged;
    internal event Action<double>? ScrollOffsetChanged;
    internal event Action<bool>? UndoRedoRequested;
    internal event Action<string, string>? ImageOpenRequested;
    internal event Action<int, string, int>? ImageResizeRequested;
    internal event Action<int, bool>? TaskToggleRequested;
    internal event Action<MarkdownOutlineItem>? HeadingSelectRequested;
    internal event Action<string>? StatusNoticeRequested;
    internal event Func<KeyEventArgs, int, int, bool>? InterceptKeyDown;
    internal event Func<string, int, int, bool>? InterceptTextInput;
    internal event Func<IDataObject, int, int, bool>? InterceptPaste;
    internal event Action<DragEventArgs, int>? ImageDropRequested;

    internal int CaretOffset => _docCaretOffset;
    internal int SelectionStart => _docCaretOffset;
    internal int SelectionLength => _docSelectionLength;
    internal bool IsReadOnly { get; set; }

    public InstantMarkdownEditor()
    {
        InitializeComponent();
        BlockList.ItemsSource = _blocks;
        PreviewKeyDown += Root_PreviewKeyDown;
        Loaded += (_, _) => EnsureScrollViewer();
    }

    internal void SyncFromSource(
        string text,
        string? notePath,
        int caretOffset,
        int selectionLength,
        bool preserveActiveEditor = false,
        bool focusActive = false)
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
                if (_blocks.Count != 1 || _blocks[0].SourceBlock is not null)
                {
                    _blocks.Clear();
                    var emptyItem = new InstantBlockItem
                    {
                        Index = 0,
                        Kind = MarkdownBlockKind.Paragraph,
                        StartLine = 0,
                        EndLine = 0,
                        StartOffset = 0,
                        EndOffset = text.Length,
                        EditText = text,
                        Fingerprint = "EMPTY",
                        IsEditing = true,
                        NeedsRender = false
                    };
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
            finally
            {
                _suppressEditSync = false;
            }

            if (focusActive)
            {
                _pendingLocalCaret = _docCaretOffset;
                _pendingLocalSelLen = _docSelectionLength;
                _pendingFocusActive = true;
                FocusActiveTextBoxDeferred();
            }
            return;
        }

        int activeIdx = _activeBlock is not null ? _blocks.IndexOf(_activeBlock) : -1;
        bool keepEditing = preserveActiveEditor && activeIdx >= 0 && activeIdx < snapshot.Blocks.Count;

        _suppressEditSync = true;
        try
        {
            ReconcileBlocks(snapshot, widthChanged, keepEditing ? activeIdx : -1);
        }
        finally
        {
            _suppressEditSync = false;
        }

        if (focusActive)
        {
            ActivateBlockAtOffset(_docCaretOffset, _docSelectionLength, scrollIntoView: false, focus: true);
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

        int bestIdx = 0;
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            if (docOffset >= block.StartOffset && docOffset <= block.EndOffset)
            {
                return i;
            }

            if (docOffset >= block.StartOffset)
            {
                bestIdx = i;
            }
            else
            {
                break;
            }
        }

        return bestIdx;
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
            ScrollBlockIntoView(idx);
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

        if (_blocks.Count > 0)
        {
            ActivateBlockAtOffset(_docCaretOffset, _docSelectionLength, scrollIntoView: false, focus: true);
        }
        else
        {
            BlockList.Focus();
        }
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
    }

    internal void ClearAndRelease()
    {
        _activeBlock = null;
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
        _blockRenderer.ClearImages();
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
        for (int i = 0; i < newCount; i++)
        {
            priorImages[i] = runningImages;
            int imgCount = srcBlocks[i].AstBlock.Descendants<LinkInline>().Count(l => l.IsImage);
            hasImages[i] = imgCount > 0 || srcBlocks[i].RawMarkdown.Contains("<img", StringComparison.OrdinalIgnoreCase);
            runningImages += imgCount;
            hasTasks[i] = srcBlocks[i].AstBlock.Descendants<TaskList>().Any();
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

        if (!ReferenceEquals(_activeBlock, target) || !target.IsEditing)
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

        if (scrollIntoView)
        {
            ScrollBlockIntoView(target.Index);
        }

        FocusActiveTextBoxDeferred();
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
        _activeTextBox = null;

        // Re-sync snapshot so any structural changes (e.g., new heading, list, split paragraphs) are reflected cleanly.
        if (_snapshot is not null && !string.Equals(_snapshot.SourceText, _fullText, StringComparison.Ordinal))
        {
            SyncFromSource(_fullText, _notePath, _docCaretOffset, 0, preserveActiveEditor: false, focusActive: false);
        }
        else
        {
            EnsureBlockRendered(oldBlock);
            SyncContainerVisualsForItem(oldBlock);
        }
    }

    private void FocusActiveTextBoxDeferred()
    {
        if (_activeTextBox is not null && _activeTextBox.IsVisible && ReferenceEquals(_activeTextBox.DataContext, _activeBlock))
        {
            ApplyPendingSelectionToActiveTextBox();
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_activeBlock is null)
            {
                return;
            }

            if (BlockList.ItemContainerGenerator.ContainerFromItem(_activeBlock) is DependencyObject container)
            {
                var tb = FindVisualChild<TextBox>(container);
                if (tb is not null)
                {
                    _activeTextBox = tb;
                    HookTextBoxComposition(tb);
                    ApplyPendingSelectionToActiveTextBox();
                }
            }
        }));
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
            onHeadingSelected: h => HeadingSelectRequested?.Invoke(h));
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
                Text = $"公式解析提示：{error.Message}",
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

        // Let interactive controls (task checkbox Border/CheckBox, code copy Button, image resize Thumb) handle their own clicks.
        DependencyObject? source = e.OriginalSource as DependencyObject;
        if (HasTaskCheckboxAncestor(source) || HasAncestor<CheckBox>(source) || HasAncestor<ButtonBase>(source) || HasAncestor<Thumb>(source))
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

    private static bool HasTaskCheckboxAncestor(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is FrameworkElement { Tag: "MyDesk.TaskCheckbox" })
            {
                return true;
            }
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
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

        int lineContentLength = lines[targetLine].EndsWith('\r')
            ? lines[targetLine].Length - 1
            : lines[targetLine].Length;
        double xRatio = Math.Clamp(clickPos.X / Math.Max(1.0, host.ActualWidth), 0.0, 1.0);
        int col = (int)Math.Round(lineContentLength * xRatio);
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
        // Only left-clicking empty space below all blocks (never scrollbar controls) activates the last block.
        if (e.ChangedButton == MouseButton.Left &&
            e.OriginalSource is DependencyObject dep &&
            FindVisualAncestor<ListBoxItem>(dep) is null &&
            FindVisualAncestor<ScrollBar>(dep) is null &&
            !HasAncestor<Thumb>(dep) &&
            !HasAncestor<RepeatButton>(dep) &&
            _blocks.Count > 0)
        {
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

    private void HookTextBoxComposition(TextBox tb)
    {
        if (tb.Tag is "Hooked")
        {
            return;
        }

        tb.Tag = "Hooked";
        TextCompositionManager.AddPreviewTextInputStartHandler(tb, (_, args) =>
        {
            _isImeComposing = !string.IsNullOrEmpty(args.TextComposition?.CompositionText);
        });
        TextCompositionManager.AddPreviewTextInputUpdateHandler(tb, (_, args) =>
        {
            _isImeComposing = !string.IsNullOrEmpty(args.TextComposition?.CompositionText);
        });
        TextCompositionManager.AddPreviewTextInputHandler(tb, BlockEditor_PreviewTextInput);
        CommandManager.AddPreviewCanExecuteHandler(tb, BlockEditor_PreviewPasteCanExecute);
        CommandManager.AddPreviewExecutedHandler(tb, BlockEditor_PreviewPasteExecuted);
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

        // Never trigger Markdown auto-pair mid-IME commit of multi-character CJK words.
        if (wasComposing && e.Text.Length != 1)
        {
            return;
        }

        int docStart = _activeBlock.StartOffset + tb.SelectionStart;
        if (InterceptTextInput?.Invoke(e.Text, docStart, tb.SelectionLength) == true)
        {
            e.Handled = true;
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
        if (_suppressEditSync || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        _activeTextBox = tb;
        string newBlockText = tb.Text;
        int start = Math.Clamp(_activeBlock.StartOffset, 0, _fullText.Length);
        int end = Math.Clamp(_activeBlock.EndOffset, start, _fullText.Length);
        int oldLength = end - start;
        int delta = newBlockText.Length - oldLength;

        string nextFull = string.Concat(_fullText.AsSpan(0, start), newBlockText, _fullText.AsSpan(end));
        _fullText = nextFull;
        _activeBlock.EndOffset = start + newBlockText.Length;
        _activeBlock.Fingerprint = "";
        _activeBlock.NeedsRender = true;

        // Shift offsets of subsequent blocks incrementally without rebuilding the visual tree.
        int activeIdx = _blocks.IndexOf(_activeBlock);
        if (delta != 0 && activeIdx >= 0)
        {
            for (int i = activeIdx + 1; i < _blocks.Count; i++)
            {
                _blocks[i].StartOffset += delta;
                _blocks[i].EndOffset += delta;
            }
        }

        if (_activeBlock.Kind == MarkdownBlockKind.MathBlock)
        {
            UpdateLiveMathPreview(_activeBlock);
        }

        _docCaretOffset = Math.Clamp(_activeBlock.StartOffset + tb.SelectionStart, 0, _fullText.Length);
        _docSelectionLength = tb.SelectionLength;

        DocumentTextEdited?.Invoke(_fullText, _docCaretOffset, _docSelectionLength);
    }

    private void BlockEditor_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressSelectionSync || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock))
        {
            return;
        }

        _docCaretOffset = Math.Clamp(_activeBlock.StartOffset + tb.SelectionStart, 0, _fullText.Length);
        _docSelectionLength = tb.SelectionLength;
        CaretOrSelectionChanged?.Invoke(_docCaretOffset, _docSelectionLength);
    }

    private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || _isImeComposing || e.Key == Key.ImeProcessed)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys mods = Keyboard.Modifiers;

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
        }
    }

    private void BlockEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || _activeBlock is null || !_activeBlock.IsEditing || sender is not TextBox tb ||
            !ReferenceEquals(tb.DataContext, _activeBlock) || _isImeComposing || e.Key == Key.ImeProcessed)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys mods = Keyboard.Modifiers;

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

        // Route Markdown shortcuts, list Enter, table Tab, code fence Enter, Backspace/Delete to DeskPane handlers.
        int docStart = _activeBlock.StartOffset + tb.SelectionStart;
        if (!IsReadOnly && InterceptKeyDown?.Invoke(e, docStart, tb.SelectionLength) == true)
        {
            e.Handled = true;
        }
    }

    private void BlockEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _isImeComposing = false;
        if (_activeBlock is null)
        {
            return;
        }

        // Delay deactivation slightly so focus transitions inside the same block or toolbar menus don't flicker.
        var leavingBlock = _activeBlock;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ReferenceEquals(_activeBlock, leavingBlock) &&
                _activeTextBox is not null &&
                !_activeTextBox.IsKeyboardFocusWithin &&
                Window.GetWindow(this) is { IsActive: true } &&
                !IsFocusInContextMenu())
            {
                DeactivateCurrentBlock();
            }
        }));
    }

    private static bool IsFocusInContextMenu() =>
        Keyboard.FocusedElement is DependencyObject d && FindVisualAncestor<ContextMenu>(d) is not null;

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
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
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
