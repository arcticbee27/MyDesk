using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Extensions.CustomContainers;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Syntax;
using MdTable = Markdig.Extensions.Tables.Table;

namespace MyDesk;

public enum MarkdownEditMode
{
    InstantRender,
    Source,
    SplitPreview
}

internal enum MarkdownBlockKind
{
    Paragraph,
    Heading,
    CodeBlock,
    Table,
    MathBlock,
    List,
    Quote,
    ThematicBreak,
    Callout,
    Details,
    Footnote,
    Other
}

internal sealed record MarkdownSourceBlock(
    int Index,
    MarkdownBlockKind Kind,
    int HeadingLevel,
    int StartLine,
    int EndLine,
    int StartOffset,
    int EndOffset,
    string RawMarkdown,
    string Fingerprint,
    Markdig.Syntax.Block AstBlock)
{
    internal bool ContainsOffset(int offset) =>
        offset >= StartOffset && offset <= EndOffset;

    internal bool ContainsLine(int line) =>
        line >= StartLine && line <= EndLine;
}

internal sealed class MarkdownParsedSnapshot
{
    internal string SourceText { get; }
    internal string ProcessedText { get; }
    internal MarkdownDocument Document { get; }
    internal ProcessedLineMap LineMap { get; }
    internal IReadOnlyList<MarkdownOutlineItem> Outline { get; }
    internal string OutlineSignature { get; }
    internal IReadOnlyList<MarkdownSourceBlock> Blocks { get; }
    internal bool HasFootnotes { get; }

    internal MarkdownParsedSnapshot(
        string sourceText,
        string processedText,
        MarkdownDocument document,
        ProcessedLineMap lineMap,
        IReadOnlyList<MarkdownOutlineItem> outline,
        string outlineSignature,
        IReadOnlyList<MarkdownSourceBlock> blocks,
        bool hasFootnotes)
    {
        SourceText = sourceText;
        ProcessedText = processedText;
        Document = document;
        LineMap = lineMap;
        Outline = outline;
        OutlineSignature = outlineSignature;
        Blocks = blocks;
        HasFootnotes = hasFootnotes;
    }

    internal int FindBlockIndexForOffset(int offset)
    {
        if (Blocks.Count == 0)
        {
            return -1;
        }

        int clamped = Math.Clamp(offset, 0, SourceText.Length);
        int nearestIdx = 0;
        int nearestDist = int.MaxValue;
        for (int i = 0; i < Blocks.Count; i++)
        {
            var block = Blocks[i];
            if (clamped >= block.StartOffset && clamped <= block.EndOffset)
            {
                return i;
            }

            int dist = clamped < block.StartOffset
                ? block.StartOffset - clamped
                : clamped - block.EndOffset;
            if (dist < nearestDist)
            {
                nearestDist = dist;
                nearestIdx = i;
            }
        }

        return nearestIdx;
    }

    internal int FindBlockIndexForLine(int sourceLine)
    {
        if (Blocks.Count == 0)
        {
            return -1;
        }

        int nearestIdx = 0;
        int nearestDist = int.MaxValue;
        for (int i = 0; i < Blocks.Count; i++)
        {
            var block = Blocks[i];
            if (sourceLine >= block.StartLine && sourceLine <= block.EndLine)
            {
                return i;
            }

            int dist = sourceLine < block.StartLine
                ? block.StartLine - sourceLine
                : sourceLine - block.EndLine;
            if (dist < nearestDist)
            {
                nearestDist = dist;
                nearestIdx = i;
            }
        }

        return nearestIdx;
    }
}

/// <summary>
/// Thread-safe bounded LRU cache used for code syntax highlighting, LaTeX ASTs, and parse snapshots.
/// </summary>
internal sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly IEqualityComparer<TKey> _comparer;
    private readonly object _sync = new();
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map;
    private readonly LinkedList<(TKey Key, TValue Value)> _lru = new();

    internal BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        _capacity = Math.Max(8, capacity);
        _comparer = comparer ?? EqualityComparer<TKey>.Default;
        _map = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(_capacity, _comparer);
    }

    internal int Count
    {
        get
        {
            lock (_sync)
            {
                return _map.Count;
            }
        }
    }

    internal bool TryGet(TKey key, out TValue value)
    {
        lock (_sync)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    internal void Set(TKey key, TValue value)
    {
        lock (_sync)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                existing.Value = (key, value);
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            if (_map.Count >= _capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<(TKey Key, TValue Value)>((key, value));
            _lru.AddFirst(node);
            _map[key] = node;
        }
    }

    internal bool Remove(TKey key)
    {
        lock (_sync)
        {
            if (_map.Remove(key, out var node))
            {
                _lru.Remove(node);
                return true;
            }
            return false;
        }
    }

    internal void Clear()
    {
        lock (_sync)
        {
            _map.Clear();
            _lru.Clear();
        }
    }
}

/// <summary>
/// Shared read-only Markdown parse cache across panes, outline, sync scroll, split preview, and instant render.
/// </summary>
internal static class SharedMarkdownParseCache
{
    private const int MaxDocuments = 24;
    private static readonly object Sync = new();
    private static readonly Dictionary<string, (MarkdownParsedSnapshot Snapshot, long LastUsed)> ByPath =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLruCache<string, MarkdownParsedSnapshot> AnonymousCache =
        new(8, StringComparer.Ordinal);
    private static long _clock;

    internal static MarkdownParsedSnapshot GetOrParse(string? documentPath, string text)
    {
        text ??= "";
        if (!string.IsNullOrWhiteSpace(documentPath))
        {
            string key = NormalizeKey(documentPath);
            lock (Sync)
            {
                if (ByPath.TryGetValue(key, out var cached) &&
                    (ReferenceEquals(cached.Snapshot.SourceText, text) ||
                     string.Equals(cached.Snapshot.SourceText, text, StringComparison.Ordinal)))
                {
                    ByPath[key] = (cached.Snapshot, ++_clock);
                    return cached.Snapshot;
                }
            }

            var parsed = ParseSnapshot(text);
            lock (Sync)
            {
                if (ByPath.Count >= MaxDocuments && !ByPath.ContainsKey(key))
                {
                    string? oldestKey = null;
                    long oldestTick = long.MaxValue;
                    foreach (var kv in ByPath)
                    {
                        if (kv.Value.LastUsed < oldestTick)
                        {
                            oldestTick = kv.Value.LastUsed;
                            oldestKey = kv.Key;
                        }
                    }
                    if (oldestKey is not null)
                    {
                        ByPath.Remove(oldestKey);
                    }
                }
                ByPath[key] = (parsed, ++_clock);
            }
            return parsed;
        }

        string anonKey = ComputeQuickKey(text);
        if (AnonymousCache.TryGet(anonKey, out var anonCached) &&
            string.Equals(anonCached.SourceText, text, StringComparison.Ordinal))
        {
            return anonCached;
        }

        var snapshot = ParseSnapshot(text);
        AnonymousCache.Set(anonKey, snapshot);
        return snapshot;
    }

    internal static void ReleaseDocument(string? documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath))
        {
            return;
        }

        string key = NormalizeKey(documentPath);
        lock (Sync)
        {
            ByPath.Remove(key);
        }
    }

    internal static void ClearAll()
    {
        lock (Sync)
        {
            ByPath.Clear();
        }
        AnonymousCache.Clear();
    }

    private static MarkdownParsedSnapshot ParseSnapshot(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            var emptyLineMap = ProcessedLineMap.BuildIdentity("");
            var emptyDoc = Markdown.Parse("", MarkdownPreview.Pipeline);
            return new MarkdownParsedSnapshot("", "", emptyDoc, emptyLineMap, [], "", [], false);
        }

        var (processed, lineMap) = MarkdownPreview.BreakLazyListLinesWithMap(text);
        var document = Markdown.Parse(processed, MarkdownPreview.Pipeline);
        var outline = MarkdownOutline.ExtractHeadings(document, lineMap);
        string outlineSig = outline.Count == 0
            ? ""
            : string.Join("|", outline.Select(h => $"{h.Level}:{h.Title}:{h.SourceLine}:{h.SourceOffset}"));

        bool hasFootnotes = false;
        var bodyBlocks = new List<MarkdownSourceBlock>(document.Count);
        var footnoteBlocks = new List<MarkdownSourceBlock>();

        void AddSourceBlock(Markdig.Syntax.Block mdBlock, List<MarkdownSourceBlock> destination)
        {
            var range = lineMap.MapBlock(mdBlock);
            int startOff = Math.Clamp(range.StartOffset, 0, text.Length);
            int endOff = Math.Clamp(range.EndOffset, startOff, text.Length);
            string raw = text[startOff..endOff];
            var (kind, headingLevel) = ClassifyBlock(mdBlock);
            string fp = ComputeBlockFingerprint(mdBlock, raw, outlineSig);

            destination.Add(new MarkdownSourceBlock(
                Index: 0,
                Kind: kind,
                HeadingLevel: headingLevel,
                StartLine: range.StartLine,
                EndLine: range.EndLine,
                StartOffset: startOff,
                EndOffset: endOff,
                RawMarkdown: raw,
                Fingerprint: fp,
                AstBlock: mdBlock));
        }

        foreach (var mdBlock in document)
        {
            if (mdBlock is LinkReferenceDefinitionGroup)
            {
                continue;
            }

            if (mdBlock is FootnoteGroup footnoteGroup)
            {
                hasFootnotes = true;
                foreach (var footnote in footnoteGroup.OfType<Footnote>())
                {
                    AddSourceBlock(footnote, footnoteBlocks);
                }
                continue;
            }

            AddSourceBlock(mdBlock, bodyBlocks);
        }

        // Keep body blocks ordered by source position, and always display footnotes at the end of the document.
        bodyBlocks.Sort(static (a, b) =>
        {
            int cmp = a.StartOffset.CompareTo(b.StartOffset);
            return cmp != 0 ? cmp : a.EndOffset.CompareTo(b.EndOffset);
        });
        footnoteBlocks.Sort(static (a, b) =>
        {
            int orderA = a.AstBlock is Footnote fa && fa.Order > 0 ? fa.Order : int.MaxValue;
            int orderB = b.AstBlock is Footnote fb && fb.Order > 0 ? fb.Order : int.MaxValue;
            int cmp = orderA.CompareTo(orderB);
            return cmp != 0 ? cmp : a.StartOffset.CompareTo(b.StartOffset);
        });

        var blocks = new List<MarkdownSourceBlock>(bodyBlocks.Count + footnoteBlocks.Count);
        blocks.AddRange(bodyBlocks);
        blocks.AddRange(footnoteBlocks);
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].Index != i)
            {
                blocks[i] = blocks[i] with { Index = i };
            }
        }

        return new MarkdownParsedSnapshot(
            sourceText: text,
            processedText: processed,
            document: document,
            lineMap: lineMap,
            outline: outline,
            outlineSignature: outlineSig,
            blocks: blocks,
            hasFootnotes: hasFootnotes);
    }

    private static (MarkdownBlockKind Kind, int HeadingLevel) ClassifyBlock(Markdig.Syntax.Block block) =>
        block switch
        {
            HeadingBlock h => (MarkdownBlockKind.Heading, Math.Clamp(h.Level, 1, 6)),
            ParagraphBlock => (MarkdownBlockKind.Paragraph, 0),
            MathBlock => (MarkdownBlockKind.MathBlock, 0),
            FencedCodeBlock or CodeBlock => (MarkdownBlockKind.CodeBlock, 0),
            MdTable => (MarkdownBlockKind.Table, 0),
            ListBlock => (MarkdownBlockKind.List, 0),
            QuoteBlock => (MarkdownBlockKind.Quote, 0),
            ThematicBreakBlock => (MarkdownBlockKind.ThematicBreak, 0),
            CustomContainer => (MarkdownBlockKind.Callout, 0),
            DetailsBlock => (MarkdownBlockKind.Details, 0),
            FootnoteGroup or Footnote => (MarkdownBlockKind.Footnote, 0),
            _ => (MarkdownBlockKind.Other, 0)
        };

    private static string ComputeBlockFingerprint(Markdig.Syntax.Block block, string raw, string outlineSig)
    {
        if (block is ParagraphBlock && string.Equals(raw.Trim(), "[TOC]", StringComparison.OrdinalIgnoreCase))
        {
            return "TOC:" + outlineSig;
        }

        return $"{block.GetType().Name}:{raw.Length}:{ComputeHashHex(raw)}";
    }

    private static string ComputeQuickKey(string text) =>
        $"{text.Length}:{ComputeHashHex(text)}";

    private static string ComputeHashHex(string text)
    {
        if (text.Length <= 128)
        {
            return text;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash.AsSpan(0, 12));
    }

    private static string NormalizeKey(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }
}

/// <summary>
/// Global shared LRU image cache so identical images across split panes and edit modes are decoded only once.
/// </summary>
internal static class SharedMarkdownImageCache
{
    private const int MaxCachedImages = 96;

    private sealed class Entry(long size, DateTime modified, BitmapImage image, long lastUsed)
    {
        public long Size { get; } = size;
        public DateTime Modified { get; } = modified;
        public BitmapImage Image { get; } = image;
        public long LastUsed { get; set; } = lastUsed;
    }

    private static readonly object Sync = new();
    private static readonly Dictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<BitmapImage?>> InFlightLoads =
        new(StringComparer.OrdinalIgnoreCase);
    private static long _clock;

    internal static bool TryGetCached(string fullPath, out BitmapImage? bitmap)
    {
        bitmap = null;
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        try
        {
            var file = new FileInfo(fullPath);
            if (!file.Exists)
            {
                return false;
            }

            lock (Sync)
            {
                if (Cache.TryGetValue(fullPath, out var entry) &&
                    entry.Size == file.Length &&
                    entry.Modified == file.LastWriteTimeUtc)
                {
                    entry.LastUsed = ++_clock;
                    bitmap = entry.Image;
                    return true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return false;
    }

    internal static BitmapImage LoadSync(string fullPath)
    {
        var file = new FileInfo(fullPath);
        lock (Sync)
        {
            if (Cache.TryGetValue(fullPath, out var entry) &&
                entry.Size == file.Length &&
                entry.Modified == file.LastWriteTimeUtc)
            {
                entry.LastUsed = ++_clock;
                return entry.Image;
            }
        }

        BitmapImage bitmap = DecodeFromFile(file);
        Store(fullPath, file.Length, file.LastWriteTimeUtc, bitmap);
        return bitmap;
    }

    internal static Task<BitmapImage?> LoadAsync(string fullPath)
    {
        if (TryGetCached(fullPath, out var cached) && cached is not null)
        {
            return Task.FromResult<BitmapImage?>(cached);
        }

        var loadTask = InFlightLoads.GetOrAdd(fullPath, static path => Task.Run(() =>
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    return null;
                }

                BitmapImage bitmap = DecodeFromFile(file);
                Store(path, file.Length, file.LastWriteTimeUtc, bitmap);
                return bitmap;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }));

        _ = loadTask.ContinueWith(
            static (completed, state) =>
            {
                string key = (string)state!;
                InFlightLoads.TryRemove(new KeyValuePair<string, Task<BitmapImage?>>(key, completed));
            },
            fullPath,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return loadTask;
    }

    internal static void ReleaseImagesUnderDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return;
        }

        string prefix;
        try
        {
            prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath)) + Path.DirectorySeparatorChar;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        lock (Sync)
        {
            if (Cache.Count <= MaxCachedImages / 2)
            {
                return;
            }

            foreach (string key in Cache.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                Cache.Remove(key);
            }
        }
    }

    internal static void ClearAll()
    {
        lock (Sync)
        {
            Cache.Clear();
        }
    }

    private static BitmapImage DecodeFromFile(FileInfo file)
    {
        using var input = file.OpenRead();
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = input;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static void Store(string fullPath, long size, DateTime modified, BitmapImage bitmap)
    {
        lock (Sync)
        {
            if (Cache.Count >= MaxCachedImages && !Cache.ContainsKey(fullPath))
            {
                foreach (string staleKey in Cache.OrderBy(kv => kv.Value.LastUsed).Take(MaxCachedImages / 4).Select(kv => kv.Key).ToArray())
                {
                    Cache.Remove(staleKey);
                }
            }

            Cache[fullPath] = new Entry(size, modified, bitmap, ++_clock);
        }
    }
}
