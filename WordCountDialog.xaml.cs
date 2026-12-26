using System.Text;
using System.Windows;
using System.Windows.Input;

namespace MyDesk;

public partial class WordCountDialog : Window
{
    public WordCountDialog(Window owner, string fileName, string text)
    {
        Owner = owner;
        InitializeComponent();

        DocumentTitle.Text = Loc.Format("Str_WordCount_DocTitleFormat", fileName);
        var stats = Compute(text);
        TotalCharsText.Text = $"{stats.TotalRunes:N0}";
        NonWhitespaceText.Text = $"{stats.NonWhitespaceRunes:N0}";
        CjkCharsText.Text = $"{stats.CjkCharacters:N0}";
        LatinWordsText.Text = $"{stats.LatinWords:N0}";
        LinesParagraphsText.Text = Loc.Format("Str_WordCount_LinesParagraphsFormat", stats.Lines, stats.Paragraphs);
        int totalUnits = stats.CjkCharacters + stats.LatinWords;
        int minutes = totalUnits == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(totalUnits / 300.0));
        ReadTimeText.Text = minutes == 0
            ? Loc.Get("Str_WordCount_LessThanMinute")
            : Loc.Format("Str_WordCount_MinutesFormat", minutes);
    }

    internal readonly record struct DocumentStats(
        int TotalRunes,
        int NonWhitespaceRunes,
        int CjkCharacters,
        int LatinWords,
        int Lines,
        int Paragraphs);

    internal static DocumentStats Compute(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new DocumentStats(0, 0, 0, 0, 1, 0);
        }

        int totalRunes = 0;
        int nonWhitespace = 0;
        int cjk = 0;
        int latinWords = 0;
        bool inLatinWord = false;

        foreach (Rune rune in text.EnumerateRunes())
        {
            totalRunes++;
            if (!Rune.IsWhiteSpace(rune))
            {
                nonWhitespace++;
            }

            int v = rune.Value;
            bool isCjk = (v is >= 0x4E00 and <= 0x9FFF) ||
                         (v is >= 0x3400 and <= 0x4DBF) ||
                         (v is >= 0xF900 and <= 0xFAFF);
            if (isCjk)
            {
                cjk++;
                inLatinWord = false;
            }
            else if (v < 0x80 && (char.IsAsciiLetterOrDigit((char)v) || v == '\''))
            {
                if (!inLatinWord)
                {
                    latinWords++;
                    inLatinWord = true;
                }
            }
            else
            {
                inLatinWord = false;
            }
        }

        int lines = 1;
        int paragraphs = 0;
        bool lineHasContent = false;
        bool inParagraph = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                lines++;
                if (lineHasContent)
                {
                    if (!inParagraph)
                    {
                        paragraphs++;
                        inParagraph = true;
                    }
                }
                else
                {
                    inParagraph = false;
                }
                lineHasContent = false;
            }
            else if (!char.IsWhiteSpace(c))
            {
                lineHasContent = true;
            }
        }

        if (lineHasContent && !inParagraph)
        {
            paragraphs++;
        }

        return new DocumentStats(totalRunes, nonWhitespace, cjk, latinWords, lines, paragraphs);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
