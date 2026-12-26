using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CSharp.RuntimeBinder;

namespace MyDesk;

internal sealed class DocumentTextCache
{
    internal const string FolderName = ".MyDesk.TextCache";
    private const int MemoryEntries = 8;
    private const int MaxCachedCharacters = 1_000_000;
    private readonly object _gate = new();
    private readonly Dictionary<(string Path, FileVersion Version), Task<string[]>> _pending = new();
    private readonly Dictionary<(string Path, FileVersion Version), string[]> _recent = new();
    private readonly Queue<string> _warmQueue = new();
    private readonly HashSet<string> _warmQueuedKeys = new(StringComparer.OrdinalIgnoreCase);
    private bool _warmWorkerRunning;
    private Task? _warmWorkerTask;
    private readonly CancellationTokenSource _shutdown = new();

    public Task<string[]> PrepareAsync(string path)
    {
        var key = (Path: NormalizePathKey(path), Version: FileVersion.Read(path));
        lock (_gate)
        {
            if (_recent.TryGetValue(key, out var pages))
                return Task.FromResult(pages);
            if (_pending.TryGetValue(key, out var pending))
                return pending;

            var work = Task.Run(async () =>
            {
                try
                {
                    var prepared = await LoadAsync(path, key.Version, _shutdown.Token).ConfigureAwait(false);
                    if (prepared.Sum(page => (long)page.Length) <= MaxCachedCharacters)
                    {
                        lock (_gate)
                        {
                            if (_recent.Count >= MemoryEntries)
                                _recent.Remove(_recent.Keys.First());
                            _recent[key] = prepared;
                        }
                    }
                    return prepared;
                }
                finally
                {
                    lock (_gate)
                        _pending.Remove(key);
                }
            });
            _pending.Add(key, work);
            return work;
        }
    }

    public async Task WarmAsync(string path)
    {
        try { await PrepareAsync(path).ConfigureAwait(false); }
        catch (Exception error) when (IsReadError(error) || error is OperationCanceledException) { }
    }

    public void EnqueueBackgroundWarm(IEnumerable<string> paths)
    {
        bool startWorker = false;
        lock (_gate)
        {
            if (_shutdown.IsCancellationRequested)
            {
                return;
            }

            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !NoteFiles.IsDocument(path))
                {
                    continue;
                }

                string key = NormalizePathKey(path);
                if (_warmQueuedKeys.Add(key))
                {
                    _warmQueue.Enqueue(path);
                }
            }

            if (!_warmWorkerRunning && _warmQueue.Count > 0)
            {
                _warmWorkerRunning = true;
                startWorker = true;
            }
        }

        if (startWorker)
        {
            var worker = Task.Run(DrainWarmQueueAsync);
            lock (_gate)
            {
                _warmWorkerTask = worker;
            }
        }
    }

    private async Task DrainWarmQueueAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            string nextPath;
            lock (_gate)
            {
                if (_warmQueue.Count == 0)
                {
                    _warmWorkerRunning = false;
                    return;
                }

                nextPath = _warmQueue.Dequeue();
                _warmQueuedKeys.Remove(NormalizePathKey(nextPath));
            }

            if (File.Exists(nextPath))
            {
                await WarmAsync(nextPath).ConfigureAwait(false);
            }
        }

        lock (_gate)
        {
            _warmQueue.Clear();
            _warmQueuedKeys.Clear();
            _warmWorkerRunning = false;
        }
    }

    public void Stop() => _shutdown.Cancel();

    public async Task StopAndWaitAsync(int timeoutMilliseconds = 5000)
    {
        _shutdown.Cancel();

        List<Task> tasks;
        lock (_gate)
        {
            _warmQueue.Clear();
            _warmQueuedKeys.Clear();
            _recent.Clear();
            tasks = [.. _pending.Values];
            if (_warmWorkerTask is { IsCompleted: false } warmTask)
            {
                tasks.Add(warmTask);
            }
        }

        if (tasks.Count == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMilliseconds(timeoutMilliseconds)).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    internal string[]? ReadPreparedPages(string path)
    {
        var version = FileVersion.Read(path);
        var key = (Path: NormalizePathKey(path), Version: version);
        lock (_gate)
        {
            if (_recent.TryGetValue(key, out var pages))
                return pages;
        }
        return ReadMatchingCache(path, version);
    }

    private static async Task<string[]> LoadAsync(string path, FileVersion version, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ReadMatchingCache(path, version) is { } stored)
            return stored;

        using var source = await DocumentTextSource.OpenAsync(path, token).ConfigureAwait(false);
        var pages = new string[source.PageCount];
        for (int index = 0; index < pages.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            pages[index] = source.ReadPage(index + 1);
        }

        token.ThrowIfCancellationRequested();
        if (FileVersion.Read(path) != version)
            throw new IOException(Loc.Get("Str_Doc_ErrChangedWhilePreparing"));

        WriteCache(path, new StoredText(version, pages));
        return pages;
    }

    private static string[]? ReadMatchingCache(string path, FileVersion version) =>
        ReadCache(path) is { Pages: { Length: > 0 } pages } stored && stored.Version == version && pages.All(page => page is not null)
            ? pages : null;

    private static StoredText? ReadCache(string document)
    {
        try
        {
            using var input = File.Open(CachePath(document), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<StoredText>(input);
        }
        catch (Exception error) when (IsCacheError(error) || error is JsonException) { return null; }
    }

    private static void WriteCache(string document, StoredText cache)
    {
        string? temporary = null;
        try
        {
            string path = CachePath(document);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(output, cache);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (IsCacheError(error)) { }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (IsCacheError(error)) { }
            }
        }
    }

    internal static void MoveWithDocument(string source, string target)
    {
        if (!NoteFiles.IsDocument(source) || !NoteFiles.IsDocument(target))
            return;

        try
        {
            string before = CachePath(source);
            if (!File.Exists(before))
                return;

            string after = CachePath(target);
            Directory.CreateDirectory(Path.GetDirectoryName(after)!);
            File.Move(before, after, overwrite: true);
            RemoveEmptyFolder(before);
        }
        catch (Exception error) when (IsCacheError(error)) { }
    }

    internal static void RemoveForDocument(string document)
    {
        if (!NoteFiles.IsDocument(document))
            return;

        try
        {
            string path = CachePath(document);
            if (File.Exists(path))
            {
                File.Delete(path);
                RemoveEmptyFolder(path);
            }
        }
        catch (Exception error) when (IsCacheError(error)) { }
    }

    private static void RemoveEmptyFolder(string cachePath)
    {
        try { Directory.Delete(Path.GetDirectoryName(cachePath)!); }
        catch (Exception error) when (IsCacheError(error)) { }
    }

    private static string CachePath(string document)
    {
        string folder = Path.Combine(Path.GetDirectoryName(document)!, FolderName);
        if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(Loc.Get("Str_Doc_ErrInvalidTextCacheDir"));

        string name = Path.GetFileName(document).ToUpperInvariant();
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));
        return Path.Combine(folder, key + ".json");
    }

    private static string NormalizePathKey(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim().ToUpperInvariant();
        }
    }

    private static bool IsCacheError(Exception error) => error is IOException or UnauthorizedAccessException;

    internal static bool IsReadError(Exception error) => IsCacheError(error) ||
        error is COMException or InvalidComObjectException or InvalidCastException or TargetInvocationException or
        RuntimeBinderException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
        ArgumentException or NotSupportedException;

    private sealed record StoredText(FileVersion Version, string[] Pages);

    private readonly record struct FileVersion(long Size, DateTime ModifiedUtc, DateTime CreatedUtc)
    {
        public static FileVersion Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        }
    }
}
