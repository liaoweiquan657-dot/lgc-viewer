namespace LgcViewer.Core;

public readonly record struct OverviewGeometry(
    bool IsVisible,
    double Scale,
    double ImageLeft,
    double ImageTop,
    double ImageWidth,
    double ImageHeight,
    double ViewportLeft,
    double ViewportTop,
    double ViewportWidth,
    double ViewportHeight);

public static class OverviewMath
{
    public static OverviewGeometry Calculate(
        double imageWidth,
        double imageHeight,
        int rotationDegrees,
        double zoom,
        double panX,
        double panY,
        double viewportWidth,
        double viewportHeight,
        double overviewWidth,
        double overviewHeight)
    {
        if (imageWidth <= 0
            || imageHeight <= 0
            || zoom <= 0
            || viewportWidth <= 0
            || viewportHeight <= 0
            || overviewWidth <= 0
            || overviewHeight <= 0)
        {
            return default;
        }

        var (rotatedWidth, rotatedHeight) = ViewportMath.RotatedExtent(
            imageWidth,
            imageHeight,
            rotationDegrees);
        var scale = Math.Min(overviewWidth / rotatedWidth, overviewHeight / rotatedHeight);
        var overviewImageWidth = rotatedWidth * scale;
        var overviewImageHeight = rotatedHeight * scale;
        var overviewImageLeft = (overviewWidth - overviewImageWidth) / 2.0;
        var overviewImageTop = (overviewHeight - overviewImageHeight) / 2.0;

        var displayedWidth = rotatedWidth * zoom;
        var displayedHeight = rotatedHeight * zoom;
        var imageScreenLeft = (viewportWidth - displayedWidth) / 2.0 + panX;
        var imageScreenTop = (viewportHeight - displayedHeight) / 2.0 + panY;

        var visibleLeft = Math.Clamp(-imageScreenLeft, 0, displayedWidth);
        var visibleTop = Math.Clamp(-imageScreenTop, 0, displayedHeight);
        var visibleRight = Math.Clamp(viewportWidth - imageScreenLeft, 0, displayedWidth);
        var visibleBottom = Math.Clamp(viewportHeight - imageScreenTop, 0, displayedHeight);
        var visibleWidth = Math.Max(0, visibleRight - visibleLeft);
        var visibleHeight = Math.Max(0, visibleBottom - visibleTop);

        return new OverviewGeometry(
            displayedWidth > viewportWidth + 0.5 || displayedHeight > viewportHeight + 0.5,
            scale,
            overviewImageLeft,
            overviewImageTop,
            overviewImageWidth,
            overviewImageHeight,
            overviewImageLeft + visibleLeft / zoom * scale,
            overviewImageTop + visibleTop / zoom * scale,
            visibleWidth / zoom * scale,
            visibleHeight / zoom * scale);
    }

    public static ZoomPanState PanForOverviewPoint(
        double imageWidth,
        double imageHeight,
        int rotationDegrees,
        double zoom,
        double viewportWidth,
        double viewportHeight,
        double overviewWidth,
        double overviewHeight,
        double overviewX,
        double overviewY)
    {
        var geometry = Calculate(
            imageWidth,
            imageHeight,
            rotationDegrees,
            zoom,
            0,
            0,
            viewportWidth,
            viewportHeight,
            overviewWidth,
            overviewHeight);
        if (geometry.Scale <= 0)
        {
            return new ZoomPanState(zoom, 0, 0);
        }

        var (rotatedWidth, rotatedHeight) = ViewportMath.RotatedExtent(
            imageWidth,
            imageHeight,
            rotationDegrees);
        var imageX = Math.Clamp(
            (overviewX - geometry.ImageLeft) / geometry.Scale,
            0,
            rotatedWidth);
        var imageY = Math.Clamp(
            (overviewY - geometry.ImageTop) / geometry.Scale,
            0,
            rotatedHeight);
        var displayedWidth = rotatedWidth * zoom;
        var displayedHeight = rotatedHeight * zoom;
        var requestedPanX = displayedWidth / 2.0 - imageX * zoom;
        var requestedPanY = displayedHeight / 2.0 - imageY * zoom;
        var maximumPanX = Math.Max(0, (displayedWidth - viewportWidth) / 2.0);
        var maximumPanY = Math.Max(0, (displayedHeight - viewportHeight) / 2.0);

        return new ZoomPanState(
            zoom,
            Math.Clamp(requestedPanX, -maximumPanX, maximumPanX),
            Math.Clamp(requestedPanY, -maximumPanY, maximumPanY));
    }
}
