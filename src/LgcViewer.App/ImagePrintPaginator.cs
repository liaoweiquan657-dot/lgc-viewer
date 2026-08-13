using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;

namespace LgcViewer.App;

internal enum ImagePrintFitMode
{
    Contain,
    Cover
}

internal sealed record ImagePrintRenderOptions(
    ImagePrintFitMode FitMode,
    bool AutoRotate,
    bool Grayscale,
    bool ShowCutLines);

internal sealed class ImagePrintPaginator : DocumentPaginator
{
    private const double DipsPerMillimeter = 96d / 25.4d;
    private readonly IReadOnlyList<BitmapSource> _sources;
    private readonly ImagePrintLayoutResult _layout;
    private readonly ImagePrintRenderOptions _options;
    private readonly Size _pageSize;

    public ImagePrintPaginator(
        IReadOnlyList<BitmapSource> sources,
        ImagePrintLayoutResult layout,
        ImagePrintRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(options);
        if (sources.Count == 0)
        {
            throw new ArgumentException("至少需要一张图片。", nameof(sources));
        }

        _layout = layout;
        _options = options;
        _pageSize = new Size(
            layout.PaperWidthMillimeters * DipsPerMillimeter,
            layout.PaperHeightMillimeters * DipsPerMillimeter);
        _sources = PrepareSources(sources, layout, options);
    }

    public ImagePrintLayoutResult Layout => _layout;

    public ImagePrintRenderOptions RenderOptions => _options;

    public override bool IsPageCountValid => true;

    public override int PageCount => _layout.PageCount;

    public override Size PageSize
    {
        get => _pageSize;
        set { }
    }

    public override IDocumentPaginatorSource? Source => null;

    public override DocumentPage GetPage(int pageNumber)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
        {
            return DocumentPage.Missing;
        }

        var visual = new DrawingVisual();
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            DrawPage(drawing, pageNumber, 1d);
        }
        return new DocumentPage(visual, _pageSize, new Rect(_pageSize), new Rect(_pageSize));
    }

    public BitmapSource RenderPreview(int pageNumber, int maximumWidth, int maximumHeight)
    {
        if (pageNumber < 0 || pageNumber >= PageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber));
        }
        if (maximumWidth <= 0 || maximumHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumWidth));
        }

        var scale = Math.Min(1d, Math.Min(maximumWidth / _pageSize.Width, maximumHeight / _pageSize.Height));
        var pixelWidth = Math.Max(1, (int)Math.Round(_pageSize.Width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(_pageSize.Height * scale));
        var visual = new DrawingVisual();
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var drawing = visual.RenderOpen())
        {
            DrawPage(drawing, pageNumber, scale);
        }
        var rendered = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    private void DrawPage(DrawingContext drawing, int pageNumber, double scale)
    {
        var pageWidth = _pageSize.Width * scale;
        var pageHeight = _pageSize.Height * scale;
        drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, pageWidth, pageHeight));
        var cutLinePen = _options.ShowCutLines
            ? CreateFrozenPen(Color.FromRgb(156, 166, 173), Math.Max(0.5, 0.75 * scale), [3 * scale, 2 * scale])
            : null;

        foreach (var placement in _layout.Placements.Where(item => item.PageIndex == pageNumber))
        {
            var cell = new Rect(
                placement.XMillimeters * DipsPerMillimeter * scale,
                placement.YMillimeters * DipsPerMillimeter * scale,
                placement.WidthMillimeters * DipsPerMillimeter * scale,
                placement.HeightMillimeters * DipsPerMillimeter * scale);
            if (cutLinePen is not null)
            {
                drawing.DrawRectangle(null, cutLinePen, cell);
            }
            DrawImage(drawing, _sources[placement.SourceIndex], cell, _options.FitMode);
        }
    }

    private static void DrawImage(DrawingContext drawing, BitmapSource source, Rect cell, ImagePrintFitMode fitMode)
    {
        var scale = fitMode == ImagePrintFitMode.Cover
            ? Math.Max(cell.Width / source.PixelWidth, cell.Height / source.PixelHeight)
            : Math.Min(cell.Width / source.PixelWidth, cell.Height / source.PixelHeight);
        var drawWidth = Math.Max(0.01, source.PixelWidth * scale);
        var drawHeight = Math.Max(0.01, source.PixelHeight * scale);
        var destination = new Rect(
            cell.X + ((cell.Width - drawWidth) / 2),
            cell.Y + ((cell.Height - drawHeight) / 2),
            drawWidth,
            drawHeight);
        if (fitMode == ImagePrintFitMode.Cover)
        {
            drawing.PushClip(new RectangleGeometry(cell));
            drawing.DrawImage(source, destination);
            drawing.Pop();
        }
        else
        {
            drawing.DrawImage(source, destination);
        }
    }

    private static IReadOnlyList<BitmapSource> PrepareSources(
        IReadOnlyList<BitmapSource> sources,
        ImagePrintLayoutResult layout,
        ImagePrintRenderOptions options)
    {
        var firstPlacement = layout.Placements[0];
        var cellWidth = firstPlacement.WidthMillimeters;
        var cellHeight = firstPlacement.HeightMillimeters;
        var prepared = new BitmapSource[sources.Count];
        for (var index = 0; index < sources.Count; index++)
        {
            var bitmap = sources[index];
            if (options.AutoRotate)
            {
                var normalScale = Math.Min(cellWidth / bitmap.PixelWidth, cellHeight / bitmap.PixelHeight);
                var rotatedScale = Math.Min(cellWidth / bitmap.PixelHeight, cellHeight / bitmap.PixelWidth);
                if (rotatedScale > normalScale * 1.000001)
                {
                    bitmap = ImageEditEngine.Rotate90(bitmap, clockwise: true);
                }
            }
            if (options.Grayscale)
            {
                bitmap = ImageEditEngine.ApplyFilter(bitmap, ImageEditFilter.Grayscale);
            }
            if (!bitmap.IsFrozen)
            {
                bitmap.Freeze();
            }
            prepared[index] = bitmap;
        }
        return prepared;
    }

    private static Pen CreateFrozenPen(Color color, double thickness, IEnumerable<double> dashes)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness)
        {
            DashStyle = new DashStyle(dashes, 0)
        };
        pen.Freeze();
        return pen;
    }
}
