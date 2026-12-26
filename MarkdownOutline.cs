using System.ComponentModel;
using System.Text;
using Markdig.Extensions.Mathematics;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MyDesk;

internal sealed record MarkdownOutlineItem(
    string Key,
    string Title,
    int Level,
    int SourceLine,
    int SourceOffset,
    int EndOffset);

internal sealed class MarkdownOutlineNode : INotifyPropertyChanged
{
    private bool _isExpanded = true;
    private bool _isActive;

    public string Key { get; }
    public string Title { get; }
    public int Level { get; }
    public int Depth { get; }
    public int SourceLine { get; }
    public int SourceOffset { get; }
    public List<MarkdownOutlineNode> Children { get; } = [];
    public bool HasChildren => Children.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }
            _isActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MarkdownOutlineNode(MarkdownOutlineItem item, int depth, bool isExpanded)
    {
        Key = item.Key;
        Title = item.Title;
        Level = item.Level;
        Depth = depth;
        SourceLine = item.SourceLine;
        SourceOffset = item.SourceOffset;
        _isExpanded = isExpanded;
    }
}

internal static class MarkdownOutline
{
    internal static List<MarkdownOutlineItem> ExtractHeadings(
        MarkdownDocument document,
        ProcessedLineMap lineMap)
    {
        var raw = new List<(string Title, int Level, int SourceLine, int SourceOffset, int EndOffset)>();
        CollectHeadings(document, lineMap, raw);

        // Build stable hierarchical keys (handling skipped levels, duplicates, and no-H1 docs).
        var result = new List<MarkdownOutlineItem>(raw.Count);
        var pathStack = new List<(int Level, string Key)>();
        var siblingCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var h in raw)
        {
            while (pathStack.Count > 0 && pathStack[^1].Level >= h.Level)
            {
                pathStack.RemoveAt(pathStack.Count - 1);
            }

            string parentKey = pathStack.Count > 0 ? pathStack[^1].Key : "root";
            string normalized = h.Title.Trim();
            string baseKey = $"{parentKey}/{h.Level}:{normalized}";
            siblingCounts.TryGetValue(baseKey, out int occurrence);
            siblingCounts[baseKey] = occurrence + 1;

            string key = occurrence == 0 ? baseKey : $"{baseKey}#{occurrence}";
            pathStack.Add((h.Level, key));

            result.Add(new MarkdownOutlineItem(
                Key: key,
                Title: h.Title,
                Level: h.Level,
                SourceLine: h.SourceLine,
                SourceOffset: h.SourceOffset,
                EndOffset: h.EndOffset));
        }

        return result;
    }

    internal static List<MarkdownOutlineNode> BuildTree(
        IReadOnlyList<MarkdownOutlineItem> items,
        IReadOnlySet<string>? collapsedKeys)
    {
        var roots = new List<MarkdownOutlineNode>();
        var stack = new List<MarkdownOutlineNode>();

        foreach (var item in items)
        {
            while (stack.Count > 0 && stack[^1].Level >= item.Level)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            int depth = stack.Count;
            bool expanded = collapsedKeys is null || !collapsedKeys.Contains(item.Key);
            var node = new MarkdownOutlineNode(item, depth, expanded);

            if (stack.Count == 0)
            {
                roots.Add(node);
            }
            else
            {
                stack[^1].Children.Add(node);
            }

            stack.Add(node);
        }

        return roots;
    }

    internal static List<MarkdownOutlineNode> FlattenVisible(IReadOnlyList<MarkdownOutlineNode> roots)
    {
        var list = new List<MarkdownOutlineNode>();
        void Walk(IReadOnlyList<MarkdownOutlineNode> nodes)
        {
            foreach (var node in nodes)
            {
                list.Add(node);
                if (node.HasChildren && node.IsExpanded)
                {
                    Walk(node.Children);
                }
            }
        }
        Walk(roots);
        return list;
    }

    internal static string? FindActiveHeadingKey(
        IReadOnlyList<MarkdownOutlineItem> items,
        int currentSourceLine)
    {
        if (items.Count == 0)
        {
            return null;
        }

        // Binary search for the last heading whose SourceLine <= currentSourceLine.
        int lo = 0;
        int hi = items.Count - 1;
        int best = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (items[mid].SourceLine <= currentSourceLine)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best >= 0 ? items[best].Key : items[0].Key;
    }

    internal static string ExtractPlainTitle(ContainerInline? inline)
    {
        if (inline is null)
        {
            return "";
        }

        var sb = new StringBuilder();
        AppendPlainText(inline, sb);
        return sb.ToString().Trim();
    }

    private static void CollectHeadings(
        ContainerBlock container,
        ProcessedLineMap lineMap,
        List<(string Title, int Level, int SourceLine, int SourceOffset, int EndOffset)> output)
    {
        foreach (var block in container)
        {
            if (block is HeadingBlock heading)
            {
                // Keep exact parity with MarkdownPreview: 1-2 dash Setext underline is treated as plain text.
                if (heading is { IsSetext: true, Level: 2, HeaderCharCount: 1 or 2 })
                {
                    continue;
                }

                string title = ExtractPlainTitle(heading.Inline);
                if (title.Length == 0)
                {
                    title = Loc.Format("Str_Md_DefaultHeadingFormat", heading.Level);
                }

                var range = lineMap.MapBlock(heading);
                output.Add((title, Math.Clamp(heading.Level, 1, 6), range.StartLine, range.StartOffset, range.EndOffset));
            }
            else if (block is Markdig.Extensions.CustomContainers.CustomContainer cc)
            {
                string kind = (cc.Info ?? "").Trim().ToLowerInvariant();
                bool isKnownKind = kind is "note" or "warning" or "info";
                bool isClosed = cc.ClosingFencedCharCount >= cc.OpeningFencedCharCount && cc.ClosingFencedCharCount >= 3;
                if (isKnownKind && isClosed)
                {
                    CollectHeadings(cc, lineMap, output);
                }
            }
            else if (block is DetailsBlock details)
            {
                if (details.IsClosed)
                {
                    CollectHeadings(details, lineMap, output);
                }
            }
            else if (block is ContainerBlock nested && block is not Markdig.Extensions.Footnotes.FootnoteGroup)
            {
                CollectHeadings(nested, lineMap, output);
            }
        }
    }

    private static void AppendPlainText(ContainerInline container, StringBuilder sb)
    {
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
                case MathInline math:
                    sb.Append(math.Content.AsSpan());
                    break;
                case HtmlEntityInline entity:
                    sb.Append(entity.Transcoded.AsSpan());
                    break;
                case AutolinkInline autoLink:
                    sb.Append(autoLink.Url);
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case LinkInline { IsImage: true } img:
                    string alt = ExtractPlainTitle(img);
                    if (alt.Length > 0)
                    {
                        sb.Append(alt);
                    }
                    break;
                case ContainerInline nested:
                    AppendPlainText(nested, sb);
                    break;
            }
        }
    }
}
