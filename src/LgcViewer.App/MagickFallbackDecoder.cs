using System.IO;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace LgcViewer.App;

internal static class MagickFallbackDecoder
{
    private const long LargeImageThresholdPixels = 50_000_000;
    private const int LargeImagePreviewMaximumDimension = 4096;
    private const int MaximumFrames = 256;

    private static readonly HashSet<string> WicPreferredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".dib", ".gif", ".ico", ".jfif", ".jpe", ".jpeg", ".jpg",
        ".png", ".tif", ".tiff", ".webp"
    };

    private static readonly IReadOnlyDictionary<string, MagickFormat> Formats =
        new Dictionary<string, MagickFormat>(StringComparer.OrdinalIgnoreCase)
        {
            [".3fr"] = MagickFormat.ThreeFr,
            [".aai"] = MagickFormat.Aai,
            [".ai"] = MagickFormat.Ai,
            [".arw"] = MagickFormat.Arw,
            [".avif"] = MagickFormat.Avif,
            [".avs"] = MagickFormat.Avs,
            [".bmp"] = MagickFormat.Bmp,
            [".cal"] = MagickFormat.Cal,
            [".cals"] = MagickFormat.Cals,
            [".cin"] = MagickFormat.Cin,
            [".cur"] = MagickFormat.Cur,
            [".cr2"] = MagickFormat.Cr2,
            [".cr3"] = MagickFormat.Cr3,
            [".crw"] = MagickFormat.Crw,
            [".dcr"] = MagickFormat.Dcr,
            [".dcx"] = MagickFormat.Dcx,
            [".dds"] = MagickFormat.Dds,
            [".dib"] = MagickFormat.Dib,
            [".dng"] = MagickFormat.Dng,
            [".dpx"] = MagickFormat.Dpx,
            [".exr"] = MagickFormat.Exr,
            [".farbfeld"] = MagickFormat.Farbfeld,
            [".ff"] = MagickFormat.Ff,
            [".fff"] = MagickFormat.Fff,
            [".fl32"] = MagickFormat.Fl32,
            [".emf"] = MagickFormat.Emf,
            [".g3"] = MagickFormat.G3,
            [".gif"] = MagickFormat.Gif,
            [".hdr"] = MagickFormat.Hdr,
            [".heic"] = MagickFormat.Heic,
            [".hrz"] = MagickFormat.Hrz,
            [".ico"] = MagickFormat.Ico,
            [".iiq"] = MagickFormat.Iiq,
            [".j2c"] = MagickFormat.J2c,
            [".j2k"] = MagickFormat.J2k,
            [".jfif"] = MagickFormat.Jpeg,
            [".jng"] = MagickFormat.Jng,
            [".jp2"] = MagickFormat.Jp2,
            [".jpc"] = MagickFormat.Jpc,
            [".jpe"] = MagickFormat.Jpeg,
            [".jpeg"] = MagickFormat.Jpeg,
            [".jpg"] = MagickFormat.Jpeg,
            [".jpm"] = MagickFormat.Jpm,
            [".jps"] = MagickFormat.Jps,
            [".jxl"] = MagickFormat.Jxl,
            [".kdc"] = MagickFormat.Kdc,
            [".mat"] = MagickFormat.Mat,
            [".mdc"] = MagickFormat.Mdc,
            [".mef"] = MagickFormat.Mef,
            [".miff"] = MagickFormat.Miff,
            [".mng"] = MagickFormat.Mng,
            [".mos"] = MagickFormat.Mos,
            [".mrw"] = MagickFormat.Mrw,
            [".mtv"] = MagickFormat.Mtv,
            [".nef"] = MagickFormat.Nef,
            [".nrw"] = MagickFormat.Nrw,
            [".orf"] = MagickFormat.Orf,
            [".otb"] = MagickFormat.Otb,
            [".pam"] = MagickFormat.Pam,
            [".pbm"] = MagickFormat.Pbm,
            [".pcd"] = MagickFormat.Pcd,
            [".pct"] = MagickFormat.Pct,
            [".pcx"] = MagickFormat.Pcx,
            [".pef"] = MagickFormat.Pef,
            [".pfm"] = MagickFormat.Pfm,
            [".pgm"] = MagickFormat.Pgm,
            [".pgx"] = MagickFormat.Pgx,
            [".phm"] = MagickFormat.Phm,
            [".png"] = MagickFormat.Png,
            [".pjpeg"] = MagickFormat.Pjpeg,
            [".pnm"] = MagickFormat.Pnm,
            [".ppm"] = MagickFormat.Ppm,
            [".pict"] = MagickFormat.Pict,
            [".psb"] = MagickFormat.Psb,
            [".psd"] = MagickFormat.Psd,
            [".ptif"] = MagickFormat.Ptif,
            [".qoi"] = MagickFormat.Qoi,
            [".raf"] = MagickFormat.Raf,
            [".ras"] = MagickFormat.Ras,
            [".raw"] = MagickFormat.Raw,
            [".rw2"] = MagickFormat.Rw2,
            [".sf3"] = MagickFormat.Sf3,
            [".sgi"] = MagickFormat.Sgi,
            [".sr2"] = MagickFormat.Sr2,
            [".srf"] = MagickFormat.Srf,
            [".sti"] = MagickFormat.Sti,
            [".sun"] = MagickFormat.Sun,
            [".svg"] = MagickFormat.Svg,
            [".svgz"] = MagickFormat.Svgz,
            [".targa"] = MagickFormat.Tga,
            [".tga"] = MagickFormat.Tga,
            [".tif"] = MagickFormat.Tiff,
            [".tiff"] = MagickFormat.Tiff,
            [".tiff64"] = MagickFormat.Tiff64,
            [".wap"] = MagickFormat.Wbmp,
            [".wbm"] = MagickFormat.Wbmp,
            [".wbmp"] = MagickFormat.Wbmp,
            [".webp"] = MagickFormat.WebP,
            [".wmf"] = MagickFormat.Wmf,
            [".wpg"] = MagickFormat.Wpg,
            [".xbm"] = MagickFormat.Xbm,
            [".xpm"] = MagickFormat.Xpm
        };

    private static int _initialized;

    private static void EnsureInitialized()
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
        {
            return;
        }

        // 超大 PSD/PSB 合成图可达 186MP+（约 745MB/帧缓存），默认 1GiB 磁盘缓存
        // 会在 Magick 报 "cache resources exhausted"。提高磁盘/映射上限让 Magick
        // 在内存受限时安全溢写到临时目录，而不是直接打开失败。
        // 注意：只在真正使用 Magick 解码时才初始化，避免仅查看 WIC 格式时
        // 也加载 Magick 原生库（约 80MB 私有内存）。
        MagickNET.SetEnvironmentVariable("MAGICK_MEMORY_LIMIT", "512MiB");
        MagickNET.SetEnvironmentVariable("MAGICK_MAP_LIMIT", "2GiB");
        MagickNET.SetEnvironmentVariable("MAGICK_DISK_LIMIT", "8GiB");
        var tempDirectory = Path.Combine(Path.GetTempPath(), "LgcViewer", "Magick");
        Directory.CreateDirectory(tempDirectory);
        MagickNET.SetTempDirectory(tempDirectory);
    }

    public static IReadOnlyCollection<string> SupportedExtensions => Formats.Keys.ToArray();

    public static bool IsSupported(string path) =>
        !string.IsNullOrWhiteSpace(path) && Formats.ContainsKey(Path.GetExtension(path));

    public static bool PreferMagick(string path) =>
        IsSupported(path) && !WicPreferredExtensions.Contains(Path.GetExtension(path));

    public static MagickDecodedImage Decode(string path, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        if (!Formats.TryGetValue(Path.GetExtension(fullPath), out var format))
        {
            throw new NotSupportedException($"跨格式解码器尚未验证 {Path.GetExtension(fullPath)}。");
        }

        var extension = Path.GetExtension(fullPath);
        var supportsFrameNavigation = extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".dcx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jxl", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".miff", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".mng", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".avif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff64", StringComparison.OrdinalIgnoreCase);
        if (!supportsFrameNavigation)
        {
            // PSD/PSB layers and RAW/AI files never navigate frames; read only
            // the first (composite) image so multi-hundred-MB layers are not cached.
            using var single = new MagickImage(fullPath, format);
            single.AutoOrient();
            var singlePixelCount = checked((long)single.Width * single.Height);
            var singleIsPreview = singlePixelCount > LargeImageThresholdPixels;
            if (singleIsPreview)
            {
                ResizeForPreview(single);
            }

            var singleBitmap = ToBitmapSource(single);
            var singleEstimatedBytes = checked((long)singleBitmap.PixelWidth * singleBitmap.PixelHeight * 4);
            return new MagickDecodedImage(
                [singleBitmap],
                [ReadFrameDuration(single)],
                singleIsPreview,
                false,
                singleEstimatedBytes,
                1,
                MagickNET.Version);
        }

        using var collection = new MagickImageCollection();
        collection.Read(fullPath, format);
        if (collection.Count == 0)
        {
            throw new FileFormatException("跨格式解码器没有返回任何图像帧。");
        }

        var first = collection[0];
        var originalPixelCount = checked((long)first.Width * first.Height);
        var isPreview = originalPixelCount > LargeImageThresholdPixels;
        var frameCount = isPreview || !supportsFrameNavigation
            ? 1
            : Math.Min(collection.Count, MaximumFrames);
        var frames = new List<BitmapSource>(frameCount);
        var durations = new List<TimeSpan>(frameCount);
        for (var index = 0; index < frameCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = collection[index];
            frame.AutoOrient();
            if (isPreview)
            {
                ResizeForPreview(frame);
            }

            frames.Add(ToBitmapSource(frame));
            durations.Add(ReadFrameDuration(frame));
        }

        var isAnimated = !isPreview
            && frameCount > 1
            && (extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".mng", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".jxl", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".avif", StringComparison.OrdinalIgnoreCase));
        var estimatedBytes = frames.Sum(frame => checked((long)frame.PixelWidth * frame.PixelHeight * 4));
        return new MagickDecodedImage(
            frames,
            durations,
            isPreview,
            isAnimated,
            estimatedBytes,
            collection.Count,
            MagickNET.Version);
    }

    public static BitmapSource DecodeThumbnail(string path, int maximumWidth, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        if (!Formats.TryGetValue(Path.GetExtension(fullPath), out var format))
        {
            throw new NotSupportedException($"跨格式解码器尚未验证 {Path.GetExtension(fullPath)}。");
        }

        using var image = new MagickImage(fullPath, format);
        image.AutoOrient();
        if (image.Width > maximumWidth)
        {
            var scale = maximumWidth / (double)image.Width;
            image.Resize((uint)maximumWidth, Math.Max(1u, (uint)Math.Round(image.Height * scale)));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return ToBitmapSource(image);
    }

    public static BitmapSource DecodeFirstFrame(string path)
    {
        EnsureInitialized();
        var fullPath = Path.GetFullPath(path);
        if (!Formats.TryGetValue(Path.GetExtension(fullPath), out var format))
        {
            throw new NotSupportedException($"跨格式解码器尚未验证 {Path.GetExtension(fullPath)}。");
        }

        using var image = new MagickImage(fullPath, format);
        image.AutoOrient();
        return ToBitmapSource(image);
    }

    private static void ResizeForPreview(IMagickImage<byte> image)
    {
        var maximumDimension = Math.Max(image.Width, image.Height);
        if (maximumDimension <= LargeImagePreviewMaximumDimension)
        {
            return;
        }

        var scale = LargeImagePreviewMaximumDimension / (double)maximumDimension;
        image.Resize(
            Math.Max(1u, (uint)Math.Round(image.Width * scale)),
            Math.Max(1u, (uint)Math.Round(image.Height * scale)));
    }

    private static BitmapSource ToBitmapSource(IMagickImage<byte> image)
    {
        using var stream = new MemoryStream();
        image.Write(stream, MagickFormat.Png32);
        stream.Position = 0;
        var decoder = new PngBitmapDecoder(
            stream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        var bitmap = decoder.Frames[0];
        if (bitmap.CanFreeze)
        {
            bitmap.Freeze();
        }

        return BitmapDpiNormalizer.Normalize(bitmap);
    }

    private static TimeSpan ReadFrameDuration(IMagickImage<byte> frame)
    {
        var ticksPerSecond = frame.AnimationTicksPerSecond == 0 ? 100 : frame.AnimationTicksPerSecond;
        var milliseconds = frame.AnimationDelay * 1000d / ticksPerSecond;
        return TimeSpan.FromMilliseconds(Math.Max(20, milliseconds));
    }
}

internal sealed record MagickDecodedImage(
    IReadOnlyList<BitmapSource> Frames,
    IReadOnlyList<TimeSpan> Durations,
    bool IsPreview,
    bool IsAnimated,
    long EstimatedBytes,
    int SourceFrameCount,
    string DecoderName);
