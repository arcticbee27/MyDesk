using System.Globalization;

namespace MyDesk;

internal static class DocumentPages
{
    public static int[] Parse(string input, int pageCount)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new FormatException(Loc.Get("Str_Doc_ErrEnterPages"));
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
                _ => throw new FormatException(Loc.Get("Str_Doc_ErrPageFormat"))
            };
            if (last < first)
            {
                throw new FormatException(Loc.Get("Str_Doc_ErrPageRangeOrder"));
            }

            pages.UnionWith(Enumerable.Range(first, last - first + 1));
        }

        return [.. pages];
    }

    private static int ReadPage(string text, int pageCount)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int page))
        {
            throw new FormatException(Loc.Get("Str_Doc_ErrPageFormat"));
        }
        if (page < 1 || page > pageCount)
        {
            throw new FormatException(Loc.Format("Str_Doc_ErrPageBoundsFormat", pageCount));
        }

        return page;
    }
}
