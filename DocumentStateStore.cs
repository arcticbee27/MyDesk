using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Windows.Threading;

namespace MyDesk;

public enum SplitPaneSide
{
    Left,
    Right
}

internal sealed class DocumentPaneState
{
    public int CaretIndex { get; set; }
    public int SelectionStart { get; set; }
    public int SelectionLength { get; set; }
    public double EditorVerticalOffset { get; set; }
    public double PreviewVerticalOffset { get; set; }
    public double InstantRenderVerticalOffset { get; set; }
    public int AnchorSourceLine { get; set; }
    public string? ActiveSectionKey { get; set; }
    public double EditorWidthRatio { get; set; } = 0.5;
    public bool ShowPreview { get; set; } = true;
    public MarkdownEditMode? EditMode { get; set; }
    public bool ShowOutline { get; set; }
    public double OutlineWidth { get; set; } = 220;
    public List<string> CollapsedOutlineKeys { get; set; } = [];
    public bool SyncScrollEnabled { get; set; } = false;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    internal DocumentPaneState Clone() => new()
    {
        CaretIndex = CaretIndex,
        SelectionStart = SelectionStart,
        SelectionLength = SelectionLength,
        EditorVerticalOffset = EditorVerticalOffset,
        PreviewVerticalOffset = PreviewVerticalOffset,
        InstantRenderVerticalOffset = InstantRenderVerticalOffset,
        AnchorSourceLine = AnchorSourceLine,
        ActiveSectionKey = ActiveSectionKey,
        EditorWidthRatio = EditorWidthRatio,
        ShowPreview = ShowPreview,
        EditMode = EditMode,
        ShowOutline = ShowOutline,
        OutlineWidth = OutlineWidth,
        CollapsedOutlineKeys = [.. CollapsedOutlineKeys ?? []],
        SyncScrollEnabled = SyncScrollEnabled,
        UpdatedAtUtc = UpdatedAtUtc
    };
}

internal sealed class DocumentStateEntry
{
    public DocumentPaneState? Primary { get; set; }
    public DocumentPaneState? Secondary { get; set; }
}

internal sealed class DocumentStateSnapshot
{
    public int Version { get; set; } = 2;
    public bool DefaultSyncScrollEnabled { get; set; } = false;
    public MarkdownEditMode DefaultEditMode { get; set; } = MarkdownEditMode.SplitPreview;
    public SplitPaneSide CoursewareJumpSide { get; set; } = SplitPaneSide.Left;
    public SplitPaneSide NoteJumpSide { get; set; } = SplitPaneSide.Right;
    public Dictionary<string, DocumentStateEntry> Documents { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class DocumentStateStore
{
    private const int MaxStoredDocuments = 500;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly DispatcherTimer? _saveTimer;
    private readonly object _sync = new();
    private DocumentStateSnapshot _data;
    private bool _dirty;

    internal MarkdownEditMode DefaultEditMode
    {
        get
        {
            lock (_sync)
            {
                return _data.DefaultEditMode;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_data.DefaultEditMode == value)
                {
                    return;
                }
                _data.DefaultEditMode = value;
                _dirty = true;
            }
            SaveNow();
        }
    }

    internal SplitPaneSide CoursewareJumpSide
    {
        get
        {
            lock (_sync)
            {
                return _data.CoursewareJumpSide;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_data.CoursewareJumpSide == value)
                {
                    return;
                }
                _data.CoursewareJumpSide = value;
                _dirty = true;
            }
            SaveNow();
        }
    }

    internal SplitPaneSide NoteJumpSide
    {
        get
        {
            lock (_sync)
            {
                return _data.NoteJumpSide;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_data.NoteJumpSide == value)
                {
                    return;
                }
                _data.NoteJumpSide = value;
                _dirty = true;
            }
            SaveNow();
        }
    }

    internal bool DefaultSyncScrollEnabled
    {
        get
        {
            lock (_sync)
            {
                return _data.DefaultSyncScrollEnabled;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_data.DefaultSyncScrollEnabled == value)
                {
                    return;
                }
                _data.DefaultSyncScrollEnabled = value;
                _dirty = true;
            }
            ScheduleSave();
        }
    }

    internal DocumentStateStore(string? filePath = null, bool enableTimer = true)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MyDesk",
            "document-states.json");
        _data = LoadSafe(_filePath);

        if (enableTimer && Dispatcher.CurrentDispatcher is { } dispatcher)
        {
            _saveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(1200), DispatcherPriority.Background,
                (_, _) => SaveNow(), dispatcher);
            _saveTimer.Stop();
        }
    }

    internal DocumentPaneState? GetState(string? documentPath, int paneSlot)
    {
        if (string.IsNullOrWhiteSpace(documentPath))
        {
            return null;
        }

        string key = NormalizeKey(documentPath);
        lock (_sync)
        {
            if (!_data.Documents.TryGetValue(key, out var entry))
            {
                return null;
            }

            DocumentPaneState? state = paneSlot == 0 ? entry.Primary : entry.Secondary;
            return state?.Clone();
        }
    }

    internal void SetState(string? documentPath, int paneSlot, DocumentPaneState state, bool immediate = false)
    {
        if (string.IsNullOrWhiteSpace(documentPath))
        {
            return;
        }

        string key = NormalizeKey(documentPath);
        var copy = state.Clone();
        copy.CaretIndex = Math.Max(0, copy.CaretIndex);
        copy.SelectionStart = Math.Max(0, copy.SelectionStart);
        copy.SelectionLength = Math.Max(0, copy.SelectionLength);
        copy.EditorVerticalOffset = Math.Max(0, copy.EditorVerticalOffset);
        copy.PreviewVerticalOffset = Math.Max(0, copy.PreviewVerticalOffset);
        copy.InstantRenderVerticalOffset = Math.Max(0, copy.InstantRenderVerticalOffset);
        copy.AnchorSourceLine = Math.Max(0, copy.AnchorSourceLine);
        copy.EditorWidthRatio = Math.Clamp(double.IsFinite(copy.EditorWidthRatio) ? copy.EditorWidthRatio : 0.5, 0.2, 0.8);
        copy.OutlineWidth = Math.Clamp(double.IsFinite(copy.OutlineWidth) ? copy.OutlineWidth : 220, 160, 380);
        copy.UpdatedAtUtc = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            if (!_data.Documents.TryGetValue(key, out var entry))
            {
                entry = new DocumentStateEntry();
                _data.Documents[key] = entry;
            }

            if (paneSlot == 0)
            {
                entry.Primary = copy;
            }
            else
            {
                entry.Secondary = copy;
            }

            PruneIfOversizedLocked();
            _dirty = true;
        }

        if (immediate)
        {
            SaveNow();
        }
        else
        {
            ScheduleSave();
        }
    }

    internal void ApplyRelocations(IReadOnlyList<PathRelocation>? changes)
    {
        if (changes is null || changes.Count == 0)
        {
            return;
        }

        bool modified = false;
        lock (_sync)
        {
            var keys = _data.Documents.Keys.ToArray();
            foreach (string key in keys)
            {
                string updated = key;
                foreach (var change in changes)
                {
                    string source = NormalizeKey(change.OldPath);
                    string target = NormalizeKey(change.NewPath);

                    if (string.Equals(updated, source, StringComparison.OrdinalIgnoreCase))
                    {
                        updated = target;
                        break;
                    }

                    string prefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
                    if (updated.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        updated = NormalizeKey(Path.Combine(target, updated[prefix.Length..]));
                        break;
                    }
                }

                if (!string.Equals(updated, key, StringComparison.OrdinalIgnoreCase) &&
                    _data.Documents.Remove(key, out var entry))
                {
                    _data.Documents[updated] = entry;
                    modified = true;
                }
            }

            if (modified)
            {
                _dirty = true;
            }
        }

        if (modified)
        {
            ScheduleSave();
        }
    }

    internal void RemovePaths(IEnumerable<string> purgedOriginalPaths)
    {
        var targets = purgedOriginalPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(NormalizeKey)
            .ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        bool modified = false;
        lock (_sync)
        {
            var keys = _data.Documents.Keys.ToArray();
            foreach (string key in keys)
            {
                foreach (string target in targets)
                {
                    string prefix = Path.TrimEndingDirectorySeparator(target) + Path.DirectorySeparatorChar;
                    if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase) ||
                        key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (_data.Documents.Remove(key))
                        {
                            modified = true;
                        }
                        break;
                    }
                }
            }

            if (modified)
            {
                _dirty = true;
            }
        }

        if (modified)
        {
            ScheduleSave();
        }
    }

    internal void ScheduleSave()
    {
        if (_saveTimer is not null)
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        }
    }

    internal void SaveNow()
    {
        _saveTimer?.Stop();

        string? json = null;
        lock (_sync)
        {
            if (!_dirty)
            {
                return;
            }

            json = JsonSerializer.Serialize(_data, JsonOptions);
            _dirty = false;
        }

        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            finally
            {
                try { File.Delete(tempPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            lock (_sync)
            {
                _dirty = true;
            }

            Trace.TraceWarning("Could not save MyDesk document states. {0}", error.Message);
        }
    }

    private void PruneIfOversizedLocked()
    {
        if (_data.Documents.Count <= MaxStoredDocuments)
        {
            return;
        }

        int removeCount = _data.Documents.Count - MaxStoredDocuments;
        var oldest = _data.Documents
            .OrderBy(kv => LatestTimestamp(kv.Value))
            .Take(removeCount)
            .Select(kv => kv.Key)
            .ToArray();
        foreach (string key in oldest)
        {
            _data.Documents.Remove(key);
        }
    }

    private static DateTimeOffset LatestTimestamp(DocumentStateEntry entry)
    {
        DateTimeOffset a = entry.Primary?.UpdatedAtUtc ?? DateTimeOffset.MinValue;
        DateTimeOffset b = entry.Secondary?.UpdatedAtUtc ?? DateTimeOffset.MinValue;
        return a >= b ? a : b;
    }

    private static DocumentStateSnapshot LoadSafe(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new DocumentStateSnapshot();
            }

            string json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<DocumentStateSnapshot>(json);
            if (parsed is null)
            {
                return new DocumentStateSnapshot();
            }

            var normalized = new Dictionary<string, DocumentStateEntry>(StringComparer.OrdinalIgnoreCase);
            if (parsed.Documents is not null)
            {
                foreach (var kv in parsed.Documents)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                    {
                        if (kv.Value.Primary is not null)
                        {
                            kv.Value.Primary.CollapsedOutlineKeys ??= [];
                        }

                        if (kv.Value.Secondary is not null)
                        {
                            kv.Value.Secondary.CollapsedOutlineKeys ??= [];
                        }

                        normalized[NormalizeKey(kv.Key)] = kv.Value;
                    }
                }
            }

            parsed.Documents = normalized;
            return parsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException)
        {
            return new DocumentStateSnapshot();
        }
    }

    private static string NormalizeKey(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim();
        }
    }
}
