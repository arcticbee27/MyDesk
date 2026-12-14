using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using WpfList = System.Windows.Documents.List;

namespace MyDesk;

internal sealed class MarkdownPreview
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .DisableHtml()
        .Build();
    private static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    private readonly Dictionary<string, (long Size, DateTime Modified, BitmapImage Image)> _images =
        new(StringComparer.OrdinalIgnoreCase);

    public void ClearImages() => _images.Clear();

    public FlowDocument Render(string text, string? notePath, double imageWidth)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(19, 14, 19, 20),
            FontFamily = UiFont,
            FontSize = 17,
            IsHyphenationEnabled = false
        };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");
        AddBlocks(Markdown.Parse(BreakLazyListLines(text), Pipeline), document.Blocks, notePath, imageWidth);
        return document;
    }

    private static string BreakLazyListLines(string text)
    {
        if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0)
            return text;

        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var result = new List<string>(lines.Length + 4);
        char fenceChar = '\0';
        int fenceLength = 0;
        int? listContentIndent = null;

        foreach (string line in lines)
        {
            int indent = CountIndent(line, out int firstNonSpace);
            var trimmed = line.AsSpan(firstNonSpace);

            if (fenceChar != '\0')
            {
                result.Add(line);
                if (indent <= 3 && IsClosingFence(trimmed, fenceChar, fenceLength))
                {
                    fenceChar = '\0';
                    fenceLength = 0;
                }
                continue;
            }

            if (indent <= 3 && TryOpeningFence(trimmed, out char openChar, out int openLength))
            {
                if (listContentIndent is not null && indent < listContentIndent.Value)
                    result.Add("");
                listContentIndent = null;
                fenceChar = openChar;
                fenceLength = openLength;
                result.Add(line);
                continue;
            }

            if (trimmed.IsEmpty)
            {
                listContentIndent = null;
                result.Add(line);
                continue;
            }

            if (indent <= 3 && IsThematicBreak(trimmed))
            {
                listContentIndent = null;
                result.Add(line);
                continue;
            }

            if (TryListMarkerContentIndent(trimmed, indent, out int contentIndent))
            {
                listContentIndent = contentIndent;
                result.Add(line);
                continue;
            }

            if (listContentIndent is int requiredIndent && indent < requiredIndent)
            {
                result.Add("");
                listContentIndent = null;
            }

            result.Add(line);
        }

        return string.Join("\n", result);
    }

    private static int CountIndent(string line, out int firstNonSpace)
    {
        int indent = 0;
        int index = 0;
        while (index < line.Length)
        {
            if (line[index] == ' ')
                indent++;
            else if (line[index] == '\t')
                indent += 4 - (indent % 4);
            else
                break;
            index++;
        }

        firstNonSpace = index;
        return indent;
    }

    private static bool TryOpeningFence(ReadOnlySpan<char> trimmed, out char fenceChar, out int fenceLength)
    {
        fenceChar = '\0';
        fenceLength = 0;
        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
            return false;

        char marker = trimmed[0];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == marker)
            count++;
        if (count < 3)
            return false;
        if (marker == '`' && trimmed[count..].IndexOf('`') >= 0)
            return false;

        fenceChar = marker;
        fenceLength = count;
        return true;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> trimmed, char fenceChar, int fenceLength)
    {
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
            count++;
        if (count < fenceLength)
            return false;
        for (int i = count; i < trimmed.Length; i++)
        {
            if (trimmed[i] is not (' ' or '\t'))
                return false;
        }
        return true;
    }

    private static bool IsThematicBreak(ReadOnlySpan<char> trimmed)
    {
        if (trimmed.Length < 3 || trimmed[0] is not ('-' or '*' or '_'))
            return false;

        char marker = trimmed[0];
        int count = 0;
        foreach (char c in trimmed)
        {
            if (c == marker)
                count++;
            else if (c is not (' ' or '\t'))
                return false;
        }
        return count >= 3;
    }

    private static bool TryListMarkerContentIndent(ReadOnlySpan<char> trimmed, int indent, out int contentIndent)
    {
        contentIndent = 0;
        if (trimmed.IsEmpty)
            return false;

        if (trimmed[0] is '-' or '*' or '+')
        {
            if (trimmed.Length == 1)
            {
                contentIndent = indent + 2;
                return true;
            }
            if (trimmed[1] is ' ' or '\t')
            {
                int spaces = 0;
                int index = 1;
                while (index < trimmed.Length && trimmed[index] is ' ' or '\t')
                {
                    spaces += trimmed[index] == '\t' ? 4 : 1;
                    index++;
                }
                contentIndent = indent + 1 + (index == trimmed.Length ? 1 : Math.Min(spaces, 4));
                return true;
            }
            return false;
        }

        int digits = 0;
        while (digits < trimmed.Length && digits < 9 && char.IsAsciiDigit(trimmed[digits]))
            digits++;
        if (digits > 0 && digits < trimmed.Length && trimmed[digits] is '.' or ')')
        {
            int afterDelimiter = digits + 1;
            if (afterDelimiter == trimmed.Length)
            {
                contentIndent = indent + afterDelimiter + 1;
                return true;
            }
            if (trimmed[afterDelimiter] is ' ' or '\t')
            {
                int spaces = 0;
                int index = afterDelimiter;
                while (index < trimmed.Length && trimmed[index] is ' ' or '\t')
                {
                    spaces += trimmed[index] == '\t' ? 4 : 1;
                    index++;
                }
                contentIndent = indent + afterDelimiter + (index == trimmed.Length ? 1 : Math.Min(spaces, 4));
                return true;
            }
        }

        return false;
    }

    private void AddBlocks(ContainerBlock source, BlockCollection target, string? notePath, double imageWidth)
    {
        foreach (var block in source)
        {
            switch (block)
            {
                case HeadingBlock { IsSetext: true, Level: 2, HeaderCharCount: 1 or 2 } shortUnderline:
                    var textWithDash = NewParagraph();
                    AddInlines(shortUnderline.Inline, textWithDash.Inlines, notePath, imageWidth);
                    textWithDash.Inlines.Add(new LineBreak());
                    textWithDash.Inlines.Add(new Run(new string('-', shortUnderline.HeaderCharCount)));
                    target.Add(textWithDash);
                    break;
                case HeadingBlock heading:
                    var title = new Paragraph
                    {
                        FontSize = heading.Level switch { 1 => 29, 2 => 23, 3 => 19, _ => 18 },
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 9, 0, 8)
                    };
                    AddInlines(heading.Inline, title.Inlines, notePath, imageWidth);
                    target.Add(title);
                    break;
                case ParagraphBlock paragraph:
                    var body = NewParagraph();
                    AddInlines(paragraph.Inline, body.Inlines, notePath, imageWidth);
                    target.Add(body);
                    break;
                case CodeBlock code:
                    target.Add(RenderCode(code));
                    break;
                case ListBlock { IsOrdered: false, BulletType: '-', Count: 1 } marker
                    when marker[0] is ListItemBlock { Count: 0 }:
                    var dash = NewParagraph();
                    dash.Inlines.Add(new Run("-"));
                    target.Add(dash);
                    break;
                case ListBlock list:
                    var renderedList = new WpfList
                    {
                        MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 0, 0, 9),
                        Padding = new Thickness(24, 0, 0, 0)
                    };
                    if (list.IsOrdered && int.TryParse(list.OrderedStart, out int start))
                    {
                        renderedList.StartIndex = Math.Max(1, start);
                    }

                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        var listItem = new ListItem();
                        AddBlocks(item, listItem.Blocks, notePath, imageWidth);
                        if (listItem.Blocks.Count == 0)
                            listItem.Blocks.Add(NewParagraph());
                        renderedList.ListItems.Add(listItem);
                    }

                    target.Add(renderedList);
                    break;
                case QuoteBlock quote:
                    var quoteSection = new Section
                    {
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(12, 2, 4, 1),
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    quoteSection.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                    quoteSection.SetResourceReference(Section.BorderBrushProperty, "Divider");
                    AddBlocks(quote, quoteSection.Blocks, notePath, imageWidth);
                    target.Add(quoteSection);
                    break;
                case ThematicBreakBlock:
                    var rule = new Paragraph
                    {
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        FontSize = 1,
                        Margin = new Thickness(0, 8, 0, 10)
                    };
                    rule.SetResourceReference(Paragraph.BorderBrushProperty, "Divider");
                    target.Add(rule);
                    break;
                case MdTable table:
                    target.Add(RenderTable(table, notePath, imageWidth));
                    break;
            }
        }
    }

    private static Section RenderCode(CodeBlock code)
    {
        var area = new Section
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(11, 8, 11, 9),
            Margin = new Thickness(0, 3, 0, 12)
        };
        area.SetResourceReference(TextElement.BackgroundProperty, "EditorInset");
        area.SetResourceReference(Section.BorderBrushProperty, "Divider");
        if (code is FencedCodeBlock fence && !string.IsNullOrWhiteSpace(fence.Info))
        {
            var language = new Paragraph(new Run(fence.Info))
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 5)
            };
            language.SetResourceReference(TextElement.ForegroundProperty, "Muted");
            area.Blocks.Add(language);
        }

        var content = new Paragraph
        {
            FontFamily = MonoFont,
            FontSize = 15,
            Margin = new Thickness(0)
        };
        string[] lines = code.Lines.ToString().Replace("\r\n", "\n").Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                content.Inlines.Add(new LineBreak());
            }

            content.Inlines.Add(new Run(lines[index]));
        }

        area.Blocks.Add(content);
        return area;
    }

    private Table RenderTable(MdTable source, string? notePath, double imageWidth)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 4, 0, 12) };
        var group = new TableRowGroup();
        foreach (var row in source.OfType<MdTableRow>())
        {
            var wpfRow = new TableRow();
            wpfRow.SetResourceReference(TextElement.BackgroundProperty, row.IsHeader ? "EditorInset" : "Panel");
            foreach (var cell in row.OfType<MdTableCell>())
            {
                var wpfCell = new TableCell
                {
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(7, 4, 7, 0),
                    FontWeight = row.IsHeader ? FontWeights.SemiBold : FontWeights.Normal
                };
                wpfCell.SetResourceReference(TableCell.BorderBrushProperty, "Divider");
                AddBlocks(cell, wpfCell.Blocks, notePath, imageWidth / Math.Max(1, row.Count));
                wpfRow.Cells.Add(wpfCell);
            }

            group.Rows.Add(wpfRow);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private void AddInlines(ContainerInline? source, InlineCollection target, string? notePath, double imageWidth)
    {
        if (source is null)
        {
            return;
        }

        foreach (var inline in source)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    var codeRun = new Run(code.Content) { FontFamily = MonoFont };
                    codeRun.SetResourceReference(TextElement.BackgroundProperty, "EditorInset");
                    target.Add(codeRun);
                    break;
                case EmphasisInline emphasis:
                    Span styled = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                    AddInlines(emphasis, styled.Inlines, notePath, imageWidth);
                    target.Add(styled);
                    break;
                case LineBreakInline:
                    target.Add(new LineBreak());
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case LinkInline { IsImage: true } image:
                    target.Add(RenderImage(image, notePath, imageWidth));
                    break;
                case LinkInline link:
                    var label = new Span();
                    label.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    AddInlines(link, label.Inlines, notePath, imageWidth);
                    target.Add(label);
                    break;
                case AutolinkInline autoLink:
                    var url = new Run(autoLink.Url);
                    url.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    target.Add(url);
                    break;
                case ContainerInline container:
                    AddInlines(container, target, notePath, imageWidth);
                    break;
            }
        }
    }

    private System.Windows.Documents.Inline RenderImage(LinkInline image, string? notePath, double width)
    {
        string alt = string.Concat(image.Descendants().OfType<LiteralInline>().Select(inline => inline.Content.ToString()));
        string? url = image.Url;
        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                string? path = LocalImagePath(url, notePath);
                if (path is not null && File.Exists(path))
                {
                    BitmapImage bitmap = ReadImage(path);
                    var visual = new Image
                    {
                        Source = bitmap,
                        Width = Math.Min(Math.Max(1, width), bitmap.Width),
                        Stretch = Stretch.Uniform
                    };
                    System.Windows.Automation.AutomationProperties.SetName(visual,
                        alt.Length > 0 ? alt : Path.GetFileName(path));
                    return new InlineUIContainer(visual) { BaselineAlignment = BaselineAlignment.Center };
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or ArgumentException or FormatException or NotSupportedException)
            {
                // Keep the rest of the note visible when an attachment cannot be decoded.
            }
        }

        var fallback = new Run(alt.Length == 0 ? "（图片不可用）" : $"{alt}（图片不可用）");
        fallback.SetResourceReference(TextElement.ForegroundProperty, "Muted");
        return fallback;
    }

    private BitmapImage ReadImage(string path)
    {
        var file = new FileInfo(path);
        if (_images.TryGetValue(path, out var entry) && entry.Size == file.Length && entry.Modified == file.LastWriteTimeUtc)
        {
            return entry.Image;
        }

        using var input = file.OpenRead();
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = input;
        bitmap.EndInit();
        bitmap.Freeze();
        if (_images.Count >= 24)
        {
            _images.Clear();
        }
        _images[path] = (file.Length, file.LastWriteTimeUtc, bitmap);
        return bitmap;
    }

    private static string? LocalImagePath(string url, string? notePath)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return uri.IsFile && !uri.IsUnc ? uri.LocalPath : null;
        }

        string path = Uri.UnescapeDataString(url).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(path) || notePath is null)
        {
            return null;
        }

        return Path.GetFullPath(path, Path.GetDirectoryName(notePath)!);
    }

    private static Paragraph NewParagraph() => new() { Margin = new Thickness(0, 1, 0, 9) };

}
