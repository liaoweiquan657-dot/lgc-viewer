using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace LgcViewer.Pdf;

public sealed class PdfPageManagerService
{
    public PdfPageManagementResult Export(
        IReadOnlyList<PdfManagedPage> pages,
        string outputPath)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (pages.Count == 0)
        {
            throw new ArgumentException("At least one page is required.", nameof(pages));
        }

        var normalizedPages = pages.Select(NormalizePage).ToArray();
        var fullOutputPath = Path.GetFullPath(outputPath);
        if (normalizedPages.Any(page =>
            string.Equals(page.SourcePath, fullOutputPath, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("The output PDF cannot overwrite a source document.");
        }

        var outputDirectory = Path.GetDirectoryName(fullOutputPath)
            ?? throw new InvalidOperationException("The output path has no parent directory.");
        Directory.CreateDirectory(outputDirectory);
        var temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(fullOutputPath)}.{Guid.NewGuid():N}.tmp");

        var sources = new Dictionary<SourceKey, PdfDocument>();
        try
        {
            using var output = new PdfDocument();
            output.Info.Title = "LGC PDF 页面管理";
            foreach (var planPage in normalizedPages)
            {
                var key = new SourceKey(planPage.SourcePath, planPage.Password ?? string.Empty);
                if (!sources.TryGetValue(key, out var source))
                {
                    source = OpenSource(planPage.SourcePath, planPage.Password);
                    sources.Add(key, source);
                }

                if (planPage.SourcePageNumber > source.PageCount)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(pages),
                        planPage.SourcePageNumber,
                        $"Page {planPage.SourcePageNumber} is outside {Path.GetFileName(planPage.SourcePath)}.");
                }

                var imported = output.AddPage(source.Pages[planPage.SourcePageNumber - 1]);
                imported.Rotate = NormalizeRotation(imported.Rotate + planPage.Rotation);
            }

            var outputPageCount = output.PageCount;
            output.Save(temporaryPath);
            File.Move(temporaryPath, fullOutputPath, overwrite: true);
            return new PdfPageManagementResult(
                fullOutputPath,
                normalizedPages.Select(page => page.SourcePath).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                outputPageCount);
        }
        finally
        {
            foreach (var source in sources.Values)
            {
                source.Dispose();
            }

            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public PdfSplitResult Split(
        IReadOnlyList<PdfManagedPage> pages,
        string outputDirectory,
        string filePrefix = "page")
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (pages.Count == 0)
        {
            throw new ArgumentException("At least one page is required.", nameof(pages));
        }

        var fullDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullDirectory);
        var safePrefix = SanitizeFilePrefix(filePrefix);
        var outputs = new List<string>(pages.Count);
        for (var index = 0; index < pages.Count; index++)
        {
            var outputPath = Path.Combine(fullDirectory, $"{safePrefix}_{index + 1:D3}.pdf");
            Export([pages[index]], outputPath);
            outputs.Add(outputPath);
        }

        return new PdfSplitResult(fullDirectory, outputs);
    }

    public static int NormalizeRotation(int rotation)
    {
        if (rotation % 90 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rotation), "Rotation must be a multiple of 90 degrees.");
        }

        return ((rotation % 360) + 360) % 360;
    }

    public static string SanitizeFilePrefix(string? prefix)
    {
        var fallback = string.IsNullOrWhiteSpace(prefix) ? "page" : prefix.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(fallback.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        return string.IsNullOrWhiteSpace(sanitized) ? "page" : sanitized;
    }

    private static PdfManagedPage NormalizePage(PdfManagedPage page)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(page.SourcePath);
        if (page.SourcePageNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(page.SourcePageNumber));
        }

        var fullPath = Path.GetFullPath(page.SourcePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Source PDF was not found.", fullPath);
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Source file must be a PDF.", nameof(page));
        }

        return page with
        {
            SourcePath = fullPath,
            Rotation = NormalizeRotation(page.Rotation)
        };
    }

    private static PdfDocument OpenSource(string path, string? password) =>
        string.IsNullOrEmpty(password)
            ? PdfReader.Open(path, PdfDocumentOpenMode.Import)
            : PdfReader.Open(path, password, PdfDocumentOpenMode.Import);

    private readonly record struct SourceKey(string Path, string Password);
}
