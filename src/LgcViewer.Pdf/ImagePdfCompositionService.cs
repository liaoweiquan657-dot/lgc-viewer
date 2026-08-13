using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace LgcViewer.Pdf;

public sealed class ImagePdfCompositionService
{
    private const double PointsPerMillimeter = 72.0 / 25.4;

    public ImagePdfCompositionResult Compose(
        IReadOnlyList<string> imagePaths,
        string outputPath,
        PdfImpositionOptions options)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        if (imagePaths.Count == 0)
        {
            throw new ArgumentException("At least one image is required.", nameof(imagePaths));
        }

        var normalizedPaths = imagePaths.Select(Path.GetFullPath).ToArray();
        var missingPath = normalizedPaths.FirstOrDefault(path => !File.Exists(path));
        if (missingPath is not null)
        {
            throw new FileNotFoundException("An input image was not found.", missingPath);
        }

        var (paperWidth, paperHeight) = GetPaperSizePoints(options.PaperSize, options.Orientation);
        var margin = options.MarginMillimeters * PointsPerMillimeter;
        var gutter = options.GutterMillimeters * PointsPerMillimeter;
        var cellWidth = (paperWidth - (2 * margin) - ((options.Columns - 1) * gutter)) / options.Columns;
        var cellHeight = (paperHeight - (2 * margin) - ((options.Rows - 1) * gutter)) / options.Rows;

        using var output = new PdfDocument();
        var cellsPerSheet = checked(options.Rows * options.Columns);
        for (var offset = 0; offset < normalizedPaths.Length; offset += cellsPerSheet)
        {
            var sheet = output.AddPage();
            sheet.Width = XUnit.FromPoint(paperWidth);
            sheet.Height = XUnit.FromPoint(paperHeight);
            using var graphics = XGraphics.FromPdfPage(sheet);

            for (var cellIndex = 0; cellIndex < cellsPerSheet && offset + cellIndex < normalizedPaths.Length; cellIndex++)
            {
                using var image = XImage.FromFile(normalizedPaths[offset + cellIndex]);
                var row = cellIndex / options.Columns;
                var column = cellIndex % options.Columns;
                var cellX = margin + column * (cellWidth + gutter);
                var cellY = margin + row * (cellHeight + gutter);
                DrawImage(
                    graphics,
                    image,
                    cellX,
                    cellY,
                    cellWidth,
                    cellHeight,
                    options.AutoRotate,
                    options.ScaleMode);
            }
        }

        var fullOutputPath = Path.GetFullPath(outputPath);
        var outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var outputPageCount = output.PageCount;
        output.Save(fullOutputPath);
        return new ImagePdfCompositionResult(fullOutputPath, normalizedPaths.Length, outputPageCount);
    }

    private static void DrawImage(
        XGraphics graphics,
        XImage image,
        double cellX,
        double cellY,
        double cellWidth,
        double cellHeight,
        bool autoRotate,
        PdfScaleMode scaleMode)
    {
        var sourceWidth = Math.Max(1, image.PointWidth);
        var sourceHeight = Math.Max(1, image.PointHeight);
        var placement = PdfPlacementMath.Calculate(
            sourceWidth,
            sourceHeight,
            cellX,
            cellY,
            cellWidth,
            cellHeight,
            autoRotate,
            scaleMode);

        var clipState = graphics.Save();
        graphics.IntersectClip(new XRect(cellX, cellY, cellWidth, cellHeight));
        if (!placement.RotateClockwise)
        {
            graphics.DrawImage(image, placement.X, placement.Y, placement.Width, placement.Height);
            graphics.Restore(clipState);
            return;
        }

        var state = graphics.Save();
        graphics.TranslateTransform(placement.X + placement.Width, placement.Y);
        graphics.RotateTransform(90);
        graphics.DrawImage(image, 0, 0, placement.Height, placement.Width);
        graphics.Restore(state);
        graphics.Restore(clipState);
    }

    private static (double Width, double Height) GetPaperSizePoints(PdfPaperSize paper, PdfOrientation orientation)
    {
        var portrait = paper switch
        {
            PdfPaperSize.A4 => (Width: 210 * PointsPerMillimeter, Height: 297 * PointsPerMillimeter),
            PdfPaperSize.A3 => (Width: 297 * PointsPerMillimeter, Height: 420 * PointsPerMillimeter),
            PdfPaperSize.Letter => (Width: 612.0, Height: 792.0),
            _ => throw new ArgumentOutOfRangeException(nameof(paper))
        };
        return orientation == PdfOrientation.Portrait
            ? portrait
            : (portrait.Height, portrait.Width);
    }

    private static void ValidateOptions(PdfImpositionOptions options)
    {
        if (options.Rows is < 1 or > 10 || options.Columns is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Rows and columns must be between 1 and 10.");
        }

        if (options.MarginMillimeters < 0 || options.GutterMillimeters < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Margin and gutter cannot be negative.");
        }

        if (!Enum.IsDefined(options.ScaleMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Scale mode is invalid.");
        }

        var (paperWidth, paperHeight) = GetPaperSizePoints(options.PaperSize, options.Orientation);
        var margin = options.MarginMillimeters * PointsPerMillimeter;
        var gutter = options.GutterMillimeters * PointsPerMillimeter;
        if (paperWidth - (2 * margin) - ((options.Columns - 1) * gutter) <= 0
            || paperHeight - (2 * margin) - ((options.Rows - 1) * gutter) <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Margins and gutters leave no usable page area.");
        }
    }
}
