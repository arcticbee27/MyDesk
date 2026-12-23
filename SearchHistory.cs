using System.IO;
using System.Text;
using System.Text.Json;

namespace MyDesk;

internal sealed class SearchHistory
{
    internal const string LibraryFileName = ".MyDesk.SearchHistory.json";
    internal const string EditorFileName = ".MyDesk.EditorSearchHistory.json";
    private const int MaxItems = 30;
    private readonly string _filePath;
    private readonly List<string> _items = [];

    internal IReadOnlyList<string> Items => _items;
    internal event EventHandler? Changed;

    internal SearchHistory(string libraryRoot, string fileName = LibraryFileName)
    {
        _filePath = Path.Combine(libraryRoot, fileName);
        Load();
    }

    internal void Add(string query)
    {
        query = query.Trim();
        if (query.Length == 0)
            return;

        _items.RemoveAll(item => string.Equals(item, query, StringComparison.OrdinalIgnoreCase));
        _items.Insert(0, query);
        if (_items.Count > MaxItems)
            _items.RemoveRange(MaxItems, _items.Count - MaxItems);

        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Remove(string query)
    {
        if (_items.RemoveAll(item => string.Equals(item, query, StringComparison.OrdinalIgnoreCase)) == 0)
            return;

        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Clear()
    {
        if (_items.Count == 0)
            return;

        _items.Clear();
        Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return;

            var loaded = JsonSerializer.Deserialize<string[]>(File.ReadAllText(_filePath, Encoding.UTF8));
            if (loaded is null)
                return;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in loaded)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                string item = raw.Trim();
                if (seen.Add(item))
                {
                    _items.Add(item);
                    if (_items.Count >= MaxItems)
                        break;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
        }
    }

    private void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (string.IsNullOrEmpty(directory))
                return;

            if (_items.Count == 0)
            {
                if (File.Exists(_filePath))
                {
                    File.SetAttributes(_filePath, FileAttributes.Normal);
                    File.Delete(_filePath);
                }
                return;
            }

            Directory.CreateDirectory(directory);
            string tempPath = Path.Combine(directory, $".mydesk-history-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(_items), Encoding.UTF8);
                if (File.Exists(_filePath))
                    File.SetAttributes(_filePath, FileAttributes.Normal);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }
}
