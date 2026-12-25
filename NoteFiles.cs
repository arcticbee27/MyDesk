using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MyDesk;

internal static class NoteFiles
{
    internal const string AssetFolder = "MyDesk.assets";
    private static readonly Regex AssetReference = new(
        Regex.Escape(AssetFolder) + @"/[a-f0-9]{32}\.(?:png|jpe?g|gif|bmp|tiff?)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal const string DefaultLibraryFolderName = "MyDesk";

    public static string DefaultSaveDirectory()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(documents))
        {
            return Path.Combine(documents, DefaultLibraryFolderName);
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            return Path.Combine(userProfile, "Documents", DefaultLibraryFolderName);
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "MyDeskNotes");
    }

    public static string LegacySaveDirectory(string applicationDirectory)
    {
        var directory = new DirectoryInfo(applicationDirectory);
        if (directory.Name.Equals("release", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent)
        {
            directory = parent;
        }

        return Path.Combine(directory.FullName, "笔记");
    }

    public static bool IsMarkdown(string path) =>
        Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase);

    public static bool IsEditable(string path) =>
        IsMarkdown(path) || Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);

    public static bool IsDocument(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".pdf" or ".ppt" or ".pptx" or ".doc" or ".docx";

    public static bool IsPdf(string path) =>
        Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsWord(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".doc" or ".docx";

    public static bool IsPptx(string path) =>
        Path.GetExtension(path).Equals(".pptx", StringComparison.OrdinalIgnoreCase);

    public static bool IsPowerPoint(string path) =>
        IsPptx(path) || Path.GetExtension(path).Equals(".ppt", StringComparison.OrdinalIgnoreCase);

    public static bool IsSupported(string path) => IsEditable(path) || IsDocument(path);

    public const string ImportFilter =
        "支持的文件 (*.md;*.txt;*.pdf;*.ppt;*.pptx;*.doc;*.docx)|*.md;*.txt;*.pdf;*.ppt;*.pptx;*.doc;*.docx|" +
        "笔记文件 (*.md;*.txt)|*.md;*.txt|PDF 文件 (*.pdf)|*.pdf|" +
        "PowerPoint 文件 (*.ppt;*.pptx)|*.ppt;*.pptx|Word 文件 (*.doc;*.docx)|*.doc;*.docx";

    public static string TypeLabel(string path) => Path.GetExtension(path).TrimStart('.').ToUpperInvariant();

    public static (string Text, Encoding Encoding, string LineEnding) Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var input = new MemoryStream(bytes);
        using var reader = new StreamReader(input, Utf8, detectEncodingFromByteOrderMarks: true);
        string text;
        Encoding encoding;
        try
        {
            text = reader.ReadToEnd();
            encoding = reader.CurrentEncoding;
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            encoding = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            text = encoding.GetString(bytes);
        }

        string lineEnding = text.Contains("\r\n") ? "\r\n" :
            text.Contains('\n') ? "\n" : text.Contains('\r') ? "\r" : Environment.NewLine;
        return (NormalizeLineEndings(text, Environment.NewLine), encoding, lineEnding);
    }

    public static void Write(string path, string text, Encoding encoding, string lineEnding)
    {
        string directory = Path.GetDirectoryName(path)!;
        string temporaryPath = Path.Combine(directory, $".mydesk-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, NormalizeLineEndings(text, lineEnding), encoding);
            ClearReadOnly(path);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporaryPath);
        }
    }

    internal static void ClearReadOnly(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }

    internal static void NormalizeImportedAttributes(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            return;
        }

        const FileAttributes blocked = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
        if ((attributes & blocked) != 0)
        {
            FileAttributes cleaned = attributes & ~blocked;
            File.SetAttributes(path, cleaned == 0 ? FileAttributes.Normal : cleaned);
        }
    }

    internal static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                ClearReadOnly(path);
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
        }
    }

    public static string ImportImage(string notePath, string sourcePath)
    {
        using var input = File.OpenRead(sourcePath);
        return AddImage(notePath, Path.GetFileName(sourcePath), input);
    }

    public static string AddImage(string notePath, string filename, Stream content)
    {
        string directory = Path.Combine(Path.GetDirectoryName(notePath)!, AssetFolder);
        Directory.CreateDirectory(directory);
        string extension = Path.GetExtension(filename).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff"))
        {
            throw new IOException("请选择受支持的图片格式。");
        }

        string assetName = $"{Guid.NewGuid():N}{extension}";
        string path = Path.Combine(directory, assetName);
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (output)
            {
                content.CopyTo(output);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }

        return $"{AssetFolder}/{assetName}";
    }

    public static void CopyReferencedAssets(string previousPath, string nextPath, string text, List<string> copied)
    {
        string origin = Path.GetDirectoryName(previousPath)!;
        string destination = Path.GetDirectoryName(nextPath)!;
        if (string.Equals(origin, destination, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in AssetReference.Matches(text))
        {
            references.Add(match.Value);
        }

        foreach (string reference in references)
        {
            string name = reference[(AssetFolder.Length + 1)..];
            string source = Path.Combine(origin, AssetFolder, name);
            if (!File.Exists(source))
            {
                continue;
            }

            string target = Path.Combine(destination, AssetFolder, name);
            if (File.Exists(target))
            {
                if (!File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target)))
                {
                    throw new IOException($"目标文件夹已存在内容不同的同名图片：{name}");
                }

                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = File.OpenRead(source);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            copied.Add(target);
            input.CopyTo(output);
        }
    }

    public static void RemoveCopiedAssets(IEnumerable<string> copied)
    {
        foreach (string path in copied)
        {
            TryDeleteFile(path);
        }
    }

    public static string ImageReference(string relativePath, string name, bool markdown)
    {
        if (!markdown)
        {
            return relativePath;
        }

        string alt = name.Replace(@"\", @"\\").Replace("[", @"\[").Replace("]", @"\]");
        return $"![{alt}]({relativePath})";
    }

    public static (string Text, int CaretOffset) CodeBlock(string selection, string language)
    {
        int longestRun = 0;
        int run = 0;
        foreach (char character in selection)
        {
            run = character == '`' ? run + 1 : 0;
            longestRun = Math.Max(longestRun, run);
        }

        var fence = new string('`', Math.Max(3, longestRun + 1));
        string opening = fence + language + Environment.NewLine;
        if (selection.Length == 0 || !selection.EndsWith('\n'))
        {
            selection += Environment.NewLine;
        }

        return (opening + selection + fence + Environment.NewLine, opening.Length);
    }

    private static string NormalizeLineEndings(string text, string lineEnding) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", lineEnding);
}
