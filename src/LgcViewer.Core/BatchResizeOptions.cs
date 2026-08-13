namespace LgcViewer.Core;

public enum BatchResizeMode
{
    LongEdge,
    FitBox,
    Exact
}

public readonly record struct PixelSize(int Width, int Height);

public sealed record BatchResizeOptions(
    bool Enabled,
    BatchResizeMode Mode,
    int Width,
    int Height,
    bool AllowUpscale)
{
    public static BatchResizeOptions Disabled { get; } = new(false, BatchResizeMode.LongEdge, 1920, 1080, false);

    public PixelSize Calculate(int sourceWidth, int sourceHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceWidth), "源图片尺寸必须大于 0。");
        }

        if (!Enabled)
        {
            return new PixelSize(sourceWidth, sourceHeight);
        }

        var targetWidth = Math.Clamp(Width, 1, 50000);
        var targetHeight = Math.Clamp(Height, 1, 50000);
        if (Mode == BatchResizeMode.Exact)
        {
            return new PixelSize(
                AllowUpscale ? targetWidth : Math.Min(sourceWidth, targetWidth),
                AllowUpscale ? targetHeight : Math.Min(sourceHeight, targetHeight));
        }

        var scale = Mode == BatchResizeMode.LongEdge
            ? targetWidth / (double)Math.Max(sourceWidth, sourceHeight)
            : Math.Min(targetWidth / (double)sourceWidth, targetHeight / (double)sourceHeight);
        if (!AllowUpscale)
        {
            scale = Math.Min(1, scale);
        }

        return new PixelSize(
            Math.Max(1, (int)Math.Round(sourceWidth * scale)),
            Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }
}
