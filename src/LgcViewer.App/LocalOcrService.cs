using System.IO;
using System.Globalization;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using LgcViewer.Core;
using LgcViewer.Pdf;
using RapidOcrNet;
using TesseractOCR;
using TesseractOCR.Enums;
using TesseractOCR.Renderers;

namespace LgcViewer.App;

internal enum LocalOcrLanguage
{
    ChineseEnglish,
    ChineseSimplified,
    English
}

internal sealed record LocalOcrOptions(
    LocalOcrLanguage Language,
    string? PageRange,
    string? PdfPassword,
    bool EnhanceScans);

internal sealed record LocalOcrProgress(int Completed, int Total, string Message);

internal sealed record LocalOcrPageResult(
    string SourcePath,
    int SourcePageNumber,
    string PreviewPath,
    int PixelWidth,
    int PixelHeight,
    string Text,
    string TsvText,
    float MeanConfidence,
    IReadOnlyList<OcrDetectedTable> Tables)
{
    public string SourceName => Path.GetFileName(SourcePath);
    public string DisplayName => string.Equals(Path.GetExtension(SourcePath), ".pdf", StringComparison.OrdinalIgnoreCase)
        ? $"{SourceName} · 第 {SourcePageNumber} 页"
        : SourceName;
}

internal sealed class LocalOcrDocumentResult : IDisposable
{
    public LocalOcrDocumentResult(
        string workingDirectory,
        string languageCode,
        IReadOnlyList<LocalOcrPageResult> pages)
    {
        WorkingDirectory = workingDirectory;
        LanguageCode = languageCode;
        Pages = pages;
    }

    public string WorkingDirectory { get; }
    public string LanguageCode { get; }
    public IReadOnlyList<LocalOcrPageResult> Pages { get; }
    public int VisibleCharacterCount => OcrTextDocument.CountVisibleCharacters(
        Pages.Select(page => new OcrTextPage(page.SourceName, page.SourcePageNumber, page.Text)));
    public float MeanConfidence => Pages.Count == 0 ? 0 : Pages.Average(page => page.MeanConfidence);
    public int TotalTableCount => Pages.Sum(page => page.Tables.Count);

    public string ComposePlainText(bool includeHeaders = true) => OcrTextDocument.ComposePlainText(
        Pages.Select(page => new OcrTextPage(page.SourceName, page.SourcePageNumber, page.Text)).ToArray(),
        includeHeaders);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(WorkingDirectory))
            {
                Directory.Delete(WorkingDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class LocalOcrService
{
    private const int PdfRenderMaximumWidth = 2400;
    private const int PdfRenderMaximumHeight = 3400;
    private const long LayoutAlternativeMaximumPixels = 4_000_000;
    private readonly string _dataPath;
    private readonly string _rapidDataPath;

    public LocalOcrService(string? dataPath = null)
    {
        _dataPath = Path.GetFullPath(dataPath ?? Path.Combine(AppContext.BaseDirectory, "OcrData", "tessdata"));
        _rapidDataPath = Path.Combine(Path.GetDirectoryName(_dataPath)!, "rapidocr");
    }

    public string DataPath => _dataPath;
    public IReadOnlyList<string> RapidModelPaths => GetRapidModelPaths();

    public void ValidateRuntime()
    {
        foreach (var requiredName in new[] { "chi_sim.traineddata", "eng.traineddata", "pdf.ttf" })
        {
            var path = Path.Combine(_dataPath, requiredName);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                throw new FileNotFoundException($"本地 OCR 数据缺失：{requiredName}", path);
            }
        }

        foreach (var requiredPath in GetRapidModelPaths())
        {
            if (!File.Exists(requiredPath) || new FileInfo(requiredPath).Length == 0)
            {
                throw new FileNotFoundException($"高精度本地 OCR 模型缺失：{Path.GetFileName(requiredPath)}", requiredPath);
            }
        }
    }

    public Task<LocalOcrDocumentResult> RecognizeAsync(
        IReadOnlyList<string> sourcePaths,
        LocalOcrOptions options,
        IProgress<LocalOcrProgress>? progress,
        CancellationToken cancellationToken) => Task.Run(
        () => Recognize(sourcePaths, options, progress, cancellationToken),
        cancellationToken);

    public Task ExportSearchablePdfAsync(
        LocalOcrDocumentResult document,
        string outputPath,
        IProgress<LocalOcrProgress>? progress,
        CancellationToken cancellationToken) => Task.Run(() =>
        ExportSearchablePdf(document, outputPath, progress, cancellationToken), cancellationToken);

    private LocalOcrDocumentResult Recognize(
        IReadOnlyList<string> sourcePaths,
        LocalOcrOptions options,
        IProgress<LocalOcrProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        if (sourcePaths.Count == 0)
        {
            throw new ArgumentException("请至少添加一张图片或一个 PDF。", nameof(sourcePaths));
        }

        ValidateRuntime();
        var fullPaths = sourcePaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (fullPaths.Any(path => !File.Exists(path)))
        {
            throw new FileNotFoundException("OCR 输入文件不存在。", fullPaths.First(path => !File.Exists(path)));
        }

        var pdfPaths = fullPaths.Where(IsPdf).ToArray();
        if (pdfPaths.Length > 0 && fullPaths.Length > 1)
        {
            throw new ArgumentException("PDF OCR 当前一次处理一个 PDF；图片 OCR 可一次添加多张。", nameof(sourcePaths));
        }

        if (fullPaths.Any(path => !IsPdf(path) && !ImageFileCatalog.IsSupported(path)))
        {
            throw new NotSupportedException("输入中包含尚未支持的图片格式。");
        }

        var workingDirectory = Path.Combine(Path.GetTempPath(), $"lgc-ocr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            var preparedPages = IsPdf(fullPaths[0])
                ? PreparePdfPages(fullPaths[0], options, workingDirectory, progress, cancellationToken)
                : PrepareImagePages(fullPaths, options, workingDirectory, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var languageCode = GetLanguageCode(options.Language);
            using var engine = CreateEngine(languageCode);
            using var chineseEngine = options.Language == LocalOcrLanguage.ChineseEnglish
                ? CreateEngine("chi_sim")
                : null;
            using var rapidOcr = CreateRapidOcr();
            var results = new List<LocalOcrPageResult>(preparedPages.Count);
            for (var index = 0; index < preparedPages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var prepared = preparedPages[index];
                progress?.Report(new LocalOcrProgress(index, preparedPages.Count, $"正在识别 {prepared.DisplayName}"));
                var selection = RecognizePreparedPage(
                    engine,
                    chineseEngine,
                    rapidOcr,
                    prepared,
                    options.EnhanceScans,
                    cancellationToken);
                results.Add(new LocalOcrPageResult(
                    prepared.SourcePath,
                    prepared.SourcePageNumber,
                    prepared.PreviewPath,
                    prepared.PixelWidth,
                    prepared.PixelHeight,
                    selection.Text,
                    selection.TsvText,
                    selection.MeanConfidence,
                    selection.Tables));
                progress?.Report(new LocalOcrProgress(index + 1, preparedPages.Count, $"已识别 {prepared.DisplayName}"));
            }

            return new LocalOcrDocumentResult(workingDirectory, languageCode, results);
        }
        catch
        {
            try
            {
                Directory.Delete(workingDirectory, recursive: true);
            }
            catch
            {
            }

            throw;
        }
    }

    private static OcrRecognitionSelection RecognizePreparedPage(
        Engine engine,
        Engine? chineseEngine,
        RapidOcr rapidOcr,
        PreparedOcrPage prepared,
        bool enhanceScans,
        CancellationToken cancellationToken)
    {
        var candidates = new List<OcrRecognitionCandidate>
        {
            ProcessCandidate(engine, prepared, prepared.PreviewPath, PageSegMode.Auto, "original-auto")
        };
        cancellationToken.ThrowIfCancellationRequested();

        if (enhanceScans && prepared.EnhancedPath is not null)
        {
            candidates.Add(ProcessCandidate(
                engine,
                prepared,
                prepared.EnhancedPath,
                PageSegMode.Auto,
                "enhanced-auto"));
            cancellationToken.ThrowIfCancellationRequested();
        }

        var tesseractSelection = OcrRecognitionSelector.Select(
            candidates,
            prepared.PixelWidth,
            prepared.PixelHeight,
            mergeComplementaryLines: false);
        var rapidSelection = ProcessRapidCandidate(rapidOcr, prepared.PreviewPath);
        if (!string.IsNullOrWhiteSpace(rapidSelection.Text))
        {
            return new OcrRecognitionSelection(
                rapidSelection.Text,
                rapidSelection.TsvText,
                rapidSelection.MeanConfidence,
                tesseractSelection.Tables,
                "rapidocr-v6-small",
                MergedLines: false);
        }

        var useLayoutAlternatives = enhanceScans &&
            (long)prepared.PixelWidth * prepared.PixelHeight <= LayoutAlternativeMaximumPixels;
        if (useLayoutAlternatives)
        {
            candidates.Add(ProcessCandidate(
                engine,
                prepared,
                prepared.PreviewPath,
                PageSegMode.SingleColumn,
                "original-single-column"));
            cancellationToken.ThrowIfCancellationRequested();

            if (chineseEngine is not null)
            {
                candidates.Add(ProcessCandidate(
                    chineseEngine,
                    prepared,
                    prepared.PreviewPath,
                    PageSegMode.SingleColumn,
                    "original-single-column-chinese"));
            }
        }

        return OcrRecognitionSelector.Select(
            candidates,
            prepared.PixelWidth,
            prepared.PixelHeight,
            mergeComplementaryLines: useLayoutAlternatives);
    }

    private static (string Text, string TsvText, float MeanConfidence) ProcessRapidCandidate(
        RapidOcr rapidOcr,
        string imagePath)
    {
        var result = rapidOcr.Detect(imagePath, RapidOcrOptions.PPOCRv6 with
        {
            DoAngle = false,
            TextScore = 0.45f,
            ReturnWordBox = true
        });
        var scores = result.TextBlocks
            .Where(block => block.CharScores is { Length: > 0 })
            .SelectMany(block => block.CharScores!)
            .ToArray();
        var confidence = scores.Length == 0 ? 0f : scores.Average();
        return (NormalizeRapidText(result.StrRes), CreateRapidTsv(result.TextBlocks), confidence);
    }

    private static string CreateRapidTsv(IEnumerable<TextBlock> blocks)
    {
        var builder = new StringBuilder("level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n");
        var blockNumber = 0;
        foreach (var block in blocks)
        {
            var text = NormalizeRapidText(block.Text).Replace('\t', ' ').Replace('\n', ' ').Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            blockNumber++;
            var left = (int)MathF.Floor(block.BoxPoints.Min(point => point.X));
            var top = (int)MathF.Floor(block.BoxPoints.Min(point => point.Y));
            var right = (int)MathF.Ceiling(block.BoxPoints.Max(point => point.X));
            var bottom = (int)MathF.Ceiling(block.BoxPoints.Max(point => point.Y));
            var confidence = block.CharScores is { Length: > 0 }
                ? block.CharScores.Average() * 100f
                : 0f;
            builder.Append("5\t1\t")
                .Append(blockNumber).Append("\t1\t1\t1\t")
                .Append(left).Append('\t')
                .Append(top).Append('\t')
                .Append(Math.Max(0, right - left)).Append('\t')
                .Append(Math.Max(0, bottom - top)).Append('\t')
                .Append(confidence.ToString("0.00", CultureInfo.InvariantCulture)).Append('\t')
                .Append(text)
                .Append('\n');
        }

        return builder.ToString();
    }

    private static string NormalizeRapidText(string? text)
    {
        var lines = (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line is not ("O" or "〇" or "○" or "●" or "◯"))
            .Select(line =>
            {
                if (line.Length >= 2 && line[0] is 'O' or '0' or '〇' or '○' or '●' or '◯' &&
                    line.Skip(1).Any(character => character is >= '\u3400' and <= '\u9FFF'))
                {
                    return "○ " + line[1..].TrimStart();
                }

                return line;
            });
        return string.Join('\n', lines);
    }

    private static OcrRecognitionCandidate ProcessCandidate(
        Engine engine,
        PreparedOcrPage prepared,
        string imagePath,
        PageSegMode pageSegMode,
        string name)
    {
        using var image = TesseractOCR.Pix.Image.LoadFromFile(imagePath);
        using var page = engine.Process(image, prepared.DisplayName, pageSegMode);
        var text = page.Text.Trim();
        var tsvText = page.TsvText;
        return new OcrRecognitionCandidate(
            name,
            text,
            tsvText,
            page.MeanConfidence,
            OcrTableDetector.Detect(tsvText, prepared.PixelWidth, prepared.PixelHeight));
    }

    private IReadOnlyList<PreparedOcrPage> PrepareImagePages(
        IReadOnlyList<string> paths,
        LocalOcrOptions options,
        string workingDirectory,
        IProgress<LocalOcrProgress>? progress,
        CancellationToken cancellationToken)
    {
        var normalizedDirectory = Path.Combine(workingDirectory, "pages");
        progress?.Report(new LocalOcrProgress(0, paths.Count, "正在本机解码图片"));
        var normalizedPaths = ImagePngNormalizer.NormalizeMany(paths, normalizedDirectory);
        var pages = new List<PreparedOcrPage>(paths.Count);
        for (var index = 0; index < paths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? enhancedPath = null;
            if (options.EnhanceScans)
            {
                enhancedPath = Path.Combine(normalizedDirectory, $"{index + 1:0000}_enhanced.png");
                File.Copy(normalizedPaths[index], enhancedPath, overwrite: true);
                EnhanceForOcr(enhancedPath);
            }

            var dimensions = ReadDimensions(normalizedPaths[index]);
            pages.Add(new PreparedOcrPage(
                paths[index],
                1,
                normalizedPaths[index],
                enhancedPath,
                dimensions.Width,
                dimensions.Height));
        }

        return pages;
    }

    private IReadOnlyList<PreparedOcrPage> PreparePdfPages(
        string path,
        LocalOcrOptions options,
        string workingDirectory,
        IProgress<LocalOcrProgress>? progress,
        CancellationToken cancellationToken)
    {
        var renderer = new PdfPreviewRenderer();
        var pageCount = renderer.GetPageCount(path, options.PdfPassword);
        var selectedPages = PdfPageRange.Parse(options.PageRange, pageCount);
        if (selectedPages.Count == 0)
        {
            throw new ArgumentException("页码范围没有选中任何 PDF 页面。", nameof(options));
        }

        var pagesDirectory = Path.Combine(workingDirectory, "pages");
        Directory.CreateDirectory(pagesDirectory);
        var pages = new List<PreparedOcrPage>(selectedPages.Count);
        for (var index = 0; index < selectedPages.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageNumber = selectedPages[index];
            progress?.Report(new LocalOcrProgress(index, selectedPages.Count, $"正在渲染 PDF 第 {pageNumber} 页"));
            var rendered = renderer.Render(
                path,
                pageNumber - 1,
                PdfRenderMaximumWidth,
                PdfRenderMaximumHeight,
                options.PdfPassword);
            var outputPath = Path.Combine(pagesDirectory, $"{index + 1:0000}_page_{pageNumber}.png");
            SaveRenderedPdfPage(rendered, outputPath);
            string? enhancedPath = null;
            if (options.EnhanceScans)
            {
                enhancedPath = Path.Combine(pagesDirectory, $"{index + 1:0000}_page_{pageNumber}_enhanced.png");
                File.Copy(outputPath, enhancedPath, overwrite: true);
                EnhanceForOcr(enhancedPath);
            }

            var dimensions = ReadDimensions(outputPath);
            pages.Add(new PreparedOcrPage(path, pageNumber, outputPath, enhancedPath, dimensions.Width, dimensions.Height));
        }

        return pages;
    }

    private void ExportSearchablePdf(
        LocalOcrDocumentResult document,
        string outputPath,
        IProgress<LocalOcrProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (document.Pages.Count == 0)
        {
            throw new ArgumentException("没有可导出的 OCR 页面。", nameof(document));
        }

        ValidateRuntime();
        var fullOutputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        if (File.Exists(fullOutputPath))
        {
            File.Delete(fullOutputPath);
        }

        var outputBase = Path.Combine(
            Path.GetDirectoryName(fullOutputPath)!,
            Path.GetFileNameWithoutExtension(fullOutputPath));
        using var engine = CreateEngine(document.LanguageCode);
        using var renderer = Result.CreatePdfRenderer(outputBase, _dataPath, textonly: false);
        using (renderer.BeginDocument(Path.GetFileNameWithoutExtension(fullOutputPath)))
        {
            for (var index = 0; index < document.Pages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = document.Pages[index];
                progress?.Report(new LocalOcrProgress(index, document.Pages.Count, $"正在生成可搜索 PDF：{item.DisplayName}"));
                using var image = TesseractOCR.Pix.Image.LoadFromFile(item.PreviewPath);
                using var page = engine.Process(image, item.DisplayName, PageSegMode.Auto);
                if (!renderer.AddPage(page))
                {
                    throw new InvalidOperationException($"无法写入可搜索 PDF：{item.DisplayName}");
                }
            }
        }

        var rendererPath = outputBase + ".pdf";
        if (!File.Exists(rendererPath) || new FileInfo(rendererPath).Length == 0)
        {
            throw new InvalidOperationException("Tesseract 未生成可搜索 PDF。");
        }

        if (!string.Equals(rendererPath, fullOutputPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(rendererPath, fullOutputPath, overwrite: true);
        }

        progress?.Report(new LocalOcrProgress(document.Pages.Count, document.Pages.Count, "可搜索 PDF 已保存"));
    }

    private Engine CreateEngine(string languageCode)
    {
        var engine = new Engine(_dataPath, languageCode, EngineMode.LstmOnly)
        {
            DefaultPageSegMode = PageSegMode.Auto
        };
        engine.SetVariable("user_defined_dpi", 300);
        engine.SetVariable("preserve_interword_spaces", 1);
        return engine;
    }

    private RapidOcr CreateRapidOcr()
    {
        var modelPaths = GetRapidModelPaths();
        var modelSet = RapidOcrModelSet.PPOCRv6Small with
        {
            ClsModelPath = modelPaths[0],
            DetModelPath = modelPaths[1],
            RecModelPath = modelPaths[2],
            KeysPath = modelPaths[3]
        };
        var rapidOcr = new RapidOcr();
        rapidOcr.InitModels(modelSet);
        return rapidOcr;
    }

    private string[] GetRapidModelPaths() =>
    [
        Path.Combine(_rapidDataPath, "v5", "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
        Path.Combine(_rapidDataPath, "v6", "PP-OCRv6_det_small.onnx"),
        Path.Combine(_rapidDataPath, "v6", "PP-OCRv6_rec_small.onnx"),
        Path.Combine(_rapidDataPath, "v6", "ppocrv6_small_dict.txt")
    ];

    private static string GetLanguageCode(LocalOcrLanguage language) => language switch
    {
        LocalOcrLanguage.ChineseSimplified => "chi_sim",
        LocalOcrLanguage.English => "eng",
        _ => "chi_sim+eng"
    };

    private static bool IsPdf(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private static void SaveRenderedPdfPage(RenderedPdfPage rendered, string outputPath)
    {
        var bitmap = BitmapSource.Create(
            rendered.Width,
            rendered.Height,
            300,
            300,
            PixelFormats.Bgra32,
            null,
            rendered.BgraPixels,
            rendered.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(outputPath);
        encoder.Save(output);
    }

    private static void EnhanceForOcr(string path)
    {
        using var image = new MagickImage(path);
        image.ColorSpace = ColorSpace.Gray;
        image.AutoLevel();
        image.Sharpen(0, 0.8);
        image.Strip();
        image.Format = MagickFormat.Png;
        image.Write(path);
    }

    private static (int Width, int Height) ReadDimensions(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        return (decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight);
    }

    private sealed record PreparedOcrPage(
        string SourcePath,
        int SourcePageNumber,
        string PreviewPath,
        string? EnhancedPath,
        int PixelWidth,
        int PixelHeight)
    {
        public string DisplayName => IsPdf(SourcePath)
            ? $"{Path.GetFileName(SourcePath)} · 第 {SourcePageNumber} 页"
            : Path.GetFileName(SourcePath);
    }
}
