using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace LgcViewer.Pdf;

public sealed class PdfImpositionService
{
    private const double PointsPerMillimeter = 72.0 / 25.4;

    public PdfImpositionResult Impose(
        string inputPath,
        string outputPath,
        string? pageRange,
        PdfImpositionOptions options,
        bool oddOnly = false,
        bool evenOnly = false,
        bool reverse = false,
        string? password = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        using var sourceHandle = OpenSource(inputPath, password);
        var source = sourceHandle.Form;
        var selected = PdfPageRange.Parse(pageRange, source.PageCount, oddOnly, evenOnly, reverse);
        if (selected.Count == 0)
        {
            throw new InvalidOperationException("The page selection is empty.");
        }

        var (paperWidth, paperHeight) = GetPaperSizePoints(options.PaperSize, options.Orientation);
        var margin = options.MarginMillimeters * PointsPerMillimeter;
        var gutter = options.GutterMillimeters * PointsPerMillimeter;
        var cellWidth = (paperWidth - (2 * margin) - ((options.Columns - 1) * gutter)) / options.Columns;
        var cellHeight = (paperHeight - (2 * margin) - ((options.Rows - 1) * gutter)) / options.Rows;

        using var output = new PdfDocument();
        var cellsPerSheet = checked(options.Rows * options.Columns);
        for (var offset = 0; offset < selected.Count; offset += cellsPerSheet)
        {
            var sheet = output.AddPage();
            sheet.Width = XUnit.FromPoint(paperWidth);
            sheet.Height = XUnit.FromPoint(paperHeight);
            using var graphics = XGraphics.FromPdfPage(sheet);

            for (var cellIndex = 0; cellIndex < cellsPerSheet && offset + cellIndex < selected.Count; cellIndex++)
            {
                source.PageNumber = selected[offset + cellIndex];
                var row = cellIndex / options.Columns;
                var column = cellIndex % options.Columns;
                var cellX = margin + column * (cellWidth + gutter);
                var cellY = margin + row * (cellHeight + gutter);
                DrawPage(
                    graphics,
                    source,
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
        return new PdfImpositionResult(fullOutputPath, source.PageCount, selected.Count, outputPageCount);
    }

    private static PdfFormSource OpenSource(string inputPath, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return new PdfFormSource(XPdfForm.FromFile(inputPath), null);
        }

        using var encryptedDocument = PdfReader.Open(inputPath, password, PdfDocumentOpenMode.Import);
        using var decryptedDocument = new PdfDocument();
        foreach (var page in encryptedDocument.Pages)
        {
            decryptedDocument.AddPage(page);
        }

        var stream = new MemoryStream();
        decryptedDocument.Save(stream, closeStream: false);
        stream.Position = 0;
        return new PdfFormSource(XPdfForm.FromStream(stream), stream);
    }

    private static void DrawPage(
        XGraphics graphics,
        XPdfForm source,
        double cellX,
        double cellY,
        double cellWidth,
        double cellHeight,
        bool autoRotate,
        PdfScaleMode scaleMode)
    {
        var pageRotation = ((source.Page?.Rotate ?? 0) % 360 + 360) % 360;
        var sourceWidth = pageRotation is 90 or 270 ? source.PointHeight : source.PointWidth;
        var sourceHeight = pageRotation is 90 or 270 ? source.PointWidth : source.PointHeight;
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
        DrawWithRotation(
            graphics,
            source,
            placement.X,
            placement.Y,
            placement.Width,
            placement.Height,
            placement.RotateClockwise ? 90 : 0);
        graphics.Restore(clipState);
    }

    private static void DrawWithRotation(
        XGraphics graphics,
        XPdfForm source,
        double x,
        double y,
        double width,
        double height,
        int rotation)
    {
        if (rotation == 0)
        {
            graphics.DrawImage(source, x, y, width, height);
            return;
        }

        var state = graphics.Save();
        switch (rotation)
        {
            case 90:
                graphics.TranslateTransform(x + width, y);
                graphics.RotateTransform(90);
                graphics.DrawImage(source, 0, 0, height, width);
                break;
            case 180:
                graphics.TranslateTransform(x + width, y + height);
                graphics.RotateTransform(180);
                graphics.DrawImage(source, 0, 0, width, height);
                break;
            case 270:
                graphics.TranslateTransform(x, y + height);
                graphics.RotateTransform(-90);
                graphics.DrawImage(source, 0, 0, height, width);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rotation));
        }

        graphics.Restore(state);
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
    }

    private sealed class PdfFormSource(XPdfForm form, Stream? backingStream) : IDisposable
    {
        public XPdfForm Form { get; } = form;

        public void Dispose()
        {
            Form.Dispose();
            backingStream?.Dispose();
        }
    }
}
