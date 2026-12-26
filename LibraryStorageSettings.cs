using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.Json;

namespace MyDesk;

internal sealed class LibraryStorageSettings
{
    private sealed class StoredSettings
    {
        public int Version { get; set; } = 1;
        public string? CustomPath { get; set; }
        public bool LegacyPromptDismissed { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;
    private StoredSettings _data;

    internal string DefaultRoot { get; }
    internal string? CustomPath => _data.CustomPath;
    internal string CurrentRoot => _data.CustomPath ?? DefaultRoot;
    internal bool IsCustom => !string.IsNullOrWhiteSpace(_data.CustomPath);
    internal bool LegacyPromptDismissed => _data.LegacyPromptDismissed;

    internal LibraryStorageSettings(string? settingsPath = null, string? defaultRoot = null)
    {
        _settingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MyDesk",
            "library-location.json");
        DefaultRoot = NoteLibrary.NormalizePath(defaultRoot ?? NoteFiles.DefaultSaveDirectory());
        _data = LoadSafe(_settingsPath, DefaultRoot);
    }

    internal void SaveCustomPath(string? path)
    {
        string? normalized = NormalizeOptionalCustomPath(path, DefaultRoot);
        var next = new StoredSettings
        {
            Version = 1,
            CustomPath = normalized,
            LegacyPromptDismissed = _data.LegacyPromptDismissed || normalized is not null
        };
        WriteAtomic(_settingsPath, next);
        _data = next;
    }

    internal void DismissLegacyPrompt()
    {
        if (_data.LegacyPromptDismissed)
        {
            return;
        }

        var next = new StoredSettings
        {
            Version = 1,
            CustomPath = _data.CustomPath,
            LegacyPromptDismissed = true
        };
        try
        {
            WriteAtomic(_settingsPath, next);
            _data = next;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            Trace.TraceWarning("Could not save legacy library prompt state. {0}", error.Message);
        }
    }

    internal string? GetMigratableLegacyPath(string applicationDirectory)
    {
        if (IsCustom || LegacyPromptDismissed)
        {
            return null;
        }

        try
        {
            string legacy = NoteLibrary.NormalizePath(NoteFiles.LegacySaveDirectory(applicationDirectory));
            if (NoteLibrary.SamePath(legacy, DefaultRoot) || !Directory.Exists(legacy))
            {
                return null;
            }

            if (!HasAnyEntries(legacy))
            {
                return null;
            }

            if (Directory.Exists(DefaultRoot) && HasAnyEntries(DefaultRoot))
            {
                return null;
            }

            return legacy;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            return null;
        }
    }

    internal static bool IsDirectoryAccessible(string path)
    {
        try
        {
            string normalized = NoteLibrary.NormalizePath(path);
            string? driveRoot = Path.GetPathRoot(normalized);
            if (string.IsNullOrWhiteSpace(driveRoot) || !Directory.Exists(driveRoot))
            {
                return false;
            }

            if (Directory.Exists(normalized))
            {
                using var enumerator = Directory.EnumerateFileSystemEntries(normalized).GetEnumerator();
                _ = enumerator.MoveNext();
                return true;
            }

            return !File.Exists(normalized);
        }
        catch (Exception error) when (IsStorageError(error))
        {
            return false;
        }
    }

    internal static string ValidateDirectoryForSwitch(string path)
    {
        string normalized = NormalizeCheckedPath(path);
        if (IsDriveRoot(normalized))
        {
            throw new IOException(Loc.Get("Str_Storage_ErrDriveRoot"));
        }

        EnsureNotProtectedPath(normalized);
        EnsureDriveAvailable(normalized);

        if (File.Exists(normalized))
        {
            throw new IOException(Loc.Format("Str_Storage_ErrFileExistsFormat", normalized));
        }

        bool existed = Directory.Exists(normalized);
        try
        {
            Directory.CreateDirectory(normalized);
            ProbeWriteAccess(normalized);
        }
        catch (Exception error) when (IsStorageError(error))
        {
            if (!existed)
            {
                TryDeleteEmptyDirectory(normalized);
            }
            throw new IOException(Loc.Format("Str_Storage_ErrCannotWriteFormat", error.Message), error);
        }

        return normalized;
    }

    internal static string NormalizeCheckedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new IOException(Loc.Get("Str_Storage_ErrEmptyPath"));
        }

        try
        {
            return NoteLibrary.NormalizePath(path.Trim());
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            throw new IOException(Loc.Format("Str_Storage_ErrInvalidPathFormat", error.Message), error);
        }
    }

    internal static bool IsDriveRoot(string normalizedPath)
    {
        string? root = Path.GetPathRoot(normalizedPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        return NoteLibrary.SamePath(normalizedPath, root);
    }

    internal static void EnsureDriveAvailable(string normalizedPath)
    {
        string? root = Path.GetPathRoot(normalizedPath);
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new IOException(Loc.Get("Str_Storage_ErrDriveUnavailable"));
        }
    }

    internal static void EnsureNotProtectedPath(string normalizedPath)
    {
        string appConfigDir = NoteLibrary.NormalizePath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MyDesk"));
        if (NoteLibrary.IsAtOrBelow(normalizedPath, appConfigDir) ||
            NoteLibrary.IsAtOrBelow(appConfigDir, normalizedPath))
        {
            throw new IOException(Loc.Get("Str_Storage_ErrAppConfigDir"));
        }

        Environment.SpecialFolder[] blockedRoots =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData
        ];

        foreach (var folder in blockedRoots)
        {
            string dir = Environment.GetFolderPath(folder);
            if (!string.IsNullOrWhiteSpace(dir) &&
                NoteLibrary.IsAtOrBelow(normalizedPath, NoteLibrary.NormalizePath(dir)))
            {
                throw new IOException(Loc.Get("Str_Storage_ErrProtectedDir"));
            }
        }

        // Also disallow selecting UserProfile or Documents root directly as the library root,
        // because MyDesk lists every child folder as a subject and writes hidden metadata inside root.
        Environment.SpecialFolder[] disallowedExactFolders =
        [
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData
        ];

        foreach (var folder in disallowedExactFolders)
        {
            string dir = Environment.GetFolderPath(folder);
            if (!string.IsNullOrWhiteSpace(dir) &&
                NoteLibrary.SamePath(normalizedPath, NoteLibrary.NormalizePath(dir)))
            {
                throw new IOException(Loc.Get("Str_Storage_ErrUserRootDir"));
            }
        }
    }

    internal static void ProbeWriteAccess(string directory)
    {
        string probe = Path.Combine(directory, $".mydesk-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            using var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        finally
        {
            NoteFiles.TryDeleteFile(probe);
        }
    }

    internal static bool HasAnyEntries(string directory)
    {
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            IgnoreInaccessible = true
        };
        return Directory.EnumerateFileSystemEntries(directory, "*", options).Any();
    }

    internal static void TryDeleteEmptyDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
        }
    }

    private static string? NormalizeOptionalCustomPath(string? path, string defaultRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string normalized = NormalizeCheckedPath(path);
        return NoteLibrary.SamePath(normalized, defaultRoot) ? null : normalized;
    }

    private static StoredSettings LoadSafe(string path, string defaultRoot)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new StoredSettings();
            }

            string json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<StoredSettings>(json);
            if (parsed is null)
            {
                return new StoredSettings();
            }

            string? custom = null;
            if (!string.IsNullOrWhiteSpace(parsed.CustomPath))
            {
                try
                {
                    string normalized = NoteLibrary.NormalizePath(parsed.CustomPath.Trim());
                    if (!NoteLibrary.SamePath(normalized, defaultRoot))
                    {
                        custom = normalized;
                    }
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
                {
                }
            }

            return new StoredSettings
            {
                Version = parsed.Version,
                CustomPath = custom,
                LegacyPromptDismissed = parsed.LegacyPromptDismissed
            };
        }
        catch (Exception error) when (IsStorageError(error) || error is JsonException)
        {
            return new StoredSettings();
        }
    }

    private static void WriteAtomic(string path, StoredSettings data)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(data, JsonOptions));
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            NoteFiles.TryDeleteFile(tempPath);
        }
    }

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;
}
