using System.Text;

namespace MyDesk;

internal enum TableAlignment
{
    Left,
    Center,
    Right
}

internal static class MarkdownTableHandler
{
    internal readonly record struct CellSpan(int Start, int End, string RawText);

    internal sealed class TableContext
    {
        public int TableStart { get; init; }
        public int TableEnd { get; init; }
        public int CurrentRow { get; init; }
        public int CurrentColumn { get; init; }
        public int ColumnCount { get; init; }
        public List<List<CellSpan>> Rows { get; init; } = [];
        public List<TableAlignment> Alignments { get; init; } = [];
        public string RawMarkdown { get; init; } = "";
    }

    internal static bool IsInsideTable(string text, int caret) =>
        TryGetTableContext(text, caret, out _);

    internal static bool TryGetTableContext(string text, int caret, out TableContext context)
    {
        context = null!;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        caret = Math.Clamp(caret, 0, text.Length);
        var currentLine = MarkdownContext.GetLineBounds(text, caret);
        if (MarkdownContext.IsInsideFencedCodeBlock(text, currentLine.Start))
        {
            return false;
        }

        if (!LooksLikeTableRow(text.AsSpan(currentLine.Start, currentLine.ContentLength)))
        {
            return false;
        }

        // Expand upward and downward to find the full contiguous table block.
        var lineBounds = new List<LineBounds> { currentLine };
        int curIndexInList = 0;

        int upPos = currentLine.Start;
        while (MarkdownContext.TryGetPreviousLine(text, upPos, out var prevLine))
        {
            if (prevLine.Start == upPos)
            {
                break;
            }
            if (MarkdownContext.IsInsideFencedCodeBlock(text, prevLine.Start) ||
                !LooksLikeTableRow(text.AsSpan(prevLine.Start, prevLine.ContentLength)))
            {
                break;
            }
            lineBounds.Insert(0, prevLine);
            curIndexInList++;
            upPos = prevLine.Start;
        }

        int downPos = currentLine.FullEnd;
        while (downPos < text.Length)
        {
            var nextLine = MarkdownContext.GetLineBounds(text, downPos);
            if (nextLine.Start == currentLine.Start && lineBounds.Count > 1)
            {
                break;
            }
            if (MarkdownContext.IsInsideFencedCodeBlock(text, nextLine.Start) ||
                !LooksLikeTableRow(text.AsSpan(nextLine.Start, nextLine.ContentLength)))
            {
                break;
            }
            lineBounds.Add(nextLine);
            if (nextLine.FullEnd <= downPos)
            {
                break;
            }
            downPos = nextLine.FullEnd;
        }

        if (lineBounds.Count < 2)
        {
            return false;
        }

        // Row 1 must be a valid separator row.
        var sepLine = lineBounds[1];
        if (!TryParseSeparatorRow(text.AsSpan(sepLine.Start, sepLine.ContentLength), out List<TableAlignment> alignments) ||
            alignments.Count == 0)
        {
            return false;
        }

        var rows = new List<List<CellSpan>>(lineBounds.Count);
        int columnCount = alignments.Count;
        foreach (var lb in lineBounds)
        {
            var cells = ParseRowCells(text, lb.Start, lb.ContentEnd);
            rows.Add(cells);
        }

        int currentCol = 0;
        var curRowCells = rows[curIndexInList];
        for (int c = 0; c < curRowCells.Count; c++)
        {
            if (caret <= curRowCells[c].End)
            {
                currentCol = c;
                break;
            }
            currentCol = c;
        }

        int tableStart = lineBounds[0].Start;
        int tableEnd = lineBounds[^1].ContentEnd;
        context = new TableContext
        {
            TableStart = tableStart,
            TableEnd = tableEnd,
            CurrentRow = curIndexInList,
            CurrentColumn = Math.Clamp(currentCol, 0, Math.Max(0, columnCount - 1)),
            ColumnCount = columnCount,
            Rows = rows,
            Alignments = alignments,
            RawMarkdown = text[tableStart..tableEnd]
        };
        return true;
    }

    /// <summary>
    /// Automatically escapes literal '|' as '\|' when typing inside an already-complete Markdown table row
    /// (outside $...$ math and inline code), preventing accidental extra columns.
    /// </summary>
    internal static bool TryHandlePipeInput(
        string text,
        int selectionStart,
        int selectionLength,
        string inputText,
        out TextEdit edit)
    {
        edit = default;
        if (inputText != "|" || string.IsNullOrEmpty(text))
        {
            return false;
        }

        selectionStart = Math.Clamp(selectionStart, 0, text.Length);
        selectionLength = Math.Clamp(selectionLength, 0, text.Length - selectionStart);
        int selectionEnd = selectionStart + selectionLength;

        if (!TryGetTableContext(text, selectionStart, out var ctx) || ctx.CurrentRow == 1)
        {
            return false;
        }

        // Only auto-escape once the current row already has all delimiter-defined columns;
        // on incomplete/short rows, allow literal '|' to separate remaining cells.
        var curRow = ctx.Rows[ctx.CurrentRow];
        if (curRow.Count < ctx.ColumnCount || curRow.Count == 0)
        {
            return false;
        }

        // Caret/selection must stay within a single cell (never replacing a cell delimiter '|',
        // nor typing before the leading '|' or after the trailing '|').
        CellSpan? targetCell = null;
        foreach (var cell in curRow)
        {
            if (selectionStart >= cell.Start && selectionEnd <= cell.End)
            {
                targetCell = cell;
                break;
            }
        }
        if (targetCell is not { } activeCell)
        {
            return false;
        }

        // Already escaped by user ('\|')? Let literal '|' pass through.
        int backslashes = 0;
        for (int i = selectionStart - 1; i >= activeCell.Start && text[i] == '\\'; i--)
        {
            backslashes++;
        }
        if ((backslashes & 1) == 1)
        {
            return false;
        }

        // Keep literal '|' inside inline code (`...`) or LaTeX math ($|x| = y$).
        var line = MarkdownContext.GetLineBounds(text, selectionStart);
        if (MarkdownContext.IsInsideInlineCode(text, line.Start, selectionStart) ||
            IsInsideCellMath(text, activeCell.Start, activeCell.End, selectionStart) ||
            IsMidUnclosedInlineMathToken(text, line.Start, selectionStart))
        {
            return false;
        }

        edit = new TextEdit(
            ReplaceStart: selectionStart,
            ReplaceLength: selectionLength,
            Replacement: @"\|",
            NewSelectionStart: selectionStart + 2,
            NewSelectionLength: 0);
        return true;
    }

    private static bool IsInsideCellMath(string text, int cellStart, int cellEnd, int caret)
    {
        int i = cellStart;
        int inlineCodeTicks = 0;
        while (i < cellEnd)
        {
            char c = text[i];
            if (c == '\\' && inlineCodeTicks == 0 && i + 1 < cellEnd)
            {
                i += 2;
                continue;
            }

            if (c == '`')
            {
                int run = 0;
                while (i < cellEnd && text[i] == '`') { run++; i++; }
                if (inlineCodeTicks == 0) inlineCodeTicks = run;
                else if (run == inlineCodeTicks) inlineCodeTicks = 0;
                continue;
            }

            if (inlineCodeTicks == 0 && c == '$')
            {
                if (TryFindMatchingMathEnd(text, i, cellEnd, out int mathEndInclusive))
                {
                    if (caret > i && caret <= mathEndInclusive)
                    {
                        return true;
                    }
                    i = mathEndInclusive + 1;
                    continue;
                }

                // Also allow typing an unclosed formula such as "$|x" before the closing '$' is entered
                // (when '$' precedes caret with no intervening whitespace or digit-currency break).
                int delimCount = 0;
                while (i < cellEnd && text[i] == '$') { delimCount++; i++; }
                if (delimCount is 1 or 2 && caret >= i)
                {
                    var between = text.AsSpan(i, caret - i);
                    bool startsWithSpace = between.Length > 0 && char.IsWhiteSpace(between[0]);
                    bool isCurrencyLike = delimCount == 1 && between.Length > 0 &&
                                          char.IsAsciiDigit(between[0]) && between.IndexOf(' ') >= 0;
                    if (!startsWithSpace && !isCurrencyLike && between.IndexOf('$') < 0 &&
                        (between.Length == 0 || between.IndexOf(' ') < 0))
                    {
                        return true;
                    }
                }
                continue;
            }

            i++;
        }

        return false;
    }

    private static bool IsMidUnclosedInlineMathToken(string text, int lineStart, int caret)
    {
        // Detects typing an unclosed inline math absolute-value expression like "$|x" before closing '$',
        // where the first '|' temporarily splits ParseRowCells before the closing '$' is typed.
        int i = caret - 1;
        while (i >= lineStart && !char.IsWhiteSpace(text[i]) && text[i] != '$')
        {
            i--;
        }

        if (i < lineStart || text[i] != '$')
        {
            return false;
        }

        // Ignore escaped \$ or currency like $5 (digit right after $ without math operator).
        int backslashes = 0;
        for (int b = i - 1; b >= lineStart && text[b] == '\\'; b--)
        {
            backslashes++;
        }
        if ((backslashes & 1) == 1)
        {
            return false;
        }

        int afterDollar = i + 1;
        if (afterDollar == caret)
        {
            return true;
        }

        return !char.IsAsciiDigit(text[afterDollar]);
    }

    internal static bool TryHandleTab(
        string text,
        int selectionStart,
        int selectionLength,
        bool shiftPressed,
        string newLine,
        out TextEdit edit)
    {
        edit = default;
        if (!TryGetTableContext(text, selectionStart, out var ctx))
        {
            return false;
        }

        int row = ctx.CurrentRow;
        int col = ctx.CurrentColumn;
        int cols = ctx.ColumnCount;

        if (!shiftPressed)
        {
            int nextRow = row;
            int nextCol = col + 1;
            int rowCols = ctx.Rows[row].Count;
            if (nextCol >= cols || nextCol >= rowCols)
            {
                nextCol = 0;
                nextRow++;
                if (nextRow == 1)
                {
                    nextRow = 2; // Skip separator row
                }
            }

            // Last cell of last row -> append a new empty row and place caret in its first cell.
            if (nextRow >= ctx.Rows.Count)
            {
                var sb = new StringBuilder();
                sb.Append(newLine).Append("| ");
                for (int c = 1; c < cols; c++)
                {
                    sb.Append(" | ");
                }
                sb.Append(" |");

                int insertPos = ctx.TableEnd;
                string insertion = sb.ToString();
                int newCaret = insertPos + newLine.Length + 2;
                edit = new TextEdit(
                    ReplaceStart: insertPos,
                    ReplaceLength: 0,
                    Replacement: insertion,
                    NewSelectionStart: newCaret,
                    NewSelectionLength: 0);
                return true;
            }

            return SelectCell(ctx, nextRow, nextCol, out edit);
        }
        else
        {
            int prevRow = row;
            int prevCol = col - 1;
            if (prevCol < 0)
            {
                prevRow--;
                if (prevRow == 1)
                {
                    prevRow = 0; // Skip separator row
                }
                if (prevRow < 0)
                {
                    return SelectCell(ctx, 0, 0, out edit);
                }
                prevCol = Math.Min(cols - 1, Math.Max(0, ctx.Rows[prevRow].Count - 1));
            }

            return SelectCell(ctx, prevRow, prevCol, out edit);
        }
    }

    private static bool SelectCell(TableContext ctx, int row, int col, out TextEdit edit)
    {
        edit = default;
        if (row < 0 || row >= ctx.Rows.Count || ctx.Rows[row].Count == 0)
        {
            return false;
        }

        int clampedCol = Math.Clamp(col, 0, ctx.Rows[row].Count - 1);
        var cell = ctx.Rows[row][clampedCol];
        string trimmed = cell.RawText.Trim();
        int selStart;
        int selLen;
        if (trimmed.Length == 0)
        {
            selStart = Math.Min(cell.Start + (cell.End > cell.Start ? 1 : 0), cell.End);
            selLen = 0;
        }
        else
        {
            int leading = cell.RawText.Length - cell.RawText.TrimStart().Length;
            selStart = cell.Start + leading;
            selLen = trimmed.Length;
        }

        edit = new TextEdit(
            ReplaceStart: selStart,
            ReplaceLength: 0,
            Replacement: "",
            NewSelectionStart: selStart,
            NewSelectionLength: selLen);
        return true;
    }

    internal static bool TryInsertRow(string text, int caret, bool below, string newLine, out TextEdit edit)
    {
        edit = default;
        if (!TryGetTableContext(text, caret, out var ctx))
        {
            return false;
        }

        var grid = ExtractCellStrings(ctx);
        var newRow = Enumerable.Repeat("", ctx.ColumnCount).ToList();
        int insertIndex;
        if (ctx.CurrentRow <= 1)
        {
            insertIndex = 2; // Always insert data row below separator
        }
        else
        {
            insertIndex = below ? ctx.CurrentRow + 1 : ctx.CurrentRow;
        }

        grid.Insert(Math.Clamp(insertIndex, 2, grid.Count), newRow);
        return BuildTableEdit(text, ctx, grid, ctx.Alignments, targetRow: insertIndex, targetCol: 0, newLine, out edit);
    }

    internal static bool TryDeleteRow(string text, int caret, string newLine, out TextEdit edit)
    {
        edit = default;
        if (!TryGetTableContext(text, caret, out var ctx))
        {
            return false;
        }

        // Cannot delete header (0) or separator (1) row; keep at least 1 data row or just header+sep
        if (ctx.CurrentRow < 2)
        {
            return false;
        }

        var grid = ExtractCellStrings(ctx);
        grid.RemoveAt(ctx.CurrentRow);
        int nextRow = Math.Min(ctx.CurrentRow, grid.Count - 1);
        if (nextRow == 1) nextRow = 0;
        return BuildTableEdit(text, ctx, grid, ctx.Alignments, targetRow: nextRow, targetCol: ctx.CurrentColumn, newLine, out edit);
    }

    internal static bool TryInsertColumn(string text, int caret, bool right, string newLine, out TextEdit edit)
    {
        edit = default;
        if (!TryGetTableContext(text, caret, out var ctx))
        {
            return false;
        }

        int insertCol = right ? ctx.CurrentColumn + 1 : ctx.CurrentColumn;
        insertCol = Math.Clamp(insertCol, 0, ctx.ColumnCount);

        var grid = ExtractCellStrings(ctx);
        var aligns = new List<TableAlignment>(ctx.Alignments);
        aligns.Insert(insertCol, TableAlignment.Left);

        for (int r = 0; r < grid.Count; r++)
        {
            if (r == 1)
            {
                grid[r].Insert(insertCol, ":---");
            }
            else if (r == 0)
            {
                grid[r].Insert(insertCol, Loc.Format("Str_Md_DefaultColumnFormat", insertCol + 1));
            }
            else
            {
                grid[r].Insert(insertCol, "");
            }
        }

        int targetRow = ctx.CurrentRow == 1 ? 0 : ctx.CurrentRow;
        return BuildTableEdit(text, ctx, grid, aligns, targetRow: targetRow, targetCol: insertCol, newLine, out edit);
    }

    internal static bool TryDeleteColumn(string text, int caret, string newLine, out TextEdit edit)
    {
        edit = default;
        if (!TryGetTableContext(text, caret, out var ctx) || ctx.ColumnCount <= 1)
        {
            return false;
        }

        int delCol = Math.Clamp(ctx.CurrentColumn, 0, ctx.ColumnCount - 1);
        var grid = ExtractCellStrings(ctx);
        var aligns = new List<TableAlignment>(ctx.Alignments);
        aligns.RemoveAt(delCol);

        for (int r = 0; r < grid.Count; r++)
        {
            if (delCol < grid[r].Count)
            {
                grid[r].RemoveAt(delCol);
            }
        }

        int targetCol = Math.Clamp(delCol, 0, aligns.Count - 1);
        int targetRow = ctx.CurrentRow == 1 ? 0 : ctx.CurrentRow;
        return BuildTableEdit(text, ctx, grid, aligns, targetRow: targetRow, targetCol: targetCol, newLine, out edit);
    }

    internal static bool TrySetColumnAlignment(string text, int caret, TableAlignment alignment, string newLine, out TextEdit edit)
    {
        edit = default;
        if (!TryGetTableContext(text, caret, out var ctx))
        {
            return false;
        }

        int col = Math.Clamp(ctx.CurrentColumn, 0, ctx.ColumnCount - 1);
        var grid = ExtractCellStrings(ctx);
        var aligns = new List<TableAlignment>(ctx.Alignments);
        aligns[col] = alignment;
        int targetRow = ctx.CurrentRow == 1 ? 0 : ctx.CurrentRow;
        return BuildTableEdit(text, ctx, grid, aligns, targetRow: targetRow, targetCol: col, newLine, out edit);
    }

    internal static bool TryExtractTableMarkdown(string text, int caret, out string markdown)
    {
        markdown = "";
        if (!TryGetTableContext(text, caret, out var ctx))
        {
            return false;
        }

        markdown = ctx.RawMarkdown;
        return true;
    }

    internal static bool TryConvertTsvToMarkdownTable(string clipboardText, string newLine, out string markdownTable)
    {
        markdownTable = "";
        if (string.IsNullOrWhiteSpace(clipboardText) || clipboardText.IndexOf('\t') < 0)
        {
            return false;
        }

        var rows = ParseTsvRows(clipboardText);
        // Remove trailing empty row common in Excel copy
        while (rows.Count > 0 && rows[^1].Count == 1 && string.IsNullOrWhiteSpace(rows[^1][0]))
        {
            rows.RemoveAt(rows.Count - 1);
        }

        if (rows.Count == 0)
        {
            return false;
        }

        int maxCols = rows.Max(r => r.Count);
        if (maxCols < 2)
        {
            return false;
        }

        // Ensure at least one row actually had tabs (2+ columns) and most non-empty rows are tabular
        int multiColRows = rows.Count(r => r.Count >= 2);
        if (multiColRows == 0 || (rows.Count > 1 && multiColRows * 2 < rows.Count))
        {
            return false;
        }

        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            if (r > 0) sb.Append(newLine);
            sb.Append("| ");
            for (int c = 0; c < maxCols; c++)
            {
                if (c > 0) sb.Append(" | ");
                string val = c < rows[r].Count ? SanitizeCellForMarkdown(rows[r][c]) : "";
                sb.Append(val);
            }
            sb.Append(" |");

            if (r == 0)
            {
                sb.Append(newLine).Append("| ");
                for (int c = 0; c < maxCols; c++)
                {
                    if (c > 0) sb.Append(" | ");
                    sb.Append(":---");
                }
                sb.Append(" |");
            }
        }

        // If Excel copy only had 1 row, still include 1 empty data row so it's a valid editable table
        if (rows.Count == 1)
        {
            sb.Append(newLine).Append("| ");
            for (int c = 0; c < maxCols; c++)
            {
                if (c > 0) sb.Append(" | ");
            }
            sb.Append(" |");
        }

        markdownTable = sb.ToString();
        return true;
    }

    private static string SanitizeCellForMarkdown(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0) return "";
        trimmed = trimmed.Replace("\r\n", "<br>").Replace("\n", "<br>").Replace("\r", "<br>");
        // Escape bare pipes not already escaped
        var sb = new StringBuilder(trimmed.Length + 4);
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '|' && (i == 0 || trimmed[i - 1] != '\\'))
            {
                sb.Append(@"\|");
            }
            else
            {
                sb.Append(trimmed[i]);
            }
        }
        return sb.ToString();
    }

    private static List<List<string>> ParseTsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(c);
                }
            }
            else
            {
                if (c == '"' && cell.Length == 0)
                {
                    inQuotes = true;
                }
                else if (c == '\t')
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                }
                else if (c is '\r' or '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    row.Add(cell.ToString());
                    cell.Clear();
                    rows.Add(row);
                    row = [];
                }
                else
                {
                    cell.Append(c);
                }
            }
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private static List<List<string>> ExtractCellStrings(TableContext ctx)
    {
        var grid = new List<List<string>>(ctx.Rows.Count);
        for (int r = 0; r < ctx.Rows.Count; r++)
        {
            var row = ctx.Rows[r];
            var values = new List<string>(ctx.ColumnCount);
            for (int c = 0; c < ctx.ColumnCount; c++)
            {
                if (c < row.Count)
                {
                    if (c == ctx.ColumnCount - 1 && row.Count > ctx.ColumnCount && r != 1)
                    {
                        // Merge any overflow unescaped cells back into the last column with escaped pipes.
                        var merged = new StringBuilder(row[c].RawText.Trim());
                        for (int extra = c + 1; extra < row.Count; extra++)
                        {
                            string extraText = row[extra].RawText.Trim();
                            merged.Append(merged.Length > 0 ? @" \| " : @"\|");
                            if (extraText.Length > 0)
                            {
                                merged.Append(extraText);
                            }
                        }
                        values.Add(merged.ToString().Trim());
                    }
                    else
                    {
                        values.Add(row[c].RawText.Trim());
                    }
                }
                else
                {
                    values.Add("");
                }
            }
            grid.Add(values);
        }
        return grid;
    }

    private static bool BuildTableEdit(
        string text,
        TableContext ctx,
        List<List<string>> grid,
        List<TableAlignment> alignments,
        int targetRow,
        int targetCol,
        string newLine,
        out TextEdit edit)
    {
        var sb = new StringBuilder();
        int caretOffsetInTable = 0;
        int caretLen = 0;

        for (int r = 0; r < grid.Count; r++)
        {
            if (r > 0) sb.Append(newLine);
            sb.Append("| ");
            for (int c = 0; c < alignments.Count; c++)
            {
                if (c > 0) sb.Append(" | ");
                string val = r == 1
                    ? AlignmentToken(alignments[c])
                    : (c < grid[r].Count ? grid[r][c] : "");

                if (r == targetRow && c == targetCol)
                {
                    caretOffsetInTable = sb.Length;
                    caretLen = val.Length;
                }
                sb.Append(val);
            }
            sb.Append(" |");
        }

        string replacement = sb.ToString();
        edit = new TextEdit(
            ReplaceStart: ctx.TableStart,
            ReplaceLength: ctx.TableEnd - ctx.TableStart,
            Replacement: replacement,
            NewSelectionStart: ctx.TableStart + caretOffsetInTable,
            NewSelectionLength: caretLen);
        return true;
    }

    private static string AlignmentToken(TableAlignment alignment) => alignment switch
    {
        TableAlignment.Center => ":---:",
        TableAlignment.Right => "---:",
        _ => ":---"
    };

    private static bool LooksLikeTableRow(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < 2) return false;
        return trimmed.IndexOf('|') >= 0;
    }

    private static bool TryParseSeparatorRow(ReadOnlySpan<char> line, out List<TableAlignment> alignments)
    {
        alignments = [];
        var trimmed = line.Trim();
        if (trimmed.IsEmpty || trimmed.IndexOf('|') < 0)
        {
            return false;
        }

        if (trimmed[0] == '|') trimmed = trimmed[1..];
        if (!trimmed.IsEmpty && trimmed[^1] == '|') trimmed = trimmed[..^1];
        if (trimmed.IsEmpty) return false;

        int pos = 0;
        while (pos <= trimmed.Length)
        {
            int nextPipe = trimmed[pos..].IndexOf('|');
            var part = (nextPipe < 0 ? trimmed[pos..] : trimmed.Slice(pos, nextPipe)).Trim();
            if (part.Length < 1)
            {
                return false;
            }

            bool leftColon = part[0] == ':';
            bool rightColon = part[^1] == ':';
            int dashStart = leftColon ? 1 : 0;
            int dashEnd = rightColon ? part.Length - 1 : part.Length;
            if (dashEnd <= dashStart)
            {
                return false;
            }
            for (int i = dashStart; i < dashEnd; i++)
            {
                if (part[i] != '-')
                {
                    return false;
                }
            }

            alignments.Add((leftColon, rightColon) switch
            {
                (true, true) => TableAlignment.Center,
                (false, true) => TableAlignment.Right,
                _ => TableAlignment.Left
            });

            if (nextPipe < 0) break;
            pos += nextPipe + 1;
        }

        return alignments.Count > 0;
    }

    private static List<CellSpan> ParseRowCells(string text, int lineStart, int lineEnd)
    {
        var cells = new List<CellSpan>();
        int start = lineStart;
        int end = lineEnd;
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;

        if (start < end && text[start] == '|') start++;
        if (end > start && text[end - 1] == '|' && (end - 2 < start || text[end - 2] != '\\')) end--;

        int cellStart = start;
        int inlineCodeTicks = 0;

        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (c == '\\' && inlineCodeTicks == 0 && i + 1 < end)
            {
                i++;
                continue;
            }

            if (c == '`')
            {
                int run = 0;
                while (i < end && text[i] == '`') { run++; i++; }
                i--;
                if (inlineCodeTicks == 0) inlineCodeTicks = run;
                else if (run == inlineCodeTicks) inlineCodeTicks = 0;
                continue;
            }

            if (inlineCodeTicks == 0 && c == '$')
            {
                if (TryFindMatchingMathEnd(text, i, end, out int mathEndInclusive))
                {
                    i = mathEndInclusive;
                }
                else
                {
                    // Skip the full consecutive $ run so rejected $$$ doesn't re-match inner $
                    while (i + 1 < end && text[i + 1] == '$') i++;
                }
                continue;
            }

            if (inlineCodeTicks == 0 && c == '|')
            {
                cells.Add(new CellSpan(cellStart, i, text[cellStart..i]));
                cellStart = i + 1;
            }
        }

        cells.Add(new CellSpan(cellStart, end, text[cellStart..end]));
        return cells;
    }

    private static bool TryFindMatchingMathEnd(string text, int start, int lineEnd, out int closeEndInclusive)
    {
        closeEndInclusive = -1;
        int delimCount = 0;
        while (start + delimCount < lineEnd && text[start + delimCount] == '$')
        {
            delimCount++;
        }

        if (delimCount is not (1 or 2))
        {
            return false;
        }

        int contentStart = start + delimCount;
        if (contentStart >= lineEnd)
        {
            return false;
        }

        if (delimCount == 1 && char.IsWhiteSpace(text[contentStart]))
        {
            return false;
        }

        int scan = contentStart;
        while (scan < lineEnd)
        {
            char ch = text[scan];
            if (ch == '\\' && scan + 1 < lineEnd)
            {
                scan += 2;
                continue;
            }

            if (ch == '$')
            {
                int closeStart = scan;
                int closeCount = 0;
                while (scan < lineEnd && text[scan] == '$')
                {
                    closeCount++;
                    scan++;
                }

                if (closeCount == delimCount && closeStart > contentStart)
                {
                    if (delimCount == 1)
                    {
                        char beforeClose = text[closeStart - 1];
                        char afterClose = scan < lineEnd ? text[scan] : '\0';
                        if (char.IsWhiteSpace(beforeClose) || char.IsAsciiDigit(afterClose))
                        {
                            return false;
                        }
                    }

                    closeEndInclusive = scan - 1;
                    return true;
                }
                continue;
            }

            scan++;
        }

        return false;
    }
}
