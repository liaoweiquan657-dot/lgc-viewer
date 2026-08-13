using System.Globalization;

namespace LgcViewer.Pdf;

public static class PdfPageRange
{
    public static IReadOnlyList<int> Parse(
        string? expression,
        int pageCount,
        bool oddOnly = false,
        bool evenOnly = false,
        bool reverse = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageCount);
        if (oddOnly && evenOnly)
        {
            throw new ArgumentException("Cannot select odd-only and even-only pages together.");
        }

        var selected = new List<int>();
        var seen = new HashSet<int>();
        var normalized = string.IsNullOrWhiteSpace(expression) ? $"1-{pageCount}" : expression;
        foreach (var rawPart in normalized.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryParseSingle(rawPart, pageCount, out var single))
            {
                Add(single);
                continue;
            }

            var dash = rawPart.IndexOf('-');
            if (dash <= 0 || dash == rawPart.Length - 1 || rawPart.IndexOf('-', dash + 1) >= 0)
            {
                throw new FormatException($"Invalid page range segment: {rawPart}");
            }

            var start = ParsePage(rawPart[..dash], pageCount);
            var end = ParsePage(rawPart[(dash + 1)..], pageCount);
            var step = start <= end ? 1 : -1;
            for (var page = start; ; page += step)
            {
                Add(page);
                if (page == end)
                {
                    break;
                }
            }
        }

        if (reverse)
        {
            selected.Reverse();
        }

        return selected;

        void Add(int page)
        {
            if ((oddOnly && page % 2 == 0) || (evenOnly && page % 2 != 0))
            {
                return;
            }

            if (seen.Add(page))
            {
                selected.Add(page);
            }
        }
    }

    private static bool TryParseSingle(string value, int pageCount, out int page)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out page))
        {
            return false;
        }

        ValidatePage(page, pageCount);
        return true;
    }

    private static int ParsePage(string value, int pageCount)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var page))
        {
            throw new FormatException($"Invalid page number: {value}");
        }

        ValidatePage(page, pageCount);
        return page;
    }

    private static void ValidatePage(int page, int pageCount)
    {
        if (page < 1 || page > pageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(page), page, $"Page must be between 1 and {pageCount}.");
        }
    }
}
