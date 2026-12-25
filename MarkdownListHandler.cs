using System.Globalization;
using System.Text;

namespace MyDesk;

internal static class MarkdownListHandler
{
    private readonly record struct RenumberOverride(
        int QuoteDepth,
        int IndentColumns,
        int ExactLineStart,
        int MinLineStart,
        int StartNumber);

    internal static bool TryHandleEnter(
        string text,
        int selectionStart,
        int selectionLength,
        bool shiftPressed,
        string newLine,
        out TextEdit edit)
    {
        edit = default;
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        if (selectionStart > 0 && selectionStart < text.Length &&
            text[selectionStart - 1] == '\r' && text[selectionStart] == '\n')
        {
            selectionStart--;
        }
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        // Requirement 1.6: Shift+Enter only inserts a plain line break without generating list markers.
        if (shiftPressed)
        {
            edit = new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: selectionLength,
                Replacement: newLine,
                NewSelectionStart: selectionStart + newLine.Length,
                NewSelectionLength: 0);
            return true;
        }

        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        int caretInLine = selectionStart - line.Start;
        var lineSpan = text.AsSpan(line.Start, line.ContentLength);

        // Inside fenced code block: never generate list/quote markers, only inherit indentation.
        if (MarkdownContext.IsInsideFencedCodeBlock(text, line.Start))
        {
            return TryInheritPlainIndent(text, line, lineSpan, selectionStart, selectionLength, caretInLine, newLine, out edit);
        }

        var info = MarkdownContext.ParseLinePrefix(lineSpan);
        bool isRealList = info.HasListMarker &&
            MarkdownContext.IsIndentedInsideList(text, line.Start, info.IndentColumns, info.QuoteDepth);

        // Case 1: Real list item (ordered, unordered, or task list).
        if (isRealList)
        {
            // Do not split/corrupt if caret is placed inside or before the list marker.
            if (caretInLine < info.MarkerEnd)
            {
                return false;
            }

            // Requirement 1.5: Enter on an empty list item exits the current list format.
            if (selectionLength == 0 && info.IsEmptyContent && lineSpan[caretInLine..].IsWhiteSpace())
            {
                string replacementLine = info.HasQuote
                    ? MarkdownContext.NormalizeQuotePrefixForContinuation(lineSpan, info)
                    : "";
                int newCaret = line.Start + replacementLine.Length;

                if (info.ListKind == ListMarkerKind.Ordered)
                {
                    string updated = string.Concat(text.AsSpan(0, line.Start), replacementLine, text.AsSpan(line.ContentEnd));
                    RenumberOverride? reset = new RenumberOverride(
                        info.QuoteDepth,
                        info.IndentColumns,
                        ExactLineStart: -1,
                        MinLineStart: line.Start,
                        StartNumber: info.OrderedNumber);
                    (updated, newCaret, _) = RenumberLocalBlock(updated, line.Start, newCaret, newCaret, reset);
                    edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
                }
                else
                {
                    edit = new TextEdit(
                        ReplaceStart: line.Start,
                        ReplaceLength: line.ContentLength,
                        Replacement: replacementLine,
                        NewSelectionStart: newCaret,
                        NewSelectionLength: 0);
                }
                return true;
            }

            // Continue list on next line.
            string quotePrefix = MarkdownContext.NormalizeQuotePrefixForContinuation(lineSpan, info);
            string indentText = lineSpan.Slice(info.QuotePrefixLength, info.IndentChars).ToString();
            string markerText;
            switch (info.ListKind)
            {
                case ListMarkerKind.Unordered:
                    markerText = $"{info.BulletChar} ";
                    break;
                case ListMarkerKind.Task:
                    // Requirement 1.3: New task list item defaults to unchecked.
                    markerText = $"{info.BulletChar} [ ] ";
                    break;
                case ListMarkerKind.Ordered:
                    if (info.OrderedNumber >= 999_999_999)
                    {
                        return false;
                    }
                    markerText = $"{info.OrderedNumber + 1}{info.OrderedDelimiter} ";
                    break;
                default:
                    return false;
            }

            string insertion = newLine + quotePrefix + indentText + markerText;
            int selEnd = selectionStart + selectionLength;
            int nextCaret = selectionStart + insertion.Length;

            if (info.ListKind == ListMarkerKind.Ordered)
            {
                string nextText = string.Concat(text.AsSpan(0, selectionStart), insertion, text.AsSpan(selEnd));
                (nextText, nextCaret, _) = RenumberLocalBlock(nextText, line.Start, nextCaret, nextCaret);
                edit = MarkdownContext.CreateMinimalEdit(text, nextText, nextCaret, 0);
            }
            else
            {
                edit = new TextEdit(
                    ReplaceStart: selectionStart,
                    ReplaceLength: selectionLength,
                    Replacement: insertion,
                    NewSelectionStart: nextCaret,
                    NewSelectionLength: 0);
            }
            return true;
        }

        // Case 2: Blockquote without a list marker.
        if (info.HasQuote)
        {
            if (caretInLine < info.QuotePrefixLength)
            {
                return false;
            }

            // Requirement 1.5: Enter on an empty blockquote exits current quote level.
            if (selectionLength == 0 && info.IsEmptyContent && lineSpan[caretInLine..].IsWhiteSpace())
            {
                string replacementLine = StripInnermostQuoteLevel(lineSpan, info.QuoteDepth);
                edit = new TextEdit(
                    ReplaceStart: line.Start,
                    ReplaceLength: line.ContentLength,
                    Replacement: replacementLine,
                    NewSelectionStart: line.Start + replacementLine.Length,
                    NewSelectionLength: 0);
                return true;
            }

            string quotePrefix = MarkdownContext.NormalizeQuotePrefixForContinuation(lineSpan, info);
            int indentCopy = Math.Min(info.IndentChars, Math.Max(0, caretInLine - info.QuotePrefixLength));
            string indentText = indentCopy > 0
                ? lineSpan.Slice(info.QuotePrefixLength, indentCopy).ToString()
                : "";
            string insertion = newLine + quotePrefix + indentText;
            edit = new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: selectionLength,
                Replacement: insertion,
                NewSelectionStart: selectionStart + insertion.Length,
                NewSelectionLength: 0);
            return true;
        }

        // Case 3: Plain text / indented code block — inherit leading indentation.
        return TryInheritPlainIndent(text, line, lineSpan, selectionStart, selectionLength, caretInLine, newLine, out edit);
    }

    internal static bool TryHandleTab(
        string text,
        int selectionStart,
        int selectionLength,
        bool shiftPressed,
        out TextEdit edit)
    {
        edit = default;
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        if (selectionStart > 0 && selectionStart < text.Length &&
            text[selectionStart - 1] == '\r' && text[selectionStart] == '\n')
        {
            selectionStart--;
        }
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        int selectionEnd = selectionStart + selectionLength;

        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool isMultiLine = lines.Count > 1;

        if (!isMultiLine)
        {
            var line = lines[0];
            var lineSpan = text.AsSpan(line.Start, line.ContentLength);
            bool inFenced = MarkdownContext.IsInsideFencedCodeBlock(text, line.Start);
            var info = MarkdownContext.ParseLinePrefix(lineSpan);
            bool isListLine = !inFenced && info.HasListMarker &&
                MarkdownContext.IsIndentedInsideList(text, line.Start, info.IndentColumns, info.QuoteDepth);

            bool wholeLineSelected = selectionLength > 0 &&
                selectionStart <= line.Start &&
                selectionEnd >= line.ContentEnd;

            // Plain single-line Tab (not a list item and not full-line selected): insert 4 spaces at caret.
            if (!shiftPressed && !isListLine && !wholeLineSelected)
            {
                edit = new TextEdit(
                    ReplaceStart: selectionStart,
                    ReplaceLength: selectionLength,
                    Replacement: MarkdownContext.IndentSpaces,
                    NewSelectionStart: selectionStart + MarkdownContext.IndentWidth,
                    NewSelectionLength: 0);
                return true;
            }

            // Single-line list indent/outdent, full-line Tab, or Shift+Tab on any single line.
            int indentInsertPos = line.Start + info.QuotePrefixLength;
            if (!shiftPressed)
            {
                int oldIndent = info.IndentColumns;
                string updated = text.Insert(indentInsertPos, MarkdownContext.IndentSpaces);
                int newStart = selectionStart >= indentInsertPos ? selectionStart + MarkdownContext.IndentWidth : selectionStart;
                int newEnd = selectionEnd >= indentInsertPos ? selectionEnd + MarkdownContext.IndentWidth : selectionEnd;

                if (!inFenced && info.ListKind == ListMarkerKind.Ordered)
                {
                    int newIndent = oldIndent + MarkdownContext.IndentWidth;
                    // Moving into a deeper level starts at 1 if it's the first item there;
                    // also renumber the old level it departed from.
                    var reset = new RenumberOverride(info.QuoteDepth, newIndent, ExactLineStart: line.Start, MinLineStart: line.Start, StartNumber: 1);
                    (updated, newStart, newEnd) = RenumberLocalBlock(updated, line.Start, newStart, newEnd, reset);
                    var oldLevelReset = new RenumberOverride(info.QuoteDepth, oldIndent, ExactLineStart: -1, MinLineStart: line.Start, StartNumber: info.OrderedNumber);
                    (updated, newStart, newEnd) = RenumberLocalBlock(updated, line.Start, newStart, newEnd, oldLevelReset);
                }
                else if (!inFenced && isListLine)
                {
                    (updated, newStart, newEnd) = RenumberLocalBlock(updated, line.Start, newStart, newEnd);
                }

                edit = MarkdownContext.CreateMinimalEdit(text, updated, newStart, Math.Max(0, newEnd - newStart));
                return true;
            }
            else
            {
                int removeCount = CountOutdentChars(lineSpan[info.QuotePrefixLength..]);
                if (removeCount == 0)
                {
                    // Return true with empty no-op so Shift+Tab stays inside the editor instead of moving focus out.
                    edit = new TextEdit(selectionStart, 0, "", selectionStart, selectionLength);
                    return true;
                }

                int oldIndent = info.IndentColumns;
                string updated = text.Remove(indentInsertPos, removeCount);
                int newStart = AdjustOffsetAfterRemoval(selectionStart, indentInsertPos, removeCount);
                int newEnd = AdjustOffsetAfterRemoval(selectionEnd, indentInsertPos, removeCount);

                if (!inFenced && info.ListKind == ListMarkerKind.Ordered)
                {
                    int newIndent = Math.Max(0, oldIndent - MarkdownContext.IndentWidth);
                    var reset = new RenumberOverride(info.QuoteDepth, newIndent, ExactLineStart: line.Start, MinLineStart: line.Start, StartNumber: 1);
                    (updated, newStart, newEnd) = RenumberLocalBlock(updated, line.Start, newStart, newEnd, reset);
                    var oldLevelReset = new RenumberOverride(info.QuoteDepth, oldIndent, ExactLineStart: -1, MinLineStart: line.Start, StartNumber: 1);
                    (updated, newStart, newEnd) = RenumberLocalBlock(updated, line.Start, newStart, newEnd, oldLevelReset);
                }
                else if (!inFenced && isListLine)
                {
                    (updated, newStart, newEnd) = RenumberLocalBlock(updated, line.Start, newStart, newEnd);
                }

                edit = MarkdownContext.CreateMinimalEdit(text, updated, newStart, Math.Max(0, newEnd - newStart));
                return true;
            }
        }

        // Multi-line selection: uniformly indent or outdent all covered lines (Requirement 1.8).
        bool allEmpty = lines.All(l => text.AsSpan(l.Start, l.ContentLength).IsWhiteSpace());
        var sb = new StringBuilder(text.Length + (shiftPressed ? 0 : lines.Count * MarkdownContext.IndentWidth));
        int blockStart = lines[0].Start;
        int blockEnd = lines[^1].ContentEnd;
        sb.Append(text, 0, blockStart);

        int newSelStart = selectionStart;
        int newSelEnd = selectionEnd;
        int cumulativeDelta = 0;
        bool touchesOrderedList = false;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var lineSpan = text.AsSpan(line.Start, line.ContentLength);
            var info = MarkdownContext.ParseLinePrefix(lineSpan);
            if (info.ListKind == ListMarkerKind.Ordered)
            {
                touchesOrderedList = true;
            }

            int indentPos = line.Start + info.QuotePrefixLength;
            int lineDelta = 0;

            if (!shiftPressed)
            {
                if (!allEmpty && lineSpan.IsWhiteSpace())
                {
                    sb.Append(lineSpan);
                }
                else
                {
                    sb.Append(lineSpan[..info.QuotePrefixLength]);
                    sb.Append(MarkdownContext.IndentSpaces);
                    sb.Append(lineSpan[info.QuotePrefixLength..]);
                    lineDelta = MarkdownContext.IndentWidth;
                }
            }
            else
            {
                int removeCount = CountOutdentChars(lineSpan[info.QuotePrefixLength..]);
                sb.Append(lineSpan[..info.QuotePrefixLength]);
                sb.Append(lineSpan[(info.QuotePrefixLength + removeCount)..]);
                lineDelta = -removeCount;
            }

            // Map selection start & end cleanly across per-line edits.
            if (i == 0)
            {
                if (lineDelta > 0)
                {
                    if (selectionStart > indentPos || (selectionStart == indentPos && selectionStart == line.Start))
                    {
                        newSelStart = selectionStart + lineDelta;
                    }
                }
                else if (lineDelta < 0)
                {
                    newSelStart = AdjustOffsetAfterRemoval(selectionStart, indentPos, -lineDelta);
                }
            }

            if (selectionEnd >= line.Start && selectionEnd <= line.FullEnd)
            {
                int adjustedInLine;
                if (lineDelta >= 0)
                {
                    adjustedInLine = selectionEnd >= indentPos ? selectionEnd + lineDelta : selectionEnd;
                }
                else
                {
                    adjustedInLine = AdjustOffsetAfterRemoval(selectionEnd, indentPos, -lineDelta);
                }
                newSelEnd = adjustedInLine + cumulativeDelta;
            }

            cumulativeDelta += lineDelta;

            // Append original line ending between lines inside the block.
            if (i < lines.Count - 1)
            {
                sb.Append(text, line.ContentEnd, line.FullEnd - line.ContentEnd);
            }
        }

        sb.Append(text, blockEnd, text.Length - blockEnd);
        string multiUpdated = sb.ToString();

        if (touchesOrderedList && !MarkdownContext.IsInsideFencedCodeBlock(multiUpdated, blockStart))
        {
            (multiUpdated, newSelStart, newSelEnd) = RenumberLocalBlock(
                multiUpdated, blockStart, newSelStart, newSelEnd);
        }

        edit = MarkdownContext.CreateMinimalEdit(text, multiUpdated, newSelStart, Math.Max(0, newSelEnd - newSelStart));
        return true;
    }

    internal static bool TryHandleBackspace(
        string text,
        int selectionStart,
        int selectionLength,
        out TextEdit edit)
    {
        edit = default;
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        if (selectionStart > 0 && selectionStart < text.Length &&
            text[selectionStart - 1] == '\r' && text[selectionStart] == '\n')
        {
            selectionStart--;
        }
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        // Case 1: Non-empty selection deleting one or more ordered list items.
        if (selectionLength > 0)
        {
            return TryDeleteSelectionWithRenumber(text, selectionStart, selectionLength, out edit);
        }

        if (selectionStart == 0)
        {
            return false;
        }

        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        int caretInLine = selectionStart - line.Start;
        if (MarkdownContext.IsInsideFencedCodeBlock(text, line.Start))
        {
            return false;
        }

        var lineSpan = text.AsSpan(line.Start, line.ContentLength);
        var info = MarkdownContext.ParseLinePrefix(lineSpan);
        bool isRealList = info.HasListMarker &&
            MarkdownContext.IsIndentedInsideList(text, line.Start, info.IndentColumns, info.QuoteDepth);

        // Requirement 1.9: Backspace in an empty list item cancels the current list format.
        if (isRealList && info.IsEmptyContent && caretInLine >= info.MarkerEnd)
        {
            int removeStart = line.Start + info.MarkerStart;
            int removeLength = line.ContentEnd - removeStart;
            string updated = text.Remove(removeStart, removeLength);
            int newCaret = removeStart;

            if (info.ListKind == ListMarkerKind.Ordered)
            {
                var reset = new RenumberOverride(info.QuoteDepth, info.IndentColumns, ExactLineStart: -1, MinLineStart: line.Start, StartNumber: info.OrderedNumber);
                (updated, newCaret, _) = RenumberLocalBlock(updated, line.Start, newCaret, newCaret, reset);
            }

            edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
            return true;
        }

        // Backspace at the very start of a line (merging with previous line) when ordered list is affected.
        if (caretInLine == 0 && MarkdownContext.TryGetPreviousLine(text, line.Start, out var prevLine))
        {
            bool currentIsOrdered = isRealList && info.ListKind == ListMarkerKind.Ordered;
            bool nextIsOrdered = MarkdownContext.TryGetNextLine(text, line, out var nextLine) &&
                IsRealOrderedLine(text, nextLine);
            bool prevIsOrdered = IsRealOrderedLine(text, prevLine);

            if (currentIsOrdered || (prevIsOrdered && nextIsOrdered))
            {
                int removeStart = prevLine.ContentEnd;
                int removeLen = line.Start - prevLine.ContentEnd;
                string updated = text.Remove(removeStart, removeLen);
                int newCaret = removeStart;

                RenumberOverride? reset = currentIsOrdered
                    ? new RenumberOverride(info.QuoteDepth, info.IndentColumns, ExactLineStart: -1, MinLineStart: prevLine.Start + 1, StartNumber: info.OrderedNumber)
                    : null;
                (updated, newCaret, _) = RenumberLocalBlock(updated, prevLine.Start, newCaret, newCaret, reset);

                edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
                return true;
            }
        }

        // Backspace inside a non-empty ordered list marker (breaks its marker -> renumber following siblings;
        // if still a valid ordered marker after editing digits, keep the user's edited number).
        if (isRealList && info.ListKind == ListMarkerKind.Ordered &&
            caretInLine > info.NumberStart && caretInLine <= info.MarkerEnd)
        {
            string updated = text.Remove(selectionStart - 1, 1);
            int newCaret = selectionStart - 1;
            var updatedLine = MarkdownContext.GetLineBounds(updated, line.Start);
            var updatedInfo = MarkdownContext.ParseLinePrefix(updated.AsSpan(updatedLine.Start, updatedLine.ContentLength));
            bool stillSameOrderedMarker = updatedInfo.ListKind == ListMarkerKind.Ordered &&
                updatedInfo.QuoteDepth == info.QuoteDepth &&
                updatedInfo.IndentColumns == info.IndentColumns;
            RenumberOverride? reset = stillSameOrderedMarker
                ? null
                : new RenumberOverride(info.QuoteDepth, info.IndentColumns, ExactLineStart: -1, MinLineStart: line.Start + 1, StartNumber: info.OrderedNumber);
            (updated, newCaret, _) = RenumberLocalBlock(updated, line.Start, newCaret, newCaret, reset);
            edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
            return true;
        }

        return false;
    }

    internal static bool TryHandleDelete(
        string text,
        int selectionStart,
        int selectionLength,
        out TextEdit edit)
    {
        edit = default;
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        if (selectionStart > 0 && selectionStart < text.Length &&
            text[selectionStart - 1] == '\r' && text[selectionStart] == '\n')
        {
            selectionStart--;
        }
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        if (selectionLength > 0)
        {
            return TryDeleteSelectionWithRenumber(text, selectionStart, selectionLength, out edit);
        }

        if (selectionStart >= text.Length)
        {
            return false;
        }

        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        if (MarkdownContext.IsInsideFencedCodeBlock(text, line.Start))
        {
            return false;
        }

        // Delete at end of line pulling the next ordered list line up.
        if (selectionStart == line.ContentEnd && line.FullEnd > line.ContentEnd &&
            MarkdownContext.TryGetNextLine(text, line, out var nextLine))
        {
            var nextSpan = text.AsSpan(nextLine.Start, nextLine.ContentLength);
            var nextInfo = MarkdownContext.ParseLinePrefix(nextSpan);
            bool nextIsOrdered = nextInfo.ListKind == ListMarkerKind.Ordered &&
                MarkdownContext.IsIndentedInsideList(text, nextLine.Start, nextInfo.IndentColumns, nextInfo.QuoteDepth);
            bool prevIsOrdered = IsRealOrderedLine(text, line);

            if (nextIsOrdered || prevIsOrdered)
            {
                int removeLen = line.FullEnd - line.ContentEnd;
                string updated = text.Remove(line.ContentEnd, removeLen);
                int newCaret = selectionStart;
                RenumberOverride? reset = nextIsOrdered
                    ? new RenumberOverride(nextInfo.QuoteDepth, nextInfo.IndentColumns, ExactLineStart: -1, MinLineStart: line.Start + 1, StartNumber: nextInfo.OrderedNumber)
                    : null;
                (updated, newCaret, _) = RenumberLocalBlock(updated, line.Start, newCaret, newCaret, reset);
                edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
                return true;
            }
        }

        // Delete inside an ordered list marker.
        var lineSpan = text.AsSpan(line.Start, line.ContentLength);
        var info = MarkdownContext.ParseLinePrefix(lineSpan);
        int caretInLine = selectionStart - line.Start;
        if (info.ListKind == ListMarkerKind.Ordered &&
            MarkdownContext.IsIndentedInsideList(text, line.Start, info.IndentColumns, info.QuoteDepth) &&
            caretInLine >= info.NumberStart && caretInLine < info.MarkerEnd)
        {
            string updated = text.Remove(selectionStart, 1);
            int newCaret = selectionStart;
            var updatedLine = MarkdownContext.GetLineBounds(updated, line.Start);
            var updatedInfo = MarkdownContext.ParseLinePrefix(updated.AsSpan(updatedLine.Start, updatedLine.ContentLength));
            bool stillSameOrderedMarker = updatedInfo.ListKind == ListMarkerKind.Ordered &&
                updatedInfo.QuoteDepth == info.QuoteDepth &&
                updatedInfo.IndentColumns == info.IndentColumns;
            RenumberOverride? reset = stillSameOrderedMarker
                ? null
                : new RenumberOverride(info.QuoteDepth, info.IndentColumns, ExactLineStart: -1, MinLineStart: line.Start + 1, StartNumber: info.OrderedNumber);
            (updated, newCaret, _) = RenumberLocalBlock(updated, line.Start, newCaret, newCaret, reset);
            edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
            return true;
        }

        return false;
    }

    internal static (string Text, int SelStart, int SelEnd) RenumberOrderedListsAround(
        string text,
        int anchorOffset,
        int selectionStart,
        int selectionEnd) =>
        RenumberLocalBlock(text, anchorOffset, selectionStart, selectionEnd);

    internal static (string Text, int SelStart, int SelEnd) RenumberOrderedListsAfterLineTransform(
        string text,
        int blockStart,
        int blockEnd,
        int selectionStart,
        int selectionEnd,
        IReadOnlyList<(int QuoteDepth, int IndentColumns)> removedOrderedLevels)
    {
        (string updated, int selStart, int selEnd) = RenumberLocalBlock(text, blockStart, selectionStart, selectionEnd);
        if (removedOrderedLevels.Count == 0 || updated.Length == 0)
        {
            return (updated, selStart, selEnd);
        }

        // Re-locate the end of the transformed region in updated text and renumber any immediately following
        // ordered list items that were split off from the cleared/converted lines so they restart at 1.
        int endDelta = updated.Length - text.Length;
        int adjustedBlockEnd = Math.Clamp(blockEnd + endDelta, 0, updated.Length);
        var lastChangedLine = MarkdownContext.GetLineBounds(updated, adjustedBlockEnd);
        if (!MarkdownContext.TryGetNextLine(updated, lastChangedLine, out var afterLine) ||
            afterLine.Start == lastChangedLine.Start ||
            afterLine.Start >= updated.Length)
        {
            return (updated, selStart, selEnd);
        }

        // Allow a single blank line between the cleared item and the following ordered list.
        var scanAnchor = afterLine;
        if (updated.AsSpan(scanAnchor.Start, scanAnchor.ContentLength).IsWhiteSpace() &&
            MarkdownContext.TryGetNextLine(updated, scanAnchor, out var afterBlank) &&
            afterBlank.Start < updated.Length)
        {
            scanAnchor = afterBlank;
        }

        foreach (var (quoteDepth, indentColumns) in removedOrderedLevels)
        {
            var reset = new RenumberOverride(
                quoteDepth,
                indentColumns,
                ExactLineStart: -1,
                MinLineStart: scanAnchor.Start,
                StartNumber: 1);
            (updated, selStart, selEnd) = RenumberLocalBlock(updated, scanAnchor.Start, selStart, selEnd, reset);
        }

        return (updated, selStart, selEnd);
    }

    private static bool TryDeleteSelectionWithRenumber(
        string text,
        int selectionStart,
        int selectionLength,
        out TextEdit edit)
    {
        edit = default;
        var covered = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        if (covered.Count == 0 || MarkdownContext.IsInsideFencedCodeBlock(text, covered[0].Start))
        {
            return false;
        }

        LinePrefixInfo? firstDeletedOrdered = null;
        foreach (var line in covered)
        {
            var span = text.AsSpan(line.Start, line.ContentLength);
            var info = MarkdownContext.ParseLinePrefix(span);
            if (info.ListKind == ListMarkerKind.Ordered &&
                MarkdownContext.IsIndentedInsideList(text, line.Start, info.IndentColumns, info.QuoteDepth))
            {
                firstDeletedOrdered = info;
                break;
            }
        }

        // Also check the line immediately following the selection in case the selection ended right before an ordered item.
        bool followingOrdered = firstDeletedOrdered is not null ||
            (MarkdownContext.TryGetNextLine(text, covered[^1], out var after) && IsRealOrderedLine(text, after));

        if (firstDeletedOrdered is null && !followingOrdered)
        {
            return false;
        }

        string updated = text.Remove(selectionStart, selectionLength);
        int newCaret = selectionStart;
        int anchor = Math.Clamp(covered[0].Start, 0, updated.Length);

        RenumberOverride? reset = firstDeletedOrdered is { } deleted
            ? new RenumberOverride(deleted.QuoteDepth, deleted.IndentColumns, ExactLineStart: -1, MinLineStart: anchor, StartNumber: deleted.OrderedNumber)
            : null;
        (updated, newCaret, _) = RenumberLocalBlock(updated, anchor, newCaret, newCaret, reset);

        edit = MarkdownContext.CreateMinimalEdit(text, updated, newCaret, 0);
        return true;
    }

    private static bool TryInheritPlainIndent(
        string text,
        LineBounds line,
        ReadOnlySpan<char> lineSpan,
        int selectionStart,
        int selectionLength,
        int caretInLine,
        string newLine,
        out TextEdit edit)
    {
        edit = default;
        MarkdownContext.CountLeadingIndent(lineSpan, out int indentChars);
        int copyChars = Math.Min(indentChars, caretInLine);
        if (copyChars <= 0)
        {
            return false;
        }

        string insertion = newLine + lineSpan[..copyChars].ToString();
        edit = new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: insertion,
            NewSelectionStart: selectionStart + insertion.Length,
            NewSelectionLength: 0);
        return true;
    }

    private static string StripInnermostQuoteLevel(ReadOnlySpan<char> lineSpan, int quoteDepth)
    {
        if (quoteDepth <= 1)
        {
            return "";
        }

        // Keep quoteDepth - 1 leading `> ` levels.
        int remaining = quoteDepth - 1;
        int pos = 0;
        while (pos < lineSpan.Length && remaining > 0)
        {
            int spaces = 0;
            while (pos < lineSpan.Length && lineSpan[pos] == ' ' && spaces < 3)
            {
                pos++;
                spaces++;
            }

            if (pos < lineSpan.Length && lineSpan[pos] == '>')
            {
                pos++;
                if (pos < lineSpan.Length && lineSpan[pos] == ' ')
                {
                    pos++;
                }
                remaining--;
            }
            else
            {
                break;
            }
        }

        string prefix = lineSpan[..pos].ToString();
        return prefix.EndsWith(' ') ? prefix : prefix + " ";
    }

    private static int CountOutdentChars(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
        {
            return 0;
        }

        if (span[0] == '\t')
        {
            return 1;
        }

        int spaces = 0;
        while (spaces < span.Length && spaces < MarkdownContext.IndentWidth && span[spaces] == ' ')
        {
            spaces++;
        }

        return spaces;
    }

    private static int AdjustOffsetAfterRemoval(int offset, int removeStart, int removeCount)
    {
        if (offset <= removeStart)
        {
            return offset;
        }

        if (offset < removeStart + removeCount)
        {
            return removeStart;
        }

        return offset - removeCount;
    }

    private static bool IsRealOrderedLine(string text, LineBounds line)
    {
        var span = text.AsSpan(line.Start, line.ContentLength);
        var info = MarkdownContext.ParseLinePrefix(span);
        return info.ListKind == ListMarkerKind.Ordered &&
            MarkdownContext.IsIndentedInsideList(text, line.Start, info.IndentColumns, info.QuoteDepth);
    }

    private sealed class ListLevel(
        int quoteDepth,
        int indentColumns,
        int contentIndentColumns,
        bool isOrdered,
        char delimiter,
        int nextNumber)
    {
        public int QuoteDepth { get; } = quoteDepth;
        public int IndentColumns { get; } = indentColumns;
        public int ContentIndentColumns { get; } = contentIndentColumns;
        public bool IsOrdered { get; } = isOrdered;
        public char Delimiter { get; } = delimiter;
        public int NextNumber { get; set; } = nextNumber;
    }

    /// <summary>
    /// Scans ONLY the local contiguous list block surrounding anchorOffset and renumbers ordered list items
    /// at each level without parsing the whole document.
    /// </summary>
    private static (string Text, int SelStart, int SelEnd) RenumberLocalBlock(
        string text,
        int anchorOffset,
        int selStart,
        int selEnd,
        RenumberOverride? reset = null)
    {
        if (text.Length == 0)
        {
            return (text, selStart, selEnd);
        }

        var anchorLine = MarkdownContext.GetLineBounds(text, Math.Clamp(anchorOffset, 0, text.Length));

        // Walk upward to find the start of the local contiguous list block.
        var blockFirst = anchorLine;
        int blankUp = 0;
        var scanUp = anchorLine;
        while (MarkdownContext.TryGetPreviousLine(text, scanUp.Start, out var prev))
        {
            var prevSpan = text.AsSpan(prev.Start, prev.ContentLength);
            var prevInfo = MarkdownContext.ParseLinePrefix(prevSpan);
            var afterQuote = prevSpan[prevInfo.QuotePrefixLength..];

            if (afterQuote.IsWhiteSpace())
            {
                blankUp++;
                if (blankUp > 1)
                {
                    break;
                }
                scanUp = prev;
                continue;
            }

            if (IsBlockBoundary(afterQuote, prevInfo))
            {
                break;
            }

            blankUp = 0;
            blockFirst = prev;
            scanUp = prev;
        }

        // Walk downward to find the end of the local contiguous list block.
        var blockLines = new List<LineBounds>();
        var cursor = blockFirst;
        int blankDown = 0;
        bool passedAnchor = false;
        while (true)
        {
            var span = text.AsSpan(cursor.Start, cursor.ContentLength);
            var info = MarkdownContext.ParseLinePrefix(span);
            var afterQuote = span[info.QuotePrefixLength..];

            if (cursor.Start >= anchorLine.Start)
            {
                passedAnchor = true;
            }

            if (passedAnchor && cursor.Start > anchorLine.Start)
            {
                if (afterQuote.IsWhiteSpace())
                {
                    blankDown++;
                    if (blankDown > 1)
                    {
                        break;
                    }
                }
                else if (IsBlockBoundary(afterQuote, info))
                {
                    break;
                }
                else
                {
                    blankDown = 0;
                }
            }

            blockLines.Add(cursor);
            if (!MarkdownContext.TryGetNextLine(text, cursor, out var next) || next.Start == cursor.Start)
            {
                break;
            }

            if (next.Start >= text.Length && next.ContentLength == 0)
            {
                break;
            }

            cursor = next;
        }

        // Check whether blockFirst starts inside a fenced code block (single lightweight check).
        bool inFence = MarkdownContext.IsInsideFencedCodeBlock(text, blockFirst.Start, out char fenceChar, out int fenceLen);

        var stack = new List<ListLevel>();
        var replacements = new List<(int Start, int Length, string Replacement)>();
        bool resetConsumed = false;
        int consecutiveBlanks = 0;

        foreach (var line in blockLines)
        {
            var span = text.AsSpan(line.Start, line.ContentLength);
            var info = MarkdownContext.ParseLinePrefix(span);
            var effective = span[info.QuotePrefixLength..];

            if (inFence)
            {
                if (MarkdownContext.IsClosingFence(effective, fenceChar, fenceLen))
                {
                    inFence = false;
                    fenceChar = '\0';
                    fenceLen = 0;
                }
                continue;
            }

            if (MarkdownContext.TryParseOpeningFence(effective, out char openChar, out int openLen, out int fenceIndentChars))
            {
                int fenceIndentCols = MarkdownContext.CountLeadingIndent(effective[..fenceIndentChars], out _);
                if (fenceIndentCols <= 3 || stack.Count > 0)
                {
                    inFence = true;
                    fenceChar = openChar;
                    fenceLen = openLen;
                    if (fenceIndentCols == 0)
                    {
                        stack.Clear();
                    }
                    continue;
                }
            }

            if (effective.IsWhiteSpace())
            {
                consecutiveBlanks++;
                if (consecutiveBlanks > 1)
                {
                    stack.Clear();
                }
                continue;
            }

            consecutiveBlanks = 0;

            // Pop levels deeper than current line's quote depth or indent.
            while (stack.Count > 0 &&
                   (stack[^1].QuoteDepth > info.QuoteDepth ||
                    (stack[^1].QuoteDepth == info.QuoteDepth && stack[^1].IndentColumns > info.IndentColumns)))
            {
                stack.RemoveAt(stack.Count - 1);
            }

            // Determine if this line is a real list item (root indent >= 4 with empty stack is indented code block).
            bool hasParentList = stack.Any(l => l.QuoteDepth == info.QuoteDepth && l.IndentColumns <= info.IndentColumns);
            bool isRealList = info.HasListMarker && (info.IndentColumns < MarkdownContext.IndentWidth || hasParentList);

            if (isRealList && info.ListKind == ListMarkerKind.Ordered)
            {
                ListLevel? top = stack.Count > 0 ? stack[^1] : null;
                if (top is not null &&
                    top.QuoteDepth == info.QuoteDepth &&
                    top.IndentColumns == info.IndentColumns &&
                    top.IsOrdered &&
                    top.Delimiter == info.OrderedDelimiter)
                {
                    int expected = top.NextNumber;
                    top.NextNumber = expected + 1;
                    if (info.OrderedNumber != expected)
                    {
                        replacements.Add((line.Start + info.NumberStart, info.NumberLength,
                            expected.ToString(CultureInfo.InvariantCulture)));
                    }
                }
                else
                {
                    // Pop any non-matching list level at the exact same quoteDepth & indent.
                    if (top is not null && top.QuoteDepth == info.QuoteDepth && top.IndentColumns == info.IndentColumns)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    int startNum = info.OrderedNumber;
                    if (!resetConsumed && reset is { } r &&
                        r.QuoteDepth == info.QuoteDepth &&
                        r.IndentColumns == info.IndentColumns &&
                        (r.ExactLineStart >= 0 ? r.ExactLineStart == line.Start : line.Start >= r.MinLineStart))
                    {
                        startNum = Math.Max(1, r.StartNumber);
                        resetConsumed = true;
                        if (info.OrderedNumber != startNum)
                        {
                            replacements.Add((line.Start + info.NumberStart, info.NumberLength,
                                startNum.ToString(CultureInfo.InvariantCulture)));
                        }
                    }

                    stack.Add(new ListLevel(
                        info.QuoteDepth,
                        info.IndentColumns,
                        info.ContentIndentColumns,
                        isOrdered: true,
                        info.OrderedDelimiter,
                        startNum + 1));
                }
            }
            else if (isRealList)
            {
                // Unordered or task list item breaks any ordered list at the exact same level.
                if (stack.Count > 0 &&
                    stack[^1].QuoteDepth == info.QuoteDepth &&
                    stack[^1].IndentColumns == info.IndentColumns)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                stack.Add(new ListLevel(
                    info.QuoteDepth,
                    info.IndentColumns,
                    info.ContentIndentColumns,
                    isOrdered: false,
                    delimiter: '\0',
                    nextNumber: 0));
            }
            else
            {
                // Non-list non-blank line: pop list levels that this line does not indent into.
                while (stack.Count > 0 &&
                       (stack[^1].QuoteDepth > info.QuoteDepth ||
                        (stack[^1].QuoteDepth == info.QuoteDepth && info.IndentColumns < stack[^1].ContentIndentColumns)))
                {
                    stack.RemoveAt(stack.Count - 1);
                }
            }
        }

        if (replacements.Count == 0)
        {
            return (text, selStart, selEnd);
        }

        // Apply replacements left-to-right and adjust selection offsets accurately.
        var result = new StringBuilder(text.Length + 16);
        int lastPos = 0;
        int newSelStart = selStart;
        int newSelEnd = selEnd;
        int deltaStart = 0;
        int deltaEnd = 0;

        foreach (var (repStart, repLen, repText) in replacements)
        {
            result.Append(text, lastPos, repStart - lastPos);
            result.Append(repText);
            lastPos = repStart + repLen;

            int diff = repText.Length - repLen;
            if (diff != 0)
            {
                if (selStart >= repStart + repLen)
                {
                    deltaStart += diff;
                }
                else if (selStart > repStart)
                {
                    deltaStart += Math.Clamp(selStart - repStart, 0, repText.Length) - (selStart - repStart);
                }

                if (selEnd >= repStart + repLen)
                {
                    deltaEnd += diff;
                }
                else if (selEnd > repStart)
                {
                    deltaEnd += Math.Clamp(selEnd - repStart, 0, repText.Length) - (selEnd - repStart);
                }
            }
        }

        result.Append(text, lastPos, text.Length - lastPos);
        return (result.ToString(), newSelStart + deltaStart, newSelEnd + deltaEnd);
    }

    private static bool IsBlockBoundary(ReadOnlySpan<char> afterQuote, LinePrefixInfo info)
    {
        if (info.HasListMarker)
        {
            return false;
        }

        // Indented continuation line (or indented sub-item) stays within the list block.
        if (info.IndentColumns >= 2)
        {
            return false;
        }

        // Top-level plain paragraph, heading, thematic break, or fence breaks a list block.
        return true;
    }
}
