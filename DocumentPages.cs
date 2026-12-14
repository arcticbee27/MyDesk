using System.Globalization;

namespace MyDesk;

internal static class DocumentPages
{
    public static int[] Parse(string input, int pageCount)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new FormatException("请输入要提取的页码。");
        }

        var pages = new SortedSet<int>();
        foreach (string part in input.Split([',', '，', '、']))
        {
            string[] limits = part.Split(['-', '－', '–', '—'], StringSplitOptions.TrimEntries);
            int first = ReadPage(limits[0], pageCount);
            int last = limits.Length switch
            {
                1 => first,
                2 => ReadPage(limits[1], pageCount),
                _ => throw new FormatException("请使用单页或页码范围，例如 1,3-5。")
            };
            if (last < first)
            {
                throw new FormatException("页码范围的起始页应小于或等于结束页。");
            }

            pages.UnionWith(Enumerable.Range(first, last - first + 1));
        }

        return [.. pages];
    }

    private static int ReadPage(string text, int pageCount)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int page))
        {
            throw new FormatException("请使用单页或页码范围，例如 1,3-5。");
        }
        if (page < 1 || page > pageCount)
        {
            throw new FormatException($"页码应在 1 到 {pageCount} 之间。");
        }

        return page;
    }
}
