using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;
using System.Globalization;

namespace LgcViewer.Pdf;

public sealed class PdfDocumentToolService
{
    private static readonly object FontLock = new();
    private static bool _fontConfigured;
    private readonly PdfPreviewRenderer _renderer = new();

    public PdfDocumentToolResult Export(
        string sourcePath,
        string outputPath,
        IReadOnlyList<PdfMarkup> markups,
        PdfCompressionOptions options,
        string? password = null,
        IReadOnlyList<PdfTextEdit>? textEdits = null,
        IReadOnlyList<PdfExistingAnnotationChange>? existingAnnotationChanges = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(markups);
        ArgumentNullException.ThrowIfNull(options);

        var source = Path.GetFullPath(sourcePath);
        var output = Path.GetFullPath(outputPath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("Source PDF was not found.", source);
        }
        if (!string.Equals(Path.GetExtension(source), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Source file must be a PDF.", nameof(sourcePath));
        }
        if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The output PDF cannot overwrite the source document.");
        }

        var normalizedOptions = NormalizeOptions(options);
        using var input = OpenSource(source, password);
        var normalizedMarkups = markups.Select(markup => NormalizeMarkup(markup, input.PageCount)).ToArray();
        var normalizedTextEdits = (textEdits ?? [])
            .Select(edit => NormalizeTextEdit(edit, input.PageCount))
            .ToArray();
        var normalizedAnnotationChanges = (existingAnnotationChanges ?? [])
            .Select(change => NormalizeExistingAnnotationChange(change, input.PageCount))
            .ToArray();
        var markupsByPage = normalizedMarkups
            .GroupBy(markup => markup.PageNumber)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<PdfMarkup>)group.ToArray());
        var textEditsByPage = normalizedTextEdits
            .GroupBy(edit => edit.PageNumber)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<PdfTextEdit>)group.ToArray());

        var outputDirectory = Path.GetDirectoryName(output)
            ?? throw new InvalidOperationException("The output path has no parent directory.");
        Directory.CreateDirectory(outputDirectory);
        var temporary = Path.Combine(outputDirectory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        var editedSourceTemporary = Path.Combine(outputDirectory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.edited.pdf");
        var sourceHash = ComputeSha256(source);
        try
        {
            using var document = CreateOutputDocument();
            document.Info.Title = "LGC PDF 内容编辑、批注与压缩";
            var replacementCount = 0;
            if (normalizedOptions.Mode == PdfCompressionMode.Lossless)
            {
                replacementCount = ExportLossless(input, document, markupsByPage, textEditsByPage, normalizedAnnotationChanges);
            }
            else
            {
                if (normalizedAnnotationChanges.Length > 0)
                {
                    throw new InvalidOperationException("Editing existing PDF annotations requires lossless vector output.");
                }
                var renderSource = source;
                var renderPassword = password;
                if (normalizedTextEdits.Length > 0)
                {
                    replacementCount = CreateEditedSourceCopy(input, editedSourceTemporary, textEditsByPage);
                    renderSource = editedSourceTemporary;
                    renderPassword = null;
                }
                ExportRasterized(renderSource, renderPassword, input, document, markupsByPage, normalizedOptions);
            }

            var outputPageCount = document.PageCount;
            document.Save(temporary);
            File.Move(temporary, output, overwrite: true);
            return new PdfDocumentToolResult(
                output,
                outputPageCount,
                normalizedMarkups.Length,
                normalizedOptions.Mode,
                new FileInfo(source).Length,
                new FileInfo(output).Length,
                normalizedOptions.Mode == PdfCompressionMode.Lossless,
                string.Equals(sourceHash, ComputeSha256(source), StringComparison.Ordinal),
                normalizedTextEdits.Length,
                replacementCount);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
            if (File.Exists(editedSourceTemporary))
            {
                File.Delete(editedSourceTemporary);
            }
        }
    }

    public static PdfCompressionOptions NormalizeOptions(PdfCompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (defaultDpi, defaultQuality) = options.Mode switch
        {
            PdfCompressionMode.Lossless => (150, 90),
            PdfCompressionMode.Balanced => (150, 72),
            PdfCompressionMode.SmallSize => (110, 52),
            _ => throw new ArgumentOutOfRangeException(nameof(options.Mode))
        };
        var dpi = options.Dpi <= 0 ? defaultDpi : options.Dpi;
        var quality = options.JpegQuality <= 0 ? defaultQuality : options.JpegQuality;
        if (dpi is < 72 or > 300)
        {
            throw new ArgumentOutOfRangeException(nameof(options.Dpi), "DPI must be between 72 and 300.");
        }
        if (quality is < 20 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(options.JpegQuality), "JPEG quality must be between 20 and 100.");
        }
        return options with { Dpi = dpi, JpegQuality = quality };
    }

    public IReadOnlyList<PdfExistingAnnotation> ReadEditableAnnotations(string sourcePath, string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("Source PDF was not found.", source);
        }

        using var document = OpenSource(source, password);
        var result = new List<PdfExistingAnnotation>();
        for (var pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            for (var annotationIndex = 0; annotationIndex < page.Annotations.Count; annotationIndex++)
            {
                var annotation = page.Annotations[annotationIndex];
                var subtype = annotation.Elements.GetName("/Subtype");
                if (!TryMapAnnotationKind(subtype, out var kind))
                {
                    continue;
                }

                var rectangle = annotation.Rectangle;
                var left = Math.Min(rectangle.X1, rectangle.X2);
                var right = Math.Max(rectangle.X1, rectangle.X2);
                var bottom = Math.Min(rectangle.Y1, rectangle.Y2);
                var top = Math.Max(rectangle.Y1, rectangle.Y2);
                var pageWidth = Math.Max(1, page.Width.Point);
                var pageHeight = Math.Max(1, page.Height.Point);
                var x = Math.Clamp(left / pageWidth, 0, 0.999999);
                var y = Math.Clamp((pageHeight - top) / pageHeight, 0, 0.999999);
                var width = Math.Clamp((right - left) / pageWidth, 0.000001, 1 - x);
                var height = Math.Clamp((top - bottom) / pageHeight, 0.000001, 1 - y);
                var opacity = annotation.Opacity;
                if (!double.IsFinite(opacity) || opacity < 0.05)
                {
                    opacity = 0.9;
                }

                var linkTarget = kind == PdfMarkupKind.Link ? ReadLinkTarget(annotation) : string.Empty;
                if (kind == PdfMarkupKind.Link && string.IsNullOrWhiteSpace(linkTarget))
                {
                    continue;
                }
                var pathData = kind == PdfMarkupKind.Freehand
                    ? ReadInkPath(annotation, page, left, top, right - left, top - bottom)
                    : string.Empty;
                var markup = new PdfMarkup(
                    pageIndex + 1,
                    kind,
                    x,
                    y,
                    width,
                    height,
                    annotation.Contents ?? string.Empty,
                    ReadColorHex(annotation),
                    Math.Clamp(opacity, 0.05, 1),
                    2,
                    14,
                    LinkTarget: linkTarget,
                    PathData: pathData);
                result.Add(new PdfExistingAnnotation(
                    pageIndex + 1,
                    annotationIndex,
                    subtype,
                    markup,
                    annotation.Title ?? string.Empty,
                    annotation.Subject ?? string.Empty));
            }
        }
        return result;
    }

    public static PdfExistingAnnotationChange NormalizeExistingAnnotationChange(
        PdfExistingAnnotationChange change,
        int pageCount)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.PageNumber < 1 || change.PageNumber > pageCount || change.AnnotationIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(change));
        }
        if (string.IsNullOrWhiteSpace(change.Subtype) || change.Markup.PageNumber != change.PageNumber)
        {
            throw new ArgumentException("Existing annotation identity is invalid.", nameof(change));
        }
        return change with { Markup = NormalizeMarkup(change.Markup, pageCount) };
    }

    public static PdfMarkup NormalizeMarkup(PdfMarkup markup, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(markup);
        if (markup.PageNumber < 1 || markup.PageNumber > pageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(markup.PageNumber));
        }
        if (!double.IsFinite(markup.XRatio) || !double.IsFinite(markup.YRatio)
            || !double.IsFinite(markup.WidthRatio) || !double.IsFinite(markup.HeightRatio)
            || markup.XRatio < 0 || markup.YRatio < 0
            || markup.WidthRatio <= 0 || markup.HeightRatio <= 0
            || markup.XRatio + markup.WidthRatio > 1.000001
            || markup.YRatio + markup.HeightRatio > 1.000001)
        {
            throw new ArgumentOutOfRangeException(nameof(markup), "Markup geometry must stay inside the page.");
        }
        if (markup.Opacity is < 0.05 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(markup.Opacity));
        }
        if (markup.StrokeWidth is < 0.5 or > 20 || markup.FontSize is < 6 or > 96)
        {
            throw new ArgumentOutOfRangeException(nameof(markup), "Markup stroke or font size is outside the supported range.");
        }
        _ = ParseColor(markup.ColorHex, markup.Opacity);
        var text = markup.Text?.Trim() ?? string.Empty;
        var assetPath = markup.AssetPath?.Trim() ?? string.Empty;
        var linkTarget = markup.LinkTarget?.Trim() ?? string.Empty;
        var pathData = markup.PathData?.Trim() ?? string.Empty;
        if (markup.Kind == PdfMarkupKind.Image)
        {
            if (string.IsNullOrWhiteSpace(assetPath) || !File.Exists(assetPath))
            {
                throw new FileNotFoundException("Inserted PDF image was not found.", assetPath);
            }
            assetPath = Path.GetFullPath(assetPath);
        }
        if (markup.Kind == PdfMarkupKind.Link)
        {
            if (!Uri.TryCreate(linkTarget, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https" or "mailto"))
            {
                throw new ArgumentException("PDF link target must be an absolute HTTP, HTTPS, or mailto URI.", nameof(markup));
            }
        }
        if (markup.Kind == PdfMarkupKind.Freehand)
        {
            _ = ParseNormalizedPath(pathData);
        }
        if ((markup.Kind is PdfMarkupKind.ContentText or PdfMarkupKind.Stamp)
            && string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("This PDF content operation requires text.", nameof(markup));
        }
        return markup with { Text = text, AssetPath = assetPath, LinkTarget = linkTarget, PathData = pathData };
    }

    public static PdfTextEdit NormalizeTextEdit(PdfTextEdit edit, int pageCount)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (edit.PageNumber < 1 || edit.PageNumber > pageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(edit.PageNumber));
        }
        if (string.IsNullOrEmpty(edit.SearchText) || edit.SearchText.Length > 4096)
        {
            throw new ArgumentException("PDF text search value must contain 1 to 4096 characters.", nameof(edit));
        }
        if ((edit.ReplacementText ?? string.Empty).Length > 8192)
        {
            throw new ArgumentException("PDF replacement text is too long.", nameof(edit));
        }
        return edit with { ReplacementText = edit.ReplacementText ?? string.Empty };
    }

    public static IReadOnlyList<(double X, double Y)> ParseNormalizedPath(string pathData)
    {
        var points = (pathData ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.Split(',', StringSplitOptions.TrimEntries))
            .Select(parts =>
            {
                if (parts.Length != 2
                    || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                    || !double.IsFinite(x) || !double.IsFinite(y)
                    || x < 0 || x > 1 || y < 0 || y > 1)
                {
                    throw new FormatException("Freehand path points must use normalized x,y pairs.");
                }
                return (x, y);
            })
            .ToArray();
        if (points.Length < 2)
        {
            throw new FormatException("Freehand markup requires at least two path points.");
        }
        return points;
    }

    private static PdfDocument CreateOutputDocument()
    {
        var document = new PdfDocument();
        document.Options.CompressContentStreams = true;
        document.Options.NoCompression = false;
        document.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
        document.Options.EnableCcittCompressionForBilevelImages = true;
        document.Options.UseFlateDecoderForJpegImages = PdfUseFlateDecoderForJpegImages.Automatic;
        return document;
    }

    private static int ExportLossless(
        PdfDocument input,
        PdfDocument output,
        IReadOnlyDictionary<int, IReadOnlyList<PdfMarkup>> markupsByPage,
        IReadOnlyDictionary<int, IReadOnlyList<PdfTextEdit>> textEditsByPage,
        IReadOnlyList<PdfExistingAnnotationChange> annotationChanges)
    {
        var replacementCount = 0;
        for (var index = 0; index < input.PageCount; index++)
        {
            var page = output.AddPage(input.Pages[index]);
            ApplyExistingAnnotationChanges(
                page,
                annotationChanges.Where(change => change.PageNumber == index + 1).ToArray());
            if (textEditsByPage.TryGetValue(index + 1, out var edits))
            {
                replacementCount += ApplyTextEdits(page, edits);
            }
            if (markupsByPage.TryGetValue(index + 1, out var markups))
            {
                ApplyMarkups(page, markups);
            }
        }
        return replacementCount;
    }

    private static void ApplyExistingAnnotationChanges(
        PdfPage page,
        IReadOnlyList<PdfExistingAnnotationChange> changes)
    {
        foreach (var change in changes.OrderByDescending(item => item.AnnotationIndex))
        {
            if (change.AnnotationIndex >= page.Annotations.Count)
            {
                throw new InvalidOperationException($"Existing annotation index {change.AnnotationIndex} no longer exists on page {change.PageNumber}.");
            }
            var annotation = page.Annotations[change.AnnotationIndex];
            var subtype = annotation.Elements.GetName("/Subtype");
            if (!string.Equals(subtype, change.Subtype, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Existing annotation identity changed before export.");
            }
            if (change.Delete)
            {
                page.Annotations.Remove(annotation);
                continue;
            }

            var markup = change.Markup;
            var rectangle = new XRect(
                markup.XRatio * page.Width.Point,
                markup.YRatio * page.Height.Point,
                markup.WidthRatio * page.Width.Point,
                markup.HeightRatio * page.Height.Point);
            annotation.Rectangle = ToPdfRectangle(page, rectangle);
            annotation.Contents = markup.Text;
            annotation.Color = ParseColor(markup.ColorHex, 1);
            annotation.Opacity = markup.Opacity;
            if (markup.Kind is PdfMarkupKind.Highlight or PdfMarkupKind.Underline or PdfMarkupKind.Strikeout or PdfMarkupKind.Squiggly)
            {
                SetQuadPoints(page, annotation, rectangle);
            }
            else if (markup.Kind == PdfMarkupKind.Freehand)
            {
                SetInkList(page, annotation, rectangle, markup.PathData);
            }
            else if (markup.Kind == PdfMarkupKind.Link)
            {
                SetLinkTarget(page.Owner, annotation, markup.LinkTarget);
            }
            AttachStandardAppearance(page.Owner, annotation, rectangle, markup);
        }
    }

    private static int CreateEditedSourceCopy(
        PdfDocument input,
        string outputPath,
        IReadOnlyDictionary<int, IReadOnlyList<PdfTextEdit>> textEditsByPage)
    {
        using var edited = CreateOutputDocument();
        var replacementCount = 0;
        for (var index = 0; index < input.PageCount; index++)
        {
            var page = edited.AddPage(input.Pages[index]);
            if (textEditsByPage.TryGetValue(index + 1, out var edits))
            {
                replacementCount += ApplyTextEdits(page, edits);
            }
        }
        edited.Save(outputPath);
        return replacementCount;
    }

    private static int ApplyTextEdits(PdfPage page, IReadOnlyList<PdfTextEdit> edits)
    {
        var sequence = ContentReader.ReadContent(page);
        var totalReplacements = 0;
        foreach (var edit in edits)
        {
            var editReplacements = 0;
            foreach (var textObject in EnumerateStrings(sequence))
            {
                var remaining = edit.ReplaceAll ? int.MaxValue : 1 - editReplacements;
                if (remaining <= 0) break;
                var (value, replacements) = ReplaceText(
                    textObject.Value,
                    edit.SearchText,
                    edit.ReplacementText,
                    edit.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase,
                    remaining);
                if (replacements <= 0) continue;
                textObject.Value = value;
                editReplacements += replacements;
            }
            if (editReplacements == 0)
            {
                throw new InvalidOperationException(
                    $"Page {edit.PageNumber} does not contain an editable content-stream match for '{edit.SearchText}'. " +
                    "The text may be outlined, rasterized, split across operators, or use an unsupported custom encoding.");
            }
            totalReplacements += editReplacements;
        }
        page.Contents.ReplaceContent(sequence);
        return totalReplacements;
    }

    private static IEnumerable<CString> EnumerateStrings(CObject item)
    {
        if (item is CString text)
        {
            yield return text;
            yield break;
        }
        if (item is COperator operation)
        {
            foreach (var nested in EnumerateStrings(operation.Operands))
            {
                yield return nested;
            }
            yield break;
        }
        if (item is CSequence sequence)
        {
            foreach (var child in sequence)
            {
                foreach (var nested in EnumerateStrings(child))
                {
                    yield return nested;
                }
            }
        }
    }

    private static (string Value, int Replacements) ReplaceText(
        string value,
        string search,
        string replacement,
        StringComparison comparison,
        int maximumReplacements)
    {
        var replacements = 0;
        var start = 0;
        while (replacements < maximumReplacements)
        {
            var index = value.IndexOf(search, start, comparison);
            if (index < 0) break;
            value = string.Concat(value.AsSpan(0, index), replacement, value.AsSpan(index + search.Length));
            replacements++;
            start = index + replacement.Length;
        }
        return (value, replacements);
    }

    private void ExportRasterized(
        string sourcePath,
        string? password,
        PdfDocument input,
        PdfDocument output,
        IReadOnlyDictionary<int, IReadOnlyList<PdfMarkup>> markupsByPage,
        PdfCompressionOptions options)
    {
        for (var index = 0; index < input.PageCount; index++)
        {
            var sourcePage = input.Pages[index];
            var rotation = PdfPageManagerService.NormalizeRotation(sourcePage.Rotate);
            var widthPoints = sourcePage.Width.Point;
            var heightPoints = sourcePage.Height.Point;
            if (rotation is 90 or 270)
            {
                (widthPoints, heightPoints) = (heightPoints, widthPoints);
            }
            var maximumWidth = Math.Max(1, (int)Math.Round(widthPoints / 72.0 * options.Dpi));
            var maximumHeight = Math.Max(1, (int)Math.Round(heightPoints / 72.0 * options.Dpi));
            var rendered = _renderer.Render(sourcePath, index, maximumWidth, maximumHeight, password);
            var jpeg = EncodeJpeg(rendered, options.JpegQuality, options.Grayscale);

            var page = output.AddPage();
            page.Width = XUnit.FromPoint(widthPoints);
            page.Height = XUnit.FromPoint(heightPoints);
            using (var stream = new MemoryStream(jpeg, writable: false))
            using (var image = XImage.FromStream(stream))
            using (var graphics = XGraphics.FromPdfPage(page))
            {
                graphics.DrawImage(image, 0, 0, widthPoints, heightPoints);
            }
            if (markupsByPage.TryGetValue(index + 1, out var markups))
            {
                ApplyMarkups(page, markups);
            }
        }
    }

    private static byte[] EncodeJpeg(RenderedPdfPage rendered, int quality, bool grayscale)
    {
        var settings = new PixelReadSettings((uint)rendered.Width, (uint)rendered.Height, StorageType.Char, PixelMapping.BGRA);
        using var image = new MagickImage(rendered.BgraPixels, settings);
        image.Strip();
        if (grayscale)
        {
            image.Grayscale();
        }
        image.Format = MagickFormat.Jpeg;
        image.Quality = (uint)quality;
        return image.ToByteArray();
    }

    private static void ApplyMarkups(PdfPage page, IReadOnlyList<PdfMarkup> markups)
    {
        EnsureFontConfiguration();
        using var graphics = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        foreach (var markup in markups)
        {
            var rectangle = new XRect(
                markup.XRatio * page.Width.Point,
                markup.YRatio * page.Height.Point,
                markup.WidthRatio * page.Width.Point,
                markup.HeightRatio * page.Height.Point);
            var color = ParseColor(markup.ColorHex, markup.Opacity);
            switch (markup.Kind)
            {
                case PdfMarkupKind.Highlight:
                    AddTextMarkupAnnotation(page, rectangle, markup, color, "Highlight");
                    break;
                case PdfMarkupKind.Underline:
                    DrawLineMarkup(graphics, page, rectangle, markup, color, "Underline");
                    break;
                case PdfMarkupKind.Strikeout:
                    DrawLineMarkup(graphics, page, rectangle, markup, color, "StrikeOut");
                    break;
                case PdfMarkupKind.Squiggly:
                    DrawSquigglyMarkup(graphics, page, rectangle, markup, color);
                    break;
                case PdfMarkupKind.Freehand:
                    DrawFreehandMarkup(graphics, page, rectangle, markup, color);
                    break;
                case PdfMarkupKind.Rectangle:
                    graphics.DrawRectangle(new XPen(color, markup.StrokeWidth), rectangle);
                    break;
                case PdfMarkupKind.Text:
                    DrawTextMarkup(graphics, rectangle, markup, color);
                    break;
                case PdfMarkupKind.Note:
                    DrawNoteMarkup(graphics, page, rectangle, markup, color);
                    break;
                case PdfMarkupKind.Stamp:
                    DrawStampMarkup(graphics, page, rectangle, markup, color);
                    break;
                case PdfMarkupKind.Whiteout:
                    graphics.DrawRectangle(XBrushes.White, rectangle);
                    break;
                case PdfMarkupKind.ContentText:
                    DrawContentText(graphics, rectangle, markup, color);
                    break;
                case PdfMarkupKind.Image:
                    DrawImageMarkup(graphics, rectangle, markup);
                    break;
                case PdfMarkupKind.Link:
                    DrawLinkMarkup(graphics, page, rectangle, markup, color);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(markup.Kind));
            }
        }
    }

    private static void DrawLineMarkup(
        XGraphics graphics,
        PdfPage page,
        XRect rectangle,
        PdfMarkup markup,
        XColor color,
        string annotationSubtype)
    {
        AddTextMarkupAnnotation(page, rectangle, markup, color, annotationSubtype);
    }

    private static void DrawSquigglyMarkup(
        XGraphics graphics,
        PdfPage page,
        XRect rectangle,
        PdfMarkup markup,
        XColor color)
    {
        AddTextMarkupAnnotation(page, rectangle, markup, color, "Squiggly");
    }

    private static void DrawFreehandMarkup(
        XGraphics graphics,
        PdfPage page,
        XRect rectangle,
        PdfMarkup markup,
        XColor color)
    {
        var normalized = ParseNormalizedPath(markup.PathData);
        var annotation = new PdfGenericAnnotation(page.Owner, "Ink")
        {
            Rectangle = ToPdfRectangle(page, rectangle),
            Title = "LGC 看图",
            Subject = "本地自由画笔",
            Contents = markup.Text,
            Color = XColor.FromArgb(255, color.R, color.G, color.B),
            Opacity = markup.Opacity,
            Flags = PdfAnnotationFlags.Print
        };
        SetInkList(page, annotation, rectangle, markup.PathData);
        AttachStandardAppearance(page.Owner, annotation, rectangle, markup);
        page.Annotations.Add(annotation);
    }

    private static void DrawTextMarkup(XGraphics graphics, XRect rectangle, PdfMarkup markup, XColor color)
    {
        var background = XColor.FromArgb(205, 255, 255, 255);
        graphics.DrawRoundedRectangle(new XSolidBrush(background), rectangle, new XSize(4, 4));
        graphics.DrawRoundedRectangle(new XPen(color, Math.Max(1, markup.StrokeWidth)), rectangle, new XSize(4, 4));
        if (string.IsNullOrWhiteSpace(markup.Text))
        {
            return;
        }
        var font = new XFont("LGC CJK", markup.FontSize, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        var textColor = XColor.FromArgb(255, color.R, color.G, color.B);
        DrawWrappedText(graphics, markup.Text, font, new XSolidBrush(textColor), rectangle);
    }

    private static void DrawContentText(XGraphics graphics, XRect rectangle, PdfMarkup markup, XColor color)
    {
        if (string.IsNullOrWhiteSpace(markup.Text)) return;
        var font = new XFont("LGC CJK", markup.FontSize, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        var textColor = XColor.FromArgb(255, color.R, color.G, color.B);
        DrawWrappedText(graphics, markup.Text, font, new XSolidBrush(textColor), rectangle);
    }

    private static void DrawImageMarkup(XGraphics graphics, XRect rectangle, PdfMarkup markup)
    {
        using var source = new MagickImage(markup.AssetPath);
        source.Strip();
        source.Format = MagickFormat.Png32;
        var bytes = source.ToByteArray();
        using var stream = new MemoryStream(bytes, writable: false);
        using var image = XImage.FromStream(stream);
        var scale = Math.Min(rectangle.Width / image.PointWidth, rectangle.Height / image.PointHeight);
        var width = image.PointWidth * scale;
        var height = image.PointHeight * scale;
        graphics.DrawImage(
            image,
            rectangle.X + (rectangle.Width - width) / 2,
            rectangle.Y + (rectangle.Height - height) / 2,
            width,
            height);
    }

    private static void DrawLinkMarkup(
        XGraphics graphics,
        PdfPage page,
        XRect rectangle,
        PdfMarkup markup,
        XColor color)
    {
        var link = PdfLinkAnnotation.CreateWebLink(ToPdfRectangle(page, rectangle), markup.LinkTarget);
        link.Color = XColor.FromArgb(255, color.R, color.G, color.B);
        link.Opacity = markup.Opacity;
        AttachStandardAppearance(page.Owner, link, rectangle, markup);
        page.Annotations.Add(link);
    }

    private static void DrawStampMarkup(
        XGraphics graphics,
        PdfPage page,
        XRect rectangle,
        PdfMarkup markup,
        XColor color)
    {
        var stamp = new PdfRubberStampAnnotation(page.Owner)
        {
            Rectangle = ToPdfRectangle(page, rectangle),
            Title = "LGC 看图",
            Subject = "本地签章",
            Contents = markup.Text,
            Color = XColor.FromArgb(255, color.R, color.G, color.B),
            Opacity = markup.Opacity,
            Flags = PdfAnnotationFlags.Print,
            Icon = PdfRubberStampAnnotationIcon.Approved
        };
        AttachStandardAppearance(page.Owner, stamp, rectangle, markup);
        page.Annotations.Add(stamp);
    }

    private static void DrawWrappedText(XGraphics graphics, string text, XFont font, XBrush brush, XRect rectangle)
    {
        var lineHeight = font.GetHeight() * 1.18;
        var y = rectangle.Y + 5;
        var usableWidth = Math.Max(1, rectangle.Width - 10);
        foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = string.Empty;
            foreach (var character in paragraph)
            {
                var candidate = line + character;
                if (line.Length > 0 && graphics.MeasureString(candidate, font).Width > usableWidth)
                {
                    if (y + lineHeight > rectangle.Bottom) return;
                    graphics.DrawString(line, font, brush, rectangle.X + 5, y + font.Size);
                    y += lineHeight;
                    line = character.ToString();
                }
                else
                {
                    line = candidate;
                }
            }
            if (line.Length > 0)
            {
                if (y + lineHeight > rectangle.Bottom) return;
                graphics.DrawString(line, font, brush, rectangle.X + 5, y + font.Size);
                y += lineHeight;
            }
            y += lineHeight * 0.2;
        }
    }

    private static void DrawNoteMarkup(XGraphics graphics, PdfPage page, XRect rectangle, PdfMarkup markup, XColor color)
    {
        var annotation = new PdfTextAnnotation(page.Owner)
        {
            Rectangle = new PdfRectangle(
                new XPoint(rectangle.X, page.Height.Point - rectangle.Y - rectangle.Height),
                new XPoint(rectangle.X + rectangle.Width, page.Height.Point - rectangle.Y)),
            Title = "LGC 看图",
            Subject = "本地 PDF 批注",
            Contents = markup.Text,
            Color = XColor.FromArgb(255, color.R, color.G, color.B),
            Opacity = markup.Opacity,
            Icon = PdfTextAnnotationIcon.Comment,
            Open = false,
            Flags = PdfAnnotationFlags.Print
        };
        AttachStandardAppearance(page.Owner, annotation, rectangle, markup);
        page.Annotations.Add(annotation);
    }

    private static void AddTextMarkupAnnotation(
        PdfPage page,
        XRect rectangle,
        PdfMarkup markup,
        XColor color,
        string subtype)
    {
        var annotation = new PdfGenericAnnotation(page.Owner, subtype)
        {
            Rectangle = ToPdfRectangle(page, rectangle),
            Title = "LGC 看图",
            Subject = $"本地 {subtype} 批注",
            Contents = markup.Text,
            Color = XColor.FromArgb(255, color.R, color.G, color.B),
            Opacity = markup.Opacity,
            Flags = PdfAnnotationFlags.Print
        };
        var top = page.Height.Point - rectangle.Top;
        var bottom = page.Height.Point - rectangle.Bottom;
        var quadPoints = new PdfArray(page.Owner);
        foreach (var value in new[]
                 {
                     rectangle.Left, top,
                     rectangle.Right, top,
                     rectangle.Left, bottom,
                     rectangle.Right, bottom
                 })
        {
            quadPoints.Elements.Add(new PdfReal(value));
        }
        annotation.Elements["/QuadPoints"] = quadPoints;
        AttachStandardAppearance(page.Owner, annotation, rectangle, markup);
        page.Annotations.Add(annotation);
    }

    private static void AttachStandardAppearance(
        PdfDocument document,
        PdfAnnotation annotation,
        XRect rectangle,
        PdfMarkup markup)
    {
        var width = Math.Max(1, rectangle.Width);
        var height = Math.Max(1, rectangle.Height);
        var color = ParseColor(markup.ColorHex, 1);
        var strokeWidth = Math.Max(0.5, markup.StrokeWidth);
        var commands = new System.Text.StringBuilder();
        commands.AppendLine("q /GS0 gs");
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{color.R / 255.0:0.####} {color.G / 255.0:0.####} {color.B / 255.0:0.####} rg"));
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{color.R / 255.0:0.####} {color.G / 255.0:0.####} {color.B / 255.0:0.####} RG"));
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{strokeWidth:0.####} w"));

        switch (markup.Kind)
        {
            case PdfMarkupKind.Highlight:
                commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"0 0 {width:0.####} {height:0.####} re f"));
                break;
            case PdfMarkupKind.Underline:
                commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"0 {strokeWidth:0.####} m {width:0.####} {strokeWidth:0.####} l S"));
                break;
            case PdfMarkupKind.Strikeout:
                var strikeY = height * 0.48;
                commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"0 {strikeY:0.####} m {width:0.####} {strikeY:0.####} l S"));
                break;
            case PdfMarkupKind.Squiggly:
                AppendSquigglyAppearance(commands, width, strokeWidth);
                break;
            case PdfMarkupKind.Freehand:
                AppendInkAppearance(commands, width, height, markup.PathData);
                break;
            case PdfMarkupKind.Note:
                AppendNoteAppearance(commands, width, height, strokeWidth);
                break;
            case PdfMarkupKind.Stamp:
                var inset = Math.Max(1, strokeWidth);
                commands.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{inset:0.####} {inset:0.####} {Math.Max(1, width - inset * 2):0.####} {Math.Max(1, height - inset * 2):0.####} re S"));
                AppendAsciiLabel(commands, markup.Text, width, height, Math.Min(markup.FontSize, height * 0.42), centered: true);
                break;
            case PdfMarkupKind.Link:
                commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"0 {strokeWidth:0.####} m {width:0.####} {strokeWidth:0.####} l S"));
                AppendAsciiLabel(
                    commands,
                    string.IsNullOrWhiteSpace(markup.Text) ? markup.LinkTarget : markup.Text,
                    width,
                    height,
                    Math.Min(markup.FontSize, height * 0.62),
                    centered: false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(markup.Kind), "This markup kind does not use a standard annotation appearance.");
        }
        commands.AppendLine("Q");

        var form = new PdfDictionary(document);
        form.Elements.SetName("/Type", "/XObject");
        form.Elements.SetName("/Subtype", "/Form");
        form.Elements.SetInteger("/FormType", 1);
        form.Elements.SetRectangle(
            "/BBox",
            new PdfRectangle(new XPoint(0, 0), new XPoint(width, height)));
        form.Elements["/Matrix"] = new PdfLiteral("[1 0 0 1 0 0]");
        var resources = new PdfDictionary(document);
        var fonts = new PdfDictionary(document);
        var font = new PdfDictionary(document);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", "/Helvetica-Bold");
        font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
        document.Internals.AddObject(font);
        fonts.Elements["/F1"] = font.Reference!;
        resources.Elements["/Font"] = fonts;
        var graphicsStates = new PdfDictionary(document);
        var graphicsState = new PdfDictionary(document);
        graphicsState.Elements.SetName("/Type", "/ExtGState");
        graphicsState.Elements["/ca"] = new PdfReal(Math.Clamp(markup.Opacity, 0, 1));
        graphicsState.Elements["/CA"] = new PdfReal(Math.Clamp(markup.Opacity, 0, 1));
        document.Internals.AddObject(graphicsState);
        graphicsStates.Elements["/GS0"] = graphicsState.Reference!;
        resources.Elements["/ExtGState"] = graphicsStates;
        form.Elements["/Resources"] = resources;
        form.CreateStream(System.Text.Encoding.ASCII.GetBytes(commands.ToString()));
        document.Internals.AddObject(form);

        var appearances = new PdfDictionary(document);
        appearances.Elements["/N"] = form.Reference!;
        annotation.Elements["/AP"] = appearances;
    }

    private static void AppendAsciiLabel(
        System.Text.StringBuilder commands,
        string text,
        double width,
        double height,
        double fontSize,
        bool centered)
    {
        var ascii = new string((text ?? string.Empty)
            .Where(character => character is >= ' ' and <= '~')
            .Take(72)
            .ToArray());
        if (string.IsNullOrWhiteSpace(ascii)) return;
        var safe = ascii.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);
        var size = Math.Max(5, fontSize);
        var estimatedWidth = ascii.Length * size * 0.54;
        var x = centered ? Math.Max(2, (width - estimatedWidth) / 2) : 2;
        var y = Math.Max(2, (height - size) / 2 + size * 0.18);
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"BT /F1 {size:0.####} Tf {x:0.####} {y:0.####} Td ({safe}) Tj ET"));
    }

    private static void AppendSquigglyAppearance(System.Text.StringBuilder commands, double width, double strokeWidth)
    {
        var amplitude = Math.Max(1.5, strokeWidth * 1.2);
        var step = Math.Max(4, strokeWidth * 3);
        commands.Append(string.Create(CultureInfo.InvariantCulture, $"0 {amplitude:0.####} m "));
        var index = 1;
        for (var x = step; x < width; x += step, index++)
        {
            var y = index % 2 == 0 ? amplitude : Math.Max(0.5, amplitude * 0.18);
            commands.Append(string.Create(CultureInfo.InvariantCulture, $"{x:0.####} {y:0.####} l "));
        }
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{width:0.####} {amplitude:0.####} l S"));
    }

    private static void AppendInkAppearance(
        System.Text.StringBuilder commands,
        double width,
        double height,
        string pathData)
    {
        var points = ParseNormalizedPath(pathData);
        var first = points[0];
        commands.Append(string.Create(CultureInfo.InvariantCulture,
            $"{first.X * width:0.####} {(1 - first.Y) * height:0.####} m "));
        foreach (var point in points.Skip(1))
        {
            commands.Append(string.Create(CultureInfo.InvariantCulture,
                $"{point.X * width:0.####} {(1 - point.Y) * height:0.####} l "));
        }
        commands.AppendLine("S");
    }

    private static void AppendNoteAppearance(
        System.Text.StringBuilder commands,
        double width,
        double height,
        double strokeWidth)
    {
        var iconSize = Math.Min(34, Math.Max(12, Math.Min(width, height)));
        var y = Math.Max(0, height - iconSize);
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"0 {y:0.####} {iconSize:0.####} {iconSize:0.####} re B"));
        commands.AppendLine("1 1 1 RG");
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, strokeWidth):0.####} w"));
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{iconSize * 0.5:0.####} {y + iconSize * 0.25:0.####} m {iconSize * 0.5:0.####} {y + iconSize * 0.58:0.####} l S"));
        var dotSize = Math.Max(1.2, iconSize * 0.09);
        commands.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{iconSize * 0.5 - dotSize / 2:0.####} {y + iconSize * 0.72:0.####} {dotSize:0.####} {dotSize:0.####} re f"));
    }

    private static bool TryMapAnnotationKind(string subtype, out PdfMarkupKind kind)
    {
        kind = subtype switch
        {
            "/Highlight" => PdfMarkupKind.Highlight,
            "/Underline" => PdfMarkupKind.Underline,
            "/StrikeOut" => PdfMarkupKind.Strikeout,
            "/Squiggly" => PdfMarkupKind.Squiggly,
            "/Ink" => PdfMarkupKind.Freehand,
            "/Square" => PdfMarkupKind.Rectangle,
            "/FreeText" => PdfMarkupKind.Text,
            "/Text" => PdfMarkupKind.Note,
            "/Stamp" => PdfMarkupKind.Stamp,
            "/Link" => PdfMarkupKind.Link,
            _ => default
        };
        return subtype is "/Highlight" or "/Underline" or "/StrikeOut" or "/Squiggly"
            or "/Ink" or "/Square" or "/FreeText" or "/Text" or "/Stamp" or "/Link";
    }

    private static string ToColorHex(XColor color) => color.IsEmpty
        ? "#FFD54F"
        : $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string ReadColorHex(PdfAnnotation annotation)
    {
        var values = annotation.Elements.GetArray("/C");
        if (values is null || values.Elements.Count < 3)
        {
            return ToColorHex(annotation.Color);
        }
        var red = Math.Clamp((int)Math.Round(values.Elements.GetReal(0) * 255), 0, 255);
        var green = Math.Clamp((int)Math.Round(values.Elements.GetReal(1) * 255), 0, 255);
        var blue = Math.Clamp((int)Math.Round(values.Elements.GetReal(2) * 255), 0, 255);
        return $"#{red:X2}{green:X2}{blue:X2}";
    }

    private static string ReadLinkTarget(PdfAnnotation annotation)
    {
        var action = annotation.Elements.GetDictionary("/A");
        return action?.Elements.GetString("/URI")?.Trim() ?? string.Empty;
    }

    private static string ReadInkPath(
        PdfAnnotation annotation,
        PdfPage page,
        double left,
        double top,
        double width,
        double height)
    {
        var inkList = annotation.Elements.GetArray("/InkList");
        if (inkList is null || inkList.Elements.Count == 0 || width <= 0 || height <= 0)
        {
            return "0,0;1,1";
        }
        var path = inkList.Elements[0] switch
        {
            PdfArray array => array,
            PdfSharp.Pdf.Advanced.PdfReference reference => reference.Value as PdfArray,
            _ => null
        };
        if (path is null || path.Elements.Count < 4)
        {
            return "0,0;1,1";
        }
        var points = new List<string>();
        for (var index = 0; index + 1 < path.Elements.Count; index += 2)
        {
            var x = Math.Clamp((path.Elements.GetReal(index) - left) / width, 0, 1);
            var pdfY = path.Elements.GetReal(index + 1);
            var y = Math.Clamp((top - pdfY) / height, 0, 1);
            points.Add(string.Create(CultureInfo.InvariantCulture, $"{x:0.####},{y:0.####}"));
        }
        return points.Count >= 2 ? string.Join(';', points) : "0,0;1,1";
    }

    private static void SetQuadPoints(PdfPage page, PdfAnnotation annotation, XRect rectangle)
    {
        var top = page.Height.Point - rectangle.Top;
        var bottom = page.Height.Point - rectangle.Bottom;
        var quadPoints = new PdfArray(page.Owner);
        foreach (var value in new[]
                 {
                     rectangle.Left, top,
                     rectangle.Right, top,
                     rectangle.Left, bottom,
                     rectangle.Right, bottom
                 })
        {
            quadPoints.Elements.Add(new PdfReal(value));
        }
        annotation.Elements["/QuadPoints"] = quadPoints;
    }

    private static void SetInkList(PdfPage page, PdfAnnotation annotation, XRect rectangle, string pathData)
    {
        var path = new PdfArray(page.Owner);
        foreach (var point in ParseNormalizedPath(pathData))
        {
            path.Elements.Add(new PdfReal(rectangle.Left + point.X * rectangle.Width));
            path.Elements.Add(new PdfReal(page.Height.Point - (rectangle.Top + point.Y * rectangle.Height)));
        }
        var inkList = new PdfArray(page.Owner);
        inkList.Elements.Add(path);
        annotation.Elements["/InkList"] = inkList;
    }

    private static void SetLinkTarget(PdfDocument document, PdfAnnotation annotation, string target)
    {
        var action = new PdfDictionary(document);
        action.Elements.SetName("/S", "/URI");
        action.Elements.SetString("/URI", target);
        annotation.Elements["/A"] = action;
    }

    private static PdfRectangle ToPdfRectangle(PdfPage page, XRect rectangle) => new(
        new XPoint(rectangle.Left, page.Height.Point - rectangle.Bottom),
        new XPoint(rectangle.Right, page.Height.Point - rectangle.Top));

    private sealed class PdfGenericAnnotation : PdfAnnotation
    {
        public PdfGenericAnnotation(PdfDocument document, string subtype) : base(document)
        {
            Elements.SetName("/Subtype", "/" + subtype);
        }
    }

    private static XColor ParseColor(string colorHex, double opacity)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            throw new ArgumentException("Markup color is required.", nameof(colorHex));
        }
        var value = colorHex.Trim().TrimStart('#');
        if (value.Length == 8)
        {
            value = value[2..];
        }
        if (value.Length != 6 || !int.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            throw new ArgumentException("Markup color must be #RRGGBB or #AARRGGBB.", nameof(colorHex));
        }
        return XColor.FromArgb(
            (int)Math.Round(Math.Clamp(opacity, 0, 1) * 255),
            (rgb >> 16) & 0xFF,
            (rgb >> 8) & 0xFF,
            rgb & 0xFF);
    }

    private static void EnsureFontConfiguration()
    {
        lock (FontLock)
        {
            if (_fontConfigured) return;
            GlobalFontSettings.FontResolver = new WindowsCjkFontResolver();
            _fontConfigured = true;
        }
    }

    private sealed class WindowsCjkFontResolver : IFontResolver
    {
        private const string FaceName = "LgcCjkRegular";
        private readonly string _fontPath;
        private byte[]? _fontBytes;

        public WindowsCjkFontResolver()
        {
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            _fontPath = new[] { "simhei.ttf", "Deng.ttf", "NotoSansSC-VF.ttf", "arial.ttf" }
                .Select(name => Path.Combine(fonts, name))
                .FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException("No usable local TrueType font was found for PDF annotations.");
        }

        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
            new(FaceName, false, italic);

        public byte[] GetFont(string faceName)
        {
            if (!string.Equals(faceName, FaceName, StringComparison.Ordinal))
            {
                throw new ArgumentException("Unknown PDF annotation font face.", nameof(faceName));
            }
            return _fontBytes ??= File.ReadAllBytes(_fontPath);
        }
    }

    private static PdfDocument OpenSource(string path, string? password) =>
        string.IsNullOrEmpty(password)
            ? PdfReader.Open(path, PdfDocumentOpenMode.Import)
            : PdfReader.Open(path, password, PdfDocumentOpenMode.Import);

    private static string ComputeSha256(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}
