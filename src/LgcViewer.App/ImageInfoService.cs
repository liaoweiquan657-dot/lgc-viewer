using System.Collections;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;

namespace LgcViewer.App;

internal sealed record ImageInfoField(string Label, string Value);

internal sealed record ImageInfoSection(string Title, IReadOnlyList<ImageInfoField> Fields);

internal sealed record ImageInfoData(
    string FileName,
    string FullPath,
    string ExtensionLabel,
    string SizeLabel,
    int PixelWidth,
    int PixelHeight,
    int FrameCount,
    IReadOnlyList<ImageInfoSection> Sections);

internal static class ImageInfoService
{
    public static ImageInfoData Read(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var file = new FileInfo(fullPath);
        if (!file.Exists)
        {
            throw new FileNotFoundException("图片文件不存在。", fullPath);
        }

        var basic = new List<ImageInfoField>
        {
            new("文件名", file.Name),
            new("所在文件夹", file.DirectoryName ?? string.Empty),
            new("文件类型", FormatExtension(file.Extension)),
            new("文件大小", $"{FormatBytes(file.Length)}（{file.Length:N0} 字节）"),
            new("创建时间", file.CreationTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)),
            new("修改时间", file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture))
        };

        var image = new List<ImageInfoField>();
        var camera = new List<ImageInfoField>();
        var description = new List<ImageInfoField>();
        var location = new List<ImageInfoField>();
        var pixelWidth = 0;
        var pixelHeight = 0;
        var frameCount = 0;

        using (var stream = File.Open(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.DelayCreation,
                BitmapCacheOption.OnDemand);
            frameCount = decoder.Frames.Count;
            var frame = decoder.Frames[0];
            pixelWidth = frame.PixelWidth;
            pixelHeight = frame.PixelHeight;
            image.Add(new("像素尺寸", $"{pixelWidth:N0} × {pixelHeight:N0} 像素"));
            image.Add(new("宽高比", FormatAspectRatio(pixelWidth, pixelHeight)));
            image.Add(new("水平/垂直 DPI", $"{frame.DpiX:0.##} / {frame.DpiY:0.##}"));
            image.Add(new("像素格式", frame.Format.ToString()));
            image.Add(new("色深", $"{frame.Format.BitsPerPixel} 位/像素"));
            image.Add(new("帧/页数", frameCount.ToString(CultureInfo.InvariantCulture)));
            if (decoder.CodecInfo is not null && !string.IsNullOrWhiteSpace(decoder.CodecInfo.FriendlyName))
            {
                image.Add(new("解码器", decoder.CodecInfo.FriendlyName));
            }

            if (frame.ColorContexts is { Count: > 0 })
            {
                image.Add(new("色彩配置", $"包含 {frame.ColorContexts.Count} 个嵌入色彩上下文"));
            }

            if (frame.Metadata is BitmapMetadata metadata)
            {
                var orientation = QueryInteger(metadata,
                    "/app1/ifd/{ushort=274}",
                    "/ifd/{ushort=274}");
                if (orientation is >= 1 and <= 8)
                {
                    image.Add(new("EXIF 方向", FormatOrientation(orientation.Value)));
                }

                AddIfPresent(camera, "相机厂商", QueryText(metadata,
                    "/app1/ifd/{ushort=271}", "/ifd/{ushort=271}"));
                AddIfPresent(camera, "相机型号", QueryText(metadata,
                    "/app1/ifd/{ushort=272}", "/ifd/{ushort=272}"));
                AddIfPresent(camera, "镜头型号", QueryText(metadata,
                    "/app1/ifd/exif/{uint=42036}", "/ifd/exif/{uint=42036}",
                    "/app1/ifd/exif/{ushort=42036}", "/ifd/exif/{ushort=42036}",
                    "/app1/ifd/{uint=42036}", "/ifd/{uint=42036}",
                    "/app1/ifd/{ushort=42036}", "/ifd/{ushort=42036}"));
                AddIfPresent(camera, "拍摄时间", FormatExifDate(QueryText(metadata,
                    "/app1/ifd/exif/{uint=36867}",
                    "/ifd/exif/{uint=36867}",
                    "/app1/ifd/exif/{ushort=36867}",
                    "/ifd/exif/{ushort=36867}",
                    "/app1/ifd/{ushort=306}",
                    "/ifd/{ushort=306}")));

                var exposure = QueryRational(metadata,
                    "/app1/ifd/exif/{uint=33434}", "/ifd/exif/{uint=33434}",
                    "/app1/ifd/exif/{ushort=33434}", "/ifd/exif/{ushort=33434}",
                    "/app1/ifd/{uint=33434}", "/ifd/{uint=33434}",
                    "/app1/ifd/{ushort=33434}", "/ifd/{ushort=33434}");
                if (exposure is > 0)
                {
                    camera.Add(new("曝光时间", exposure < 1
                        ? $"1/{Math.Max(1, (int)Math.Round(1 / exposure.Value))} 秒"
                        : $"{exposure:0.###} 秒"));
                }

                var aperture = QueryRational(metadata,
                    "/app1/ifd/exif/{uint=33437}", "/ifd/exif/{uint=33437}",
                    "/app1/ifd/exif/{ushort=33437}", "/ifd/exif/{ushort=33437}",
                    "/app1/ifd/{uint=33437}", "/ifd/{uint=33437}",
                    "/app1/ifd/{ushort=33437}", "/ifd/{ushort=33437}");
                if (aperture is > 0)
                {
                    camera.Add(new("光圈", $"f/{aperture:0.#}"));
                }

                var iso = QueryInteger(metadata,
                    "/app1/ifd/exif/{uint=34855}", "/ifd/exif/{uint=34855}",
                    "/app1/ifd/exif/{ushort=34855}", "/ifd/exif/{ushort=34855}",
                    "/app1/ifd/{uint=34855}", "/ifd/{uint=34855}",
                    "/app1/ifd/{ushort=34855}", "/ifd/{ushort=34855}");
                if (iso is > 0)
                {
                    camera.Add(new("ISO", iso.Value.ToString(CultureInfo.InvariantCulture)));
                }

                var focalLength = QueryRational(metadata,
                    "/app1/ifd/exif/{uint=37386}", "/ifd/exif/{uint=37386}",
                    "/app1/ifd/exif/{ushort=37386}", "/ifd/exif/{ushort=37386}",
                    "/app1/ifd/{uint=37386}", "/ifd/{uint=37386}",
                    "/app1/ifd/{ushort=37386}", "/ifd/{ushort=37386}");
                if (focalLength is > 0)
                {
                    camera.Add(new("焦距", $"{focalLength:0.#} mm"));
                }

                AddIfPresent(description, "标题", TryReadMetadata(() => metadata.Title));
                AddIfPresent(description, "主题", TryReadMetadata(() => metadata.Subject));
                var authors = TryReadMetadata(() => metadata.Author);
                AddIfPresent(description, "作者", authors is null ? null : string.Join("、", authors));
                AddIfPresent(description, "备注", TryReadMetadata(() => metadata.Comment));
                var rating = TryReadMetadata(() => metadata.Rating);
                AddIfPresent(description, "评级", rating > 0 ? rating.ToString(CultureInfo.InvariantCulture) : null);

                var latitude = QueryGpsCoordinate(metadata, isLatitude: true);
                var longitude = QueryGpsCoordinate(metadata, isLatitude: false);
                if (latitude is not null && longitude is not null)
                {
                    location.Add(new("GPS 坐标", $"{latitude.Value:0.######}, {longitude.Value:0.######}"));
                }
            }
        }

        var sections = new List<ImageInfoSection>
        {
            new("文件", basic),
            new("图像", image)
        };
        if (camera.Count > 0)
        {
            sections.Add(new("拍摄信息", camera));
        }
        if (location.Count > 0)
        {
            sections.Add(new("位置", location));
        }
        if (description.Count > 0)
        {
            sections.Add(new("说明", description));
        }

        return new ImageInfoData(
            file.Name,
            fullPath,
            FormatExtension(file.Extension),
            FormatBytes(file.Length),
            pixelWidth,
            pixelHeight,
            frameCount,
            sections);
    }

    private static void AddIfPresent(ICollection<ImageInfoField> fields, string label, string? value)
    {
        value = CleanText(value);
        if (!string.IsNullOrWhiteSpace(value))
        {
            fields.Add(new ImageInfoField(label, value));
        }
    }

    private static T? TryReadMetadata<T>(Func<T> reader)
    {
        try
        {
            return reader();
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return default;
        }
    }

    private static string? QueryText(BitmapMetadata metadata, params string[] queries)
    {
        var value = Query(metadata, queries);
        return value switch
        {
            null => null,
            string text => CleanText(text),
            char[] characters => CleanText(new string(characters)),
            _ => CleanText(Convert.ToString(value, CultureInfo.InvariantCulture))
        };
    }

    private static int? QueryInteger(BitmapMetadata metadata, params string[] queries)
    {
        var value = Query(metadata, queries);
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static double? QueryRational(BitmapMetadata metadata, params string[] queries)
    {
        return ToRational(Query(metadata, queries));
    }

    private static object? Query(BitmapMetadata metadata, IEnumerable<string> queries)
    {
        foreach (var query in queries)
        {
            try
            {
                if (metadata.ContainsQuery(query))
                {
                    return metadata.GetQuery(query);
                }
            }
            catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException)
            {
            }
        }

        return null;
    }

    private static double? QueryGpsCoordinate(BitmapMetadata metadata, bool isLatitude)
    {
        var coordinateTag = isLatitude ? 2 : 4;
        var referenceTag = isLatitude ? 1 : 3;
        var coordinate = Query(metadata,
            new[]
            {
                $"/app1/ifd/gps/{{ushort={coordinateTag}}}",
                $"/ifd/gps/{{ushort={coordinateTag}}}"
            });
        var reference = QueryText(metadata,
            $"/app1/ifd/gps/{{ushort={referenceTag}}}",
            $"/ifd/gps/{{ushort={referenceTag}}}");
        if (coordinate is not IEnumerable sequence || coordinate is string)
        {
            return null;
        }

        var values = new List<double>();
        foreach (var item in sequence)
        {
            var rational = ToRational(item);
            if (rational is not null)
            {
                values.Add(rational.Value);
            }
        }
        if (values.Count < 3)
        {
            return null;
        }

        var result = values[0] + values[1] / 60d + values[2] / 3600d;
        if (string.Equals(reference, "S", StringComparison.OrdinalIgnoreCase)
            || string.Equals(reference, "W", StringComparison.OrdinalIgnoreCase))
        {
            result = -result;
        }
        return result;
    }

    private static double? ToRational(object? value)
    {
        try
        {
            if (value is ulong packed)
            {
                var numerator = packed & 0xffffffffUL;
                var denominator = packed >> 32;
                return denominator == 0 ? null : numerator / (double)denominator;
            }

            if (value is long signedPacked)
            {
                var packedValue = unchecked((ulong)signedPacked);
                var numerator = packedValue & 0xffffffffUL;
                var denominator = packedValue >> 32;
                return denominator == 0 ? null : numerator / (double)denominator;
            }

            if (value is uint or int or ushort or short or byte)
            {
                return Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
        }
        catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
        {
        }
        return null;
    }

    private static string FormatExifDate(string? value)
    {
        value = CleanText(value);
        if (DateTime.TryParseExact(
            value,
            "yyyy:MM:dd HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed))
        {
            return parsed.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
        }
        return value ?? string.Empty;
    }

    private static string? CleanText(string? value) => value?.Trim().TrimEnd('\0').Trim();

    private static string FormatExtension(string extension) =>
        string.IsNullOrWhiteSpace(extension)
            ? "未知格式"
            : $"{extension.TrimStart('.').ToUpperInvariant()} 图片";

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024L * 1024L => $"{bytes / 1024d / 1024d / 1024d:0.##} GB",
        >= 1024L * 1024L => $"{bytes / 1024d / 1024d:0.##} MB",
        >= 1024L => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B"
    };

    private static string FormatAspectRatio(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return "—";
        }
        var divisor = GreatestCommonDivisor(width, height);
        return $"{width / divisor}:{height / divisor}（{width / (double)height:0.###}）";
    }

    private static int GreatestCommonDivisor(int left, int right)
    {
        while (right != 0)
        {
            (left, right) = (right, left % right);
        }
        return Math.Abs(left);
    }

    private static string FormatOrientation(int orientation) => orientation switch
    {
        1 => "1 · 正常",
        2 => "2 · 水平镜像",
        3 => "3 · 旋转 180°",
        4 => "4 · 垂直镜像",
        5 => "5 · 镜像并旋转 90°",
        6 => "6 · 顺时针旋转 90°",
        7 => "7 · 镜像并旋转 270°",
        8 => "8 · 逆时针旋转 90°",
        _ => orientation.ToString(CultureInfo.InvariantCulture)
    };
}
