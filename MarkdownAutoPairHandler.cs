namespace MyDesk;

internal static class MarkdownAutoPairHandler
{
    internal static bool TryHandleTextInput(
        string text,
        int selectionStart,
        int selectionLength,
        string inputText,
        bool isImeComposing,
        out TextEdit edit)
    {
        edit = default;

        // Requirement 2.7: Never interfere during IME composition or multi-character commits
        // (such as Chinese candidate words or IMEs that already emit paired full-width punctuation).
        if (isImeComposing || string.IsNullOrEmpty(inputText) || inputText.Length != 1)
        {
            return false;
        }

        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        char ch = inputText[0];

        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        bool inFencedCode = MarkdownContext.IsInsideFencedCodeBlock(text, line.Start);
        bool inInlineCode = !inFencedCode && MarkdownContext.IsInsideInlineCode(text, line.Start, selectionStart);

        // Requirement 2.4: Wrap selected text when typing an opening pair symbol.
        if (selectionLength > 0)
        {
            if (!TryGetClosingChar(ch, out char close))
            {
                return false;
            }

            if (IsMarkdownSyntaxChar(ch) && (inFencedCode || inInlineCode))
            {
                return false;
            }

            string selected = text.Substring(selectionStart, selectionLength);
            string wrapped = string.Concat(ch.ToString(), selected, close.ToString());
            edit = new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: selectionLength,
                Replacement: wrapped,
                NewSelectionStart: selectionStart + 1,
                NewSelectionLength: selectionLength);
            return true;
        }

        int caret = selectionStart;
        char prev = caret > 0 ? text[caret - 1] : '\0';
        char prev2 = caret > 1 ? text[caret - 2] : '\0';
        char next = caret < text.Length ? text[caret] : '\0';

        // Special context rule (inspired by MarkText):
        // When inside empty *|* and typing a space (e.g., "* " for unordered list or "2 * 3"),
        // remove the auto-inserted trailing '*' so lists and multiplication are never broken.
        if (!inFencedCode && !inInlineCode &&
            ch == ' ' && prev == '*' && next == '*' && prev2 != '*' && !IsEscaped(text, caret - 1))
        {
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 1,
                Replacement: " ",
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Upgrade empty single symmetric Markdown markers to double markers:
        // *|* + * -> **|** , _|_ + _ -> __|__ , $|$ + $ -> $$|$$ (exclude '~' so ~~~ fences don't leave trailing ~)
        // Only when NOT currently closing an already-open double marker (e.g. **bold*|* must skip, not insert **).
        if (!inFencedCode && !inInlineCode &&
            ch is '*' or '_' or '$' &&
            prev == ch && next == ch && prev2 != ch &&
            !IsEscaped(text, caret - 1) &&
            !HasOpenDoubleMarkerBefore(text, line.Start, caret - 1, ch))
        {
            string pair = new string(ch, 2);
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 0,
                Replacement: pair,
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Requirement 2.2: Skip over an already-present closing symbol immediately to the right.
        if (IsClosingChar(ch) && next == ch && !IsEscaped(text, caret))
        {
            // For symmetric quotes/backticks/markers, skip directly without duplicating.
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 0,
                Replacement: "",
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Requirement 2.1: Auto-insert closing pair for opening symbols when context permits.
        if (!TryGetClosingChar(ch, out char closing))
        {
            return false;
        }

        if (!ShouldAutoPair(text, caret, ch, prev, prev2, next, inFencedCode, inInlineCode))
        {
            return false;
        }

        edit = new TextEdit(
            ReplaceStart: caret,
            ReplaceLength: 0,
            Replacement: string.Concat(ch.ToString(), closing.ToString()),
            NewSelectionStart: caret + 1,
            NewSelectionLength: 0);
        return true;
    }

    /// <summary>
    /// Requirement 2.3: Pressing Backspace between an empty auto-paired symbol deletes both sides.
    /// </summary>
    internal static bool TryHandleBackspace(
        string text,
        int selectionStart,
        int selectionLength,
        out TextEdit edit)
    {
        edit = default;
        if (selectionLength != 0 || selectionStart <= 0 || selectionStart >= text.Length)
        {
            return false;
        }

        char left = text[selectionStart - 1];
        char right = text[selectionStart];
        if (!TryGetClosingChar(left, out char expectedRight) || expectedRight != right)
        {
            return false;
        }

        if (IsEscaped(text, selectionStart - 1))
        {
            return false;
        }

        edit = new TextEdit(
            ReplaceStart: selectionStart - 1,
            ReplaceLength: 2,
            Replacement: "",
            NewSelectionStart: selectionStart - 1,
            NewSelectionLength: 0);
        return true;
    }

    /// <summary>
    /// Requirement 2.5: Pressing Enter after three (or more) backticks (with optional language)
    /// generates a complete fenced code block and positions the caret inside it.
    /// </summary>
    internal static bool TryHandleCodeFenceEnter(
        string text,
        int selectionStart,
        int selectionLength,
        string newLine,
        out TextEdit edit)
    {
        edit = default;
        if (selectionLength != 0)
        {
            return false;
        }

        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        var line = MarkdownContext.GetLineBounds(text, selectionStart);

        // Caret must be at end of line (only trailing whitespace allowed after caret), and never mid-CRLF.
        if (selectionStart > line.ContentEnd ||
            !text.AsSpan(selectionStart, line.ContentEnd - selectionStart).IsWhiteSpace())
        {
            return false;
        }

        // If we are already inside an open fenced code block, this line is a closing fence, not a new block.
        if (MarkdownContext.IsInsideFencedCodeBlock(text, line.Start))
        {
            return false;
        }

        var lineSpan = text.AsSpan(line.Start, line.ContentLength);
        var prefix = MarkdownContext.ParseLinePrefix(lineSpan);
        var afterQuote = lineSpan[prefix.QuotePrefixLength..];

        if (!MarkdownContext.TryParseOpeningFence(afterQuote, out char fenceChar, out int fenceLength, out int indentChars) ||
            fenceChar != '`')
        {
            return false;
        }

        // Guard against duplicating a closing fence when editing an existing already-closed code block.
        if (HasMatchingClosingFenceBelow(text, line, fenceChar, fenceLength, prefix.QuoteDepth))
        {
            return false;
        }

        string quotePrefix = MarkdownContext.NormalizeQuotePrefixForContinuation(lineSpan, prefix);
        string indent = afterQuote[..indentChars].ToString();
        string closingFence = new string('`', fenceLength);

        string middleLinePrefix = quotePrefix + indent;
        string insertion = newLine + middleLinePrefix + newLine + middleLinePrefix + closingFence;
        int newCaret = selectionStart + newLine.Length + middleLinePrefix.Length;

        edit = new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: line.ContentEnd - selectionStart,
            Replacement: insertion,
            NewSelectionStart: newCaret,
            NewSelectionLength: 0);
        return true;
    }

    internal static bool TryGetClosingChar(char open, out char close)
    {
        close = open switch
        {
            '(' => ')',
            '[' => ']',
            '{' => '}',
            '（' => '）',
            '【' => '】',
            '《' => '》',
            '\'' => '\'',
            '"' => '"',
            '‘' => '’',
            '“' => '”',
            '*' => '*',
            '_' => '_',
            '~' => '~',
            '`' => '`',
            '$' => '$',
            _ => '\0'
        };
        return close != '\0';
    }

    internal static bool IsClosingChar(char ch) => ch is
        ')' or ']' or '}' or
        '）' or '】' or '》' or
        '\'' or '"' or '’' or '”' or
        '*' or '_' or '~' or '`' or '$';

    private static bool IsMarkdownSyntaxChar(char ch) => ch is '*' or '_' or '~' or '`' or '$';

    private static bool ShouldAutoPair(
        string text,
        int caret,
        char ch,
        char prev,
        char prev2,
        char next,
        bool inFencedCode,
        bool inInlineCode)
    {
        // Never auto-pair an escaped symbol (e.g., \*, \", \(, \$).
        if (IsEscaped(text, caret))
        {
            return false;
        }

        // Do not insert closing pair directly before a word/number/opening character.
        if (next != '\0' && !IsAllowedRightNeighbor(next))
        {
            return false;
        }

        // Inside fenced or inline code, disable Markdown formatting/math auto-pairing.
        if (IsMarkdownSyntaxChar(ch) && (inFencedCode || inInlineCode))
        {
            return false;
        }

        switch (ch)
        {
            case '\'':
                // Avoid English contractions/possessives (don't, it's, user's) and repeated quotes,
                // while still allowing quotes directly after CJK characters without spaces.
                return !char.IsAsciiLetterOrDigit(prev) && prev != '\'';

            case '"':
                // Avoid pairing right after ASCII alphanumeric (e.g., 12" or word") or another quote.
                return !char.IsAsciiLetterOrDigit(prev) && prev != '"';

            case '`':
                // Avoid pairing 3rd+ backtick (so typing ``` works cleanly for code blocks)
                // and avoid pairing right after ASCII alphanumeric characters.
                if (prev == '`' && prev2 == '`')
                {
                    return false;
                }
                if (prev == '`')
                {
                    // After `` typing 3rd ` should produce ``` without adding a 4th backtick.
                    return false;
                }
                return !char.IsAsciiLetterOrDigit(prev);

            case '*':
                // Avoid multiplication like 2*3, a*b, or 3+ consecutive asterisks (***).
                if (char.IsAsciiLetterOrDigit(prev))
                {
                    return false;
                }
                if (prev == '*' && prev2 == '*')
                {
                    return false;
                }
                return true;

            case '_':
                // Avoid identifiers like snake_case_var or triple underscores.
                if (char.IsAsciiLetterOrDigit(prev))
                {
                    return false;
                }
                if (prev == '_' && prev2 == '_')
                {
                    return false;
                }
                return true;

            case '~':
                // Avoid numeric/ASCII ranges like 10~20 or 3+ tildes (~~~ code fence),
                // while allowing ~~strikethrough~~ right after Chinese text.
                if (char.IsAsciiLetterOrDigit(prev))
                {
                    return false;
                }
                if (prev == '~' && prev2 == '~')
                {
                    return false;
                }
                return true;

            case '$':
                // Avoid trailing currency symbols like 100$, 3+ dollar signs, or closing an already-open single $.
                if (char.IsAsciiLetterOrDigit(prev))
                {
                    return false;
                }
                if (prev == '$' && prev2 == '$')
                {
                    return false;
                }
                if (HasOddSingleDollarBefore(text, lineStart: MarkdownContext.GetLineBounds(text, caret).Start, caret))
                {
                    return false;
                }
                return true;

            default:
                // Brackets () [] {} （） 【】 《》 and Chinese quotes ‘ “
                return true;
        }
    }

    private static bool IsAllowedRightNeighbor(char next) =>
        char.IsWhiteSpace(next) || next is
            ')' or ']' or '}' or
            '）' or '】' or '》' or
            '”' or '’' or '"' or '\'' or
            ',' or '.' or ';' or ':' or '!' or '?' or
            '，' or '。' or '；' or '：' or '！' or '？' or '、' or
            '*' or '_' or '~' or '`' or '$';

    private static bool IsEscaped(string text, int index)
    {
        int backslashes = 0;
        int pos = index - 1;
        while (pos >= 0 && text[pos] == '\\')
        {
            backslashes++;
            pos--;
        }
        return (backslashes & 1) == 1;
    }

    private static bool HasOddSingleDollarBefore(string text, int lineStart, int endExclusive)
    {
        int count = 0;
        int inlineCodeRun = 0;
        int i = lineStart;
        while (i < endExclusive)
        {
            if (text[i] == '\\' && inlineCodeRun == 0 && i + 1 < endExclusive)
            {
                i += 2;
                continue;
            }
            if (text[i] == '`')
            {
                int run = 0;
                while (i < endExclusive && text[i] == '`') { run++; i++; }
                if (inlineCodeRun == 0) inlineCodeRun = run;
                else if (run == inlineCodeRun) inlineCodeRun = 0;
                continue;
            }
            if (inlineCodeRun == 0 && text[i] == '$')
            {
                if (i + 1 < endExclusive && text[i + 1] == '$')
                {
                    i += 2;
                    continue;
                }
                count++;
            }
            i++;
        }
        return (count & 1) == 1;
    }

    private static bool HasOpenDoubleMarkerBefore(string text, int lineStart, int endExclusive, char marker)
    {
        bool open = false;
        int inlineCodeRun = 0;
        int i = lineStart;
        while (i < endExclusive)
        {
            if (text[i] == '\\' && inlineCodeRun == 0 && i + 1 < endExclusive)
            {
                i += 2;
                continue;
            }

            if (text[i] == '`')
            {
                int run = 0;
                while (i < endExclusive && text[i] == '`')
                {
                    run++;
                    i++;
                }

                if (inlineCodeRun == 0)
                {
                    inlineCodeRun = run;
                }
                else if (run == inlineCodeRun)
                {
                    inlineCodeRun = 0;
                }

                continue;
            }

            if (inlineCodeRun == 0 && text[i] == marker)
            {
                int run = 0;
                while (i < endExclusive && text[i] == marker)
                {
                    run++;
                    i++;
                }

                if (run >= 2)
                {
                    open = !open;
                }

                continue;
            }

            i++;
        }

        return open;
    }

    private static bool HasMatchingClosingFenceBelow(
        string text,
        LineBounds openingLine,
        char fenceChar,
        int fenceLength,
        int quoteDepth)
    {
        var cursor = openingLine;
        while (MarkdownContext.TryGetNextLine(text, cursor, out var next) && next.Start != cursor.Start)
        {
            cursor = next;
            var span = text.AsSpan(cursor.Start, cursor.ContentLength);
            var prefix = MarkdownContext.ParseLinePrefix(span);
            if (prefix.QuoteDepth < quoteDepth)
            {
                return false;
            }

            var effective = span[prefix.QuotePrefixLength..];
            if (MarkdownContext.IsClosingFence(effective, fenceChar, fenceLength))
            {
                return true;
            }

            // If we encounter another opening fence with an info string first, the current fence is unclosed.
            if (MarkdownContext.TryParseOpeningFence(effective, out char otherChar, out _, out _) &&
                otherChar == fenceChar)
            {
                return false;
            }
        }

        return false;
    }
}
