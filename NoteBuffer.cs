using System.Text;

namespace MyDesk;

internal sealed class NoteBuffer(string path, string text, Encoding encoding, string lineEnding)
{
    private const int UndoLimit = 100;
    private sealed record Edit(int Start, string Removed, string Inserted);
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

    internal void SetText(string next, bool recordEdit)
    {
        if (next == Text)
            return;

        if (recordEdit)
        {
            int start = 0;
            while (start < Math.Min(Text.Length, next.Length) && Text[start] == next[start])
                start++;

            int previousEnd = Text.Length;
            int nextEnd = next.Length;
            while (previousEnd > start && nextEnd > start && Text[previousEnd - 1] == next[nextEnd - 1])
            {
                previousEnd--;
                nextEnd--;
            }

            _history.RemoveRange(_cursor, _history.Count - _cursor);
            _history.Add(new(start, Text[start..previousEnd], next[start..nextEnd]));
            if (_history.Count > UndoLimit)
                _history.RemoveAt(0);

            _cursor = _history.Count;
        }

        Text = next;
    }

    internal void Step(bool redo)
    {
        if (redo)
        {
            if (!CanRedo)
                return;

            var edit = _history[_cursor++];
            Text = Text.Remove(edit.Start, edit.Removed.Length).Insert(edit.Start, edit.Inserted);
        }
        else
        {
            if (!CanUndo)
                return;

            var edit = _history[--_cursor];
            Text = Text.Remove(edit.Start, edit.Inserted.Length).Insert(edit.Start, edit.Removed);
        }
    }
}
