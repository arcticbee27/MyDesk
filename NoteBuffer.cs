using System.Text;

namespace MyDesk;

internal sealed class NoteBuffer(string path, string text, Encoding encoding, string lineEnding)
{
    private const int UndoLimit = 200;
    private const long CoalesceWindowMs = 700;

    private sealed record Edit(int Start, string Removed, string Inserted, int CaretBefore, int CaretAfter, long TimestampMs);

    private readonly List<Edit> _history = [];
    private int _cursor;
    private string _saved = text;

    internal string Path { get; set; } = path;
    internal string Text { get; private set; } = text;
    internal Encoding Encoding { get; private set; } = encoding;
    internal string LineEnding { get; private set; } = lineEnding;
    internal bool HasChanges => Text != _saved;
    internal bool CanUndo => _cursor > 0;
    internal bool CanRedo => _cursor < _history.Count;

    internal void MarkSaved() => _saved = Text;

    internal void ResetToSaved(string savedText, Encoding savedEncoding, string savedLineEnding)
    {
        Text = _saved = savedText;
        Encoding = savedEncoding;
        LineEnding = savedLineEnding;
        _history.Clear();
        _cursor = 0;
    }

    internal void SetText(string next, bool recordEdit, int caretBefore = -1, int caretAfter = -1, bool allowCoalesce = true)
    {
        if (next == Text)
            return;

        if (recordEdit)
        {
            int start = 0;
            int minLen = Math.Min(Text.Length, next.Length);
            while (start < minLen && Text[start] == next[start])
                start++;

            int previousEnd = Text.Length;
            int nextEnd = next.Length;
            while (previousEnd > start && nextEnd > start && Text[previousEnd - 1] == next[nextEnd - 1])
            {
                previousEnd--;
                nextEnd--;
            }

            string removed = Text[start..previousEnd];
            string inserted = next[start..nextEnd];
            int beforeCaret = caretBefore >= 0 ? caretBefore : previousEnd;
            int afterCaret = caretAfter >= 0 ? caretAfter : nextEnd;
            long now = Environment.TickCount64;

            _history.RemoveRange(_cursor, _history.Count - _cursor);

            // Coalesce consecutive short typing or single-char backspace edits into one undo unit.
            if (allowCoalesce && _history.Count > 0 && TryCoalesce(_history[^1], start, removed, inserted, afterCaret, now, out Edit merged))
            {
                _history[^1] = merged;
            }
            else
            {
                _history.Add(new(start, removed, inserted, beforeCaret, afterCaret, now));
                if (_history.Count > UndoLimit)
                    _history.RemoveAt(0);
            }

            _cursor = _history.Count;
        }

        Text = next;
    }

    internal void Step(bool redo) => Step(redo, out _);

    internal bool Step(bool redo, out int restoredCaret)
    {
        restoredCaret = 0;
        if (redo)
        {
            if (!CanRedo)
                return false;

            var edit = _history[_cursor++];
            Text = Text.Remove(edit.Start, edit.Removed.Length).Insert(edit.Start, edit.Inserted);
            restoredCaret = Math.Clamp(edit.CaretAfter, 0, Text.Length);
            return true;
        }
        else
        {
            if (!CanUndo)
                return false;

            var edit = _history[--_cursor];
            Text = Text.Remove(edit.Start, edit.Inserted.Length).Insert(edit.Start, edit.Removed);
            restoredCaret = Math.Clamp(edit.CaretBefore, 0, Text.Length);
            return true;
        }
    }

    private static bool TryCoalesce(
        Edit prev,
        int start,
        string removed,
        string inserted,
        int afterCaret,
        long now,
        out Edit merged)
    {
        merged = prev;
        if (now - prev.TimestampMs > CoalesceWindowMs)
        {
            return false;
        }

        // Consecutive typing (pure insertion right after previous insertion, no newlines, small burst)
        if (prev.Removed.Length == 0 && removed.Length == 0 &&
            inserted.Length is >= 1 and <= 4 &&
            !inserted.Contains('\n') && !inserted.Contains('\r') &&
            prev.Inserted.Length + inserted.Length <= 64 &&
            start == prev.Start + prev.Inserted.Length)
        {
            merged = prev with
            {
                Inserted = prev.Inserted + inserted,
                CaretAfter = afterCaret,
                TimestampMs = now
            };
            return true;
        }

        // Consecutive backspace (pure deletion immediately before previous deletion)
        if (prev.Inserted.Length == 0 && inserted.Length == 0 &&
            removed.Length == 1 &&
            !removed.Contains('\n') && !removed.Contains('\r') &&
            prev.Removed.Length < 64 &&
            start + removed.Length == prev.Start)
        {
            merged = prev with
            {
                Start = start,
                Removed = removed + prev.Removed,
                CaretAfter = afterCaret,
                TimestampMs = now
            };
            return true;
        }

        return false;
    }
}
