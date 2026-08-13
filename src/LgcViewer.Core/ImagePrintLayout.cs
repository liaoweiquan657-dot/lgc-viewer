namespace LgcViewer.Core;

public enum ImagePrintPaper
{
    A4,
    A3,
    Letter,
    Photo4X6
}

public enum ImagePrintOrientation
{
    Portrait,
    Landscape
}

public enum ImagePrintMode
{
    Images,
    RepeatFirst
}

public readonly record struct ImagePrintPlacement(
    int PageIndex,
    int SourceIndex,
    int CellIndex,
    double XMillimeters,
    double YMillimeters,
    double WidthMillimeters,
    double HeightMillimeters);

public sealed record ImagePrintLayoutResult(
    double PaperWidthMillimeters,
    double PaperHeightMillimeters,
    int PageCount,
    IReadOnlyList<ImagePrintPlacement> Placements);

public sealed record ImagePrintLayoutOptions(
    ImagePrintPaper Paper,
    ImagePrintOrientation Orientation,
    ImagePrintMode Mode,
    int Rows,
    int Columns,
    double MarginMillimeters,
    double GapMillimeters,
    int RepeatCount)
{
    public ImagePrintLayoutResult Calculate(int sourceImageCount)
    {
        if (sourceImageCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceImageCount), "至少需要一张图片。");
        }
        if (Rows is < 1 or > 10 || Columns is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(Rows), "行数和列数必须在 1 到 10 之间。");
        }
        if (!double.IsFinite(MarginMillimeters) || !double.IsFinite(GapMillimeters)
            || MarginMillimeters is < 0 or > 100 || GapMillimeters is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(MarginMillimeters), "边距和间距必须在 0 到 100 毫米之间。");
        }
        if (Mode == ImagePrintMode.RepeatFirst && RepeatCount is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(RepeatCount), "证件照重复数必须在 1 到 500 之间。");
        }

        var (portraitWidth, portraitHeight) = Paper switch
        {
            ImagePrintPaper.A4 => (210d, 297d),
            ImagePrintPaper.A3 => (297d, 420d),
            ImagePrintPaper.Letter => (215.9d, 279.4d),
            ImagePrintPaper.Photo4X6 => (101.6d, 152.4d),
            _ => throw new ArgumentOutOfRangeException(nameof(Paper))
        };
        var (paperWidth, paperHeight) = Orientation == ImagePrintOrientation.Portrait
            ? (portraitWidth, portraitHeight)
            : (portraitHeight, portraitWidth);
        var contentWidth = paperWidth - (2 * MarginMillimeters) - ((Columns - 1) * GapMillimeters);
        var contentHeight = paperHeight - (2 * MarginMillimeters) - ((Rows - 1) * GapMillimeters);
        if (contentWidth <= 0 || contentHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MarginMillimeters), "边距和间距没有留下可打印区域。");
        }

        var cellWidth = contentWidth / Columns;
        var cellHeight = contentHeight / Rows;
        var itemCount = Mode == ImagePrintMode.Images ? sourceImageCount : RepeatCount;
        var cellsPerPage = checked(Rows * Columns);
        var pageCount = (itemCount + cellsPerPage - 1) / cellsPerPage;
        var placements = new List<ImagePrintPlacement>(itemCount);
        for (var itemIndex = 0; itemIndex < itemCount; itemIndex++)
        {
            var pageIndex = itemIndex / cellsPerPage;
            var cellIndex = itemIndex % cellsPerPage;
            var row = cellIndex / Columns;
            var column = cellIndex % Columns;
            placements.Add(new ImagePrintPlacement(
                pageIndex,
                Mode == ImagePrintMode.Images ? itemIndex : 0,
                cellIndex,
                MarginMillimeters + (column * (cellWidth + GapMillimeters)),
                MarginMillimeters + (row * (cellHeight + GapMillimeters)),
                cellWidth,
                cellHeight));
        }

        return new ImagePrintLayoutResult(paperWidth, paperHeight, pageCount, placements);
    }
}
