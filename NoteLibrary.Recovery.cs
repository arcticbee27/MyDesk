using System.IO;
using System.Text.Json;

namespace MyDesk;

internal sealed partial class NoteLibrary
{
    public string RecentPath => Path.Combine(Root, RecoveryFolder);
    private sealed record RecoveryItem(string RelativePath, bool IsPage);
    private sealed record RecoveryBatch(DateTimeOffset DeletedAt, RecoveryItem[] Items);

    public bool IsRecentPath(string? path) =>
        path is not null && SamePath(path, RecentPath);

    private static string MetadataPath(string batch) => batch + ".json";

    private static void WriteMetadata(string batch, RecoveryBatch data)
    {
        string temporary = MetadataPath(batch) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(output, data);
            }
            File.Move(temporary, MetadataPath(batch));
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private RecoveryBatch ReadMetadata(string batch, DateTimeOffset now)
    {
        string metadata = MetadataPath(batch);
        if (File.Exists(metadata))
        {
            EnsureInside(metadata, allowRoot: false);
            using var input = File.OpenRead(metadata);
            var stored = JsonSerializer.Deserialize<RecoveryBatch>(input);
            return stored is { Items: not null } && stored.DeletedAt != default
                ? stored : throw new IOException(Loc.Get("Str_Library_ErrReadRecovery"));
        }

        // Old versions created fresh wrapper directories around paths moved from the library.
        DateTime created = Directory.GetCreationTimeUtc(batch);
        var items = new List<RecoveryItem>();
        ReadLegacyItems(batch, batch, created, items);
        var migrated = new RecoveryBatch(now, items.ToArray());
        WriteMetadata(batch, migrated);
        return migrated;
    }

    private void ReadLegacyItems(string batch, string directory, DateTime batchCreated, List<RecoveryItem> items)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*", Entries).Where(NoteFiles.IsSupported))
        {
            items.Add(new(Path.GetRelativePath(batch, file), true));
        }

        foreach (string child in Directory.EnumerateDirectories(directory, "*", Entries))
        {
            if (IsReservedDirectory(Path.GetFileName(child)))
            {
                continue;
            }

            string relative = Path.GetRelativePath(batch, child);
            string original = OriginalPath(relative);
            var created = Directory.GetCreationTimeUtc(child);
            bool wrapper = Directory.Exists(original) &&
                created >= batchCreated && created - batchCreated < TimeSpan.FromSeconds(1);
            if (wrapper)
            {
                ReadLegacyItems(batch, child, batchCreated, items);
            }
            else
            {
                items.Add(new(relative, false));
            }
        }
    }

    internal event Action<IReadOnlyList<string>>? EntriesPurged;

    public IReadOnlyList<LibraryEntry> ReadRecent(DateTimeOffset? time = null)
    {
        if (!Directory.Exists(RecentPath))
        {
            return [];
        }

        EnsureInside(RecentPath, allowRoot: false);
        DateTimeOffset now = time ?? DateTimeOffset.UtcNow;
        var entries = new List<LibraryEntry>();
        var expiredOriginals = new List<string>();
        foreach (string batch in Directory.EnumerateDirectories(RecentPath, "*", Entries))
        {
            if (!Guid.TryParseExact(Path.GetFileName(batch), "N", out _))
            {
                continue;
            }

            try
            {
                var metadata = ReadMetadata(batch, now);
                var items = ReadRecoveryEntries(batch, metadata);
                if (metadata.DeletedAt <= now.AddDays(-30))
                {
                    foreach (var entry in items)
                    {
                        try
                        {
                            string original = RecoveryLocation(entry).Original;
                            DeleteRecoveryItem(entry);
                            expiredOriginals.Add(original);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            entries.Add(entry);
                        }
                    }
                }
                else
                {
                    entries.AddRange(items);
                }

                CleanupRecoveryBatch(batch);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // Leave inaccessible or invalid archives in place.
            }
        }

        if (expiredOriginals.Count > 0)
        {
            EntriesPurged?.Invoke(expiredOriginals);
        }

        return entries.OrderByDescending(entry => entry.DeletedAt)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private LibraryEntry[] ReadRecoveryEntries(string batch, RecoveryBatch metadata)
    {
        var entries = new List<LibraryEntry>();
        foreach (var item in metadata.Items)
        {
            string original = OriginalPath(item.RelativePath);
            string backup = Path.Combine(batch, item.RelativePath);
            if (item.IsPage ? !File.Exists(backup) : !Directory.Exists(backup))
            {
                continue;
            }

            EnsureInside(backup, allowRoot: false);
            string folder = Path.GetDirectoryName(original)!;
            string subjectsLabel = Loc.Get("Str_Library_Subjects");
            string unfiledLabel = Loc.Get("Str_Library_Unfiled");
            string location = SamePath(folder, Root) ? (item.IsPage ? $"{subjectsLabel} > {unfiledLabel}" : subjectsLabel)
                : $"{subjectsLabel} > " + Path.GetRelativePath(Root, folder).Replace(Path.DirectorySeparatorChar.ToString(), " > ");
            entries.Add(new(Path.GetFileName(original), backup, item.IsPage ? LibraryEntryKind.Page : LibraryEntryKind.Folder,
                location, metadata.DeletedAt, ReadLastWriteTime(backup, item.IsPage)));
        }

        return entries.ToArray();
    }

    private string OriginalPath(string relative)
    {
        string original = Path.GetFullPath(Path.Combine(Root, relative));
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        if (Path.IsPathRooted(relative) || !ContainsPath(original) || SamePath(original, Root) ||
            parts.Any(part => part is "" or "." or ".." || IsReservedDirectory(part)))
        {
            throw new IOException(Loc.Get("Str_Library_ErrInvalidRecoveryPath"));
        }
        return original;
    }

    private (string Batch, string Original) RecoveryLocation(LibraryEntry entry)
    {
        EnsureInside(entry.Path, allowRoot: false);
        if (!entry.IsRecovered || !IsAtOrBelow(entry.Path, RecentPath) || SamePath(entry.Path, RecentPath))
        {
            throw new IOException(Loc.Get("Str_Library_ErrSelectRecentItem"));
        }

        string relative = Path.GetRelativePath(RecentPath, entry.Path);
        int separator = relative.IndexOf(Path.DirectorySeparatorChar);
        if (separator <= 0 || !Guid.TryParseExact(relative[..separator], "N", out _))
        {
            throw new IOException(Loc.Get("Str_Library_ErrInvalidRecoveryPath"));
        }

        return (Path.Combine(RecentPath, relative[..separator]), OriginalPath(relative[(separator + 1)..]));
    }

    public void RestoreRecent(IReadOnlyList<LibraryEntry> selection)
    {
        var located = selection.Select(entry => (Entry: entry, Location: RecoveryLocation(entry))).ToArray();
        var transfers = located.Select(item => new Transfer(item.Entry.Path, item.Location.Original, item.Entry.IsPage))
            .OrderBy(item => item.Target.Length).ToArray();
        var created = new List<string>();
        try
        {
            ApplyTransfers(transfers, copyAssets: false, prepareDestination: parent => CreateRestoreParent(parent, created));
        }
        catch
        {
            foreach (string folder in created.AsEnumerable().Reverse())
            {
                try { Directory.Delete(folder); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }

        foreach (var item in located)
        {
            PruneBackupFolders(Path.GetDirectoryName(item.Entry.Path)!, item.Location.Batch);
            CleanupRecoveryBatch(item.Location.Batch);
        }
    }

    private void CreateRestoreParent(string folder, List<string> created)
    {
        if (Directory.Exists(folder))
        {
            EnsureInside(folder);
            return;
        }

        string parent = Path.GetDirectoryName(folder)!;
        CreateRestoreParent(parent, created);
        Directory.CreateDirectory(folder);
        EnsureInside(folder);
        created.Add(folder);
    }

    public void DeleteRecentPermanently(IReadOnlyList<LibraryEntry> entries)
    {
        var originals = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            originals.Add(RecoveryLocation(entry).Original);
        }
        var purged = new List<string>(entries.Count);
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                DeleteRecoveryItem(entries[i]);
                purged.Add(originals[i]);
            }
        }
        finally
        {
            if (purged.Count > 0)
            {
                EntriesPurged?.Invoke(purged);
            }
        }
    }

    private void DeleteRecoveryItem(LibraryEntry entry)
    {
        var location = RecoveryLocation(entry);
        if (entry.IsPage)
        {
            DeleteArchiveFile(entry.Path);
            DocumentTextCache.RemoveForDocument(entry.Path);
        }
        else
        {
            // The archive path and every ancestor were checked before removing this saved folder.
            DeleteArchiveDirectory(entry.Path);
        }

        PruneBackupFolders(Path.GetDirectoryName(entry.Path)!, location.Batch);
        CleanupRecoveryBatch(location.Batch);
    }

    private static void DeleteArchiveFile(string file)
    {
        var attributes = File.GetAttributes(file);
        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
            File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        File.Delete(file);
    }

    private static void DeleteArchiveDirectory(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            DeleteArchiveFile(file);
        }
        foreach (string child in Directory.EnumerateDirectories(directory))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                Directory.Delete(child);
            else
                DeleteArchiveDirectory(child);
        }
        Directory.Delete(directory);
    }

    private static void CleanupRecoveryBatch(string batch)
    {
        try
        {
            if (Directory.Exists(batch) && Directory.EnumerateFileSystemEntries(batch)
                .All(path => SamePath(path, MetadataPath(batch))))
            {
                File.Delete(MetadataPath(batch));
                Directory.Delete(batch);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public IReadOnlyList<string> ImportPages(IReadOnlyList<string> paths, string destination)
    {
        EnsureInside(destination);
        if (IsAtOrBelow(destination, RecentPath))
        {
            throw new IOException(Loc.Get("Str_Library_ErrSelectLibraryFirst"));
        }

        var transfers = paths.Select(path =>
        {
            if (!NoteFiles.IsSupported(path))
                throw new IOException(Loc.Get("Str_Library_ErrUnsupportedImport"));
            return new Transfer(path, Path.Combine(destination, Path.GetFileName(path)), true);
        }).ToArray();
        VerifyTargets(transfers);
        var assets = new List<string>();
        var notes = new List<string>();
        try
        {
            foreach (var transfer in transfers)
            {
                CopyPageAssets(transfer.Source, transfer.Target, assets);
                string temporary = Path.Combine(destination, $".mydesk-import-{Guid.NewGuid():N}.tmp");
                try
                {
                    File.Copy(transfer.Source, temporary);
                    NoteFiles.NormalizeImportedAttributes(temporary);
                    File.Move(temporary, transfer.Target);
                    notes.Add(transfer.Target);
                }
                finally
                {
                    NoteFiles.TryDeleteFile(temporary);
                }
            }
        }
        catch
        {
            NoteFiles.RemoveCopiedAssets(notes);
            NoteFiles.RemoveCopiedAssets(assets);
            throw;
        }

        return notes;
    }
}
