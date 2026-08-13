namespace LgcViewer.Core;

public readonly record struct ZoomPanState(double Zoom, double PanX, double PanY);

public static class ViewportMath
{
    public const double MinimumZoom = 0.05;
    public const double MaximumZoom = 16.0;

    public static int NormalizeRotation(int degrees)
    {
        var normalized = degrees % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }

    public static (double Width, double Height) RotatedExtent(
        double imageWidth,
        double imageHeight,
        int rotationDegrees)
    {
        var rotation = NormalizeRotation(rotationDegrees);
        return rotation is 90 or 270
            ? (imageHeight, imageWidth)
            : (imageWidth, imageHeight);
    }

    public static double CalculateFitZoom(
        double imageWidth,
        double imageHeight,
        double viewportWidth,
        double viewportHeight,
        int rotationDegrees,
        double padding = 24)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
        {
            return 1.0;
        }

        var (rotatedWidth, rotatedHeight) = RotatedExtent(imageWidth, imageHeight, rotationDegrees);
        var availableWidth = Math.Max(1, viewportWidth - padding * 2);
        var availableHeight = Math.Max(1, viewportHeight - padding * 2);
        return ClampZoom(Math.Min(availableWidth / rotatedWidth, availableHeight / rotatedHeight));
    }

    public static double ClampZoom(double zoom) => Math.Clamp(zoom, MinimumZoom, MaximumZoom);

    public static ZoomPanState ZoomAt(
        ZoomPanState current,
        double requestedZoom,
        double anchorX,
        double anchorY,
        double viewportCenterX,
        double viewportCenterY)
    {
        var nextZoom = ClampZoom(requestedZoom);
        if (Math.Abs(nextZoom - current.Zoom) < 0.0000001)
        {
            return current;
        }

        var factor = nextZoom / current.Zoom;
        var relativeX = anchorX - viewportCenterX - current.PanX;
        var relativeY = anchorY - viewportCenterY - current.PanY;
        return new ZoomPanState(
            nextZoom,
            anchorX - viewportCenterX - relativeX * factor,
            anchorY - viewportCenterY - relativeY * factor);
    }

    public static bool CanPan(
        double imageWidth,
        double imageHeight,
        double zoom,
        double viewportWidth,
        double viewportHeight,
        int rotationDegrees)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
        {
            return false;
        }

        var (rotatedWidth, rotatedHeight) = RotatedExtent(imageWidth, imageHeight, rotationDegrees);
        return rotatedWidth * zoom > viewportWidth + 0.01
            || rotatedHeight * zoom > viewportHeight + 0.01;
    }

    public static ZoomPanState ClampPan(
        ZoomPanState current,
        double imageWidth,
        double imageHeight,
        double viewportWidth,
        double viewportHeight,
        int rotationDegrees)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
        {
            return current;
        }

        var (rotatedWidth, rotatedHeight) = RotatedExtent(imageWidth, imageHeight, rotationDegrees);
        // 图片小于视口时仍允许拖动（中心可拖到视口边缘，最多一半移出），
        // 与竞品“缩小状态也能拖动”的体验一致；图片大于视口时维持边缘对齐钳制。
        var maximumPanX = rotatedWidth * current.Zoom > viewportWidth
            ? (rotatedWidth * current.Zoom - viewportWidth) / 2.0
            : viewportWidth / 2.0;
        var maximumPanY = rotatedHeight * current.Zoom > viewportHeight
            ? (rotatedHeight * current.Zoom - viewportHeight) / 2.0
            : viewportHeight / 2.0;
        return current with
        {
            PanX = Math.Clamp(current.PanX, -maximumPanX, maximumPanX),
            PanY = Math.Clamp(current.PanY, -maximumPanY, maximumPanY)
        };
    }
}
