using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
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

                if (bytes is { Length: > 8 } && TryNormalizeClipboardPng(bytes, out byte[] normalized))
                {
                    pngBytes = normalized;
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
        return NoteFiles.ImageReference(relativePath, Loc.Get("Str_Md_DefaultImageAlt"), markdown: true);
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

    private static bool TryLocateImageInline(
        string markdownText,
        int imageOccurrenceIndex,
        string expectedUrl,
        out LinkInline? target)
    {
        target = null;
        if (string.IsNullOrEmpty(markdownText))
        {
            return false;
        }

        string targetUrl = expectedUrl ?? "";
        var document = Markdown.Parse(markdownText, MarkdownPreview.Pipeline);
        var images = document.Descendants<LinkInline>().Where(link => link.IsImage).ToList();
        if (images.Count == 0)
        {
            return false;
        }

        if (imageOccurrenceIndex >= 0 && imageOccurrenceIndex < images.Count &&
            string.Equals(images[imageOccurrenceIndex].Url ?? "", targetUrl, StringComparison.OrdinalIgnoreCase))
        {
            target = images[imageOccurrenceIndex];
            return true;
        }

        int bestDist = int.MaxValue;
        for (int i = 0; i < images.Count; i++)
        {
            if (string.Equals(images[i].Url ?? "", targetUrl, StringComparison.OrdinalIgnoreCase))
            {
                int dist = Math.Abs(i - imageOccurrenceIndex);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    target = images[i];
                }
            }
        }

        return target is not null;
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

        if (!TryLocateImageInline(markdownText, imageOccurrenceIndex, expectedUrl, out LinkInline? target) || target is null)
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

    /// <summary>
    /// Locates the image token (![...](...) or &lt;img ... /&gt;) in the Markdown source text and removes it.
    /// When the image occupies an entire standalone line, removes the empty line cleanly as well.
    /// </summary>
    internal static bool TryRemoveImage(
        string markdownText,
        int imageOccurrenceIndex,
        string expectedUrl,
        int currentSelectionStart,
        int currentSelectionLength,
        out TextEdit edit)
    {
        edit = default;
        if (!TryLocateImageInline(markdownText, imageOccurrenceIndex, expectedUrl, out LinkInline? target) || target is null)
        {
            return false;
        }

        int spanStart = target.Span.Start;
        int spanEnd = target.Span.End;
        if (spanStart < 0 || spanEnd < spanStart || spanEnd >= markdownText.Length)
        {
            return false;
        }

        int removeStart = spanStart;
        int removeLength = spanEnd - spanStart + 1;

        var line = MarkdownContext.GetLineBounds(markdownText, spanStart);
        if (spanStart >= line.Start && spanEnd < line.ContentEnd &&
            markdownText.AsSpan(line.Start, spanStart - line.Start).IsWhiteSpace() &&
            markdownText.AsSpan(spanEnd + 1, line.ContentEnd - (spanEnd + 1)).IsWhiteSpace())
        {
            if (line.FullEnd > line.ContentEnd)
            {
                removeStart = line.Start;
                removeLength = line.FullEnd - line.Start;
            }
            else if (line.Start > 0 && MarkdownContext.TryGetPreviousLine(markdownText, line.Start, out var prevLine))
            {
                removeStart = prevLine.ContentEnd;
                removeLength = line.ContentEnd - prevLine.ContentEnd;
            }
            else
            {
                removeStart = line.Start;
                removeLength = line.ContentEnd - line.Start;
            }
        }

        int delta = -removeLength;
        int newSelStart = MapOffset(currentSelectionStart, removeStart, removeLength, delta);
        int newSelEnd = MapOffset(currentSelectionStart + currentSelectionLength, removeStart, removeLength, delta);

        edit = new TextEdit(
            ReplaceStart: removeStart,
            ReplaceLength: removeLength,
            Replacement: "",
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

    private static bool TryNormalizeClipboardPng(byte[] bytes, out byte[] normalized)
    {
        normalized = [];
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return false;
            }

            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
            {
                return false;
            }

            if (TryFixZeroAlphaBitmap(frame, requireNonZeroRgb: true, out BitmapSource? fixedBitmap) && fixedBitmap is not null)
            {
                normalized = EncodeRawBitmapToPng(fixedBitmap);
                return normalized.Length > 0;
            }

            normalized = bytes;
            return true;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or FileFormatException)
        {
            return false;
        }
    }

    internal static byte[] EncodeBitmapToPng(BitmapSource source)
    {
        BitmapSource normalized = TryFixZeroAlphaBitmap(source, requireNonZeroRgb: false, out BitmapSource? fixedBitmap) && fixedBitmap is not null
            ? fixedBitmap
            : source;
        return EncodeRawBitmapToPng(normalized);
    }

    private static byte[] EncodeRawBitmapToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>
    /// Windows screenshots placed on the clipboard as 32-bit GDI XRGB (CF_BITMAP / CF_DIB) often have
    /// every alpha byte set to 0, which WPF interprets as fully transparent Bgra32/Pbgra32.
    /// Reinterpreting all-zero-alpha pixel buffers as opaque Bgr32 preserves RGB data cleanly.
    /// </summary>
    private static bool TryFixZeroAlphaBitmap(BitmapSource source, bool requireNonZeroRgb, out BitmapSource? opaqueBitmap)
    {
        opaqueBitmap = null;
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
        {
            return false;
        }

        int width = source.PixelWidth;
        int height = source.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 64_000_000)
        {
            return false;
        }

        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);

        bool anyNonZeroRgb = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 0)
            {
                // Has genuine non-zero alpha channel; keep original bitmap untouched.
                return false;
            }

            if (!anyNonZeroRgb && (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0))
            {
                anyNonZeroRgb = true;
            }
        }

        if (requireNonZeroRgb && !anyNonZeroRgb)
        {
            return false;
        }

        double dpiX = source.DpiX > 0 ? source.DpiX : 96.0;
        double dpiY = source.DpiY > 0 ? source.DpiY : 96.0;
        var result = BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Bgr32, null, pixels, stride);
        result.Freeze();
        opaqueBitmap = result;
        return true;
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
