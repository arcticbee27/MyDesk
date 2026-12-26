using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MyDesk;

internal enum MarkdownFormatCommand
{
    Bold,
    Italic,
    Strikethrough,
    Link,
    InlineCode,
    CodeBlock,
    Heading1,
    Heading2,
    Heading3,
    Heading4,
    Heading5,
    Heading6,
    Paragraph,
    OrderedList,
    UnorderedList,
    Blockquote,
    Table,
    InlineMath,
    DisplayMath,
    Highlight,
    Subscript,
    Superscript,
    TaskList,
    Footnote,
    Toc,
    CalloutNote,
    CalloutWarning,
    CalloutInfo
}

internal static class MarkdownFormatHandler
{
    private static readonly Regex MarkdownLinkRegex = new(
        @"^\[(?<label>[^\[\]\r\n]*)\]\((?<url>[^\r\n()]*)\)$",
        RegexOptions.CultureInvariant);

    internal static bool TryApply(
        MarkdownFormatCommand command,
        string text,
        int selectionStart,
        int selectionLength,
        string newLine,
        out TextEdit edit)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        switch (command)
        {
            case MarkdownFormatCommand.Bold:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "**", isSingleStarItalic: false);
                return true;
            case MarkdownFormatCommand.Italic:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "*", isSingleStarItalic: true);
                return true;
            case MarkdownFormatCommand.Strikethrough:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "~~", isSingleStarItalic: false);
                return true;
            case MarkdownFormatCommand.InlineCode:
                edit = ToggleInlineCode(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.Link:
                edit = ToggleLink(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.CodeBlock:
                edit = ToggleCodeBlock(text, selectionStart, selectionLength, newLine);
                return true;
            case MarkdownFormatCommand.Heading1:
            case MarkdownFormatCommand.Heading2:
            case MarkdownFormatCommand.Heading3:
            case MarkdownFormatCommand.Heading4:
            case MarkdownFormatCommand.Heading5:
            case MarkdownFormatCommand.Heading6:
                int level = (int)command - (int)MarkdownFormatCommand.Heading1 + 1;
                edit = ToggleHeading(text, selectionStart, selectionLength, level);
                return true;
            case MarkdownFormatCommand.Paragraph:
                edit = ClearParagraphFormatting(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.OrderedList:
                edit = ToggleOrderedList(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.UnorderedList:
                edit = ToggleUnorderedList(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.Blockquote:
                edit = ToggleBlockquote(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.Table:
                edit = InsertTable(text, selectionStart, selectionLength, newLine);
                return true;
            case MarkdownFormatCommand.InlineMath:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "$", isSingleStarItalic: false);
                return true;
            case MarkdownFormatCommand.DisplayMath:
                edit = InsertDisplayMath(text, selectionStart, selectionLength, newLine);
                return true;
            case MarkdownFormatCommand.Highlight:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "==", isSingleStarItalic: false);
                return true;
            case MarkdownFormatCommand.Subscript:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "~", isSingleStarItalic: false);
                return true;
            case MarkdownFormatCommand.Superscript:
                edit = ToggleInlineMarker(text, selectionStart, selectionLength, "^", isSingleStarItalic: false);
                return true;
            case MarkdownFormatCommand.TaskList:
                edit = ToggleTaskList(text, selectionStart, selectionLength);
                return true;
            case MarkdownFormatCommand.Footnote:
                edit = InsertFootnote(text, selectionStart, selectionLength, newLine);
                return true;
            case MarkdownFormatCommand.Toc:
                edit = InsertBlockSnippet(text, selectionStart, selectionLength, "[TOC]", "", newLine);
                return true;
            case MarkdownFormatCommand.CalloutNote:
                edit = InsertCalloutBlock(text, selectionStart, selectionLength, "note", newLine);
                return true;
            case MarkdownFormatCommand.CalloutWarning:
                edit = InsertCalloutBlock(text, selectionStart, selectionLength, "warning", newLine);
                return true;
            case MarkdownFormatCommand.CalloutInfo:
                edit = InsertCalloutBlock(text, selectionStart, selectionLength, "info", newLine);
                return true;
            default:
                edit = default;
                return false;
        }
    }

    private static TextEdit ToggleInlineMarker(
        string text,
        int selectionStart,
        int selectionLength,
        string marker,
        bool isSingleStarItalic)
    {
        int mLen = marker.Length;
        int selectionEnd = selectionStart + selectionLength;

        if (selectionLength == 0)
        {
            // Toggle off if caret is immediately between empty matching markers.
            if (HasOuterMarker(text, selectionStart, selectionStart, marker, isSingleStarItalic))
            {
                return new TextEdit(
                    ReplaceStart: selectionStart - mLen,
                    ReplaceLength: mLen * 2,
                    Replacement: "",
                    NewSelectionStart: selectionStart - mLen,
                    NewSelectionLength: 0);
            }

            // Insert empty marker pair and place caret in the middle.
            return new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: 0,
                Replacement: marker + marker,
                NewSelectionStart: selectionStart + mLen,
                NewSelectionLength: 0);
        }

        // Case 1: Outer surrounding text already has the marker immediately around selection.
        if (HasOuterMarker(text, selectionStart, selectionEnd, marker, isSingleStarItalic))
        {
            string inner = text.Substring(selectionStart, selectionLength);
            return new TextEdit(
                ReplaceStart: selectionStart - mLen,
                ReplaceLength: selectionLength + mLen * 2,
                Replacement: inner,
                NewSelectionStart: selectionStart - mLen,
                NewSelectionLength: selectionLength);
        }

        // Guard against conflicting outer double markers:
        // - InlineMath ($) inside $$...$$ would produce invalid $$$...$$$.
        // - Subscript (~) inside line-start ~~...~~ would produce ~~~...~~~ (CommonMark tilde code fence).
        if (marker is "$" or "~")
        {
            char ch = marker[0];
            int leftCount = CountAdjacentChar(text, selectionStart - 1, -1, ch);
            int rightCount = CountAdjacentChar(text, selectionEnd, +1, ch);
            if (leftCount >= 2 && (leftCount & 1) == 0 && rightCount >= 2 && (rightCount & 1) == 0 &&
                (ch == '$' || IsLineStartTildeRun(text, selectionStart - leftCount)))
            {
                return new TextEdit(selectionStart, 0, "", selectionStart, selectionLength);
            }
        }

        // Case 2: Selected text itself is wrapped in the marker.
        string selected = text.Substring(selectionStart, selectionLength);
        if (IsSelectedWrappedByMarker(selected, marker, isSingleStarItalic))
        {
            string unwrapped = selected.Substring(mLen, selected.Length - mLen * 2);
            return new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: selectionLength,
                Replacement: unwrapped,
                NewSelectionStart: selectionStart,
                NewSelectionLength: unwrapped.Length);
        }

        // Avoid wrapping an entire $$...$$ or line-start ~~...~~ selection with a single $ or ~.
        if (marker is "$" or "~")
        {
            char ch = marker[0];
            int selLeft = CountAdjacentChar(selected, 0, +1, ch);
            int selRight = CountAdjacentChar(selected, selected.Length - 1, -1, ch);
            if (selLeft >= 2 && (selLeft & 1) == 0 && selRight >= 2 && (selRight & 1) == 0 &&
                (ch == '$' || IsLineStartTildeRun(text, selectionStart)))
            {
                return new TextEdit(selectionStart, 0, "", selectionStart, selectionLength);
            }
        }

        // Case 3: Wrap selection with marker, keeping inner content selected for easy toggle/chaining.
        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: marker + selected + marker,
            NewSelectionStart: selectionStart + mLen,
            NewSelectionLength: selectionLength);
    }

    private static bool HasOuterMarker(
        string text,
        int innerStart,
        int innerEnd,
        string marker,
        bool isSingleStarItalic)
    {
        int mLen = marker.Length;
        if (innerStart < mLen || innerEnd + mLen > text.Length)
        {
            return false;
        }

        if (!text.AsSpan(innerStart - mLen, mLen).Equals(marker.AsSpan(), StringComparison.Ordinal) ||
            !text.AsSpan(innerEnd, mLen).Equals(marker.AsSpan(), StringComparison.Ordinal))
        {
            return false;
        }

        bool isSingleCharRepeatable = isSingleStarItalic || marker is "~" or "$";
        if (isSingleCharRepeatable)
        {
            char ch = marker[0];
            int leftCount = CountAdjacentChar(text, innerStart - 1, -1, ch);
            int rightCount = CountAdjacentChar(text, innerEnd, +1, ch);
            // Single-char markers (*, ~, $) require an odd run count so they never strip half of **, ~~, or $$.
            return (leftCount & 1) == 1 && (rightCount & 1) == 1;
        }

        return true;
    }

    private static bool IsSelectedWrappedByMarker(string selected, string marker, bool isSingleStarItalic)
    {
        int mLen = marker.Length;
        if (selected.Length < mLen * 2 ||
            !selected.StartsWith(marker, StringComparison.Ordinal) ||
            !selected.EndsWith(marker, StringComparison.Ordinal))
        {
            return false;
        }

        bool isSingleCharRepeatable = isSingleStarItalic || marker is "~" or "$";
        if (isSingleCharRepeatable)
        {
            char ch = marker[0];
            int leftCount = CountAdjacentChar(selected, 0, +1, ch);
            int rightCount = CountAdjacentChar(selected, selected.Length - 1, -1, ch);
            if ((leftCount & 1) == 0 || (rightCount & 1) == 0)
            {
                return false;
            }
        }

        // Ensure there isn't a separate closing+opening pair inside (e.g. "**a** and **b**").
        if (selected.Length > mLen * 2)
        {
            string inner = selected.Substring(mLen, selected.Length - mLen * 2);
            if (!isSingleCharRepeatable && inner.Contains(marker, StringComparison.Ordinal))
            {
                return false;
            }

            if (isSingleCharRepeatable)
            {
                char ch = marker[0];
                // Allow doubled markers inside tripled markers (e.g. **bold** inside ***bold-italic***),
                // but disallow "*a* and *b*".
                int idx = 0;
                while (idx < inner.Length)
                {
                    if (inner[idx] == ch)
                    {
                        int run = 0;
                        while (idx + run < inner.Length && inner[idx + run] == ch)
                        {
                            run++;
                        }
                        if ((run & 1) == 1 && idx > 0 && idx + run < inner.Length)
                        {
                            return false;
                        }
                        idx += run;
                    }
                    else
                    {
                        idx++;
                    }
                }
            }
        }

        return true;
    }

    private static bool IsLineStartTildeRun(string text, int runStart)
    {
        if (runStart < 0 || runStart >= text.Length)
        {
            return false;
        }

        var line = MarkdownContext.GetLineBounds(text, runStart);
        int spaces = 0;
        for (int i = line.Start; i < runStart; i++)
        {
            if (text[i] == ' ')
            {
                spaces++;
                if (spaces > 3)
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static int CountAdjacentChar(string text, int startIndex, int step, char ch)
    {
        int count = 0;
        int i = startIndex;
        while (i >= 0 && i < text.Length && text[i] == ch)
        {
            count++;
            i += step;
        }
        return count;
    }

    private static TextEdit ToggleInlineCode(string text, int selectionStart, int selectionLength)
    {
        int selectionEnd = selectionStart + selectionLength;

        if (selectionLength == 0)
        {
            if (selectionStart >= 1 && selectionStart < text.Length &&
                text[selectionStart - 1] == '`' && text[selectionStart] == '`')
            {
                return new TextEdit(selectionStart - 1, 2, "", selectionStart - 1, 0);
            }

            return new TextEdit(selectionStart, 0, "``", selectionStart + 1, 0);
        }

        // Outer single/multi backtick fence immediately surrounding selection (with optional CommonMark single-space padding).
        int leftTicks = CountAdjacentChar(text, selectionStart - 1, -1, '`');
        int rightTicks = CountAdjacentChar(text, selectionEnd, +1, '`');
        if (leftTicks > 0 && leftTicks == rightTicks)
        {
            string inner = text.Substring(selectionStart, selectionLength);
            return new TextEdit(
                ReplaceStart: selectionStart - leftTicks,
                ReplaceLength: selectionLength + leftTicks * 2,
                Replacement: inner,
                NewSelectionStart: selectionStart - leftTicks,
                NewSelectionLength: selectionLength);
        }

        if (selectionStart >= 2 && selectionEnd + 2 <= text.Length &&
            text[selectionStart - 1] == ' ' && text[selectionEnd] == ' ')
        {
            int paddedLeft = CountAdjacentChar(text, selectionStart - 2, -1, '`');
            int paddedRight = CountAdjacentChar(text, selectionEnd + 1, +1, '`');
            if (paddedLeft > 0 && paddedLeft == paddedRight)
            {
                string inner = text.Substring(selectionStart, selectionLength);
                return new TextEdit(
                    ReplaceStart: selectionStart - 1 - paddedLeft,
                    ReplaceLength: selectionLength + 2 + paddedLeft * 2,
                    Replacement: inner,
                    NewSelectionStart: selectionStart - 1 - paddedLeft,
                    NewSelectionLength: selectionLength);
            }
        }

        // Selection itself wrapped in matching backtick runs.
        string selected = text.Substring(selectionStart, selectionLength);
        int selLeft = CountAdjacentChar(selected, 0, +1, '`');
        int selRight = CountAdjacentChar(selected, selected.Length - 1, -1, '`');
        if (selLeft > 0 && selLeft == selRight && selected.Length >= selLeft * 2)
        {
            string inner = selected.Substring(selLeft, selected.Length - selLeft * 2);
            if (!inner.Contains(new string('`', selLeft), StringComparison.Ordinal))
            {
                if (inner.Length >= 2 && inner[0] == ' ' && inner[^1] == ' ' && inner.Any(c => c != ' '))
                {
                    inner = inner[1..^1];
                }
                return new TextEdit(
                    ReplaceStart: selectionStart,
                    ReplaceLength: selectionLength,
                    Replacement: inner,
                    NewSelectionStart: selectionStart,
                    NewSelectionLength: inner.Length);
            }
        }

        // Choose minimal backtick fence longer than any internal run.
        int maxRun = 0;
        int run = 0;
        foreach (char c in selected)
        {
            run = c == '`' ? run + 1 : 0;
            if (run > maxRun)
            {
                maxRun = run;
            }
        }

        string fence = new string('`', maxRun + 1);
        bool needsPadding = selected.Length > 0 && (selected[0] == '`' || selected[^1] == '`');
        string replacement = needsPadding
            ? $"{fence} {selected} {fence}"
            : fence + selected + fence;
        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: replacement,
            NewSelectionStart: selectionStart + fence.Length + (needsPadding ? 1 : 0),
            NewSelectionLength: selectionLength);
    }

    private static TextEdit ToggleLink(string text, int selectionStart, int selectionLength)
    {
        int selectionEnd = selectionStart + selectionLength;

        if (selectionLength == 0)
        {
            // Toggle off if caret is inside empty [](url) or []().
            if (selectionStart >= 1 && text[selectionStart - 1] == '[' &&
                (selectionStart == 1 || text[selectionStart - 2] != '!'))
            {
                int tailStart = selectionStart;
                if (tailStart + 6 <= text.Length && text.AsSpan(tailStart, 6).Equals("](url)".AsSpan(), StringComparison.Ordinal))
                {
                    return new TextEdit(selectionStart - 1, 7, "", selectionStart - 1, 0);
                }
                if (tailStart + 3 <= text.Length && text.AsSpan(tailStart, 3).Equals("]()".AsSpan(), StringComparison.Ordinal))
                {
                    return new TextEdit(selectionStart - 1, 4, "", selectionStart - 1, 0);
                }
            }

            return new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: 0,
                Replacement: "[](url)",
                NewSelectionStart: selectionStart + 1,
                NewSelectionLength: 0);
        }

        string selected = text.Substring(selectionStart, selectionLength);

        // Toggle off if selection itself is [label](url).
        var match = MarkdownLinkRegex.Match(selected);
        if (match.Success)
        {
            string label = match.Groups["label"].Value;
            return new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: selectionLength,
                Replacement: label,
                NewSelectionStart: selectionStart,
                NewSelectionLength: label.Length);
        }

        // Toggle off if outer text is [ + selected + ](url).
        if (selectionStart >= 1 && text[selectionStart - 1] == '[' &&
            (selectionStart == 1 || text[selectionStart - 2] != '!') &&
            selectionEnd + 2 <= text.Length && text[selectionEnd] == ']' && text[selectionEnd + 1] == '(')
        {
            int closeParen = text.IndexOf(')', selectionEnd + 2);
            int nextBreak = text.IndexOfAny(['\r', '\n'], selectionEnd + 2);
            if (closeParen > selectionEnd + 1 && (nextBreak < 0 || closeParen < nextBreak))
            {
                return new TextEdit(
                    ReplaceStart: selectionStart - 1,
                    ReplaceLength: closeParen - (selectionStart - 1) + 1,
                    Replacement: selected,
                    NewSelectionStart: selectionStart - 1,
                    NewSelectionLength: selected.Length);
            }
        }

        // If selected text is already a URL, put it in the URL slot and place caret inside [].
        if ((selected.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             selected.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
            selected.IndexOfAny([' ', '\t', '\r', '\n']) < 0)
        {
            string link = $"[]({selected})";
            return new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: selectionLength,
                Replacement: link,
                NewSelectionStart: selectionStart + 1,
                NewSelectionLength: 0);
        }

        // Wrap selection as [selected](url) and select "url" for immediate input.
        string wrapped = $"[{selected}](url)";
        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: wrapped,
            NewSelectionStart: selectionStart + 1 + selected.Length + 2,
            NewSelectionLength: 3);
    }

    internal static TextEdit WrapCodeBlock(
        string text,
        int selectionStart,
        int selectionLength,
        string newLine,
        string language)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        if (string.IsNullOrWhiteSpace(language))
        {
            return ToggleCodeBlock(text, selectionStart, selectionLength, newLine);
        }

        return BuildCodeBlockWrapEdit(text, selectionStart, selectionLength, newLine, language.Trim());
    }

    private static TextEdit ToggleCodeBlock(string text, int selectionStart, int selectionLength, string newLine)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);

        // Toggle off Case 1: selection covers opening and closing fence lines.
        if (lines.Count >= 2)
        {
            var firstSpan = text.AsSpan(lines[0].Start, lines[0].ContentLength);
            var lastSpan = text.AsSpan(lines[^1].Start, lines[^1].ContentLength);
            if (MarkdownContext.TryParseOpeningFence(firstSpan, out char fc, out int fl, out _) &&
                MarkdownContext.IsClosingFence(lastSpan, fc, fl))
            {
                int innerStart = lines[0].FullEnd;
                int innerEnd = lines[^1].Start;
                string inner = innerEnd > innerStart ? text.Substring(innerStart, innerEnd - innerStart) : "";
                // Trim trailing newline immediately before closing fence.
                if (inner.EndsWith("\r\n", StringComparison.Ordinal))
                {
                    inner = inner[..^2];
                }
                else if (inner.EndsWith('\n') || inner.EndsWith('\r'))
                {
                    inner = inner[..^1];
                }

                return new TextEdit(
                    ReplaceStart: lines[0].Start,
                    ReplaceLength: lines[^1].ContentEnd - lines[0].Start,
                    Replacement: inner,
                    NewSelectionStart: lines[0].Start,
                    NewSelectionLength: inner.Length);
            }
        }

        // Toggle off Case 2: line immediately before selection is opening fence and line immediately after is closing fence.
        if (lines.Count >= 1 &&
            MarkdownContext.IsInsideFencedCodeBlock(text, lines[0].Start) &&
            MarkdownContext.TryGetPreviousLine(text, lines[0].Start, out var prevLine) &&
            MarkdownContext.TryGetNextLine(text, lines[^1], out var nextLine) &&
            nextLine.Start != lines[^1].Start)
        {
            var prevSpan = text.AsSpan(prevLine.Start, prevLine.ContentLength);
            var nextSpan = text.AsSpan(nextLine.Start, nextLine.ContentLength);
            if (MarkdownContext.TryParseOpeningFence(prevSpan, out char fc, out int fl, out _) &&
                MarkdownContext.IsClosingFence(nextSpan, fc, fl))
            {
                int innerStart = lines[0].Start;
                int innerEnd = lines[^1].ContentEnd;
                string inner = text.Substring(innerStart, innerEnd - innerStart);
                return new TextEdit(
                    ReplaceStart: prevLine.Start,
                    ReplaceLength: nextLine.ContentEnd - prevLine.Start,
                    Replacement: inner,
                    NewSelectionStart: prevLine.Start,
                    NewSelectionLength: inner.Length);
            }
        }

        return BuildCodeBlockWrapEdit(text, selectionStart, selectionLength, newLine, language: "");
    }

    private static TextEdit BuildCodeBlockWrapEdit(
        string text,
        int selectionStart,
        int selectionLength,
        string newLine,
        string language)
    {
        string selected = text.Substring(selectionStart, selectionLength);
        int longestRun = 0;
        int run = 0;
        foreach (char c in selected)
        {
            run = c == '`' ? run + 1 : 0;
            if (run > longestRun)
            {
                longestRun = run;
            }
        }

        string fence = new string('`', Math.Max(3, longestRun + 1));
        string prefix = selectionStart > 0 && text[selectionStart - 1] != '\n' && text[selectionStart - 1] != '\r'
            ? newLine
            : "";
        int selectionEnd = selectionStart + selectionLength;
        string suffix = selectionEnd < text.Length && text[selectionEnd] != '\r' && text[selectionEnd] != '\n'
            ? newLine
            : "";

        string opening = fence + language + newLine;
        string body = selected.Length == 0 ? "" : selected;
        string bodyNewLine = body.Length == 0 || (!body.EndsWith('\n') && !body.EndsWith('\r'))
            ? newLine
            : "";

        string replacement = prefix + opening + body + bodyNewLine + fence + suffix;
        int newSelStart = selectionStart + prefix.Length + opening.Length;
        int newSelLength = selected.Length;

        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: replacement,
            NewSelectionStart: newSelStart,
            NewSelectionLength: newSelLength);
    }

    private static TextEdit ToggleHeading(string text, int selectionStart, int selectionLength, int targetLevel)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool singleLine = lines.Count == 1;

        var targets = lines.Where(l => singleLine || !text.AsSpan(l.Start, l.ContentLength).IsWhiteSpace()).ToList();
        if (targets.Count == 0)
        {
            targets = lines;
        }

        bool allAlreadyTarget = targets.All(l =>
            TryParseHeadingPrefix(text.AsSpan(l.Start, l.ContentLength), out int level, out _, out _) &&
            level == targetLevel);

        string targetPrefix = allAlreadyTarget ? "" : new string('#', targetLevel) + " ";

        bool hadOrdered = lines.Any(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind == ListMarkerKind.Ordered);

        return TransformLines(text, lines, selectionStart, selectionLength, lineSpan =>
        {
            if (!singleLine && lineSpan.IsWhiteSpace())
            {
                return lineSpan.ToString();
            }

            var prefix = MarkdownContext.ParseLinePrefix(lineSpan);
            int quoteLen = prefix.QuotePrefixLength;
            string quote = lineSpan[..quoteLen].ToString();
            var rest = lineSpan[quoteLen..];

            if (TryParseHeadingPrefix(lineSpan, out _, out int hStart, out int hEnd))
            {
                return quote + targetPrefix + lineSpan[hEnd..].ToString();
            }

            return quote + targetPrefix + rest.TrimStart(" \t").ToString();
        }, renumberOrdered: hadOrdered);
    }

    private static TextEdit ClearParagraphFormatting(string text, int selectionStart, int selectionLength)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool hadOrdered = lines.Any(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind == ListMarkerKind.Ordered);

        var result = TransformLines(text, lines, selectionStart, selectionLength, lineSpan =>
        {
            var info = MarkdownContext.ParseLinePrefix(lineSpan);

            // Strip quote prefixes, list markers, and ATX heading prefixes.
            ReadOnlySpan<char> body = info.HasListMarker
                ? lineSpan[info.MarkerEnd..]
                : lineSpan[info.QuotePrefixLength..];

            // Also strip any ATX heading prefix on the remaining body.
            if (TryParseHeadingAt(body, out _, out int hLen))
            {
                body = body[hLen..];
            }

            return body.ToString();
        }, renumberOrdered: hadOrdered);

        return result;
    }

    private static TextEdit ToggleOrderedList(string text, int selectionStart, int selectionLength)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool singleLine = lines.Count == 1;

        var nonBlank = lines.Where(l => singleLine || !text.AsSpan(l.Start, l.ContentLength).IsWhiteSpace()).ToList();
        if (nonBlank.Count == 0)
        {
            nonBlank = lines;
        }

        bool allOrdered = nonBlank.All(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind == ListMarkerKind.Ordered);

        int number = 1;
        return TransformLines(text, lines, selectionStart, selectionLength, lineSpan =>
        {
            if (!singleLine && lineSpan.IsWhiteSpace())
            {
                return lineSpan.ToString();
            }

            var info = MarkdownContext.ParseLinePrefix(lineSpan);
            string lead = lineSpan[..(info.QuotePrefixLength + info.IndentChars)].ToString();

            if (allOrdered)
            {
                return info.ListKind == ListMarkerKind.Ordered
                    ? lead + lineSpan[info.MarkerEnd..].ToString()
                    : lineSpan.ToString();
            }

            string body = info.HasListMarker
                ? lineSpan[info.MarkerEnd..].ToString()
                : StripHeadingFromSpan(lineSpan[(info.QuotePrefixLength + info.IndentChars)..]).ToString();
            return $"{lead}{number++}. {body}";
        }, renumberOrdered: true);
    }

    private static TextEdit ToggleUnorderedList(string text, int selectionStart, int selectionLength)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool singleLine = lines.Count == 1;

        var nonBlank = lines.Where(l => singleLine || !text.AsSpan(l.Start, l.ContentLength).IsWhiteSpace()).ToList();
        if (nonBlank.Count == 0)
        {
            nonBlank = lines;
        }

        bool allUnordered = nonBlank.All(l =>
        {
            var kind = MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind;
            return kind is ListMarkerKind.Unordered or ListMarkerKind.Task;
        });

        bool hadOrdered = nonBlank.Any(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind == ListMarkerKind.Ordered);

        return TransformLines(text, lines, selectionStart, selectionLength, lineSpan =>
        {
            if (!singleLine && lineSpan.IsWhiteSpace())
            {
                return lineSpan.ToString();
            }

            var info = MarkdownContext.ParseLinePrefix(lineSpan);
            string lead = lineSpan[..(info.QuotePrefixLength + info.IndentChars)].ToString();

            if (allUnordered)
            {
                return info.ListKind is ListMarkerKind.Unordered or ListMarkerKind.Task
                    ? lead + lineSpan[info.MarkerEnd..].ToString()
                    : lineSpan.ToString();
            }

            string body = info.HasListMarker
                ? lineSpan[info.MarkerEnd..].ToString()
                : StripHeadingFromSpan(lineSpan[(info.QuotePrefixLength + info.IndentChars)..]).ToString();
            return $"{lead}- {body}";
        }, renumberOrdered: hadOrdered);
    }

    private static TextEdit ToggleBlockquote(string text, int selectionStart, int selectionLength)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool singleLine = lines.Count == 1;

        var nonBlank = lines.Where(l => singleLine || !text.AsSpan(l.Start, l.ContentLength).IsWhiteSpace()).ToList();
        if (nonBlank.Count == 0)
        {
            nonBlank = lines;
        }

        bool allQuoted = nonBlank.All(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).HasQuote);

        bool hadOrdered = lines.Any(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind == ListMarkerKind.Ordered);

        return TransformLines(text, lines, selectionStart, selectionLength, lineSpan =>
        {
            if (allQuoted)
            {
                return StripOneQuoteLevel(lineSpan);
            }

            return "> " + lineSpan.ToString();
        }, renumberOrdered: hadOrdered);
    }

    private static TextEdit InsertTable(string text, int selectionStart, int selectionLength, string newLine) =>
        InsertTableWithSize(text, selectionStart, selectionLength, rows: 2, columns: 3, newLine);

    internal static TextEdit InsertTableWithSize(
        string text,
        int selectionStart,
        int selectionLength,
        int rows,
        int columns,
        string newLine)
    {
        rows = Math.Clamp(rows, 2, 30);
        columns = Math.Clamp(columns, 1, 12);
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        int selectionEnd = selectionStart + selectionLength;
        string selected = selectionLength > 0 ? text.Substring(selectionStart, selectionLength) : "";
        bool useSelectedAsFirstHeader = selected.Length > 0 &&
            selected.IndexOfAny(['\r', '\n', '|']) < 0 &&
            selected.Length <= 40;

        string col1 = useSelectedAsFirstHeader ? selected : Loc.Format("Str_Md_DefaultColumnFormat", 1);
        var sb = new StringBuilder();
        sb.Append("| ").Append(col1);
        for (int c = 2; c <= columns; c++)
        {
            sb.Append(" | ").Append(Loc.Format("Str_Md_DefaultColumnFormat", c));
        }
        sb.Append(" |").Append(newLine);

        sb.Append("| :---");
        for (int c = 2; c <= columns; c++)
        {
            sb.Append(" | :---");
        }
        sb.Append(" |");

        int firstDataCellOffset = -1;
        int dataRows = rows - 1;
        for (int r = 0; r < dataRows; r++)
        {
            sb.Append(newLine).Append("| ");
            if (r == 0)
            {
                firstDataCellOffset = sb.Length;
            }
            for (int c = 1; c <= columns; c++)
            {
                if (c > 1)
                {
                    sb.Append(" | ");
                }
            }
            sb.Append(" |");
        }

        string table = sb.ToString();
        string prefix = selectionStart > 0 && text[selectionStart - 1] is not ('\r' or '\n')
            ? newLine
            : "";
        string suffix = selectionEnd < text.Length && text[selectionEnd] is not ('\r' or '\n')
            ? newLine
            : "";

        string insertion = prefix + table + suffix;
        int newSelStart = firstDataCellOffset >= 0
            ? selectionStart + prefix.Length + firstDataCellOffset
            : selectionStart + prefix.Length + "| ".Length;

        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: insertion,
            NewSelectionStart: newSelStart,
            NewSelectionLength: 0);
    }

    internal static TextEdit InsertHorizontalRule(string text, int selectionStart, int selectionLength, string newLine)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        int selectionEnd = selectionStart + selectionLength;

        string prefix = selectionStart > 0 && text[selectionStart - 1] is not ('\r' or '\n')
            ? newLine + newLine
            : (selectionStart > 0 ? newLine : "");
        string suffix = selectionEnd < text.Length && text[selectionEnd] is not ('\r' or '\n')
            ? newLine + newLine
            : newLine;

        string insertion = prefix + "---" + suffix;
        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: insertion,
            NewSelectionStart: selectionStart + insertion.Length,
            NewSelectionLength: 0);
    }

    private static TextEdit TransformLines(
        string text,
        List<LineBounds> lines,
        int selectionStart,
        int selectionLength,
        Func<ReadOnlySpan<char>, string> transform,
        bool renumberOrdered)
    {
        int selectionEnd = selectionStart + selectionLength;
        int blockStart = lines[0].Start;
        int blockEnd = lines[^1].ContentEnd;

        var sb = new StringBuilder(text.Length + lines.Count * 8);
        sb.Append(text, 0, blockStart);

        int newSelStart = selectionStart;
        int newSelEnd = selectionEnd;
        int cumulativeDelta = 0;

        var removedOrderedLevels = new List<(int QuoteDepth, int IndentColumns)>();
        if (renumberOrdered)
        {
            foreach (var line in lines)
            {
                var preInfo = MarkdownContext.ParseLinePrefix(text.AsSpan(line.Start, line.ContentLength));
                if (preInfo.ListKind == ListMarkerKind.Ordered)
                {
                    var key = (preInfo.QuoteDepth, preInfo.IndentColumns);
                    if (!removedOrderedLevels.Contains(key))
                    {
                        removedOrderedLevels.Add(key);
                    }
                }
            }
        }

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var span = text.AsSpan(line.Start, line.ContentLength);
            string transformed = transform(span);
            int lineDelta = transformed.Length - line.ContentLength;

            sb.Append(transformed);

            if (lines.Count == 1)
            {
                if (selectionLength == 0)
                {
                    int caretInLine = selectionStart - line.Start;
                    int nextCaretInLine = Math.Clamp(caretInLine + lineDelta, 0, transformed.Length);
                    newSelStart = newSelEnd = line.Start + nextCaretInLine;
                }
                else
                {
                    newSelStart = line.Start;
                    newSelEnd = line.Start + transformed.Length;
                }
            }
            else
            {
                if (i == 0)
                {
                    newSelStart = line.Start;
                }
                if (i == lines.Count - 1)
                {
                    newSelEnd = line.Start + cumulativeDelta + transformed.Length;
                }
            }

            cumulativeDelta += lineDelta;

            if (i < lines.Count - 1)
            {
                sb.Append(text, line.ContentEnd, line.FullEnd - line.ContentEnd);
            }
        }

        int updatedBlockEnd = blockEnd + cumulativeDelta;
        sb.Append(text, blockEnd, text.Length - blockEnd);
        string updated = sb.ToString();

        if (renumberOrdered && !MarkdownContext.IsInsideFencedCodeBlock(updated, blockStart))
        {
            (updated, newSelStart, newSelEnd) = MarkdownListHandler.RenumberOrderedListsAfterLineTransform(
                updated, blockStart, updatedBlockEnd, newSelStart, newSelEnd, removedOrderedLevels);
        }

        return MarkdownContext.CreateMinimalEdit(text, updated, newSelStart, Math.Max(0, newSelEnd - newSelStart));
    }

    internal static TextEdit InsertDisplayMath(
        string text,
        int selectionStart,
        int selectionLength,
        string newLine)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        string selected = selectionLength > 0 ? text.Substring(selectionStart, selectionLength).Trim() : "";

        bool needLeadingNewline = selectionStart > 0 && text[selectionStart - 1] is not ('\r' or '\n');
        int selEnd = selectionStart + selectionLength;
        bool needTrailingNewline = selEnd < text.Length && text[selEnd] is not ('\r' or '\n');

        string prefix = needLeadingNewline ? newLine : "";
        string suffix = needTrailingNewline ? newLine : "";
        string body = selected.Length > 0 ? selected : "";
        string block = $"{prefix}$${newLine}{body}{newLine}$${suffix}";
        int caretStart = selectionStart + prefix.Length + 2 + newLine.Length;

        return new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: block,
            NewSelectionStart: caretStart,
            NewSelectionLength: body.Length);
    }

    internal static bool TryToggleTaskCheckboxAtLine(
        string text,
        int targetLineIndex,
        bool targetChecked,
        out TextEdit edit)
    {
        edit = default;
        if (string.IsNullOrEmpty(text) || targetLineIndex < 0)
        {
            return false;
        }

        // Locate the character range of targetLineIndex (0-based logical line).
        int currentLine = 0;
        int pos = 0;
        int lineStart = 0;
        while (currentLine < targetLineIndex && pos < text.Length)
        {
            if (text[pos] == '\r')
            {
                if (pos + 1 < text.Length && text[pos + 1] == '\n') pos++;
                pos++;
                currentLine++;
                lineStart = pos;
            }
            else if (text[pos] == '\n')
            {
                pos++;
                currentLine++;
                lineStart = pos;
            }
            else
            {
                pos++;
            }
        }

        if (currentLine != targetLineIndex || lineStart >= text.Length)
        {
            return false;
        }

        if (MarkdownContext.IsInsideFencedCodeBlock(text, lineStart))
        {
            return false;
        }

        var bounds = MarkdownContext.GetLineBounds(text, lineStart);
        var lineSpan = text.AsSpan(bounds.Start, bounds.ContentLength);
        var prefix = MarkdownContext.ParseLinePrefix(lineSpan);
        if (prefix.ListKind != ListMarkerKind.Task)
        {
            return false;
        }

        // Find "[ ]" / "[x]" / "[X]" inside the list marker region.
        int searchStart = prefix.QuotePrefixLength + prefix.IndentChars;
        int bracketIdx = lineSpan[searchStart..prefix.MarkerEnd].IndexOf('[');
        if (bracketIdx < 0)
        {
            return false;
        }

        int charOffset = bounds.Start + searchStart + bracketIdx + 1;
        if (charOffset >= bounds.ContentEnd)
        {
            return false;
        }

        char nextChar = targetChecked ? 'x' : ' ';
        if (text[charOffset] == nextChar)
        {
            return false;
        }

        edit = new TextEdit(
            ReplaceStart: charOffset,
            ReplaceLength: 1,
            Replacement: nextChar.ToString(),
            NewSelectionStart: charOffset + 1,
            NewSelectionLength: 0);
        return true;
    }

    private static TextEdit ToggleTaskList(string text, int selectionStart, int selectionLength)
    {
        var lines = MarkdownContext.GetSelectedLines(text, selectionStart, selectionLength);
        bool hadOrdered = lines.Any(l =>
            MarkdownContext.ParseLinePrefix(text.AsSpan(l.Start, l.ContentLength)).ListKind == ListMarkerKind.Ordered);
        return TransformLines(
            text,
            lines,
            selectionStart,
            selectionLength,
            lineSpan =>
            {
                var info = MarkdownContext.ParseLinePrefix(lineSpan);
                string quoteAndIndent = lineSpan[..(info.QuotePrefixLength + info.IndentChars)].ToString();
                if (info.ListKind == ListMarkerKind.Task)
                {
                    return quoteAndIndent + lineSpan[info.MarkerEnd..].ToString();
                }
                if (info.HasListMarker)
                {
                    return $"{quoteAndIndent}- [ ] {lineSpan[info.MarkerEnd..]}";
                }
                return $"{quoteAndIndent}- [ ] {lineSpan[(info.QuotePrefixLength + info.IndentChars)..]}";
            },
            renumberOrdered: hadOrdered);
    }

    private static TextEdit InsertFootnote(string text, int selectionStart, int selectionLength, string newLine)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        // Pick next unused numeric footnote label
        int nextNum = 1;
        while (text.Contains($"[^{nextNum}]", StringComparison.Ordinal))
        {
            nextNum++;
        }

        string refTag = $"[^{nextNum}]";
        string selected = selectionLength > 0 ? text.Substring(selectionStart, selectionLength) : "";
        string defText = selected.Length > 0 ? selected : Loc.Get("Str_Md_DefaultFootnoteText");
        string updated = text.Substring(0, selectionStart) + refTag + text.Substring(selectionStart + selectionLength);
        string sep = updated.EndsWith('\n') ? newLine : newLine + newLine;
        string defLine = $"{sep}{refTag}: {defText}";
        int defStart = updated.Length + sep.Length + refTag.Length + 2;
        updated += defLine;

        return MarkdownContext.CreateMinimalEdit(text, updated, defStart, defText.Length);
    }

    private static TextEdit InsertBlockSnippet(string text, int selectionStart, int selectionLength, string open, string close, string newLine)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        int selEnd = selectionStart + selectionLength;
        string prefix = selectionStart > 0 && text[selectionStart - 1] is not ('\r' or '\n') ? newLine : "";
        string suffix = selEnd < text.Length && text[selEnd] is not ('\r' or '\n') ? newLine : "";
        string content = $"{prefix}{open}{close}{suffix}";
        return new TextEdit(selectionStart, selectionLength, content, selectionStart + prefix.Length + open.Length, 0);
    }

    private static TextEdit InsertCalloutBlock(string text, int selectionStart, int selectionLength, string kind, string newLine)
    {
        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        int selEnd = selectionStart + selectionLength;
        string selected = selectionLength > 0 ? text.Substring(selectionStart, selectionLength).Trim() : "";
        string body = selected.Length > 0 ? selected : Loc.Get("Str_Md_DefaultCalloutBody");
        string prefix = selectionStart > 0 && text[selectionStart - 1] is not ('\r' or '\n') ? newLine : "";
        string suffix = selEnd < text.Length && text[selEnd] is not ('\r' or '\n') ? newLine : "";
        string open = $":::{kind}{newLine}";
        string block = $"{prefix}{open}{body}{newLine}:::{suffix}";
        int bodyStart = selectionStart + prefix.Length + open.Length;
        return new TextEdit(selectionStart, selectionLength, block, bodyStart, body.Length);
    }

    private static bool TryParseHeadingPrefix(
        ReadOnlySpan<char> lineSpan,
        out int level,
        out int headingStart,
        out int headingEnd)
    {
        var prefix = MarkdownContext.ParseLinePrefix(lineSpan);
        int baseOffset = prefix.QuotePrefixLength;
        var rest = lineSpan[baseOffset..];
        if (TryParseHeadingAt(rest, out level, out int len))
        {
            headingStart = baseOffset;
            headingEnd = baseOffset + len;
            return true;
        }

        level = 0;
        headingStart = 0;
        headingEnd = 0;
        return false;
    }

    private static bool TryParseHeadingAt(ReadOnlySpan<char> span, out int level, out int consumedLength)
    {
        level = 0;
        consumedLength = 0;

        int spaces = 0;
        while (spaces < span.Length && spaces < 3 && span[spaces] == ' ')
        {
            spaces++;
        }

        int pos = spaces;
        int hashes = 0;
        while (pos < span.Length && hashes < 6 && span[pos] == '#')
        {
            pos++;
            hashes++;
        }

        if (hashes == 0)
        {
            return false;
        }

        if (pos == span.Length)
        {
            level = hashes;
            consumedLength = pos;
            return true;
        }

        if (span[pos] is ' ' or '\t')
        {
            pos++;
            level = hashes;
            consumedLength = pos;
            return true;
        }

        return false;
    }

    private static ReadOnlySpan<char> StripHeadingFromSpan(ReadOnlySpan<char> span) =>
        TryParseHeadingAt(span, out _, out int len) ? span[len..] : span;

    private static string StripOneQuoteLevel(ReadOnlySpan<char> lineSpan)
    {
        int pos = 0;
        int spaces = 0;
        while (pos < lineSpan.Length && spaces < 3 && lineSpan[pos] == ' ')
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
            return lineSpan[pos..].ToString();
        }

        return lineSpan.ToString();
    }
}
