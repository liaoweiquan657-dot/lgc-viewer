using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LgcViewer.Core;

namespace LgcViewer.App;

internal static class ImageCollageEngine
{
    public static BitmapSource Compose(
        IReadOnlyList<BitmapSource> sources,
        ImageCollageLayoutResult layout,
        Color background) => Render(sources, layout, background, 1d);

    public static BitmapSource ComposePreview(
        IReadOnlyList<BitmapSource> sources,
        ImageCollageLayoutResult layout,
        Color background,
        int maximumWidth,
        int maximumHeight)
    {
        if (maximumWidth <= 0 || maximumHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumWidth));
        }

        var scale = Math.Min(1d, Math.Min(
            maximumWidth / (double)layout.CanvasWidth,
            maximumHeight / (double)layout.CanvasHeight));
        return Render(sources, layout, background, scale);
    }

    private static BitmapSource Render(
        IReadOnlyList<BitmapSource> sources,
        ImageCollageLayoutResult layout,
        Color background,
        double scale)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(layout);
        if (sources.Count == 0 || layout.Placements.Count != sources.Count)
        {
            throw new ArgumentException("拼接布局与图片数量不一致。", nameof(sources));
        }
        if (scale <= 0 || !double.IsFinite(scale))
        {
            throw new ArgumentOutOfRangeException(nameof(scale));
        }

        var pixelWidth = Math.Max(1, (int)Math.Round(layout.CanvasWidth * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(layout.CanvasHeight * scale));
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        var backgroundBrush = new SolidColorBrush(background);
        backgroundBrush.Freeze();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(backgroundBrush, null, new Rect(0, 0, pixelWidth, pixelHeight));
            foreach (var placement in layout.Placements)
            {
                if (placement.SourceIndex < 0 || placement.SourceIndex >= sources.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(layout), "拼接布局引用了不存在的图片。");
                }
                drawing.DrawImage(
                    sources[placement.SourceIndex],
                    new Rect(
                        placement.X * scale,
                        placement.Y * scale,
                        placement.Width * scale,
                        placement.Height * scale));
            }
        }

        var rendered = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }
}
