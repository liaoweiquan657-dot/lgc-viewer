using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LgcViewer.App;

internal static class ImagePngNormalizer
{
    public static IReadOnlyList<string> NormalizeMany(IReadOnlyList<string> inputPaths, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var outputPaths = new List<string>(inputPaths.Count);
        for (var index = 0; index < inputPaths.Count; index++)
        {
            var inputPath = Path.GetFullPath(inputPaths[index]);
            var outputPath = Path.Combine(outputDirectory, $"{index + 1:0000}.png");
            Normalize(inputPath, outputPath);
            outputPaths.Add(outputPath);
        }

        return outputPaths;
    }

    private static void Normalize(string inputPath, string outputPath)
    {
        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("图片文件不存在。", inputPath);
        }

        BitmapSource oriented;
        if (MagickFallbackDecoder.PreferMagick(inputPath))
        {
            oriented = MagickFallbackDecoder.DecodeFirstFrame(inputPath);
        }
        else
        {
            try
            {
                var frame = DecodeFirstFrameWithWic(inputPath);
                oriented = ApplyExifOrientation(frame, ReadExifOrientation(frame));
            }
            catch (Exception wicError) when (MagickFallbackDecoder.IsSupported(inputPath))
            {
                try
                {
                    oriented = MagickFallbackDecoder.DecodeFirstFrame(inputPath);
                }
                catch (Exception fallbackError)
                {
                    throw new FileFormatException(
                        "Windows 与跨格式解码器都无法将该图片转换为 PDF。",
                        new AggregateException(wicError, fallbackError));
                }
            }
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(oriented));
        using var output = File.Create(outputPath);
        encoder.Save(output);
    }

    private static BitmapFrame DecodeFirstFrameWithWic(string inputPath)
    {
        if (string.Equals(Path.GetExtension(inputPath), ".ico", StringComparison.OrdinalIgnoreCase))
        {
            return DecodeIconFrame(inputPath);
        }

        using var stream = File.Open(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        if (frame.PixelWidth <= 1 && frame.PixelHeight <= 1 && MagickFallbackDecoder.IsSupported(inputPath))
        {
            throw new FileFormatException("Windows 图像组件只返回了可疑的 1×1 空白帧。");
        }

        return frame;
    }

    private static BitmapFrame DecodeIconFrame(string inputPath)
    {
        try
        {
            using var stream = File.Open(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(candidate => (long)candidate.PixelWidth * candidate.PixelHeight).First();
        }
        catch (Exception error) when (error is FileFormatException or NotSupportedException)
        {
            return DecodePngIconFrame(inputPath);
        }
    }

    private static BitmapFrame DecodePngIconFrame(string inputPath)
    {
        using var stream = File.Open(inputPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1)
        {
            throw new FileFormatException("该文件不是 Windows 图标。");
        }

        var entryCount = reader.ReadUInt16();
        if (entryCount == 0)
        {
            throw new FileFormatException("图标中不包含图像。");
        }

        (long Area, ushort BitDepth, uint Length, uint Offset)? best = null;
        for (var index = 0; index < entryCount; index++)
        {
            var widthByte = reader.ReadByte();
            var heightByte = reader.ReadByte();
            reader.ReadByte();
            reader.ReadByte();
            reader.ReadUInt16();
            var bitDepth = reader.ReadUInt16();
            var length = reader.ReadUInt32();
            var offset = reader.ReadUInt32();
            var width = widthByte == 0 ? 256 : widthByte;
            var height = heightByte == 0 ? 256 : heightByte;
            var candidate = ((long)width * height, bitDepth, length, offset);
            if (best is null || candidate.Item1 > best.Value.Area
                || (candidate.Item1 == best.Value.Area && candidate.bitDepth > best.Value.BitDepth))
            {
                best = candidate;
            }
        }

        var selected = best!.Value;
        if (selected.Offset > stream.Length || selected.Length > stream.Length - selected.Offset)
        {
            throw new FileFormatException("图标目录指向文件范围之外。");
        }

        stream.Position = selected.Offset;
        var payload = reader.ReadBytes(checked((int)selected.Length));
        ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (payload.Length < pngSignature.Length || !payload.AsSpan(0, pngSignature.Length).SequenceEqual(pngSignature))
        {
            throw new NotSupportedException("该旧式 ICO 位图无法由 Windows 图像组件解码。");
        }

        using var pngStream = new MemoryStream(payload, writable: false);
        var pngDecoder = new PngBitmapDecoder(pngStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return pngDecoder.Frames[0];
    }

    private static int ReadExifOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata)
            {
                var value = metadata.GetQuery("/app1/ifd/{ushort=274}");
                if (value is not null)
                {
                    return Math.Clamp(Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture), 1, 8);
                }
            }
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException)
        {
        }

        return 1;
    }

    private static BitmapSource ApplyExifOrientation(BitmapSource source, int orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => CreateTransform(new ScaleTransform(-1, 1), new RotateTransform(90)),
            6 => new RotateTransform(90),
            7 => CreateTransform(new ScaleTransform(-1, 1), new RotateTransform(270)),
            8 => new RotateTransform(270),
            _ => null
        };
        if (transform is null)
        {
            return source;
        }

        var transformed = new TransformedBitmap(source, transform);
        if (transformed.CanFreeze)
        {
            transformed.Freeze();
        }

        return transformed;
    }

    private static Transform CreateTransform(params Transform[] transforms)
    {
        var group = new TransformGroup();
        foreach (var transform in transforms)
        {
            group.Children.Add(transform);
        }

        return group;
    }
}
