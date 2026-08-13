using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace LgcViewer.App;

internal enum ImageEditFilter
{
    Grayscale,
    AutoContrast,
    Warm,
    Cool,
    Invert,
    Sharpen,
    SoftBlur
}

internal enum ImageTextPlacement
{
    TopLeft,
    TopRight,
    Center,
    BottomLeft,
    BottomRight
}

internal static class ImageEditEngine
{
    public static BitmapSource LoadFirstFrame(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("找不到要编辑的图片。", path);
        }

        return ToBgra32(MagickFallbackDecoder.DecodeFirstFrame(path));
    }

    public static BitmapSource Crop(BitmapSource source, Int32Rect region)
    {
        var normalized = ToBgra32(source);
        var valid = ClampRegion(region, normalized.PixelWidth, normalized.PixelHeight);
        if (valid.Width < 2 || valid.Height < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(region), "裁剪区域至少需要 2×2 像素。");
        }

        var stride = checked(valid.Width * 4);
        var pixels = new byte[checked(stride * valid.Height)];
        normalized.CopyPixels(valid, pixels, stride, 0);
        return CreateBitmap(valid.Width, valid.Height, pixels, normalized.DpiX, normalized.DpiY);
    }

    public static BitmapSource Resize(BitmapSource source, int width, int height)
    {
        if (width is < 1 or > 50000 || height is < 1 or > 50000)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "输出尺寸必须在 1 到 50000 像素之间。");
        }

        if ((long)width * height > 150_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "输出图片不能超过 1.5 亿像素。");
        }

        var normalized = ToBgra32(source);
        if (width == normalized.PixelWidth && height == normalized.PixelHeight)
        {
            return CloneFrozen(normalized);
        }

        var sourceWidth = normalized.PixelWidth;
        var sourceHeight = normalized.PixelHeight;
        var sourceStride = checked(sourceWidth * 4);
        var sourcePixels = new byte[checked(sourceStride * sourceHeight)];
        normalized.CopyPixels(sourcePixels, sourceStride, 0);

        var destinationStride = checked(width * 4);
        var destinationPixels = new byte[checked(destinationStride * height)];
        var scaleX = sourceWidth / (double)width;
        var scaleY = sourceHeight / (double)height;

        for (var y = 0; y < height; y++)
        {
            var sourceY = ((y + 0.5) * scaleY) - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sourceY), 0, sourceHeight - 1);
            var y1 = Math.Min(sourceHeight - 1, y0 + 1);
            var fy = Math.Clamp(sourceY - y0, 0, 1);
            for (var x = 0; x < width; x++)
            {
                var sourceX = ((x + 0.5) * scaleX) - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(sourceX), 0, sourceWidth - 1);
                var x1 = Math.Min(sourceWidth - 1, x0 + 1);
                var fx = Math.Clamp(sourceX - x0, 0, 1);
                var destinationOffset = (y * destinationStride) + (x * 4);

                for (var channel = 0; channel < 4; channel++)
                {
                    var topLeft = sourcePixels[(y0 * sourceStride) + (x0 * 4) + channel];
                    var topRight = sourcePixels[(y0 * sourceStride) + (x1 * 4) + channel];
                    var bottomLeft = sourcePixels[(y1 * sourceStride) + (x0 * 4) + channel];
                    var bottomRight = sourcePixels[(y1 * sourceStride) + (x1 * 4) + channel];
                    var top = topLeft + ((topRight - topLeft) * fx);
                    var bottom = bottomLeft + ((bottomRight - bottomLeft) * fx);
                    destinationPixels[destinationOffset + channel] = (byte)Math.Clamp(
                        (int)Math.Round(top + ((bottom - top) * fy)),
                        0,
                        255);
                }
            }
        }

        return CreateBitmap(width, height, destinationPixels, normalized.DpiX, normalized.DpiY);
    }

    public static BitmapSource Rotate90(BitmapSource source, bool clockwise)
    {
        var normalized = ToBgra32(source);
        var sourceWidth = normalized.PixelWidth;
        var sourceHeight = normalized.PixelHeight;
        var sourceStride = checked(sourceWidth * 4);
        var sourcePixels = new byte[checked(sourceStride * sourceHeight)];
        normalized.CopyPixels(sourcePixels, sourceStride, 0);

        var width = sourceHeight;
        var height = sourceWidth;
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sourceX = clockwise ? y : sourceWidth - 1 - y;
                var sourceY = clockwise ? sourceHeight - 1 - x : x;
                Buffer.BlockCopy(
                    sourcePixels,
                    (sourceY * sourceStride) + (sourceX * 4),
                    pixels,
                    (y * stride) + (x * 4),
                    4);
            }
        }

        return CreateBitmap(width, height, pixels, normalized.DpiY, normalized.DpiX);
    }

    public static BitmapSource Rotate(BitmapSource source, double degrees)
    {
        if (!double.IsFinite(degrees) || degrees is < -45 or > 45)
        {
            throw new ArgumentOutOfRangeException(nameof(degrees), "扶正角度必须在 -45° 到 45° 之间。");
        }

        if (Math.Abs(degrees) < 0.01)
        {
            return CloneFrozen(ToBgra32(source));
        }

        using var input = new MemoryStream(EncodePng(source), writable: false);
        using var image = new MagickImage(input, MagickFormat.Png)
        {
            BackgroundColor = MagickColors.Transparent
        };
        image.Rotate(degrees);
        using var output = new MemoryStream();
        image.Write(output, MagickFormat.Png);
        return DecodePng(output.ToArray());
    }

    public static BitmapSource AutoDeskew(BitmapSource source)
    {
        using var input = new MemoryStream(EncodePng(source), writable: false);
        using var image = new MagickImage(input, MagickFormat.Png)
        {
            BackgroundColor = MagickColors.Transparent
        };
        image.DeskewAndCrop(new Percentage(40));
        using var output = new MemoryStream();
        image.Write(output, MagickFormat.Png);
        return DecodePng(output.ToArray());
    }

    public static BitmapSource Flip(BitmapSource source, bool horizontal)
    {
        var normalized = ToBgra32(source);
        var width = normalized.PixelWidth;
        var height = normalized.PixelHeight;
        var stride = checked(width * 4);
        var sourcePixels = new byte[checked(stride * height)];
        var pixels = new byte[sourcePixels.Length];
        normalized.CopyPixels(sourcePixels, stride, 0);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sourceX = horizontal ? width - 1 - x : x;
                var sourceY = horizontal ? y : height - 1 - y;
                Buffer.BlockCopy(
                    sourcePixels,
                    (sourceY * stride) + (sourceX * 4),
                    pixels,
                    (y * stride) + (x * 4),
                    4);
            }
        }

        return CreateBitmap(width, height, pixels, normalized.DpiX, normalized.DpiY);
    }

    public static BitmapSource ApplyFilter(BitmapSource source, ImageEditFilter filter)
    {
        var normalized = ToBgra32(source);
        var width = normalized.PixelWidth;
        var height = normalized.PixelHeight;
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        normalized.CopyPixels(pixels, stride, 0);

        if (filter is ImageEditFilter.Sharpen or ImageEditFilter.SoftBlur)
        {
            var kernel = filter == ImageEditFilter.Sharpen
                ? new[] { 0, -1, 0, -1, 5, -1, 0, -1, 0 }
                : new[] { 1, 1, 1, 1, 1, 1, 1, 1, 1 };
            var divisor = filter == ImageEditFilter.SoftBlur ? 9 : 1;
            return ApplyKernel(normalized, pixels, kernel, divisor);
        }

        if (filter == ImageEditFilter.AutoContrast)
        {
            ApplyAutoContrast(pixels);
            return CreateBitmap(width, height, pixels, normalized.DpiX, normalized.DpiY);
        }

        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var blue = pixels[offset];
            var green = pixels[offset + 1];
            var red = pixels[offset + 2];
            switch (filter)
            {
                case ImageEditFilter.Grayscale:
                    var gray = (byte)Math.Clamp((int)Math.Round((red * 0.299) + (green * 0.587) + (blue * 0.114)), 0, 255);
                    pixels[offset] = gray;
                    pixels[offset + 1] = gray;
                    pixels[offset + 2] = gray;
                    break;
                case ImageEditFilter.Warm:
                    pixels[offset] = ClampByte(blue - 12);
                    pixels[offset + 1] = ClampByte(green + 4);
                    pixels[offset + 2] = ClampByte(red + 18);
                    break;
                case ImageEditFilter.Cool:
                    pixels[offset] = ClampByte(blue + 18);
                    pixels[offset + 1] = ClampByte(green + 3);
                    pixels[offset + 2] = ClampByte(red - 12);
                    break;
                case ImageEditFilter.Invert:
                    pixels[offset] = (byte)(255 - blue);
                    pixels[offset + 1] = (byte)(255 - green);
                    pixels[offset + 2] = (byte)(255 - red);
                    break;
            }
        }

        return CreateBitmap(width, height, pixels, normalized.DpiX, normalized.DpiY);
    }

    public static BitmapSource Mosaic(BitmapSource source, Int32Rect region, int blockSize)
    {
        var normalized = ToBgra32(source);
        var width = normalized.PixelWidth;
        var height = normalized.PixelHeight;
        var valid = ClampRegion(region, width, height);
        if (valid.Width < 2 || valid.Height < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(region), "马赛克区域至少需要 2×2 像素。");
        }

        blockSize = Math.Clamp(blockSize, 2, 100);
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        normalized.CopyPixels(pixels, stride, 0);
        for (var blockY = valid.Y; blockY < valid.Y + valid.Height; blockY += blockSize)
        {
            for (var blockX = valid.X; blockX < valid.X + valid.Width; blockX += blockSize)
            {
                var blockRight = Math.Min(valid.X + valid.Width, blockX + blockSize);
                var blockBottom = Math.Min(valid.Y + valid.Height, blockY + blockSize);
                long blue = 0;
                long green = 0;
                long red = 0;
                long alpha = 0;
                var count = 0;
                for (var y = blockY; y < blockBottom; y++)
                {
                    for (var x = blockX; x < blockRight; x++)
                    {
                        var offset = (y * stride) + (x * 4);
                        blue += pixels[offset];
                        green += pixels[offset + 1];
                        red += pixels[offset + 2];
                        alpha += pixels[offset + 3];
                        count++;
                    }
                }

                var averageBlue = (byte)(blue / count);
                var averageGreen = (byte)(green / count);
                var averageRed = (byte)(red / count);
                var averageAlpha = (byte)(alpha / count);
                for (var y = blockY; y < blockBottom; y++)
                {
                    for (var x = blockX; x < blockRight; x++)
                    {
                        var offset = (y * stride) + (x * 4);
                        pixels[offset] = averageBlue;
                        pixels[offset + 1] = averageGreen;
                        pixels[offset + 2] = averageRed;
                        pixels[offset + 3] = averageAlpha;
                    }
                }
            }
        }

        return CreateBitmap(width, height, pixels, normalized.DpiX, normalized.DpiY);
    }

    public static BitmapSource AddText(
        BitmapSource source,
        string text,
        double fontSize,
        Color color,
        double opacity,
        ImageTextPlacement placement,
        bool watermark)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("请输入要添加的文字。", nameof(text));
        }

        var normalized = ToBgra32(source);
        fontSize = Math.Clamp(fontSize, 8, Math.Max(8, Math.Min(normalized.PixelWidth, normalized.PixelHeight) / 2d));
        opacity = Math.Clamp(opacity, 0.05, 1);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(normalized, new Rect(0, 0, normalized.PixelWidth, normalized.PixelHeight));
            var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), color.R, color.G, color.B));
            brush.Freeze();
            var formatted = new FormattedText(
                text.Trim(),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, watermark ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                fontSize,
                brush,
                1.0)
            {
                MaxTextWidth = Math.Max(20, normalized.PixelWidth * 0.88),
                TextAlignment = System.Windows.TextAlignment.Left
            };

            var padding = Math.Max(10, Math.Min(normalized.PixelWidth, normalized.PixelHeight) * 0.025);
            var point = ResolveTextPosition(
                placement,
                normalized.PixelWidth,
                normalized.PixelHeight,
                formatted.Width,
                formatted.Height,
                padding);
            var shadow = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 150), 0, 0, 0));
            shadow.Freeze();
            if (watermark)
            {
                context.DrawRoundedRectangle(
                    new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 92), 0, 0, 0)),
                    null,
                    new Rect(point.X - padding * 0.45, point.Y - padding * 0.25, formatted.Width + padding * 0.9, formatted.Height + padding * 0.5),
                    padding * 0.3,
                    padding * 0.3);
            }

            if (color.R + color.G + color.B > 600)
            {
                var shadowText = new FormattedText(
                    text.Trim(),
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Microsoft YaHei UI"),
                    fontSize,
                    shadow,
                    1.0)
                {
                    MaxTextWidth = formatted.MaxTextWidth
                };
                context.DrawText(shadowText, new Point(point.X + 2, point.Y + 2));
            }

            context.DrawText(formatted, point);
        }

        var rendered = new RenderTargetBitmap(
            normalized.PixelWidth,
            normalized.PixelHeight,
            normalized.DpiX,
            normalized.DpiY,
            PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return ToBgra32(rendered);
    }

    public static byte[] EncodePng(BitmapSource source)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static BitmapSource DecodePng(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return ToBgra32(decoder.Frames[0]);
    }

    public static void Save(BitmapSource source, string path, int quality)
    {
        var fullPath = Path.GetFullPath(path);
        var extension = Path.GetExtension(fullPath).ToLowerInvariant();
        quality = Math.Clamp(quality, 1, 100);
        var normalized = extension is ".jpg" or ".jpeg" or ".jpe" or ".jfif"
            ? FlattenOnWhite(source)
            : ToBgra32(source);
        BitmapEncoder? encoder = extension switch
        {
            ".png" => new PngBitmapEncoder(),
            ".jpg" or ".jpeg" or ".jpe" or ".jfif" => new JpegBitmapEncoder { QualityLevel = quality },
            ".bmp" or ".dib" => new BmpBitmapEncoder(),
            ".gif" => new GifBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Zip },
            _ => null
        };

        if (encoder is not null)
        {
            encoder.Frames.Add(BitmapFrame.Create(normalized));
            using var stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(stream);
            return;
        }

        if (extension is ".webp" or ".avif")
        {
            using var pngStream = new MemoryStream(EncodePng(normalized), writable: false);
            using var image = new MagickImage(pngStream, MagickFormat.Png);
            image.Quality = (uint)quality;
            image.Write(fullPath, extension == ".webp" ? MagickFormat.WebP : MagickFormat.Avif);
            return;
        }

        throw new NotSupportedException("编辑器当前可导出 PNG、JPG、GIF、WebP、AVIF、BMP 和 TIFF。");
    }

    private static BitmapSource ApplyKernel(BitmapSource source, byte[] sourcePixels, int[] kernel, int divisor)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = checked(width * 4);
        var pixels = (byte[])sourcePixels.Clone();
        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    var sum = 0;
                    var kernelIndex = 0;
                    for (var offsetY = -1; offsetY <= 1; offsetY++)
                    {
                        for (var offsetX = -1; offsetX <= 1; offsetX++)
                        {
                            sum += sourcePixels[((y + offsetY) * stride) + ((x + offsetX) * 4) + channel] * kernel[kernelIndex++];
                        }
                    }

                    pixels[(y * stride) + (x * 4) + channel] = ClampByte(sum / divisor);
                }
            }
        }

        return CreateBitmap(width, height, pixels, source.DpiX, source.DpiY);
    }

    private static void ApplyAutoContrast(byte[] pixels)
    {
        var minimum = new[] { 255, 255, 255 };
        var maximum = new[] { 0, 0, 0 };
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                minimum[channel] = Math.Min(minimum[channel], pixels[offset + channel]);
                maximum[channel] = Math.Max(maximum[channel], pixels[offset + channel]);
            }
        }

        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                var range = maximum[channel] - minimum[channel];
                if (range > 0)
                {
                    pixels[offset + channel] = (byte)(((pixels[offset + channel] - minimum[channel]) * 255) / range);
                }
            }
        }
    }

    private static Point ResolveTextPosition(
        ImageTextPlacement placement,
        double width,
        double height,
        double textWidth,
        double textHeight,
        double padding) => placement switch
    {
        ImageTextPlacement.TopLeft => new Point(padding, padding),
        ImageTextPlacement.TopRight => new Point(Math.Max(padding, width - textWidth - padding), padding),
        ImageTextPlacement.Center => new Point(Math.Max(padding, (width - textWidth) / 2), Math.Max(padding, (height - textHeight) / 2)),
        ImageTextPlacement.BottomLeft => new Point(padding, Math.Max(padding, height - textHeight - padding)),
        _ => new Point(Math.Max(padding, width - textWidth - padding), Math.Max(padding, height - textHeight - padding))
    };

    private static BitmapSource FlattenOnWhite(BitmapSource source)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
            context.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
        }

        var rendered = new RenderTargetBitmap(source.PixelWidth, source.PixelHeight, source.DpiX, source.DpiY, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    private static BitmapSource ToBgra32(BitmapSource source)
    {
        BitmapSource converted = source;
        if (source.Format != PixelFormats.Bgra32)
        {
            var formatConverted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            formatConverted.Freeze();
            converted = formatConverted;
        }

        var stride = checked(converted.PixelWidth * 4);
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        return CreateBitmap(converted.PixelWidth, converted.PixelHeight, pixels, converted.DpiX, converted.DpiY);
    }

    private static BitmapSource CreateBitmap(int width, int height, byte[] pixels, double dpiX, double dpiY)
    {
        var bitmap = BitmapSource.Create(
            width,
            height,
            dpiX > 0 ? dpiX : 96,
            dpiY > 0 ? dpiY : 96,
            PixelFormats.Bgra32,
            null,
            pixels,
            checked(width * 4));
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource CloneFrozen(BitmapSource source)
    {
        var clone = source.Clone();
        if (clone.CanFreeze)
        {
            clone.Freeze();
        }

        return clone;
    }

    private static Int32Rect ClampRegion(Int32Rect region, int width, int height)
    {
        var x = Math.Clamp(region.X, 0, Math.Max(0, width - 1));
        var y = Math.Clamp(region.Y, 0, Math.Max(0, height - 1));
        var right = Math.Clamp(region.X + region.Width, x + 1, width);
        var bottom = Math.Clamp(region.Y + region.Height, y + 1, height);
        return new Int32Rect(x, y, right - x, bottom - y);
    }

    private static byte ClampByte(int value) => (byte)Math.Clamp(value, 0, 255);
}
