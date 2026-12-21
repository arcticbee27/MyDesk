using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Markdig.Syntax;
using WpfBlock = System.Windows.Documents.Block;

namespace MyDesk;

internal readonly record struct SourceLineRange(
    int StartLine,
    int EndLine,
    int StartOffset,
    int EndOffset);

/// <summary>
/// Maps processed Markdown line indices (after BreakLazyListLines inserts synthetic blank lines)
/// accurately back to original Editor.Text logical line indices and character offsets.
/// </summary>
internal sealed class ProcessedLineMap
{
    private readonly int[] _originalLineStarts;
    private readonly int[] _originalLineEnds;
    private readonly int[] _processedToOriginalLine;
    private readonly int[] _processedLineStarts;

    internal int OriginalLineCount => _originalLineStarts.Length;

    internal ProcessedLineMap(
        int[] originalLineStarts,
        int[] originalLineEnds,
        int[] processedToOriginalLine,
        int[] processedLineStarts)
    {
        _originalLineStarts = originalLineStarts;
        _originalLineEnds = originalLineEnds;
        _processedToOriginalLine = processedToOriginalLine;
        _processedLineStarts = processedLineStarts;
    }

    internal SourceLineRange MapBlock(MarkdownObject block)
    {
        if (_originalLineStarts.Length == 0 || _processedToOriginalLine.Length == 0)
        {
            return new SourceLineRange(0, 0, 0, 0);
        }

        // Use Span.Start rather than block.Line so Setext headings map to their title line, not the underline line.
        bool hasSpan = !block.Span.IsEmpty && block.Span.Start >= 0 && block.Span.End >= block.Span.Start;
        int pStartLine = hasSpan
            ? FindProcessedLineForOffset(block.Span.Start)
            : Math.Clamp(block.Line, 0, _processedToOriginalLine.Length - 1);
        int origStartLine = Math.Clamp(_processedToOriginalLine[pStartLine], 0, _originalLineStarts.Length - 1);

        int pEndLine = hasSpan
            ? FindProcessedLineForOffset(block.Span.End)
            : pStartLine;
        int origEndLine = Math.Clamp(_processedToOriginalLine[pEndLine], origStartLine, _originalLineStarts.Length - 1);

        return new SourceLineRange(
            StartLine: origStartLine,
            EndLine: origEndLine,
            StartOffset: _originalLineStarts[origStartLine],
            EndOffset: _originalLineEnds[origEndLine]);
    }

    internal int GetOffsetForOriginalLine(int lineIndex)
    {
        if (_originalLineStarts.Length == 0)
        {
            return 0;
        }
        return _originalLineStarts[Math.Clamp(lineIndex, 0, _originalLineStarts.Length - 1)];
    }

    internal int GetOriginalLineForOffset(int offset)
    {
        if (_originalLineStarts.Length == 0)
        {
            return 0;
        }

        int idx = Array.BinarySearch(_originalLineStarts, offset);
        if (idx >= 0)
        {
            return idx;
        }

        int line = (~idx) - 1;
        return Math.Clamp(line, 0, _originalLineStarts.Length - 1);
    }

    private int FindProcessedLineForOffset(int processedOffset)
    {
        if (_processedLineStarts.Length == 0)
        {
            return 0;
        }

        int idx = Array.BinarySearch(_processedLineStarts, processedOffset);
        if (idx >= 0)
        {
            return idx;
        }

        int line = (~idx) - 1;
        return Math.Clamp(line, 0, _processedLineStarts.Length - 1);
    }

    internal static ProcessedLineMap BuildIdentity(string originalText)
    {
        var starts = new List<int> { 0 };
        var ends = new List<int>();
        for (int i = 0; i < originalText.Length; i++)
        {
            if (originalText[i] == '\r')
            {
                ends.Add(i);
                if (i + 1 < originalText.Length && originalText[i + 1] == '\n')
                {
                    i++;
                }
                starts.Add(i + 1);
            }
            else if (originalText[i] == '\n')
            {
                ends.Add(i);
                starts.Add(i + 1);
            }
        }
        ends.Add(originalText.Length);

        int[] origStarts = starts.ToArray();
        int[] origEnds = ends.ToArray();
        int[] identity = new int[origStarts.Length];
        for (int i = 0; i < identity.Length; i++)
        {
            identity[i] = i;
        }
        return new ProcessedLineMap(origStarts, origEnds, identity, origStarts);
    }
}

internal sealed record ScrollSyncAnchor(
    int SourceStartLine,
    int SourceEndLine,
    int SourceStartOffset,
    int SourceEndOffset,
    WpfBlock PreviewBlock,
    bool IsHeading);

internal sealed record MeasuredSyncPoint(
    int SourceStartLine,
    int SourceEndLine,
    int SourceStartOffset,
    int SourceEndOffset,
    double EditorY,
    double PreviewY);

internal sealed class MarkdownScrollSync
{
    private IReadOnlyList<ScrollSyncAnchor> _anchors = [];
    private MeasuredSyncPoint[] _points = [];
    private bool _dirty = true;

    internal IReadOnlyList<ScrollSyncAnchor> Anchors => _anchors;

    internal void UpdateAnchors(IReadOnlyList<ScrollSyncAnchor> anchors)
    {
        _anchors = anchors;
        _points = [];
        _dirty = true;
    }

    internal void InvalidateLayout() => _dirty = true;

    internal void Clear()
    {
        _anchors = [];
        _points = [];
        _dirty = true;
    }

    internal bool EnsureMeasured(
        TextBox editor,
        ScrollViewer? editorScroll,
        FlowDocumentScrollViewer preview,
        ScrollViewer? previewScroll)
    {
        if (!_dirty && _points.Length > 0)
        {
            return true;
        }

        if (_anchors.Count == 0 || editorScroll is null || previewScroll is null ||
            preview.Document is null || !editor.IsLoaded || !preview.IsLoaded)
        {
            _points = [];
            return false;
        }

        double editorOffset = editorScroll.VerticalOffset;
        double previewOffset = previewScroll.VerticalOffset;
        int textLen = editor.Text.Length;

        var list = new List<MeasuredSyncPoint>(_anchors.Count);
        int lastSourceLine = -1;
        double lastEditorY = -1;
        double lastPreviewY = -1;

        foreach (var anchor in _anchors)
        {
            if (list.Count > 0 && anchor.SourceStartLine < lastSourceLine)
            {
                continue;
            }

            if (anchor.PreviewBlock.Parent is null)
            {
                continue;
            }

            int clampedStart = Math.Clamp(anchor.SourceStartOffset, 0, textLen);
            Rect editorRect;
            try
            {
                editorRect = editor.GetRectFromCharacterIndex(clampedStart);
            }
            catch (ArgumentOutOfRangeException)
            {
                continue;
            }

            if (editorRect.IsEmpty || double.IsNaN(editorRect.Top) || double.IsInfinity(editorRect.Top))
            {
                continue;
            }

            if (!TryGetBlockDocumentTop(anchor.PreviewBlock, previewOffset, out double previewY))
            {
                continue;
            }

            double editorY = Math.Max(0, editorRect.Top + editorOffset);
            previewY = Math.Max(0, previewY);

            // Enforce monotonic ordering so interpolation never jumps backward.
            if (list.Count > 0)
            {
                if (editorY < lastEditorY)
                {
                    editorY = lastEditorY;
                }
                if (previewY < lastPreviewY)
                {
                    previewY = lastPreviewY;
                }
                // Skip exact duplicate visual coordinates to keep interpolation slopes well-defined.
                if (Math.Abs(editorY - lastEditorY) < 0.5 && Math.Abs(previewY - lastPreviewY) < 0.5)
                {
                    continue;
                }
            }

            list.Add(new MeasuredSyncPoint(
                anchor.SourceStartLine,
                anchor.SourceEndLine,
                anchor.SourceStartOffset,
                anchor.SourceEndOffset,
                editorY,
                previewY));
            lastSourceLine = anchor.SourceStartLine;
            lastEditorY = editorY;
            lastPreviewY = previewY;
        }

        _points = list.ToArray();
        _dirty = false;
        return _points.Length > 0;
    }

    internal double ComputePreviewOffset(double editorOffset, double editorScrollable, double previewScrollable) =>
        InterpolateForward(_points, editorOffset, editorScrollable, previewScrollable);

    internal double ComputeEditorOffset(double previewOffset, double previewScrollable, double editorScrollable) =>
        InterpolateReverse(_points, previewOffset, previewScrollable, editorScrollable);

    internal int FindSourceLineAtPreviewOffset(double previewOffset)
    {
        if (_points.Length == 0)
        {
            return 0;
        }

        int lo = 0;
        int hi = _points.Length - 1;
        int best = 0;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (_points[mid].PreviewY <= previewOffset + 24)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return _points[best].SourceStartLine;
    }

    internal bool TryGetPreviewOffsetForSourceLine(int sourceLine, double topPadding, double previewScrollable, out double targetOffset)
    {
        targetOffset = 0;
        if (_points.Length == 0)
        {
            return false;
        }

        // Exact or nearest point at or before sourceLine.
        int lo = 0;
        int hi = _points.Length - 1;
        int best = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (_points[mid].SourceStartLine <= sourceLine)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (best < 0)
        {
            targetOffset = 0;
            return true;
        }

        var pt = _points[best];
        double rawY = pt.PreviewY;
        if (sourceLine > pt.SourceStartLine && best + 1 < _points.Length)
        {
            var next = _points[best + 1];
            int lineSpan = Math.Max(1, next.SourceStartLine - pt.SourceStartLine);
            double t = Math.Clamp((double)(sourceLine - pt.SourceStartLine) / lineSpan, 0.0, 1.0);
            rawY = pt.PreviewY + t * (next.PreviewY - pt.PreviewY);
        }

        targetOffset = Math.Clamp(rawY - topPadding, 0, Math.Max(0, previewScrollable));
        return true;
    }

    /// <summary>
    /// Pure interpolation logic exposed internally for deterministic unit testing.
    /// </summary>
    internal static double InterpolateForward(
        IReadOnlyList<MeasuredSyncPoint> points,
        double editorOffset,
        double editorScrollable,
        double previewScrollable)
    {
        if (previewScrollable <= 0.5)
        {
            return 0;
        }

        if (editorOffset <= 1.0)
        {
            return 0;
        }

        if (editorScrollable > 0.5 && editorOffset >= editorScrollable - 1.0)
        {
            return previewScrollable;
        }

        if (points.Count == 0)
        {
            return editorScrollable <= 0.5
                ? 0
                : Math.Clamp(previewScrollable * (editorOffset / editorScrollable), 0, previewScrollable);
        }

        // Before first anchor
        if (editorOffset <= points[0].EditorY)
        {
            double denom = Math.Max(1.0, points[0].EditorY);
            double t = Math.Clamp(editorOffset / denom, 0.0, 1.0);
            return Math.Clamp(t * points[0].PreviewY, 0, previewScrollable);
        }

        // After last anchor -> smoothly interpolate to exact bottom
        var last = points[^1];
        if (editorOffset >= last.EditorY)
        {
            double remEditor = Math.Max(1.0, editorScrollable - last.EditorY);
            double remPreview = Math.Max(0.0, previewScrollable - last.PreviewY);
            double t = Math.Clamp((editorOffset - last.EditorY) / remEditor, 0.0, 1.0);
            return Math.Clamp(last.PreviewY + t * remPreview, 0, previewScrollable);
        }

        // Binary search bracketing anchors [lo, lo + 1]
        int lo = 0;
        int hi = points.Count - 1;
        while (lo + 1 < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (points[mid].EditorY <= editorOffset)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        var a = points[lo];
        var b = points[hi];
        double span = b.EditorY - a.EditorY;
        double ratio = span <= 0.5 ? 0.0 : Math.Clamp((editorOffset - a.EditorY) / span, 0.0, 1.0);
        return Math.Clamp(a.PreviewY + ratio * (b.PreviewY - a.PreviewY), 0, previewScrollable);
    }

    internal static double InterpolateReverse(
        IReadOnlyList<MeasuredSyncPoint> points,
        double previewOffset,
        double previewScrollable,
        double editorScrollable)
    {
        if (editorScrollable <= 0.5)
        {
            return 0;
        }

        if (previewOffset <= 1.0)
        {
            return 0;
        }

        if (previewScrollable > 0.5 && previewOffset >= previewScrollable - 1.0)
        {
            return editorScrollable;
        }

        if (points.Count == 0)
        {
            return previewScrollable <= 0.5
                ? 0
                : Math.Clamp(editorScrollable * (previewOffset / previewScrollable), 0, editorScrollable);
        }

        if (previewOffset <= points[0].PreviewY)
        {
            double denom = Math.Max(1.0, points[0].PreviewY);
            double t = Math.Clamp(previewOffset / denom, 0.0, 1.0);
            return Math.Clamp(t * points[0].EditorY, 0, editorScrollable);
        }

        var last = points[^1];
        if (previewOffset >= last.PreviewY)
        {
            double remPreview = Math.Max(1.0, previewScrollable - last.PreviewY);
            double remEditor = Math.Max(0.0, editorScrollable - last.EditorY);
            double t = Math.Clamp((previewOffset - last.PreviewY) / remPreview, 0.0, 1.0);
            return Math.Clamp(last.EditorY + t * remEditor, 0, editorScrollable);
        }

        int lo = 0;
        int hi = points.Count - 1;
        while (lo + 1 < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (points[mid].PreviewY <= previewOffset)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        var a = points[lo];
        var b = points[hi];
        double span = b.PreviewY - a.PreviewY;
        double ratio = span <= 0.5 ? 0.0 : Math.Clamp((previewOffset - a.PreviewY) / span, 0.0, 1.0);
        return Math.Clamp(a.EditorY + ratio * (b.EditorY - a.EditorY), 0, editorScrollable);
    }

    private static bool TryGetBlockDocumentTop(WpfBlock block, double currentPreviewOffset, out double docTop)
    {
        docTop = 0;
        try
        {
            Rect rect = block.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (rect.IsEmpty || double.IsNaN(rect.Top) || double.IsInfinity(rect.Top))
            {
                rect = block.ElementStart.GetCharacterRect(LogicalDirection.Forward);
            }

            if (rect.IsEmpty || double.IsNaN(rect.Top) || double.IsInfinity(rect.Top))
            {
                return false;
            }

            docTop = rect.Top + currentPreviewOffset;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
