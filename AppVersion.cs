using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace MyDesk;

internal static class AppVersion
{
    private static readonly Regex VersionHeading = new(
        @"^###\s+([Vv]?\d+(?:\.\d+)+)\b",
        RegexOptions.CultureInvariant);

    internal static string ReadLatest(string applicationDirectory)
    {
        foreach (string candidate in CandidateReadmePaths(applicationDirectory))
        {
            try
            {
                if (File.Exists(candidate))
                {
                    string parsed = ParseLatestVersion(File.ReadAllText(candidate, Encoding.UTF8));
                    if (parsed.Length > 0)
                        return parsed;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MyDesk.README.md");
            if (stream is not null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return ParseLatestVersion(reader.ReadToEnd());
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
        }

        return "";
    }

    internal static string ParseLatestVersion(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return "";

        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool hasChangelogSection = lines.Any(IsChangelogHeading);
        bool inSection = !hasChangelogSection;

        string bestLabel = "";
        Version? bestVersion = null;

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (hasChangelogSection && line.StartsWith("## ", StringComparison.Ordinal) &&
                !line.StartsWith("###", StringComparison.Ordinal))
            {
                inSection = IsChangelogHeading(line);
                continue;
            }

            if (!inSection)
                continue;

            Match match = VersionHeading.Match(line);
            if (!match.Success)
                continue;

            string label = match.Groups[1].Value;
            string numeric = label.TrimStart('V', 'v');
            if (Version.TryParse(numeric, out var parsed))
            {
                if (bestVersion is null || parsed >= bestVersion)
                {
                    bestVersion = parsed;
                    bestLabel = label;
                }
            }
            else if (bestVersion is null)
            {
                bestLabel = label;
            }
        }

        return bestLabel;
    }

    private static bool IsChangelogHeading(string line) =>
        line.Trim().Equals("## 版本记录", StringComparison.Ordinal);

    private static IEnumerable<string> CandidateReadmePaths(string applicationDirectory)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? start in new[] { applicationDirectory, Path.GetDirectoryName(Environment.ProcessPath) })
        {
            if (string.IsNullOrWhiteSpace(start))
                continue;

            DirectoryInfo? dir;
            try { dir = new DirectoryInfo(start); }
            catch (ArgumentException) { continue; }

            string direct = Path.Combine(dir.FullName, "README.md");
            if (seen.Add(direct))
                yield return direct;

            if (dir.Name.Equals("release", StringComparison.OrdinalIgnoreCase) && dir.Parent is { } parent)
            {
                string parentReadme = Path.Combine(parent.FullName, "README.md");
                if (seen.Add(parentReadme))
                    yield return parentReadme;
            }
        }
    }
}
