using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Markdig;
using Markdig.Extensions.CustomContainers;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.TaskLists;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableColumnAlign = Markdig.Extensions.Tables.TableColumnAlign;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using WpfList = System.Windows.Documents.List;
using WpfPath = System.Windows.Shapes.Path;
using WpfBlock = System.Windows.Documents.Block;

namespace MyDesk;

internal sealed class DetailsBlock(BlockParser parser) : ContainerBlock(parser)
{
    public bool IsOpenByDefault { get; set; }
    public bool IsClosed { get; set; }
    public bool HasSummary { get; set; }
}

internal sealed class DetailsSummaryBlock(BlockParser parser) : LeafBlock(parser)
{
    public bool IsClosed { get; set; }
}

internal sealed record MarkdownRenderResult(
    FlowDocument Document,
    IReadOnlyList<MarkdownOutlineItem> Outline,
    IReadOnlyList<ScrollSyncAnchor> Anchors,
    ProcessedLineMap LineMap);

internal sealed class MarkdownPreview
{
    internal const string HtmlImageWidthKey = "MyDesk.HtmlImageWidth";
    private const double MinImageWidth = 48;
    private const int MaxCachedImages = 64;

    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .Use<StrictMathExtension>()
        .UseEmphasisExtras(
            EmphasisExtraOptions.Strikethrough |
            EmphasisExtraOptions.Marked |
            EmphasisExtraOptions.Subscript |
            EmphasisExtraOptions.Superscript)
        .UseFootnotes()
        .UseCustomContainers()
        .DisableHtml()
        .Use<DetailsExtension>()
        .Use<HtmlImageExtension>()
        .Build();

    private static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    private sealed class CachedBitmap(long size, DateTime modified, BitmapImage image, long lastUsed)
    {
        public long Size { get; } = size;
        public DateTime Modified { get; } = modified;
        public BitmapImage Image { get; } = image;
        public long LastUsed { get; set; } = lastUsed;
    }

    private sealed class RenderContext(
        string originalText,
        string? notePath,
        ProcessedLineMap lineMap,
        IReadOnlyList<MarkdownOutlineItem> outline,
        Action<string, string>? onImageOpen,
        Action<int, string, int>? onImageResized,
        Action? onImageLayoutChanged,
        Action<string>? onStatusNotice,
        Action<int, bool>? onTaskToggled,
        Action<MarkdownOutlineItem>? onHeadingSelected,
        Action<string>? onFootnoteNavigate = null,
        Action<string>? onFootnoteReturn = null,
        Action<int, string>? onImageDeleted = null,
        bool allowTextSelection = true,
        bool showDetailsEditHint = false,
        string? libraryRoot = null,
        Action<CoursewareLinkTarget>? onCoursewareLinkOpen = null,
        SplitPaneSide coursewareJumpSide = SplitPaneSide.Left)
    {
        public string OriginalText { get; } = originalText;
        public string? NotePath { get; } = notePath;
        public string? LibraryRoot { get; } = libraryRoot;
        public SplitPaneSide CoursewareJumpSide { get; } = coursewareJumpSide;
        public ProcessedLineMap LineMap { get; } = lineMap;
        public IReadOnlyList<MarkdownOutlineItem> Outline { get; } = outline;
        public Action<string, string>? OnImageOpen { get; } = onImageOpen;
        public Action<int, string, int>? OnImageResized { get; } = onImageResized;
        public Action<int, string>? OnImageDeleted { get; } = onImageDeleted;
        public Action? OnImageLayoutChanged { get; } = onImageLayoutChanged;
        public Action<string>? OnStatusNotice { get; } = onStatusNotice;
        public Action<int, bool>? OnTaskToggled { get; } = onTaskToggled;
        public Action<MarkdownOutlineItem>? OnHeadingSelected { get; } = onHeadingSelected;
        public Action<string>? OnFootnoteNavigate { get; } = onFootnoteNavigate;
        public Action<string>? OnFootnoteReturn { get; } = onFootnoteReturn;
        public Action<CoursewareLinkTarget>? OnCoursewareLinkOpen { get; } = onCoursewareLinkOpen;
        public bool AllowTextSelection { get; } = allowTextSelection;
        public bool ShowDetailsEditHint { get; } = showDetailsEditHint;
        public List<ScrollSyncAnchor> Anchors { get; } = [];
        public Dictionary<string, FrameworkContentElement> FootnoteTargets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, FrameworkContentElement> FootnoteReturnTargets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ImageOccurrenceIndex { get; set; }
        public int DetailsOccurrenceIndex { get; set; }
        public bool IsFirstFootnoteBlock { get; set; }
        public int QuoteDepth { get; set; }
        public bool SuppressAnchors { get; set; }
    }

    private sealed record CachedTopBlock(
        string Fingerprint,
        int SourceStartLine,
        int SourceStartOffset,
        WpfBlock Visual,
        IReadOnlyList<ScrollSyncAnchor> Anchors);

    private readonly List<CachedTopBlock> _lastTopBlocks = [];
    private readonly Dictionary<string, bool> _detailsExpandedStates = new(StringComparer.Ordinal);
    private FlowDocument? _lastDocument;
    private string? _lastNotePath;
    private double _lastImageWidth;
    private string _lastOutlineSignature = "";

    public void ClearImages()
    {
        ResetIncrementalState();
    }

    public void ResetIncrementalState()
    {
        _lastTopBlocks.Clear();
        _detailsExpandedStates.Clear();
        _lastDocument = null;
        _lastNotePath = null;
        _lastImageWidth = 0;
        _lastOutlineSignature = "";
    }

    public FlowDocument Render(
        string text,
        string? notePath,
        double imageWidth,
        Action<string, string>? onImageOpen = null,
        Action<int, string, int>? onImageResized = null) =>
        RenderWithMetadata(text, notePath, imageWidth, onImageOpen, onImageResized).Document;

    public MarkdownRenderResult RenderWithMetadata(
        string text,
        string? notePath,
        double imageWidth,
        Action<string, string>? onImageOpen = null,
        Action<int, string, int>? onImageResized = null,
        Action? onImageLayoutChanged = null,
        Action<string>? onStatusNotice = null,
        Action<int, bool>? onTaskToggled = null,
        Action<MarkdownOutlineItem>? onHeadingSelected = null,
        FlowDocument? existingDocument = null,
        Action<int, string>? onImageDeleted = null,
        string? libraryRoot = null,
        Action<CoursewareLinkTarget>? onCoursewareLinkOpen = null,
        SplitPaneSide coursewareJumpSide = SplitPaneSide.Left)
    {
        var snapshot = SharedMarkdownParseCache.GetOrParse(notePath, text);
        string processed = snapshot.ProcessedText;
        var lineMap = snapshot.LineMap;
        var parsed = snapshot.Document;
        var outline = snapshot.Outline;

        string outlineSig = snapshot.OutlineSignature;
        bool hasFootnotes = snapshot.HasFootnotes;
        bool canReuseDoc = existingDocument is not null &&
            ReferenceEquals(existingDocument, _lastDocument) &&
            string.Equals(_lastNotePath, notePath, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(_lastImageWidth - imageWidth) < 2.0 &&
            !hasFootnotes;

        FlowDocument document;
        if (canReuseDoc)
        {
            document = existingDocument!;
        }
        else
        {
            document = new FlowDocument
            {
                PagePadding = new Thickness(19, 14, 19, 20),
                FontFamily = UiFont,
                FontSize = 17,
                IsHyphenationEnabled = false
            };
            document.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");
            _lastTopBlocks.Clear();
        }

        var context = new RenderContext(
            text, notePath, lineMap, outline, onImageOpen, onImageResized, onImageLayoutChanged, onStatusNotice, onTaskToggled, onHeadingSelected,
            onImageDeleted: onImageDeleted,
            libraryRoot: libraryRoot,
            onCoursewareLinkOpen: onCoursewareLinkOpen,
            coursewareJumpSide: coursewareJumpSide);

        if (canReuseDoc && _lastTopBlocks.Count > 0)
        {
            RenderIncrementalTopBlocks(parsed, processed, outlineSig, document, context, imageWidth);
        }
        else
        {
            if (canReuseDoc)
            {
                document.Blocks.Clear();
            }
            _lastTopBlocks.Clear();
            bool canCacheIncremental = true;
            var topBlocks = parsed.Where(b => b is not LinkReferenceDefinitionGroup).ToList();
            foreach (var mdBlock in topBlocks)
            {
                int anchorStart = context.Anchors.Count;
                var tempSection = new Section();
                AddSingleBlock(mdBlock, tempSection.Blocks, context, imageWidth);
                if (tempSection.Blocks.Count == 1)
                {
                    var wpfBlock = tempSection.Blocks.FirstBlock;
                    tempSection.Blocks.Remove(wpfBlock);
                    document.Blocks.Add(wpfBlock);
                    if (canCacheIncremental)
                    {
                        string fp = ComputeBlockFingerprint(mdBlock, processed, outlineSig);
                        var range = context.LineMap.MapBlock(mdBlock);
                        var blockAnchors = context.Anchors.Skip(anchorStart).ToList();
                        _lastTopBlocks.Add(new CachedTopBlock(fp, range.StartLine, range.StartOffset, wpfBlock, blockAnchors));
                    }
                }
                else
                {
                    while (tempSection.Blocks.Count > 0)
                    {
                        var wpfBlock = tempSection.Blocks.FirstBlock;
                        tempSection.Blocks.Remove(wpfBlock);
                        document.Blocks.Add(wpfBlock);
                    }
                    // Multi-visual or zero-visual top block disables incremental reuse for this render
                    canCacheIncremental = false;
                    _lastTopBlocks.Clear();
                }
            }
        }

        _lastDocument = document;
        _lastNotePath = notePath;
        _lastImageWidth = imageWidth;
        _lastOutlineSignature = outlineSig;
        return new MarkdownRenderResult(document, outline, context.Anchors, lineMap);
    }

    private void RenderIncrementalTopBlocks(
        MarkdownDocument parsed,
        string processed,
        string outlineSig,
        FlowDocument document,
        RenderContext context,
        double imageWidth)
    {
        var newMdBlocks = parsed.Where(b => b is not LinkReferenceDefinitionGroup).ToList();
        var newFingerprints = new string[newMdBlocks.Count];
        for (int i = 0; i < newMdBlocks.Count; i++)
        {
            newFingerprints[i] = ComputeBlockFingerprint(newMdBlocks[i], processed, outlineSig);
        }

        int oldCount = _lastTopBlocks.Count;
        int newCount = newMdBlocks.Count;

        // Find matching prefix (excluding blocks that contain interactive task lines or images whose occurrence indices shift)
        int prefix = 0;
        while (prefix < oldCount && prefix < newCount &&
               _lastTopBlocks[prefix].Fingerprint == newFingerprints[prefix] &&
               !BlockDependsOnPosition(newMdBlocks[prefix]))
        {
            prefix++;
        }

        // Find matching suffix
        int suffix = 0;
        while (suffix < (oldCount - prefix) && suffix < (newCount - prefix) &&
               _lastTopBlocks[oldCount - 1 - suffix].Fingerprint == newFingerprints[newCount - 1 - suffix] &&
               !BlockDependsOnPosition(newMdBlocks[newCount - 1 - suffix]))
        {
            suffix++;
        }

        int oldMidEnd = oldCount - suffix;
        int newMidEnd = newCount - suffix;

        // Remove changed middle blocks from FlowDocument
        WpfBlock? insertBefore = oldMidEnd < oldCount ? _lastTopBlocks[oldMidEnd].Visual : null;
        for (int i = prefix; i < oldMidEnd; i++)
        {
            document.Blocks.Remove(_lastTopBlocks[i].Visual);
        }

        var updatedCache = new List<CachedTopBlock>(newCount);

        // Reuse prefix
        for (int i = 0; i < prefix; i++)
        {
            updatedCache.Add(_lastTopBlocks[i]);
            context.Anchors.AddRange(_lastTopBlocks[i].Anchors);
        }

        // Render only changed middle blocks
        for (int i = prefix; i < newMidEnd; i++)
        {
            int anchorStart = context.Anchors.Count;
            var tempSection = new Section();
            AddSingleBlock(newMdBlocks[i], tempSection.Blocks, context, imageWidth);
            if (tempSection.Blocks.Count == 1)
            {
                var wpfBlock = tempSection.Blocks.FirstBlock;
                tempSection.Blocks.Remove(wpfBlock);
                if (insertBefore is not null)
                {
                    document.Blocks.InsertBefore(insertBefore, wpfBlock);
                }
                else
                {
                    document.Blocks.Add(wpfBlock);
                }
                var range = context.LineMap.MapBlock(newMdBlocks[i]);
                var blockAnchors = context.Anchors.Skip(anchorStart).ToList();
                updatedCache.Add(new CachedTopBlock(newFingerprints[i], range.StartLine, range.StartOffset, wpfBlock, blockAnchors));
            }
            else
            {
                while (tempSection.Blocks.Count > 0)
                {
                    var wpfBlock = tempSection.Blocks.FirstBlock;
                    tempSection.Blocks.Remove(wpfBlock);
                    if (insertBefore is not null)
                    {
                        document.Blocks.InsertBefore(insertBefore, wpfBlock);
                    }
                    else
                    {
                        document.Blocks.Add(wpfBlock);
                    }
                }
            }
        }

        // Reuse suffix (shift all scroll sync line/offset anchors to match shifted block positions)
        for (int i = oldMidEnd; i < oldCount; i++)
        {
            int newIdx = newMidEnd + (i - oldMidEnd);
            var oldItem = _lastTopBlocks[i];
            var range = context.LineMap.MapBlock(newMdBlocks[newIdx]);
            int lineDelta = range.StartLine - oldItem.SourceStartLine;
            int offsetDelta = range.StartOffset - oldItem.SourceStartOffset;
            IReadOnlyList<ScrollSyncAnchor> shiftedAnchors = oldItem.Anchors.Count == 0 || (lineDelta == 0 && offsetDelta == 0)
                ? oldItem.Anchors
                : oldItem.Anchors.Select(a => a with
                {
                    SourceStartLine = Math.Max(0, a.SourceStartLine + lineDelta),
                    SourceEndLine = Math.Max(0, a.SourceEndLine + lineDelta),
                    SourceStartOffset = Math.Max(0, a.SourceStartOffset + offsetDelta),
                    SourceEndOffset = Math.Max(0, a.SourceEndOffset + offsetDelta)
                }).ToList();
            updatedCache.Add(oldItem with
            {
                SourceStartLine = range.StartLine,
                SourceStartOffset = range.StartOffset,
                Anchors = shiftedAnchors
            });
            context.Anchors.AddRange(shiftedAnchors);
        }

        _lastTopBlocks.Clear();
        if (updatedCache.Count == newCount)
        {
            _lastTopBlocks.AddRange(updatedCache);
        }
    }

    internal static IEnumerable<T> EnumerateInlines<T>(Markdig.Syntax.Block block) where T : Markdig.Syntax.Inlines.Inline =>
        block is LeafBlock leaf
            ? (leaf.Inline is not null ? leaf.Inline.Descendants<T>() : [])
            : block.Descendants<T>();

    private static bool BlockDependsOnPosition(Markdig.Syntax.Block block) =>
        block is ListBlock or FootnoteGroup ||
        EnumerateInlines<LinkInline>(block).Any(l => l.IsImage) ||
        EnumerateInlines<TaskList>(block).Any();

    private static string ComputeBlockFingerprint(Markdig.Syntax.Block block, string processed, string outlineSig)
    {
        if (block is ParagraphBlock p && IsTocParagraph(p))
        {
            return "TOC:" + outlineSig;
        }

        int start = Math.Clamp(block.Span.Start, 0, processed.Length);
        int end = Math.Clamp(block.Span.End + 1, start, processed.Length);
        return $"{block.GetType().Name}:{start - block.Span.Start}:{processed.AsSpan(start, end - start)}";
    }

    public FlowDocument RenderSingleBlockDocument(
        MarkdownParsedSnapshot snapshot,
        MarkdownSourceBlock sourceBlock,
        string? notePath,
        double imageWidth,
        Action<string, string>? onImageOpen = null,
        Action<int, string, int>? onImageResized = null,
        Action? onImageLayoutChanged = null,
        Action<string>? onStatusNotice = null,
        Action<int, bool>? onTaskToggled = null,
        Action<MarkdownOutlineItem>? onHeadingSelected = null,
        Action<string>? onFootnoteNavigate = null,
        Action<string>? onFootnoteReturn = null,
        Action<int, string>? onImageDeleted = null,
        bool showDetailsEditHint = false,
        string? libraryRoot = null,
        Action<CoursewareLinkTarget>? onCoursewareLinkOpen = null,
        SplitPaneSide coursewareJumpSide = SplitPaneSide.Left)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(0, 2, 0, 2),
            FontFamily = UiFont,
            FontSize = 17,
            IsHyphenationEnabled = false
        };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        var context = new RenderContext(
            snapshot.SourceText,
            notePath,
            snapshot.LineMap,
            snapshot.Outline,
            onImageOpen,
            onImageResized,
            onImageLayoutChanged,
            onStatusNotice,
            onTaskToggled,
            onHeadingSelected,
            onFootnoteNavigate,
            onFootnoteReturn,
            onImageDeleted,
            allowTextSelection: false,
            showDetailsEditHint: showDetailsEditHint,
            libraryRoot: libraryRoot,
            onCoursewareLinkOpen: onCoursewareLinkOpen,
            coursewareJumpSide: coursewareJumpSide);

        // Compute image & details occurrence offsets before this block (in source offset order).
        int priorImages = 0;
        int priorDetails = 0;
        for (int i = 0; i < snapshot.Blocks.Count; i++)
        {
            var other = snapshot.Blocks[i];
            if (other.StartOffset < sourceBlock.StartOffset)
            {
                priorImages += EnumerateInlines<LinkInline>(other.AstBlock).Count(l => l.IsImage);
                if (other.AstBlock is DetailsBlock)
                {
                    priorDetails++;
                }
                if (other.AstBlock is ContainerBlock container)
                {
                    priorDetails += container.Descendants<DetailsBlock>().Count();
                }
            }
        }
        context.ImageOccurrenceIndex = priorImages;
        context.DetailsOccurrenceIndex = priorDetails;
        context.IsFirstFootnoteBlock = sourceBlock.Kind == MarkdownBlockKind.Footnote &&
            (sourceBlock.Index == 0 || snapshot.Blocks[sourceBlock.Index - 1].Kind != MarkdownBlockKind.Footnote);

        try
        {
            AddSingleBlock(sourceBlock.AstBlock, document.Blocks, context, imageWidth);
        }
        catch (Exception error)
        {
            var errPara = new Paragraph { Margin = new Thickness(0, 2, 0, 4) };
            errPara.Inlines.Add(new Run($"{Loc.Format("Str_Md_RenderHintFormat", error.Message)}\n") { FontSize = 12 });
            errPara.Inlines.Add(new Run(sourceBlock.RawMarkdown) { FontFamily = MonoFont, FontSize = 14 });
            errPara.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            document.Blocks.Add(errPara);
        }

        if (document.Blocks.Count == 0)
        {
            document.Blocks.Add(new Paragraph(new Run(sourceBlock.RawMarkdown))
            {
                Margin = new Thickness(0, 1, 0, 1)
            });
        }

        return document;
    }

    public static (IReadOnlyList<MarkdownOutlineItem> Outline, ProcessedLineMap LineMap) ParseOutlineOnly(string text, string? notePath = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ([], ProcessedLineMap.BuildIdentity(text));
        }

        var snapshot = SharedMarkdownParseCache.GetOrParse(notePath, text);
        return (snapshot.Outline, snapshot.LineMap);
    }

    internal static (string Processed, ProcessedLineMap LineMap) BreakLazyListLinesWithMap(string text)
    {
        if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0)
        {
            return (text, ProcessedLineMap.BuildIdentity(text));
        }

        // Split original text into logical lines while recording exact original character start/end offsets.
        var origLines = new List<string>();
        var origStarts = new List<int>();
        var origEnds = new List<int>();
        int pos = 0;
        while (pos <= text.Length)
        {
            int lineStart = pos;
            int lineEnd = pos;
            while (lineEnd < text.Length && text[lineEnd] is not ('\r' or '\n'))
            {
                lineEnd++;
            }

            origStarts.Add(lineStart);
            origEnds.Add(lineEnd);
            origLines.Add(text[lineStart..lineEnd]);

            if (lineEnd >= text.Length)
            {
                break;
            }

            pos = lineEnd + 1;
            if (text[lineEnd] == '\r' && pos < text.Length && text[pos] == '\n')
            {
                pos++;
            }
        }

        var result = new List<string>(origLines.Count + 4);
        var processedToOriginal = new List<int>(origLines.Count + 4);
        var processedStarts = new List<int>(origLines.Count + 4);
        int processedOffset = 0;

        void Emit(string lineText, int originalLineIndex)
        {
            processedStarts.Add(processedOffset);
            result.Add(lineText);
            processedToOriginal.Add(originalLineIndex);
            processedOffset += lineText.Length + 1; // +1 for '\n'
        }

        char fenceChar = '\0';
        int fenceLength = 0;
        int fenceBaseIndent = 0;
        bool inMathBlock = false;
        int? listContentIndent = null;

        for (int origIndex = 0; origIndex < origLines.Count; origIndex++)
        {
            string line = origLines[origIndex];
            int indent = CountIndent(line, out int firstNonSpace);
            var trimmed = line.AsSpan(firstNonSpace);

            if (fenceChar != '\0')
            {
                Emit(line, origIndex);
                if (indent <= fenceBaseIndent + 3 && IsClosingFence(trimmed, fenceChar, fenceLength))
                {
                    fenceChar = '\0';
                    fenceLength = 0;
                    fenceBaseIndent = 0;
                }
                continue;
            }

            if (inMathBlock)
            {
                Emit(line, origIndex);
                if (trimmed.TrimEnd().SequenceEqual("$$".AsSpan()))
                {
                    inMathBlock = false;
                }
                continue;
            }

            if (indent <= 3 && trimmed.TrimEnd().SequenceEqual("$$".AsSpan()))
            {
                if (listContentIndent is not null && indent < listContentIndent.Value)
                {
                    Emit("", origIndex);
                }
                listContentIndent = null;
                inMathBlock = true;
                Emit(line, origIndex);
                continue;
            }

            int maxFenceIndent = listContentIndent is int fenceListIndent ? fenceListIndent + 3 : 3;
            if (indent <= maxFenceIndent && TryOpeningFence(trimmed, out char openChar, out int openLength))
            {
                if (listContentIndent is not null && indent < listContentIndent.Value)
                {
                    Emit("", origIndex);
                    listContentIndent = null;
                    fenceBaseIndent = 0;
                }
                else
                {
                    fenceBaseIndent = listContentIndent ?? 0;
                }
                fenceChar = openChar;
                fenceLength = openLength;
                Emit(line, origIndex);
                continue;
            }

            if (trimmed.IsEmpty)
            {
                listContentIndent = null;
                Emit(line, origIndex);
                continue;
            }

            if (indent <= 3 && IsThematicBreak(trimmed))
            {
                listContentIndent = null;
                Emit(line, origIndex);
                continue;
            }

            bool canStartListItem = listContentIndent is null ? indent <= 3 : indent < listContentIndent.Value + 4;
            if (canStartListItem && TryListMarkerContentIndent(trimmed, indent, out int contentIndent))
            {
                listContentIndent = contentIndent;
                Emit(line, origIndex);
                continue;
            }

            if (listContentIndent is int requiredIndent && indent < requiredIndent)
            {
                Emit("", origIndex);
                listContentIndent = null;
            }

            Emit(line, origIndex);
        }

        var map = new ProcessedLineMap(
            origStarts.ToArray(),
            origEnds.ToArray(),
            processedToOriginal.ToArray(),
            processedStarts.ToArray());
        return (string.Join("\n", result), map);
    }

    private static int CountIndent(string line, out int firstNonSpace)
    {
        int indent = 0;
        int index = 0;
        while (index < line.Length)
        {
            if (line[index] == ' ')
                indent++;
            else if (line[index] == '\t')
                indent += 4 - (indent % 4);
            else
                break;
            index++;
        }

        firstNonSpace = index;
        return indent;
    }

    private static bool TryOpeningFence(ReadOnlySpan<char> trimmed, out char fenceChar, out int fenceLength)
    {
        fenceChar = '\0';
        fenceLength = 0;
        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
            return false;

        char marker = trimmed[0];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == marker)
            count++;
        if (count < 3)
            return false;
        if (marker == '`' && trimmed[count..].IndexOf('`') >= 0)
            return false;

        fenceChar = marker;
        fenceLength = count;
        return true;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> trimmed, char fenceChar, int fenceLength)
    {
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
            count++;
        if (count < fenceLength)
            return false;
        for (int i = count; i < trimmed.Length; i++)
        {
            if (trimmed[i] is not (' ' or '\t'))
                return false;
        }
        return true;
    }

    private static bool IsThematicBreak(ReadOnlySpan<char> trimmed)
    {
        if (trimmed.Length < 3 || trimmed[0] is not ('-' or '*' or '_'))
            return false;

        char marker = trimmed[0];
        int count = 0;
        foreach (char c in trimmed)
        {
            if (c == marker)
                count++;
            else if (c is not (' ' or '\t'))
                return false;
        }
        return count >= 3;
    }

    private static bool TryListMarkerContentIndent(ReadOnlySpan<char> trimmed, int indent, out int contentIndent)
    {
        contentIndent = 0;
        if (trimmed.IsEmpty)
            return false;

        if (trimmed[0] is '-' or '*' or '+')
        {
            if (trimmed.Length == 1)
            {
                contentIndent = indent + 2;
                return true;
            }
            if (trimmed[1] is ' ' or '\t')
            {
                int spaces = 0;
                int index = 1;
                while (index < trimmed.Length && trimmed[index] is ' ' or '\t')
                {
                    spaces += trimmed[index] == '\t' ? 4 : 1;
                    index++;
                }
                contentIndent = indent + 1 + (index == trimmed.Length ? 1 : Math.Min(spaces, 4));
                return true;
            }
            return false;
        }

        int digits = 0;
        while (digits < trimmed.Length && digits < 9 && char.IsAsciiDigit(trimmed[digits]))
            digits++;
        if (digits > 0 && digits < trimmed.Length && trimmed[digits] is '.' or ')')
        {
            int afterDelimiter = digits + 1;
            if (afterDelimiter == trimmed.Length)
            {
                contentIndent = indent + afterDelimiter + 1;
                return true;
            }
            if (trimmed[afterDelimiter] is ' ' or '\t')
            {
                int spaces = 0;
                int index = afterDelimiter;
                while (index < trimmed.Length && trimmed[index] is ' ' or '\t')
                {
                    spaces += trimmed[index] == '\t' ? 4 : 1;
                    index++;
                }
                contentIndent = indent + afterDelimiter + (index == trimmed.Length ? 1 : Math.Min(spaces, 4));
                return true;
            }
        }

        return false;
    }

    private static bool IsTaskListItem(ListItemBlock item) =>
        item.Count > 0 &&
        item[0] is ParagraphBlock { Inline.FirstChild: TaskList };

    private static void RecordAnchor(RenderContext context, MarkdownObject mdBlock, WpfBlock wpfBlock, bool isHeading = false)
    {
        if (context.SuppressAnchors)
        {
            return;
        }

        var range = context.LineMap.MapBlock(mdBlock);
        context.Anchors.Add(new ScrollSyncAnchor(
            range.StartLine,
            range.EndLine,
            range.StartOffset,
            range.EndOffset,
            wpfBlock,
            isHeading));
    }

    private void AddBlocks(ContainerBlock source, BlockCollection target, RenderContext context, double imageWidth)
    {
        foreach (var block in source)
        {
            AddSingleBlock(block, target, context, imageWidth);
        }
    }

    private void AddSingleBlock(Markdig.Syntax.Block block, BlockCollection target, RenderContext context, double imageWidth)
    {
        try
        {
            switch (block)
            {
                case HeadingBlock { IsSetext: true, Level: 2, HeaderCharCount: 1 or 2 } shortUnderline:
                    var textWithDash = NewParagraph();
                    AddInlines(shortUnderline.Inline, textWithDash.Inlines, context, imageWidth);
                    textWithDash.Inlines.Add(new LineBreak());
                    textWithDash.Inlines.Add(new Run(new string('-', shortUnderline.HeaderCharCount)));
                    target.Add(textWithDash);
                    RecordAnchor(context, shortUnderline, textWithDash);
                    break;
                case HeadingBlock heading:
                    var title = new Paragraph
                    {
                        FontSize = heading.Level switch { 1 => 29, 2 => 23, 3 => 19, 4 => 18, 5 => 17, _ => 16 },
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 9, 0, 8)
                    };
                    AddInlines(heading.Inline, title.Inlines, context, imageWidth);
                    target.Add(title);
                    RecordAnchor(context, heading, title, isHeading: true);
                    break;
                case ParagraphBlock paragraph:
                    if (IsTocParagraph(paragraph))
                    {
                        var tocBlock = RenderTocBlock(context);
                        target.Add(tocBlock);
                        RecordAnchor(context, paragraph, tocBlock);
                        break;
                    }
                    if (paragraph.Inline is { FirstChild: MathInline { DelimiterCount: >= 2 } soloMath, LastChild: MathInline } &&
                        ReferenceEquals(soloMath, paragraph.Inline.LastChild))
                    {
                        var displayMath = RenderDisplayMath(soloMath.Content.ToString(), context);
                        target.Add(displayMath);
                        RecordAnchor(context, paragraph, displayMath);
                        break;
                    }
                    var body = NewParagraph();
                    AddInlines(paragraph.Inline, body.Inlines, context, imageWidth);
                    target.Add(body);
                    RecordAnchor(context, paragraph, body);
                    break;
                case CustomContainer callout:
                    var calloutBlock = RenderCallout(callout, context, imageWidth);
                    target.Add(calloutBlock);
                    RecordAnchor(context, callout, calloutBlock);
                    break;
                case DetailsBlock details:
                    var detailsBlock = RenderDetails(details, context, imageWidth);
                    target.Add(detailsBlock);
                    RecordAnchor(context, details, detailsBlock);
                    break;
                case DetailsSummaryBlock:
                    break;
                case MathBlock mathBlock:
                    var mathContainer = RenderDisplayMath(mathBlock.Lines.ToString(), context);
                    target.Add(mathContainer);
                    RecordAnchor(context, mathBlock, mathContainer);
                    break;
                case CodeBlock code:
                    var codeBlock = RenderCode(code, context);
                    target.Add(codeBlock);
                    RecordAnchor(context, code, codeBlock);
                    break;
                case ListBlock { IsOrdered: false, BulletType: '-', Count: 1 } marker
                    when marker[0] is ListItemBlock { Count: 0 }:
                    var dash = NewParagraph();
                    dash.Inlines.Add(new Run("-"));
                    target.Add(dash);
                    RecordAnchor(context, marker, dash);
                    break;
                case ListBlock list:
                    bool isTaskList = !list.IsOrdered && list.OfType<ListItemBlock>().Any(IsTaskListItem);
                    string listBodyBrush = context.QuoteDepth > 0 ? "Muted" : "Ink";
                    var renderedList = new WpfList
                    {
                        MarkerStyle = list.IsOrdered
                            ? TextMarkerStyle.Decimal
                            : isTaskList ? TextMarkerStyle.None : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 0, 0, 9),
                        Padding = new Thickness(isTaskList ? 12 : 24, 0, 0, 0)
                    };
                    if (list.IsOrdered)
                    {
                        // WPF draws Decimal list markers using the List element's Foreground and FontWeight.
                        renderedList.SetResourceReference(TextElement.ForegroundProperty, "ListNumber");
                        renderedList.FontWeight = FontWeights.SemiBold;
                        if (int.TryParse(list.OrderedStart, out int start))
                        {
                            renderedList.StartIndex = Math.Max(1, start);
                        }
                    }
                    else
                    {
                        renderedList.SetResourceReference(TextElement.ForegroundProperty, listBodyBrush);
                        renderedList.FontWeight = FontWeights.Normal;
                    }

                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        var listItem = new ListItem();
                        if (list.IsOrdered)
                        {
                            listItem.SetResourceReference(TextElement.ForegroundProperty, listBodyBrush);
                            listItem.FontWeight = FontWeights.Normal;
                        }
                        AddBlocks(item, listItem.Blocks, context, Math.Max(MinImageWidth, imageWidth - 28));
                        if (listItem.Blocks.Count == 0)
                        {
                            var emptyP = NewParagraph();
                            listItem.Blocks.Add(emptyP);
                            RecordAnchor(context, item, emptyP);
                        }
                        renderedList.ListItems.Add(listItem);
                    }

                    target.Add(renderedList);
                    break;
                case QuoteBlock quote:
                    var quoteSection = new Section
                    {
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(12, 2, 4, 1),
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    quoteSection.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                    quoteSection.SetResourceReference(Section.BorderBrushProperty, "Divider");
                    context.QuoteDepth++;
                    try
                    {
                        AddBlocks(quote, quoteSection.Blocks, context, Math.Max(MinImageWidth, imageWidth - 20));
                    }
                    finally
                    {
                        context.QuoteDepth--;
                    }
                    target.Add(quoteSection);
                    break;
                case ThematicBreakBlock hr:
                    var rule = new Paragraph
                    {
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        FontSize = 1,
                        Margin = new Thickness(0, 8, 0, 10)
                    };
                    rule.SetResourceReference(Paragraph.BorderBrushProperty, "Divider");
                    target.Add(rule);
                    RecordAnchor(context, hr, rule);
                    break;
                case MdTable table:
                    var wpfTable = RenderTable(table, context, imageWidth);
                    target.Add(wpfTable);
                    RecordAnchor(context, table, wpfTable);
                    break;
                case FootnoteGroup footnoteGroup:
                    var fnSection = RenderFootnoteGroup(footnoteGroup, context, imageWidth);
                    target.Add(fnSection);
                    break;
                case Footnote singleFootnote:
                    var singleFnSection = RenderSingleFootnote(singleFootnote, context, imageWidth);
                    target.Add(singleFnSection);
                    break;
            }
        }
        catch
        {
            // Requirement 5.9: Isolate any single block failure so the rest of the document remains visible.
            var fallback = NewParagraph();
            var range = context.LineMap.MapBlock(block);
            int start = Math.Clamp(range.StartOffset, 0, context.OriginalText.Length);
            int end = Math.Clamp(range.EndOffset, start, context.OriginalText.Length);
            fallback.Inlines.Add(new Run(context.OriginalText[start..end]));
            target.Add(fallback);
        }
    }

    private static bool IsTocParagraph(ParagraphBlock paragraph)
    {
        if (paragraph.Inline is null || paragraph.Inline.FirstChild is null)
        {
            return false;
        }

        // Markdig splits "[" as a separate LiteralInline when no matching link destination follows.
        var sb = new System.Text.StringBuilder(8);
        for (var child = paragraph.Inline.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not LiteralInline lit)
            {
                return false;
            }
            sb.Append(lit.Content.AsSpan());
            if (sb.Length > 32)
            {
                return false;
            }
        }

        return sb.ToString().Trim().Equals("[TOC]", StringComparison.OrdinalIgnoreCase);
    }

    private static WpfBlock RenderTocBlock(RenderContext context)
    {
        var stack = new StackPanel { Margin = new Thickness(0) };

        var header = new TextBlock
        {
            Text = Loc.Get("Str_Md_TocTitle"),
            FontFamily = UiFont,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        stack.Children.Add(header);

        if (context.Outline.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = Loc.Get("Str_Md_TocEmpty"),
                FontFamily = UiFont,
                FontSize = 14
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            stack.Children.Add(empty);
        }
        else
        {
            int minLevel = context.Outline.Min(h => h.Level);
            foreach (var item in context.Outline)
            {
                int indentLevel = Math.Max(0, item.Level - minLevel);
                var tb = new TextBlock
                {
                    FontFamily = UiFont,
                    FontSize = 14.5,
                    Margin = new Thickness(indentLevel * 16, 2, 0, 2),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var link = new Hyperlink(new Run(item.Title))
                {
                    TextDecorations = null,
                    Cursor = Cursors.Hand
                };
                link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                var captured = item;
                link.Click += (_, e) =>
                {
                    e.Handled = true;
                    context.OnHeadingSelected?.Invoke(captured);
                };
                tb.Inlines.Add(link);
                stack.Children.Add(tb);
            }
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16, 12, 16, 12),
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "SubtlePanel");

        return new BlockUIContainer(card)
        {
            Margin = new Thickness(0, 4, 0, 12)
        };
    }

    private WpfBlock RenderCallout(CustomContainer container, RenderContext context, double imageWidth)
    {
        string kind = (container.Info ?? "").Trim().ToLowerInvariant();
        bool isKnownKind = kind is "note" or "warning" or "info";
        bool isClosed = container.ClosingFencedCharCount >= container.OpeningFencedCharCount && container.ClosingFencedCharCount >= 3;

        // Requirement 4.5.4: Preserve original raw text when unclosed or unrecognized.
        if (!isKnownKind || !isClosed)
        {
            // Keep image occurrence index aligned with Markdig's AST for subsequent blocks.
            context.ImageOccurrenceIndex += EnumerateInlines<LinkInline>(container).Count(l => l.IsImage);
            var rawPara = NewParagraph();
            var range = context.LineMap.MapBlock(container);
            int start = Math.Clamp(range.StartOffset, 0, context.OriginalText.Length);
            int end = Math.Clamp(range.EndOffset, start, context.OriginalText.Length);
            string raw = context.OriginalText[start..end];
            string[] rawLines = raw.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < rawLines.Length; i++)
            {
                if (i > 0) rawPara.Inlines.Add(new LineBreak());
                rawPara.Inlines.Add(new Run(rawLines[i]));
            }
            return rawPara;
        }

        (string title, string icon, string bgKey, string borderKey) = kind switch
        {
            "warning" => (Loc.Get("Str_Md_CalloutWarning"), "⚠", "CalloutWarningBg", "CalloutWarningBorder"),
            "info" => (Loc.Get("Str_Md_CalloutInfo"), "ℹ", "CalloutInfoBg", "CalloutInfoBorder"),
            _ => (Loc.Get("Str_Md_CalloutNote"), "✎", "CalloutNoteBg", "CalloutNoteBorder")
        };

        var section = new Section
        {
            BorderThickness = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(14, 10, 14, 6),
            Margin = new Thickness(0, 4, 0, 12)
        };
        section.SetResourceReference(TextElement.BackgroundProperty, bgKey);
        section.SetResourceReference(Section.BorderBrushProperty, borderKey);

        var titlePara = new Paragraph
        {
            FontWeight = FontWeights.SemiBold,
            FontSize = 15.5,
            Margin = new Thickness(0, 0, 0, 6)
        };
        titlePara.SetResourceReference(TextElement.ForegroundProperty, borderKey);
        titlePara.Inlines.Add(new Run($"{icon}  {title}"));
        section.Blocks.Add(titlePara);

        AddBlocks(container, section.Blocks, context, Math.Max(MinImageWidth, imageWidth - 36));
        return section;
    }

    private WpfBlock RenderDetails(DetailsBlock details, RenderContext context, double imageWidth)
    {
        if (!details.IsClosed)
        {
            context.ImageOccurrenceIndex += EnumerateInlines<LinkInline>(details).Count(l => l.IsImage);
            var rawPara = NewParagraph();
            var range = context.LineMap.MapBlock(details);
            int start = Math.Clamp(range.StartOffset, 0, context.OriginalText.Length);
            int end = Math.Clamp(range.EndOffset, start, context.OriginalText.Length);
            string raw = context.OriginalText[start..end];
            string[] rawLines = raw.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < rawLines.Length; i++)
            {
                if (i > 0) rawPara.Inlines.Add(new LineBreak());
                rawPara.Inlines.Add(new Run(rawLines[i]));
            }
            return rawPara;
        }

        int occurrence = context.DetailsOccurrenceIndex++;
        DetailsSummaryBlock? summaryBlock = null;
        foreach (var child in details)
        {
            if (child is DetailsSummaryBlock sb)
            {
                summaryBlock = sb;
                break;
            }
        }

        string summaryKeyText = summaryBlock is not null
            ? MarkdownOutline.ExtractPlainTitle(summaryBlock.Inline)
            : "";
        string stateKey = $"{occurrence}:{(details.IsOpenByDefault ? 1 : 0)}:{summaryKeyText}";
        bool isExpanded = _detailsExpandedStates.TryGetValue(stateKey, out bool savedExpanded)
            ? savedExpanded
            : details.IsOpenByDefault;

        var chevronRotate = new RotateTransform(isExpanded ? 90 : 0);
        var chevron = new WpfPath
        {
            Data = Geometry.Parse("M 4,2.5 L 9.5,7 L 4,11.5"),
            Width = 14,
            Height = 14,
            StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = chevronRotate,
            IsHitTestVisible = false
        };
        chevron.SetResourceReference(Shape.StrokeProperty, "Muted");

        var summaryText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 15.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        summaryText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

        if (summaryBlock?.Inline is not null)
        {
            AddInlines(summaryBlock.Inline, summaryText.Inlines, context, Math.Max(MinImageWidth, imageWidth - 64));
            TrimBoundaryWhitespaceInlines(summaryText.Inlines);
        }
        if (summaryText.Inlines.Count == 0)
        {
            summaryText.Inlines.Add(new Run(Loc.Get("Str_Md_DetailsDefaultSummary")));
        }

        var toggleContent = new Grid();
        toggleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toggleContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(chevron, 0);
        Grid.SetColumn(summaryText, 1);
        toggleContent.Children.Add(chevron);
        toggleContent.Children.Add(summaryText);

        var toggleButton = new ToggleButton
        {
            IsChecked = isExpanded,
            Content = toggleContent,
            Focusable = false,
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = isExpanded ? Loc.Get("Str_Md_ClickToCollapse") : Loc.Get("Str_Md_ClickToExpand"),
            Template = CreateFlatToggleButtonTemplate()
        };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(toggleButton, 0);
        headerGrid.Children.Add(toggleButton);

        if (context.ShowDetailsEditHint)
        {
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var editLabel = new TextBlock
            {
                Text = Loc.Get("Str_Md_Edit"),
                FontFamily = UiFont,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            editLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

            var editPillStyle = new Style(typeof(Border));
            editPillStyle.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent));
            editPillStyle.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Divider")));
            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("ControlHover")));
            editPillStyle.Triggers.Add(hoverTrigger);

            // Not a ButtonBase so clicking it in InstantRender mode enters block source editing directly.
            var editPill = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(4, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("Str_Md_EditDetailsTooltip"),
                Style = editPillStyle,
                Child = editLabel
            };
            Grid.SetColumn(editPill, 1);
            headerGrid.Children.Add(editPill);
        }

        // Render child body blocks inside an isolated FlowDocument so all Markdown elements work identically.
        var innerDoc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = UiFont,
            FontSize = 17,
            IsHyphenationEnabled = false
        };
        innerDoc.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        double innerWidth = Math.Max(MinImageWidth, imageWidth - 36);
        bool prevSuppressAnchors = context.SuppressAnchors;
        context.SuppressAnchors = true;
        try
        {
            foreach (var child in details)
            {
                if (ReferenceEquals(child, summaryBlock))
                {
                    continue;
                }
                AddSingleBlock(child, innerDoc.Blocks, context, innerWidth);
            }
        }
        finally
        {
            context.SuppressAnchors = prevSuppressAnchors;
        }

        Border? bodyBorder = null;
        if (innerDoc.Blocks.Count > 0)
        {
            var bodyViewer = new FlowDocumentScrollViewer
            {
                Document = innerDoc,
                IsToolBarVisible = false,
                IsSelectionEnabled = context.AllowTextSelection,
                Focusable = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Margin = new Thickness(0)
            };
            if (!context.AllowTextSelection)
            {
                bodyViewer.ContextMenu = null;
            }
            bodyViewer.PreviewMouseWheel += ForwardPreviewMouseWheel;

            bodyBorder = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(14, 10, 14, 4),
                Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed,
                Child = bodyViewer
            };
            bodyBorder.SetResourceReference(Border.BorderBrushProperty, "Divider");
            bodyBorder.SetResourceReference(Border.BackgroundProperty, "Panel");
        }

        void UpdateExpandedVisuals(bool expanded)
        {
            _detailsExpandedStates[stateKey] = expanded;
            chevronRotate.Angle = expanded ? 90 : 0;
            toggleButton.ToolTip = expanded ? Loc.Get("Str_Md_ClickToCollapse") : Loc.Get("Str_Md_ClickToExpand");
            if (bodyBorder is not null)
            {
                bodyBorder.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            }
            context.OnImageLayoutChanged?.Invoke();
        }

        toggleButton.Checked += (_, e) =>
        {
            e.Handled = true;
            UpdateExpandedVisuals(true);
        };
        toggleButton.Unchecked += (_, e) =>
        {
            e.Handled = true;
            UpdateExpandedVisuals(false);
        };

        var outerStack = new StackPanel();
        outerStack.Children.Add(headerGrid);
        if (bodyBorder is not null)
        {
            outerStack.Children.Add(bodyBorder);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = outerStack
        };
        card.SetResourceReference(Border.BackgroundProperty, "SubtlePanel");
        card.SetResourceReference(Border.BorderBrushProperty, "Divider");

        return new BlockUIContainer(card)
        {
            Margin = new Thickness(0, 4, 0, 12)
        };
    }

    private static ControlTemplate CreateFlatToggleButtonTemplate()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.Name = "ToggleHost";
        borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(12, 8, 10, 8));

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        borderFactory.AppendChild(presenter);

        var template = new ControlTemplate(typeof(ToggleButton))
        {
            VisualTree = borderFactory
        };
        var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("ControlHover"), "ToggleHost"));
        template.Triggers.Add(hoverTrigger);
        return template;
    }

    private static void TrimBoundaryWhitespaceInlines(InlineCollection inlines)
    {
        while (inlines.FirstInline is Run firstRun)
        {
            string trimmed = firstRun.Text.TrimStart();
            if (trimmed.Length == 0)
            {
                inlines.Remove(firstRun);
            }
            else
            {
                firstRun.Text = trimmed;
                break;
            }
        }

        while (inlines.LastInline is Run lastRun)
        {
            string trimmed = lastRun.Text.TrimEnd();
            if (trimmed.Length == 0)
            {
                inlines.Remove(lastRun);
            }
            else
            {
                lastRun.Text = trimmed;
                break;
            }
        }
    }

    private static BlockUIContainer RenderDisplayMath(string latex, RenderContext context)
    {
        var visual = LatexMathRenderer.RenderDisplay(
            latex,
            baseFontSize: 18,
            onCopied: _ => context.OnStatusNotice?.Invoke(Loc.Get("Str_Md_CopiedLatex")));
        return new BlockUIContainer(visual)
        {
            Margin = new Thickness(0, 2, 0, 6)
        };
    }

    private static BlockUIContainer RenderCode(CodeBlock code, RenderContext context)
    {
        string rawLang = code is FencedCodeBlock fence ? (fence.Info ?? "") : "";
        var (_, displayName) = CodeSyntaxHighlighter.NormalizeLanguage(rawLang);
        string rawCode = code.Lines.ToString().Replace("\r\n", "\n").Replace('\r', '\n');

        var header = new Grid
        {
            Margin = new Thickness(0)
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var langLabel = new TextBlock
        {
            Text = displayName,
            FontFamily = UiFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        langLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetColumn(langLabel, 0);
        header.Children.Add(langLabel);

        var copyText = new TextBlock
        {
            Text = Loc.Get("Str_Common_Copy"),
            FontFamily = UiFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        copyText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var copyButton = new Button
        {
            Content = copyText,
            Padding = new Thickness(8, 2, 8, 2),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            Focusable = false,
            ToolTip = Loc.Get("Str_Md_CopyCodeTooltip")
        };
        copyButton.SetResourceReference(Button.BorderBrushProperty, "Divider");
        copyButton.Click += (_, e) =>
        {
            e.Handled = true;
            try
            {
                Clipboard.SetText(rawCode.Replace("\n", Environment.NewLine));
                copyText.Text = Loc.Get("Str_Common_Copied");
                copyText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                context.OnStatusNotice?.Invoke(Loc.Get("Str_Md_CopiedCode"));
                var timer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1.5)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    copyText.Text = Loc.Get("Str_Common_Copy");
                    copyText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                };
                timer.Start();
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
            }
        };
        Grid.SetColumn(copyButton, 1);
        header.Children.Add(copyButton);

        var headerBorder = new Border
        {
            Padding = new Thickness(12, 6, 10, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header
        };
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "SubtleBorder");
        headerBorder.SetResourceReference(Border.BackgroundProperty, "EditorInset");

        // Body: line numbers + horizontally scrollable highlighted code
        CodeToken[][] highlightedLines;
        try
        {
            highlightedLines = CodeSyntaxHighlighter.HighlightLines(rawLang, rawCode);
        }
        catch
        {
            string[] fallbackLines = rawCode.Split('\n');
            highlightedLines = fallbackLines.Select(l => l.Length == 0 ? Array.Empty<CodeToken>() : [new CodeToken(CodeTokenKind.Plain, l)]).ToArray();
        }

        int lineCount = Math.Max(1, highlightedLines.Length);
        var lineNumSb = new System.Text.StringBuilder(lineCount * 4);
        for (int i = 1; i <= lineCount; i++)
        {
            if (i > 1) lineNumSb.Append('\n');
            lineNumSb.Append(i);
        }

        var lineNumbers = new TextBlock
        {
            Text = lineNumSb.ToString(),
            FontFamily = MonoFont,
            FontSize = 14.5,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = TextAlignment.Right,
            Padding = new Thickness(8, 8, 8, 8),
            IsHitTestVisible = false
        };
        lineNumbers.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var gutterBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = lineNumbers
        };
        gutterBorder.SetResourceReference(Border.BorderBrushProperty, "SubtleBorder");

        var codeBlock = new TextBlock
        {
            FontFamily = MonoFont,
            FontSize = 14.5,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.NoWrap,
            Padding = new Thickness(11, 8, 14, 8)
        };
        codeBlock.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

        for (int lineIdx = 0; lineIdx < highlightedLines.Length; lineIdx++)
        {
            if (lineIdx > 0)
            {
                codeBlock.Inlines.Add(new LineBreak());
            }

            var lineTokens = highlightedLines[lineIdx];
            if (lineTokens.Length == 0)
            {
                continue;
            }

            foreach (var token in lineTokens)
            {
                var run = new Run(token.Text);
                string? brushKey = token.Kind switch
                {
                    CodeTokenKind.Keyword => "CodeKeyword",
                    CodeTokenKind.Type => "CodeType",
                    CodeTokenKind.String => "CodeString",
                    CodeTokenKind.Number => "CodeNumber",
                    CodeTokenKind.Comment => "CodeComment",
                    CodeTokenKind.Function => "CodeFunction",
                    CodeTokenKind.Operator => "CodeOperator",
                    CodeTokenKind.Property => "CodeProperty",
                    _ => null
                };
                if (brushKey is not null)
                {
                    run.SetResourceReference(TextElement.ForegroundProperty, brushKey);
                    if (token.Kind == CodeTokenKind.Comment)
                    {
                        run.FontStyle = FontStyles.Italic;
                    }
                    else if (token.Kind == CodeTokenKind.Keyword)
                    {
                        run.FontWeight = FontWeights.SemiBold;
                    }
                }
                codeBlock.Inlines.Add(run);
            }
        }

        var codeScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = codeBlock
        };
        codeScroller.PreviewMouseWheel += ForwardPreviewMouseWheel;

        var bodyGrid = new Grid();
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(gutterBorder, 0);
        Grid.SetColumn(codeScroller, 1);
        bodyGrid.Children.Add(gutterBorder);
        bodyGrid.Children.Add(codeScroller);

        var outerStack = new StackPanel();
        outerStack.Children.Add(headerBorder);
        outerStack.Children.Add(bodyGrid);

        var card = new Border
        {
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(0),
            ClipToBounds = true,
            Child = outerStack
        };
        card.SetResourceReference(Border.BackgroundProperty, "EditorInset");

        return new BlockUIContainer(card)
        {
            Margin = new Thickness(0, 4, 0, 12)
        };
    }

    private static void ForwardPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject dep)
        {
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Shift && sender is ScrollViewer sv && sv.ScrollableWidth > 0.5)
        {
            sv.ScrollToHorizontalOffset(Math.Clamp(sv.HorizontalOffset - (e.Delta / 120.0) * 64.0, 0, sv.ScrollableWidth));
            e.Handled = true;
            return;
        }

        UIElement? ancestor = FindEnclosingUIElement(dep);
        if (ancestor is null)
        {
            return;
        }

        e.Handled = true;
        var routed = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender
        };
        ancestor.RaiseEvent(routed);
    }

    private static UIElement? FindEnclosingUIElement(DependencyObject start)
    {
        DependencyObject? current = start;
        while (current is not null)
        {
            DependencyObject? parent = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : current is ContentElement ce
                    ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(ce)
                    : LogicalTreeHelper.GetParent(current);
            if (parent is UIElement ui)
            {
                return ui;
            }
            current = parent;
        }

        return null;
    }

    private WpfBlock RenderTable(MdTable source, RenderContext context, double imageWidth)
    {
        try
        {
            var rows = source.OfType<MdTableRow>().ToList();
            if (rows.Count == 0)
            {
                return NewParagraph();
            }

            int colCount = source.ColumnDefinitions.Count > 0
                ? source.ColumnDefinitions.Count
                : rows.Max(r => r.OfType<MdTableCell>().Count());
            if (colCount <= 0)
            {
                return NewParagraph();
            }

            var grid = new Grid();
            double maxCellWidth = colCount <= 3 ? Math.Max(180, (imageWidth - 24) / colCount) : 260;
            for (int c = 0; c < colCount; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = GridLength.Auto,
                    MinWidth = 64
                });
            }

            for (int r = 0; r < rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var mdRow = rows[r];
                var cells = mdRow.OfType<MdTableCell>().ToList();

                for (int c = 0; c < colCount; c++)
                {
                    TextAlignment align = TextAlignment.Left;
                    if (c < source.ColumnDefinitions.Count)
                    {
                        align = source.ColumnDefinitions[c].Alignment switch
                        {
                            MdTableColumnAlign.Center => TextAlignment.Center,
                            MdTableColumnAlign.Right => TextAlignment.Right,
                            _ => TextAlignment.Left
                        };
                    }

                    var tb = new TextBlock
                    {
                        FontFamily = UiFont,
                        FontSize = 15.5,
                        FontWeight = mdRow.IsHeader ? FontWeights.SemiBold : FontWeights.Normal,
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = align,
                        MaxWidth = maxCellWidth,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

                    if (c < cells.Count)
                    {
                        void RenderCellBlocks(MdTableCell mdCell, bool prependPipeSeparator)
                        {
                            if (prependPipeSeparator)
                            {
                                tb.Inlines.Add(new Run(" | "));
                            }
                            bool firstBlock = !prependPipeSeparator;
                            foreach (var block in mdCell)
                            {
                                if (!firstBlock && !prependPipeSeparator)
                                {
                                    tb.Inlines.Add(new LineBreak());
                                }
                                firstBlock = false;
                                prependPipeSeparator = false;

                                if (block is ParagraphBlock p)
                                {
                                    AddInlines(p.Inline, tb.Inlines, context, Math.Max(MinImageWidth, maxCellWidth - 16));
                                }
                                else if (block is LeafBlock leaf && leaf.Inline is not null)
                                {
                                    AddInlines(leaf.Inline, tb.Inlines, context, Math.Max(MinImageWidth, maxCellWidth - 16));
                                }
                            }
                        }

                        RenderCellBlocks(cells[c], prependPipeSeparator: false);

                        // If a body row had extra unescaped pipes beyond the header/delimiter column count,
                        // keep their text inside the last column instead of generating phantom headerless columns.
                        if (c == colCount - 1 && !mdRow.IsHeader && cells.Count > colCount)
                        {
                            for (int extra = colCount; extra < cells.Count; extra++)
                            {
                                RenderCellBlocks(cells[extra], prependPipeSeparator: true);
                            }
                        }
                    }

                    var cellBorder = new Border
                    {
                        BorderThickness = new Thickness(0, 0, c < colCount - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0),
                        Padding = new Thickness(10, 6, 10, 6),
                        Child = tb
                    };
                    cellBorder.SetResourceReference(Border.BackgroundProperty, mdRow.IsHeader ? "EditorInset" : "Panel");
                    cellBorder.SetResourceReference(Border.BorderBrushProperty, "Divider");

                    Grid.SetRow(cellBorder, r);
                    Grid.SetColumn(cellBorder, c);
                    grid.Children.Add(cellBorder);
                }
            }

            var tableFrame = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left,
                ClipToBounds = true,
                Child = grid
            };
            tableFrame.SetResourceReference(Border.BorderBrushProperty, "Divider");

            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Content = tableFrame
            };
            scroller.PreviewMouseWheel += ForwardPreviewMouseWheel;

            return new BlockUIContainer(scroller)
            {
                Margin = new Thickness(0, 4, 0, 12)
            };
        }
        catch
        {
            var fallback = NewParagraph();
            fallback.Inlines.Add(new Run(Loc.Get("Str_Md_TableRenderFailed")));
            return fallback;
        }
    }

    private void AddInlines(ContainerInline? source, InlineCollection target, RenderContext context, double imageWidth)
    {
        if (source is null)
        {
            return;
        }

        foreach (var inline in source)
        {
            switch (inline)
            {
                case TaskList taskList:
                    target.Add(RenderTaskCheckbox(taskList, context));
                    break;
                case FootnoteLink footnoteLink:
                    if (!footnoteLink.IsBackLink)
                    {
                        target.Add(RenderFootnoteLink(footnoteLink, context));
                    }
                    break;
                case MathInline mathInline:
                {
                    string latex = mathInline.Content.ToString();
                    FrameworkElement mathVisual = mathInline.DelimiterCount >= 2
                        ? LatexMathRenderer.RenderInline(latex, baseFontSize: 18, onCopied: _ => context.OnStatusNotice?.Invoke(Loc.Get("Str_Md_CopiedLatex")))
                        : LatexMathRenderer.RenderInline(latex, baseFontSize: 17, onCopied: _ => context.OnStatusNotice?.Invoke(Loc.Get("Str_Md_CopiedLatex")));
                    target.Add(new InlineUIContainer(mathVisual) { BaselineAlignment = BaselineAlignment.Center });
                    break;
                }
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    var codeRun = new Run(code.Content) { FontFamily = MonoFont };
                    codeRun.SetResourceReference(TextElement.BackgroundProperty, "EditorInset");
                    target.Add(codeRun);
                    break;
                case EmphasisInline emphasis:
                {
                    Span styled;
                    if (emphasis.DelimiterChar == '~')
                    {
                        styled = emphasis.DelimiterCount >= 2
                            ? new Span { TextDecorations = TextDecorations.Strikethrough }
                            : new Span { BaselineAlignment = BaselineAlignment.Subscript, FontSize = 12.5 };
                    }
                    else if (emphasis.DelimiterChar == '^')
                    {
                        styled = new Span { BaselineAlignment = BaselineAlignment.Superscript, FontSize = 12.5 };
                    }
                    else if (emphasis.DelimiterChar == '=')
                    {
                        styled = new Span();
                        styled.SetResourceReference(TextElement.BackgroundProperty, "MarkHighlight");
                        styled.SetResourceReference(TextElement.ForegroundProperty, "MarkHighlightInk");
                    }
                    else
                    {
                        styled = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                    }

                    AddInlines(emphasis, styled.Inlines, context, imageWidth);
                    target.Add(styled);
                    break;
                }
                case LineBreakInline:
                    target.Add(new LineBreak());
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case LinkInline { IsImage: true } image:
                    target.Add(RenderImage(image, context, imageWidth));
                    break;
                case LinkInline link:
                    if (CoursewareLinkParser.TryParseLinkUrl(link.Url, context.NotePath, context.LibraryRoot, out var coursewareTarget))
                    {
                        target.Add(RenderCoursewareLink(link, coursewareTarget, context, imageWidth));
                        break;
                    }
                    var label = new Span();
                    label.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    AddInlines(link, label.Inlines, context, imageWidth);
                    target.Add(label);
                    break;
                case AutolinkInline autoLink:
                    var url = new Run(autoLink.Url);
                    url.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    target.Add(url);
                    break;
                case ContainerInline container:
                    AddInlines(container, target, context, imageWidth);
                    break;
            }
        }
    }

    private static InlineUIContainer RenderCoursewareLink(
        LinkInline link,
        CoursewareLinkTarget target,
        RenderContext context,
        double availableWidth)
    {
        string displayText = ExtractPlainInlineText(link).Trim();
        if (displayText.Length == 0)
        {
            displayText = CoursewareLinkParser.FormatDefaultLabel(target.TargetPath, target.PageNumber);
        }

        string restBg = target.Exists ? "SecondaryFill" : "SubtlePanel";
        string fgKey = target.Exists ? "SecondaryAccent" : "Muted";

        var icon = new TextBlock
        {
            Text = "\uE723",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 5, 0),
            IsHitTestVisible = false
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, fgKey);

        var textBlock = new TextBlock
        {
            Text = displayText,
            FontFamily = UiFont,
            FontSize = 14.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(140, availableWidth - 48),
            IsHitTestVisible = false
        };
        textBlock.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        if (!target.Exists)
        {
            textBlock.TextDecorations = TextDecorations.Strikethrough;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(icon);
        row.Children.Add(textBlock);

        string sideLabel = context.CoursewareJumpSide == SplitPaneSide.Right
            ? Loc.Get("Str_Common_RightSide")
            : Loc.Get("Str_Common_LeftSide");
        string tooltip = target.Exists
            ? (target.PageNumber is >= 1
                ? Loc.Format("Str_Md_CoursewarePageTooltipFormat", target.FileName, target.PageNumber.Value, sideLabel)
                : Loc.Format("Str_Md_CoursewareTooltipFormat", target.FileName, sideLabel))
            : Loc.Format("Str_Md_CoursewareMissingTooltipFormat", target.FileName);

        var pill = new Border
        {
            Tag = "MyDesk.CoursewareLink",
            Child = row,
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 2, 10, 2),
            Margin = new Thickness(1, 1, 2, 1),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = tooltip
        };
        pill.SetResourceReference(Border.BackgroundProperty, restBg);

        pill.MouseEnter += (_, _) => pill.SetResourceReference(Border.BackgroundProperty, "ControlHover");
        pill.MouseLeave += (_, _) => pill.SetResourceReference(Border.BackgroundProperty, restBg);
        pill.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            context.OnCoursewareLinkOpen?.Invoke(target);
        };

        return new InlineUIContainer(pill) { BaselineAlignment = BaselineAlignment.Center };
    }

    private static string ExtractPlainInlineText(ContainerInline container)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var child in container)
        {
            switch (child)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.AsSpan());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
                case HtmlEntityInline entity:
                    sb.Append(entity.Transcoded.AsSpan());
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case ContainerInline nested:
                    sb.Append(ExtractPlainInlineText(nested));
                    break;
            }
        }
        return sb.ToString();
    }

    private static InlineUIContainer RenderTaskCheckbox(TaskList taskList, RenderContext context)
    {
        bool isChecked = taskList.Checked;
        var box = new Border
        {
            Tag = "MyDesk.TaskCheckbox",
            Width = 15,
            Height = 15,
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = context.OnTaskToggled is not null ? Cursors.Hand : Cursors.Arrow,
            IsHitTestVisible = context.OnTaskToggled is not null,
            ToolTip = context.OnTaskToggled is not null
                ? (isChecked ? Loc.Get("Str_Md_TaskMarkIncomplete") : Loc.Get("Str_Md_TaskMarkComplete"))
                : null
        };
        box.SetResourceReference(Border.BackgroundProperty, isChecked ? "Accent" : "Panel");
        box.SetResourceReference(Border.BorderBrushProperty, isChecked ? "Accent" : "Muted");

        if (isChecked)
        {
            var check = new WpfPath
            {
                Data = Geometry.Parse("M 3,7.2 L 5.8,10 L 11,4.2"),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            check.SetResourceReference(Shape.StrokeProperty, "OnAccent");
            box.Child = check;
        }

        if (context.OnTaskToggled is { } onToggle)
        {
            int sourceLine = context.LineMap.MapBlock(taskList).StartLine;
            box.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                onToggle(sourceLine, !isChecked);
            };
        }

        return new InlineUIContainer(box) { BaselineAlignment = BaselineAlignment.Center };
    }

    private static System.Windows.Documents.Inline RenderFootnoteLink(FootnoteLink link, RenderContext context)
    {
        string label = link.Footnote?.Label ?? link.Index.ToString();
        int order = link.Footnote?.Order > 0 ? link.Footnote.Order : link.Index;
        var hyperlink = new Hyperlink(new Run($"[{order}]"))
        {
            BaselineAlignment = BaselineAlignment.Superscript,
            FontSize = 12,
            TextDecorations = null,
            Cursor = Cursors.Hand,
            ToolTip = Loc.Format("Str_Md_JumpToFootnoteFormat", order)
        };
        hyperlink.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        context.FootnoteReturnTargets.TryAdd(label, hyperlink);
        hyperlink.Click += (_, e) =>
        {
            e.Handled = true;
            context.FootnoteReturnTargets[label] = hyperlink;
            if (context.FootnoteTargets.TryGetValue(label, out var target))
            {
                target.BringIntoView();
            }
            else
            {
                context.OnFootnoteNavigate?.Invoke(label);
            }
        };
        return hyperlink;
    }

    private Section RenderFootnoteGroup(FootnoteGroup group, RenderContext context, double imageWidth)
    {
        var section = new Section
        {
            Margin = new Thickness(0, 16, 0, 8),
            Padding = new Thickness(0, 10, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0),
            FontSize = 14.5
        };
        section.SetResourceReference(Section.BorderBrushProperty, "Divider");
        section.SetResourceReference(TextElement.ForegroundProperty, "Muted");

        foreach (var footnote in group.OfType<Footnote>())
        {
            string label = footnote.Label ?? footnote.Order.ToString();
            var para = new Paragraph
            {
                Margin = new Thickness(0, 2, 0, 6)
            };
            var numRun = new Run($"{footnote.Order}. ") { FontWeight = FontWeights.SemiBold };
            numRun.SetResourceReference(TextElement.ForegroundProperty, "ListNumber");
            para.Inlines.Add(numRun);

            var firstPara = RenderFootnoteBlocks(footnote, section, para, context, imageWidth, label, addBackLink: true);
            context.FootnoteTargets[label] = firstPara;
        }

        return section;
    }

    private Section RenderSingleFootnote(Footnote footnote, RenderContext context, double imageWidth)
    {
        var section = new Section
        {
            Margin = context.IsFirstFootnoteBlock ? new Thickness(0, 16, 0, 4) : new Thickness(0, 2, 0, 4),
            Padding = context.IsFirstFootnoteBlock ? new Thickness(0, 10, 0, 0) : new Thickness(0, 2, 0, 0),
            BorderThickness = context.IsFirstFootnoteBlock ? new Thickness(0, 1, 0, 0) : new Thickness(0),
            FontSize = 14.5
        };
        section.SetResourceReference(Section.BorderBrushProperty, "Divider");
        section.SetResourceReference(TextElement.ForegroundProperty, "Muted");

        string label = footnote.Label ?? footnote.Order.ToString();
        string prefix = footnote.Order > 0 ? $"{footnote.Order}. " : $"[^{label}]: ";
        var para = new Paragraph { Margin = new Thickness(0, 2, 0, 4) };
        var numRun = new Run(prefix) { FontWeight = FontWeights.SemiBold };
        numRun.SetResourceReference(TextElement.ForegroundProperty, "ListNumber");
        para.Inlines.Add(numRun);

        RenderFootnoteBlocks(footnote, section, para, context, imageWidth, label, addBackLink: context.OnFootnoteReturn is not null);
        return section;
    }

    private Paragraph RenderFootnoteBlocks(
        Footnote footnote,
        Section section,
        Paragraph initialPara,
        RenderContext context,
        double imageWidth,
        string label,
        bool addBackLink)
    {
        double innerWidth = Math.Max(MinImageWidth, imageWidth - 24);
        Paragraph? currentPara = initialPara;
        bool hasInlineContent = false;

        foreach (var block in footnote)
        {
            if (block is ParagraphBlock pb)
            {
                if (currentPara is null)
                {
                    currentPara = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
                    hasInlineContent = false;
                }
                else if (hasInlineContent)
                {
                    currentPara.Inlines.Add(new LineBreak());
                }

                AddInlines(pb.Inline, currentPara.Inlines, context, innerWidth);
                hasInlineContent = true;
            }
            else
            {
                if (currentPara is not null)
                {
                    section.Blocks.Add(currentPara);
                    currentPara = null;
                    hasInlineContent = false;
                }

                AddSingleBlock(block, section.Blocks, context, innerWidth);
            }
        }

        if (addBackLink)
        {
            var backLink = new Hyperlink(new Run("↩"))
            {
                TextDecorations = null,
                Cursor = Cursors.Hand,
                ToolTip = Loc.Get("Str_Md_BackToReference")
            };
            backLink.SetResourceReference(TextElement.ForegroundProperty, "Accent");
            backLink.Click += (_, e) =>
            {
                e.Handled = true;
                if (context.FootnoteReturnTargets.TryGetValue(label, out var citation))
                {
                    citation.BringIntoView();
                }
                else
                {
                    context.OnFootnoteReturn?.Invoke(label);
                }
            };

            if (currentPara is not null)
            {
                currentPara.Inlines.Add(new Run(" "));
                currentPara.Inlines.Add(backLink);
                section.Blocks.Add(currentPara);
            }
            else if (section.Blocks.LastBlock is Paragraph lastPara)
            {
                lastPara.Inlines.Add(new Run(" "));
                lastPara.Inlines.Add(backLink);
            }
            else
            {
                var tailPara = new Paragraph { Margin = new Thickness(0, 2, 0, 3) };
                tailPara.Inlines.Add(backLink);
                section.Blocks.Add(tailPara);
            }
        }
        else if (currentPara is not null)
        {
            section.Blocks.Add(currentPara);
        }

        return initialPara;
    }

    private System.Windows.Documents.Inline RenderImage(LinkInline image, RenderContext context, double availableWidth)
    {
        int occurrenceIndex = context.ImageOccurrenceIndex++;
        string alt = string.Concat(image.Descendants().OfType<LiteralInline>().Select(inline => inline.Content.ToString()));
        string? url = image.Url;
        double? savedWidth = image.GetData(HtmlImageWidthKey) as double?;

        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                string? path = LocalImagePath(url, context.NotePath);
                if (path is not null && File.Exists(path))
                {
                    BitmapImage bitmap = ReadImage(path);
                    double maxWidth = Math.Max(MinImageWidth, availableWidth);
                    double naturalWidth = Math.Max(1, bitmap.Width);
                    double initialWidth = savedWidth is > 0
                        ? Math.Clamp(savedWidth.Value, MinImageWidth, maxWidth)
                        : Math.Min(maxWidth, naturalWidth);

                    var container = BuildInteractiveImageContainer(
                        bitmap,
                        path,
                        url,
                        alt,
                        occurrenceIndex,
                        initialWidth,
                        maxWidth,
                        context.OnImageOpen,
                        context.OnImageResized,
                        context.OnImageDeleted);
                    if (context.OnImageLayoutChanged is { } onImgLayout)
                    {
                        container.Loaded += (_, _) => onImgLayout();
                        container.SizeChanged += (_, e) =>
                        {
                            if (e.HeightChanged)
                            {
                                onImgLayout();
                            }
                        };
                    }
                    return new InlineUIContainer(container) { BaselineAlignment = BaselineAlignment.Center };
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or ArgumentException or FormatException or NotSupportedException or FileFormatException)
            {
                // Keep the rest of the note visible when an image cannot be decoded.
            }
        }

        return RenderImageErrorPlaceholder(alt, url, occurrenceIndex, context.OnImageDeleted);
    }

    private static ContextMenu? BuildImageContextMenu(
        string? filePath,
        string alt,
        int occurrenceIndex,
        string rawUrl,
        Action<string, string>? onImageOpen,
        Action<int, string>? onImageDeleted)
    {
        if (onImageOpen is null && onImageDeleted is null)
        {
            return null;
        }

        var menu = new ContextMenu();
        if (onImageOpen is not null && !string.IsNullOrEmpty(filePath))
        {
            var openItem = new MenuItem { Header = Loc.Get("Str_Md_ViewFullImage") };
            openItem.Click += (_, _) => onImageOpen(filePath, alt);
            menu.Items.Add(openItem);
        }

        if (onImageDeleted is not null)
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }

            var deleteItem = new MenuItem { Header = Loc.Get("Str_Common_Delete") };
            deleteItem.SetResourceReference(FrameworkElement.StyleProperty, "DangerMenuItem");
            deleteItem.Click += (_, _) => onImageDeleted(occurrenceIndex, rawUrl);
            menu.Items.Add(deleteItem);
        }

        return menu.Items.Count > 0 ? menu : null;
    }

    private static FrameworkElement BuildInteractiveImageContainer(
        BitmapImage bitmap,
        string filePath,
        string rawUrl,
        string alt,
        int occurrenceIndex,
        double initialWidth,
        double maxWidth,
        Action<string, string>? onImageOpen,
        Action<int, string, int>? onImageResized,
        Action<int, string>? onImageDeleted)
    {
        double aspectRatio = bitmap.Height > 0 ? bitmap.Width / bitmap.Height : 1.0;

        var visual = new Image
        {
            Source = bitmap,
            Width = initialWidth,
            Stretch = Stretch.Uniform,
            Cursor = onImageOpen is not null ? Cursors.Hand : Cursors.Arrow,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(visual,
            alt.Length > 0 ? alt : System.IO.Path.GetFileName(filePath));

        var frameBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Child = visual
        };

        var root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 4),
            Background = Brushes.Transparent,
            ContextMenu = BuildImageContextMenu(filePath, alt, occurrenceIndex, rawUrl, onImageOpen, onImageDeleted)
        };
        root.Children.Add(frameBorder);

        if (onImageOpen is not null)
        {
            visual.ToolTip = Loc.Get("Str_Md_ImageTooltip");
            visual.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                onImageOpen(filePath, alt);
            };
        }

        if (onImageResized is not null)
        {
            var sizeText = new TextBlock
            {
                FontSize = 11,
                FontFamily = MonoFont
            };
            sizeText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

            var sizeBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = sizeText
            };
            sizeBadge.SetResourceReference(Border.BackgroundProperty, "Panel");
            sizeBadge.SetResourceReference(Border.BorderBrushProperty, "Divider");

            var leftHandle = CreateEdgeResizeThumb(HorizontalAlignment.Left, Cursors.SizeWE);
            var rightHandle = CreateEdgeResizeThumb(HorizontalAlignment.Right, Cursors.SizeWE);
            var cornerHandle = CreateCornerResizeThumb();

            bool isDragging = false;
            double dragStartWidth = initialWidth;
            double dragStartX = 0;

            void UpdateHoverVisuals(bool active)
            {
                double opacity = active ? 0.9 : 0.0;
                leftHandle.Opacity = opacity;
                rightHandle.Opacity = opacity;
                cornerHandle.Opacity = opacity;
                if (active)
                {
                    frameBorder.SetResourceReference(Border.BorderBrushProperty, "Divider");
                }
                else
                {
                    frameBorder.BorderBrush = Brushes.Transparent;
                }
            }

            void UpdateBadgeText(double currentWidth)
            {
                int w = (int)Math.Round(currentWidth);
                int h = Math.Max(1, (int)Math.Round(currentWidth / Math.Max(0.01, aspectRatio)));
                sizeText.Text = $"{w} × {h} px";
            }

            void WireResizeThumb(Thumb thumb, double directionSign)
            {
                thumb.DragStarted += (_, e) =>
                {
                    isDragging = true;
                    dragStartWidth = visual.Width;
                    var hostWindow = Window.GetWindow(root);
                    dragStartX = hostWindow is not null ? Mouse.GetPosition(hostWindow).X : 0;
                    UpdateHoverVisuals(true);
                    UpdateBadgeText(dragStartWidth);
                    sizeBadge.Visibility = Visibility.Visible;
                    e.Handled = true;
                };

                thumb.DragDelta += (_, e) =>
                {
                    var hostWindow = Window.GetWindow(root);
                    double nextWidth;
                    if (hostWindow is not null)
                    {
                        double dx = (Mouse.GetPosition(hostWindow).X - dragStartX) * directionSign;
                        nextWidth = Math.Clamp(dragStartWidth + dx, MinImageWidth, maxWidth);
                    }
                    else
                    {
                        nextWidth = Math.Clamp(visual.Width + e.HorizontalChange * directionSign, MinImageWidth, maxWidth);
                    }

                    visual.Width = nextWidth;
                    UpdateBadgeText(nextWidth);
                    e.Handled = true;
                };

                thumb.DragCompleted += (_, e) =>
                {
                    isDragging = false;
                    sizeBadge.Visibility = Visibility.Collapsed;
                    UpdateHoverVisuals(root.IsMouseOver);
                    e.Handled = true;

                    int finalWidth = (int)Math.Round(visual.Width);
                    if (!e.Canceled && Math.Abs(finalWidth - (int)Math.Round(dragStartWidth)) >= 2)
                    {
                        onImageResized(occurrenceIndex, rawUrl, finalWidth);
                    }
                };
            }

            WireResizeThumb(rightHandle, +1.0);
            WireResizeThumb(cornerHandle, +1.0);
            WireResizeThumb(leftHandle, -1.0);

            root.MouseEnter += (_, _) => UpdateHoverVisuals(true);
            root.MouseLeave += (_, _) =>
            {
                if (!isDragging)
                {
                    UpdateHoverVisuals(false);
                }
            };

            root.Children.Add(leftHandle);
            root.Children.Add(rightHandle);
            root.Children.Add(cornerHandle);
            root.Children.Add(sizeBadge);
        }

        return root;
    }

    private static Thumb CreateEdgeResizeThumb(HorizontalAlignment alignment, Cursor cursor)
    {
        var pill = new FrameworkElementFactory(typeof(Border));
        pill.SetValue(FrameworkElement.WidthProperty, 4.0);
        pill.SetValue(FrameworkElement.HeightProperty, 32.0);
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        pill.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
        pill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        pill.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var hitArea = new FrameworkElementFactory(typeof(Grid));
        hitArea.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        hitArea.AppendChild(pill);

        return new Thumb
        {
            Width = 10,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = cursor,
            Opacity = 0,
            ToolTip = Loc.Get("Str_Md_ResizeEdgeTooltip"),
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = hitArea }
        };
    }

    private static Thumb CreateCornerResizeThumb()
    {
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(FrameworkElement.WidthProperty, 10.0);
        dot.SetValue(FrameworkElement.HeightProperty, 10.0);
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        dot.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        dot.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("Panel"));
        dot.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension("Accent"));
        dot.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
        dot.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 2, 2));

        var hitArea = new FrameworkElementFactory(typeof(Grid));
        hitArea.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        hitArea.AppendChild(dot);

        return new Thumb
        {
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Opacity = 0,
            ToolTip = Loc.Get("Str_Md_ResizeCornerTooltip"),
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = hitArea }
        };
    }

    private static InlineUIContainer RenderImageErrorPlaceholder(
        string alt,
        string? url,
        int occurrenceIndex,
        Action<int, string>? onImageDeleted)
    {
        string label = alt.Length > 0 ? alt
            : !string.IsNullOrWhiteSpace(url) ? System.IO.Path.GetFileName(url)
            : "";
        string message = label.Length > 0
            ? Loc.Format("Str_Md_ImageLoadFailedFormat", label)
            : Loc.Get("Str_Md_ImageLoadFailed");

        var text = new TextBlock
        {
            Text = message,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var card = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 3, 0, 3),
            Child = text,
            ContextMenu = BuildImageContextMenu(null, alt, occurrenceIndex, url ?? "", null, onImageDeleted)
        };
        card.SetResourceReference(Border.BackgroundProperty, "EditorInset");
        card.SetResourceReference(Border.BorderBrushProperty, "Divider");

        return new InlineUIContainer(card) { BaselineAlignment = BaselineAlignment.Center };
    }

    private static BitmapImage ReadImage(string path) =>
        SharedMarkdownImageCache.LoadSync(path);

    internal static string? LocalImagePath(string url, string? notePath)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return uri.IsFile && !uri.IsUnc ? uri.LocalPath : null;
        }

        string path = Uri.UnescapeDataString(url).Replace('/', System.IO.Path.DirectorySeparatorChar);
        if (System.IO.Path.IsPathRooted(path) || notePath is null)
        {
            return null;
        }

        return System.IO.Path.GetFullPath(path, System.IO.Path.GetDirectoryName(notePath)!);
    }

    private static Paragraph NewParagraph() => new() { Margin = new Thickness(0, 1, 0, 9) };

    private sealed class DetailsExtension : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline)
        {
            if (!pipeline.BlockParsers.Contains<DetailsBlockParser>())
            {
                pipeline.BlockParsers.Insert(0, new DetailsBlockParser());
            }
            if (!pipeline.BlockParsers.Contains<DetailsSummaryBlockParser>())
            {
                pipeline.BlockParsers.Insert(1, new DetailsSummaryBlockParser());
            }
        }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
        }
    }

    private sealed class DetailsBlockParser : BlockParser
    {
        public DetailsBlockParser()
        {
            OpeningCharacters = ['<'];
        }

        public override bool CanInterrupt(BlockProcessor processor, Markdig.Syntax.Block block) => true;

        public override BlockState TryOpen(BlockProcessor processor)
        {
            if (processor.IsCodeIndent)
            {
                return BlockState.None;
            }

            var line = processor.Line;
            if (line.Length < 9)
            {
                return BlockState.None;
            }

            var remaining = line.Text.AsSpan(line.Start, line.Length);
            if (!DetailsTagHelper.TryMatchDetailsOpenTag(remaining, out int openTagLen, out bool hasOpenAttr))
            {
                return BlockState.None;
            }

            int openStart = line.Start;
            int openEnd = openStart + openTagLen - 1;
            var afterOpen = remaining[openTagLen..];
            var afterOpenTrimmed = afterOpen.Trim();

            // Case 1: Single-line <details>...</details>
            if (DetailsTagHelper.TryFindTrailingDetailsCloseTag(afterOpen, out int closeRelStart, out int closeLen))
            {
                int closeEnd = openStart + openTagLen + closeRelStart + closeLen - 1;
                var details = new DetailsBlock(this)
                {
                    IsOpenByDefault = hasOpenAttr,
                    IsClosed = true,
                    Span = new SourceSpan(openStart, closeEnd),
                    Line = processor.LineIndex,
                    Column = processor.Column
                };

                int innerAbsStart = openStart + openTagLen;
                int innerAbsEnd = openStart + openTagLen + closeRelStart - 1;
                PopulateInlineDetailsContent(processor, details, line.Text, innerAbsStart, innerAbsEnd,
                    processor.Column + openTagLen);

                processor.NewBlocks.Push(details);
                return BlockState.BreakDiscard;
            }

            // Reject bare prose starting with <details> (unless followed only by whitespace or <summary...>).
            bool hasSameLineSummary = afterOpenTrimmed.Length > 0 &&
                DetailsTagHelper.TryMatchSummaryOpenTag(afterOpenTrimmed, out _);
            if (afterOpenTrimmed.Length > 0 && !hasSameLineSummary)
            {
                return BlockState.None;
            }

            // Ensure a matching </details> exists ahead so an unclosed <details> never swallows the rest of the document.
            if (!DetailsTagHelper.HasMatchingClosingDetailsAhead(line.Text, line.End + 1, processor.Column))
            {
                return BlockState.None;
            }

            var openedDetails = new DetailsBlock(this)
            {
                IsOpenByDefault = hasOpenAttr,
                IsClosed = false,
                Span = new SourceSpan(openStart, openEnd),
                Line = processor.LineIndex,
                Column = processor.Column
            };

            processor.NewBlocks.Push(openedDetails);

            if (afterOpenTrimmed.Length == 0)
            {
                return BlockState.ContinueDiscard;
            }

            // Advance past <details...> and whitespace, then restart indent so same-line <summary> parses cleanly.
            for (int i = 0; i < openTagLen; i++)
            {
                processor.NextChar();
            }
            while (processor.CurrentChar is ' ' or '\t')
            {
                processor.NextChar();
            }
            processor.RestartIndent();
            return BlockState.Continue;
        }

        public override BlockState TryContinue(BlockProcessor processor, Markdig.Syntax.Block block)
        {
            if (block is not DetailsBlock details)
            {
                return BlockState.None;
            }

            if (processor.IsBlankLine)
            {
                return BlockState.Continue;
            }

            // Never steal </details> from an open fenced code block, display math block, or nested <details>.
            if (HasOpenProtectedDescendant(processor, details))
            {
                return BlockState.Continue;
            }

            if (processor.IsCodeIndent)
            {
                return BlockState.Continue;
            }

            var line = processor.Line;
            var remaining = line.Text.AsSpan(line.Start, line.Length);

            // Standard standalone </details> closing line.
            if (DetailsTagHelper.TryMatchDetailsCloseTag(remaining, out int closeLen) &&
                remaining[closeLen..].IsWhiteSpace())
            {
                details.IsClosed = true;
                details.UpdateSpanEnd(line.Start + closeLen - 1);
                return BlockState.BreakDiscard;
            }

            // Also handle trailing </details> at the end of a line when not inside a multi-line summary.
            if (!HasOpenSummaryChild(processor, details) &&
                DetailsTagHelper.TryFindTrailingDetailsCloseTag(remaining, out int closeRelStart, out int trailCloseLen) &&
                !DetailsTagHelper.IsInsideBacktickSpan(remaining[..closeRelStart]))
            {
                int closeEnd = line.Start + closeRelStart + trailCloseLen - 1;
                PopulateInlineDetailsContent(processor, details, line.Text, line.Start,
                    line.Start + closeRelStart - 1, processor.Column);
                details.IsClosed = true;
                details.UpdateSpanEnd(closeEnd);
                return BlockState.BreakDiscard;
            }

            return BlockState.Continue;
        }

        private static bool HasOpenProtectedDescendant(BlockProcessor processor, DetailsBlock details)
        {
            Markdig.Syntax.Block? current = details.LastChild;
            while (current is not null && processor.IsOpen(current))
            {
                if (current is FencedCodeBlock or MathBlock or DetailsBlock)
                {
                    return true;
                }
                current = current is ContainerBlock container ? container.LastChild : null;
            }
            return false;
        }

        private static bool HasOpenSummaryChild(BlockProcessor processor, DetailsBlock details) =>
            details.LastChild is DetailsSummaryBlock sum && processor.IsOpen(sum);

        internal static void PopulateInlineDetailsContent(
            BlockProcessor processor,
            DetailsBlock details,
            string fullText,
            int absStart,
            int absEnd,
            int startColumn)
        {
            while (absStart <= absEnd && fullText[absStart] is ' ' or '\t')
            {
                absStart++;
                startColumn++;
            }
            while (absEnd >= absStart && fullText[absEnd] is ' ' or '\t')
            {
                absEnd--;
            }
            if (absStart > absEnd)
            {
                return;
            }

            var contentSpan = fullText.AsSpan(absStart, absEnd - absStart + 1);
            if (!details.HasSummary &&
                DetailsTagHelper.TryMatchSummaryOpenTag(contentSpan, out int sumOpenLen) &&
                DetailsTagHelper.TryFindSummaryCloseTag(contentSpan[sumOpenLen..], out int sumCloseRel, out int sumCloseLen))
            {
                var summaryParser = processor.Parsers.Find<DetailsSummaryBlockParser>();
                int sumStart = absStart;
                int sumEnd = absStart + sumOpenLen + sumCloseRel + sumCloseLen - 1;
                var summary = new DetailsSummaryBlock(summaryParser!)
                {
                    ProcessInlines = true,
                    IsClosed = true,
                    IsOpen = false,
                    Span = new SourceSpan(sumStart, sumEnd),
                    Line = processor.LineIndex,
                    Column = startColumn
                };

                int innerSumStart = absStart + sumOpenLen;
                int innerSumEnd = absStart + sumOpenLen + sumCloseRel - 1;
                if (innerSumStart <= innerSumEnd)
                {
                    var sumSlice = new StringSlice(fullText, innerSumStart, innerSumEnd);
                    summary.AppendLine(ref sumSlice, startColumn + sumOpenLen, processor.LineIndex,
                        processor.CurrentLineStartPosition, processor.TrackTrivia);
                }

                details.Add(summary);
                details.HasSummary = true;

                int consumed = sumOpenLen + sumCloseRel + sumCloseLen;
                absStart += consumed;
                startColumn += consumed;
                while (absStart <= absEnd && fullText[absStart] is ' ' or '\t')
                {
                    absStart++;
                    startColumn++;
                }
            }

            if (absStart <= absEnd)
            {
                var bodySlice = new StringSlice(fullText, absStart, absEnd);
                if (details.LastChild is ParagraphBlock openPara && processor.IsOpen(openPara))
                {
                    openPara.AppendLine(ref bodySlice, startColumn, processor.LineIndex,
                        processor.CurrentLineStartPosition, processor.TrackTrivia);
                    openPara.UpdateSpanEnd(absEnd);
                    openPara.IsOpen = false;
                }
                else
                {
                    var paraParser = processor.Parsers.Find<ParagraphBlockParser>();
                    var para = new ParagraphBlock(paraParser!)
                    {
                        ProcessInlines = true,
                        IsOpen = false,
                        Span = new SourceSpan(absStart, absEnd),
                        Line = processor.LineIndex,
                        Column = startColumn
                    };
                    para.AppendLine(ref bodySlice, startColumn, processor.LineIndex,
                        processor.CurrentLineStartPosition, processor.TrackTrivia);
                    details.Add(para);
                }
            }
        }
    }

    private sealed class DetailsSummaryBlockParser : BlockParser
    {
        public DetailsSummaryBlockParser()
        {
            OpeningCharacters = ['<'];
        }

        public override bool CanInterrupt(BlockProcessor processor, Markdig.Syntax.Block block) =>
            processor.CurrentContainer is DetailsBlock { HasSummary: false };

        public override BlockState TryOpen(BlockProcessor processor)
        {
            if (processor.IsCodeIndent || processor.CurrentContainer is not DetailsBlock { HasSummary: false } details)
            {
                return BlockState.None;
            }

            var line = processor.Line;
            if (line.Length < 9)
            {
                return BlockState.None;
            }

            var remaining = line.Text.AsSpan(line.Start, line.Length);
            if (!DetailsTagHelper.TryMatchSummaryOpenTag(remaining, out int openLen))
            {
                return BlockState.None;
            }

            int start = line.Start;
            int contentStart = start + openLen;
            var afterOpen = remaining[openLen..];

            var summary = new DetailsSummaryBlock(this)
            {
                ProcessInlines = true,
                Span = new SourceSpan(start, start + openLen - 1),
                Line = processor.LineIndex,
                Column = processor.Column
            };
            details.HasSummary = true;

            if (DetailsTagHelper.TryFindSummaryCloseTag(afterOpen, out int closeRel, out int closeLen))
            {
                int contentEnd = contentStart + closeRel - 1;
                int tagEnd = contentStart + closeRel + closeLen - 1;
                summary.IsClosed = true;
                summary.UpdateSpanEnd(tagEnd);
                if (contentStart <= contentEnd)
                {
                    var slice = new StringSlice(line.Text, contentStart, contentEnd);
                    summary.AppendLine(ref slice, processor.Column + openLen, processor.LineIndex,
                        processor.CurrentLineStartPosition, processor.TrackTrivia);
                }

                // Check for body text on the same line after </summary>.
                int afterCloseStart = tagEnd + 1;
                int afterCloseCol = processor.Column + openLen + closeRel + closeLen;
                while (afterCloseStart <= line.End && line.Text[afterCloseStart] is ' ' or '\t')
                {
                    afterCloseStart++;
                    afterCloseCol++;
                }

                if (afterCloseStart <= line.End)
                {
                    summary.IsOpen = false;
                    details.Add(summary);
                    var paraParser = processor.Parsers.Find<ParagraphBlockParser>();
                    var para = new ParagraphBlock(paraParser!)
                    {
                        ProcessInlines = true,
                        Span = new SourceSpan(afterCloseStart, line.End),
                        Line = processor.LineIndex,
                        Column = afterCloseCol
                    };
                    var trailSlice = new StringSlice(line.Text, afterCloseStart, line.End);
                    para.AppendLine(ref trailSlice, afterCloseCol, processor.LineIndex,
                        processor.CurrentLineStartPosition, processor.TrackTrivia);
                    processor.NewBlocks.Push(para);
                    return BlockState.ContinueDiscard;
                }

                processor.NewBlocks.Push(summary);
                return BlockState.BreakDiscard;
            }

            // Multi-line <summary>: keep open until </summary> line.
            if (contentStart <= line.End)
            {
                var slice = new StringSlice(line.Text, contentStart, line.End);
                summary.AppendLine(ref slice, processor.Column + openLen, processor.LineIndex,
                    processor.CurrentLineStartPosition, processor.TrackTrivia);
                summary.UpdateSpanEnd(line.End);
            }

            processor.NewBlocks.Push(summary);
            return BlockState.ContinueDiscard;
        }

        public override BlockState TryContinue(BlockProcessor processor, Markdig.Syntax.Block block)
        {
            if (block is not DetailsSummaryBlock summary)
            {
                return BlockState.None;
            }

            if (summary.IsClosed)
            {
                return BlockState.None;
            }

            var line = processor.Line;
            if (processor.IsBlankLine)
            {
                return BlockState.ContinueDiscard;
            }

            var remaining = line.Text.AsSpan(line.Start, line.Length);
            if (DetailsTagHelper.TryFindSummaryCloseTag(remaining, out int closeRel, out int closeLen))
            {
                int contentEnd = line.Start + closeRel - 1;
                int tagEnd = line.Start + closeRel + closeLen - 1;
                if (line.Start <= contentEnd)
                {
                    var slice = new StringSlice(line.Text, line.Start, contentEnd);
                    summary.AppendLine(ref slice, processor.Column, processor.LineIndex,
                        processor.CurrentLineStartPosition, processor.TrackTrivia);
                }
                summary.IsClosed = true;
                summary.UpdateSpanEnd(tagEnd);
                return BlockState.BreakDiscard;
            }

            var fullSlice = new StringSlice(line.Text, line.Start, line.End);
            summary.AppendLine(ref fullSlice, processor.Column, processor.LineIndex,
                processor.CurrentLineStartPosition, processor.TrackTrivia);
            summary.UpdateSpanEnd(line.End);
            return BlockState.ContinueDiscard;
        }
    }

    internal static class DetailsTagHelper
    {
        internal static bool TryMatchDetailsOpenTag(ReadOnlySpan<char> span, out int tagLength, out bool hasOpenAttr)
        {
            tagLength = 0;
            hasOpenAttr = false;
            if (span.Length < 9 || !span[..8].Equals("<details".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            char next = span[8];
            if (next == '>')
            {
                tagLength = 9;
                return true;
            }

            if (next is not (' ' or '\t'))
            {
                return false;
            }

            if (!TryFindTagEnd(span, 8, out int gtIndex))
            {
                return false;
            }

            hasOpenAttr = HasBooleanAttribute(span[8..gtIndex], "open");
            tagLength = gtIndex + 1;
            return true;
        }

        internal static bool TryMatchDetailsCloseTag(ReadOnlySpan<char> span, out int tagLength)
        {
            tagLength = 0;
            if (span.Length < 10 || !span[..9].Equals("</details".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int i = 9;
            while (i < span.Length && span[i] is ' ' or '\t')
            {
                i++;
            }

            if (i < span.Length && span[i] == '>')
            {
                tagLength = i + 1;
                return true;
            }

            return false;
        }

        internal static bool TryMatchSummaryOpenTag(ReadOnlySpan<char> span, out int tagLength)
        {
            tagLength = 0;
            if (span.Length < 9 || !span[..8].Equals("<summary".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            char next = span[8];
            if (next == '>')
            {
                tagLength = 9;
                return true;
            }

            if (next is not (' ' or '\t'))
            {
                return false;
            }

            if (!TryFindTagEnd(span, 8, out int gtIndex))
            {
                return false;
            }

            tagLength = gtIndex + 1;
            return true;
        }

        internal static bool TryFindSummaryCloseTag(ReadOnlySpan<char> span, out int tagStart, out int tagLength)
        {
            tagStart = -1;
            tagLength = 0;
            int search = 0;
            while (search < span.Length)
            {
                int idx = span[search..].IndexOf("</summary".AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    return false;
                }

                int pos = search + idx;
                int i = pos + 9;
                while (i < span.Length && span[i] is ' ' or '\t')
                {
                    i++;
                }

                if (i < span.Length && span[i] == '>')
                {
                    tagStart = pos;
                    tagLength = i - pos + 1;
                    return true;
                }

                search = pos + 9;
            }
            return false;
        }

        internal static bool TryFindTrailingDetailsCloseTag(ReadOnlySpan<char> span, out int tagStart, out int tagLength)
        {
            tagStart = -1;
            tagLength = 0;
            int trimmedEnd = span.Length;
            while (trimmedEnd > 0 && span[trimmedEnd - 1] is ' ' or '\t')
            {
                trimmedEnd--;
            }

            if (trimmedEnd < 10 || span[trimmedEnd - 1] != '>')
            {
                return false;
            }

            int i = trimmedEnd - 2;
            while (i >= 0 && span[i] is ' ' or '\t')
            {
                i--;
            }

            int closeStart = i - 8;
            if (closeStart < 0 || !span.Slice(closeStart, 9).Equals("</details".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            tagStart = closeStart;
            tagLength = trimmedEnd - closeStart;
            return true;
        }

        internal static bool IsInsideBacktickSpan(ReadOnlySpan<char> span)
        {
            int openRun = 0;
            int i = 0;
            while (i < span.Length)
            {
                if (span[i] == '\\' && openRun == 0 && i + 1 < span.Length)
                {
                    i += 2;
                    continue;
                }

                if (span[i] == '`')
                {
                    int run = 0;
                    while (i < span.Length && span[i] == '`')
                    {
                        run++;
                        i++;
                    }
                    if (openRun == 0) openRun = run;
                    else if (run == openRun) openRun = 0;
                    continue;
                }
                i++;
            }
            return openRun > 0;
        }

        internal static bool HasMatchingClosingDetailsAhead(string fullText, int searchStart, int openingColumn = 0)
        {
            int pos = Math.Clamp(searchStart, 0, fullText.Length);
            // Skip line break immediately following the opening line.
            if (pos < fullText.Length && fullText[pos] == '\r')
            {
                pos++;
            }
            if (pos < fullText.Length && fullText[pos] == '\n')
            {
                pos++;
            }

            int maxIndent = Math.Max(3, openingColumn + 3);
            int depth = 1;
            char fenceChar = '\0';
            int fenceLen = 0;
            bool inMath = false;

            while (pos < fullText.Length)
            {
                int lineEnd = pos;
                while (lineEnd < fullText.Length && fullText[lineEnd] is not ('\r' or '\n'))
                {
                    lineEnd++;
                }

                var rawLine = fullText.AsSpan(pos, lineEnd - pos);
                var effective = StripLeadingQuotesAndSpace(rawLine, out int indentCols);

                if (fenceChar != '\0')
                {
                    if (indentCols <= maxIndent && IsClosingFence(effective, fenceChar, fenceLen))
                    {
                        fenceChar = '\0';
                        fenceLen = 0;
                    }
                }
                else if (inMath)
                {
                    if (effective.TrimEnd().SequenceEqual("$$".AsSpan()))
                    {
                        inMath = false;
                    }
                }
                else if (indentCols <= maxIndent && effective.TrimEnd().SequenceEqual("$$".AsSpan()))
                {
                    inMath = true;
                }
                else if (indentCols <= maxIndent && TryOpeningFence(effective, out char fc, out int fl))
                {
                    fenceChar = fc;
                    fenceLen = fl;
                }
                else if (indentCols <= maxIndent && !effective.IsEmpty)
                {
                    if (TryMatchDetailsCloseTag(effective, out int closeLen) && effective[closeLen..].IsWhiteSpace())
                    {
                        depth--;
                        if (depth <= 0)
                        {
                            return true;
                        }
                    }
                    else if (TryMatchDetailsOpenTag(effective, out int openLen, out _))
                    {
                        var afterOpen = effective[openLen..];
                        var afterTrimmed = afterOpen.Trim();
                        bool closedSameLine = TryFindTrailingDetailsCloseTag(afterOpen, out _, out _);
                        bool validOpen = !closedSameLine &&
                            (afterTrimmed.IsEmpty || TryMatchSummaryOpenTag(afterTrimmed, out _));
                        if (validOpen)
                        {
                            depth++;
                        }
                    }
                    else if (TryFindTrailingDetailsCloseTag(effective, out int trailStart, out _) &&
                             !IsInsideBacktickSpan(effective[..trailStart]))
                    {
                        depth--;
                        if (depth <= 0)
                        {
                            return true;
                        }
                    }
                }

                pos = lineEnd;
                if (pos < fullText.Length && fullText[pos] == '\r') pos++;
                if (pos < fullText.Length && fullText[pos] == '\n') pos++;
            }

            return false;
        }

        internal static bool HasUnclosedDetails(string text)
        {
            int depth = 0;
            char fenceChar = '\0';
            int fenceLen = 0;
            bool inMath = false;
            int pos = 0;

            while (pos < text.Length)
            {
                int lineEnd = pos;
                while (lineEnd < text.Length && text[lineEnd] is not ('\r' or '\n'))
                {
                    lineEnd++;
                }

                var rawLine = text.AsSpan(pos, lineEnd - pos);
                var effective = StripLeadingQuotesAndSpace(rawLine, out int indentCols);

                if (fenceChar != '\0')
                {
                    if (indentCols <= 3 && IsClosingFence(effective, fenceChar, fenceLen))
                    {
                        fenceChar = '\0';
                        fenceLen = 0;
                    }
                }
                else if (inMath)
                {
                    if (effective.TrimEnd().SequenceEqual("$$".AsSpan()))
                    {
                        inMath = false;
                    }
                }
                else if (indentCols <= 3 && effective.TrimEnd().SequenceEqual("$$".AsSpan()))
                {
                    inMath = true;
                }
                else if (indentCols <= 3 && TryOpeningFence(effective, out char fc, out int fl))
                {
                    fenceChar = fc;
                    fenceLen = fl;
                }
                else if (indentCols <= 3 && !effective.IsEmpty)
                {
                    if (TryMatchDetailsCloseTag(effective, out int closeLen) && effective[closeLen..].IsWhiteSpace())
                    {
                        if (depth > 0) depth--;
                    }
                    else if (TryMatchDetailsOpenTag(effective, out int openLen, out _))
                    {
                        var afterOpen = effective[openLen..];
                        var afterTrimmed = afterOpen.Trim();
                        bool closedSameLine = TryFindTrailingDetailsCloseTag(afterOpen, out _, out _);
                        bool validOpen = !closedSameLine &&
                            (afterTrimmed.IsEmpty || TryMatchSummaryOpenTag(afterTrimmed, out _));
                        if (validOpen)
                        {
                            depth++;
                        }
                    }
                    else if (depth > 0 &&
                             TryFindTrailingDetailsCloseTag(effective, out int trailStart, out _) &&
                             !IsInsideBacktickSpan(effective[..trailStart]))
                    {
                        depth--;
                    }
                }

                pos = lineEnd;
                if (pos < text.Length && text[pos] == '\r') pos++;
                if (pos < text.Length && text[pos] == '\n') pos++;
            }

            return depth > 0;
        }

        private static ReadOnlySpan<char> StripLeadingQuotesAndSpace(ReadOnlySpan<char> line, out int indentCols)
        {
            int pos = 0;
            while (pos < line.Length)
            {
                int saved = pos;
                int spaces = 0;
                while (pos < line.Length && line[pos] == ' ' && spaces < 3)
                {
                    pos++;
                    spaces++;
                }
                if (pos < line.Length && line[pos] == '>')
                {
                    pos++;
                    if (pos < line.Length && line[pos] == ' ')
                    {
                        pos++;
                    }
                }
                else
                {
                    pos = saved;
                    break;
                }
            }

            int cols = 0;
            while (pos < line.Length)
            {
                if (line[pos] == ' ') cols++;
                else if (line[pos] == '\t') cols += 4 - (cols % 4);
                else break;
                pos++;
            }

            indentCols = cols;
            return line[pos..];
        }

        private static bool TryFindTagEnd(ReadOnlySpan<char> span, int startIndex, out int gtIndex)
        {
            char quote = '\0';
            for (int i = startIndex; i < span.Length; i++)
            {
                char c = span[i];
                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    gtIndex = i;
                    return true;
                }
            }
            gtIndex = -1;
            return false;
        }

        private static bool HasBooleanAttribute(ReadOnlySpan<char> attrs, string name)
        {
            int i = 0;
            while (i < attrs.Length)
            {
                while (i < attrs.Length && attrs[i] is ' ' or '\t' or '/')
                {
                    i++;
                }
                if (i >= attrs.Length)
                {
                    break;
                }

                int nameStart = i;
                while (i < attrs.Length && attrs[i] is not (' ' or '\t' or '=' or '/'))
                {
                    i++;
                }
                var attrName = attrs[nameStart..i];

                while (i < attrs.Length && attrs[i] is ' ' or '\t')
                {
                    i++;
                }

                if (i < attrs.Length && attrs[i] == '=')
                {
                    i++;
                    while (i < attrs.Length && attrs[i] is ' ' or '\t')
                    {
                        i++;
                    }
                    if (i < attrs.Length && attrs[i] is '"' or '\'')
                    {
                        char q = attrs[i++];
                        while (i < attrs.Length && attrs[i] != q)
                        {
                            i++;
                        }
                        if (i < attrs.Length) i++;
                    }
                    else
                    {
                        while (i < attrs.Length && attrs[i] is not (' ' or '\t'))
                        {
                            i++;
                        }
                    }
                }

                if (attrName.Equals(name.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }

    private sealed class HtmlImageExtension : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline)
        {
            if (!pipeline.InlineParsers.Contains<HtmlImageInlineParser>())
            {
                pipeline.InlineParsers.Insert(0, new HtmlImageInlineParser());
            }
            if (!pipeline.InlineParsers.Contains<HtmlBreakInlineParser>())
            {
                pipeline.InlineParsers.Insert(1, new HtmlBreakInlineParser());
            }
        }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
        }
    }

    private sealed class HtmlImageInlineParser : InlineParser
    {
        public HtmlImageInlineParser()
        {
            OpeningCharacters = ['<'];
        }

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            if (slice.CurrentChar != '<')
            {
                return false;
            }

            var span = slice.Text.AsSpan(slice.Start, slice.Length);
            if (!MarkdownImageHelper.TryParseHtmlImageTag(span, out var tag))
            {
                return false;
            }

            int spanStart = processor.GetSourcePosition(slice.Start, out int line, out int column);
            int spanEnd = processor.GetSourcePosition(slice.Start + tag.Length - 1, out _, out _);

            var image = new LinkInline(tag.Src, tag.Title)
            {
                IsImage = true,
                Span = new SourceSpan(spanStart, spanEnd),
                Line = line,
                Column = column
            };

            if (tag.Width is double width)
            {
                image.SetData(HtmlImageWidthKey, width);
            }

            if (tag.Alt.Length > 0)
            {
                image.AppendChild(new LiteralInline(tag.Alt));
            }

            slice.Start += tag.Length;
            processor.Inline = image;
            return true;
        }
    }

    private sealed class HtmlBreakInlineParser : InlineParser
    {
        public HtmlBreakInlineParser()
        {
            OpeningCharacters = ['<'];
        }

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            if (slice.CurrentChar != '<')
            {
                return false;
            }

            var span = slice.Text.AsSpan(slice.Start, slice.Length);
            int len = 0;
            if (span.StartsWith("<br>".AsSpan(), StringComparison.OrdinalIgnoreCase)) len = 4;
            else if (span.StartsWith("<br/>".AsSpan(), StringComparison.OrdinalIgnoreCase)) len = 5;
            else if (span.StartsWith("<br />".AsSpan(), StringComparison.OrdinalIgnoreCase)) len = 6;
            if (len == 0)
            {
                return false;
            }

            int spanStart = processor.GetSourcePosition(slice.Start, out int line, out int column);
            int spanEnd = processor.GetSourcePosition(slice.Start + len - 1, out _, out _);
            processor.Inline = new LineBreakInline
            {
                IsHard = true,
                Span = new SourceSpan(spanStart, spanEnd),
                Line = line,
                Column = column
            };
            slice.Start += len;
            return true;
        }
    }

    private sealed class StrictMathExtension : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline)
        {
            if (!pipeline.BlockParsers.Contains<MathBlockParser>())
            {
                pipeline.BlockParsers.Insert(0, new MathBlockParser());
            }

            if (!pipeline.InlineParsers.Contains<StrictMathInlineParser>())
            {
                pipeline.InlineParsers.Insert(0, new StrictMathInlineParser());
            }
        }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
        }
    }

    private sealed class StrictMathInlineParser : InlineParser
    {
        public StrictMathInlineParser()
        {
            OpeningCharacters = ['$'];
        }

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            char beforeOpen = slice.PeekCharExtra(-1);
            if (slice.CurrentChar != '$' || beforeOpen == '$')
            {
                return false;
            }

            int startPos = slice.Start;
            int delimiterCount = 0;
            while (slice.CurrentChar == '$')
            {
                delimiterCount++;
                slice.NextChar();
            }

            if (delimiterCount > 2)
            {
                slice.Start = startPos;
                return false;
            }

            int contentStart = slice.Start;
            if (contentStart > slice.End)
            {
                slice.Start = startPos;
                return false;
            }

            // Pandoc single-$ rule: opening $ cannot be followed by whitespace or immediately preceded by ASCII alphanumeric.
            if (delimiterCount == 1 && (char.IsWhiteSpace(slice.CurrentChar) || char.IsAsciiLetterOrDigit(beforeOpen)))
            {
                slice.Start = startPos;
                return false;
            }

            int search = contentStart;
            while (search <= slice.End)
            {
                char c = slice.Text[search];
                if (c == '\\' && search + 1 <= slice.End)
                {
                    search += 2;
                    continue;
                }

                if (c == '$')
                {
                    int closeCount = 0;
                    int closeStart = search;
                    while (search <= slice.End && slice.Text[search] == '$')
                    {
                        closeCount++;
                        search++;
                    }

                    if (closeCount == delimiterCount && closeStart > contentStart)
                    {
                        // Pandoc single-$ rule: closing $ cannot be preceded by whitespace or followed by ASCII digit.
                        if (delimiterCount == 1)
                        {
                            char beforeClose = slice.Text[closeStart - 1];
                            char afterClose = search <= slice.End ? slice.Text[search] : '\0';
                            if (char.IsWhiteSpace(beforeClose) || char.IsAsciiDigit(afterClose))
                            {
                                // Unescaped $ cannot appear inside single-$ inline math; abort this candidate.
                                break;
                            }
                        }

                        int spanStart = processor.GetSourcePosition(startPos, out int line, out int column);
                        int spanEnd = processor.GetSourcePosition(search - 1, out _, out _);
                        processor.Inline = new MathInline
                        {
                            Delimiter = '$',
                            DelimiterCount = delimiterCount,
                            Content = new StringSlice(slice.Text, contentStart, closeStart - 1),
                            Span = new SourceSpan(spanStart, spanEnd),
                            Line = line,
                            Column = column
                        };
                        slice.Start = search;
                        return true;
                    }

                    // Never let a single-$ candidate skip across $$ / $$$ runs (or $$ skip across $$$).
                    if (delimiterCount == 1 || closeCount > delimiterCount)
                    {
                        break;
                    }
                    continue;
                }

                search++;
            }

            slice.Start = startPos;
            return false;
        }
    }
}
