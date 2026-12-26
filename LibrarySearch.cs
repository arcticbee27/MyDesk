using System.IO;

namespace MyDesk;

internal enum LibrarySearchScope { Global, Folder }

internal sealed record LibrarySearchHit(LibraryEntry Entry, string Location, string Match, string Snippet, int? Page = null,
    int? TextOffset = null);

internal sealed record LibrarySearchUpdate(IReadOnlyList<LibrarySearchHit> Results, string Status);

internal static class LibrarySearch
{
    private const StringComparison MatchComparison = StringComparison.OrdinalIgnoreCase;

    internal static async Task<LibrarySearchUpdate> FindAsync(NoteLibrary library, DocumentTextCache cache,
        IReadOnlyDictionary<string, string> openNotes, string query, IProgress<LibrarySearchUpdate> progress,
        CancellationToken token, string? currentFolder = null)
    {
        var names = new List<LibrarySearchHit>();
        var contents = new List<LibrarySearchHit>();
        var unprepared = new List<(LibraryEntry Entry, string Location)>();
        var folders = new Queue<string>();
        folders.Enqueue(currentFolder ?? library.Root);
        int skipped = 0;

        while (folders.TryDequeue(out string? folder))
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<LibraryEntry> entries;
            try { entries = currentFolder is null ? library.ReadSearchFolder(folder) : library.ReadFolder(folder); }
            catch (Exception error) when (DocumentTextCache.IsReadError(error))
            {
                skipped++;
                continue;
            }

            bool isGlobalRoot = currentFolder is null && NoteLibrary.SamePath(folder, library.Root);
            string folderLocation = isGlobalRoot ? Loc.Get("Str_Library_Subjects") : FolderLabel(library, folder);
            string pageLocation = FolderLabel(library, folder);
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                string location = entry.IsPage ? pageLocation : folderLocation;
                if (entry.Name.Contains(query, MatchComparison))
                    names.Add(new(entry, location, entry.IsPage
                        ? Loc.Get("Str_Search_MatchFileName")
                        : Loc.Get("Str_Search_MatchFolderName"), ""));

                if (!entry.IsPage)
                {
                    folders.Enqueue(entry.Path);
                    continue;
                }

                try
                {
                    if (NoteFiles.IsEditable(entry.Path))
                    {
                        string text = openNotes.TryGetValue(entry.Path, out var open) ? open : NoteFiles.Read(entry.Path).Text;
                        FindLines(entry, location, text, query, contents, token);
                    }
                    else if (cache.ReadPreparedPages(entry.Path) is { } pages)
                    {
                        FindPages(entry, location, pages, query, contents, token);
                    }
                    else
                    {
                        unprepared.Add((entry, location));
                    }
                }
                catch (Exception error) when (DocumentTextCache.IsReadError(error) || error is System.Text.DecoderFallbackException)
                {
                    skipped++;
                }
            }
        }

        if (unprepared.Count != 0)
        {
            progress.Report(new([.. names, .. contents], Loc.Format("Str_Search_SearchingUnpreparedFormat", unprepared.Count)));
            for (int index = 0; index < unprepared.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var (entry, location) = unprepared[index];
                int before = contents.Count;
                try
                {
                    var pages = await cache.PrepareAsync(entry.Path).WaitAsync(token).ConfigureAwait(false);
                    FindPages(entry, location, pages, query, contents, token);
                }
                catch (Exception error) when (DocumentTextCache.IsReadError(error)) { skipped++; }

                if (contents.Count != before || (index + 1) % 8 == 0)
                    progress.Report(new([.. names, .. contents], Loc.Format("Str_Search_SearchingLegacyFormat", index + 1, unprepared.Count)));
            }
        }

        return Complete([.. names, .. contents], skipped);
    }

    internal static LibrarySearchUpdate FindNote(NoteLibrary library, string path, string text, string query, CancellationToken token)
    {
        var entry = new LibraryEntry(Path.GetFileName(path), path, LibraryEntryKind.Page);
        string folder = Path.GetDirectoryName(path)!;
        var contents = new List<LibrarySearchHit>();
        FindLines(entry, FolderLabel(library, folder), text, query, contents, token, allMatches: true);
        return Complete(contents);
    }

    internal static string FolderLabel(NoteLibrary library, string folder) =>
        NoteLibrary.SamePath(folder, library.Root) ? Loc.Get("Str_Library_Unfiled") :
        library.ContainsPath(folder) ? Path.GetRelativePath(library.Root, folder).Replace(Path.DirectorySeparatorChar, '/') :
        folder;

    private static LibrarySearchUpdate Complete(IReadOnlyList<LibrarySearchHit> results, int skipped = 0)
    {
        string status = results.Count == 0
            ? Loc.Get("Str_Search_NoResults")
            : Loc.Plural("Str_Search_FoundCountOne", "Str_Search_FoundCountMany", results.Count);
        if (skipped != 0)
            status += Loc.Plural("Str_Search_SkippedOne", "Str_Search_SkippedMany", skipped);
        return new(results, status);
    }

    private static void FindLines(LibraryEntry entry, string location, string text, string query,
        List<LibrarySearchHit> results, CancellationToken token, bool allMatches = false)
    {
        if (query.Length == 0)
            return;

        for (int start = 0, lineNumber = 1; start < text.Length; lineNumber++)
        {
            token.ThrowIfCancellationRequested();
            int end = text.IndexOf('\n', start);
            if (end < 0)
                end = text.Length;
            var line = text.AsSpan(start, end - start);
            int cursor = 0;
            while (cursor <= line.Length - query.Length)
            {
                token.ThrowIfCancellationRequested();
                int relative = line[cursor..].IndexOf(query.AsSpan(), MatchComparison);
                if (relative < 0)
                    break;
                int index = cursor + relative;
                results.Add(new(entry, location, Loc.Format("Str_Courseware_LineLabelFormat", lineNumber), Snippet(line, index, query.Length), TextOffset: start + index));
                if (!allMatches)
                    break;
                cursor = index + query.Length;
            }
            if (end == text.Length)
                break;
            start = end + 1;
        }
    }

    private static void FindPages(LibraryEntry entry, string location, string[] pages, string query,
        List<LibrarySearchHit> results, CancellationToken token)
    {
        for (int page = 0; page < pages.Length; page++)
        {
            token.ThrowIfCancellationRequested();
            int index = pages[page].IndexOf(query, MatchComparison);
            if (index >= 0)
                results.Add(new(entry, location, Loc.Format("Str_Courseware_PageBadgeFormat", page + 1), Snippet(pages[page], index, query.Length), Page: page + 1));
        }
    }

    private static string Snippet(ReadOnlySpan<char> text, int index, int length)
    {
        int start = Math.Max(0, index - 28);
        int end = Math.Min(text.Length, index + length + 48);
        string excerpt = text[start..end].ToString().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        return (start == 0 ? "" : "…") + excerpt + (end == text.Length ? "" : "…");
    }
}
