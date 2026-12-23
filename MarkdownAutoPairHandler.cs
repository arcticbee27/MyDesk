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

        // Requirement 2.7: Never interfere during active IME composition.
        // Support single-character inputs, 2-character matched pairs committed directly by IMEs
        // (such as （）, 【】, 《》, “”, ‘’, (), [], {}, "", '', **, ~~, ^^, ``, $$),
        // and 4-character double format pairs (****, ____, ~~~~, ====, $$$$) so the caret lands in the middle.
        if (isImeComposing || string.IsNullOrEmpty(inputText))
        {
            return false;
        }

        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);

        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        bool inFencedCode = MarkdownContext.IsInsideFencedCodeBlock(text, line.Start);
        bool inInlineCode = !inFencedCode && MarkdownContext.IsInsideInlineCode(text, line.Start, selectionStart);
        bool inMath = !inFencedCode && !inInlineCode && IsInsideMath(text, line.Start, selectionStart);

        if (IsMatchedPairText(inputText))
        {
            char firstChar = inputText[0];
            if (IsMarkdownSyntaxChar(firstChar) && (inFencedCode || inInlineCode))
            {
                return false;
            }
            if (firstChar is '^' or '=' && inMath)
            {
                return false;
            }

            int half = inputText.Length / 2;
            string openPart = inputText[..half];
            string closePart = inputText[half..];
            if (selectionLength > 0)
            {
                string selected = text.Substring(selectionStart, selectionLength);
                string wrapped = string.Concat(openPart, selected, closePart);
                edit = new TextEdit(
                    ReplaceStart: selectionStart,
                    ReplaceLength: selectionLength,
                    Replacement: wrapped,
                    NewSelectionStart: selectionStart + half,
                    NewSelectionLength: selectionLength);
                return true;
            }

            edit = new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: 0,
                Replacement: inputText,
                NewSelectionStart: selectionStart + half,
                NewSelectionLength: 0);
            return true;
        }

        if (inputText.Length != 1)
        {
            return false;
        }

        char ch = inputText[0];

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

            if (ch is '*' or '_' or '~' or '^' && inMath)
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
        char prev3 = caret > 2 ? text[caret - 3] : '\0';
        char next = caret < text.Length ? text[caret] : '\0';
        char next2 = caret + 1 < text.Length ? text[caret + 1] : '\0';
        char next3 = caret + 2 < text.Length ? text[caret + 2] : '\0';

        // Special context rule (inspired by MarkText):
        // When inside empty *|*, $|$, or ^|^ and typing a space (e.g., "* " for unordered list, "2 * 3", "$ ", "^ "),
        // remove the auto-inserted trailing symbol so lists, multiplication, and currency are never broken.
        if (!inFencedCode && !inInlineCode &&
            ch == ' ' && prev is '*' or '$' or '^' && next == prev &&
            prev2 != prev && next2 != prev &&
            !IsEscaped(text, caret - 1))
        {
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 1,
                Replacement: " ",
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Typing a space inside empty highlight ==|== removes trailing == so prose comparisons like "a == b" work cleanly.
        if (!inFencedCode && !inInlineCode && !inMath &&
            ch == ' ' && prev == '=' && prev2 == '=' && prev3 != '=' &&
            next == '=' && next2 == '=' && next3 != '=' &&
            !IsEscaped(text, caret - 2) &&
            !HasOpenDoubleMarkerBefore(text, line.Start, caret - 2, '='))
        {
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 2,
                Replacement: " ",
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Collapse empty double symmetric markers on the 3rd consecutive keystroke:
        // **|** + * -> ***| , __|__ + _ -> ___| , ~~|~~ + ~ -> ~~~| , $$|$$ + $ -> $$$| , ==|== + = -> ===|
        // so horizontal rules (*** / ___), tilde fences (~~~), Setext headings (===), and literal $$$ never leave a stray 4th char.
        if (!inFencedCode && !inInlineCode &&
            ch is '*' or '_' or '~' or '$' or '=' &&
            prev == ch && prev2 == ch && prev3 != ch &&
            next == ch && next2 == ch && next3 != ch &&
            (next3 == '\0' || IsAllowedRightNeighbor(next3)) &&
            !IsEscaped(text, caret - 2) &&
            !HasOpenDoubleMarkerBefore(text, line.Start, caret - 2, ch))
        {
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 2,
                Replacement: ch.ToString(),
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Upgrade empty single symmetric Markdown markers to double markers:
        // *|* + * -> **|** , _|_ + _ -> __|__ , ~|~ + ~ -> ~~|~~ , $|$ + $ -> $$|$$
        // Only when NOT currently closing an already-open double marker and NOT adjacent to word content (e.g. *|*bold**).
        if (!inFencedCode && !inInlineCode &&
            ch is '*' or '_' or '~' or '$' &&
            prev == ch && next == ch && prev2 != ch && next2 != ch &&
            (next2 == '\0' || IsAllowedRightNeighbor(next2)) &&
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

        // Highlight ==...==: keep single '=' untouched for normal equations/assignments,
        // and auto-complete the 2nd '=' into ==|== with caret in the middle (outside code, math, and != / <= / >=).
        if (!inFencedCode && !inInlineCode && !inMath &&
            ch == '=' && prev == '=' && prev2 != '=' && prev2 is not ('!' or '<' or '>') &&
            next != '=' && (next == '\0' || IsAllowedRightNeighbor(next)) &&
            !IsEscaped(text, caret - 1) &&
            !HasOpenDoubleMarkerBefore(text, line.Start, caret - 1, '='))
        {
            edit = new TextEdit(
                ReplaceStart: caret,
                ReplaceLength: 0,
                Replacement: "===",
                NewSelectionStart: caret + 1,
                NewSelectionLength: 0);
            return true;
        }

        // Requirement 2.2: Skip over an already-present closing symbol immediately to the right
        // ONLY when the symbol is genuinely closing an open pair (never swallow opening markers, code operators, or missing brackets).
        if (IsClosingChar(ch) && next == ch && !IsEscaped(text, caret) &&
            ShouldSkipClosingChar(text, line.Start, line.ContentEnd, caret, ch, inFencedCode, inInlineCode, inMath))
        {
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

        if (!ShouldAutoPair(text, line.Start, line.ContentEnd, caret, ch, prev, prev2, next, inFencedCode, inInlineCode, inMath))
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
    /// Requirement 2.3: Pressing Backspace between an empty auto-paired symbol deletes both sides
    /// without destroying real code operators, double-marker edges, adjacent quotes, or unbalanced brackets.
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
        if (IsEscaped(text, selectionStart - 1))
        {
            return false;
        }

        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        bool inFencedCode = MarkdownContext.IsInsideFencedCodeBlock(text, line.Start);
        bool inInlineCodeBeforeLeft = !inFencedCode && MarkdownContext.IsInsideInlineCode(text, line.Start, selectionStart - 1);
        bool inMathBeforeLeft = !inFencedCode && !inInlineCodeBeforeLeft && IsInsideMath(text, line.Start, selectionStart - 1);

        // Empty highlight ==|==: Backspace removes the auto-completed 2nd '=' and trailing '==' back to '='.
        if (left == '=' && right == '=')
        {
            if (inFencedCode || inInlineCodeBeforeLeft || inMathBeforeLeft)
            {
                return false;
            }

            char eqPrev2 = selectionStart >= 2 ? text[selectionStart - 2] : '\0';
            char eqPrev3 = selectionStart >= 3 ? text[selectionStart - 3] : '\0';
            char eqNext2 = selectionStart + 1 < text.Length ? text[selectionStart + 1] : '\0';
            char eqNext3 = selectionStart + 2 < text.Length ? text[selectionStart + 2] : '\0';
            if (eqPrev2 != '=' || eqNext2 != '=' || eqPrev3 == '=' || eqNext3 == '=' ||
                (eqNext3 != '\0' && !IsAllowedRightNeighbor(eqNext3)) ||
                IsEscaped(text, selectionStart - 2) ||
                HasOpenDoubleMarkerBefore(text, line.Start, selectionStart - 2, '='))
            {
                return false;
            }

            edit = new TextEdit(
                ReplaceStart: selectionStart - 1,
                ReplaceLength: 3,
                Replacement: "",
                NewSelectionStart: selectionStart - 1,
                NewSelectionLength: 0);
            return true;
        }

        if (!TryGetClosingChar(left, out char expectedRight) || expectedRight != right)
        {
            return false;
        }

        // Inside fenced code or inline code, never pair-delete Markdown formatting/math/backtick symbols.
        if (IsMarkdownSyntaxChar(left) && (inFencedCode || inInlineCodeBeforeLeft))
        {
            return false;
        }

        if (left is '*' or '_' or '~' or '^' && inMathBeforeLeft)
        {
            return false;
        }

        // Asymmetric brackets & Chinese quotes: only pair-delete when brackets on the line are balanced or over-closed.
        if (left != right)
        {
            CountAsymmetricPair(text, line.Start, line.ContentEnd, left, right, out int openTotal, out int closeTotal);
            if (openTotal > closeTotal)
            {
                return false;
            }
        }
        else
        {
            char ch = left;
            char prev2 = selectionStart >= 2 ? text[selectionStart - 2] : '\0';
            char next2 = selectionStart + 1 < text.Length ? text[selectionStart + 1] : '\0';

            if (ch is '*' or '_' or '~' or '$' && prev2 == ch && next2 == ch)
            {
                // Empty double marker (**|**, __|__, ~~|~~, $$|$$): strip one layer cleanly back to single pair.
                char prev3 = selectionStart >= 3 ? text[selectionStart - 3] : '\0';
                char next3 = selectionStart + 2 < text.Length ? text[selectionStart + 2] : '\0';
                if (prev3 == ch || next3 == ch ||
                    (next3 != '\0' && !IsAllowedRightNeighbor(next3)) ||
                    HasOpenDoubleMarkerBefore(text, line.Start, selectionStart - 2, ch))
                {
                    return false;
                }
            }
            else
            {
                // Single symmetric pair (*|*, _|_, ~|~, `|`, $|$, "|", '|'):
                // Must be isolated (not part of ```, ***, *|*bold**, $|$x$$, or adjacent "a"|"b").
                if (prev2 == ch || next2 == ch)
                {
                    return false;
                }

                if (next2 != '\0' && !IsAllowedRightNeighbor(next2))
                {
                    return false;
                }

                if (ch is '"' or '\'')
                {
                    if (HasOddQuoteBefore(text, line.Start, line.ContentEnd, selectionStart - 1, ch))
                    {
                        return false;
                    }
                }
                else if (ch is '*' or '_' or '~' or '$' or '^')
                {
                    if (HasOddSingleMarkerBefore(text, line.Start, selectionStart - 1, ch) ||
                        (ch != '^' && HasOpenDoubleMarkerBefore(text, line.Start, selectionStart - 1, ch)))
                    {
                        return false;
                    }
                }
            }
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
    /// Requirement 2.5: Pressing Enter after three (or more) backticks/tildes (with optional language)
    /// generates a complete fenced code block, and pressing Enter inside empty $$|$$ expands a display math block.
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

        // Caret must never be mid-CRLF.
        if (selectionStart > line.ContentEnd)
        {
            return false;
        }

        // If we are already inside an open fenced code block, this line is code or closing fence, not a new block.
        if (MarkdownContext.IsInsideFencedCodeBlock(text, line.Start))
        {
            return false;
        }

        var lineSpan = text.AsSpan(line.Start, line.ContentLength);
        var prefix = MarkdownContext.ParseLinePrefix(lineSpan);
        var afterQuote = lineSpan[prefix.QuotePrefixLength..];

        // Case 1: Empty display math pair $$|$$ on its own line -> expand to multi-line $$\n|\n$$.
        int caretInLine = selectionStart - line.Start;
        if (caretInLine >= prefix.QuotePrefixLength + prefix.IndentChars + 2 &&
            selectionStart + 2 <= line.ContentEnd &&
            caretInLine == prefix.QuotePrefixLength + prefix.IndentChars + 2 &&
            text[selectionStart - 2] == '$' && text[selectionStart - 1] == '$' &&
            text[selectionStart] == '$' && text[selectionStart + 1] == '$' &&
            text.AsSpan(selectionStart + 2, line.ContentEnd - (selectionStart + 2)).IsWhiteSpace())
        {
            string mathQuotePrefix = MarkdownContext.NormalizeQuotePrefixForContinuation(lineSpan, prefix);
            string mathIndent = afterQuote[..prefix.IndentChars].ToString();
            string linePrefix = mathQuotePrefix + mathIndent;
            string mathInsertion = newLine + linePrefix + newLine + linePrefix;
            edit = new TextEdit(
                ReplaceStart: selectionStart,
                ReplaceLength: 0,
                Replacement: mathInsertion,
                NewSelectionStart: selectionStart + newLine.Length + linePrefix.Length,
                NewSelectionLength: 0);
            return true;
        }

        // Case 2: Caret at end of a code fence opening line (``` or ~~~).
        if (!text.AsSpan(selectionStart, line.ContentEnd - selectionStart).IsWhiteSpace())
        {
            return false;
        }

        if (!MarkdownContext.TryParseOpeningFence(afterQuote, out char fenceChar, out int fenceLength, out int indentChars))
        {
            return false;
        }

        // Avoid treating inline strikethrough/subscript like ~~~text~~~ as a tilde code fence.
        if (fenceChar == '~')
        {
            var infoSpan = afterQuote[(indentChars + fenceLength)..].Trim();
            if (infoSpan.Contains("~~~", StringComparison.Ordinal))
            {
                return false;
            }
        }

        // Guard against duplicating a closing fence when editing an existing already-closed code block.
        if (HasMatchingClosingFenceBelow(text, line, fenceChar, fenceLength, prefix.QuoteDepth))
        {
            return false;
        }

        string quotePrefix = MarkdownContext.NormalizeQuotePrefixForContinuation(lineSpan, prefix);
        string indent = afterQuote[..indentChars].ToString();
        string closingFence = new string(fenceChar, fenceLength);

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

    internal static bool IsMatchedPairText(string text)
    {
        if (text.Length == 2)
        {
            return TryGetClosingChar(text[0], out char close) && close == text[1];
        }

        if (text.Length == 4)
        {
            char ch = text[0];
            return ch is '*' or '_' or '~' or '=' or '$' &&
                   text[1] == ch && text[2] == ch && text[3] == ch;
        }

        return false;
    }

    internal static bool TryAdjustCaretIntoInsertedPair(
        string text,
        int changeOffset,
        int addedLength,
        int removedLength,
        int selectionStart,
        int selectionLength,
        out int newCaret)
    {
        newCaret = selectionStart;
        if (addedLength is not (2 or 4) || removedLength != 0 || selectionLength != 0 ||
            selectionStart != changeOffset + addedLength || changeOffset < 0 || changeOffset + addedLength > text.Length)
        {
            return false;
        }

        string inserted = text.Substring(changeOffset, addedLength);
        if (!IsMatchedPairText(inserted))
        {
            return false;
        }

        if (IsMarkdownSyntaxChar(inserted[0]))
        {
            var line = MarkdownContext.GetLineBounds(text, changeOffset);
            if (MarkdownContext.IsInsideFencedCodeBlock(text, line.Start) ||
                MarkdownContext.IsInsideInlineCode(text, line.Start, changeOffset))
            {
                return false;
            }
            if (inserted[0] is '^' or '=' && IsInsideMath(text, line.Start, changeOffset))
            {
                return false;
            }
        }

        newCaret = changeOffset + (addedLength / 2);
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
            '^' => '^',
            '`' => '`',
            '$' => '$',
            _ => '\0'
        };
        return close != '\0';
    }

    internal static bool TryGetOpeningChar(char close, out char open)
    {
        open = close switch
        {
            ')' => '(',
            ']' => '[',
            '}' => '{',
            '）' => '（',
            '】' => '【',
            '》' => '《',
            '’' => '‘',
            '”' => '“',
            _ => '\0'
        };
        return open != '\0';
    }

    internal static bool IsClosingChar(char ch) => ch is
        ')' or ']' or '}' or
        '）' or '】' or '》' or
        '\'' or '"' or '’' or '”' or
        '*' or '_' or '~' or '^' or '=' or '`' or '$';

    private static bool IsMarkdownSyntaxChar(char ch) => ch is '*' or '_' or '~' or '^' or '=' or '`' or '$';

    private static bool IsSymmetricPairChar(char ch) => ch is '\'' or '"' or '`' or '*' or '_' or '~' or '^' or '=' or '$';

    private static bool ShouldSkipClosingChar(
        string text,
        int lineStart,
        int lineEnd,
        int caret,
        char ch,
        bool inFencedCode,
        bool inInlineCode,
        bool inMath)
    {
        // Asymmetric brackets & Chinese quotes: skip only when there is an unmatched opener before caret
        // AND the line is already balanced or over-closed (never skip when an inner opener still needs this closer).
        if (TryGetOpeningChar(ch, out char open))
        {
            CountAsymmetricPair(text, lineStart, caret, open, ch, out int openBefore, out int closeBefore);
            if (openBefore <= closeBefore)
            {
                return false;
            }

            CountAsymmetricPair(text, lineStart, lineEnd, open, ch, out int openTotal, out int closeTotal);
            return openTotal <= closeTotal;
        }

        // Inside fenced code, never skip Markdown syntax characters (*, _, ~, ^, =, `, $).
        if (IsMarkdownSyntaxChar(ch))
        {
            if (inFencedCode)
            {
                return false;
            }

            if (ch == '`')
            {
                return inInlineCode;
            }

            if (inInlineCode)
            {
                return false;
            }

            if (ch is '*' or '_' or '~' or '^' or '=' && inMath)
            {
                return false;
            }

            // If caret is inside a consecutive run of marker chars (e.g. *|*bold** vs **bold*|*),
            // check marker parity strictly before the start of this run so an opening run is never treated as closing itself.
            int runStart = caret;
            while (runStart > lineStart && text[runStart - 1] == ch && !IsEscaped(text, runStart - 1))
            {
                runStart--;
            }

            if (ch == '=')
            {
                bool isPartOfDoubleEquals = (caret + 1 < lineEnd && text[caret + 1] == '=') ||
                                            (caret > lineStart && text[caret - 1] == '=');
                return isPartOfDoubleEquals && HasOpenDoubleMarkerBefore(text, lineStart, runStart, '=');
            }

            if (ch == '^')
            {
                return HasOddSingleMarkerBefore(text, lineStart, runStart, '^');
            }

            return HasOpenDoubleMarkerBefore(text, lineStart, runStart, ch) ||
                   HasOddSingleMarkerBefore(text, lineStart, runStart, ch);
        }

        // Symmetric quotes (" and '): skip only when closing an open quote before caret.
        if (ch is '"' or '\'')
        {
            return HasOddQuoteBefore(text, lineStart, lineEnd, caret, ch);
        }

        return false;
    }

    private static bool ShouldAutoPair(
        string text,
        int lineStart,
        int lineEnd,
        int caret,
        char ch,
        char prev,
        char prev2,
        char next,
        bool inFencedCode,
        bool inInlineCode,
        bool inMath)
    {
        // Never auto-pair an escaped symbol (e.g., \*, \", \(, \$).
        if (IsEscaped(text, caret))
        {
            return false;
        }

        // Do not insert closing pair directly before a word/number/opening character,
        // and never auto-pair a symmetric symbol directly before an identical symbol
        // (empty marker upgrades, 3rd-keystroke collapses, and closing skip-overs are handled earlier).
        if (next != '\0' && (!IsAllowedRightNeighbor(next) || (IsSymmetricPairChar(ch) && next == ch)))
        {
            return false;
        }

        // Inside fenced or inline code, disable Markdown formatting/math auto-pairing.
        if (IsMarkdownSyntaxChar(ch) && (inFencedCode || inInlineCode))
        {
            return false;
        }

        if (ch is '*' or '_' or '~' or '^' && inMath)
        {
            return false;
        }

        switch (ch)
        {
            case '\'':
                // Avoid English contractions/possessives (don't, it's, user's), repeated quotes,
                // and closing an already-open single quote (e.g., 'hello world ' or '中文').
                return !char.IsAsciiLetterOrDigit(prev) &&
                       prev != '\'' &&
                       !HasOddQuoteBefore(text, lineStart, lineEnd, caret, '\'');

            case '"':
                // Avoid pairing right after ASCII alphanumeric (e.g., 12" or word"), repeated quotes,
                // or closing an already-open double quote (e.g., "hello world " or "foo()").
                return !char.IsAsciiLetterOrDigit(prev) &&
                       prev != '"' &&
                       !HasOddQuoteBefore(text, lineStart, lineEnd, caret, '"');

            case '`':
                // Avoid pairing 2nd/3rd+ backtick (so typing ``` works cleanly for code blocks)
                // and avoid pairing right after ASCII alphanumeric characters.
                if (prev == '`')
                {
                    return false;
                }
                return !char.IsAsciiLetterOrDigit(prev);

            case '*':
            case '_':
                // Avoid multiplication (2*3), identifiers (snake_case),
                // 3+ consecutive markers, or closing an unclosed single/double marker on this line.
                if (char.IsAsciiLetterOrDigit(prev))
                {
                    return false;
                }
                if (prev == ch && prev2 == ch)
                {
                    return false;
                }
                if (IsClosingUnclosedMarker(text, lineStart, lineEnd, caret, ch))
                {
                    return false;
                }
                return true;

            case '~':
                // Allow letters before '~' for subscript (e.g., H~2~O), while still avoiding numeric ranges (10~20),
                // 3+ consecutive tildes, or closing an unclosed ~/~~ marker.
                if (char.IsAsciiDigit(prev))
                {
                    return false;
                }
                if (prev == '~' && prev2 == '~')
                {
                    return false;
                }
                if (IsClosingUnclosedMarker(text, lineStart, lineEnd, caret, '~'))
                {
                    return false;
                }
                return true;

            case '^':
                // Allow letters/digits before '^' for superscript (e.g., x^2^, 10^3^),
                // while avoiding footnote syntax ([^1]), consecutive carets, or closing an unclosed ^ marker.
                if (prev is '[' or '^')
                {
                    return false;
                }
                if (HasOddSingleMarkerBefore(text, lineStart, caret, '^') &&
                    HasOddSingleMarkerBefore(text, lineStart, lineEnd, '^'))
                {
                    return false;
                }
                return true;

            case '$':
                // Avoid trailing currency symbols (100$), 3+ dollar signs, or closing an unclosed $/$$.
                if (char.IsAsciiLetterOrDigit(prev))
                {
                    return false;
                }
                if (prev == '$' && prev2 == '$')
                {
                    return false;
                }
                if (IsClosingUnclosedMarker(text, lineStart, lineEnd, caret, '$'))
                {
                    return false;
                }
                return true;

            default:
                // Brackets () [] {} （） 【】 《》 and Chinese quotes ‘ “
                return true;
        }
    }

    private static bool IsInsideMath(string text, int lineStart, int caret)
    {
        // 1. Check multi-line display math ($$ on its own line) strictly before lineStart.
        bool inDisplayMath = false;
        char openFenceChar = '\0';
        int openFenceLen = 0;
        int pos = 0;
        int limit = Math.Clamp(lineStart, 0, text.Length);
        while (pos < limit)
        {
            int end = pos;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
            {
                end++;
            }

            var lineSpan = text.AsSpan(pos, end - pos);
            var prefix = MarkdownContext.ParseLinePrefix(lineSpan);
            var effective = lineSpan[prefix.QuotePrefixLength..];

            if (openFenceChar != '\0')
            {
                if (MarkdownContext.IsClosingFence(effective, openFenceChar, openFenceLen))
                {
                    openFenceChar = '\0';
                    openFenceLen = 0;
                }
            }
            else if (!inDisplayMath && MarkdownContext.TryParseOpeningFence(effective, out char fc, out int fl, out _))
            {
                openFenceChar = fc;
                openFenceLen = fl;
            }
            else if (effective.Trim().SequenceEqual("$$".AsSpan()))
            {
                inDisplayMath = !inDisplayMath;
            }

            pos = end;
            if (pos < text.Length)
            {
                if (text[pos] == '\r')
                {
                    pos++;
                    if (pos < text.Length && text[pos] == '\n') pos++;
                }
                else if (text[pos] == '\n')
                {
                    pos++;
                }
            }
        }

        if (inDisplayMath)
        {
            return true;
        }

        // 2. Check inline math ($...$ or $$...$$) on the current line up to caret.
        var curLine = MarkdownContext.GetLineBounds(text, lineStart);
        int lineEnd = curLine.ContentEnd;
        int endExclusive = Math.Clamp(caret, lineStart, lineEnd);
        int inlineCodeRun = 0;
        int openMathDelim = 0;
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
                int run = 0;
                while (i < endExclusive && text[i] == '$') { run++; i++; }
                if (run is not (1 or 2))
                {
                    continue;
                }

                if (openMathDelim == 0)
                {
                    if (run == 2)
                    {
                        openMathDelim = 2;
                    }
                    else
                    {
                        // Ignore currency like "$5 " unless there is a closing '$' ahead or caret sits directly in "$|$".
                        bool immediatePair = i == endExclusive && endExclusive < lineEnd && text[endExclusive] == '$';
                        bool nextIsSpace = i < lineEnd && char.IsWhiteSpace(text[i]);
                        bool nextIsDigit = i < lineEnd && char.IsAsciiDigit(text[i]);
                        bool hasClosingDollar = HasUnescapedChar(text, endExclusive, lineEnd, '$');
                        if (immediatePair || (!nextIsSpace && (!nextIsDigit || hasClosingDollar)))
                        {
                            openMathDelim = 1;
                        }
                    }
                }
                else if (run == openMathDelim)
                {
                    openMathDelim = 0;
                }
                continue;
            }

            i++;
        }

        return openMathDelim > 0;
    }

    private static bool HasUnescapedChar(string text, int start, int endExclusive, char target)
    {
        for (int i = start; i < endExclusive; i++)
        {
            if (text[i] == '\\' && i + 1 < endExclusive)
            {
                i++;
                continue;
            }
            if (text[i] == target)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsClosingUnclosedMarker(string text, int lineStart, int lineEnd, int caret, char marker)
    {
        if (HasOddSingleMarkerBefore(text, lineStart, caret, marker) &&
            HasOddSingleMarkerBefore(text, lineStart, lineEnd, marker))
        {
            return true;
        }

        if (HasOpenDoubleMarkerBefore(text, lineStart, caret, marker) &&
            HasOpenDoubleMarkerBefore(text, lineStart, lineEnd, marker))
        {
            return true;
        }

        return false;
    }

    private static bool IsAllowedRightNeighbor(char next) =>
        char.IsWhiteSpace(next) || next is
            ')' or ']' or '}' or '|' or
            '）' or '】' or '》' or
            '”' or '’' or '"' or '\'' or
            ',' or '.' or ';' or ':' or '!' or '?' or
            '，' or '。' or '；' or '：' or '！' or '？' or '、' or
            '*' or '_' or '~' or '^' or '=' or '`' or '$';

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

    private static void CountAsymmetricPair(
        string text,
        int start,
        int endExclusive,
        char open,
        char close,
        out int openCount,
        out int closeCount)
    {
        openCount = 0;
        closeCount = 0;
        for (int i = start; i < endExclusive; i++)
        {
            if (text[i] == '\\' && i + 1 < endExclusive)
            {
                i++;
                continue;
            }

            if (text[i] == open)
            {
                openCount++;
            }
            else if (text[i] == close)
            {
                closeCount++;
            }
        }
    }

    private static bool HasOddQuoteBefore(string text, int lineStart, int lineEnd, int endExclusive, char quote)
    {
        int count = 0;
        for (int i = lineStart; i < endExclusive; i++)
        {
            if (text[i] == '\\' && i + 1 < endExclusive)
            {
                i++;
                continue;
            }

            if (text[i] == quote)
            {
                // Ignore ASCII contractions/possessives like don't or user's when tracking single quotes.
                if (quote == '\'' &&
                    i > lineStart && char.IsAsciiLetterOrDigit(text[i - 1]) &&
                    i + 1 < lineEnd && char.IsAsciiLetterOrDigit(text[i + 1]))
                {
                    continue;
                }
                count++;
            }
        }
        return (count & 1) == 1;
    }

    private static bool HasOddSingleMarkerBefore(string text, int lineStart, int endExclusive, char marker)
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
            if (inlineCodeRun == 0 && text[i] == marker)
            {
                int run = 0;
                while (i < endExclusive && text[i] == marker)
                {
                    run++;
                    i++;
                }

                // Single marker (or single part of triple marker for *, _, ~) flips single parity;
                // ignore 3+ dollar/equals runs ($$$, ===) since they are never inline math/highlight delimiters.
                if (run == 1 || (run == 3 && marker is not ('$' or '=')))
                {
                    count++;
                }
                continue;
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

                if (run == 2 || (run == 3 && marker is not ('$' or '=')))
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
