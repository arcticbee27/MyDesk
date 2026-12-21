using System.Globalization;

namespace MyDesk;

internal readonly record struct TextEdit(
    int ReplaceStart,
    int ReplaceLength,
    string Replacement,
    int NewSelectionStart,
    int NewSelectionLength);

internal readonly record struct LineBounds(
    int Start,
    int ContentEnd,
    int FullEnd)
{
    internal int ContentLength => ContentEnd - Start;
    internal int FullLength => FullEnd - Start;
}

internal enum ListMarkerKind
{
    None,
    Unordered,
    Ordered,
    Task
}

internal readonly record struct LinePrefixInfo(
    int QuoteDepth,
    int QuotePrefixLength,
    int IndentChars,
    int IndentColumns,
    ListMarkerKind ListKind,
    char BulletChar,
    int OrderedNumber,
    char OrderedDelimiter,
    int NumberStart,
    int NumberLength,
    bool TaskChecked,
    int MarkerStart,
    int MarkerEnd,
    int ContentIndentColumns,
    bool IsEmptyContent)
{
    internal bool HasListMarker => ListKind != ListMarkerKind.None;
    internal bool HasQuote => QuoteDepth > 0;
}

internal static class MarkdownContext
{
    internal const int IndentWidth = 4;
    internal static readonly string IndentSpaces = new(' ', IndentWidth);

    internal static LineBounds GetLineBounds(string text, int position)
    {
        position = Math.Clamp(position, 0, text.Length);

        // If position sits between \r and \n, snap to the start of \r.
        if (position > 0 && position < text.Length && text[position - 1] == '\r' && text[position] == '\n')
        {
            position--;
        }

        int start = position;
        while (start > 0 && text[start - 1] is not ('\r' or '\n'))
        {
            start--;
        }

        int contentEnd = position;
        while (contentEnd < text.Length && text[contentEnd] is not ('\r' or '\n'))
        {
            contentEnd++;
        }

        int fullEnd = contentEnd;
        if (fullEnd < text.Length)
        {
            if (text[fullEnd] == '\r')
            {
                fullEnd++;
                if (fullEnd < text.Length && text[fullEnd] == '\n')
                {
                    fullEnd++;
                }
            }
            else if (text[fullEnd] == '\n')
            {
                fullEnd++;
            }
        }

        return new LineBounds(start, contentEnd, fullEnd);
    }

    internal static bool TryGetPreviousLine(string text, int currentLineStart, out LineBounds previous)
    {
        if (currentLineStart <= 0)
        {
            previous = default;
            return false;
        }

        int end = currentLineStart - 1;
        if (end > 0 && text[end] == '\n' && text[end - 1] == '\r')
        {
            end--;
        }

        previous = GetLineBounds(text, end);
        return true;
    }

    internal static bool TryGetNextLine(string text, LineBounds current, out LineBounds next)
    {
        if (current.FullEnd >= text.Length)
        {
            // Check if the document ends with a trailing newline representing an empty final line.
            if (current.ContentEnd < current.FullEnd && current.FullEnd == text.Length)
            {
                next = new LineBounds(text.Length, text.Length, text.Length);
                return true;
            }

            next = default;
            return false;
        }

        next = GetLineBounds(text, current.FullEnd);
        return true;
    }

    internal static List<LineBounds> GetSelectedLines(string text, int selectionStart, int selectionLength)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        int selectionEnd = selectionStart + selectionLength;

        var first = GetLineBounds(text, selectionStart);
        var result = new List<LineBounds> { first };
        if (selectionLength == 0)
        {
            return result;
        }

        // If selection ends at the exact start of a later line, exclude that untouched line.
        int effectiveEnd = selectionEnd;
        if (effectiveEnd > selectionStart && effectiveEnd > first.ContentEnd &&
            text[effectiveEnd - 1] is '\n' or '\r')
        {
            effectiveEnd--;
            if (effectiveEnd > selectionStart && text[effectiveEnd] == '\n' && text[effectiveEnd - 1] == '\r')
            {
                effectiveEnd--;
            }
        }

        var current = first;
        while (current.FullEnd <= effectiveEnd && TryGetNextLine(text, current, out var next))
        {
            if (next.Start == current.Start)
            {
                break;
            }

            result.Add(next);
            current = next;
            if (next.Start >= text.Length)
            {
                break;
            }
        }

        return result;
    }

    internal static int CountLeadingIndent(ReadOnlySpan<char> span, out int indentChars)
    {
        int columns = 0;
        int index = 0;
        while (index < span.Length)
        {
            char c = span[index];
            if (c == ' ')
            {
                columns++;
            }
            else if (c == '\t')
            {
                columns += IndentWidth - (columns % IndentWidth);
            }
            else
            {
                break;
            }
            index++;
        }

        indentChars = index;
        return columns;
    }

    internal static bool IsThematicBreak(ReadOnlySpan<char> trimmed)
    {
        if (trimmed.Length < 3 || trimmed[0] is not ('-' or '*' or '_'))
        {
            return false;
        }

        char marker = trimmed[0];
        int count = 0;
        foreach (char c in trimmed)
        {
            if (c == marker)
            {
                count++;
            }
            else if (c is not (' ' or '\t'))
            {
                return false;
            }
        }

        return count >= 3;
    }

    internal static bool TryParseOpeningFence(ReadOnlySpan<char> line, out char fenceChar, out int fenceLength, out int indentChars)
    {
        fenceChar = '\0';
        fenceLength = 0;
        CountLeadingIndent(line, out indentChars);
        var trimmed = line[indentChars..];
        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
        {
            return false;
        }

        char marker = trimmed[0];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == marker)
        {
            count++;
        }

        if (count < 3)
        {
            return false;
        }

        // CommonMark: backtick info string cannot contain backticks.
        if (marker == '`' && trimmed[count..].IndexOf('`') >= 0)
        {
            return false;
        }

        fenceChar = marker;
        fenceLength = count;
        return true;
    }

    internal static bool IsClosingFence(ReadOnlySpan<char> line, char fenceChar, int minFenceLength)
    {
        CountLeadingIndent(line, out int indentChars);
        var trimmed = line[indentChars..];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
        {
            count++;
        }

        if (count < minFenceLength)
        {
            return false;
        }

        for (int i = count; i < trimmed.Length; i++)
        {
            if (trimmed[i] is not (' ' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Fast zero-AST scan from start of document up to (not including) targetLineStart
    /// to determine whether targetLineStart is inside an open fenced code block.
    /// </summary>
    internal static bool IsInsideFencedCodeBlock(string text, int targetLineStart,
        out char openFenceChar, out int openFenceLength)
    {
        openFenceChar = '\0';
        openFenceLength = 0;
        int openQuoteDepth = 0;

        int pos = 0;
        int limit = Math.Clamp(targetLineStart, 0, text.Length);
        while (pos < limit)
        {
            int end = pos;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
            {
                end++;
            }

            var line = text.AsSpan(pos, end - pos);
            // Strip leading blockquote markers when checking fences inside quotes.
            int quoteOffset = SkipQuoteMarkers(line);
            int quoteDepth = quoteOffset > 0 ? CountQuoteDepth(line[..quoteOffset]) : 0;
            var effective = line[quoteOffset..];

            if (openFenceChar != '\0' && quoteDepth < openQuoteDepth)
            {
                openFenceChar = '\0';
                openFenceLength = 0;
                openQuoteDepth = 0;
            }

            if (openFenceChar != '\0')
            {
                if (IsClosingFence(effective, openFenceChar, openFenceLength))
                {
                    openFenceChar = '\0';
                    openFenceLength = 0;
                    openQuoteDepth = 0;
                }
            }
            else if (TryParseOpeningFence(effective, out char fc, out int fl, out int indentChars))
            {
                int indentCols = CountLeadingIndent(effective[..indentChars], out _);
                // Allow standard 0-3 space fences and list-nested fences (if indented >= 4 only when fence has 3+ chars and valid).
                if (indentCols <= 3 || IsIndentedInsideList(text, pos, indentCols, quoteDepth))
                {
                    openFenceChar = fc;
                    openFenceLength = fl;
                    openQuoteDepth = quoteDepth;
                }
            }

            pos = end;
            if (pos < text.Length)
            {
                if (text[pos] == '\r')
                {
                    pos++;
                    if (pos < text.Length && text[pos] == '\n')
                    {
                        pos++;
                    }
                }
                else if (text[pos] == '\n')
                {
                    pos++;
                }
            }
        }

        if (openFenceChar != '\0' && openQuoteDepth > 0 && limit < text.Length)
        {
            int targetEnd = limit;
            while (targetEnd < text.Length && text[targetEnd] is not ('\r' or '\n'))
            {
                targetEnd++;
            }

            var targetLine = text.AsSpan(limit, targetEnd - limit);
            int targetQuoteOffset = SkipQuoteMarkers(targetLine);
            int targetQuoteDepth = targetQuoteOffset > 0 ? CountQuoteDepth(targetLine[..targetQuoteOffset]) : 0;
            if (targetQuoteDepth < openQuoteDepth)
            {
                openFenceChar = '\0';
                openFenceLength = 0;
            }
        }

        return openFenceChar != '\0';
    }

    internal static bool IsInsideFencedCodeBlock(string text, int targetLineStart) =>
        IsInsideFencedCodeBlock(text, targetLineStart, out _, out _);

    /// <summary>
    /// Checks whether caret on the current line is inside an inline code span (`...`).
    /// Scans only the current line.
    /// </summary>
    internal static bool IsInsideInlineCode(string text, int lineStart, int caret)
    {
        int end = Math.Clamp(caret, lineStart, text.Length);
        int openRun = 0;
        int i = lineStart;
        while (i < end)
        {
            if (text[i] == '\\' && openRun == 0 && i + 1 < end)
            {
                i += 2;
                continue;
            }

            if (text[i] == '`')
            {
                int run = 0;
                while (i < end && text[i] == '`')
                {
                    run++;
                    i++;
                }

                if (openRun == 0)
                {
                    openRun = run;
                }
                else if (run == openRun)
                {
                    openRun = 0;
                }

                continue;
            }

            i++;
        }

        return openRun > 0;
    }

    /// <summary>
    /// Checks whether a line at lineStart with indentColumns >= 4 is nested under an ancestor list item
    /// (rather than being a standalone indented code block).
    /// </summary>
    internal static bool IsIndentedInsideList(string text, int lineStart, int indentColumns, int quoteDepth)
    {
        if (indentColumns < IndentWidth)
        {
            return true;
        }

        int currentStart = lineStart;
        int consecutiveBlank = 0;
        while (TryGetPreviousLine(text, currentStart, out var prev))
        {
            currentStart = prev.Start;
            var prevSpan = text.AsSpan(prev.Start, prev.ContentLength);
            var info = ParseLinePrefix(prevSpan);

            if (info.QuoteDepth != quoteDepth)
            {
                return false;
            }

            var afterQuote = prevSpan[info.QuotePrefixLength..];
            if (afterQuote.IsWhiteSpace())
            {
                consecutiveBlank++;
                if (consecutiveBlank > 1)
                {
                    return false;
                }
                continue;
            }

            consecutiveBlank = 0;

            if (info.HasListMarker)
            {
                // A parent list item at a shallower indent (or sibling at same indent that itself is valid)
                if (info.IndentColumns < indentColumns)
                {
                    if (info.IndentColumns < IndentWidth)
                    {
                        return true;
                    }
                    // Continue searching upward for a top-level list ancestor.
                    indentColumns = info.IndentColumns;
                    continue;
                }

                // Deeper or equal list item: keep scanning upward to verify root list ancestor.
                continue;
            }

            // Non-list non-blank line: if its indent is less than current required indent,
            // it could be a continuation line of an earlier list item, OR a normal paragraph.
            if (info.IndentColumns == 0)
            {
                return false;
            }
        }

        return false;
    }

    internal static LinePrefixInfo ParseLinePrefix(ReadOnlySpan<char> line)
    {
        int quoteDepth = 0;
        int pos = 0;

        // Peel leading blockquote markers (> or > ).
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
                quoteDepth++;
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

        int quotePrefixLength = pos;
        var afterQuote = line[quotePrefixLength..];
        int indentColumns = CountLeadingIndent(afterQuote, out int indentChars);
        int markerStart = quotePrefixLength + indentChars;
        var rest = line[markerStart..];

        if (rest.IsEmpty)
        {
            return new LinePrefixInfo(
                QuoteDepth: quoteDepth,
                QuotePrefixLength: quotePrefixLength,
                IndentChars: indentChars,
                IndentColumns: indentColumns,
                ListKind: ListMarkerKind.None,
                BulletChar: '\0',
                OrderedNumber: 0,
                OrderedDelimiter: '\0',
                NumberStart: 0,
                NumberLength: 0,
                TaskChecked: false,
                MarkerStart: markerStart,
                MarkerEnd: markerStart,
                ContentIndentColumns: indentColumns,
                IsEmptyContent: true);
        }

        // Check unordered / task list marker (-, *, +).
        if (rest[0] is '-' or '*' or '+' && !IsThematicBreak(rest))
        {
            if (rest.Length >= 2 && rest[1] is ' ' or '\t')
            {
                char bullet = rest[0];
                int afterBullet = markerStart + 1;
                int wsEnd = afterBullet;
                int wsCols = 0;
                while (wsEnd < line.Length && line[wsEnd] is ' ' or '\t')
                {
                    wsCols += line[wsEnd] == '\t' ? IndentWidth : 1;
                    wsEnd++;
                }

                // Standard marker ends after bullet + single whitespace (unless task checkbox follows).
                int markerEnd = afterBullet + 1;
                int contentIndent = indentColumns + 1 + (wsEnd == line.Length ? 1 : Math.Min(wsCols, IndentWidth));

                // Check task checkbox: [ ] or [x] or [X] followed by EOL or space/tab.
                var afterWs = line[wsEnd..];
                if (afterWs.Length >= 3 && afterWs[0] == '[' && afterWs[2] == ']' &&
                    afterWs[1] is ' ' or 'x' or 'X' &&
                    (afterWs.Length == 3 || afterWs[3] is ' ' or '\t'))
                {
                    bool isChecked = afterWs[1] is 'x' or 'X';
                    int taskEnd = wsEnd + 3;
                    if (taskEnd < line.Length && line[taskEnd] is ' ' or '\t')
                    {
                        taskEnd++;
                    }

                    bool emptyTask = line[taskEnd..].IsWhiteSpace();
                    return new LinePrefixInfo(
                        QuoteDepth: quoteDepth,
                        QuotePrefixLength: quotePrefixLength,
                        IndentChars: indentChars,
                        IndentColumns: indentColumns,
                        ListKind: ListMarkerKind.Task,
                        BulletChar: bullet,
                        OrderedNumber: 0,
                        OrderedDelimiter: '\0',
                        NumberStart: 0,
                        NumberLength: 0,
                        TaskChecked: isChecked,
                        MarkerStart: markerStart,
                        MarkerEnd: taskEnd,
                        ContentIndentColumns: contentIndent,
                        IsEmptyContent: emptyTask);
                }

                bool emptyUnordered = line[markerEnd..].IsWhiteSpace();
                return new LinePrefixInfo(
                    QuoteDepth: quoteDepth,
                    QuotePrefixLength: quotePrefixLength,
                    IndentChars: indentChars,
                    IndentColumns: indentColumns,
                    ListKind: ListMarkerKind.Unordered,
                    BulletChar: bullet,
                    OrderedNumber: 0,
                    OrderedDelimiter: '\0',
                    NumberStart: 0,
                    NumberLength: 0,
                    TaskChecked: false,
                    MarkerStart: markerStart,
                    MarkerEnd: markerEnd,
                    ContentIndentColumns: contentIndent,
                    IsEmptyContent: emptyUnordered);
            }
        }

        // Check ordered list marker: 1-9 ASCII digits + '.' or ')' + space/tab.
        int digits = 0;
        while (digits < rest.Length && digits < 9 && char.IsAsciiDigit(rest[digits]))
        {
            digits++;
        }

        if (digits > 0 && digits + 1 < rest.Length && rest[digits] is '.' or ')' &&
            rest[digits + 1] is ' ' or '\t')
        {
            int number = int.Parse(rest[..digits], CultureInfo.InvariantCulture);
            char delimiter = rest[digits];
            int afterDelim = markerStart + digits + 1;
            int wsEnd = afterDelim;
            int wsCols = 0;
            while (wsEnd < line.Length && line[wsEnd] is ' ' or '\t')
            {
                wsCols += line[wsEnd] == '\t' ? IndentWidth : 1;
                wsEnd++;
            }

            int markerEnd = afterDelim + 1;
            int contentIndent = indentColumns + digits + 1 + (wsEnd == line.Length ? 1 : Math.Min(wsCols, IndentWidth));
            bool emptyOrdered = line[markerEnd..].IsWhiteSpace();

            return new LinePrefixInfo(
                QuoteDepth: quoteDepth,
                QuotePrefixLength: quotePrefixLength,
                IndentChars: indentChars,
                IndentColumns: indentColumns,
                ListKind: ListMarkerKind.Ordered,
                BulletChar: '\0',
                OrderedNumber: number,
                OrderedDelimiter: delimiter,
                NumberStart: markerStart,
                NumberLength: digits,
                TaskChecked: false,
                MarkerStart: markerStart,
                MarkerEnd: markerEnd,
                ContentIndentColumns: contentIndent,
                IsEmptyContent: emptyOrdered);
        }

        return new LinePrefixInfo(
            QuoteDepth: quoteDepth,
            QuotePrefixLength: quotePrefixLength,
            IndentChars: indentChars,
            IndentColumns: indentColumns,
            ListKind: ListMarkerKind.None,
            BulletChar: '\0',
            OrderedNumber: 0,
            OrderedDelimiter: '\0',
            NumberStart: 0,
            NumberLength: 0,
            TaskChecked: false,
            MarkerStart: markerStart,
            MarkerEnd: markerStart,
            ContentIndentColumns: indentColumns,
            IsEmptyContent: rest.IsWhiteSpace());
    }

    internal static string NormalizeQuotePrefixForContinuation(ReadOnlySpan<char> line, LinePrefixInfo info)
    {
        if (info.QuoteDepth == 0)
        {
            return "";
        }

        string raw = line[..info.QuotePrefixLength].ToString();
        return raw.EndsWith(' ') ? raw : raw + " ";
    }

    internal static TextEdit CreateMinimalEdit(
        string original,
        string updated,
        int newSelectionStart,
        int newSelectionLength)
    {
        int start = 0;
        int minLength = Math.Min(original.Length, updated.Length);
        while (start < minLength && original[start] == updated[start])
        {
            start++;
        }

        int origEnd = original.Length;
        int updEnd = updated.Length;
        while (origEnd > start && updEnd > start && original[origEnd - 1] == updated[updEnd - 1])
        {
            origEnd--;
            updEnd--;
        }

        return new TextEdit(
            ReplaceStart: start,
            ReplaceLength: origEnd - start,
            Replacement: updated[start..updEnd],
            NewSelectionStart: Math.Clamp(newSelectionStart, 0, updated.Length),
            NewSelectionLength: Math.Clamp(newSelectionLength, 0, updated.Length - Math.Clamp(newSelectionStart, 0, updated.Length)));
    }

    private static int SkipQuoteMarkers(ReadOnlySpan<char> line)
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

        return pos;
    }

    private static int CountQuoteDepth(ReadOnlySpan<char> prefix)
    {
        int count = 0;
        foreach (char c in prefix)
        {
            if (c == '>')
            {
                count++;
            }
        }
        return count;
    }
}
