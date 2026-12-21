using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MyDesk;

internal readonly record struct HtmlImageTagInfo(
    int Length,
    string Src,
    string Alt,
    string Title,
    double? Width);

internal static class MarkdownImageHelper
{
    private static readonly Regex HtmlAttrRegex = new(
        @"(?<name>[a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*(?:=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<uq>[^\s""'=<>`]+)))?",
        RegexOptions.CultureInvariant);

    private static readonly Regex StyleWidthRegex = new(
        @"(?:^|;)\s*width\s*:\s*(?<val>\d+(?:\.\d+)?)\s*(?:px)?\s*(?:;|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static bool IsSupportedImageFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff";
    }

    internal static bool HasPlainText(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.UnicodeText))
            {
                return data.GetData(DataFormats.UnicodeText) is string s && s.Length > 0;
            }
            if (data.GetDataPresent(DataFormats.Text))
            {
                return data.GetData(DataFormats.Text) is string s && s.Length > 0;
            }
        }
        catch (Exception error) when (error is ExternalException or IOException or InvalidOperationException)
        {
        }

        return false;
    }

    internal static bool ExtractDroppedImageFiles(
        IDataObject data,
        out string[] imageFiles,
        out int skippedNonImageCount)
    {
        imageFiles = [];
        skippedNonImageCount = 0;

        try
        {
            if (!data.GetDataPresent(DataFormats.FileDrop))
            {
                return false;
            }

            if (data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            {
                return false;
            }

            var supported = new List<string>(paths.Length);
            foreach (string path in paths)
            {
                if (IsSupportedImageFile(path) && File.Exists(path))
                {
                    supported.Add(path);
                }
                else
                {
                    skippedNonImageCount++;
                }
            }

            imageFiles = supported.ToArray();
            return imageFiles.Length > 0;
        }
        catch (Exception error) when (error is ExternalException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool TryExtractClipboardImageBytes(IDataObject data, out byte[] pngBytes)
    {
        pngBytes = [];

        try
        {
            // 1. Prefer raw PNG clipboard format (preserves alpha transparency from Chrome/Edge/screenshots).
            if (data.GetDataPresent("PNG"))
            {
                object? rawPng = data.GetData("PNG");
                byte[]? bytes = rawPng switch
                {
                    MemoryStream ms => ms.ToArray(),
                    Stream s => ReadStreamBytes(s),
                    byte[] arr => arr,
                    _ => null
                };

                if (bytes is { Length: > 8 } && IsValidDecodableImage(bytes))
                {
                    pngBytes = bytes;
                    return true;
                }
            }

            // 2. Try standard WPF BitmapSource from clipboard.
            BitmapSource? bitmap = null;
            if (data.GetDataPresent(DataFormats.Bitmap))
            {
                bitmap = data.GetData(DataFormats.Bitmap) as BitmapSource;
            }

            if (bitmap is null && Clipboard.ContainsImage())
            {
                bitmap = Clipboard.GetImage();
            }

            if (bitmap is not null)
            {
                pngBytes = EncodeBitmapToPng(bitmap);
                return pngBytes.Length > 0;
            }

            // 3. Fallback: decode DeviceIndependentBitmap (CF_DIB) stream if WPF Bitmap conversion failed.
            if (data.GetDataPresent(DataFormats.Dib) && data.GetData(DataFormats.Dib) is MemoryStream dibStream)
            {
                byte[] dibBytes = dibStream.ToArray();
                if (TryConvertDibToPng(dibBytes, out byte[] converted))
                {
                    pngBytes = converted;
                    return true;
                }
            }
        }
        catch (Exception error) when (error is ExternalException or IOException or NotSupportedException or FormatException or InvalidOperationException)
        {
        }

        return false;
    }

    internal static string SaveClipboardImageAsMarkdown(string notePath, byte[] pngBytes)
    {
        using var stream = new MemoryStream(pngBytes, writable: false);
        string relativePath = NoteFiles.AddImage(notePath, "paste.png", stream);
        return NoteFiles.ImageReference(relativePath, "图片", markdown: true);
    }

    internal static string ImportImagesAsMarkdown(string notePath, IReadOnlyList<string> filePaths, string newLine)
    {
        var references = new List<string>(filePaths.Count);
        foreach (string file in filePaths)
        {
            string relativePath = NoteFiles.ImportImage(notePath, file);
            string alt = Path.GetFileNameWithoutExtension(file);
            references.Add(NoteFiles.ImageReference(relativePath, alt, markdown: true));
        }

        return string.Join(newLine, references);
    }

    /// <summary>
    /// Parses a single safe HTML &lt;img ...&gt; tag starting at span[0].
    /// Returns false for any non-img tag or malformed HTML so DisableHtml safety is preserved.
    /// </summary>
    internal static bool TryParseHtmlImageTag(ReadOnlySpan<char> span, out HtmlImageTagInfo info)
    {
        info = default;
        if (span.Length < 6 || span[0] != '<')
        {
            return false;
        }

        if ((span[1] is not ('i' or 'I')) ||
            (span[2] is not ('m' or 'M')) ||
            (span[3] is not ('g' or 'G')) ||
            !char.IsWhiteSpace(span[4]))
        {
            return false;
        }

        // Find matching '>' on the same line respecting single/double quotes.
        char quote = '\0';
        int closeIndex = -1;
        for (int i = 5; i < span.Length; i++)
        {
            char c = span[i];
            if (c is '\r' or '\n')
            {
                return false;
            }

            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else
            {
                if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    closeIndex = i;
                    break;
                }
            }
        }

        if (closeIndex < 0)
        {
            return false;
        }

        int attrEnd = closeIndex;
        if (attrEnd > 5 && span[attrEnd - 1] == '/')
        {
            attrEnd--;
        }

        string attrText = span[5..attrEnd].ToString();
        string? src = null;
        string alt = "";
        string title = "";
        double? width = null;

        foreach (Match match in HtmlAttrRegex.Matches(attrText))
        {
            string name = match.Groups["name"].Value.ToLowerInvariant();
            string rawVal = match.Groups["dq"].Success ? match.Groups["dq"].Value :
                match.Groups["sq"].Success ? match.Groups["sq"].Value :
                match.Groups["uq"].Success ? match.Groups["uq"].Value : "";
            string val = WebUtility.HtmlDecode(rawVal).Trim();

            switch (name)
            {
                case "src":
                    src = val;
                    break;
                case "alt":
                    alt = val;
                    break;
                case "title":
                    title = val;
                    break;
                case "width":
                    if (TryParsePixelValue(val, out double parsedW))
                    {
                        width = parsedW;
                    }
                    break;
                case "style" when width is null:
                    var styleMatch = StyleWidthRegex.Match(val);
                    if (styleMatch.Success &&
                        double.TryParse(styleMatch.Groups["val"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double styleW) &&
                        styleW > 0)
                    {
                        width = styleW;
                    }
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(src))
        {
            return false;
        }

        info = new HtmlImageTagInfo(
            Length: closeIndex + 1,
            Src: src,
            Alt: alt,
            Title: title,
            Width: width);
        return true;
    }

    /// <summary>
    /// Locates the image token in the original Markdown source text and updates its display width
    /// using standard MarkText-compatible &lt;img src="..." alt="..." width="..." /&gt; syntax.
    /// Does not touch the original image file on disk.
    /// </summary>
    internal static bool TryUpdateImageWidth(
        string markdownText,
        int imageOccurrenceIndex,
        string expectedUrl,
        int newWidthPx,
        int currentSelectionStart,
        int currentSelectionLength,
        out TextEdit edit)
    {
        edit = default;
        if (string.IsNullOrEmpty(markdownText) || string.IsNullOrWhiteSpace(expectedUrl) || newWidthPx <= 0)
        {
            return false;
        }

        var document = Markdown.Parse(markdownText, MarkdownPreview.Pipeline);
        var images = document.Descendants<LinkInline>().Where(link => link.IsImage).ToList();
        if (images.Count == 0)
        {
            return false;
        }

        LinkInline? target = null;
        if (imageOccurrenceIndex >= 0 && imageOccurrenceIndex < images.Count &&
            string.Equals(images[imageOccurrenceIndex].Url, expectedUrl, StringComparison.OrdinalIgnoreCase))
        {
            target = images[imageOccurrenceIndex];
        }
        else
        {
            // Fallback: pick matching URL closest to imageOccurrenceIndex.
            int bestDist = int.MaxValue;
            for (int i = 0; i < images.Count; i++)
            {
                if (string.Equals(images[i].Url, expectedUrl, StringComparison.OrdinalIgnoreCase))
                {
                    int dist = Math.Abs(i - imageOccurrenceIndex);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        target = images[i];
                    }
                }
            }
        }

        if (target is null)
        {
            return false;
        }

        int spanStart = target.Span.Start;
        int spanEnd = target.Span.End;
        if (spanStart < 0 || spanEnd < spanStart || spanEnd >= markdownText.Length)
        {
            return false;
        }

        int spanLength = spanEnd - spanStart + 1;
        string alt = string.Concat(target.Descendants().OfType<LiteralInline>().Select(l => l.Content.ToString()));
        string src = target.Url ?? expectedUrl;
        string title = target.Title ?? "";

        // If the existing token is already an <img> tag, preserve its decoded attributes cleanly.
        var originalSpan = markdownText.AsSpan(spanStart, spanLength);
        if (TryParseHtmlImageTag(originalSpan, out var existingTag))
        {
            src = existingTag.Src;
            alt = existingTag.Alt;
            title = existingTag.Title;
        }

        string replacement = BuildSizedHtmlImageTag(src, alt, title, newWidthPx);
        if (originalSpan.Equals(replacement.AsSpan(), StringComparison.Ordinal))
        {
            return false;
        }

        int delta = replacement.Length - spanLength;
        int newSelStart = MapOffset(currentSelectionStart, spanStart, spanLength, delta);
        int newSelEnd = MapOffset(currentSelectionStart + currentSelectionLength, spanStart, spanLength, delta);

        edit = new TextEdit(
            ReplaceStart: spanStart,
            ReplaceLength: spanLength,
            Replacement: replacement,
            NewSelectionStart: newSelStart,
            NewSelectionLength: Math.Max(0, newSelEnd - newSelStart));
        return true;
    }

    internal static string BuildSizedHtmlImageTag(string src, string alt, string title, int widthPx)
    {
        var sb = new StringBuilder(64 + src.Length + alt.Length);
        sb.Append("<img src=\"");
        sb.Append(EscapeHtmlAttr(src));
        sb.Append('"');

        if (!string.IsNullOrEmpty(alt))
        {
            sb.Append(" alt=\"");
            sb.Append(EscapeHtmlAttr(alt));
            sb.Append('"');
        }

        if (!string.IsNullOrEmpty(title))
        {
            sb.Append(" title=\"");
            sb.Append(EscapeHtmlAttr(title));
            sb.Append('"');
        }

        sb.Append(" width=\"");
        sb.Append(widthPx.ToString(CultureInfo.InvariantCulture));
        sb.Append("\" />");
        return sb.ToString();
    }

    private static string EscapeHtmlAttr(string value) =>
        value.Replace("&", "&amp;")
            .Replace("\"", "&quot;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("|", "&#124;");

    private static bool TryParsePixelValue(string value, out double pixels)
    {
        pixels = 0;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        if (trimmed.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^2].Trim();
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            parsed > 0 && !double.IsNaN(parsed) && !double.IsInfinity(parsed))
        {
            pixels = parsed;
            return true;
        }

        return false;
    }

    private static int MapOffset(int offset, int replaceStart, int replaceLength, int delta)
    {
        if (offset <= replaceStart)
        {
            return offset;
        }

        if (offset >= replaceStart + replaceLength)
        {
            return Math.Max(0, offset + delta);
        }

        return replaceStart;
    }

    private static byte[] ReadStreamBytes(Stream stream)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static bool IsValidDecodableImage(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > 0 && decoder.Frames[0].PixelHeight > 0;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or FileFormatException)
        {
            return false;
        }
    }

    private static byte[] EncodeBitmapToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    private static bool TryConvertDibToPng(byte[] dibBytes, out byte[] pngBytes)
    {
        pngBytes = [];
        if (dibBytes.Length < 40)
        {
            return false;
        }

        int headerSize = BitConverter.ToInt32(dibBytes, 0);
        if (headerSize < 40 || headerSize > dibBytes.Length)
        {
            return false;
        }

        short bitCount = BitConverter.ToInt16(dibBytes, 14);
        int compression = BitConverter.ToInt32(dibBytes, 16);
        int clrUsed = BitConverter.ToInt32(dibBytes, 32);

        int paletteEntries = clrUsed > 0 ? clrUsed : (bitCount <= 8 ? 1 << bitCount : 0);
        int extraMasks = headerSize == 40 && compression == 3 ? 12 : 0; // BI_BITFIELDS
        int pixelDataOffset = 14 + headerSize + extraMasks + paletteEntries * 4;
        int fileSize = 14 + dibBytes.Length;

        var bmp = new byte[fileSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(fileSize).CopyTo(bmp, 2);
        BitConverter.GetBytes(pixelDataOffset).CopyTo(bmp, 10);
        dibBytes.CopyTo(bmp, 14);

        using var ms = new MemoryStream(bmp, writable: false);
        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        pngBytes = EncodeBitmapToPng(frame);
        return pngBytes.Length > 0;
    }
}
