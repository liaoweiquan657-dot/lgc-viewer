using System.Text;

namespace LgcViewer.Core;

public sealed record OcrTextPage(string SourceName, int PageNumber, string Text);

public static class OcrTextDocument
{
    public static string ComposePlainText(IReadOnlyList<OcrTextPage> pages, bool includeHeaders)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (var index = 0; index < pages.Count; index++)
        {
            var page = pages[index] ?? throw new ArgumentException("OCR page cannot be null.", nameof(pages));
            ArgumentException.ThrowIfNullOrWhiteSpace(page.SourceName);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page.PageNumber);
            if (index > 0)
            {
                builder.AppendLine();
            }

            if (includeHeaders)
            {
                builder.Append("===== ")
                    .Append(page.SourceName)
                    .Append(" · 第 ")
                    .Append(page.PageNumber)
                    .AppendLine(" 页 =====");
            }

            builder.Append(NormalizeText(page.Text));
        }

        return builder.ToString();
    }

    public static int CountVisibleCharacters(IEnumerable<OcrTextPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return pages.Sum(page => page.Text.Count(character => !char.IsWhiteSpace(character)));
    }

    private static string NormalizeText(string? text) =>
        (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
}
