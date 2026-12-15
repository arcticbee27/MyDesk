using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.TaskLists;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using WpfList = System.Windows.Documents.List;
using WpfPath = System.Windows.Shapes.Path;
using WpfBlock = System.Windows.Documents.Block;

namespace MyDesk;

internal sealed record MarkdownRenderResult(
    FlowDocument Document,
    IReadOnlyList<MarkdownOutlineItem> Outline,
    IReadOnlyList<ScrollSyncAnchor> Anchors,
    ProcessedLineMap LineMap);

internal sealed class MarkdownPreview
{
    internal const string HtmlImageWidthKey = "MyDesk.HtmlImageWidth";
    private const double MinImageWidth = 48;
    private const int MaxCachedImages = 64;

    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .DisableHtml()
        .Use<HtmlImageExtension>()
        .Build();

    private static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    private sealed class CachedBitmap(long size, DateTime modified, BitmapImage image, long lastUsed)
    {
        public long Size { get; } = size;
        public DateTime Modified { get; } = modified;
        public BitmapImage Image { get; } = image;
        public long LastUsed { get; set; } = lastUsed;
    }

    private sealed class RenderContext(
        string? notePath,
        ProcessedLineMap lineMap,
        Action<string, string>? onImageOpen,
        Action<int, string, int>? onImageResized,
        Action? onImageLayoutChanged)
    {
        public string? NotePath { get; } = notePath;
        public ProcessedLineMap LineMap { get; } = lineMap;
        public Action<string, string>? OnImageOpen { get; } = onImageOpen;
        public Action<int, string, int>? OnImageResized { get; } = onImageResized;
        public Action? OnImageLayoutChanged { get; } = onImageLayoutChanged;
        public List<ScrollSyncAnchor> Anchors { get; } = [];
        public int ImageOccurrenceIndex { get; set; }
    }

    private readonly Dictionary<string, CachedBitmap> _images = new(StringComparer.OrdinalIgnoreCase);
    private long _accessCounter;

    public void ClearImages() => _images.Clear();

    public FlowDocument Render(
        string text,
        string? notePath,
        double imageWidth,
        Action<string, string>? onImageOpen = null,
        Action<int, string, int>? onImageResized = null) =>
        RenderWithMetadata(text, notePath, imageWidth, onImageOpen, onImageResized).Document;

    public MarkdownRenderResult RenderWithMetadata(
        string text,
        string? notePath,
        double imageWidth,
        Action<string, string>? onImageOpen = null,
        Action<int, string, int>? onImageResized = null,
        Action? onImageLayoutChanged = null)
    {
        var document = new FlowDocument
        {
            PagePadding = new Thickness(19, 14, 19, 20),
            FontFamily = UiFont,
            FontSize = 17,
            IsHyphenationEnabled = false
        };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");

        var (processed, lineMap) = BreakLazyListLinesWithMap(text);
        var parsed = Markdown.Parse(processed, Pipeline);
        var outline = MarkdownOutline.ExtractHeadings(parsed, lineMap);

        var context = new RenderContext(notePath, lineMap, onImageOpen, onImageResized, onImageLayoutChanged);
        AddBlocks(parsed, document.Blocks, context, imageWidth);
        return new MarkdownRenderResult(document, outline, context.Anchors, lineMap);
    }

    public static (IReadOnlyList<MarkdownOutlineItem> Outline, ProcessedLineMap LineMap) ParseOutlineOnly(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ([], ProcessedLineMap.BuildIdentity(text));
        }

        var (processed, lineMap) = BreakLazyListLinesWithMap(text);
        var parsed = Markdown.Parse(processed, Pipeline);
        return (MarkdownOutline.ExtractHeadings(parsed, lineMap), lineMap);
    }

    internal static (string Processed, ProcessedLineMap LineMap) BreakLazyListLinesWithMap(string text)
    {
        if (text.IndexOf('\n') < 0 && text.IndexOf('\r') < 0)
        {
            return (text, ProcessedLineMap.BuildIdentity(text));
        }

        // Split original text into logical lines while recording exact original character start/end offsets.
        var origLines = new List<string>();
        var origStarts = new List<int>();
        var origEnds = new List<int>();
        int pos = 0;
        while (pos <= text.Length)
        {
            int lineStart = pos;
            int lineEnd = pos;
            while (lineEnd < text.Length && text[lineEnd] is not ('\r' or '\n'))
            {
                lineEnd++;
            }

            origStarts.Add(lineStart);
            origEnds.Add(lineEnd);
            origLines.Add(text[lineStart..lineEnd]);

            if (lineEnd >= text.Length)
            {
                break;
            }

            pos = lineEnd + 1;
            if (text[lineEnd] == '\r' && pos < text.Length && text[pos] == '\n')
            {
                pos++;
            }
        }

        var result = new List<string>(origLines.Count + 4);
        var processedToOriginal = new List<int>(origLines.Count + 4);
        var processedStarts = new List<int>(origLines.Count + 4);
        int processedOffset = 0;

        void Emit(string lineText, int originalLineIndex)
        {
            processedStarts.Add(processedOffset);
            result.Add(lineText);
            processedToOriginal.Add(originalLineIndex);
            processedOffset += lineText.Length + 1; // +1 for '\n'
        }

        char fenceChar = '\0';
        int fenceLength = 0;
        int? listContentIndent = null;

        for (int origIndex = 0; origIndex < origLines.Count; origIndex++)
        {
            string line = origLines[origIndex];
            int indent = CountIndent(line, out int firstNonSpace);
            var trimmed = line.AsSpan(firstNonSpace);

            if (fenceChar != '\0')
            {
                Emit(line, origIndex);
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
                {
                    Emit("", origIndex);
                }
                listContentIndent = null;
                fenceChar = openChar;
                fenceLength = openLength;
                Emit(line, origIndex);
                continue;
            }

            if (trimmed.IsEmpty)
            {
                listContentIndent = null;
                Emit(line, origIndex);
                continue;
            }

            if (indent <= 3 && IsThematicBreak(trimmed))
            {
                listContentIndent = null;
                Emit(line, origIndex);
                continue;
            }

            if (TryListMarkerContentIndent(trimmed, indent, out int contentIndent))
            {
                listContentIndent = contentIndent;
                Emit(line, origIndex);
                continue;
            }

            if (listContentIndent is int requiredIndent && indent < requiredIndent)
            {
                Emit("", origIndex);
                listContentIndent = null;
            }

            Emit(line, origIndex);
        }

        var map = new ProcessedLineMap(
            origStarts.ToArray(),
            origEnds.ToArray(),
            processedToOriginal.ToArray(),
            processedStarts.ToArray());
        return (string.Join("\n", result), map);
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

    private static bool IsTaskListItem(ListItemBlock item) =>
        item.Count > 0 &&
        item[0] is ParagraphBlock { Inline.FirstChild: TaskList };

    private static void RecordAnchor(RenderContext context, MarkdownObject mdBlock, WpfBlock wpfBlock, bool isHeading = false)
    {
        var range = context.LineMap.MapBlock(mdBlock);
        context.Anchors.Add(new ScrollSyncAnchor(
            range.StartLine,
            range.EndLine,
            range.StartOffset,
            range.EndOffset,
            wpfBlock,
            isHeading));
    }

    private void AddBlocks(ContainerBlock source, BlockCollection target, RenderContext context, double imageWidth)
    {
        foreach (var block in source)
        {
            switch (block)
            {
                case HeadingBlock { IsSetext: true, Level: 2, HeaderCharCount: 1 or 2 } shortUnderline:
                    var textWithDash = NewParagraph();
                    AddInlines(shortUnderline.Inline, textWithDash.Inlines, context, imageWidth);
                    textWithDash.Inlines.Add(new LineBreak());
                    textWithDash.Inlines.Add(new Run(new string('-', shortUnderline.HeaderCharCount)));
                    target.Add(textWithDash);
                    RecordAnchor(context, shortUnderline, textWithDash);
                    break;
                case HeadingBlock heading:
                    var title = new Paragraph
                    {
                        FontSize = heading.Level switch { 1 => 29, 2 => 23, 3 => 19, 4 => 18, 5 => 17, _ => 16 },
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 9, 0, 8)
                    };
                    AddInlines(heading.Inline, title.Inlines, context, imageWidth);
                    target.Add(title);
                    RecordAnchor(context, heading, title, isHeading: true);
                    break;
                case ParagraphBlock paragraph:
                    var body = NewParagraph();
                    AddInlines(paragraph.Inline, body.Inlines, context, imageWidth);
                    target.Add(body);
                    RecordAnchor(context, paragraph, body);
                    break;
                case CodeBlock code:
                    var codeSection = RenderCode(code);
                    target.Add(codeSection);
                    RecordAnchor(context, code, codeSection);
                    break;
                case ListBlock { IsOrdered: false, BulletType: '-', Count: 1 } marker
                    when marker[0] is ListItemBlock { Count: 0 }:
                    var dash = NewParagraph();
                    dash.Inlines.Add(new Run("-"));
                    target.Add(dash);
                    RecordAnchor(context, marker, dash);
                    break;
                case ListBlock list:
                    bool isTaskList = !list.IsOrdered && list.OfType<ListItemBlock>().Any(IsTaskListItem);
                    var renderedList = new WpfList
                    {
                        MarkerStyle = list.IsOrdered
                            ? TextMarkerStyle.Decimal
                            : isTaskList ? TextMarkerStyle.None : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 0, 0, 9),
                        Padding = new Thickness(isTaskList ? 12 : 24, 0, 0, 0)
                    };
                    if (list.IsOrdered && int.TryParse(list.OrderedStart, out int start))
                    {
                        renderedList.StartIndex = Math.Max(1, start);
                    }

                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        var listItem = new ListItem();
                        AddBlocks(item, listItem.Blocks, context, Math.Max(MinImageWidth, imageWidth - 28));
                        if (listItem.Blocks.Count == 0)
                        {
                            var emptyP = NewParagraph();
                            listItem.Blocks.Add(emptyP);
                            RecordAnchor(context, item, emptyP);
                        }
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
                    AddBlocks(quote, quoteSection.Blocks, context, Math.Max(MinImageWidth, imageWidth - 20));
                    target.Add(quoteSection);
                    break;
                case ThematicBreakBlock hr:
                    var rule = new Paragraph
                    {
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        FontSize = 1,
                        Margin = new Thickness(0, 8, 0, 10)
                    };
                    rule.SetResourceReference(Paragraph.BorderBrushProperty, "Divider");
                    target.Add(rule);
                    RecordAnchor(context, hr, rule);
                    break;
                case MdTable table:
                    var wpfTable = RenderTable(table, context, imageWidth);
                    target.Add(wpfTable);
                    RecordAnchor(context, table, wpfTable);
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

    private Table RenderTable(MdTable source, RenderContext context, double imageWidth)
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
                AddBlocks(cell, wpfCell.Blocks, context, Math.Max(MinImageWidth, imageWidth / Math.Max(1, row.Count)));
                wpfRow.Cells.Add(wpfCell);
            }

            group.Rows.Add(wpfRow);
        }

        table.RowGroups.Add(group);
        return table;
    }

    private void AddInlines(ContainerInline? source, InlineCollection target, RenderContext context, double imageWidth)
    {
        if (source is null)
        {
            return;
        }

        foreach (var inline in source)
        {
            switch (inline)
            {
                case TaskList taskList:
                    target.Add(RenderTaskCheckbox(taskList.Checked));
                    break;
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    var codeRun = new Run(code.Content) { FontFamily = MonoFont };
                    codeRun.SetResourceReference(TextElement.BackgroundProperty, "EditorInset");
                    target.Add(codeRun);
                    break;
                case EmphasisInline emphasis:
                    Span styled = emphasis.DelimiterChar == '~'
                        ? new Span { TextDecorations = TextDecorations.Strikethrough }
                        : emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                    AddInlines(emphasis, styled.Inlines, context, imageWidth);
                    target.Add(styled);
                    break;
                case LineBreakInline:
                    target.Add(new LineBreak());
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case LinkInline { IsImage: true } image:
                    target.Add(RenderImage(image, context, imageWidth));
                    break;
                case LinkInline link:
                    var label = new Span();
                    label.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    AddInlines(link, label.Inlines, context, imageWidth);
                    target.Add(label);
                    break;
                case AutolinkInline autoLink:
                    var url = new Run(autoLink.Url);
                    url.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                    target.Add(url);
                    break;
                case ContainerInline container:
                    AddInlines(container, target, context, imageWidth);
                    break;
            }
        }
    }

    private static InlineUIContainer RenderTaskCheckbox(bool isChecked)
    {
        var box = new Border
        {
            Width = 15,
            Height = 15,
            CornerRadius = new CornerRadius(3),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        box.SetResourceReference(Border.BackgroundProperty, isChecked ? "Accent" : "Panel");
        box.SetResourceReference(Border.BorderBrushProperty, isChecked ? "Accent" : "Muted");

        if (isChecked)
        {
            var check = new WpfPath
            {
                Data = Geometry.Parse("M 3,7.2 L 5.8,10 L 11,4.2"),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            check.SetResourceReference(Shape.StrokeProperty, "OnAccent");
            box.Child = check;
        }

        return new InlineUIContainer(box) { BaselineAlignment = BaselineAlignment.Center };
    }

    private System.Windows.Documents.Inline RenderImage(LinkInline image, RenderContext context, double availableWidth)
    {
        int occurrenceIndex = context.ImageOccurrenceIndex++;
        string alt = string.Concat(image.Descendants().OfType<LiteralInline>().Select(inline => inline.Content.ToString()));
        string? url = image.Url;
        double? savedWidth = image.GetData(HtmlImageWidthKey) as double?;

        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                string? path = LocalImagePath(url, context.NotePath);
                if (path is not null && File.Exists(path))
                {
                    BitmapImage bitmap = ReadImage(path);
                    double maxWidth = Math.Max(MinImageWidth, availableWidth);
                    double naturalWidth = Math.Max(1, bitmap.Width);
                    double initialWidth = savedWidth is > 0
                        ? Math.Clamp(savedWidth.Value, MinImageWidth, maxWidth)
                        : Math.Min(maxWidth, naturalWidth);

                    var container = BuildInteractiveImageContainer(
                        bitmap,
                        path,
                        url,
                        alt,
                        occurrenceIndex,
                        initialWidth,
                        maxWidth,
                        context.OnImageOpen,
                        context.OnImageResized);
                    if (context.OnImageLayoutChanged is { } onImgLayout)
                    {
                        container.Loaded += (_, _) => onImgLayout();
                        container.SizeChanged += (_, e) =>
                        {
                            if (e.HeightChanged)
                            {
                                onImgLayout();
                            }
                        };
                    }
                    return new InlineUIContainer(container) { BaselineAlignment = BaselineAlignment.Center };
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or ArgumentException or FormatException or NotSupportedException or FileFormatException)
            {
                // Keep the rest of the note visible when an image cannot be decoded.
            }
        }

        return RenderImageErrorPlaceholder(alt, url);
    }

    private static FrameworkElement BuildInteractiveImageContainer(
        BitmapImage bitmap,
        string filePath,
        string rawUrl,
        string alt,
        int occurrenceIndex,
        double initialWidth,
        double maxWidth,
        Action<string, string>? onImageOpen,
        Action<int, string, int>? onImageResized)
    {
        double aspectRatio = bitmap.Height > 0 ? bitmap.Width / bitmap.Height : 1.0;

        var visual = new Image
        {
            Source = bitmap,
            Width = initialWidth,
            Stretch = Stretch.Uniform,
            Cursor = onImageOpen is not null ? Cursors.Hand : Cursors.Arrow,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetName(visual,
            alt.Length > 0 ? alt : System.IO.Path.GetFileName(filePath));

        var frameBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Child = visual
        };

        var root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 4),
            Background = Brushes.Transparent
        };
        root.Children.Add(frameBorder);

        if (onImageOpen is not null)
        {
            visual.ToolTip = "点击查看大图 · 拖动边缘可调整显示尺寸";
            visual.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onImageOpen(filePath, alt);
            };
        }

        if (onImageResized is not null)
        {
            var sizeText = new TextBlock
            {
                FontSize = 11,
                FontFamily = MonoFont
            };
            sizeText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");

            var sizeBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = sizeText
            };
            sizeBadge.SetResourceReference(Border.BackgroundProperty, "Panel");
            sizeBadge.SetResourceReference(Border.BorderBrushProperty, "Divider");

            var leftHandle = CreateEdgeResizeThumb(HorizontalAlignment.Left, Cursors.SizeWE);
            var rightHandle = CreateEdgeResizeThumb(HorizontalAlignment.Right, Cursors.SizeWE);
            var cornerHandle = CreateCornerResizeThumb();

            bool isDragging = false;
            double dragStartWidth = initialWidth;
            double dragStartX = 0;

            void UpdateHoverVisuals(bool active)
            {
                double opacity = active ? 0.9 : 0.0;
                leftHandle.Opacity = opacity;
                rightHandle.Opacity = opacity;
                cornerHandle.Opacity = opacity;
                if (active)
                {
                    frameBorder.SetResourceReference(Border.BorderBrushProperty, "Divider");
                }
                else
                {
                    frameBorder.BorderBrush = Brushes.Transparent;
                }
            }

            void UpdateBadgeText(double currentWidth)
            {
                int w = (int)Math.Round(currentWidth);
                int h = Math.Max(1, (int)Math.Round(currentWidth / Math.Max(0.01, aspectRatio)));
                sizeText.Text = $"{w} × {h} px";
            }

            void WireResizeThumb(Thumb thumb, double directionSign)
            {
                thumb.DragStarted += (_, e) =>
                {
                    isDragging = true;
                    dragStartWidth = visual.Width;
                    var hostWindow = Window.GetWindow(root);
                    dragStartX = hostWindow is not null ? Mouse.GetPosition(hostWindow).X : 0;
                    UpdateHoverVisuals(true);
                    UpdateBadgeText(dragStartWidth);
                    sizeBadge.Visibility = Visibility.Visible;
                    e.Handled = true;
                };

                thumb.DragDelta += (_, e) =>
                {
                    var hostWindow = Window.GetWindow(root);
                    double nextWidth;
                    if (hostWindow is not null)
                    {
                        double dx = (Mouse.GetPosition(hostWindow).X - dragStartX) * directionSign;
                        nextWidth = Math.Clamp(dragStartWidth + dx, MinImageWidth, maxWidth);
                    }
                    else
                    {
                        nextWidth = Math.Clamp(visual.Width + e.HorizontalChange * directionSign, MinImageWidth, maxWidth);
                    }

                    visual.Width = nextWidth;
                    UpdateBadgeText(nextWidth);
                    e.Handled = true;
                };

                thumb.DragCompleted += (_, e) =>
                {
                    isDragging = false;
                    sizeBadge.Visibility = Visibility.Collapsed;
                    UpdateHoverVisuals(root.IsMouseOver);
                    e.Handled = true;

                    int finalWidth = (int)Math.Round(visual.Width);
                    if (!e.Canceled && Math.Abs(finalWidth - (int)Math.Round(dragStartWidth)) >= 2)
                    {
                        onImageResized(occurrenceIndex, rawUrl, finalWidth);
                    }
                };
            }

            WireResizeThumb(rightHandle, +1.0);
            WireResizeThumb(cornerHandle, +1.0);
            WireResizeThumb(leftHandle, -1.0);

            root.MouseEnter += (_, _) => UpdateHoverVisuals(true);
            root.MouseLeave += (_, _) =>
            {
                if (!isDragging)
                {
                    UpdateHoverVisuals(false);
                }
            };

            root.Children.Add(leftHandle);
            root.Children.Add(rightHandle);
            root.Children.Add(cornerHandle);
            root.Children.Add(sizeBadge);
        }

        return root;
    }

    private static Thumb CreateEdgeResizeThumb(HorizontalAlignment alignment, Cursor cursor)
    {
        var pill = new FrameworkElementFactory(typeof(Border));
        pill.SetValue(FrameworkElement.WidthProperty, 4.0);
        pill.SetValue(FrameworkElement.HeightProperty, 32.0);
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
        pill.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("Accent"));
        pill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        pill.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var hitArea = new FrameworkElementFactory(typeof(Grid));
        hitArea.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        hitArea.AppendChild(pill);

        return new Thumb
        {
            Width = 10,
            HorizontalAlignment = alignment,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = cursor,
            Opacity = 0,
            ToolTip = "拖动边缘调整图片显示尺寸（保持宽高比）",
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = hitArea }
        };
    }

    private static Thumb CreateCornerResizeThumb()
    {
        var dot = new FrameworkElementFactory(typeof(Border));
        dot.SetValue(FrameworkElement.WidthProperty, 10.0);
        dot.SetValue(FrameworkElement.HeightProperty, 10.0);
        dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
        dot.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
        dot.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("Panel"));
        dot.SetValue(Border.BorderBrushProperty, new DynamicResourceExtension("Accent"));
        dot.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
        dot.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 2, 2));

        var hitArea = new FrameworkElementFactory(typeof(Grid));
        hitArea.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        hitArea.AppendChild(dot);

        return new Thumb
        {
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Opacity = 0,
            ToolTip = "拖动角落调整图片显示尺寸（保持宽高比）",
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = hitArea }
        };
    }

    private static InlineUIContainer RenderImageErrorPlaceholder(string alt, string? url)
    {
        string label = alt.Length > 0 ? alt
            : !string.IsNullOrWhiteSpace(url) ? System.IO.Path.GetFileName(url)
            : "";
        string message = label.Length > 0 ? $"图片加载失败：{label}" : "图片加载失败";

        var text = new TextBlock
        {
            Text = message,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var card = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 3, 0, 3),
            Child = text
        };
        card.SetResourceReference(Border.BackgroundProperty, "EditorInset");
        card.SetResourceReference(Border.BorderBrushProperty, "Divider");

        return new InlineUIContainer(card) { BaselineAlignment = BaselineAlignment.Center };
    }

    private BitmapImage ReadImage(string path)
    {
        var file = new FileInfo(path);
        long tick = ++_accessCounter;
        if (_images.TryGetValue(path, out var entry) && entry.Size == file.Length && entry.Modified == file.LastWriteTimeUtc)
        {
            entry.LastUsed = tick;
            return entry.Image;
        }

        using var input = file.OpenRead();
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = input;
        bitmap.EndInit();
        bitmap.Freeze();

        if (_images.Count >= MaxCachedImages)
        {
            // Evict the oldest quarter of entries (LRU) instead of clearing the whole cache.
            foreach (string staleKey in _images.OrderBy(kv => kv.Value.LastUsed).Take(MaxCachedImages / 4).Select(kv => kv.Key).ToArray())
            {
                _images.Remove(staleKey);
            }
        }

        _images[path] = new CachedBitmap(file.Length, file.LastWriteTimeUtc, bitmap, tick);
        return bitmap;
    }

    internal static string? LocalImagePath(string url, string? notePath)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return uri.IsFile && !uri.IsUnc ? uri.LocalPath : null;
        }

        string path = Uri.UnescapeDataString(url).Replace('/', System.IO.Path.DirectorySeparatorChar);
        if (System.IO.Path.IsPathRooted(path) || notePath is null)
        {
            return null;
        }

        return System.IO.Path.GetFullPath(path, System.IO.Path.GetDirectoryName(notePath)!);
    }

    private static Paragraph NewParagraph() => new() { Margin = new Thickness(0, 1, 0, 9) };

    private sealed class HtmlImageExtension : IMarkdownExtension
    {
        public void Setup(MarkdownPipelineBuilder pipeline)
        {
            if (!pipeline.InlineParsers.Contains<HtmlImageInlineParser>())
            {
                pipeline.InlineParsers.Insert(0, new HtmlImageInlineParser());
            }
        }

        public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
        {
        }
    }

    private sealed class HtmlImageInlineParser : InlineParser
    {
        public HtmlImageInlineParser()
        {
            OpeningCharacters = ['<'];
        }

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            if (slice.CurrentChar != '<')
            {
                return false;
            }

            var span = slice.Text.AsSpan(slice.Start, slice.Length);
            if (!MarkdownImageHelper.TryParseHtmlImageTag(span, out var tag))
            {
                return false;
            }

            int spanStart = processor.GetSourcePosition(slice.Start, out int line, out int column);
            int spanEnd = processor.GetSourcePosition(slice.Start + tag.Length - 1, out _, out _);

            var image = new LinkInline(tag.Src, tag.Title)
            {
                IsImage = true,
                Span = new SourceSpan(spanStart, spanEnd),
                Line = line,
                Column = column
            };

            if (tag.Width is double width)
            {
                image.SetData(HtmlImageWidthKey, width);
            }

            if (tag.Alt.Length > 0)
            {
                image.AppendChild(new LiteralInline(tag.Alt));
            }

            slice.Start += tag.Length;
            processor.Inline = image;
            return true;
        }
    }
}
