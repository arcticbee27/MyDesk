using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MyDesk;

internal sealed record CoursewareLinkTarget(
    string TargetPath,
    int? PageNumber,
    string RawUrl,
    bool Exists)
{
    public string FileName => Path.GetFileName(TargetPath);
}

internal sealed record CoursewareReference(
    string NotePath,
    string NoteName,
    string NoteLocation,
    string TargetDocumentPath,
    int? PageNumber,
    string DisplayText,
    int LineNumber,
    int TextOffset,
    int TextLength,
    string ContextTitle,
    string ContextSnippet)
{
    public string LineLabel => Loc.Format("Str_Courseware_LineLabelFormat", LineNumber);
    public string PageBadgeText => PageNumber.HasValue
        ? Loc.Format("Str_Courseware_PageBadgeFormat", PageNumber.Value)
        : Loc.Get("Str_Courseware_WholeDocBadge");
    public bool HasPageNumber => PageNumber.HasValue;
    public bool HasContextTitle => !string.IsNullOrWhiteSpace(ContextTitle);
    public bool HasContextSnippet => !string.IsNullOrWhiteSpace(ContextSnippet);
}

internal sealed record DocumentLinkedNotesSnapshot(
    string DocumentPath,
    int CurrentPage,
    IReadOnlyList<CoursewareReference> CurrentPageNotes,
    IReadOnlyList<CoursewareReference> OtherPageNotes,
    IReadOnlyList<CoursewareReference> DocumentLevelNotes)
{
    public int CurrentPageCount => CurrentPageNotes.Count;
    public int OtherCount => OtherPageNotes.Count + DocumentLevelNotes.Count;
    public int TotalCount => CurrentPageNotes.Count + OtherPageNotes.Count + DocumentLevelNotes.Count;
}

internal static partial class CoursewareLinkParser
{
    internal sealed record ParsedLinkSpan(
        int StartOffset,
        int Length,
        int LabelStartOffset,
        int LabelLength,
        int DestinationStartOffset,
        int DestinationLength,
        bool WrappedInAngleBrackets,
        string DisplayText,
        string RawUrl,
        bool WasLibraryRelative,
        CoursewareLinkTarget Target);

    private static readonly Regex PageFragmentRegex = new(
        @"^(?:page=|p=)?([1-9]\d*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ExternalSchemeRegex = new(
        @"^[a-zA-Z][a-zA-Z0-9+.\-]{1,}:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HeadingPrefixRegex = new(
        @"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InlineMarkdownLinkRegex = new(
        @"!?\[([^\]]+)\]\((?:<[^>]+>|[^)\r\n]+)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex LeadingBlockMarkerRegex = new(
        @"^(?:\s*>\s*)+|^\s*(?:[-*+]\s+\[[ xX]\]\s+|[-*+]\s+|\d+[.)]\s+|#{1,6}\s+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string FormatDefaultLabel(string documentPath, int? pageNumber)
    {
        string fileName = Path.GetFileName(documentPath);
        return pageNumber is >= 1
            ? Loc.Format("Str_Courseware_DefaultLabelPageFormat", fileName, pageNumber.Value)
            : Loc.Format("Str_Courseware_DefaultLabelDocFormat", fileName);
    }

    public static string BuildMarkdownLink(
        string documentPath,
        int? pageNumber,
        string? notePath,
        string? libraryRoot,
        string? customLabel = null)
    {
        string label = string.IsNullOrWhiteSpace(customLabel)
            ? FormatDefaultLabel(documentPath, pageNumber)
            : customLabel.Trim();
        string escapedLabel = EscapeLabel(label);

        string destination = BuildLinkDestination(documentPath, pageNumber, notePath, libraryRoot, forceLibraryRelative: false);
        string formattedDest = FormatDestination(destination);
        return $"[{escapedLabel}]({formattedDest})";
    }

    public static string BuildLinkDestination(
        string documentPath,
        int? pageNumber,
        string? notePath,
        string? libraryRoot,
        bool forceLibraryRelative)
    {
        string normalizedDoc = NormalizeSafe(documentPath);
        string pathPart;

        if (!forceLibraryRelative && !string.IsNullOrWhiteSpace(notePath))
        {
            string? noteDir = Path.GetDirectoryName(NormalizeSafe(notePath));
            if (!string.IsNullOrWhiteSpace(noteDir))
            {
                try
                {
                    pathPart = Path.GetRelativePath(noteDir, normalizedDoc).Replace('\\', '/');
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException)
                {
                    pathPart = normalizedDoc.Replace('\\', '/');
                }
            }
            else
            {
                pathPart = normalizedDoc.Replace('\\', '/');
            }
        }
        else if (!string.IsNullOrWhiteSpace(libraryRoot))
        {
            string normalizedRoot = NormalizeSafe(libraryRoot);
            if (NoteLibrary.IsAtOrBelow(normalizedDoc, normalizedRoot))
            {
                pathPart = "/" + Path.GetRelativePath(normalizedRoot, normalizedDoc).Replace('\\', '/');
            }
            else
            {
                pathPart = normalizedDoc.Replace('\\', '/');
            }
        }
        else
        {
            pathPart = normalizedDoc.Replace('\\', '/');
        }

        if (pageNumber is >= 1)
        {
            return $"{pathPart}#page={pageNumber.Value}";
        }

        return pathPart;
    }

    public static bool TryParseLinkUrl(
        string? rawUrl,
        string? notePath,
        string? libraryRoot,
        out CoursewareLinkTarget target)
    {
        return TryParseLinkUrlInternal(rawUrl, notePath, libraryRoot, out target, out _);
    }

    private static bool TryParseLinkUrlInternal(
        string? rawUrl,
        string? notePath,
        string? libraryRoot,
        out CoursewareLinkTarget target,
        out bool wasLibraryRelative)
    {
        target = default!;
        wasLibraryRelative = false;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
        {
            return false;
        }

        // Ignore web / external URI schemes (but allow Windows drive letters like C:\ or C:/).
        if (ExternalSchemeRegex.IsMatch(trimmed))
        {
            return false;
        }

        string pathPart = trimmed;
        int? pageNumber = null;

        int hashIndex = trimmed.LastIndexOf('#');
        if (hashIndex >= 0)
        {
            string fragment = trimmed[(hashIndex + 1)..].Trim();
            if (fragment.Length > 0)
            {
                var fragMatch = PageFragmentRegex.Match(fragment);
                if (fragMatch.Success &&
                    int.TryParse(fragMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPage) &&
                    parsedPage >= 1)
                {
                    pageNumber = parsedPage;
                    pathPart = trimmed[..hashIndex].Trim();
                }
                else
                {
                    // Unknown fragment on a non-courseware or anchor link; only keep if pathPart is a document.
                    string candidatePath = trimmed[..hashIndex].Trim();
                    string unescapedCandidate = SafeUnescape(candidatePath);
                    if (!NoteFiles.IsDocument(unescapedCandidate))
                    {
                        return false;
                    }
                    pathPart = candidatePath;
                }
            }
            else
            {
                pathPart = trimmed[..hashIndex].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(pathPart))
        {
            return false;
        }

        string decodedPath = SafeUnescape(pathPart);
        if (!NoteFiles.IsDocument(decodedPath))
        {
            return false;
        }

        string osPath = decodedPath.Replace('/', Path.DirectorySeparatorChar);
        string? resolved = null;

        bool startsWithRootSlash = (decodedPath.StartsWith('/') || decodedPath.StartsWith('\\')) &&
            !decodedPath.StartsWith("//", StringComparison.Ordinal) &&
            !decodedPath.StartsWith(@"\\", StringComparison.Ordinal);

        try
        {
            if (startsWithRootSlash)
            {
                wasLibraryRelative = true;
                if (string.IsNullOrWhiteSpace(libraryRoot))
                {
                    return false;
                }
                string relFromRoot = osPath.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                resolved = NoteLibrary.NormalizePath(Path.Combine(libraryRoot, relFromRoot));
            }
            else if (Path.IsPathFullyQualified(osPath))
            {
                resolved = NoteLibrary.NormalizePath(osPath);
            }
            else if (!string.IsNullOrWhiteSpace(notePath))
            {
                string? noteDir = Path.GetDirectoryName(notePath);
                if (!string.IsNullOrWhiteSpace(noteDir))
                {
                    resolved = NoteLibrary.NormalizePath(Path.Combine(noteDir, osPath));
                }
            }
            else if (!string.IsNullOrWhiteSpace(libraryRoot))
            {
                resolved = NoteLibrary.NormalizePath(Path.Combine(libraryRoot, osPath));
            }
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(resolved))
        {
            return false;
        }

        bool exists = File.Exists(resolved);
        if (!exists && !startsWithRootSlash && !Path.IsPathFullyQualified(osPath) && !string.IsNullOrWhiteSpace(libraryRoot))
        {
            try
            {
                string rootFallback = NoteLibrary.NormalizePath(Path.Combine(libraryRoot, osPath));
                if (File.Exists(rootFallback))
                {
                    resolved = rootFallback;
                    exists = true;
                }
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        target = new CoursewareLinkTarget(resolved, pageNumber, rawUrl.Trim(), exists);
        return true;
    }

    public static bool TryFindLinkAtOffset(
        string text,
        int caretOffset,
        string? notePath,
        string? libraryRoot,
        out CoursewareLinkTarget target,
        out string displayText)
    {
        target = default!;
        displayText = string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        int clamped = Math.Clamp(caretOffset, 0, text.Length);
        var spans = ScanLinkSpans(text, notePath, libraryRoot);
        foreach (var span in spans)
        {
            if (clamped >= span.StartOffset && clamped <= span.StartOffset + span.Length)
            {
                target = span.Target;
                displayText = span.DisplayText;
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<CoursewareReference> ExtractReferences(string notePath, string text, string libraryRoot)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("](", StringComparison.Ordinal) < 0)
        {
            return [];
        }

        var spans = ScanLinkSpans(text, notePath, libraryRoot);
        if (spans.Count == 0)
        {
            return [];
        }

        var lines = SplitLinesWithOffsets(text);
        string noteName = Path.GetFileName(notePath);
        string noteFolder = Path.GetDirectoryName(notePath) ?? libraryRoot;
        string noteLocation = FormatFolderLabel(libraryRoot, noteFolder);

        var results = new List<CoursewareReference>(spans.Count);
        foreach (var span in spans)
        {
            int lineIndex = FindLineIndex(lines, span.StartOffset);
            (string title, string snippet) = ExtractContext(text, lines, lineIndex, span);
            results.Add(new CoursewareReference(
                NotePath: notePath,
                NoteName: noteName,
                NoteLocation: noteLocation,
                TargetDocumentPath: span.Target.TargetPath,
                PageNumber: span.Target.PageNumber,
                DisplayText: span.DisplayText,
                LineNumber: lineIndex + 1,
                TextOffset: span.StartOffset,
                TextLength: span.Length,
                ContextTitle: title,
                ContextSnippet: snippet));
        }

        return results;
    }

    public static IReadOnlyList<ParsedLinkSpan> ScanLinkSpans(string text, string? notePath, string? libraryRoot)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("](", StringComparison.Ordinal) < 0)
        {
            return [];
        }

        var results = new List<ParsedLinkSpan>();
        var lines = SplitLinesWithOffsets(text);

        char fenceChar = '\0';
        int fenceLength = 0;

        for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++)
        {
            var line = lines[lineIdx];
            string content = text.Substring(line.Start, line.Length);
            int indent = 0;
            while (indent < content.Length && content[indent] == ' ')
            {
                indent++;
            }

            var trimmed = content.AsSpan(indent);
            if (fenceChar != '\0')
            {
                if (indent <= 3 && IsClosingFence(trimmed, fenceChar, fenceLength))
                {
                    fenceChar = '\0';
                    fenceLength = 0;
                }
                continue;
            }

            if (indent <= 3 && TryOpeningFence(trimmed, out char openChar, out int openLen))
            {
                fenceChar = openChar;
                fenceLength = openLen;
                continue;
            }

            if (content.IndexOf("](", StringComparison.Ordinal) < 0)
            {
                continue;
            }

            ScanLineForLinks(content, line.Start, notePath, libraryRoot, results);
        }

        return results;
    }

    public static IReadOnlyList<NoteBuffer> RewriteLinksForRelocations(
        NoteLibrary library,
        IReadOnlyList<PathRelocation> relocations,
        IReadOnlyCollection<NoteBuffer> openNotes)
    {
        var updatedOpenBuffers = new List<NoteBuffer>();
        if (relocations.Count == 0)
        {
            return updatedOpenBuffers;
        }

        var openByPath = new Dictionary<string, NoteBuffer>(StringComparer.OrdinalIgnoreCase);
        foreach (var note in openNotes)
        {
            if (!string.IsNullOrWhiteSpace(note.Path))
            {
                openByPath[NormalizeSafe(note.Path)] = note;
            }
        }

        foreach (string notePath in EnumerateLibraryMarkdownFiles(library))
        {
            string normalizedNewPath = NormalizeSafe(notePath);
            string oldNotePath = ReverseRelocation(relocations, normalizedNewPath);
            bool noteMovedFolders = !string.Equals(
                Path.GetDirectoryName(oldNotePath),
                Path.GetDirectoryName(normalizedNewPath),
                StringComparison.OrdinalIgnoreCase);

            bool isOpen = openByPath.TryGetValue(normalizedNewPath, out var openNote);
            string text;
            Encoding? encoding = null;
            string? lineEnding = null;

            if (isOpen && openNote is not null)
            {
                text = openNote.Text;
            }
            else
            {
                try
                {
                    var loaded = NoteFiles.Read(normalizedNewPath);
                    text = loaded.Text;
                    encoding = loaded.Encoding;
                    lineEnding = loaded.LineEnding;
                }
                catch (Exception error) when (DocumentTextCache.IsReadError(error) || error is DecoderFallbackException)
                {
                    continue;
                }
            }

            if (text.IndexOf("](", StringComparison.Ordinal) < 0)
            {
                continue;
            }

            var spans = ScanLinkSpans(text, oldNotePath, library.Root);
            if (spans.Count == 0)
            {
                continue;
            }

            var replacements = new List<(int Start, int Length, string Replacement)>();
            foreach (var span in spans)
            {
                string oldTargetPath = span.Target.TargetPath;
                string newTargetPath = PathRelocation.UpdatePath(relocations, oldTargetPath) ?? oldTargetPath;
                bool targetChanged = !NoteLibrary.SamePath(oldTargetPath, newTargetPath);
                bool needsRewrite = targetChanged || (noteMovedFolders && !span.WasLibraryRelative);
                if (!needsRewrite)
                {
                    continue;
                }

                string newDest = BuildLinkDestination(
                    newTargetPath,
                    span.Target.PageNumber,
                    normalizedNewPath,
                    library.Root,
                    forceLibraryRelative: span.WasLibraryRelative);
                string formattedDest = FormatDestination(newDest);

                string newLabel = span.DisplayText;
                if (targetChanged)
                {
                    string oldName = Path.GetFileName(oldTargetPath);
                    string newName = Path.GetFileName(newTargetPath);
                    if (!string.Equals(oldName, newName, StringComparison.Ordinal) &&
                        newLabel.Contains(oldName, StringComparison.OrdinalIgnoreCase))
                    {
                        newLabel = newLabel.Replace(oldName, newName, StringComparison.OrdinalIgnoreCase);
                    }
                }

                string rebuilt = $"[{EscapeLabel(newLabel)}]({formattedDest})";
                if (!string.Equals(rebuilt, text.Substring(span.StartOffset, span.Length), StringComparison.Ordinal))
                {
                    replacements.Add((span.StartOffset, span.Length, rebuilt));
                }
            }

            if (replacements.Count == 0)
            {
                continue;
            }

            var sb = new StringBuilder(text);
            for (int i = replacements.Count - 1; i >= 0; i--)
            {
                var rep = replacements[i];
                sb.Remove(rep.Start, rep.Length);
                sb.Insert(rep.Start, rep.Replacement);
            }

            string updatedText = sb.ToString();
            if (isOpen && openNote is not null)
            {
                if (!openNote.HasChanges)
                {
                    try
                    {
                        NoteFiles.Write(normalizedNewPath, updatedText, openNote.Encoding, openNote.LineEnding);
                        openNote.ResetToSaved(updatedText, openNote.Encoding, openNote.LineEnding);
                        updatedOpenBuffers.Add(openNote);
                    }
                    catch (Exception error) when (DocumentTextCache.IsReadError(error))
                    {
                        openNote.SetText(updatedText, recordEdit: true, allowCoalesce: false);
                        updatedOpenBuffers.Add(openNote);
                    }
                }
                else
                {
                    openNote.SetText(updatedText, recordEdit: true, allowCoalesce: false);
                    updatedOpenBuffers.Add(openNote);
                }
            }
            else if (encoding is not null && lineEnding is not null)
            {
                try
                {
                    NoteFiles.Write(normalizedNewPath, updatedText, encoding, lineEnding);
                }
                catch (Exception error) when (DocumentTextCache.IsReadError(error))
                {
                }
            }
        }

        return updatedOpenBuffers;
    }

    internal static IEnumerable<string> EnumerateLibraryMarkdownFiles(NoteLibrary library)
    {
        var folders = new Queue<string>();
        folders.Enqueue(library.Root);
        while (folders.TryDequeue(out string? folder))
        {
            IReadOnlyList<LibraryEntry> entries;
            try
            {
                entries = library.ReadSearchFolder(folder);
            }
            catch (Exception error) when (DocumentTextCache.IsReadError(error))
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (!entry.IsPage)
                {
                    folders.Enqueue(entry.Path);
                }
                else if (NoteFiles.IsMarkdown(entry.Path))
                {
                    yield return entry.Path;
                }
            }
        }
    }

    internal static IEnumerable<LibraryEntry> EnumerateLibraryCoursewareFiles(NoteLibrary library)
    {
        var folders = new Queue<string>();
        folders.Enqueue(library.Root);
        while (folders.TryDequeue(out string? folder))
        {
            IReadOnlyList<LibraryEntry> entries;
            try
            {
                entries = library.ReadSearchFolder(folder);
            }
            catch (Exception error) when (DocumentTextCache.IsReadError(error))
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (!entry.IsPage)
                {
                    folders.Enqueue(entry.Path);
                }
                else if (NoteFiles.IsDocument(entry.Path))
                {
                    yield return entry;
                }
            }
        }
    }

    private static void ScanLineForLinks(
        string line,
        int lineStartOffset,
        string? notePath,
        string? libraryRoot,
        List<ParsedLinkSpan> results)
    {
        int i = 0;
        while (i < line.Length)
        {
            // Skip inline code spans (`...`).
            if (line[i] == '`')
            {
                int tickCount = 0;
                while (i + tickCount < line.Length && line[i + tickCount] == '`')
                {
                    tickCount++;
                }

                int search = i + tickCount;
                int close = -1;
                while (search < line.Length)
                {
                    if (line[search] == '`')
                    {
                        int run = 0;
                        while (search + run < line.Length && line[search + run] == '`')
                        {
                            run++;
                        }
                        if (run == tickCount)
                        {
                            close = search + run;
                            break;
                        }
                        search += run;
                    }
                    else
                    {
                        search++;
                    }
                }

                i = close >= 0 ? close : i + tickCount;
                continue;
            }

            if (line[i] == '\\' && i + 1 < line.Length)
            {
                i += 2;
                continue;
            }

            if (line[i] != '[')
            {
                i++;
                continue;
            }

            // Skip image links ![alt](url).
            if (i > 0 && line[i - 1] == '!' && (i < 2 || line[i - 2] != '\\'))
            {
                i++;
                continue;
            }

            int labelStart = i + 1;
            int closeBracket = FindClosingBracket(line, labelStart);
            if (closeBracket < 0 || closeBracket + 1 >= line.Length || line[closeBracket + 1] != '(')
            {
                i++;
                continue;
            }

            int destOpen = closeBracket + 1;
            if (!TryReadDestination(line, destOpen + 1, out int destStart, out int destLength,
                    out int closeParen, out bool angleWrapped, out string rawUrl))
            {
                i = destOpen + 1;
                continue;
            }

            string rawLabel = line.Substring(labelStart, closeBracket - labelStart);
            string displayText = UnescapeLabel(rawLabel).Trim();

            if (TryParseLinkUrlInternal(rawUrl, notePath, libraryRoot, out var target, out bool wasLibraryRelative))
            {
                results.Add(new ParsedLinkSpan(
                    StartOffset: lineStartOffset + i,
                    Length: closeParen - i + 1,
                    LabelStartOffset: lineStartOffset + labelStart,
                    LabelLength: closeBracket - labelStart,
                    DestinationStartOffset: lineStartOffset + destStart,
                    DestinationLength: destLength,
                    WrappedInAngleBrackets: angleWrapped,
                    DisplayText: displayText.Length > 0 ? displayText : target.FileName,
                    RawUrl: rawUrl,
                    WasLibraryRelative: wasLibraryRelative,
                    Target: target));
            }

            i = closeParen + 1;
        }
    }

    private static int FindClosingBracket(string line, int start)
    {
        int depth = 0;
        for (int i = start; i < line.Length; i++)
        {
            if (line[i] == '\\' && i + 1 < line.Length)
            {
                i++;
                continue;
            }
            if (line[i] == '[')
            {
                depth++;
            }
            else if (line[i] == ']')
            {
                if (depth == 0)
                {
                    return i;
                }
                depth--;
            }
        }
        return -1;
    }

    private static bool TryReadDestination(
        string line,
        int afterOpenParen,
        out int destStart,
        out int destLength,
        out int closeParen,
        out bool angleWrapped,
        out string rawUrl)
    {
        destStart = afterOpenParen;
        destLength = 0;
        closeParen = -1;
        angleWrapped = false;
        rawUrl = string.Empty;

        int pos = afterOpenParen;
        while (pos < line.Length && line[pos] == ' ')
        {
            pos++;
        }
        if (pos >= line.Length)
        {
            return false;
        }

        if (line[pos] == '<')
        {
            angleWrapped = true;
            int urlStart = pos + 1;
            int gt = -1;
            for (int k = urlStart; k < line.Length; k++)
            {
                if (line[k] == '\\' && k + 1 < line.Length)
                {
                    k++;
                    continue;
                }
                if (line[k] == '>')
                {
                    gt = k;
                    break;
                }
            }
            if (gt < 0)
            {
                return false;
            }

            int paren = line.IndexOf(')', gt + 1);
            if (paren < 0)
            {
                return false;
            }

            destStart = pos;
            destLength = gt - pos + 1;
            closeParen = paren;
            rawUrl = line.Substring(urlStart, gt - urlStart).Trim();
            return rawUrl.Length > 0;
        }

        int parenDepth = 0;
        int end = pos;
        int urlEnd = -1;
        while (end < line.Length)
        {
            char c = line[end];
            if (c == '\\' && end + 1 < line.Length)
            {
                end += 2;
                continue;
            }
            if (c == '(')
            {
                parenDepth++;
            }
            else if (c == ')')
            {
                if (parenDepth == 0)
                {
                    closeParen = end;
                    if (urlEnd < 0)
                    {
                        urlEnd = end;
                    }
                    break;
                }
                parenDepth--;
            }
            else if (char.IsWhiteSpace(c) && parenDepth == 0 && urlEnd < 0)
            {
                // Optional Markdown link title after whitespace (e.g. url "title").
                int nextNonSpace = end;
                while (nextNonSpace < line.Length && char.IsWhiteSpace(line[nextNonSpace]))
                {
                    nextNonSpace++;
                }
                if (nextNonSpace < line.Length && line[nextNonSpace] is '"' or '\'' or ')')
                {
                    urlEnd = end;
                }
            }
            end++;
        }

        if (closeParen < 0 || urlEnd <= pos)
        {
            return false;
        }

        destStart = pos;
        destLength = urlEnd - pos;
        rawUrl = line.Substring(pos, urlEnd - pos).Trim();
        return rawUrl.Length > 0;
    }

    private readonly record struct LineSlice(int Start, int Length);

    private static List<LineSlice> SplitLinesWithOffsets(string text)
    {
        var list = new List<LineSlice>();
        int pos = 0;
        while (pos <= text.Length)
        {
            int end = pos;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
            {
                end++;
            }

            list.Add(new LineSlice(pos, end - pos));
            if (end >= text.Length)
            {
                break;
            }

            pos = end + 1;
            if (text[end] == '\r' && pos < text.Length && text[pos] == '\n')
            {
                pos++;
            }
        }
        return list;
    }

    private static int FindLineIndex(List<LineSlice> lines, int offset)
    {
        int low = 0;
        int high = lines.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            var slice = lines[mid];
            if (offset < slice.Start)
            {
                high = mid - 1;
            }
            else if (offset > slice.Start + slice.Length)
            {
                low = mid + 1;
            }
            else
            {
                return mid;
            }
        }
        return Math.Clamp(low, 0, Math.Max(0, lines.Count - 1));
    }

    private static (string Title, string Snippet) ExtractContext(
        string text,
        List<LineSlice> lines,
        int linkLineIndex,
        ParsedLinkSpan span)
    {
        string RawLine(int idx)
        {
            var s = lines[idx];
            return text.Substring(s.Start, s.Length);
        }

        // Gather contiguous non-empty lines belonging to the same paragraph/blockquote block as the link.
        int blockStart = linkLineIndex;
        while (blockStart > 0)
        {
            string prev = RawLine(blockStart - 1);
            if (IsBlankOrFenceOrRule(prev))
            {
                break;
            }
            blockStart--;
            if (HeadingPrefixRegex.IsMatch(prev))
            {
                break;
            }
        }

        int blockEnd = linkLineIndex;
        while (blockEnd + 1 < lines.Count)
        {
            string next = RawLine(blockEnd + 1);
            if (IsBlankOrFenceOrRule(next) || HeadingPrefixRegex.IsMatch(next))
            {
                break;
            }
            blockEnd++;
            if (blockEnd - blockStart >= 8)
            {
                break;
            }
        }

        var contextLines = new List<string>();
        bool firstLineLooksLikeTitle = false;

        for (int i = blockStart; i <= blockEnd; i++)
        {
            string raw = RawLine(i);
            if (i == linkLineIndex)
            {
                // If the line only contains the courseware link (plus optional markers), omit it so
                // preceding knowledge points stand out; otherwise keep surrounding sentence intact.
                int relStart = Math.Clamp(span.StartOffset - lines[i].Start, 0, raw.Length);
                int relLen = Math.Clamp(span.Length, 0, raw.Length - relStart);
                string withoutLink = CleanLineForPreview(raw.Remove(relStart, relLen));
                if (withoutLink.Length == 0)
                {
                    continue;
                }
            }

            string cleaned = CleanLineForPreview(raw);
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (contextLines.Count == 0 && LooksLikeTitleLine(RawLine(i)))
            {
                firstLineLooksLikeTitle = true;
            }
            contextLines.Add(cleaned);
        }

        // If the link stood alone on its own paragraph, look up slightly for the nearest heading or prior paragraph line.
        string? nearestHeading = FindNearestPrecedingHeading(text, lines, linkLineIndex);

        string title = string.Empty;
        string snippet = string.Empty;

        if (contextLines.Count > 0)
        {
            if (firstLineLooksLikeTitle)
            {
                title = Truncate(contextLines[0], 56);
                if (contextLines.Count > 1)
                {
                    snippet = Truncate(string.Join(" · ", contextLines.Skip(1).Take(3)), 135);
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(nearestHeading))
                {
                    title = Truncate(nearestHeading, 56);
                }
                snippet = Truncate(string.Join(" · ", contextLines.Take(3)), 135);
            }
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(nearestHeading))
            {
                title = Truncate(nearestHeading, 56);
            }

            // Look for an immediately preceding short paragraph (within 2 blank lines).
            int prevIdx = blockStart - 1;
            int blankGap = 0;
            while (prevIdx >= 0 && IsBlankOrFenceOrRule(RawLine(prevIdx)))
            {
                blankGap++;
                prevIdx--;
                if (blankGap > 2)
                {
                    prevIdx = -1;
                    break;
                }
            }
            if (prevIdx >= 0 && !HeadingPrefixRegex.IsMatch(RawLine(prevIdx)))
            {
                string prevClean = CleanLineForPreview(RawLine(prevIdx));
                if (prevClean.Length > 0)
                {
                    snippet = Truncate(prevClean, 135);
                }
            }
        }

        if (title.Length == 0 && snippet.Length == 0)
        {
            snippet = Truncate(span.DisplayText, 135);
        }

        return (title, snippet);
    }

    private static string? FindNearestPrecedingHeading(string text, List<LineSlice> lines, int fromLineIndex)
    {
        for (int i = fromLineIndex; i >= 0; i--)
        {
            var slice = lines[i];
            string raw = text.Substring(slice.Start, slice.Length);
            var match = HeadingPrefixRegex.Match(raw);
            if (match.Success)
            {
                string heading = CleanLineForPreview(match.Groups[2].Value);
                if (heading.Length > 0)
                {
                    return heading;
                }
            }
        }
        return null;
    }

    private static bool IsBlankOrFenceOrRule(string rawLine)
    {
        string trimmed = rawLine.Trim();
        if (trimmed.Length == 0 || trimmed == ">")
        {
            return true;
        }
        if (trimmed.StartsWith("```", StringComparison.Ordinal) ||
            trimmed.StartsWith("~~~", StringComparison.Ordinal) ||
            trimmed.StartsWith(":::", StringComparison.Ordinal) ||
            trimmed is "---" or "***" or "___")
        {
            return true;
        }
        return false;
    }

    private static bool LooksLikeTitleLine(string rawLine)
    {
        string stripped = rawLine.Trim();
        while (stripped.StartsWith('>'))
        {
            stripped = stripped[1..].TrimStart();
        }
        if (stripped.StartsWith('#'))
        {
            return true;
        }
        if ((stripped.StartsWith("**", StringComparison.Ordinal) && stripped.EndsWith("**", StringComparison.Ordinal) && stripped.Length > 4) ||
            (stripped.StartsWith("__", StringComparison.Ordinal) && stripped.EndsWith("__", StringComparison.Ordinal) && stripped.Length > 4))
        {
            return true;
        }
        return false;
    }

    private static string CleanLineForPreview(string rawLine)
    {
        string text = rawLine.Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        text = LeadingBlockMarkerRegex.Replace(text, "");
        text = LeadingBlockMarkerRegex.Replace(text, "");
        text = InlineMarkdownLinkRegex.Replace(text, "$1");
        text = text.Replace("**", "")
            .Replace("__", "")
            .Replace("~~", "")
            .Replace("==", "")
            .Replace("`", "");
        text = text.Trim().Trim('(', ')', '（', '）', '·', '-', ':', '：').Trim();
        return text;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..(maxLength - 1)].TrimEnd() + "…";

    private static string FormatFolderLabel(string libraryRoot, string folder) =>
        NoteLibrary.SamePath(folder, libraryRoot)
            ? Loc.Get("Str_Library_Unfiled")
            : NoteLibrary.IsAtOrBelow(folder, libraryRoot)
                ? Path.GetRelativePath(libraryRoot, folder).Replace(Path.DirectorySeparatorChar, '/')
                : folder;

    private static string ReverseRelocation(IReadOnlyList<PathRelocation> relocations, string currentPath)
    {
        foreach (var change in relocations)
        {
            if (NoteLibrary.SamePath(currentPath, change.NewPath))
            {
                return NormalizeSafe(change.OldPath);
            }

            string newPrefix = Path.TrimEndingDirectorySeparator(NormalizeSafe(change.NewPath)) + Path.DirectorySeparatorChar;
            if (currentPath.StartsWith(newPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeSafe(Path.Combine(change.OldPath, currentPath[newPrefix.Length..]));
            }
        }

        return currentPath;
    }

    private static string EscapeLabel(string label) =>
        label.Replace("[", @"\[").Replace("]", @"\]");

    private static string UnescapeLabel(string raw) =>
        raw.Replace(@"\[", "[").Replace(@"\]", "]").Replace(@"\\", @"\");

    private static string FormatDestination(string destination)
    {
        bool needsAngles = destination.Any(c => char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>');
        return needsAngles ? $"<{destination}>" : destination;
    }

    private static string SafeUnescape(string value)
    {
        if (!value.Contains('%'))
        {
            return value;
        }
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    private static string NormalizeSafe(string path)
    {
        try
        {
            return NoteLibrary.NormalizePath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }

    private static bool TryOpeningFence(ReadOnlySpan<char> trimmed, out char fenceChar, out int fenceLength)
    {
        fenceChar = '\0';
        fenceLength = 0;
        if (trimmed.Length < 3 || trimmed[0] is not ('`' or '~'))
        {
            return false;
        }

        char ch = trimmed[0];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == ch)
        {
            count++;
        }
        if (count < 3)
        {
            return false;
        }
        if (ch == '`' && trimmed[count..].IndexOf('`') >= 0)
        {
            return false;
        }

        fenceChar = ch;
        fenceLength = count;
        return true;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> trimmed, char fenceChar, int fenceLength)
    {
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
        {
            count++;
        }
        return count >= fenceLength && trimmed[count..].Trim().IsEmpty;
    }
}

internal sealed class CoursewareLinkIndex
{
    private readonly record struct FileStamp(DateTime LastWriteTimeUtc, long Length);
    private sealed record CachedEntry(FileStamp Stamp, IReadOnlyList<CoursewareReference> References);

    private readonly object _gate = new();
    private readonly Dictionary<string, CachedEntry> _diskCache = new(StringComparer.OrdinalIgnoreCase);

    public void InvalidateAll()
    {
        lock (_gate)
        {
            _diskCache.Clear();
        }
    }

    public void InvalidatePaths(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            foreach (string path in paths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    _diskCache.Remove(NormalizeKey(path));
                }
            }
        }
    }

    public Task<DocumentLinkedNotesSnapshot> QueryDocumentLinksAsync(
        NoteLibrary library,
        string documentPath,
        int currentPage,
        IReadOnlyDictionary<string, string> openNotes,
        CancellationToken token)
    {
        return Task.Run(() => QueryDocumentLinks(library, documentPath, currentPage, openNotes, token), token);
    }

    private DocumentLinkedNotesSnapshot QueryDocumentLinks(
        NoteLibrary library,
        string documentPath,
        int currentPage,
        IReadOnlyDictionary<string, string> openNotes,
        CancellationToken token)
    {
        string normalizedDoc = NormalizeKey(documentPath);
        var currentPageNotes = new List<CoursewareReference>();
        var otherPageNotes = new List<CoursewareReference>();
        var documentLevelNotes = new List<CoursewareReference>();
        var seenDiskKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string notePath in CoursewareLinkParser.EnumerateLibraryMarkdownFiles(library))
        {
            token.ThrowIfCancellationRequested();
            string key = NormalizeKey(notePath);
            seenDiskKeys.Add(key);

            IReadOnlyList<CoursewareReference> refs;
            if (openNotes.TryGetValue(notePath, out string? openText))
            {
                refs = CoursewareLinkParser.ExtractReferences(notePath, openText, library.Root);
            }
            else
            {
                refs = ReadOrGetCached(notePath, key, library.Root);
            }

            foreach (var item in refs)
            {
                if (!NoteLibrary.SamePath(item.TargetDocumentPath, normalizedDoc))
                {
                    continue;
                }

                if (item.PageNumber is { } page)
                {
                    if (page == currentPage)
                    {
                        currentPageNotes.Add(item);
                    }
                    else
                    {
                        otherPageNotes.Add(item);
                    }
                }
                else
                {
                    documentLevelNotes.Add(item);
                }
            }
        }

        // Prune deleted files from cache.
        lock (_gate)
        {
            if (_diskCache.Count > seenDiskKeys.Count + 64)
            {
                var stale = _diskCache.Keys.Where(k => !seenDiskKeys.Contains(k)).ToArray();
                foreach (string k in stale)
                {
                    _diskCache.Remove(k);
                }
            }
        }

        currentPageNotes.Sort((a, b) =>
        {
            int cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.NoteName, b.NoteName);
            return cmp != 0 ? cmp : a.LineNumber.CompareTo(b.LineNumber);
        });

        otherPageNotes.Sort((a, b) =>
        {
            int cmp = (a.PageNumber ?? 0).CompareTo(b.PageNumber ?? 0);
            if (cmp != 0) return cmp;
            cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.NoteName, b.NoteName);
            return cmp != 0 ? cmp : a.LineNumber.CompareTo(b.LineNumber);
        });

        documentLevelNotes.Sort((a, b) =>
        {
            int cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.NoteName, b.NoteName);
            return cmp != 0 ? cmp : a.LineNumber.CompareTo(b.LineNumber);
        });

        return new DocumentLinkedNotesSnapshot(
            normalizedDoc,
            currentPage,
            currentPageNotes,
            otherPageNotes,
            documentLevelNotes);
    }

    private IReadOnlyList<CoursewareReference> ReadOrGetCached(string notePath, string key, string libraryRoot)
    {
        FileStamp stamp;
        try
        {
            var info = new FileInfo(notePath);
            if (!info.Exists)
            {
                return [];
            }
            stamp = new FileStamp(info.LastWriteTimeUtc, info.Length);
        }
        catch (Exception error) when (DocumentTextCache.IsReadError(error))
        {
            return [];
        }

        lock (_gate)
        {
            if (_diskCache.TryGetValue(key, out var cached) && cached.Stamp == stamp)
            {
                return cached.References;
            }
        }

        IReadOnlyList<CoursewareReference> extracted;
        try
        {
            string text = NoteFiles.Read(notePath).Text;
            extracted = CoursewareLinkParser.ExtractReferences(notePath, text, libraryRoot);
        }
        catch (Exception error) when (DocumentTextCache.IsReadError(error) || error is DecoderFallbackException)
        {
            return [];
        }

        lock (_gate)
        {
            _diskCache[key] = new CachedEntry(stamp, extracted);
        }

        return extracted;
    }

    private static string NormalizeKey(string path)
    {
        try
        {
            return NoteLibrary.NormalizePath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }
}
