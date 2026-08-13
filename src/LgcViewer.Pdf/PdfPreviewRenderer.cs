using Docnet.Core;
using Docnet.Core.Models;

namespace LgcViewer.Pdf;

public sealed class PdfPreviewRenderer
{
    public int GetPageCount(string path, string? password = null)
    {
        using var reader = string.IsNullOrEmpty(password)
            ? DocLib.Instance.GetDocReader(path, new PageDimensions(1, 1))
            : DocLib.Instance.GetDocReader(path, password, new PageDimensions(1, 1));
        return reader.GetPageCount();
    }

    public RenderedPdfPage Render(
        string path,
        int zeroBasedPageIndex,
        int maximumWidth,
        int maximumHeight,
        string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(zeroBasedPageIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumHeight);

        var smallerDimension = Math.Min(maximumWidth, maximumHeight);
        var largerDimension = Math.Max(maximumWidth, maximumHeight);
        using var reader = string.IsNullOrEmpty(password)
            ? DocLib.Instance.GetDocReader(path, new PageDimensions(smallerDimension, largerDimension))
            : DocLib.Instance.GetDocReader(path, password, new PageDimensions(smallerDimension, largerDimension));
        if (zeroBasedPageIndex >= reader.GetPageCount())
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedPageIndex));
        }

        using var page = reader.GetPageReader(zeroBasedPageIndex);
        return new RenderedPdfPage(page.GetPageWidth(), page.GetPageHeight(), page.GetImage());
    }
}
