using System.IO;

namespace MyDesk;

internal enum LibraryEntryKind
{
    Unfiled,
    RecentlyDeleted,
    Folder,
    Page
}

internal sealed record LibraryEntry(string Name, string Path, LibraryEntryKind Kind,
    string? OriginalLocation = null, DateTimeOffset? DeletedAt = null, DateTime? LastWriteTimeUtc = null,
    bool IsCut = false)
{
    public bool IsPage => Kind == LibraryEntryKind.Page;
    public bool IsUnfiled => Kind == LibraryEntryKind.Unfiled;
    public bool IsVirtual => IsUnfiled || Kind == LibraryEntryKind.RecentlyDeleted;
    public bool IsRecovered => OriginalLocation is not null;
    public bool CanOpen => !IsRecovered;
    public bool CanManage => !IsVirtual && !IsRecovered;
    public bool IsActivePage => IsPage && !IsRecovered;
    public bool IsActiveFolder => Kind == LibraryEntryKind.Folder && !IsRecovered;
    public string TypeLabel => NoteFiles.TypeLabel(Name);
    public DateTime? ModifiedAt => LastWriteTimeUtc?.ToLocalTime();
    public string ModifiedAtDisplay => ModifiedAt is { } dt ? Loc.Format("Str_Library_ModifiedAtFormat", dt) : "";
    public bool HasModifiedDate => LastWriteTimeUtc.HasValue;
}

internal sealed record PathRelocation(string OldPath, string NewPath)
{
    public static string? UpdatePath(IReadOnlyList<PathRelocation>? changes, string? path)
    {
        if (path is null || changes is null || changes.Count == 0)
        {
            return path;
        }

        foreach (var change in changes)
        {
            if (string.Equals(path, change.OldPath, StringComparison.OrdinalIgnoreCase))
            {
                return change.NewPath;
            }

            string prefix = Path.TrimEndingDirectorySeparator(change.OldPath) + Path.DirectorySeparatorChar;
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(change.NewPath, path[prefix.Length..]);
            }
        }

        return path;
    }
}

internal sealed partial class NoteLibrary(string root)
{
    private const string RecoveryFolder = ".MyDesk.Recovery";
    private static readonly EnumerationOptions Entries = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };

    public string Root { get; } = NormalizePath(root);

    internal static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    internal static bool SamePath(string left, string right)
    {
        try
        {
            return string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    public IReadOnlyList<LibraryEntry> ReadHome()
    {
        Directory.CreateDirectory(Root);
        var entries = ReadFolders(Root).Select(ToFolderEntry).ToList();
        if (Directory.EnumerateFiles(Root, "*", Entries).Any(NoteFiles.IsSupported))
        {
            entries.Add(new(Loc.Get("Str_Library_Unfiled"), Root, LibraryEntryKind.Unfiled));
        }

        entries.Add(new(Loc.Get("Str_Library_RecentlyDeleted"), RecentPath, LibraryEntryKind.RecentlyDeleted));
        return entries;
    }

    public IReadOnlyList<LibraryEntry> ReadFolder(string folder)
    {
        if (IsRecentPath(folder))
            return ReadRecent();

        EnsureInside(folder);
        if (SamePath(folder, Root))
        {
            return ReadPages(Root).ToArray();
        }

        return ReadFolders(folder).Select(ToFolderEntry).Concat(ReadPages(folder)).ToArray();
    }

    public IEnumerable<string> Folders()
    {
        var pending = new Stack<string>();
        pending.Push(Root);
        while (pending.TryPop(out string? folder))
        {
            yield return folder;
            foreach (string child in ReadFolders(folder).Reverse())
            {
                pending.Push(child);
            }
        }
    }

    internal LibraryEntry[] ReadSearchFolder(string folder)
    {
        EnsureInside(folder);
        return ReadFolders(folder).Select(ToFolderEntry).Concat(ReadPages(folder)).ToArray();
    }

    public bool ContainsPath(string path)
    {
        string relative = Path.GetRelativePath(Root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public void CreatePage(string folder, string name, string extension)
    {
        EnsureInside(folder);
        if (extension is not (".md" or ".txt"))
        {
            throw new IOException(Loc.Get("Str_Library_ErrSelectMdOrTxt"));
        }

        string path = Path.Combine(folder, PageName(name, extension));
        EnsureAvailable(path);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
    }

    public string CreateFolder(string parent, string name)
    {
        string normalizedParent = NormalizePath(parent);
        if (!ContainsPath(normalizedParent))
        {
            throw new IOException(Loc.Get("Str_Library_ErrInsideLibrary"));
        }

        if (!Directory.Exists(normalizedParent))
        {
            throw new DirectoryNotFoundException(Loc.Get("Str_Library_ErrParentNotFound"));
        }

        EnsureInside(normalizedParent);
        string path = Path.Combine(normalizedParent, ValidName(name));
        EnsureAvailable(path);
        Directory.CreateDirectory(path);
        return path;
    }

    public IReadOnlyList<PathRelocation>? Rename(LibraryEntry entry, string name)
    {
        string parent = Path.GetDirectoryName(entry.Path)!;
        string filename = entry.IsPage ? PageName(name, Path.GetExtension(entry.Path)) : ValidName(name);
        string target = Path.Combine(parent, filename);
        if (string.Equals(entry.Path, target, StringComparison.Ordinal))
        {
            return null;
        }

        RenamePath(entry.Path, target, entry.IsPage);
        return [new PathRelocation(entry.Path, target)];
    }

    public bool IsMoveDestination(IReadOnlyList<LibraryEntry> entries, string destination) =>
        !IsAtOrBelow(destination, RecentPath) &&
        entries.All(entry => !SamePath(Path.GetDirectoryName(entry.Path)!, destination) &&
            (entry.IsPage || !IsAtOrBelow(destination, entry.Path)));

    public IReadOnlyList<PathRelocation> MoveItems(IReadOnlyList<LibraryEntry> entries, string destination,
        Func<string, string?>? openNoteText = null)
    {
        ValidateEntries(entries);
        EnsureInside(destination);
        if (!IsMoveDestination(entries, destination))
        {
            throw new IOException(Loc.Get("Str_Library_ErrMoveDestination"));
        }

        var transfers = entries.Select(entry =>
            new Transfer(entry.Path, Path.Combine(destination, entry.Name), entry.IsPage)).ToArray();
        ApplyTransfers(transfers, copyAssets: true, openNoteText: openNoteText);
        return transfers.Select(item => new PathRelocation(item.Source, item.Target)).ToArray();
    }

    public void CopyItems(IReadOnlyList<LibraryEntry> entries, string destination,
        Func<string, string?>? openNoteText = null)
    {
        ValidateEntries(entries);
        EnsureInside(destination);
        if (IsAtOrBelow(destination, RecentPath))
        {
            throw new IOException(Loc.Get("Str_Library_ErrSelectLibraryFirst"));
        }

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<(LibraryEntry Entry, string Target)>(entries.Count);
        foreach (var entry in entries)
        {
            if (!entry.IsPage && IsAtOrBelow(destination, entry.Path))
            {
                throw new IOException(Loc.Get("Str_Library_ErrCopyIntoSelf"));
            }

            if (entry.IsPage ? !File.Exists(entry.Path) : !Directory.Exists(entry.Path))
            {
                throw new IOException(Loc.Format("Str_Library_ErrItemNotFoundFormat", entry.Name));
            }

            string target = UniqueCopyTarget(destination, entry.Name, entry.IsPage, reserved);
            reserved.Add(target);
            plan.Add((entry, target));
        }

        var createdFiles = new List<string>();
        var createdDirs = new List<string>();
        var copiedAssets = new List<string>();
        try
        {
            foreach (var (entry, target) in plan)
            {
                if (entry.IsPage)
                {
                    CopyPageAssets(entry.Path, target, copiedAssets);
                    if (openNoteText?.Invoke(entry.Path) is { } draft)
                    {
                        NoteFiles.CopyReferencedAssets(entry.Path, target, draft, copiedAssets);
                    }

                    string temporary = Path.Combine(destination, $".mydesk-copy-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        File.Copy(entry.Path, temporary);
                        NoteFiles.NormalizeImportedAttributes(temporary);
                        File.Move(temporary, target);
                        createdFiles.Add(target);
                    }
                    finally
                    {
                        NoteFiles.TryDeleteFile(temporary);
                    }
                }
                else
                {
                    CopyLibraryDirectory(entry.Path, target);
                    createdDirs.Add(target);
                }
            }
        }
        catch
        {
            NoteFiles.RemoveCopiedAssets(createdFiles);
            NoteFiles.RemoveCopiedAssets(copiedAssets);
            foreach (string dir in createdDirs)
            {
                try
                {
                    if (Directory.Exists(dir))
                    {
                        DeleteArchiveDirectory(dir);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    private static string UniqueCopyTarget(string destination, string name, bool isPage, HashSet<string> reserved)
    {
        string candidate = Path.Combine(destination, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate) && !reserved.Contains(candidate))
        {
            return candidate;
        }

        string stem = isPage ? Path.GetFileNameWithoutExtension(name) : name;
        string ext = isPage ? Path.GetExtension(name) : "";
        for (int index = 1; ; index++)
        {
            string suffix = index == 1
                ? Loc.Get("Str_Library_CopySuffix")
                : Loc.Format("Str_Library_CopySuffixIndexedFormat", index);
            string next = Path.Combine(destination, stem + suffix + ext);
            if (!File.Exists(next) && !Directory.Exists(next) && !reserved.Contains(next))
            {
                return next;
            }
        }
    }

    private static void CopyLibraryDirectory(string source, string target)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((source, target));
        while (pending.TryPop(out var folder))
        {
            Directory.CreateDirectory(folder.Target);
            foreach (string file in Directory.EnumerateFiles(folder.Source, "*", options))
            {
                string destFile = Path.Combine(folder.Target, Path.GetFileName(file));
                File.Copy(file, destFile);
                NoteFiles.NormalizeImportedAttributes(destFile);
            }
            foreach (string child in Directory.EnumerateDirectories(folder.Source, "*", options))
            {
                string childName = Path.GetFileName(child);
                if (!childName.Equals(DocumentTextCache.FolderName, StringComparison.OrdinalIgnoreCase) &&
                    !childName.Equals(RecoveryFolder, StringComparison.OrdinalIgnoreCase))
                {
                    pending.Push((child, Path.Combine(folder.Target, childName)));
                }
            }
        }
    }

    public void DeleteItems(IReadOnlyList<LibraryEntry> entries)
    {
        ValidateEntries(entries);
        Directory.CreateDirectory(RecentPath);
        EnsureInside(RecentPath, allowRoot: false);
        string backupFolder = Path.Combine(RecentPath, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupFolder);
        var metadata = new RecoveryBatch(DateTimeOffset.UtcNow, entries
            .Select(entry => new RecoveryItem(Path.GetRelativePath(Root, entry.Path), entry.IsPage)).ToArray());
        var transfers = entries.Zip(metadata.Items, (entry, item) => new Transfer(entry.Path,
            Path.Combine(backupFolder, item.RelativePath), entry.IsPage)).ToArray();
        try
        {
            WriteMetadata(backupFolder, metadata);
            foreach (var transfer in transfers)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(transfer.Target)!);
            }
            ApplyTransfers(transfers, copyAssets: false);
        }
        catch
        {
            PruneBackupParents(transfers, backupFolder);
            CleanupRecoveryBatch(backupFolder);
            throw;
        }
    }

    public void ExportItems(IReadOnlyList<LibraryEntry> entries, string destination)
    {
        ValidateEntries(entries);
        destination = Path.GetFullPath(destination);
        if (entries.Any(entry => !entry.IsPage && IsAtOrBelow(destination, entry.Path)))
        {
            throw new IOException(Loc.Get("Str_Library_ErrExportOutside"));
        }

        string stagingName = $".mydesk-export-{Guid.NewGuid():N}";
        string staging = Path.Combine(destination, stagingName);
        var transfers = entries.Select(entry => new Transfer(Path.Combine(staging, entry.Name),
            Path.Combine(destination, entry.Name), entry.IsPage)).ToArray();
        VerifyTargets(transfers);
        EnsureAvailable(staging);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var entry in entries)
            {
                string target = Path.Combine(staging, entry.Name);
                if (entry.IsPage)
                {
                    TransferPageWithAssets(entry.Path, target, File.Copy);
                }
                else
                {
                    CopyDirectory(entry.Path, target, stagingName);
                }
            }

            ApplyTransfers(transfers, copyAssets: true, insideLibrary: false);
        }
        finally
        {
            // This uniquely named folder is created in the explicitly chosen destination.
            try
            {
                if (Directory.Exists(staging))
                    DeleteArchiveDirectory(staging);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed record Transfer(string Source, string Target, bool IsPage)
    {
        public void Move() => MovePath(Source, Target, IsPage);
        public Transfer Reverse() => new(Target, Source, IsPage);
    }

    private static Transfer[] Reverse(Transfer[] transfers) =>
        transfers.Reverse().Select(item => item.Reverse()).ToArray();

    private void ValidateEntries(IReadOnlyList<LibraryEntry> entries)
    {
        if (entries.Count == 0 || entries.Any(entry => !entry.CanManage))
        {
            throw new IOException(Loc.Get("Str_Library_ErrSelectRealEntries"));
        }

        foreach (var entry in entries)
        {
            EnsureInside(entry.Path, allowRoot: false);
        }
    }

    private static void VerifyTargets(Transfer[] transfers)
    {
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var transfer in transfers)
        {
            if (!distinct.Add(transfer.Target))
            {
                throw new IOException(Loc.Format("Str_Library_ErrDuplicateNameFormat", Path.GetFileName(transfer.Target)));
            }
            EnsureAvailable(transfer.Target);
        }
    }

    private void ApplyTransfers(Transfer[] transfers, bool copyAssets, bool insideLibrary = true,
        Action<string>? prepareDestination = null, Func<string, string?>? openNoteText = null)
    {
        VerifyTargets(transfers);
        foreach (var transfer in transfers)
        {
            if (insideLibrary)
            {
                EnsureInside(transfer.Source, allowRoot: false);
                if (prepareDestination is null)
                    EnsureInside(Path.GetDirectoryName(transfer.Target)!);
            }
            if (transfer.IsPage ? !File.Exists(transfer.Source) : !Directory.Exists(transfer.Source))
            {
                throw new IOException(Loc.Format("Str_Library_ErrItemNotFoundFormat", Path.GetFileName(transfer.Source)));
            }
        }

        var copied = new List<string>();
        var moved = new List<Transfer>();
        try
        {
            foreach (var transfer in transfers)
            {
                prepareDestination?.Invoke(Path.GetDirectoryName(transfer.Target)!);
                if (copyAssets && transfer.IsPage)
                {
                    CopyPageAssets(transfer.Source, transfer.Target, copied);
                    if (openNoteText?.Invoke(transfer.Source) is { } draft)
                        NoteFiles.CopyReferencedAssets(transfer.Source, transfer.Target, draft, copied);
                }
                transfer.Move();
                moved.Add(transfer);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            try
            {
                foreach (var move in moved.AsEnumerable().Reverse())
                {
                    move.Reverse().Move();
                }
                NoteFiles.RemoveCopiedAssets(copied);
            }
            catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
            {
                throw new IOException(Loc.Format("Str_Library_ErrRollbackFailedFormat", error.Message, rollbackError.Message), rollbackError);
            }

            throw;
        }
    }

    private static void CopyDirectory(string source, string target, string stagingName)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((source, target));
        while (pending.TryPop(out var folder))
        {
            Directory.CreateDirectory(folder.Target);
            foreach (string file in Directory.EnumerateFiles(folder.Source, "*", options))
            {
                File.Copy(file, Path.Combine(folder.Target, Path.GetFileName(file)));
            }
            foreach (string child in Directory.EnumerateDirectories(folder.Source, "*", options))
            {
                string name = Path.GetFileName(child);
                if (!name.Equals(stagingName, StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals(DocumentTextCache.FolderName, StringComparison.OrdinalIgnoreCase))
                {
                    pending.Push((child, Path.Combine(folder.Target, name)));
                }
            }
        }
    }

    internal static bool IsAtOrBelow(string path, string parent) => SamePath(path, parent) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void MovePath(string source, string target, bool isPage)
    {
        if (isPage)
        {
            File.Move(source, target);
            DocumentTextCache.MoveWithDocument(source, target);
        }
        else
        {
            Directory.Move(source, target);
        }
    }

    private static void PruneBackupParents(Transfer[] transfers, string recovery)
    {
        foreach (var transfer in transfers)
        {
            string folder = Path.GetDirectoryName(transfer.Target)!;
            if (Directory.Exists(folder))
            {
                PruneBackupFolders(folder, recovery);
            }
        }
    }

    public void ExportPage(string source, string target)
    {
        EnsureInside(source, allowRoot: false);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(Loc.Get("Str_Library_ErrExportOtherLocation"));
        }
        if (!Path.GetExtension(source).Equals(Path.GetExtension(target), StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(Loc.Get("Str_Library_ErrKeepExtension"));
        }

        TransferPageWithAssets(source, target, CopyFileForExport);
    }

    private void RenamePath(string source, string target, bool file)
    {
        EnsureInside(source, allowRoot: false);
        string parent = Path.GetDirectoryName(target)!;
        EnsureInside(parent);
        Action<string, string> move = file ? File.Move : Directory.Move;
        if (!string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            EnsureAvailable(target);
            MovePath(source, target, file);
            return;
        }

        string temporary = Path.Combine(parent, $".mydesk-{Guid.NewGuid():N}.tmp");
        move(source, temporary);
        try
        {
            move(temporary, target);
        }
        catch
        {
            move(temporary, source);
            throw;
        }
    }

    private static void TransferPageWithAssets(string source, string target, Action<string, string> transfer)
    {
        var copied = new List<string>();
        try
        {
            CopyPageAssets(source, target, copied);
            transfer(source, target);
        }
        catch
        {
            NoteFiles.RemoveCopiedAssets(copied);
            throw;
        }
    }

    private static void CopyPageAssets(string source, string target, List<string> copied)
    {
        if (NoteFiles.IsEditable(source))
        {
            NoteFiles.CopyReferencedAssets(source, target, NoteFiles.Read(source).Text, copied);
        }
    }

    private static void CopyFileForExport(string source, string target)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".mydesk-{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, temporary);
            NoteFiles.ClearReadOnly(temporary);
            NoteFiles.ClearReadOnly(target);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            NoteFiles.TryDeleteFile(temporary);
        }
    }

    private static void PruneBackupFolders(string folder, string recovery)
    {
        // Each deletion owns a separate backup directory. Leave the shared recovery folder in place.
        for (string current = folder; !string.Equals(current, recovery, StringComparison.OrdinalIgnoreCase);
             current = Path.GetDirectoryName(current)!)
        {
            try
            {
                Directory.Delete(current);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private static LibraryEntry ToFolderEntry(string path) =>
        new(Path.GetFileName(path), path, LibraryEntryKind.Folder, LastWriteTimeUtc: ReadLastWriteTime(path, isPage: false));

    private static DateTime? ReadLastWriteTime(string path, bool isPage)
    {
        FileSystemInfo info = isPage ? new FileInfo(path) : new DirectoryInfo(path);
        return info.Exists ? info.LastWriteTimeUtc : null;
    }

    private static IEnumerable<string> ReadFolders(string directory) =>
        Directory.EnumerateDirectories(directory, "*", Entries)
            .Where(path => !IsReservedDirectory(Path.GetFileName(path)))
            .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase);

    private static IEnumerable<LibraryEntry> ReadPages(string directory) =>
        Directory.EnumerateFiles(directory, "*", Entries)
            .Where(NoteFiles.IsSupported)
            .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
            .Select(path => new LibraryEntry(Path.GetFileName(path), path, LibraryEntryKind.Page,
                LastWriteTimeUtc: ReadLastWriteTime(path, isPage: true)));

    private void EnsureInside(string path, bool allowRoot = true)
    {
        string fullPath = NormalizePath(path);
        if (!ContainsPath(fullPath) ||
            (!allowRoot && string.Equals(fullPath, Root, StringComparison.OrdinalIgnoreCase)))
        {
            throw new IOException(Loc.Get("Str_Library_ErrInsideLibrary"));
        }

        for (string current = fullPath; current.Length > Root.Length; current = Path.GetDirectoryName(current)!)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException(Loc.Get("Str_Library_ErrRealInsideLibrary"));
            }
        }
    }

    private static string PageName(string name, string extension)
    {
        name = name.Trim();
        if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^extension.Length];
        }

        return ValidName(name) + extension;
    }

    private static bool IsReservedDirectory(string name) =>
        name.Equals(NoteFiles.AssetFolder, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(DocumentTextCache.FolderName, StringComparison.OrdinalIgnoreCase) ||
        name.Equals(RecoveryFolder, StringComparison.OrdinalIgnoreCase);

    private static string ValidName(string name)
    {
        name = name.Trim();
        string stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            IsReservedDirectory(name) ||
            stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
             "123456789¹²³".Contains(stem[3])))
        {
            throw new IOException(Loc.Get("Str_Library_ErrInvalidFileName"));
        }

        return name;
    }

    private static void EnsureAvailable(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            throw new IOException(Loc.Format("Str_Library_ErrAlreadyExistsFormat", Path.GetFileName(path)));
        }
    }
}
