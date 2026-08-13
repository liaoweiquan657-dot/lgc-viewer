using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LgcViewer.App;

/// <summary>
/// WPF 的 Image 显示路径在非 96 DPI 位图上会渲染为全黑（软件光栅化对
/// DPI 元数据与元素尺寸的交互处理异常）。所有主显示帧统一归一化到 96 DPI。
/// </summary>
internal static class BitmapDpiNormalizer
{
    private const double TargetDpi = 96;

    public static BitmapSource Normalize(BitmapSource source)
    {
        if (Math.Abs(source.DpiX - TargetDpi) < 0.01
            && Math.Abs(source.DpiY - TargetDpi) < 0.01)
        {
            return source;
        }

        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(converted.PixelWidth * 4);
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        var normalized = BitmapSource.Create(
            converted.PixelWidth,
            converted.PixelHeight,
            TargetDpi,
            TargetDpi,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        if (normalized.CanFreeze)
        {
            normalized.Freeze();
        }

        return normalized;
    }
}
