namespace LgcViewer.Core;

public enum ImageCollageLayoutMode
{
    Vertical,
    Horizontal,
    Grid
}

public readonly record struct ImageCollagePlacement(
    int SourceIndex,
    int X,
    int Y,
    int Width,
    int Height);

public sealed record ImageCollageLayoutResult(
    int CanvasWidth,
    int CanvasHeight,
    IReadOnlyList<ImageCollagePlacement> Placements);

public sealed record ImageCollageLayoutOptions(
    ImageCollageLayoutMode Mode,
    int TargetWidth,
    int TargetHeight,
    int Columns,
    int Gap,
    int Padding)
{
    public const long MaximumCanvasPixels = 100_000_000;

    public ImageCollageLayoutResult Calculate(IReadOnlyList<PixelSize> sourceSizes)
    {
        ArgumentNullException.ThrowIfNull(sourceSizes);
        if (sourceSizes.Count == 0)
        {
            throw new ArgumentException("至少需要一张图片。", nameof(sourceSizes));
        }
        if (sourceSizes.Any(size => size.Width <= 0 || size.Height <= 0))
        {
            throw new ArgumentOutOfRangeException(nameof(sourceSizes), "源图片尺寸必须大于 0。");
        }
        if (Gap is < 0 or > 1000 || Padding is < 0 or > 2000)
        {
            throw new ArgumentOutOfRangeException(nameof(Gap), "间距或边距超出允许范围。");
        }

        return Mode switch
        {
            ImageCollageLayoutMode.Vertical => CalculateVertical(sourceSizes),
            ImageCollageLayoutMode.Horizontal => CalculateHorizontal(sourceSizes),
            ImageCollageLayoutMode.Grid => CalculateGrid(sourceSizes),
            _ => throw new ArgumentOutOfRangeException(nameof(Mode))
        };
    }

    private ImageCollageLayoutResult CalculateVertical(IReadOnlyList<PixelSize> sourceSizes)
    {
        ValidateDimension(TargetWidth, nameof(TargetWidth));
        var contentWidth = TargetWidth - (2 * Padding);
        if (contentWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Padding), "边距必须小于输出宽度的一半。");
        }

        var placements = new List<ImageCollagePlacement>(sourceSizes.Count);
        long y = Padding;
        for (var index = 0; index < sourceSizes.Count; index++)
        {
            var source = sourceSizes[index];
            var height = Math.Max(1, (int)Math.Round(contentWidth * source.Height / (double)source.Width));
            placements.Add(new ImageCollagePlacement(index, Padding, CheckedCoordinate(y), contentWidth, height));
            y += height;
            if (index + 1 < sourceSizes.Count)
            {
                y += Gap;
            }
        }

        var canvasHeight = CheckedCoordinate(y + Padding);
        ValidateCanvas(TargetWidth, canvasHeight);
        return new ImageCollageLayoutResult(TargetWidth, canvasHeight, placements);
    }

    private ImageCollageLayoutResult CalculateHorizontal(IReadOnlyList<PixelSize> sourceSizes)
    {
        ValidateDimension(TargetHeight, nameof(TargetHeight));
        var contentHeight = TargetHeight - (2 * Padding);
        if (contentHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Padding), "边距必须小于输出高度的一半。");
        }

        var placements = new List<ImageCollagePlacement>(sourceSizes.Count);
        long x = Padding;
        for (var index = 0; index < sourceSizes.Count; index++)
        {
            var source = sourceSizes[index];
            var width = Math.Max(1, (int)Math.Round(contentHeight * source.Width / (double)source.Height));
            placements.Add(new ImageCollagePlacement(index, CheckedCoordinate(x), Padding, width, contentHeight));
            x += width;
            if (index + 1 < sourceSizes.Count)
            {
                x += Gap;
            }
        }

        var canvasWidth = CheckedCoordinate(x + Padding);
        ValidateCanvas(canvasWidth, TargetHeight);
        return new ImageCollageLayoutResult(canvasWidth, TargetHeight, placements);
    }

    private ImageCollageLayoutResult CalculateGrid(IReadOnlyList<PixelSize> sourceSizes)
    {
        ValidateDimension(TargetWidth, nameof(TargetWidth));
        ValidateDimension(TargetHeight, nameof(TargetHeight));
        if (Columns is < 1 or > 20)
        {
            throw new ArgumentOutOfRangeException(nameof(Columns), "宫格列数必须在 1 到 20 之间。");
        }

        var rows = (sourceSizes.Count + Columns - 1) / Columns;
        var canvasWidth = CheckedCoordinate((2L * Padding) + ((long)Columns * TargetWidth) + ((long)(Columns - 1) * Gap));
        var canvasHeight = CheckedCoordinate((2L * Padding) + ((long)rows * TargetHeight) + ((long)(rows - 1) * Gap));
        ValidateCanvas(canvasWidth, canvasHeight);

        var placements = new List<ImageCollagePlacement>(sourceSizes.Count);
        for (var index = 0; index < sourceSizes.Count; index++)
        {
            var source = sourceSizes[index];
            var scale = Math.Min(TargetWidth / (double)source.Width, TargetHeight / (double)source.Height);
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            var row = index / Columns;
            var column = index % Columns;
            var cellX = Padding + (column * (TargetWidth + Gap));
            var cellY = Padding + (row * (TargetHeight + Gap));
            placements.Add(new ImageCollagePlacement(
                index,
                cellX + ((TargetWidth - width) / 2),
                cellY + ((TargetHeight - height) / 2),
                width,
                height));
        }

        return new ImageCollageLayoutResult(canvasWidth, canvasHeight, placements);
    }

    private static void ValidateDimension(int value, string parameterName)
    {
        if (value is < 1 or > 50000)
        {
            throw new ArgumentOutOfRangeException(parameterName, "输出尺寸必须在 1 到 50000 像素之间。");
        }
    }

    private static int CheckedCoordinate(long value)
    {
        if (value is < 1 or > 50000)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "拼接画布的单边不能超过 50000 像素。");
        }
        return (int)value;
    }

    private static void ValidateCanvas(int width, int height)
    {
        ValidateDimension(width, nameof(width));
        ValidateDimension(height, nameof(height));
        if ((long)width * height > MaximumCanvasPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "拼接画布不能超过 1 亿像素。");
        }
    }
}
