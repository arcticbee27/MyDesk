using System.IO;
using System.Security;

namespace MyDesk;

internal sealed record MigrationFileItem(string RelativePath, long Length);

internal sealed record LibraryMigrationPlan(
    string SourceRoot,
    string SelectedTarget,
    string ResolvedTarget,
    bool UsedAutoSubfolder,
    IReadOnlyList<string> RelativeDirectories,
    IReadOnlyList<MigrationFileItem> Files,
    long TotalBytes,
    long? TargetAvailableBytes);

internal sealed record LibraryMigrationProgress(
    string Stage,
    int ProcessedFiles,
    int TotalFiles,
    long ProcessedBytes,
    long TotalBytes,
    string CurrentItem)
{
    internal double Percent
    {
        get
        {
            if (TotalBytes > 0)
            {
                return Math.Clamp((double)ProcessedBytes / TotalBytes * 100.0, 0, 100);
            }

            if (TotalFiles > 0)
            {
                return Math.Clamp((double)ProcessedFiles / TotalFiles * 100.0, 0, 100);
            }

            return 100;
        }
    }
}

internal sealed record LibraryCleanupResult(int FailedCount, IReadOnlyList<string> FailedPaths);

internal sealed record LibraryCopyReceipt(
    IReadOnlyList<string> CopiedFiles,
    IReadOnlyList<string> CreatedDirectories,
    string? CreatedTargetRoot);

internal static class LibraryMigrator
{
    private const long MinimumHeadroomBytes = 16L * 1024 * 1024;
    private const int CopyBufferSize = 256 * 1024;

    private static readonly EnumerationOptions ScanOptions = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        IgnoreInaccessible = false
    };

    internal static LibraryMigrationPlan Prepare(
        string sourceRoot,
        string selectedTarget,
        CancellationToken cancellationToken = default)
    {
        string source = LibraryStorageSettings.NormalizeCheckedPath(sourceRoot);
        string selected = LibraryStorageSettings.NormalizeCheckedPath(selectedTarget);

        LibraryStorageSettings.EnsureDriveAvailable(selected);

        if (NoteLibrary.SamePath(selected, source))
        {
            throw new IOException("目标位置与当前笔记库位置相同，请选择其他文件夹。");
        }

        if (NoteLibrary.IsAtOrBelow(selected, source))
        {
            throw new IOException("不能将笔记库迁移到当前目录或其子目录中。");
        }

        if (File.Exists(selected))
        {
            throw new IOException($"所选位置不是文件夹：{selected}");
        }

        bool needsSubfolder = LibraryStorageSettings.IsDriveRoot(selected) ||
            IsProtectedExactFolder(selected) ||
            (Directory.Exists(selected) && LibraryStorageSettings.HasAnyEntries(selected));

        string resolved = needsSubfolder
            ? NoteLibrary.NormalizePath(Path.Combine(selected, NoteFiles.DefaultLibraryFolderName))
            : selected;

        if (NoteLibrary.SamePath(resolved, source))
        {
            throw new IOException("目标位置与当前笔记库位置相同，请选择其他文件夹。");
        }

        if (NoteLibrary.IsAtOrBelow(resolved, source))
        {
            throw new IOException("不能将笔记库迁移到当前目录或其子目录中。");
        }

        if (NoteLibrary.IsAtOrBelow(source, resolved))
        {
            throw new IOException("不能将笔记库迁移到当前目录的上级目录中。");
        }

        LibraryStorageSettings.EnsureNotProtectedPath(resolved);

        if (File.Exists(resolved))
        {
            throw new IOException($"目标位置存在同名文件：{resolved}");
        }

        if (Directory.Exists(resolved) && LibraryStorageSettings.HasAnyEntries(resolved))
        {
            throw new IOException(needsSubfolder
                ? $"所选文件夹非空，且其下「{NoteFiles.DefaultLibraryFolderName}」子文件夹已存在内容，请选择一个空文件夹。"
                : "目标文件夹不为空，请选择一个空文件夹作为迁移目标。");
        }

        VerifyTargetWritableWithoutSideEffects(resolved);

        var directories = new List<string>();
        var files = new List<MigrationFileItem>();
        long totalBytes = 0;

        if (Directory.Exists(source))
        {
            ScanSourceTree(source, resolved, directories, files, ref totalBytes, cancellationToken);
        }

        long? availableBytes = TryGetAvailableFreeSpace(resolved);
        if (availableBytes is { } free)
        {
            long required = totalBytes > 0 ? totalBytes + MinimumHeadroomBytes : 1024 * 1024;
            if (free < required)
            {
                throw new IOException(
                    $"目标磁盘可用空间不足（需要约 {FormatBytes(required)}，当前剩余 {FormatBytes(free)}）。");
            }
        }

        return new LibraryMigrationPlan(
            SourceRoot: source,
            SelectedTarget: selected,
            ResolvedTarget: resolved,
            UsedAutoSubfolder: needsSubfolder,
            RelativeDirectories: directories,
            Files: files,
            TotalBytes: totalBytes,
            TargetAvailableBytes: availableBytes);
    }

    internal static async Task<LibraryCopyReceipt> CopyAndVerifyAsync(
        LibraryMigrationPlan plan,
        IProgress<LibraryMigrationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(async () =>
        {
            bool createdTargetRoot = !Directory.Exists(plan.ResolvedTarget);
            var createdDirs = new List<string>(plan.RelativeDirectories.Count);
            var copiedFiles = new List<string>(plan.Files.Count);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!createdTargetRoot && LibraryStorageSettings.HasAnyEntries(plan.ResolvedTarget))
                {
                    throw new IOException("目标文件夹在迁移前被写入了其他内容，已取消迁移以确保数据安全。");
                }

                Directory.CreateDirectory(plan.ResolvedTarget);

                progress?.Report(new LibraryMigrationProgress(
                    "正在准备目标目录…",
                    0,
                    plan.Files.Count,
                    0,
                    plan.TotalBytes,
                    ""));

                foreach (string relativeDir in plan.RelativeDirectories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string destDir = Path.Combine(plan.ResolvedTarget, relativeDir);
                    if (!Directory.Exists(destDir))
                    {
                        Directory.CreateDirectory(destDir);
                        createdDirs.Add(destDir);
                    }
                }

                long processedBytes = 0;
                int processedFiles = 0;
                long lastReportTick = 0;
                byte[] buffer = new byte[CopyBufferSize];

                foreach (var item in plan.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string sourceFile = Path.Combine(plan.SourceRoot, item.RelativePath);
                    string destFile = Path.Combine(plan.ResolvedTarget, item.RelativePath);
                    string? destParent = Path.GetDirectoryName(destFile);
                    if (!string.IsNullOrEmpty(destParent) && !Directory.Exists(destParent))
                    {
                        Directory.CreateDirectory(destParent);
                        createdDirs.Add(destParent);
                    }

                    if (!File.Exists(sourceFile))
                    {
                        throw new FileNotFoundException($"迁移过程中找不到源文件：{item.RelativePath}", sourceFile);
                    }

                    copiedFiles.Add(destFile);

                    await using (var input = new FileStream(
                        sourceFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, CopyBufferSize, useAsync: true))
                    await using (var output = new FileStream(
                        destFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
                    {
                        int read;
                        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            processedBytes += read;

                            long now = Environment.TickCount64;
                            if (now - lastReportTick >= 50)
                            {
                                lastReportTick = now;
                                progress?.Report(new LibraryMigrationProgress(
                                    "正在复制笔记库文件…",
                                    processedFiles,
                                    plan.Files.Count,
                                    processedBytes,
                                    plan.TotalBytes,
                                    item.RelativePath));
                            }
                        }

                        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }

                    CopyFileMetadataBestEffort(sourceFile, destFile);
                    processedFiles++;
                    lastReportTick = Environment.TickCount64;
                    progress?.Report(new LibraryMigrationProgress(
                        "正在复制笔记库文件…",
                        processedFiles,
                        plan.Files.Count,
                        processedBytes,
                        plan.TotalBytes,
                        item.RelativePath));
                }

                // Phase 2: Verify every copied file exists and matches expected size.
                progress?.Report(new LibraryMigrationProgress(
                    "正在校验已迁移的文件…",
                    plan.Files.Count,
                    plan.Files.Count,
                    plan.TotalBytes,
                    plan.TotalBytes,
                    ""));

                foreach (var item in plan.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string destFile = Path.Combine(plan.ResolvedTarget, item.RelativePath);
                    var info = new FileInfo(destFile);
                    if (!info.Exists)
                    {
                        throw new IOException($"文件校验失败，目标文件缺失：{item.RelativePath}");
                    }

                    if (info.Length != item.Length)
                    {
                        throw new IOException(
                            $"文件校验失败，大小不一致：{item.RelativePath}（预期 {item.Length} 字节，实际 {info.Length} 字节）");
                    }
                }

                return new LibraryCopyReceipt(
                    copiedFiles,
                    createdDirs,
                    createdTargetRoot ? plan.ResolvedTarget : null);
            }
            catch
            {
                RollbackTarget(copiedFiles, createdDirs, createdTargetRoot ? plan.ResolvedTarget : null);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static void Rollback(LibraryCopyReceipt receipt) =>
        RollbackTarget(receipt.CopiedFiles, receipt.CreatedDirectories, receipt.CreatedTargetRoot);

    internal static async Task<LibraryCleanupResult> CleanupSourceAsync(
        LibraryMigrationPlan plan,
        IProgress<LibraryMigrationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            var failed = new List<string>();
            int total = plan.Files.Count;
            int done = 0;
            long lastReportTick = 0;

            progress?.Report(new LibraryMigrationProgress(
                "正在清理原目录中的旧文件…",
                0,
                total,
                0,
                plan.TotalBytes,
                ""));

            foreach (var item in plan.Files)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                string sourceFile = Path.Combine(plan.SourceRoot, item.RelativePath);
                try
                {
                    if (File.Exists(sourceFile))
                    {
                        NoteFiles.ClearReadOnly(sourceFile);
                        File.Delete(sourceFile);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                {
                    failed.Add(item.RelativePath);
                }

                done++;
                long now = Environment.TickCount64;
                if (now - lastReportTick >= 50 || done == total)
                {
                    lastReportTick = now;
                    progress?.Report(new LibraryMigrationProgress(
                        "正在清理原目录中的旧文件…",
                        done,
                        total,
                        plan.TotalBytes,
                        plan.TotalBytes,
                        item.RelativePath));
                }
            }

            foreach (string relativeDir in plan.RelativeDirectories.OrderByDescending(d => d.Length))
            {
                string sourceDir = Path.Combine(plan.SourceRoot, relativeDir);
                TryDeleteEmptyDirectory(sourceDir);
            }

            TryDeleteEmptyDirectory(plan.SourceRoot);
            return new LibraryCleanupResult(failed.Count, failed);
        }).ConfigureAwait(false);
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return $"{kb:0.#} KB";
        }

        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return $"{mb:0.##} MB";
        }

        return $"{mb / 1024.0:0.##} GB";
    }

    private static void ScanSourceTree(
        string sourceRoot,
        string resolvedTarget,
        List<string> directories,
        List<MigrationFileItem> files,
        ref long totalBytes,
        CancellationToken cancellationToken)
    {
        var queue = new Queue<string>();
        queue.Enqueue(sourceRoot);

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string current = queue.Dequeue();

            foreach (string file in Directory.EnumerateFiles(current, "*", ScanOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fileName = Path.GetFileName(file);
                if (IsTransientTempFile(fileName))
                {
                    continue;
                }

                string relative = Path.GetRelativePath(sourceRoot, file);
                // Validate full destination path syntax/length early.
                _ = Path.GetFullPath(Path.Combine(resolvedTarget, relative));

                var info = new FileInfo(file);
                long length = info.Length;
                files.Add(new MigrationFileItem(relative, length));
                totalBytes += length;
            }

            foreach (string child in Directory.EnumerateDirectories(current, "*", ScanOptions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(sourceRoot, child);
                _ = Path.GetFullPath(Path.Combine(resolvedTarget, relative));

                directories.Add(relative);
                queue.Enqueue(child);
            }
        }
    }

    private static bool IsTransientTempFile(string fileName) =>
        fileName.StartsWith(".mydesk-", StringComparison.OrdinalIgnoreCase) &&
        fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static bool IsProtectedExactFolder(string normalizedPath)
    {
        Environment.SpecialFolder[] folders =
        [
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData
        ];

        foreach (var folder in folders)
        {
            string dir = Environment.GetFolderPath(folder);
            if (!string.IsNullOrWhiteSpace(dir) &&
                NoteLibrary.SamePath(normalizedPath, NoteLibrary.NormalizePath(dir)))
            {
                return true;
            }
        }

        return false;
    }

    private static void VerifyTargetWritableWithoutSideEffects(string targetDirectory)
    {
        bool existed = Directory.Exists(targetDirectory);
        string? firstCreated = null;
        try
        {
            if (!existed)
            {
                firstCreated = FindHighestMissingDirectory(targetDirectory);
                Directory.CreateDirectory(targetDirectory);
            }

            LibraryStorageSettings.ProbeWriteAccess(targetDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            throw new IOException($"无法写入目标位置：{error.Message}", error);
        }
        finally
        {
            if (!existed)
            {
                RemoveCreatedProbeChain(targetDirectory, firstCreated);
            }
        }
    }

    private static string FindHighestMissingDirectory(string path)
    {
        string current = path;
        while (Path.GetDirectoryName(current) is { Length: > 0 } parent && !Directory.Exists(parent))
        {
            current = parent;
        }
        return current;
    }

    private static void RemoveCreatedProbeChain(string leaf, string? top)
    {
        string? current = leaf;
        while (!string.IsNullOrEmpty(current))
        {
            TryDeleteEmptyDirectory(current);
            if (top is not null && NoteLibrary.SamePath(current, top))
            {
                break;
            }
            current = Path.GetDirectoryName(current);
        }
    }

    private static long? TryGetAvailableFreeSpace(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(path);
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void CopyFileMetadataBestEffort(string sourceFile, string destFile)
    {
        try
        {
            var sourceInfo = new FileInfo(sourceFile);
            File.SetLastWriteTimeUtc(destFile, sourceInfo.LastWriteTimeUtc);
            var attrs = sourceInfo.Attributes;
            if ((attrs & FileAttributes.Hidden) != 0)
            {
                File.SetAttributes(destFile, FileAttributes.Hidden);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static void RollbackTarget(
        IReadOnlyList<string> copiedFiles,
        IReadOnlyList<string> createdDirs,
        string? createdRoot)
    {
        for (int i = copiedFiles.Count - 1; i >= 0; i--)
        {
            NoteFiles.TryDeleteFile(copiedFiles[i]);
        }

        foreach (string dir in createdDirs.OrderByDescending(d => d.Length))
        {
            TryDeleteEmptyDirectory(dir);
        }

        if (createdRoot is not null)
        {
            TryDeleteEmptyDirectory(createdRoot);
        }
    }

    private static void TryDeleteEmptyDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                var attrs = File.GetAttributes(directory);
                if ((attrs & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
                {
                    File.SetAttributes(directory, attrs & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(directory);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
        }
    }
}
