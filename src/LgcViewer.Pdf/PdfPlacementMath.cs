namespace LgcViewer.Pdf;

public sealed record PdfPlacement(
    double X,
    double Y,
    double Width,
    double Height,
    bool RotateClockwise);

public static class PdfPlacementMath
{
    public static PdfPlacement Calculate(
        double sourceWidth,
        double sourceHeight,
        double cellX,
        double cellY,
        double cellWidth,
        double cellHeight,
        bool autoRotate,
        PdfScaleMode scaleMode)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || cellWidth <= 0 || cellHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "Source and cell dimensions must be positive.");
        }

        var normalFitScale = Math.Min(cellWidth / sourceWidth, cellHeight / sourceHeight);
        var rotatedFitScale = Math.Min(cellWidth / sourceHeight, cellHeight / sourceWidth);
        var rotate = autoRotate && rotatedFitScale > normalFitScale * 1.000001;
        var fittingWidth = rotate ? sourceHeight : sourceWidth;
        var fittingHeight = rotate ? sourceWidth : sourceHeight;
        var scale = scaleMode switch
        {
            PdfScaleMode.Fit => Math.Min(cellWidth / fittingWidth, cellHeight / fittingHeight),
            PdfScaleMode.Fill => Math.Max(cellWidth / fittingWidth, cellHeight / fittingHeight),
            PdfScaleMode.ActualSize => 1,
            _ => throw new ArgumentOutOfRangeException(nameof(scaleMode))
        };
        var drawnWidth = fittingWidth * scale;
        var drawnHeight = fittingHeight * scale;
        return new PdfPlacement(
            cellX + (cellWidth - drawnWidth) / 2,
            cellY + (cellHeight - drawnHeight) / 2,
            drawnWidth,
            drawnHeight,
            rotate);
    }
}
